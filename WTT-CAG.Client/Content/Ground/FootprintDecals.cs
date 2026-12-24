using System.Collections.Generic;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Ground;

// Draws Footprints as screen-space decals (FootprintDecal.shader) on the head camera and the optic
// camera: one command buffer each at BeforeLighting, so after the game's snow (BeforeReflections) has
// been written into the G-buffer and before anything is lit: one instanced draw of the prints near you.
// The buffer is only filled again when the prints have changed (Footprints.Version).
internal static class FootprintDecals
{
    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> DrawDistance = new() { Default = 80f };

    private const CameraEvent Event = CameraEvent.BeforeLighting;
    private const int MaxInstances = 1023;

    // The box around a print: the sole plus a margin, and 16 cm through the ground.
    public static readonly Vector3 BoxScale = new(Footprints.Width * 1.5f, 0.16f, Footprints.Length * 1.25f);

    private static readonly int PrintId = Shader.PropertyToID("_Print");
    private static readonly int Print2Id = Shader.PropertyToID("_Print2");

    private sealed class View(CommandBuffer buffer)
    {
        public readonly CommandBuffer Buffer = buffer;
        public int Version = -1;   // of the prints in the buffer; -1: empty
    }

    private static readonly Dictionary<Camera, View> Views = new();
    private static readonly List<Camera> Gone = new();
    private static readonly Matrix4x4[] Matrices = new Matrix4x4[MaxInstances];
    private static readonly Vector4[] Params = new Vector4[MaxInstances];
    private static readonly Vector4[] Params2 = new Vector4[MaxInstances];
    private static readonly RenderTargetIdentifier[] Targets = { BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.GBuffer2 };

    private static MaterialPropertyBlock? _block;
    private static Mesh? _cube;
    private static bool _installed;
    private static bool _loggedMode;

    public static void Install()
    {
        if (_installed) { return; }

        _installed = true;
        Camera.onPreCull += OnPreCull;
    }

    private static void OnPreCull(Camera camera)
    {
        try
        {
            Draw(camera);
        }
        catch (System.Exception e)
        {
            Plugin.logger?.LogWarning($"[WTT-CAG] Footprints: drawing failed, turned off for this session: {e.Message}");
            Camera.onPreCull -= OnPreCull;
        }
    }

    private static void Draw(Camera camera)
    {
        if (!IsGameView(camera)) { return; }

        var material = ThermalAssets.FootprintMaterial;
        var view = ViewFor(camera);
        var buffer = view.Buffer;

        if (!Enabled.Value || !Footprints.Enabled.Value || !material || Footprints.Prints.Count == 0
            || camera.actualRenderingPath != RenderingPath.DeferredShading)
        {
            if (view.Version >= 0) { buffer.Clear(); }

            view.Version = -1;
            return;
        }

        if (view.Version == Footprints.Version) { return; }

        view.Version = Footprints.Version;
        buffer.Clear();

        var eye = camera.transform.position;
        var rangeSq = DrawDistance.Value * DrawDistance.Value;
        var count = 0;

        foreach (var print in Footprints.Prints)
        {
            if (print.Surface == Footprints.Surface.Hard || print.Remaining <= 0.01f) { continue; }
            if ((print.Position - eye).sqrMagnitude > rangeSq) { continue; }

            Matrices[count] = print.Box;
            Params[count] = new Vector4((float)print.Surface - 1f, Mathf.Clamp01(print.Remaining), print.Softness, print.Left ? -1f : 1f);
            Params2[count] = new Vector4(print.DepthM, Wet(print), 0f, 0f);

            if (++count == MaxInstances) { break; }
        }

        if (count == 0) { return; }

        _block ??= new MaterialPropertyBlock();

        buffer.SetRenderTarget(Targets, BuiltinRenderTextureType.CameraTarget);

        if (material!.enableInstancing && SystemInfo.supportsInstancing)
        {
            _block.Clear();
            _block.SetVectorArray(PrintId, Params);
            _block.SetVectorArray(Print2Id, Params2);
            buffer.DrawMeshInstanced(Cube(), 0, material, 0, Matrices, count, _block);
            LogMode("instanced");
            return;
        }

        // Without instancing: one draw a print (the block is copied into the buffer at each call).
        for (var i = 0; i < count; i++)
        {
            _block.Clear();
            _block.SetVector(PrintId, Params[i]);
            _block.SetVector(Print2Id, Params2[i]);
            buffer.DrawMesh(Cube(), Matrices[i], material, 0, 0, _block);
        }

        LogMode("one draw per print (no GPU instancing)");
    }

    // Snow thawing (above 0 C) darkens; leaves and soil are damp.
    private static float Wet(Footprints.Print print) => print.Surface switch
    {
        Footprints.Surface.Snow => Footprints.AirC > 0f ? Mathf.Clamp01(Footprints.ThawDegreeHours / 2f + 0.3f) : 0f,
        Footprints.Surface.Leaves => 0.5f,
        _ => 1f
    };

    // The view the player sees: the head camera and the scope camera, as the game's snow uses.
    private static bool IsGameView(Camera camera)
    {
        var manager = CameraManager.Instance;

        if (manager == null) { return false; }

        return camera == manager.Camera || (manager.OpticCameraManager != null && camera == manager.OpticCameraManager.Camera);
    }

    private static View ViewFor(Camera camera)
    {
        if (Views.TryGetValue(camera, out var view)) { return view; }

        // Drop the buffers of cameras that are gone (a raid ended).
        foreach (var known in Views)
        {
            if (known.Key) { continue; }

            known.Value.Buffer.Release();
            Gone.Add(known.Key);
        }

        foreach (var known in Gone) { Views.Remove(known); }

        Gone.Clear();

        view = new View(new CommandBuffer { name = "WTT-CAG Footprints" });
        camera.AddCommandBuffer(Event, view.Buffer);
        Views[camera] = view;

        return view;
    }

    private static Mesh Cube()
    {
        if (_cube) { return _cube!; }

        var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
        _cube = primitive.GetComponent<MeshFilter>().sharedMesh;
        Object.DestroyImmediate(primitive);

        return _cube;
    }

    private static void LogMode(string mode)
    {
        if (_loggedMode) { return; }

        _loggedMode = true;
        CagLog.Info($"[WTT-CAG] Footprints: drawing as decals, {mode}.");
    }
}
