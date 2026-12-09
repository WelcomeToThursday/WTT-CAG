using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// The goggles' own heat model. After the game renders its thermal image, the goggle's thermal camera
// redraws warm objects into it with HeatLayer.shader at temperatures worked out here:
//
//   skin (head, hands)       the body temperature the game keeps on each player (HotObject, °C);
//                            corpses cool through CorpseCooling
//   clothing (body, legs)    between ambient and skin, by Clothing Warmth
//   worn gear                between ambient and skin, by Gear Warmth
//   weapon barrels and other parts the game marks warm: ambient plus the weapon's overheat
//
// The game's own value only depends on texture colour (red x a factor), gives worn gear no heat, and
// raises a barrel by about 4.5 °C at 100% overheat, so none of those read reliably. This layer can
// only raise a pixel (BlendOp Max) and is depth-tested against the scene, so walls still hide people.
//
// Cost: a scan for players and warm parts every ScanInterval seconds, then each sensor frame one
// unlit redraw of the visible warm meshes inside Range, at the sensor's resolution.
internal static class ThermalHeatLayer
{
    private const float ScanInterval = 2f;

    // The game stores weapon heat as 30 °C + overheat% x 10/220 (HotObject.ConvertHeat2Celsio).
    private const float GameWeaponBaseC = 30f;
    private const float GameOverheatPerC = 22f;

    // Skin at body temperature draws at SkinHeat; anything hotter climbs to 1 by HotC.
    private const float BodyC = 37f;
    private const float SkinHeat = 0.9f;
    private const float HotC = 60f;

    private static readonly int HeatId = Shader.PropertyToID("_WttHeat");

    private enum Kind { Skin, Clothing, Gear, Metal }

    private readonly struct Entry(Renderer renderer, Kind kind, HotObject? source)
    {
        public readonly Renderer Renderer = renderer;
        public readonly Kind Kind = kind;
        public readonly HotObject? Source = source;
    }

    private static readonly List<Entry> Entries = new();
    private static readonly Plane[] Planes = new Plane[6];
    private static float _nextScan;
    private static int _lastDrawn = -1;

    // ── Settings ────────────────────────────────────────────────────────────

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> AmbientC = new() { Default = 15f };
    public static readonly ThermalSetting<float> ClothingWarmth = new() { Default = 0.7f };
    public static readonly ThermalSetting<float> GearWarmth = new() { Default = 0.45f };
    public static readonly ThermalSetting<float> BarrelCPerOverheat = new() { Default = 2.5f };
    public static readonly ThermalSetting<float> Range = new() { Default = 300f };

    public static bool Available => ThermalAssets.HeatLayerMaterial;

    // ── Per sensor frame ────────────────────────────────────────────────────

    // Refills the command buffer the thermal camera runs right after its thermal render.
    public static void Fill(CommandBuffer buffer, Camera camera)
    {
        buffer.Clear();

        var material = ThermalAssets.HeatLayerMaterial;

        if (!Enabled.Value || !material) { return; }

        if (Time.unscaledTime >= _nextScan)
        {
            _nextScan = Time.unscaledTime + ScanInterval;
            Scan();
        }

        GeometryUtility.CalculateFrustumPlanes(camera, Planes);

        var origin = camera.transform.position;
        var rangeSq = Range.Value * Range.Value;
        var drawn = 0;

        foreach (var entry in Entries)
        {
            var renderer = entry.Renderer;

            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) { continue; }

            var bounds = renderer.bounds;

            if ((bounds.center - origin).sqrMagnitude > rangeSq) { continue; }
            if (!GeometryUtility.TestPlanesAABB(Planes, bounds)) { continue; }

            var heat = HeatOf(entry);

            if (heat <= 0.001f) { continue; }

            buffer.SetGlobalFloat(HeatId, heat);

            var subMeshes = SubMeshCount(renderer);

            for (var i = 0; i < subMeshes; i++)
            {
                buffer.DrawRenderer(renderer, material, i, 0);
            }

            drawn++;
        }

        // Fresh blood, on top: splatter, drips and wounds, each cooling on its own clock.
        ThermalBloodHeat.Draw(buffer, camera, Planes, material!, rangeSq);

        if (drawn != _lastDrawn && (drawn == 0 || _lastDrawn <= 0))
        {
            CagLog.Debug($"[WTT-CAG] Heat layer: drawing {drawn} warm object(s) of {Entries.Count} known.");
        }

        _lastDrawn = drawn;
    }

    // ── Temperatures ────────────────────────────────────────────────────────

    private static float HeatOf(in Entry entry)
    {
        var ambient = AmbientC.Value;
        var source = entry.Source ? entry.Source!.TemperatureCelsio : ambient;

        var celsius = entry.Kind switch
        {
            Kind.Skin => source,
            Kind.Clothing => ambient + (source - ambient) * ClothingWarmth.Value,
            Kind.Gear => ambient + (source - ambient) * GearWarmth.Value,
            _ => ambient + Mathf.Max(0f, source - GameWeaponBaseC) * GameOverheatPerC * BarrelCPerOverheat.Value
        };

        return HeatForCelsius(celsius, ambient);
    }

    // 0 at ambient, SkinHeat at body temperature, 1 at HotC and above.
    public static float HeatForCelsius(float celsius, float ambient)
    {
        if (celsius <= BodyC)
        {
            return SkinHeat * Mathf.Clamp01((celsius - ambient) / Mathf.Max(BodyC - ambient, 1f));
        }

        return Mathf.Lerp(SkinHeat, 1f, Mathf.Clamp01((celsius - BodyC) / (HotC - BodyC)));
    }

    // ── Finding warm objects ────────────────────────────────────────────────

    private static GameWorld? _world;

    private static void Scan()
    {
        Entries.Clear();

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

            Entries.Add(new Entry(renderer!, Kind.Metal, hot));
        }
    }

    private static void AddBody(PlayerBody body, bool mine)
    {
        HotObject? torso = null;

        foreach (var pair in body.BodySkins)
        {
            var skin = pair.Value;

            if (!skin || skin._lods == null || skin._lods.Length == 0) { continue; }

            // The most detailed LOD only: LODs overlap, and redrawing one is enough for the depth test.
            var lod = skin._lods[0];

            if (!lod) { continue; }

            var hot = lod.GetComponent<HotObject>();

            if (pair.Key == EBodyModelPart.Body) { torso = hot; }

            // In first person only your own hands are in front of you.
            if (mine && pair.Key != EBodyModelPart.Hands) { continue; }

            var renderer = lod.SkinnedMeshRenderer;

            if (!IsMesh(renderer)) { continue; }

            var kind = pair.Key is EBodyModelPart.Head or EBodyModelPart.Hands ? Kind.Skin : Kind.Clothing;
            Entries.Add(new Entry(renderer, kind, hot));
        }

        if (mine) { return; }

        foreach (var view in body.SlotViews.GetValuesEnumerator())
        {
            if (view == null || IsWeaponSlot(view.EquipmentSlot)) { continue; }

            if (view.Model)
            {
                foreach (var renderer in FirstLod(view.Model!, view.Renderers))
                {
                    if (IsMesh(renderer)) { Entries.Add(new Entry(renderer, Kind.Gear, torso)); }
                }
            }

            if (view.Dresses == null) { continue; }

            foreach (var dress in view.Dresses)
            {
                if (!dress) { continue; }

                foreach (var renderer in dress.GetBodyRenderer().Renderers)
                {
                    if (IsMesh(renderer)) { Entries.Add(new Entry(renderer, Kind.Gear, torso)); }
                }
            }
        }
    }

    // A model with a LODGroup: its first LOD. Otherwise every renderer the slot found.
    private static IEnumerable<Renderer> FirstLod(GameObject model, Renderer[] all)
    {
        var group = model.GetComponentInChildren<LODGroup>();
        var lods = group ? group!.GetLODs() : null;

        return lods is { Length: > 0 } ? lods[0].renderers : all;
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
