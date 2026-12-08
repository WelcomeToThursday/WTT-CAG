using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;

namespace WTT_CAG.Client.Core.HelmetAccessories;

// Durable per-helmet accessory poses.
//
// Loaded once per plugin session into an immutable snapshot. Reads never touch disk. Commit and
// Remove build a new snapshot, write it to a staging file next to the destination, re-read and
// validate that file, then swap it in atomically; the previous file is kept as ".bak". The
// in-memory snapshot only changes after the write succeeds, so a failed write keeps the old data.
//
// Main thread only (all callers are Unity callbacks).
public static class AccessoryPoseStore
{
    public const int SchemaVersion = 1;
    public const string FileName = "com.wtt.cag.accessory-poses.json";

    private static Snapshot _snapshot = Snapshot.Empty;
    private static string? _path;
    private static bool _loaded;

    // Set when the file on disk could not be used; it is preserved before the first overwrite.
    private static bool _primaryUnreadable;

    // Set when the file is from a newer schema; writes are refused so its data is not downgraded.
    private static bool _readOnly;

    private static readonly HashSet<string> ReportedProblems = new(StringComparer.Ordinal);

    // Raised after a successful Commit/Remove with the changed key. Subscribers must only refresh
    // the live models bound to that key.
    public static event Action<AccessoryPoseKey>? Changed;

    public static bool IsLoaded => _loaded;
    public static bool IsReadOnly => _readOnly;
    public static int Count => _snapshot.Poses.Count;

    // ---- Cheap pre-filters, used before a full slot path is derived ----

    public static bool AnyForHelmet(string? helmetTpl) => helmetTpl != null && _snapshot.HelmetTpls.Contains(helmetTpl);

    public static bool AnyForAccessory(string? accessoryTpl) => accessoryTpl != null && _snapshot.AccessoryTpls.Contains(accessoryTpl);

    public static bool IsAdapterInAnyPath(string? tpl) => tpl != null && _snapshot.AdapterTpls.Contains(tpl);

    public static bool TryGet(AccessoryPoseKey key, out AccessoryPose pose)
    {
        AccessoryFitStats.Lookups++;

        if (_snapshot.Poses.TryGetValue(key, out var entry))
        {
            AccessoryFitStats.Hits++;
            pose = entry.Pose;
            return true;
        }

        pose = AccessoryPose.Identity;
        return false;
    }

    public static bool TryGetLabels(AccessoryPoseKey key, out string? helmetLabel, out string? accessoryLabel)
    {
        if (_snapshot.Poses.TryGetValue(key, out var entry))
        {
            helmetLabel = entry.HelmetLabel;
            accessoryLabel = entry.AccessoryLabel;
            return true;
        }

        helmetLabel = accessoryLabel = null;
        return false;
    }

    // ---- Lifecycle ----

    // Call once from Plugin.Awake. Later calls are ignored; restart to reload.
    public static void Load(string configDirectory)
    {
        if (_loaded) { return; }

        _loaded = true;
        _path = Path.Combine(configDirectory, FileName);
        AccessoryFitStats.Loads++;

        if (!File.Exists(_path))
        {
            CagLog.Info($"[WTT-CAG] Accessory poses: no file yet ({_path}).");
            return;
        }

        if (TryReadSnapshot(_path, out var snapshot, out var error))
        {
            _snapshot = snapshot;
            CagLog.Info($"[WTT-CAG] Accessory poses: loaded {_snapshot.Poses.Count} from {FileName}.");
            return;
        }

        _primaryUnreadable = true;
        Plugin.logger!.LogError($"[WTT-CAG] Accessory poses: {FileName} could not be used ({error}).");

        var backup = _path + ".bak";

        if (!File.Exists(backup)) { return; }

        if (TryReadSnapshot(backup, out var backupSnapshot, out var backupError))
        {
            _snapshot = backupSnapshot;
            Plugin.logger!.LogWarning($"[WTT-CAG] Accessory poses: using last good backup ({_snapshot.Poses.Count} poses). The unreadable file is kept until the next save, then preserved beside it.");
            return;
        }

        Plugin.logger!.LogError($"[WTT-CAG] Accessory poses: backup also unusable ({backupError}). Starting empty; neither file will be overwritten without being preserved.");
    }

    // Saves the complete pose for one key with a single durable write.
    public static bool Commit(AccessoryPoseKey key, AccessoryPose pose, string? helmetLabel = null, string? accessoryLabel = null)
    {
        var keyError = key.Validate();

        if (keyError != null)
        {
            Plugin.logger!.LogError($"[WTT-CAG] Accessory poses: refusing to save {key}: {keyError}.");
            return false;
        }

        if (!AccessoryPose.TryCreate(pose.PositionDelta, pose.RotationDelta, out var clean, out var poseError))
        {
            Plugin.logger!.LogError($"[WTT-CAG] Accessory poses: refusing to save {key}: {poseError}.");
            return false;
        }

        var next = new Dictionary<AccessoryPoseKey, Entry>(_snapshot.Poses)
        {
            [key] = new Entry(key, clean, helmetLabel, accessoryLabel)
        };

        return WriteAndSwap(next, key);
    }

    // Removes the override for one key (Reset). Returns true if nothing was stored or the write succeeded.
    public static bool Remove(AccessoryPoseKey key)
    {
        if (!_snapshot.Poses.ContainsKey(key)) { return true; }

        var next = new Dictionary<AccessoryPoseKey, Entry>(_snapshot.Poses);
        next.Remove(key);

        return WriteAndSwap(next, key);
    }

    // ---- Writing ----

    private static bool WriteAndSwap(Dictionary<AccessoryPoseKey, Entry> next, AccessoryPoseKey changed)
    {
        if (!_loaded || _path == null)
        {
            Plugin.logger!.LogError("[WTT-CAG] Accessory poses: store not loaded; nothing written.");
            return false;
        }

        if (_readOnly)
        {
            Plugin.logger!.LogError($"[WTT-CAG] Accessory poses: {FileName} was written by a newer version of the mod; not overwriting it.");
            return false;
        }

        var staging = _path + ".tmp";

        try
        {
            PreserveUnreadablePrimary();

            var json = Serialize(next.Values);

            using (var stream = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }

            // Never replace the live file with something we cannot read back.
            if (!TryReadSnapshot(staging, out var verified, out var verifyError) || verified.Poses.Count != next.Count)
            {
                throw new IOException($"staged file failed verification ({verifyError ?? "entry count mismatch"})");
            }

            if (File.Exists(_path))
            {
                File.Replace(staging, _path, _path + ".bak", true);
            }
            else
            {
                File.Move(staging, _path);
            }

            _snapshot = verified;
            _primaryUnreadable = false;
            AccessoryFitStats.Writes++;
        }
        catch (Exception e)
        {
            AccessoryFitStats.WriteFailures++;
            Plugin.logger!.LogError($"[WTT-CAG] Accessory poses: save failed, keeping previous data: {e.Message}");
            TryDelete(staging);
            return false;
        }

        Changed?.Invoke(changed);
        return true;
    }

    private static void PreserveUnreadablePrimary()
    {
        if (!_primaryUnreadable || _path == null || !File.Exists(_path)) { return; }

        var keep = $"{_path}.invalid-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";

        File.Copy(_path, keep, false);
        _primaryUnreadable = false;

        Plugin.logger!.LogWarning($"[WTT-CAG] Accessory poses: preserved the unreadable file as {Path.GetFileName(keep)}.");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) { File.Delete(path); }
        }
        catch
        {
            // A stale .tmp is harmless; it is overwritten on the next save.
        }
    }

    private static string Serialize(IEnumerable<Entry> entries)
    {
        var sorted = new List<Entry>(entries);
        sorted.Sort((a, b) => string.CompareOrdinal(a.Key.Canonical, b.Key.Canonical));

        var file = new PoseFileDto { Version = SchemaVersion, Poses = new List<PoseDto>(sorted.Count) };

        foreach (var entry in sorted)
        {
            var path = new List<SlotSegmentDto?>(entry.Key.SlotPath.Length);

            foreach (var segment in entry.Key.SlotPath)
            {
                path.Add(new SlotSegmentDto { ParentTpl = segment.ParentTpl, SlotId = segment.SlotId });
            }

            var p = entry.Pose.PositionDelta;
            var q = entry.Pose.RotationDelta;

            file.Poses.Add(new PoseDto
            {
                HelmetTpl = entry.Key.HelmetTpl,
                AccessoryTpl = entry.Key.AccessoryTpl,
                SlotPath = path,
                Position = new Vector3Dto { X = p.x, Y = p.y, Z = p.z },
                Rotation = new QuaternionDto { X = q.x, Y = q.y, Z = q.z, W = q.w },
                HelmetLabel = entry.HelmetLabel,
                AccessoryLabel = entry.AccessoryLabel
            });
        }

        return JsonConvert.SerializeObject(file, Formatting.Indented);
    }

    // ---- Reading ----

    // Parses and validates a whole file before anything is replaced. Bad records are skipped and
    // reported once; a file that cannot be parsed at all fails as a whole.
    private static bool TryReadSnapshot(string path, [NotNullWhen(true)] out Snapshot? snapshot, out string? error)
    {
        snapshot = null;
        error = null;

        PoseFileDto? file;

        try
        {
            file = JsonConvert.DeserializeObject<PoseFileDto>(File.ReadAllText(path));
        }
        catch (Exception e)
        {
            error = $"unreadable JSON: {e.Message}";
            return false;
        }

        if (file == null)
        {
            error = "empty file";
            return false;
        }

        if (file.Version <= 0)
        {
            error = "missing schemaVersion";
            return false;
        }

        if (file.Version > SchemaVersion)
        {
            _readOnly = true;
            error = $"schemaVersion {file.Version} is newer than supported {SchemaVersion}";
            return false;
        }

        var poses = new Dictionary<AccessoryPoseKey, Entry>();

        if (file.Poses != null)
        {
            for (var i = 0; i < file.Poses.Count; i++)
            {
                var record = file.Poses[i];

                if (!TryBuildEntry(record, out var entry, out var recordError))
                {
                    ReportOnce($"{Path.GetFileName(path)} entry {i} skipped: {recordError}");
                    continue;
                }

                // Deterministic duplicate handling: the later entry in the file wins.
                if (poses.ContainsKey(entry.Key))
                {
                    ReportOnce($"{Path.GetFileName(path)} entry {i} duplicates an earlier entry for {entry.Key}; the later one is used.");
                }

                poses[entry.Key] = entry;
            }
        }

        snapshot = new Snapshot(poses);
        return true;
    }

    private static bool TryBuildEntry(PoseDto? record, [NotNullWhen(true)] out Entry? entry, out string? error)
    {
        entry = null;

        if (record == null) { error = "null record"; return false; }
        if (record.SlotPath == null) { error = "no slotPath"; return false; }
        if (record.Position == null) { error = "no position"; return false; }
        if (record.Rotation == null) { error = "no rotation"; return false; }

        var segments = new List<SlotPathSegment>(record.SlotPath.Count);

        foreach (var segment in record.SlotPath)
        {
            if (segment == null) { error = "null slotPath segment"; return false; }

            segments.Add(new SlotPathSegment(segment.ParentTpl ?? "", segment.SlotId ?? ""));
        }

        var key = new AccessoryPoseKey(record.HelmetTpl ?? "", record.AccessoryTpl ?? "", segments);

        error = key.Validate();

        if (error != null) { return false; }

        var p = record.Position;
        var q = record.Rotation;

        if (!AccessoryPose.TryCreate(p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W, out var pose, out error)) { return false; }

        entry = new Entry(key, pose, record.HelmetLabel, record.AccessoryLabel);
        return true;
    }

    private static void ReportOnce(string message)
    {
        if (ReportedProblems.Add(message))
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Accessory poses: {message}");
        }
    }

    // ---- Data ----

    private sealed class Entry(AccessoryPoseKey key, AccessoryPose pose, string? helmetLabel, string? accessoryLabel)
    {
        public readonly AccessoryPoseKey Key = key;
        public readonly AccessoryPose Pose = pose;
        public readonly string? HelmetLabel = helmetLabel;
        public readonly string? AccessoryLabel = accessoryLabel;
    }

    private sealed class Snapshot
    {
        public static readonly Snapshot Empty = new(new Dictionary<AccessoryPoseKey, Entry>());

        public readonly IReadOnlyDictionary<AccessoryPoseKey, Entry> Poses;
        public readonly HashSet<string> HelmetTpls = new(StringComparer.Ordinal);
        public readonly HashSet<string> AccessoryTpls = new(StringComparer.Ordinal);

        // Templates that own a slot somewhere below the helmet (intermediate adapters).
        public readonly HashSet<string> AdapterTpls = new(StringComparer.Ordinal);

        public Snapshot(Dictionary<AccessoryPoseKey, Entry> poses)
        {
            Poses = poses;

            foreach (var key in poses.Keys)
            {
                HelmetTpls.Add(key.HelmetTpl);
                AccessoryTpls.Add(key.AccessoryTpl);

                for (var i = 1; i < key.SlotPath.Length; i++) { AdapterTpls.Add(key.SlotPath[i].ParentTpl); }
            }
        }
    }

    // JSON shape. Plain floats only: Unity types, Items, GameObjects and instance IDs are never stored.
    private sealed class PoseFileDto
    {
        [JsonProperty("schemaVersion")] public int Version;
        [JsonProperty("poses")] public List<PoseDto>? Poses;
    }

    private sealed class PoseDto
    {
        [JsonProperty("helmetTpl")] public string? HelmetTpl;
        [JsonProperty("accessoryTpl")] public string? AccessoryTpl;
        [JsonProperty("slotPath")] public List<SlotSegmentDto?>? SlotPath;
        [JsonProperty("position")] public Vector3Dto? Position;
        [JsonProperty("rotation")] public QuaternionDto? Rotation;

        // Display only, for people and tooling. Never part of the key.
        [JsonProperty("helmetLabel", NullValueHandling = NullValueHandling.Ignore)] public string? HelmetLabel;
        [JsonProperty("accessoryLabel", NullValueHandling = NullValueHandling.Ignore)] public string? AccessoryLabel;
    }

    private sealed class SlotSegmentDto
    {
        [JsonProperty("parentTpl")] public string? ParentTpl;
        [JsonProperty("slotId")] public string? SlotId;
    }

    private sealed class Vector3Dto
    {
        [JsonProperty("x")] public float X;
        [JsonProperty("y")] public float Y;
        [JsonProperty("z")] public float Z;
    }

    private sealed class QuaternionDto
    {
        [JsonProperty("x")] public float X;
        [JsonProperty("y")] public float Y;
        [JsonProperty("z")] public float Z;
        [JsonProperty("w")] public float W;
    }
}
