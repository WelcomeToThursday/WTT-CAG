using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Content.Thermals.Simulation;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Glass for the thermal model. Window glass, visors, lenses and sight windows are opaque to long-wave
// infrared: a thermal camera sees the glass itself, never what's behind it. The game draws glass as a
// transparent surface, which leaves it out of the depth buffer and lets the scene model look straight
// through it. Here every glass surface is
//
//   1. drawn into an occluder (the nearest glass's eye depth) that the heat layer depth-tests against,
//      so people, weapons, blood and footprints behind glass are hidden; then
//   2. drawn into the temperature image over whatever the scene model put there: mostly the glass's
//      own temperature (near the air), plus a reflection of the sky or the surroundings that grows
//      toward grazing angles (HeatLayer pass GLASS_TEMP).
//
// Glass is found by material: a material or shader whose name says glass, or a transparent material
// on an object named as a window. The level is scanned once per raid, a slice per frame; weapons and
// worn gear are added as the heat layer finds them.
internal static class ThermalGlass
{
    private const int PassDepth = 3;
    private const int PassTemp = 4;
    private const int ScanPerFrame = 1500;
    private const float Emissivity = 0.85f;

    // Metres: glass this close to the camera belongs to the device itself.
    private const float SightOwnGlass = 0.5f;
    private const float GogglesOwnGlass = 0.12f;

    private static readonly int OccluderId = Shader.PropertyToID("_WttOccluder");
    private static readonly int OccluderOnId = Shader.PropertyToID("_WttOccluderOn");
    private static readonly int GlassId = Shader.PropertyToID("_WttGlass");

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };

    private readonly struct Pane(Renderer renderer, int[] subMeshes)
    {
        public readonly Renderer Renderer = renderer;
        public readonly int[] SubMeshes = subMeshes;
    }

    // Who found a pane outside the level scan; each rescans on its own clock.
    public enum Source { Gear, Weapons }

    private static readonly List<Pane> Level = new();
    private static readonly List<Pane>[] Dynamic = { new(), new() };
    private static readonly HashSet<Renderer>[] DynamicSeen = { new(), new() };
    private static readonly List<Pane> Visible = new();
    private static readonly Dictionary<Material, bool> MaterialIsGlass = new();
    private static readonly HashSet<string> Names = new();

    private static GameWorld? _world;
    private static MeshRenderer[]? _pending;
    private static int _pendingIndex;
    private static int _frame = -1;
    private static bool _occluderOn;

    // ── Finding glass ───────────────────────────────────────────────────────

    // Once per frame: start a level scan on a new raid, and carry on with the one in progress.
    private static void StepScan()
    {
        if (_frame == Time.frameCount) { return; }

        _frame = Time.frameCount;

        var world = Singleton<GameWorld>.Instance;

        if (world != _world)
        {
            _world = world;
            Level.Clear();
            foreach (var list in Dynamic) { list.Clear(); }
            foreach (var set in DynamicSeen) { set.Clear(); }
            MaterialIsGlass.Clear();
            Names.Clear();
            _pending = world != null ? UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None) : null;
            _pendingIndex = 0;
        }

        if (_pending == null) { return; }

        var end = Mathf.Min(_pendingIndex + ScanPerFrame, _pending.Length);

        for (; _pendingIndex < end; _pendingIndex++)
        {
            var renderer = _pending[_pendingIndex];

            if (TryPane(renderer, out var pane)) { Level.Add(pane); }
        }

        if (_pendingIndex >= _pending.Length)
        {
            Plugin.logger?.LogInfo($"[WTT-CAG] Thermal glass: {Level.Count} glass surface(s) in the level, by material: {string.Join(", ", Names.Take(12))}{(Names.Count > 12 ? ", ..." : "")}.");
            _pending = null;
        }
    }

    // From the heat layer's scans: weapons (optic lenses, sight windows) and worn gear (visors,
    // goggles, glasses). Each source's list is cleared when that source rescans.
    public static void BeginDynamicScan(Source source)
    {
        Dynamic[(int)source].Clear();
        DynamicSeen[(int)source].Clear();
    }

    public static void Consider(Renderer? renderer, Source source)
    {
        if (!Enabled.Value || !renderer || !DynamicSeen[(int)source].Add(renderer!)) { return; }

        if (TryPane(renderer, out var pane)) { Dynamic[(int)source].Add(pane); }
    }

    public static bool IsGlass(Renderer? renderer)
    {
        if (!renderer) { return false; }

        foreach (var material in renderer!.sharedMaterials)
        {
            if (IsGlassMaterial(material, renderer)) { return true; }
        }

        return false;
    }

    private static bool TryPane(Renderer? renderer, out Pane pane)
    {
        pane = default;

        if (!renderer || renderer is not (MeshRenderer or SkinnedMeshRenderer)) { return false; }

        var materials = renderer!.sharedMaterials;
        List<int>? glass = null;

        for (var i = 0; i < materials.Length; i++)
        {
            if (IsGlassMaterial(materials[i], renderer)) { (glass ??= new List<int>()).Add(i); }
        }

        if (glass == null) { return false; }

        var mesh = renderer switch
        {
            SkinnedMeshRenderer skinned => skinned.sharedMesh,
            _ => renderer.GetComponent<MeshFilter>() is { } filter ? filter.sharedMesh : null
        };

        if (!mesh) { return false; }

        glass.RemoveAll(i => i >= mesh!.subMeshCount);

        if (glass.Count == 0) { return false; }

        pane = new Pane(renderer, glass.ToArray());
        return true;
    }

    private static bool IsGlassMaterial(Material? material, Renderer renderer)
    {
        if (!material) { return false; }

        if (MaterialIsGlass.TryGetValue(material!, out var known)) { return known; }

        var shader = material!.shader ? material.shader.name : "";
        // Lenses and red-dot windows (the collimator's pane) are glass too.
        var glass = Contains(material.name, "glass") || Contains(shader, "glass") || Contains(shader, "collimator")
            || Contains(material.name, "lens") || Contains(shader, "lens");

        // A transparent material on a window: the pane, not the frame.
        if (!glass && material.renderQueue >= 2450 && !Contains(shader, "Particle") && !Contains(shader, "Additive"))
        {
            var name = renderer.gameObject.name;
            glass = Contains(name, "window") || Contains(name, "glass") || Contains(material.name, "window");
        }

        MaterialIsGlass[material] = glass;

        if (glass && Names.Count < 64) { Names.Add($"{material.name} [{shader}]"); }

        return glass;
    }

    private static bool Contains(string text, string word) => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

    // ── Drawing (from ThermalHeatLayer.Draw) ────────────────────────────────

    // Before anything warm is drawn: the occluder. The temperature image is the active target, and is
    // again when this returns.
    public static void DrawOccluders(CommandBuffer buffer, Camera camera, Plane[] planes, Material material, RenderTargetIdentifier heat, int width, int height, float rangeSq)
    {
        _occluderOn = false;
        Visible.Clear();

        if (!Enabled.Value || material.passCount <= PassTemp)
        {
            buffer.SetGlobalFloat(OccluderOnId, 0f);
            return;
        }

        StepScan();

        var origin = camera.transform.position;

        // The device's own glass doesn't block it: a sight's camera sits inside the sight, behind its
        // lenses and window; the goggles' camera sits at the eye, behind the goggles' own lenses.
        var own = camera.gameObject.name == FusionThermalZoneCamera.CameraObjectName ? GogglesOwnGlass : SightOwnGlass;

        Collect(Level, planes, origin, rangeSq, own * own);
        foreach (var list in Dynamic) { Collect(list, planes, origin, rangeSq, own * own); }

        if (Visible.Count == 0)
        {
            buffer.SetGlobalFloat(OccluderOnId, 0f);
            return;
        }

        var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) ? RenderTextureFormat.RFloat : RenderTextureFormat.RHalf;

        buffer.GetTemporaryRT(OccluderId, width, height, 0, FilterMode.Point, format);
        buffer.SetRenderTarget(OccluderId);
        buffer.ClearRenderTarget(false, true, new Color(60000f, 0f, 0f, 0f));
        buffer.SetGlobalFloat(OccluderOnId, 0f);

        foreach (var pane in Visible)
        {
            foreach (var subMesh in pane.SubMeshes) { buffer.DrawRenderer(pane.Renderer, material, subMesh, PassDepth); }
        }

        buffer.SetRenderTarget(heat);
        buffer.SetGlobalTexture(OccluderId, OccluderId);
        buffer.SetGlobalFloat(OccluderOnId, 1f);
        _occluderOn = true;
    }

    // After everything warm: the glass's own temperature over whatever is behind it.
    public static void DrawTemperatures(CommandBuffer buffer, Material material)
    {
        if (!_occluderOn) { return; }

        buffer.SetGlobalVector(GlassId, new Vector4(ThermalWorld.AirC, Emissivity, 0f, 0f));

        foreach (var pane in Visible)
        {
            foreach (var subMesh in pane.SubMeshes) { buffer.DrawRenderer(pane.Renderer, material, subMesh, PassTemp); }
        }

        buffer.SetGlobalFloat(OccluderOnId, 0f);
        buffer.ReleaseTemporaryRT(OccluderId);
        _occluderOn = false;
        Visible.Clear();
    }

    private static void Collect(List<Pane> panes, Plane[] planes, Vector3 origin, float rangeSq, float ownSq)
    {
        foreach (var pane in panes)
        {
            var renderer = pane.Renderer;

            // A broken window is disabled or gone.
            if (!renderer || !renderer.enabled || !renderer.isVisible || !renderer.gameObject.activeInHierarchy) { continue; }

            var bounds = renderer.bounds;

            if ((bounds.center - origin).sqrMagnitude > rangeSq) { continue; }
            if (!GeometryUtility.TestPlanesAABB(planes, bounds)) { continue; }
            if (bounds.SqrDistance(origin) < ownSq) { continue; }

            Visible.Add(pane);
        }
    }

    public static string Describe() => $"{Level.Count} level glass surface(s), {Dynamic[(int)Source.Weapons].Count} on weapons, {Dynamic[(int)Source.Gear].Count} on worn gear";
}
