using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Content.Thermals.Simulation;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Glass is opaque to long-wave infrared. It hides warm objects behind it and is drawn at its own temperature plus
// a reflection. The level is scanned once per raid, a slice per frame, and grouped by map square for culling.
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

    public readonly struct Pane(Renderer renderer, int[] subMeshes)
    {
        public readonly Renderer Renderer = renderer;
        public readonly int[] SubMeshes = subMeshes;
    }

    private const float CellSize = 48f;

    // A square of the map and the fixed panes in it.
    private sealed class Cell
    {
        public Bounds Bounds;
        public readonly List<(Pane Pane, Bounds Bounds)> Panes = new();
    }

    private static readonly Dictionary<Vector2Int, Cell> CellAt = new();
    private static readonly List<Cell> Cells = new();
    private static readonly List<Pane> Moving = new();
    private static readonly HashSet<List<Pane>> Owned = new();
    private static readonly List<Material> Materials = new();
    private static readonly List<int> GlassSubMeshes = new();
    private static int _fixed;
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
            CellAt.Clear();
            Cells.Clear();
            Moving.Clear();
            _fixed = 0;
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

            if (TryPane(renderer, out var pane)) { AddLevelPane(pane); }
        }

        if (_pendingIndex >= _pending.Length)
        {
            Plugin.logger?.LogInfo($"[WTT-CAG] Thermal glass: {_fixed + Moving.Count} glass surface(s) in the level ({_fixed} fixed in {Cells.Count} squares, {Moving.Count} that can move), by material: {string.Join(", ", Names.Take(12))}{(Names.Count > 12 ? ", ..." : "")}.");
            _pending = null;
        }
    }

    private static void AddLevelPane(in Pane pane)
    {
        var renderer = pane.Renderer;

        if (!renderer.isPartOfStaticBatch)
        {
            var item = renderer.GetComponentInParent<AssetPoolObject>(true);

            // On a weapon or on someone: its owner's list has it.
            if (item && (item is WeaponPrefab || item.GetComponentInParent<PlayerBody>(true) || item.GetComponentInParent<WeaponPrefab>(true))) { return; }

            if (item || CanMove(renderer))
            {
                Moving.Add(pane);
                return;
            }
        }

        var bounds = renderer.bounds;
        var key = new Vector2Int(Mathf.FloorToInt(bounds.center.x / CellSize), Mathf.FloorToInt(bounds.center.z / CellSize));

        if (CellAt.TryGetValue(key, out var cell))
        {
            cell.Bounds.Encapsulate(bounds);
        }
        else
        {
            cell = new Cell { Bounds = bounds };
            CellAt.Add(key, cell);
            Cells.Add(cell);
        }

        cell.Panes.Add((pane, bounds));
        _fixed++;
    }

    private static bool CanMove(Renderer renderer)
    {
        return renderer.GetComponentInParent<WorldInteractiveObject>(true) || renderer.GetComponentInParent<Rigidbody>(true)
            || renderer.GetComponentInParent<Animator>(true) || renderer.GetComponentInParent<Animation>(true);
    }

    // For something that keeps its own list (a weapon: optic lenses and sight windows; worn gear: visors,
    // goggles, glasses). Own lends the list to the drawing, or takes it back.
    public static void AddPane(Renderer? renderer, List<Pane> panes)
    {
        if (TryPane(renderer, out var pane)) { panes.Add(pane); }
    }

    public static void Own(List<Pane> panes, bool lend)
    {
        if (lend) { Owned.Add(panes); }
        else { Owned.Remove(panes); }
    }

    private static bool TryPane(Renderer? renderer, out Pane pane)
    {
        pane = default;

        if (!renderer || renderer is not (MeshRenderer or SkinnedMeshRenderer)) { return false; }

        renderer!.GetSharedMaterials(Materials);
        GlassSubMeshes.Clear();

        for (var i = 0; i < Materials.Count; i++)
        {
            if (IsGlassMaterial(Materials[i], renderer)) { GlassSubMeshes.Add(i); }
        }

        if (GlassSubMeshes.Count == 0) { return false; }

        var mesh = WarmMesh.MeshOf(renderer);

        if (!mesh) { return false; }

        GlassSubMeshes.RemoveAll(i => i >= mesh!.subMeshCount);

        if (GlassSubMeshes.Count == 0) { return false; }

        pane = new Pane(renderer, GlassSubMeshes.ToArray());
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
    public static void DrawOccluders(CommandBuffer buffer, Camera camera, Plane[] planes, Material material, RenderTargetIdentifier heat, int width, int height, float rangeSq, bool goggles)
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
        var own = goggles ? GogglesOwnGlass : SightOwnGlass;

        CollectLevel(planes, origin, rangeSq, own * own);
        Collect(Moving, planes, origin, rangeSq, own * own);
        foreach (var panes in Owned) { Collect(panes, planes, origin, rangeSq, own * own); }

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

    // Fixed panes never move, so where they are is known without asking the game: a square of the map
    // first, then the pane, and only a pane in view is asked whether it is still there.
    private static void CollectLevel(Plane[] planes, Vector3 origin, float rangeSq, float ownSq)
    {
        foreach (var cell in Cells)
        {
            if (cell.Bounds.SqrDistance(origin) > rangeSq || !GeometryUtility.TestPlanesAABB(planes, cell.Bounds)) { continue; }

            foreach (var (pane, bounds) in cell.Panes)
            {
                if ((bounds.center - origin).sqrMagnitude > rangeSq || !GeometryUtility.TestPlanesAABB(planes, bounds)) { continue; }
                if (bounds.SqrDistance(origin) < ownSq) { continue; }

                // A broken window is disabled or gone.
                if (ThermalHeatLayer.IsDrawn(pane.Renderer)) { Visible.Add(pane); }
            }
        }
    }

    private static void Collect(List<Pane> panes, Plane[] planes, Vector3 origin, float rangeSq, float ownSq)
    {
        foreach (var pane in panes)
        {
            var renderer = pane.Renderer;

            // A broken window is disabled or gone; your own goggle's lenses are shadows-only.
            if (!ThermalHeatLayer.IsDrawn(renderer)) { continue; }

            var bounds = renderer.bounds;

            if ((bounds.center - origin).sqrMagnitude > rangeSq) { continue; }
            if (!GeometryUtility.TestPlanesAABB(planes, bounds)) { continue; }
            if (bounds.SqrDistance(origin) < ownSq) { continue; }

            Visible.Add(pane);
        }
    }

    public static string Describe()
    {
        var owned = 0;
        foreach (var panes in Owned) { owned += panes.Count; }

        return $"{_fixed} fixed and {Moving.Count} movable level glass surface(s), {owned} on weapons and worn gear";
    }
}
