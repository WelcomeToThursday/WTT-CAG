using System.Globalization;
using BSG.CameraEffects;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Holosun;

// Holosun DRS-NV: the DRS-TH's housing with a digital night vision sensor (1920 x 1080, 1x/2x/4x/8x digital zoom).
// The game sees a night vision scope, so IR lasers show; this replaces its green filter with the sensor.
// Prefab modes: the four zooms, then the red dot alone.
internal static class HolosunNightVision
{
    public const string TemplateId = "6b2de41c7a90f35bd8c6e215";

    private const int MeterSize = 64;
    private const int MeterLastMip = 6;

    private const float SensorRows = 1080f;    // the 4:3 picture uses the sensor's full height
    private const float DisplayColumns = 1024f;
    private const float FramesPerSecond = 60f;

    // Not aimed for this long: the gain starts over.
    private const float ResetAfter = 1f;

    private static readonly float[] Zooms = [1f, 2f, 4f, 8f];

    // Stops of gain. Less than a good image intensifier: on an overcast night it needs infrared light.
    public static readonly ThermalSetting<float> MaxGain = new() { Default = 3.5f };
    public static readonly ThermalSetting<float> Noise = new() { Default = 1f };
    public static readonly ThermalSetting<float> TargetBrightness = new() { Default = 0.16f };
    public static readonly ThermalSetting<float> DisplayBrightness = new() { Default = 0.85f };

    private const float MinGain = -5f;         // the shutter, in daylight
    private const float ReadNoise = 0.0035f;
    private const float ShotNoise = 0.012f;
    private const float Sharpening = 1.0f;
    private const float DirectView = 0.7f;     // through the display's combiner
    private const float GainSeconds = 0.35f;

    private static readonly AccessTools.FieldRef<NightVision, CommandBuffer>? BufferField = GameField.Ref<NightVision, CommandBuffer>("_nightVisionCB");

    private static readonly int MeterId = Shader.PropertyToID("_NvMeter");
    private static readonly int PreviousId = Shader.PropertyToID("_NvPrevious");
    private static readonly int ExposureId = Shader.PropertyToID("_NvExposure");
    private static readonly int ExposeId = Shader.PropertyToID("_NvExpose");
    private static readonly int SensorId = Shader.PropertyToID("_NvSensor");
    private static readonly int DisplayId = Shader.PropertyToID("_NvDisplay");
    private static readonly int CopyId = Shader.PropertyToID("_NvSceneCopy");

    private static RenderTexture? _meter;
    private static RenderTexture? _gainA;
    private static RenderTexture? _gainB;
    private static bool _flip;
    private static float _lastDrawn = -10f;
    private static bool _logged;

    public static bool IsAimed => Aimed(out _);

    // 1 unless the sight is up and zoomed in.
    public static float Zoom => Aimed(out var mode) && mode < Zooms.Length ? Zooms[mode] : 1f;

    public static string ZoomLabel => Zoom.ToString("0", CultureInfo.InvariantCulture) + "X";

    private static bool Aimed(out int mode)
    {
        var sight = Singleton<GameWorld>.Instance?.MainPlayer?.ProceduralWeaponAnimation?.CurrentAimingMod;

        mode = 0;

        if (sight == null || sight.Item.StringTemplateId != TemplateId) { return false; }

        mode = sight.SelectedScopeMode;
        return true;
    }

    // From NightVision.OnPreCull (postfix), for every night vision that isn't your goggles'.
    public static void Render(NightVision nightVision)
    {
        var material = ThermalAssets.DigitalNvMaterial;
        var buffer = material && nightVision.On && IsAimed ? BufferField?.Invoke(nightVision) : null;

        if (buffer == null)
        {
            HolosunHud.NightVision.Hide();
            return;
        }

        EnsureTextures();

        var now = Time.unscaledTime;
        var elapsed = now - _lastDrawn;
        _lastDrawn = now;

        var ease = elapsed > ResetAfter ? 1f : 1f - Mathf.Exp(-elapsed / GainSeconds);
        var zoom = Zoom;

        // Digital zoom: fewer of the sensor's pixels spread over the same display.
        var columns = Mathf.Min(SensorRows * 4f / 3f / zoom, DisplayColumns);

        material!.SetVector(ExposeId, new Vector4(TargetBrightness.Value, MinGain, MaxGain.Value, ease));
        material.SetVector(SensorId, new Vector4(columns, ReadNoise * Noise.Value, ShotNoise * Noise.Value, Mathf.Floor(now * FramesPerSecond) % 1024f));
        material.SetVector(DisplayId, new Vector4(DisplayBrightness.Value, zoom > 1f ? 0f : DirectView, Sharpening, MeterLastMip));
        HolosunHud.NightVision.Apply(material);

        var previous = _flip ? _gainB! : _gainA!;
        var next = _flip ? _gainA! : _gainB!;
        _flip = !_flip;

        // In place of the game's filter.
        buffer.Clear();
        buffer.Blit(BuiltinRenderTextureType.CameraTarget, _meter!, material, 0);
        buffer.GenerateMips(_meter!);
        buffer.SetGlobalTexture(MeterId, _meter!);
        buffer.SetGlobalTexture(PreviousId, previous);
        buffer.Blit(_meter!, next, material, 1);
        buffer.SetGlobalTexture(ExposureId, next);
        buffer.GetTemporaryRT(CopyId, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR);
        buffer.Blit(BuiltinRenderTextureType.CameraTarget, CopyId);
        buffer.Blit(CopyId, BuiltinRenderTextureType.CameraTarget, material, 2);
        buffer.ReleaseTemporaryRT(CopyId);

        if (_logged) { return; }

        _logged = true;
        CagLog.Info("[WTT-CAG] Holosun DRS-NV: digital night vision running on the optic camera.");
    }

    // From Plugin.Update: the optic camera stops drawing when you lower the sight, so nothing above runs then.
    public static void Tick()
    {
        if (_lastDrawn > 0f && Time.unscaledTime - _lastDrawn > 0.25f) { HolosunHud.NightVision.Hide(); }
    }

    private static void EnsureTextures()
    {
        if (!_meter)
        {
            _meter = new RenderTexture(MeterSize, MeterSize, 0, RenderTextureFormat.RHalf)
            {
                name = "CAG_NvMeter", useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
            };
            _meter.Create();
        }

        if (!_gainA) { _gainA = NewGain("CAG_NvGainA"); }
        if (!_gainB) { _gainB = NewGain("CAG_NvGainB"); }
    }

    private static RenderTexture NewGain(string name)
    {
        var texture = new RenderTexture(1, 1, 0, RenderTextureFormat.RHalf) { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        texture.Create();

        return texture;
    }
}
