using System.Collections.Generic;
using EFT;
using EFT.Visual;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Fresh blood for the thermal model. The game draws blood by colour (dark red), which says nothing
// about its temperature. Here each blood mark is recorded when the game makes it and drawn into the
// temperature image (HeatLayer pass 1, degrees C) as a splat that cools to the air temperature, the
// way a thin film of blood does.
//
//   Splatter  blood thrown onto walls and floors behind a target (Effects.EmitBloodOnEnvironment)
//   Drips     blood under a bleeding player (Effects.EmitBleeding)
//   Wounds    a flesh hit on a player (EffectsCommutator.PlayHitEffect, material Body). Follows the
//             hit bone and stays at the player's own body temperature, so it cools with a corpse.
internal static class ThermalBloodHeat
{
    private const float FreshBloodC = 36f;   // a little under core: it cools in flight
    private const float GoneC = 0.3f;        // this close to the air: gone

    private const int MaxMarks = 160;
    private const int MaxWoundsPerPlayer = 6;
    private const float WoundLifetime = 900f;

    // World radii, scaled by Size.
    private const float SplatterRadius = 0.22f;
    private const float DripRadius = 0.10f;
    private const float WoundRadius = 0.07f;

    private static readonly int HeatId = Shader.PropertyToID("_WttHeat");
    private static readonly int SeedId = Shader.PropertyToID("_WttSeed");

    private enum Kind { Splatter, Drip, Wound }

    private sealed class Mark
    {
        public Kind Kind;
        public float Time;
        public float Seed;
        public float Radius;
        public Vector3 Position;   // world (splatter, drips) or local to Bone (wounds)
        public Vector3 Normal;
        public Transform? Bone;
        public HotObject? Body;    // wounds: the victim's torso temperature
    }

    private static readonly List<Mark> Marks = new();
    private static Mesh? _quad;

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> CoolingTime = new() { Default = 90f };
    public static readonly ThermalSetting<float> Size = new() { Default = 1f };

    // ── Recording (from the blood patches) ──────────────────────────────────

    public static void AddSplatter(Vector3 position, Vector3 normal) => AddSurface(Kind.Splatter, position, normal, SplatterRadius);

    public static void AddDrip(Vector3 position, Vector3 normal) => AddSurface(Kind.Drip, position, normal, DripRadius);

    public static void AddWound(Player victim, Transform bone, Vector3 hitPoint)
    {
        if (!Enabled.Value || !bone) { return; }

        // Keep only the newest few per player.
        var count = 0;

        for (var i = Marks.Count - 1; i >= 0; i--)
        {
            if (Marks[i].Kind == Kind.Wound && Marks[i].Bone && Marks[i].Bone!.IsChildOf(victim.gameObject.transform) && ++count >= MaxWoundsPerPlayer)
            {
                Marks.RemoveAt(i);
            }
        }

        Add(new Mark
        {
            Kind = Kind.Wound,
            Bone = bone,
            Position = bone.InverseTransformPoint(hitPoint),
            Body = TorsoHeat(victim),
            Radius = WoundRadius
        });
    }

    private static void AddSurface(Kind kind, Vector3 position, Vector3 normal, float radius)
    {
        if (!Enabled.Value) { return; }

        Add(new Mark { Kind = kind, Position = position, Normal = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up, Radius = radius });
    }

    private static void Add(Mark mark)
    {
        mark.Time = UnityEngine.Time.time;
        mark.Seed = UnityEngine.Random.Range(0f, 100f);

        if (Marks.Count >= MaxMarks) { Marks.RemoveAt(0); }

        Marks.Add(mark);
    }

    private static HotObject? TorsoHeat(Player victim)
    {
        var body = victim.PlayerBody;

        if (body == null || !body.BodySkins.TryGetValue(EBodyModelPart.Body, out var skin) || !skin) { return null; }

        return skin._lods is { Length: > 0 } && skin._lods[0] ? skin._lods[0].GetComponent<HotObject>() : null;
    }

    // ── Drawing (from ThermalHeatLayer.Draw) ────────────────────────────────

    public static void Draw(CommandBuffer buffer, Camera camera, Plane[] planes, Material material, float rangeSq)
    {
        if (!Enabled.Value || Marks.Count == 0 || material.passCount < 2) { return; }

        var mesh = Quad();
        var now = UnityEngine.Time.time;
        var air = ThermalWorld.AirC;
        var tau = Mathf.Max(CoolingTime.Value, 1f);
        var size = Size.Value;
        var eye = camera.transform.position;

        for (var i = Marks.Count - 1; i >= 0; i--)
        {
            var mark = Marks[i];
            var age = now - mark.Time;
            float celsius;
            Vector3 position;
            Quaternion rotation;

            if (mark.Kind == Kind.Wound)
            {
                // Gone with the body, or after a long time.
                if (!mark.Bone || age > WoundLifetime) { Marks.RemoveAt(i); continue; }

                celsius = mark.Body ? mark.Body!.TemperatureCelsio : FreshBloodC;
                position = mark.Bone!.TransformPoint(mark.Position);

                // Faces the sensor, pulled a few cm towards it so it sits on the body's surface; from
                // behind, the body itself hides it.
                var toEye = eye - position;
                position += toEye.normalized * 0.04f;
                rotation = Quaternion.LookRotation(toEye);
            }
            else
            {
                celsius = air + (FreshBloodC - air) * Mathf.Exp(-age / tau);
                position = mark.Position + mark.Normal * 0.02f;
                rotation = Quaternion.LookRotation(mark.Normal);
            }

            if (Mathf.Abs(celsius - air) < GoneC)
            {
                if (mark.Kind != Kind.Wound) { Marks.RemoveAt(i); }
                continue;
            }

            if ((position - eye).sqrMagnitude > rangeSq) { continue; }

            var radius = mark.Radius * size;

            if (!GeometryUtility.TestPlanesAABB(planes, new Bounds(position, Vector3.one * (radius * 2f)))) { continue; }

            buffer.SetGlobalFloat(HeatId, celsius);
            buffer.SetGlobalFloat(SeedId, mark.Seed);
            buffer.DrawMesh(mesh, Matrix4x4.TRS(position, rotation, Vector3.one * (radius * 2f)), material, 0, 1);
        }
    }

    public static void Clear() => Marks.Clear();

    // A unit quad in the XY plane, facing +Z, centred on the origin.
    private static Mesh Quad()
    {
        if (_quad) { return _quad!; }

        _quad = new Mesh
        {
            name = "CAG heat splat",
            vertices = [new(-0.5f, -0.5f, 0f), new(0.5f, -0.5f, 0f), new(0.5f, 0.5f, 0f), new(-0.5f, 0.5f, 0f)],
            uv = [new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f)],
            triangles = [0, 1, 2, 0, 2, 3],
            hideFlags = HideFlags.DontSave
        };

        _quad.RecalculateBounds();
        return _quad;
    }
}
