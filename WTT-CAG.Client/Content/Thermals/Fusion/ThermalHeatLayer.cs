using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Warm objects for the thermal model, drawn into its temperature image (degrees C) by every thermal
// camera with HeatLayer.shader:
//
//   skin (head, hands)       the body temperature the game keeps on each player (HotObject, C);
//                            corpses cool through CorpseCooling; exertion (running) adds to it
//   clothing (body, legs)    between air and skin, by Clothing Warmth
//   worn gear                between air and skin, by Gear Warmth
//   weapon parts             air plus the weapon's overheat (the game's own value rises only ~4.5 C)
//   anything else warm       the temperature the game gives it
//
// Every LOD is listed and only the ones being rendered this frame are drawn, so the drawn mesh is the
// one in the depth buffer. Each fragment is depth-tested against the scene, so walls still hide people.
// BlendOp Max: the scene model wins where it is warmer (dark clothing in strong sun).
//
// Cost: a scan for players and warm parts every ScanInterval seconds, then per thermal frame one unlit
// redraw of the visible warm meshes inside Range.
internal static class ThermalHeatLayer
{
    private const float ScanInterval = 2f;

    // The game stores weapon heat as 30 C + overheat% x 10/220 (HotObject.ConvertHeat2Celsio).
    private const float GameWeaponBaseC = 30f;
    private const float GameOverheatPerC = 22f;
    private const float MaxWarmC = 500f;

    // Less than this above the air: nothing to add to what the scene model already shows.
    private const float MinExcessC = 0.3f;

    private static readonly int HeatId = Shader.PropertyToID("_WttHeat");

    private enum Kind { Skin, Clothing, Gear, Weapon, Warm }

    private readonly struct Entry(Renderer renderer, Kind kind, HotObject? source, Exertion? exertion = null)
    {
        public readonly Renderer Renderer = renderer;
        public readonly Kind Kind = kind;
        public readonly HotObject? Source = source;
        public readonly Exertion? Exertion = exertion;
    }

    // How hard a player has been working: 0 at rest, 1 after a long sprint. Builds over about a minute
    // of running and fades over a few minutes of rest. Working muscles raise core temperature and push
    // blood to the skin, so the face and hands read warmer, and the extra heat coming through warms the
    // clothing too.
    private sealed class Exertion(Player player)
    {
        private const float BuildSeconds = 60f;
        private const float RecoverSeconds = 240f;
        private const float RestSpeed = 1.2f;    // m/s: walking slowly does little
        private const float SprintSpeed = 5.2f;  // m/s: full effort

        public readonly Player Player = player;
        public float Level;

        public void Step(float dt)
        {
            var target = 0f;

            try
            {
                if (Player && Player.HealthController is { IsAlive: true } && Player.MovementContext != null)
                {
                    var v = Player.MovementContext.Velocity;
                    var speed = new Vector2(v.x, v.z).magnitude;

                    target = Mathf.Clamp01((speed - RestSpeed) / (SprintSpeed - RestSpeed));
                }
            }
            catch
            {
                // A player being torn down: treat as resting.
            }

            var seconds = target > Level ? BuildSeconds : RecoverSeconds;
            Level += (target - Level) * (1f - Mathf.Exp(-dt / seconds));
        }
    }

    private static readonly List<Exertion> Exertions = new();
    private static float _lastExertionStep = -1f;

    private static readonly List<Entry> Entries = new();
    private static readonly Plane[] Planes = new Plane[6];
    private static float _nextScan;
    private static int _lastDrawn = -1;
    private static int _weapons, _warm;

    // ── Settings ────────────────────────────────────────────────────────────

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> ClothingWarmth = new() { Default = 0.7f };
    public static readonly ThermalSetting<float> GearWarmth = new() { Default = 0.45f };
    public static readonly ThermalSetting<float> BarrelCPerOverheat = new() { Default = 2.5f };
    public static readonly ThermalSetting<float> Range = new() { Default = 600f };
    public static readonly ThermalSetting<float> ExertionHeat = new() { Default = 2.5f };

    public static float AirC => ThermalWorld.AirC;

    // ── Per thermal frame ───────────────────────────────────────────────────

    // Appends to the thermal model's buffer; the temperature image is the active target.
    public static void Draw(CommandBuffer buffer, Camera camera, Material material)
    {
        if (!Enabled.Value) { return; }

        if (Time.unscaledTime >= _nextScan)
        {
            _nextScan = Time.unscaledTime + ScanInterval;
            Scan();
        }

        GeometryUtility.CalculateFrustumPlanes(camera, Planes);

        var origin = camera.transform.position;
        var rangeSq = Range.Value * Range.Value;
        var air = AirC;
        var drawn = 0;

        StepExertion();

        foreach (var entry in Entries)
        {
            var renderer = entry.Renderer;

            // isVisible: rendered by some camera this frame, i.e. the active LOD.
            if (!renderer || !renderer.enabled || !renderer.isVisible || !renderer.gameObject.activeInHierarchy) { continue; }

            var bounds = renderer.bounds;

            if ((bounds.center - origin).sqrMagnitude > rangeSq) { continue; }
            if (!GeometryUtility.TestPlanesAABB(Planes, bounds)) { continue; }

            var celsius = CelsiusOf(entry, air);

            if (celsius < air + MinExcessC) { continue; }

            buffer.SetGlobalFloat(HeatId, celsius);

            var subMeshes = SubMeshCount(renderer);

            for (var i = 0; i < subMeshes; i++)
            {
                buffer.DrawRenderer(renderer, material, i, 0);
            }

            drawn++;
        }

        // Fresh blood, on top: splatter, drips and wounds, each cooling on its own clock.
        ThermalBloodHeat.Draw(buffer, camera, Planes, material, rangeSq);

        if (drawn != _lastDrawn && (drawn == 0 || _lastDrawn <= 0))
        {
            CagLog.Debug($"[WTT-CAG] Heat layer: drawing {drawn} warm object(s) of {Entries.Count} known.");
        }

        _lastDrawn = drawn;
    }

    // ── Temperatures ────────────────────────────────────────────────────────

    private static float CelsiusOf(in Entry entry, float air)
    {
        var source = entry.Source ? entry.Source!.TemperatureCelsio : air;
        var effort = entry.Exertion?.Level ?? 0f;

        // Exertion: warmer skin, and more of that heat makes it out through clothing and gear.
        if (effort > 0.001f)
        {
            source += ExertionHeat.Value * effort;
        }

        return entry.Kind switch
        {
            Kind.Skin => source,
            Kind.Clothing => air + (source - air) * Warmth(ClothingWarmth.Value, effort),
            Kind.Gear => air + (source - air) * Warmth(GearWarmth.Value, effort),
            Kind.Weapon => air + Mathf.Max(0f, source - GameWeaponBaseC) * GameOverheatPerC * BarrelCPerOverheat.Value,
            _ => Mathf.Clamp(source, air, MaxWarmC)
        };
    }

    private static float Warmth(float resting, float effort) => resting + (1f - resting) * 0.3f * effort;

    // Once per frame however many thermal cameras draw.
    private static void StepExertion()
    {
        var now = Time.time;
        var dt = _lastExertionStep < 0f ? 0f : now - _lastExertionStep;

        if (dt <= 0f && _lastExertionStep >= 0f) { return; }

        _lastExertionStep = now;

        foreach (var exertion in Exertions) { exertion.Step(Mathf.Min(dt, 5f)); }
    }

    // For the heat probe: how hard a player has been working, 0 to 1.
    public static float ExertionOf(Player player)
    {
        foreach (var exertion in Exertions)
        {
            if (exertion.Player == player) { return exertion.Level; }
        }

        return 0f;
    }

    // For the heat probe: what this model draws a player at.
    public static string DescribeBody(HotObject? torso)
    {
        var air = AirC;
        var skin = torso ? torso!.TemperatureCelsio : air;

        return $"skin {skin:F1} C, clothing {air + (skin - air) * ClothingWarmth.Value:F1} C, gear {air + (skin - air) * GearWarmth.Value:F1} C (air {air:F1} C)";
    }

    // ── Finding warm objects ────────────────────────────────────────────────

    private static GameWorld? _world;

    private static void Scan()
    {
        Entries.Clear();

        // Exertion carries over between scans for players still here.
        Exertions.RemoveAll(e => !e.Player);
        _weapons = _warm = 0;

        // A new raid: blood from the last one isn't here.
        var world = Singleton<GameWorld>.Instance;

        if (world != _world)
        {
            _world = world;
            ThermalBloodHeat.Clear();
        }

        var me = world?.MainPlayer;
        var myBody = me != null ? me.PlayerBody : null;

        foreach (var body in UnityEngine.Object.FindObjectsByType<PlayerBody>(FindObjectsSortMode.None))
        {
            if (body) { AddBody(body, body == myBody); }
        }

        // Weapon parts and anything else the game marks warm that isn't a body skin.
        foreach (var hot in UnityEngine.Object.FindObjectsByType<HotObject>(FindObjectsSortMode.None))
        {
            if (!hot || hot.GetComponentInParent<LoddedSkin>()) { continue; }

            var renderer = hot.GetComponent<Renderer>();

            if (!IsMesh(renderer)) { continue; }

            var weapon = IsWeaponPart(hot.transform);

            if (weapon) { _weapons++; } else { _warm++; }

            Entries.Add(new Entry(renderer!, weapon ? Kind.Weapon : Kind.Warm, hot));
        }
    }

    public static string ScanSummary => $"{Entries.Count} warm renderers known ({_weapons} weapon parts, {_warm} other warm objects)";

    // Weapon prefabs are named weapon_<maker>_<model>... in every hierarchy that holds them.
    private static bool IsWeaponPart(Transform transform)
    {
        for (var t = transform; t != null; t = t.parent)
        {
            if (t.name.StartsWith("weapon_", System.StringComparison.OrdinalIgnoreCase)) { return true; }
        }

        return false;
    }

    private static void AddBody(PlayerBody body, bool mine)
    {
        HotObject? torso = null;
        var exertion = ExertionFor(body.GetComponentInParent<Player>());

        foreach (var pair in body.BodySkins)
        {
            var skin = pair.Value;

            if (!skin || skin._lods == null || skin._lods.Length == 0) { continue; }

            // The game keeps the temperature on the first LOD; every LOD is drawn at it.
            var hot = skin._lods[0] ? skin._lods[0].GetComponent<HotObject>() : null;

            if (pair.Key == EBodyModelPart.Body) { torso = hot; }

            // In first person only your own hands are in front of you.
            if (mine && pair.Key != EBodyModelPart.Hands) { continue; }

            var kind = pair.Key is EBodyModelPart.Head or EBodyModelPart.Hands ? Kind.Skin : Kind.Clothing;

            foreach (var lod in skin._lods)
            {
                if (!lod) { continue; }

                var renderer = lod.SkinnedMeshRenderer;

                if (IsMesh(renderer)) { Entries.Add(new Entry(renderer, kind, hot, exertion)); }
            }
        }

        if (mine) { return; }

        foreach (var view in body.SlotViews.GetValuesEnumerator())
        {
            if (view == null || IsWeaponSlot(view.EquipmentSlot)) { continue; }

            if (view.Renderers != null)
            {
                foreach (var renderer in view.Renderers)
                {
                    if (IsMesh(renderer)) { Entries.Add(new Entry(renderer, Kind.Gear, torso, exertion)); }
                }
            }

            if (view.Dresses == null) { continue; }

            foreach (var dress in view.Dresses)
            {
                if (!dress) { continue; }

                foreach (var renderer in dress.GetBodyRenderer().Renderers)
                {
                    if (IsMesh(renderer)) { Entries.Add(new Entry(renderer, Kind.Gear, torso, exertion)); }
                }
            }
        }
    }

    private static Exertion? ExertionFor(Player? player)
    {
        if (player == null || !player) { return null; }

        foreach (var exertion in Exertions)
        {
            if (exertion.Player == player) { return exertion; }
        }

        var added = new Exertion(player);
        Exertions.Add(added);

        return added;
    }

    private static bool IsWeaponSlot(EquipmentSlot slot)
    {
        return slot is EquipmentSlot.FirstPrimaryWeapon or EquipmentSlot.SecondPrimaryWeapon or EquipmentSlot.Holster or EquipmentSlot.Scabbard;
    }

    // Meshes only - not particles, trails or additive effects such as muzzle flashes.
    private static bool IsMesh(Renderer? renderer)
    {
        if (!renderer) { return false; }
        if (renderer is not (MeshRenderer or SkinnedMeshRenderer)) { return false; }

        var material = renderer!.sharedMaterial;
        var shader = material ? material!.shader.name : "";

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
}
