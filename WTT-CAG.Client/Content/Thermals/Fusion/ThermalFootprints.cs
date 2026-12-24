using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Ground;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Footprints in thermal, drawn as a temperature difference on the ground. A snow track sees less sky, so it reads
// warmer than the snow at night and cooler in sun; leaves do the same, less. The boot's own warmth lasts about a
// minute. One mesh, rebuilt only when Footprints.Version changes.
internal static class ThermalFootprints
{
    private const int Pass = 2;

    // Share of the sky cooling a print's floor is spared, share of the sun's warming it misses.
    private const float SnowSkyShare = 0.35f;
    private const float SnowSunShare = 0.30f;
    private const float LeafSkyShare = 0.20f;
    private const float LeafSunShare = 0.15f;

    private const float GoneC = 0.1f;

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> Strength = new() { Default = 1f };

    // Only in a HeatLayer whose footprint pass takes each print's difference from the mesh.
    private const string BatchProperty = "_WttPrintBatch";

    private static readonly List<Vector3> Vertices = new(Footprints.MaxPrints * 4);
    private static readonly List<Vector3> Uvs = new(Footprints.MaxPrints * 4);   // u, v, difference in C
    private static readonly List<int> Triangles = new(Footprints.MaxPrints * 6);

    private static Mesh? _mesh;
    private static int _version = -1;
    private static bool _warned;

    // ── Drawing (from ThermalHeatLayer.Draw) ────────────────────────────────

    public static void Draw(CommandBuffer buffer, Camera camera, Material material, float rangeSq)
    {
        if (!Enabled.Value || Footprints.Prints.Count == 0 || material.passCount <= Pass) { return; }

        if (!material.HasProperty(BatchProperty))
        {
            if (!_warned) { Plugin.logger?.LogWarning("[WTT-CAG] HeatLayer in the bundle is out of date - no footprints in thermal. Rebuild the bundle."); }

            _warned = true;
            return;
        }

        if (_version != Footprints.Version || !_mesh)
        {
            _version = Footprints.Version;
            Rebuild(camera.transform.position, rangeSq);
        }

        if (Vertices.Count > 0) { buffer.DrawMesh(_mesh, Matrix4x4.identity, material, 0, Pass); }
    }

    private static void Rebuild(Vector3 eye, float rangeSq)
    {
        Vertices.Clear();
        Uvs.Clear();
        Triangles.Clear();

        var now = UnityEngine.Time.time;
        var strength = Strength.Value;

        // The same for every print of a kind right now.
        var snowDelta = SnowSkyShare * ThermalWorld.SkyCoolingC - SnowSunShare * ThermalWorld.SunGainC;
        var leafDelta = LeafSkyShare * ThermalWorld.SkyCoolingC - LeafSunShare * ThermalWorld.SunGainC;

        foreach (var print in Footprints.Prints)
        {
            var left = Mathf.Clamp01(print.Remaining);
            var delta = print.ContactC * Mathf.Exp(-(now - print.Time) / Footprints.ContactTau);

            delta += print.Surface switch
            {
                Footprints.Surface.Snow => snowDelta * left,
                Footprints.Surface.Leaves => leafDelta * left,
                _ => 0f
            };

            delta *= strength;

            if (Mathf.Abs(delta) < GoneC) { continue; }
            if ((print.Position - eye).sqrMagnitude > rangeSq) { continue; }

            // Flat on the ground, a centimetre up, heel to toe along v; a left boot is the right one mirrored.
            var centre = print.Position + print.Rotation * new Vector3(0f, 0.01f, 0f);
            var side = print.Rotation * new Vector3(Footprints.Width * (print.Left ? 0.5f : -0.5f), 0f, 0f);
            var toe = print.Rotation * new Vector3(0f, 0f, Footprints.Length * 0.5f);
            var first = Vertices.Count;

            Vertices.Add(centre - side - toe);
            Vertices.Add(centre + side - toe);
            Vertices.Add(centre + side + toe);
            Vertices.Add(centre - side + toe);

            Uvs.Add(new Vector3(0f, 0f, delta));
            Uvs.Add(new Vector3(1f, 0f, delta));
            Uvs.Add(new Vector3(1f, 1f, delta));
            Uvs.Add(new Vector3(0f, 1f, delta));

            Triangles.Add(first);
            Triangles.Add(first + 1);
            Triangles.Add(first + 2);
            Triangles.Add(first);
            Triangles.Add(first + 2);
            Triangles.Add(first + 3);
        }

        if (!_mesh)
        {
            _mesh = new Mesh { name = "CAG footprints", hideFlags = HideFlags.DontSave };
            _mesh.MarkDynamic();
        }

        _mesh!.Clear();
        _mesh.SetVertices(Vertices);
        _mesh.SetUVs(0, Uvs);
        _mesh.SetTriangles(Triangles, 0);
    }

    public static int Count => Footprints.Prints.Count;
}
