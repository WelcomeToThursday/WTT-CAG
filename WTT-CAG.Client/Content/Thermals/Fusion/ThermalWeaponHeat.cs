using System;
using System.Collections.Generic;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Content.Thermals.Simulation;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Weapon heat for the thermal model. One heat state per weapon, read from the game's own overheat
// (WeaponPrefab.CurrentOverheat, which already models heating per shot and cooling over time), then
// shared out to every part of that weapon by what the part is - whether or not the part carries a
// HotObject (most modded handguards and receivers don't).
//
//   barrel        the game's overheat, as a gradient along the bore: the throat just ahead of the
//                 chamber is hottest, a bump at the gas port, the muzzle end cooler. The chamber
//                 itself sits in the barrel extension's extra steel and reads a little under the throat.
//   gas block     clamped on at the gas port: close to the barrel, follows it within seconds
//   muzzle device thin steel in the blast: heats within seconds, cools in about half a minute
//   suppressor    hotter than the barrel - the baffles take the gas - and slow to cool
//   upper         heated through the barrel extension: about a third of the barrel, over a minute
//   lower, charge one step further from the barrel: a little, slowly
//   handguard     free-floated, heated only by what the barrel radiates and the air between: a fifth
//                 of the barrel over a couple of minutes
//   fittings      lights, mounts and grips on the handguard: a few degrees, very slowly
//   stock, grip, magazine, optics: effectively air temperature
//
// Parts are found by the weapon slot they hang from (mod_barrel, mod_handguard, ...), the nearest one
// up the hierarchy, so a mount on the handguard is a fitting and the suppressor on a muzzle adapter is
// a suppressor. Weapon parts are depth-tested much more tightly than bodies, so a barrel only shows
// through a handguard's cut-outs, not through its skin.
//
// Each attachment then runs on its own numbers, from the item itself - the same HeatFactor and
// CoolFactor the game's overheat uses:
//   HeatFactor  how much heat it makes or takes in (a suppressor that heats the gun faster than
//               another is hotter itself): its share of the barrel's excess is scaled by it.
//   CoolFactor  how readily it sheds heat (a vented handguard against a closed one): its cooling
//               time is divided by it, so above 1 it sheds heat faster, below 1 it keeps it.
// The barrel itself stays the game's own overheat, which already multiplies in every attachment's
// factors (and the gun's own HeatFactorGun / CoolFactorGun). Parts with no item of their own (the
// weapon's base mesh: lower receiver, bolt, trigger) use the base numbers.
internal static class ThermalWeaponHeat
{
    private const float ScanInterval = 2f;
    private const float MinExcessC = 0.3f;

    private enum Part { Barrel, GasBlock, Muzzle, Suppressor, Upper, Lower, Handguard, Fitting, Cold }

    private const int PartCount = 9;

    // Steady share of the barrel's excess over the air, and the time constants (s) to heat and to cool.
    private static readonly (float Share, float HeatTau, float CoolTau)[] Response =
    {
        (1.00f, 0f, 0f),       // Barrel: the game's value, no lag
        (0.90f, 3f, 20f),      // GasBlock
        (0.90f, 2f, 30f),      // Muzzle device
        (1.60f, 2f, 120f),     // Suppressor
        (0.30f, 60f, 150f),    // Upper receiver
        (0.12f, 150f, 240f),   // Lower receiver, charging handle, bolt parts on the base
        (0.20f, 90f, 180f),    // Handguard
        (0.08f, 200f, 300f),   // Fittings on the handguard
        (0.02f, 300f, 300f)    // Stock, grip, magazine, optics
    };

    // Slot names (EWeaponModType) to part. The nearest one above a renderer decides.
    private static readonly (string Prefix, Part Part)[] Slots =
    {
        ("mod_barrel", Part.Barrel),
        ("mod_gas_block", Part.GasBlock),
        ("mod_muzzle", Part.Muzzle),
        ("mod_handguard", Part.Handguard),
        ("mod_reciever", Part.Upper),
        ("mod_receiver", Part.Upper),
        ("mod_charge", Part.Lower),
        ("mod_stock", Part.Cold),
        ("mod_pistol_grip", Part.Cold),
        ("mod_magazine", Part.Cold),
        ("mod_scope", Part.Cold),
        ("mod_sight_rear", Part.Cold),
        ("mod_mount", Part.Fitting),
        ("mod_tactical", Part.Fitting),
        ("mod_foregrip", Part.Fitting),
        ("mod_sight_front", Part.Fitting),
        ("mod_bipod", Part.Fitting),
        ("mod_launcher", Part.Fitting),
        ("mod_equipment", Part.Fitting),
        ("mod_flashlight", Part.Fitting)
    };

    private static readonly int HeatId = Shader.PropertyToID("_WttHeat");
    private static readonly int ExcessId = Shader.PropertyToID("_WttHeatExcess");
    private static readonly int AxisId = Shader.PropertyToID("_WttHeatAxis");
    private static readonly int DirId = Shader.PropertyToID("_WttHeatDir");
    private static readonly int GasId = Shader.PropertyToID("_WttHeatGas");
    private static readonly int SlackId = Shader.PropertyToID("_WttDepthSlack");

    // A weapon's parts are millimetres apart: only the surface the camera sees may pass.
    private static readonly Vector4 WeaponSlack = new(0.004f, 0.004f, 0f, 0f);

    // One attachment (or the weapon's own base), with the response its kind and its item give it.
    private sealed class PartState(Part part, float share, float heatTau, float coolTau, string label)
    {
        public readonly Part Part = part;
        public readonly float Share = share;
        public readonly float HeatTau = heatTau;
        public readonly float CoolTau = coolTau;
        public readonly string Label = label;
        public float Excess;
    }

    private sealed class Tracked(WeaponPrefab prefab)
    {
        public readonly WeaponPrefab Prefab = prefab;
        public readonly List<(Renderer Renderer, PartState State)> Parts = new();

        // By attachment item ID (and kind), so heat carries over when the parts are rebuilt.
        public readonly Dictionary<string, PartState> States = new();
        public float BarrelExcess;
        public Transform? Breech;
        public Transform? Muzzle;
        public float GasT = -1f;
        public bool Seen;
    }

    // The weapon item behind a prefab: the attachments and their HeatFactor / CoolFactor.
    private static readonly AccessTools.FieldRef<WeaponPrefab, Weapon>? WeaponData = FindWeaponData();

    // The game's factors are around 0.8-1.3; anything far outside is a typo in an item's data.
    private const float MinFactor = 0.25f;
    private const float MaxFactor = 4f;

    private static readonly Dictionary<WeaponPrefab, Tracked> Weapons = new();
    private static readonly List<WeaponPrefab> Dead = new();
    private static float _nextScan;
    private static int _steppedFrame = -1;
    private static float _lastStep = -1f;

    public static int Count => Weapons.Count;

    public static int PartsKnown
    {
        get
        {
            var n = 0;
            foreach (var weapon in Weapons.Values) { n += weapon.Parts.Count; }
            return n;
        }
    }

    // ── Per thermal frame ───────────────────────────────────────────────────

    public static void Draw(CommandBuffer buffer, Plane[] planes, Material material, Vector3 origin, float rangeSq, float air, Vector4 defaultSlack)
    {
        if (Time.unscaledTime >= _nextScan)
        {
            _nextScan = Time.unscaledTime + ScanInterval;
            Scan();
        }

        Step();

        buffer.SetGlobalVector(SlackId, WeaponSlack);
        buffer.SetGlobalFloat(HeatId, air);

        foreach (var weapon in Weapons.Values)
        {
            if (weapon.BarrelExcess < MinExcessC && MaxLagged(weapon) < MinExcessC) { continue; }

            foreach (var (renderer, state) in weapon.Parts)
            {
                if (!renderer || !renderer.enabled || !renderer.isVisible || !renderer.gameObject.activeInHierarchy) { continue; }

                var part = state.Part;
                var excess = part == Part.Barrel ? weapon.BarrelExcess : state.Excess;

                if (excess < MinExcessC) { continue; }

                var bounds = renderer.bounds;

                if ((bounds.center - origin).sqrMagnitude > rangeSq) { continue; }
                if (!GeometryUtility.TestPlanesAABB(planes, bounds)) { continue; }

                buffer.SetGlobalFloat(ExcessId, excess);

                if (part == Part.Barrel && weapon.Breech && weapon.Muzzle)
                {
                    var breech = weapon.Breech!.position;
                    var bore = weapon.Muzzle!.position - breech;
                    var length = bore.magnitude;

                    buffer.SetGlobalVector(AxisId, breech);
                    buffer.SetGlobalVector(DirId, length > 0.01f ? new Vector4(bore.x / length, bore.y / length, bore.z / length, length) : Vector4.zero);
                    buffer.SetGlobalVector(GasId, new Vector4(weapon.GasT, weapon.GasT >= 0f ? 0.15f : 0f, 0f, 0f));
                }
                else
                {
                    buffer.SetGlobalVector(DirId, Vector4.zero);
                }

                var subMeshes = SubMeshCount(renderer);

                for (var i = 0; i < subMeshes; i++)
                {
                    buffer.DrawRenderer(renderer, material, i, 0);
                }
            }
        }

        // Back to whole-mesh, body-tolerance drawing for whatever comes next.
        buffer.SetGlobalFloat(ExcessId, 0f);
        buffer.SetGlobalVector(DirId, Vector4.zero);
        buffer.SetGlobalVector(SlackId, defaultSlack);
    }

    private static float MaxLagged(Tracked weapon)
    {
        var max = 0f;
        foreach (var state in weapon.States.Values) { max = Mathf.Max(max, state.Excess); }
        return max;
    }

    // Once per frame however many thermal cameras draw.
    private static void Step()
    {
        if (_steppedFrame == Time.frameCount) { return; }

        _steppedFrame = Time.frameCount;

        var now = Time.time;
        var dt = _lastStep < 0f ? 0f : Mathf.Clamp(now - _lastStep, 0f, 5f);
        _lastStep = now;

        var perOverheat = ThermalHeatLayer.BarrelCPerOverheat.Value;

        foreach (var weapon in Weapons.Values)
        {
            float overheat;

            try
            {
                overheat = weapon.Prefab ? weapon.Prefab.CurrentOverheat : 0f;
            }
            catch
            {
                // A weapon being returned to its pool mid-frame.
                overheat = 0f;
            }

            weapon.BarrelExcess = Mathf.Max(0f, overheat) * perOverheat;

            if (dt <= 0f) { continue; }

            foreach (var state in weapon.States.Values)
            {
                if (state.Part == Part.Barrel) { continue; }

                var target = weapon.BarrelExcess * state.Share;
                var current = state.Excess;
                var tau = target > current ? state.HeatTau : state.CoolTau;

                state.Excess = tau <= 0f ? target : current + (target - current) * (1f - Mathf.Exp(-dt / tau));
            }
        }
    }

    // ── Finding weapons and their parts ─────────────────────────────────────

    private static void Scan()
    {
        ThermalGlass.BeginDynamicScan(ThermalGlass.Source.Weapons);

        foreach (var weapon in Weapons.Values) { weapon.Seen = false; }

        foreach (var prefab in UnityEngine.Object.FindObjectsByType<WeaponPrefab>(FindObjectsSortMode.None))
        {
            if (!prefab || !prefab.isActiveAndEnabled) { continue; }

            if (!Weapons.TryGetValue(prefab, out var weapon))
            {
                weapon = new Tracked(prefab);
                Weapons.Add(prefab, weapon);
            }

            weapon.Seen = true;

            // Mods come and go: rebuild the parts each scan, keep the heat.
            Rebuild(weapon);
        }

        Dead.Clear();

        foreach (var pair in Weapons)
        {
            if (!pair.Key || !pair.Value.Seen) { Dead.Add(pair.Key); }
        }

        foreach (var prefab in Dead) { Weapons.Remove(prefab); }
    }

    private static readonly List<Renderer> RendererBuffer = new();
    private static readonly List<Transform> TransformBuffer = new();

    private static void Rebuild(Tracked weapon)
    {
        weapon.Parts.Clear();
        weapon.Breech = weapon.Muzzle = null;
        weapon.GasT = -1f;

        var root = weapon.Prefab.transform;

        // Which attachment item each part of the model is.
        ModRoots.Clear();

        var item = WeaponData != null ? ReadWeapon(weapon.Prefab) : null;

        if (item != null) { MapMods(root, item); }

        var previous = new Dictionary<string, PartState>(weapon.States);
        weapon.States.Clear();

        RendererBuffer.Clear();
        weapon.Prefab.GetComponentsInChildren(false, RendererBuffer);

        foreach (var renderer in RendererBuffer)
        {
            // Optic lenses and sight windows: opaque glass to the thermal model (ThermalGlass).
            ThermalGlass.Consider(renderer, ThermalGlass.Source.Weapons);

            if (!IsMesh(renderer)) { continue; }

            var part = Classify(renderer.transform, root);
            var mod = ModOf(renderer.transform, root);
            var key = (mod != null ? mod.Id.ToString() : "base") + "/" + part;

            if (!weapon.States.TryGetValue(key, out var state))
            {
                state = NewState(part, mod);

                // Keep the heat it had before the rebuild.
                if (previous.TryGetValue(key, out var old)) { state.Excess = old.Excess; }

                weapon.States.Add(key, state);
            }

            weapon.Parts.Add((renderer, state));
        }

        // Bore axis: from the barrel's slot (the breech face) to the barrel's own fireport, not a
        // muzzle device's, which sits further out.
        TransformBuffer.Clear();
        weapon.Prefab.GetComponentsInChildren(false, TransformBuffer);

        Transform? gasBlock = null;

        foreach (var t in TransformBuffer)
        {
            if (t.name.Equals("fireport", StringComparison.OrdinalIgnoreCase) && weapon.Muzzle == null && NearestSlot(t, root, out var slot) == Part.Barrel)
            {
                weapon.Muzzle = t;
                weapon.Breech = slot;
            }
            else if (gasBlock == null && t.name.StartsWith("mod_gas_block", StringComparison.OrdinalIgnoreCase))
            {
                gasBlock = t;
            }
        }

        if (weapon.Breech && weapon.Muzzle && gasBlock)
        {
            var breech = weapon.Breech!.position;
            var bore = weapon.Muzzle!.position - breech;
            var lengthSq = bore.sqrMagnitude;

            if (lengthSq > 1e-4f)
            {
                weapon.GasT = Mathf.Clamp01(Vector3.Dot(gasBlock!.position - breech, bore) / lengthSq);
            }
        }
    }

    // ── Attachment items ────────────────────────────────────────────────────

    private static readonly Dictionary<Transform, Mod> ModRoots = new();

    private static PartState NewState(Part part, Mod? mod)
    {
        var (share, heatTau, coolTau) = Response[(int)part];

        if (mod == null || part == Part.Barrel) { return new PartState(part, share, heatTau, coolTau, part.ToString()); }

        var heat = Mathf.Clamp(Factor(() => mod.HeatFactor), MinFactor, MaxFactor);
        var cool = Mathf.Clamp(Factor(() => mod.CoolFactor), MinFactor, MaxFactor);

        return new PartState(part, share * heat, heatTau, coolTau / cool, $"{part} {mod.ShortName} (heat x{heat:F2}, cool x{cool:F2})");
    }

    private static float Factor(Func<float> read)
    {
        try
        {
            var value = read();
            return value > 0f && !float.IsNaN(value) ? value : 1f;
        }
        catch
        {
            return 1f;
        }
    }

    private static AccessTools.FieldRef<WeaponPrefab, Weapon>? FindWeaponData()
    {
        try
        {
            return AccessTools.FieldRefAccess<WeaponPrefab, Weapon>("_weaponData");
        }
        catch (Exception e)
        {
            Plugin.logger?.LogWarning($"[WTT-CAG] Weapon heat: can't read WeaponPrefab._weaponData ({e.Message}) - every attachment uses the base heat numbers.");
            return null;
        }
    }

    private static Weapon? ReadWeapon(WeaponPrefab prefab)
    {
        try
        {
            return WeaponData!(prefab);
        }
        catch
        {
            return null;
        }
    }

    // Walks the item's slots alongside the model: each slot's transform (named as the slot) holds
    // the attachment's model, which holds that attachment's own slots.
    private static void MapMods(Transform itemRoot, CompoundItem item)
    {
        foreach (var slot in item.Slots)
        {
            if (slot?.ContainedItem is not Mod mod) { continue; }

            var slotTransform = FindSlot(itemRoot, slot.ID);

            if (slotTransform == null) { continue; }

            for (var i = 0; i < slotTransform.childCount; i++)
            {
                var child = slotTransform.GetChild(i);

                if (child.name.StartsWith("mod_", StringComparison.OrdinalIgnoreCase)) { continue; }

                ModRoots[child] = mod;
                MapMods(child, mod);
                break;
            }
        }
    }

    // The shallowest transform under itemRoot named as the slot, not inside another attachment.
    private static Transform? FindSlot(Transform itemRoot, string slotId)
    {
        SlotQueue.Clear();
        SlotQueue.Enqueue(itemRoot);

        while (SlotQueue.Count > 0)
        {
            var t = SlotQueue.Dequeue();

            for (var i = 0; i < t.childCount; i++)
            {
                var child = t.GetChild(i);

                if (child.name.Equals(slotId, StringComparison.OrdinalIgnoreCase)) { return child; }

                // A slot's children are attachments with slots of their own.
                if (!child.name.StartsWith("mod_", StringComparison.OrdinalIgnoreCase)) { SlotQueue.Enqueue(child); }
            }
        }

        return null;
    }

    private static readonly Queue<Transform> SlotQueue = new();

    // The nearest attachment item above a renderer, or null for the weapon's own base.
    private static Mod? ModOf(Transform transform, Transform root)
    {
        for (var t = transform; t != null && t != root; t = t.parent)
        {
            if (ModRoots.TryGetValue(t, out var mod)) { return mod; }
        }

        return null;
    }

    private static Part Classify(Transform transform, Transform root)
    {
        var part = NearestSlot(transform, root, out var slot);

        if (part != Part.Muzzle) { return part; }

        // A suppressor anywhere between the renderer and the muzzle slot makes it one.
        for (var t = transform; t != null && t != slot; t = t.parent)
        {
            var name = t.name;

            if (name.IndexOf("silencer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("suppressor", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Part.Suppressor;
            }
        }

        return Part.Muzzle;
    }

    // The nearest weapon slot above a transform, or the lower receiver when there is none (the base
    // weapon mesh, bolt, trigger and selector hang from the weapon itself).
    private static Part NearestSlot(Transform transform, Transform root, out Transform? slot)
    {
        for (var t = transform; t != null && t != root; t = t.parent)
        {
            var name = t.name;

            if (!name.StartsWith("mod_", StringComparison.OrdinalIgnoreCase)) { continue; }

            foreach (var (prefix, part) in Slots)
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    slot = t;
                    return part;
                }
            }
        }

        slot = null;
        return Part.Lower;
    }

    // Meshes only - not particles, muzzle jets or other additive effects.
    private static bool IsMesh(Renderer? renderer)
    {
        if (!renderer) { return false; }
        if (renderer is not (MeshRenderer or SkinnedMeshRenderer)) { return false; }

        var material = renderer!.sharedMaterial;
        var shader = material && material!.shader ? material.shader.name : "";

        return !shader.Contains("Additive") && !shader.Contains("Particles");
    }

    private static int SubMeshCount(Renderer renderer)
    {
        var materials = renderer.sharedMaterials.Length;

        var mesh = renderer switch
        {
            SkinnedMeshRenderer skinned => skinned.sharedMesh,
            _ => renderer.GetComponent<MeshFilter>() is { } filter ? filter.sharedMesh : null
        };

        return mesh ? Mathf.Min(materials, mesh!.subMeshCount) : 0;
    }

    // For the heat probe.
    public static string Describe()
    {
        var hot = 0;
        var hottest = 0f;

        foreach (var weapon in Weapons.Values)
        {
            if (weapon.BarrelExcess >= MinExcessC) { hot++; }
            hottest = Mathf.Max(hottest, weapon.BarrelExcess);
        }

        var tuned = 0;

        foreach (var weapon in Weapons.Values)
        {
            foreach (var state in weapon.States.Values)
            {
                if (state.Label.Contains("(heat")) { tuned++; }
            }
        }

        return $"{Weapons.Count} weapons ({PartsKnown} parts, {tuned} attachments on their own heat/cool factors), {hot} warm, hottest barrel {ThermalWorld.AirC + hottest:F0} C at the throat";
    }
}
