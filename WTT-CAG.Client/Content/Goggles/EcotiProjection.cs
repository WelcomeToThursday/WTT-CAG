using BSG.CameraEffects;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Compat;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Goggles;

// Safran ECOTI: a clip-on thermal in front of one objective. It sees the scene with its own sensor, just
// above the objective, and shines the picture into that objective as a collimated 30 degree circle. To
// the tube it is simply more light, so the picture:
//
//   - shows in the tube's own phosphor colour, with its grain and bloom;
//   - rides on the tube's automatic gain: bold on a dark night, washed out in a lit room;
//   - can only add light, never darken: Black Hot lifts the whole circle and leaves people darker in it;
//   - covers the middle 30 of the tube's 40 degrees, in the tube it is mounted on and no other;
//   - lines up with the world at a distance and shifts a little up close, because its sensor sits beside
//     the objective rather than in it.
//
// All of that is Borkel's renderer's doing: CAG hands him the picture as light into that tube
// (SetInjectionTexture / SetLensInjection in his external API). Without the API there is no ECOTI picture.
//
// The picture comes from the goggles' thermal camera (FusionThermalZoneCamera), run for the ECOTI by its
// own device profile, or by the SkeetIR's when an ECOTI is on that goggle's PVS-14.
internal static class EcotiProjection
{
    private const string InjectPassName = "FUSION_GOGGLE_INJECT";
    private const CameraEvent Event = CameraEvent.BeforeImageEffects;

    private const float DisplayDegrees = 30f;
    private const float TubeDegrees = 40f;

    // The display circle against the tube's.
    private static readonly float RadiusFraction = Mathf.Tan(DisplayDegrees * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(TubeDegrees * 0.5f * Mathf.Deg2Rad);

    // The display's own edge, in optic texture heights: crisp, not feathered.
    private const float EdgeSoftness = 0.006f;

    // Sensor against the objective it is mounted on, from the model: x right, y up, z forward, metres.
    public static readonly Vector3 SensorOffset = new(0f, 0.022f, 0.06f);

    // Light of a full-white pixel, in the tube's input units (scene brightness, before gain).
    public static readonly ThermalSetting<float> Brightness = new() { Default = 0.1f };

    // Scene light that still gets into the objective past the ECOTI's combiner, on or off. An estimate.
    public static readonly ThermalSetting<float> Transmission = new() { Default = 0.85f };

    // Outlines are a pixel or two wide and leave the rest of the circle dark, so they are driven harder.
    private const float OutlineBoost = 3f;
    private const int OutlineRenderMode = 2;

    private static readonly int InjectUvScaleId = Shader.PropertyToID("_InjectUvScale");
    private static readonly int InjectHudTexId = Shader.PropertyToID("_InjectHudTex");
    private static readonly int InjectHudGainId = Shader.PropertyToID("_InjectHudGain");
    private static readonly int InjectHudAspectId = Shader.PropertyToID("_InjectHudAspect");
    private static readonly int InjectHudCirclesId = Shader.PropertyToID("_InjectHudCircles");
    private static readonly Vector4[] HudCircles = new Vector4[BorkelNvg.MaxTubes];

    private static readonly object Owner = new();
    private static readonly BorkelNvg.Tube[] Tubes = new BorkelNvg.Tube[BorkelNvg.MaxTubes];

    private static Component? _renderer;
    private static Camera? _camera;
    private static CommandBuffer? _buffer;
    private static RenderTexture? _texture;
    private static string? _lastState;

    // An ECOTI is on the worn goggle, and there is a renderer that can show it.
    public static bool Fitted => BorkelNvg.Api && TubeAccessories.AnyEcoti;

    // Rows of the thermal render, so that the sensor's own rows span the display circle: the ECOTI's 640 x 480
    // sensor fills its 30 degree display top to bottom. The render reaches past the circle on goggles whose
    // tubes sit off the middle of the screen, so it has more rows than the sensor, never finer ones.
    private static float _rowsPerSensorRow = 1f;

    public static int RenderRows(int sensorColumns) => Mathf.Max(16, Mathf.RoundToInt(sensorColumns * 0.75f * _rowsPerSensorRow * 0.5f) * 2);

    // Vertical field of view the thermal camera needs to fill every ECOTI circle at the current view, or 0.
    public static float NeededFov { get; private set; }

    // Once a frame from the head camera's NightVision.OnPreCull, after the composite material is set.
    public static void Build(Camera? camera, NightVision? host, Material? material)
    {
        var renderer = camera && host && host!.On && material && Fitted ? BorkelNvg.ActiveRenderer(camera!) : null;

        if (renderer && !BorkelNvg.ShaderHasApi(renderer!)) { renderer = null; }

        if (renderer != _renderer && _renderer) { BorkelNvg.ClearOwner(_renderer, Owner); }

        _renderer = renderer;

        if (!renderer)
        {
            Detach();
            NeededFov = 0f;
            return;
        }

        BorkelNvg.TryGetTubes(renderer!, camera!, Tubes);
        NeededFov = FovFor(camera!);

        var pass = material!.FindPass(InjectPassName);
        var zone = FusionThermalZoneCamera.Instance;
        var lit = pass >= 0 && FusionThermalState.ThermalOn && zone && zone!.ThermalTexture && zone.IsActive;

        var profile = ThermalDeviceProfiles.Active;
        var outline = profile != null && FusionThermalState.CurrentMode(profile).RenderMode == OutlineRenderMode;
        var strength = lit ? Brightness.Value * (outline ? OutlineBoost : 1f) : 0f;

        // His renderer clears what other mods set whenever a goggle's settings are applied, so this is
        // sent every frame.
        for (var i = 0; i < BorkelNvg.MaxTubes; i++)
        {
            var fitted = TubeAccessories.Ecoti[i] && Tubes[i].Enabled;

            BorkelNvg.SetLensTransmission(renderer!, Owner, i, fitted ? Mathf.Clamp01(Transmission.Value) : 1f);
            BorkelNvg.SetLensInjection(renderer!, Owner, i, RadiusFraction, EdgeSoftness, fitted ? strength : 0f);
        }

        if (!lit)
        {
            Detach();
            LogOnce(pass < 0 ? "no injection pass in the shader bundle - rebuild it" : "fitted, thermal off");
            return;
        }

        EnsureTexture(camera!);
        material.SetFloat(InjectUvScaleId, FusionThermalZoneCamera.RegisteredUVScale);
        ApplyHud(material, camera!, profile, outline);

        Attach(camera!);
        _buffer!.Clear();
        _buffer.Blit(Texture2D.blackTexture, _texture!, material, pass);

        BorkelNvg.SetInjectionTexture(renderer!, Owner, _texture!);
        LogOnce($"projecting into the tube(s), {RadiusFraction:P0} of the tube's radius, sensor FOV at least {NeededFov:F0}");
    }

    // The HUD (the EcotiHud prefab) is part of the ECOTI's display, so it goes into the tube as light with the
    // picture, in every ECOTI's circle. The prefab's canvas is square and the circle touches its sides.
    private static void ApplyHud(Material material, Camera camera, ThermalDeviceProfile? profile, bool outline)
    {
        var hud = FusionThermalHud.Instance;

        if (profile == null || !hud || hud!.Profile != profile || !profile.ProjectsIntoTube || !hud.IsVisible || !hud.Texture)
        {
            material.SetFloat(InjectHudGainId, 0f);
            return;
        }

        for (var i = 0; i < HudCircles.Length; i++)
        {
            var on = TubeAccessories.Ecoti[i] && Tubes[i].Enabled;

            HudCircles[i] = on ? new Vector4(Tubes[i].Center.x, Tubes[i].Center.y, Tubes[i].Radius * RadiusFraction, 1f) : Vector4.zero;
        }

        material.SetTexture(InjectHudTexId, hud.Texture);
        material.SetVectorArray(InjectHudCirclesId, HudCircles);
        material.SetFloat(InjectHudAspectId, Mathf.Max(camera.aspect, 0.1f));
        // Outline mode drives the whole display harder; the HUD stays as bright as in the other modes.
        material.SetFloat(InjectHudGainId, profile.OverlayOpacity.Value / (outline ? OutlineBoost : 1f));
    }

    public static void Release()
    {
        if (_renderer) { BorkelNvg.ClearOwner(_renderer, Owner); }

        _renderer = null;
        NeededFov = 0f;
        Detach();

        _buffer?.Release();
        _buffer = null;

        if (_texture)
        {
            _texture!.Release();
            Object.Destroy(_texture);
        }

        _texture = null;
        _lastState = null;
    }

    // The circles sit off the middle of the screen on goggles with more than one tube, and the thermal
    // camera looks straight ahead, so it has to see out to the far edge of the farthest circle. Rounded up
    // to 2 degrees: the field of view then doesn't creep with every step of aiming in.
    private static float FovFor(Camera camera)
    {
        var aspect = Mathf.Max(camera.aspect, 0.1f);
        var half = 0f;
        var circle = 0f;

        for (var i = 0; i < Tubes.Length; i++)
        {
            if (!TubeAccessories.Ecoti[i] || !Tubes[i].Enabled) { continue; }

            var radius = Tubes[i].Radius * RadiusFraction;

            circle = Mathf.Max(circle, radius);
            half = Mathf.Max(half, Mathf.Abs(Tubes[i].Center.y - 0.5f) + radius);
            half = Mathf.Max(half, (Mathf.Abs(Tubes[i].Center.x - 0.5f) * aspect + radius) / aspect);
        }

        if (half <= 0f) { return 0f; }

        _rowsPerSensorRow = half * 1.05f / circle;

        // 5% over: the sensor image fades out at its very edge.
        var tangent = 2f * half * 1.05f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);

        return Mathf.Ceil(Mathf.Atan(tangent) * Mathf.Rad2Deg) * 2f;
    }

    private static void EnsureTexture(Camera camera)
    {
        var width = Mathf.Max(camera.pixelWidth, 1);
        var height = Mathf.Max(camera.pixelHeight, 1);

        if (_texture && _texture!.width == width && _texture.height == height) { return; }

        if (_texture)
        {
            _texture!.Release();
            Object.Destroy(_texture);
        }

        _texture = new RenderTexture(width, height, 0, RenderTextureFormat.RHalf)
        {
            name = "WTT-CAG ECOTI Projection",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontSave,
        };
        _texture.Create();
    }

    private static void Attach(Camera camera)
    {
        _buffer ??= new CommandBuffer { name = "WTT-CAG ECOTI Projection" };

        if (_camera == camera) { return; }

        Detach();
        camera.AddCommandBuffer(Event, _buffer);
        _camera = camera;
    }

    private static void Detach()
    {
        if (_camera && _buffer != null) { _camera!.RemoveCommandBuffer(Event, _buffer); }

        _camera = null;
    }

    private static void LogOnce(string state)
    {
        if (state == _lastState) { return; }

        _lastState = state;
        CagLog.Info($"[WTT-CAG] ECOTI: {state}.");
    }
}
