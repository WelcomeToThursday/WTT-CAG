using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.AssetsManager;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Draws warm objects (skin, clothing, gear, weapons) into the temperature image in degrees C, depth-tested so walls
// hide them. Each body keeps its own mesh list, rebuilt only when the game changes it (BodyChanged), and warm
// objects report themselves (HotObjectAwakePatch): nothing is searched for.
internal static class ThermalHeatLayer
{
    private const float MaxWarmC = 500f;
    private const float ExertionInterval = 0.25f;

    // Bodies listed in one frame at most, so walking into a crowd is spread over a few frames.
    private const int BuildsPerFrame = 4;

    // Less than this above the air: nothing to add to what the scene model already shows.
    private const float MinExcessC = 0.3f;

    private static readonly int HeatId = Shader.PropertyToID("_WttHeat");
    private static readonly int ExcessId = Shader.PropertyToID("_WttHeatExcess");
    private static readonly int DirId = Shader.PropertyToID("_WttHeatDir");
    private static readonly int SlackId = Shader.PropertyToID("_WttDepthSlack");

    // Bodies: the gap between two LODs of one mesh.
    private static readonly Vector4 BodySlack = new(0.02f, 0.08f, 0f, 0f);

    private enum Kind { Skin, Clothing, Gear, Warm }

    private readonly struct Entry(Renderer renderer, Kind kind, HotObject? source)
    {
        public readonly Renderer Renderer = renderer;
        public readonly Kind Kind = kind;
        public readonly HotObject? Source = source;
        public readonly int SubMeshes = WarmMesh.SubMeshes(renderer);
    }

    // One body and everything warm on it.
    private sealed class Body
    {
        public readonly List<Entry> Entries = new();
        public readonly List<ThermalGlass.Pane> Glass = new();
        public Exertion? Exertion;
        public bool Dirty = true;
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

    private static float _lastExertionStep = -1f;

    private static readonly Dictionary<PlayerBody, Body> Bodies = new();
    private static readonly List<Entry> Warm = new();
    private static readonly List<HotObject> NewHotObjects = new();
    private static readonly List<PlayerBody> Gone = new();
    private static readonly HashSet<Renderer> Listed = new();
    private static readonly Plane[] Planes = new Plane[6];
    private static bool _bodiesDirty;
    private static int _lastDrawn = -1;

    // ── Settings ────────────────────────────────────────────────────────────

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    // Shares of the gap between air and core temperature that reach the surface. Bare skin: about 31 C
    // in 15 C air, 25 C in -8 C. Clothing is insulation, so its outside sits nearer the air.
    public static readonly ThermalSetting<float> SkinWarmth = new() { Default = 0.75f };
    public static readonly ThermalSetting<float> ClothingWarmth = new() { Default = 0.4f };
    public static readonly ThermalSetting<float> GearWarmth = new() { Default = 0.25f };
    public static readonly ThermalSetting<float> BarrelCPerOverheat = new() { Default = 2.5f };
    public static readonly ThermalSetting<float> Range = new() { Default = 600f };
    public static readonly ThermalSetting<float> ExertionHeat = new() { Default = 2.5f };

    public static float AirC => ThermalWorld.AirC;

    // ── Per thermal frame ───────────────────────────────────────────────────

    // Appends to the thermal model's buffer; the temperature image (heat) is the active target.
    public static void Draw(CommandBuffer buffer, Camera camera, Material material, RenderTargetIdentifier heat, int width, int height, bool goggles)
    {
        Sync();
        ThermalWeaponHeat.Sync();

        GeometryUtility.CalculateFrustumPlanes(camera, Planes);

        var rangeSqAll = Range.Value * Range.Value;

        buffer.SetGlobalVector(SlackId, BodySlack);
        buffer.SetGlobalFloat(ExcessId, 0f);
        buffer.SetGlobalVector(DirId, Vector4.zero);

        // Glass first: everything warm behind it is hidden, then the glass is drawn over it last.
        ThermalGlass.DrawOccluders(buffer, camera, Planes, material, heat, width, height, rangeSqAll, goggles);

        // Footprints: differences on the ground, under anything standing on them.
        ThermalFootprints.Draw(buffer, camera, material, rangeSqAll);

        if (Enabled.Value) { DrawWarm(buffer, camera, material); }

        ThermalGlass.DrawTemperatures(buffer, material);
    }

    private static void DrawWarm(CommandBuffer buffer, Camera camera, Material material)
    {
        var origin = camera.transform.position;
        var rangeSq = Range.Value * Range.Value;
        var air = AirC;
        var drawn = 0;

        StepExertion();

        buffer.SetGlobalVector(SlackId, BodySlack);
        buffer.SetGlobalFloat(ExcessId, 0f);
        buffer.SetGlobalVector(DirId, Vector4.zero);

        foreach (var pair in Bodies)
        {
            if (!pair.Key) { _bodiesDirty = true; continue; }

            drawn += DrawEntries(buffer, material, pair.Value.Entries, pair.Value.Exertion?.Level ?? 0f, origin, rangeSq, air);
        }

        drawn += DrawEntries(buffer, material, Warm, 0f, origin, rangeSq, air);

        // Weapons: one heat state each, shared out to every part, the barrel along its bore.
        ThermalWeaponHeat.Draw(buffer, Planes, material, origin, rangeSq, air, BodySlack);

        // Fresh blood, on top: splatter, drips and wounds, each cooling on its own clock.
        ThermalBloodHeat.Draw(buffer, camera, Planes, material, rangeSq);

        if (drawn != _lastDrawn && (drawn == 0 || _lastDrawn <= 0))
        {
            CagLog.Debug($"[WTT-CAG] Heat layer: drawing {drawn} warm object(s) on {Bodies.Count} bodies.");
        }

        _lastDrawn = drawn;
    }

    private static int DrawEntries(CommandBuffer buffer, Material material, List<Entry> entries, float effort, Vector3 origin, float rangeSq, float air)
    {
        var drawn = 0;

        foreach (var entry in entries)
        {
            var renderer = entry.Renderer;

            if (!IsDrawn(renderer)) { continue; }

            var bounds = renderer.bounds;

            if ((bounds.center - origin).sqrMagnitude > rangeSq) { continue; }
            if (!GeometryUtility.TestPlanesAABB(Planes, bounds)) { continue; }

            var celsius = CelsiusOf(entry, effort, air);

            if (celsius < air + MinExcessC) { continue; }

            buffer.SetGlobalFloat(HeatId, celsius);

            for (var i = 0; i < entry.SubMeshes; i++) { buffer.DrawRenderer(renderer, material, i, 0); }

            drawn++;
        }

        return drawn;
    }

    // ── Temperatures ────────────────────────────────────────────────────────

    private static float CelsiusOf(in Entry entry, float effort, float air)
    {
        var source = entry.Source ? entry.Source!.TemperatureCelsio : air;

        // Exertion: warmer skin, and more of that heat makes it out through clothing and gear.
        if (effort > 0.001f)
        {
            source += ExertionHeat.Value * effort;
        }

        return entry.Kind switch
        {
            Kind.Skin => air + (source - air) * Warmth(SkinWarmth.Value, effort),
            Kind.Clothing => air + (source - air) * Warmth(ClothingWarmth.Value, effort),
            Kind.Gear => air + (source - air) * Warmth(GearWarmth.Value, effort),
            _ => Mathf.Clamp(source, air, MaxWarmC)
        };
    }

    private static float Warmth(float resting, float effort) => resting + (1f - resting) * 0.3f * effort;

    // Whether the game draws this renderer; CommandBuffer.DrawRenderer doesn't check. ShadowsOnly is how your own helmet
    // is kept out of first person, and isVisible is true for those too because of their shadow.
    public static bool IsDrawn(Renderer? renderer)
    {
        // isVisible first: it turns most of them away in one call.
        return renderer && renderer!.isVisible && renderer.enabled && !renderer.forceRenderingOff
            && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly && renderer.gameObject.activeInHierarchy;
    }

    // A few times a second however many thermal cameras draw.
    private static void StepExertion()
    {
        var now = Time.time;
        var dt = _lastExertionStep < 0f ? 0f : now - _lastExertionStep;

        if (dt >= 0f && dt < ExertionInterval && _lastExertionStep >= 0f) { return; }

        _lastExertionStep = now;

        foreach (var body in Bodies.Values) { body.Exertion?.Step(Mathf.Clamp(dt, 0f, 5f)); }
    }

    // For the heat probe: how hard a player has been working, 0 to 1.
    public static float ExertionOf(Player player)
    {
        return player.PlayerBody && Bodies.TryGetValue(player.PlayerBody, out var body) ? body.Exertion?.Level ?? 0f : 0f;
    }

    // For the heat probe: what this model draws a player at.
    public static string DescribeBody(HotObject? torso)
    {
        var air = AirC;
        var core = torso ? torso!.TemperatureCelsio : air;

        return $"skin {air + (core - air) * SkinWarmth.Value:F1} C, clothing {air + (core - air) * ClothingWarmth.Value:F1} C, gear {air + (core - air) * GearWarmth.Value:F1} C (core {core:F1} C, air {air:F1} C)";
    }

    // ── Keeping up with the game ────────────────────────────────────────────

    // From the body patches: a new body, or something on it was put on, taken off or swapped.
    public static void BodyChanged(PlayerBody? body)
    {
        if (!body) { return; }

        if (Bodies.TryGetValue(body!, out var known)) { known.Dirty = true; }
        else { Bodies.Add(body!, new Body()); }

        _bodiesDirty = true;

        // Menus make and drop bodies too, with no thermal camera to tidy up after them.
        if (Bodies.Count > 128) { RemoveGone(); }
    }

    // From HotObjectAwakePatch: the game made something that can be warm. What it is part of isn't
    // settled yet, so that is looked at when it is first needed.
    public static void HotObjectMade(HotObject hot)
    {
        if (NewHotObjects.Count >= 4096) { SortNewHotObjects(); }

        NewHotObjects.Add(hot);
    }

    private static GameWorld? _world;
    private static Player? _me;

    private static void Sync()
    {
        var world = Singleton<GameWorld>.Instance;
        var me = world != null ? world.MainPlayer : null;

        // A new raid: blood from the last one isn't here.
        if (world != _world)
        {
            _world = world;
            ThermalBloodHeat.Clear();
            Warm.RemoveAll(entry => !entry.Renderer);
        }

        // You are drawn differently from everyone else (only your hands), so which body is yours matters.
        if (me != _me)
        {
            _me = me;
            foreach (var body in Bodies.Values) { body.Dirty = true; }
            _bodiesDirty = true;
        }

        if (NewHotObjects.Count > 0) { SortNewHotObjects(); }
        if (!_bodiesDirty) { return; }

        RemoveGone();

        var mine = me != null ? me.PlayerBody : null;
        var builds = 0;
        _bodiesDirty = false;

        foreach (var pair in Bodies)
        {
            if (!pair.Value.Dirty) { continue; }

            if (builds++ >= BuildsPerFrame) { _bodiesDirty = true; break; }

            Build(pair.Key, pair.Value, pair.Key == mine);
        }
    }

    private static void RemoveGone()
    {
        foreach (var pair in Bodies)
        {
            if (!pair.Key) { Gone.Add(pair.Key); ThermalGlass.Own(pair.Value.Glass, false); }
        }

        foreach (var body in Gone) { Bodies.Remove(body); }

        Gone.Clear();
    }

    // Things the game marks warm that are neither a body's skin nor part of an item. Weapons are
    // ThermalWeaponHeat's, part by part; a loose barrel is as cold as what it lies on (the game leaves it
    // at 29 C).
    private static void SortNewHotObjects()
    {
        foreach (var hot in NewHotObjects)
        {
            if (!hot || hot.GetComponentInParent<LoddedSkin>(true) || hot.GetComponentInParent<AssetPoolObject>(true)) { continue; }

            if (hot.TryGetComponent<Renderer>(out var renderer) && WarmMesh.Is(renderer)) { Warm.Add(new Entry(renderer, Kind.Warm, hot)); }
        }

        NewHotObjects.Clear();
    }

    public static string ScanSummary
    {
        get
        {
            var renderers = Warm.Count;
            foreach (var body in Bodies.Values) { renderers += body.Entries.Count; }

            return $"{renderers} warm renderers known on {Bodies.Count} bodies ({Warm.Count} other warm objects); {ThermalWeaponHeat.Describe()}; {ThermalGlass.Describe()}; {ThermalFootprints.Count} footprint(s)";
        }
    }

    private static void Build(PlayerBody source, Body body, bool mine)
    {
        body.Dirty = false;
        body.Entries.Clear();
        body.Glass.Clear();
        Listed.Clear();

        var player = source.GetComponentInParent<Player>(true);

        // How hard someone has been working carries over when their gear changes.
        if (!player) { body.Exertion = null; }
        else if (body.Exertion == null || body.Exertion.Player != player) { body.Exertion = new Exertion(player); }

        HotObject? torso = null;

        foreach (var pair in source.BodySkins)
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
                if (lod) { AddEntry(body, lod.SkinnedMeshRenderer, kind, hot); }
            }
        }

        if (!mine)
        {
            foreach (var view in source.SlotViews.GetValuesEnumerator())
            {
                if (view == null || IsWeaponSlot(view.EquipmentSlot)) { continue; }

                AddGear(body, view.Renderers, torso);

                if (view.Dresses == null) { continue; }

                foreach (var dress in view.Dresses)
                {
                    if (dress) { AddGear(body, dress.GetBodyRenderer().Renderers, torso); }
                }
            }
        }

        ThermalGlass.Own(body.Glass, body.Glass.Count > 0);
    }

    // The game lists some meshes twice (as the item's and as the dress's): each is drawn once.
    private static void AddGear(Body body, Renderer[]? renderers, HotObject? torso)
    {
        if (renderers == null) { return; }

        foreach (var renderer in renderers)
        {
            if (AddEntry(body, renderer, Kind.Gear, torso)) { ThermalGlass.AddPane(renderer, body.Glass); }
        }
    }

    private static bool AddEntry(Body body, Renderer? renderer, Kind kind, HotObject? source)
    {
        if (!renderer || !Listed.Add(renderer!)) { return false; }

        if (WarmMesh.Is(renderer)) { body.Entries.Add(new Entry(renderer!, kind, source)); }

        return true;
    }

    private static bool IsWeaponSlot(EquipmentSlot slot)
    {
        return slot is EquipmentSlot.FirstPrimaryWeapon or EquipmentSlot.SecondPrimaryWeapon or EquipmentSlot.Holster or EquipmentSlot.Scabbard;
    }
}
