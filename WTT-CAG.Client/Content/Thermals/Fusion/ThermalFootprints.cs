using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Ground;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Footprints in thermal. The prints themselves are kept by Footprints (Content/Ground), which also
// draws them as visible decals; here each is drawn into the temperature image as a boot sole that
// adds a difference to whatever the scene model says the ground is (HeatLayer pass HEAT_DELTA).
//
//   In snow    the track is what shows, not body heat. A surface open to a clear sky radiates away and
//              sits below the air; the bottom of a print sees less sky, so at night it reads warmer
//              than the snow around it. In sun the print's walls shade its floor, so by day it reads
//              cooler. It fades as new snow fills the print.
//   In leaves  the boot shows the damp layer under the litter, which neither cools at night nor
//              warms in sun as much as the loose leaves: the same signs, smaller.
//   Anywhere   a boot sole leaves a little of its warmth on a cold surface: under a degree to a couple
//              of degrees, gone in about a minute.
internal static class ThermalFootprints
{
    private const int Pass = 2;

    // Share of the sky cooling a print's floor is spared, share of the sun's warming it misses.
    private const float SnowSkyShare = 0.35f;
    private const float SnowSunShare = 0.30f;
    private const float LeafSkyShare = 0.20f;
    private const float LeafSunShare = 0.15f;

    private const float GoneC = 0.1f;

    private static readonly int HeatId = Shader.PropertyToID("_WttHeat");

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> Strength = new() { Default = 1f };

    private static Mesh? _quad;

    // ── Drawing (from ThermalHeatLayer.Draw) ────────────────────────────────

    public static void Draw(CommandBuffer buffer, Camera camera, Plane[] planes, Material material, float rangeSq)
    {
        var prints = Footprints.Prints;

        if (!Enabled.Value || prints.Count == 0 || material.passCount <= Pass) { return; }

        var mesh = Quad();
        var now = UnityEngine.Time.time;
        var eye = camera.transform.position;
        var strength = Strength.Value;

        // The same for every print of a kind right now.
        var snowDelta = SnowSkyShare * ThermalWorld.SkyCoolingC - SnowSunShare * ThermalWorld.SunGainC;
        var leafDelta = LeafSkyShare * ThermalWorld.SkyCoolingC - LeafSunShare * ThermalWorld.SunGainC;
        var scale = new Vector3(Footprints.Width, Footprints.Length, 1f);

        foreach (var print in prints)
        {
            var age = now - print.Time;
            var delta = print.ContactC * Mathf.Exp(-age / Footprints.ContactTau);
            var left = Mathf.Clamp01(print.Remaining);

            delta += print.Surface switch
            {
                Footprints.Surface.Snow => snowDelta * left,
                Footprints.Surface.Leaves => leafDelta * left,
                _ => 0f
            };

            delta *= strength;

            if (Mathf.Abs(delta) < GoneC) { continue; }
            if ((print.Position - eye).sqrMagnitude > rangeSq) { continue; }
            if (!GeometryUtility.TestPlanesAABB(planes, new Bounds(print.Position, Vector3.one * Footprints.Length))) { continue; }

            // The quad faces +Z: lay it on the ground, toe along +Y.
            var rotation = Quaternion.LookRotation(print.Rotation * Vector3.up, print.Rotation * Vector3.forward);
            var position = print.Position + print.Rotation * Vector3.up * 0.01f;
            var mirror = print.Left ? new Vector3(-scale.x, scale.y, 1f) : scale;

            buffer.SetGlobalFloat(HeatId, delta);
            buffer.DrawMesh(mesh, Matrix4x4.TRS(position, rotation, mirror), material, 0, Pass);
        }
    }

    public static int Count => Footprints.Prints.Count;

    // A unit quad in the XY plane, facing +Z: +Y is the toe.
    private static Mesh Quad()
    {
        if (_quad) { return _quad!; }

        _quad = new Mesh
        {
            name = "CAG footprint",
            vertices = [new(-0.5f, -0.5f, 0f), new(0.5f, -0.5f, 0f), new(0.5f, 0.5f, 0f), new(-0.5f, 0.5f, 0f)],
            uv = [new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f)],
            triangles = [0, 1, 2, 0, 2, 3],
            hideFlags = HideFlags.DontSave
        };

        _quad.RecalculateBounds();
        return _quad;
    }
}
