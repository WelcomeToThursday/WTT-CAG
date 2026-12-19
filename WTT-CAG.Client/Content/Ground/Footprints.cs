using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using EFT.Weather;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Ground;

// Every player's footprints, kept once and drawn twice: as a visible print in the ground (FootprintDecals)
// and as a temperature difference in thermal (ThermalFootprints).
//
// The game has no footprints. Its decal system (AbsolutDecals) cuts a mesh out of every renderer a
// decal touches on the CPU and appends it to a shared mesh, which is fine for the odd bullet hole but
// would hitch at two steps a second per player. So a step is recorded where the game plays a step sound
// (Player.PlayStepSound, and DefaultPlay for sprinting), and drawn as a screen-space decal: a box per
// print, one instanced draw per camera, written into the G-buffer after the game's snow.
//
// What a print shows depends on what it was pressed into:
//
//   Snow    open ground facing up, while snow lies. A depression with a raised rim and a tread, a
//           little greyer than the snow around it (wet and darker once it thaws). New snow fills it
//           (about 4 cm an hour in heavy snowfall) and wind drifts it; with neither it lasts the raid.
//   Leaves  terrain whose ground layer is leaf litter, in autumn. The boot pushes the leaves aside
//           and shows the darker damp layer under them; falling leaves and wind cover it again in
//           tens of minutes.
//   Soil    soft terrain (earth, mud, grass) while it is wet. A dark, flattened print that dries out
//           over half an hour; rain softens it faster.
//   Hard    everything else (roads, floors, rock, dry ground): no visible print. Thermal still sees
//           the boot's warmth for about a minute.
//
// How long ago someone passed is in the print itself: the tread softens over minutes, the edges blur,
// and new snow or leaves fill it.
//
// Cost: two short raycasts per step (and one terrain lookup on terrain), a few multiplies per print
// per frame here, then one instanced draw per camera.
internal static class Footprints
{
    public enum Surface { Hard, Snow, Leaves, Soil }

    public sealed class Print
    {
        public Vector3 Position;
        public Quaternion Rotation;   // forward: toe; up: the ground's normal
        public float Time;
        public Surface Surface;
        public bool Left;
        public float DepthM;          // how deep the boot sank
        public float CoverAtStep;     // Cover (snow, leaves or drying) when it was made
        public float ContactC;        // the boot's warmth left on the ground, C over the air

        // Worked out each frame by Tick.
        public float Remaining = 1f;  // 1 fresh, 0 filled in / dried out / covered
        public float Softness;        // 0 crisp tread, 1 worn smooth
    }

    public const int MaxPrints = 1000;
    private const float RecordRange = 150f;
    private const float MinStepInterval = 0.18f;

    // A boot: about 30 x 11.5 cm.
    public const float Length = 0.30f;
    public const float Width = 0.115f;

    // Contact warmth: share of the gap between skin and air a boot sole leaves on a cold surface.
    private const float ContactShare = 0.04f;
    private const float ContactMaxC = 1.5f;
    public const float ContactTau = 25f;

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };

    public static readonly List<Print> Prints = new(MaxPrints);

    private static readonly Dictionary<Player, (Transform? Left, Transform? Right)> Feet = new();
    private static readonly Dictionary<Player, float> LastStep = new();
    private static GameWorld? _world;
    private static int _mask = -1;

    // ── The ground right now (refreshed once a second) ─────────────────────

    public static ESeasonStatus? Season { get; private set; }
    public static float SnowLevel { get; private set; }   // 0-1, the game's snow on the ground
    public static float AirC { get; private set; } = 15f;
    public static float Wetness { get; private set; }     // 0 dry - 1 soaked, eased from rain
    private static float _rain;
    private static float _wind;
    private static float _nextClimate;

    // Running totals since the raid began; a print remembers the total when it was made, so how much
    // has covered it since is a subtraction, whatever the weather did in between.
    private static float _snowFillM;     // metres of new or drifted snow
    private static float _leafCover;     // 1 = a print's worth of leaves
    private static float _soilFade;      // 1 = a print dried out or washed away
    private static float _thawC_s;       // degree-seconds above 0 C: thawing snow slumps and darkens

    public static float ThawDegreeHours => _thawC_s / 3600f;

    // ── Recording (from the step patches) ───────────────────────────────────

    public static void OnStep(Player player)
    {
        if (!Enabled.Value || player == null || !player) { return; }

        var world = Singleton<GameWorld>.Instance;

        if (world != _world) { Reset(world); }

        var now = UnityEngine.Time.time;

        if (LastStep.TryGetValue(player, out var last) && now - last < MinStepInterval) { return; }

        LastStep[player] = now;

        // Only near you: far prints would never be seen.
        var you = world != null ? world.MainPlayer : null;

        if (you != null && (player.Position - you.Position).sqrMagnitude > RecordRange * RecordRange) { return; }

        var foot = PlantedFoot(player, out var left);

        if (!Physics.Raycast(foot + Vector3.up * 0.3f, Vector3.down, out var hit, 0.9f, Mask(), QueryTriggerInteraction.Ignore)) { return; }

        var surface = Classify(hit);

        if (Prints.Count >= MaxPrints) { Prints.RemoveAt(0); }

        var sprinting = player.IsSprintEnabled;

        Prints.Add(new Print
        {
            Position = hit.point,
            Rotation = Quaternion.LookRotation(Heading(player, hit.normal), hit.normal),
            Time = now,
            Surface = surface,
            Left = left,
            DepthM = Depth(surface) * (sprinting ? 1.25f : 1f),
            CoverAtStep = surface switch { Surface.Snow => _snowFillM, Surface.Leaves => _leafCover, Surface.Soil => _soilFade, _ => 0f },
            ContactC = Mathf.Clamp((SkinC(player) - AirC) * ContactShare, 0f, ContactMaxC)
        });
    }

    private static void Reset(GameWorld? world)
    {
        _world = world;
        Prints.Clear();
        Feet.Clear();
        LastStep.Clear();
        _snowFillM = _leafCover = _soilFade = _thawC_s = 0f;
        _nextClimate = 0f;
        _loggedTerrains.Clear();
    }

    // How deep a boot sinks: snow by how much lies (2-8 cm), leaf litter a couple of centimetres,
    // wet soft ground about one.
    private static float Depth(Surface surface) => surface switch
    {
        Surface.Snow => 0.02f + 0.06f * SnowLevel,
        Surface.Leaves => 0.02f,
        Surface.Soil => 0.01f,
        _ => 0f
    };

    private static Surface Classify(RaycastHit hit)
    {
        // Snow lies on open, level-ish ground: what the game's snow layer covers.
        if (SnowLevel > 0.15f && hit.normal.y > 0.7f && Outdoors(hit)) { return Surface.Snow; }

        var ground = TerrainGround(hit.point);

        if (ground == Ground.None) { return Surface.Hard; }

        if (ground == Ground.Litter && Season is ESeasonStatus.Autumn or ESeasonStatus.AutumnLate) { return Surface.Leaves; }

        // Leaf litter out of autumn, earth, mud and grass all hold a print once wet.
        return ground != Ground.Hard && Wetness > 0.35f ? Surface.Soil : Surface.Hard;
    }

    private static bool Outdoors(RaycastHit hit)
    {
        return !Physics.Raycast(hit.point + hit.normal * 0.2f, Vector3.up, 40f, Mask(), QueryTriggerInteraction.Ignore);
    }

    // ── Terrain ground layers ───────────────────────────────────────────────

    private enum Ground { None, Hard, Soft, Litter }

    private static readonly HashSet<TerrainData> _loggedTerrains = new();

    // The terrain under this point and its strongest ground layer, judged by the layer's name. None
    // when the point is not on terrain (a road mesh, a floor, a rock).
    private static Ground TerrainGround(Vector3 point)
    {
        foreach (var terrain in Terrain.activeTerrains)
        {
            if (!terrain) { continue; }

            var data = terrain.terrainData;

            if (data == null) { continue; }

            var local = point - terrain.GetPosition();
            var size = data.size;

            if (local.x < 0f || local.z < 0f || local.x > size.x || local.z > size.z) { continue; }

            // Standing on something built over the terrain, not the terrain itself.
            if (Mathf.Abs(terrain.SampleHeight(point) - local.y) > 0.25f) { return Ground.None; }

            var layers = data.terrainLayers;

            LogLayers(data, layers);

            if (layers == null || layers.Length == 0 || data.alphamapLayers == 0) { return Ground.Soft; }

            var x = Mathf.Clamp((int)(local.x / size.x * data.alphamapWidth), 0, data.alphamapWidth - 1);
            var z = Mathf.Clamp((int)(local.z / size.z * data.alphamapHeight), 0, data.alphamapHeight - 1);
            var weights = data.GetAlphamaps(x, z, 1, 1);

            var best = 0;

            for (var i = 1; i < weights.GetLength(2); i++)
            {
                if (weights[0, 0, i] > weights[0, 0, best]) { best = i; }
            }

            return best < layers.Length ? GroundOf(layers[best]) : Ground.Soft;
        }

        return Ground.None;
    }

    private static Ground GroundOf(TerrainLayer? layer)
    {
        if (!layer) { return Ground.Soft; }

        var name = (layer!.name + " " + (layer.diffuseTexture ? layer.diffuseTexture.name : "")).ToLowerInvariant();

        if (Has(name, "leaf", "leaves", "litter", "foliage", "needle", "forest")) { return Ground.Litter; }
        if (Has(name, "asphalt", "concrete", "road", "rock", "stone", "gravel", "tile", "pavement", "cliff")) { return Ground.Hard; }

        // Earth, mud, grass, sand, moss: soft.
        return Ground.Soft;
    }

    private static bool Has(string text, params string[] words)
    {
        foreach (var word in words)
        {
            if (text.Contains(word)) { return true; }
        }

        return false;
    }

    private static void LogLayers(TerrainData data, TerrainLayer[]? layers)
    {
        if (!_loggedTerrains.Add(data)) { return; }

        var parts = new List<string>();

        foreach (var layer in layers ?? [])
        {
            if (layer) { parts.Add($"{layer.name} -> {GroundOf(layer)}"); }
        }

        CagLog.Info($"[WTT-CAG] Footprints: terrain '{data.name}' ground layers: {(parts.Count > 0 ? string.Join(", ", parts) : "none readable (treated as soft ground)")}.");
    }

    // ── The planted foot ────────────────────────────────────────────────────

    // The lower foot is the one on the ground.
    private static Vector3 PlantedFoot(Player player, out bool left)
    {
        if (!Feet.TryGetValue(player, out var feet) || (!feet.Left && !feet.Right))
        {
            // The player's root object (Player.transform is obsolete; Player.Transform is the game's wrapper).
            var root = player.gameObject.transform;
            feet = (FindBone(root, "Base HumanLFoot"), FindBone(root, "Base HumanRFoot"));
            Feet[player] = feet;
        }

        if (feet.Left && feet.Right)
        {
            left = feet.Left!.position.y <= feet.Right!.position.y;
            return left ? feet.Left.position : feet.Right.position;
        }

        left = (bool)feet.Left;

        if (feet.Left) { return feet.Left!.position; }
        if (feet.Right) { return feet.Right!.position; }

        return player.Position;
    }

    private static Transform? FindBone(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name) { return t; }
        }

        return null;
    }

    // Along the ground, the way the player is moving (or facing, standing still).
    private static Vector3 Heading(Player player, Vector3 normal)
    {
        var direction = Vector3.zero;

        try
        {
            direction = player.MovementContext != null ? player.Velocity : Vector3.zero;
        }
        catch
        {
            // A player being torn down.
        }

        if (new Vector2(direction.x, direction.z).sqrMagnitude < 0.04f) { direction = player.LookDirection; }

        direction = Vector3.ProjectOnPlane(direction, normal);

        return direction.sqrMagnitude > 1e-4f ? direction.normalized : Vector3.ProjectOnPlane(Vector3.forward, normal).normalized;
    }

    // Skin temperature from the body the game keeps; a resting 33 C if there's none.
    private static float SkinC(Player player)
    {
        if (player.PlayerBody != null && player.PlayerBody.BodySkins.TryGetValue(EBodyModelPart.Body, out var bodySkin)
            && bodySkin && bodySkin._lods is { Length: > 0 } && bodySkin._lods[0]
            && bodySkin._lods[0].GetComponent<HotObject>() is { } torso && torso)
        {
            return torso.TemperatureCelsio;
        }

        return 33f;
    }

    private static int Mask()
    {
        if (_mask != -1) { return _mask; }

        var mask = LayerMask.GetMask("Terrain", "HighPolyCollider", "LowPolyCollider");
        _mask = mask != 0 ? mask : Physics.DefaultRaycastLayers;

        return _mask;
    }

    // ── Ageing (from Plugin.Update) ─────────────────────────────────────────

    public static void Tick()
    {
        if (Prints.Count == 0 && UnityEngine.Time.time < _nextClimate) { return; }

        var world = Singleton<GameWorld>.Instance;

        if (world != _world) { Reset(world); }
        if (world == null) { return; }

        var now = UnityEngine.Time.time;

        if (now >= _nextClimate)
        {
            _nextClimate = now + 1f;
            ReadClimate(world);
        }

        Integrate(UnityEngine.Time.deltaTime);

        for (var i = Prints.Count - 1; i >= 0; i--)
        {
            var print = Prints[i];
            var age = now - print.Time;

            print.Remaining = print.Surface switch
            {
                // Filled by new and drifted snow; a thaw slumps it a little faster.
                Surface.Snow => 1f - (_snowFillM - print.CoverAtStep) / Mathf.Max(print.DepthM, 0.005f),
                Surface.Leaves => 1f - (_leafCover - print.CoverAtStep),
                Surface.Soil => 1f - (_soilFade - print.CoverAtStep),
                _ => 0f
            };

            // The tread goes first: settling, wind and sublimation round it off over a quarter hour.
            print.Softness = 1f - Mathf.Exp(-age / 900f);

            if (print.Surface == Surface.Snow && AirC > 0f) { print.Softness = Mathf.Max(print.Softness, Mathf.Clamp01(ThawDegreeHours / 3f)); }

            var contact = print.ContactC * Mathf.Exp(-age / ContactTau);

            if (print.Remaining <= 0f && contact < 0.05f) { Prints.RemoveAt(i); }
        }
    }

    // Per second: snowfall (heavy is about 4 cm an hour) and wind drifting loose snow; leaves falling
    // and blowing (a print covered in about 40 min calm, faster in wind); wet ground drying (half an
    // hour) and rain washing prints out.
    private static void Integrate(float dt)
    {
        var snowing = SnowLevel > 0.15f && AirC <= 1f;

        if (snowing)
        {
            var fallMPerS = Mathf.Clamp01(_rain) * 0.04f / 3600f;
            var driftMPerS = Mathf.Max(0f, _wind - 3f) * 0.005f / 3600f;
            _snowFillM += (fallMPerS + driftMPerS) * dt;
        }

        if (Season is ESeasonStatus.Autumn or ESeasonStatus.AutumnLate)
        {
            _leafCover += dt / 2400f * (1f + _wind / 3f);
        }

        _soilFade += dt * ((1f - Wetness) / 1800f + Mathf.Clamp01(_rain) / 900f);

        if (AirC > 0f) { _thawC_s += AirC * dt; }
    }

    private static void ReadClimate(GameWorld world)
    {
        var seasons = world.SeasonsController;

        Season = seasons?.Status;
        SnowLevel = seasons != null && Season is ESeasonStatus.Winter or ESeasonStatus.SpringEarly or ESeasonStatus.AutumnLate
            ? Mathf.Clamp01(seasons.SnowLevelOnTerrain)
            : 0f;

        var curve = WeatherController.Instance ? WeatherController.Instance.WeatherCurve : null;

        _rain = curve != null ? Mathf.Max(0f, curve.Rain) : 0f;
        _wind = curve != null ? curve.Wind.magnitude : 1f;

        // The thermal model's air when it is running; otherwise the season's.
        AirC = ThermalWorld.Active && ThermalWorld.Refreshed ? ThermalWorld.AirC : ThermalWorld.SeasonAirC(Season) ?? 15f;

        // Wet within a few minutes of rain, dry over about half an hour.
        var target = Mathf.Clamp01(_rain * 2f);
        Wetness = target > Wetness ? Mathf.MoveTowards(Wetness, target, 1f / 180f) : Mathf.MoveTowards(Wetness, target, 1f / 1800f);
    }
}
