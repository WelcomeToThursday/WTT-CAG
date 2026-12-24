using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Thermals;

// Baked settings for every supported goggle. Anything not passed to Register uses its default.
public static class ThermalDeviceProfiles
{
    private static readonly List<ThermalDeviceProfile> ProfileCache = [];
    public static IReadOnlyList<ThermalDeviceProfile> All => ProfileCache;
    public static ThermalDeviceProfile? Active;
    private static string? _lastTemplateId;
    private static bool _lastEcoti;
    private static ThermalDeviceProfile? _ecoti;

    public static void Init()
    {
        ProfileCache.Clear();
        Active = null;
        _lastTemplateId = null;

        Register("PSQ-42", "6af9ccf0250e9b143053f7c8",
            zoom: 1f,
            zoneShape: 1, rectFromHud: false, rectWidth: 550.9389f, rectHeight: 558.6385f, rectOffsetX: 225.3521f, rectInset: 21.12676f, rectSoftness: 0.007042254f,
            opacity: 0.72f,
            clipToTubes: true, tubeMaskScale: 0.7887324f, tubeMaskSoftness: 0.08338028f,
            heatKeyOnly: true,
            heatGain: 3.697183f, heatPower: 1.033803f, traceIntensity: 1.547418f, outlineIntensity: 2.817089f, outlineWidth: 0.002234742f,
            fxNoise: true, fxFpsStuck: true, fxMotionBlur: true, fxGlitch: true,
            overlayOpacity: 0.7042254f,
            modes: [ThermalMode.Outline, ThermalMode.WhiteHot, ThermalMode.BlackHot],
            hud: "FPanoHud", hudOffsetY: 15.21127f, hudScale: 0.6384977f,
            // The left eye: the right one's rectangle mirrored about screen centre.
            rightCue: true, rightCueOpacityRatio: 0.35f,
            rightCueRectWidth: 550.9389f, rightCueRectHeight: 558.6385f, rightCueRectOffsetX: -225.3521f, rightCueRectInset: 21.12676f, rightCueSoftness: 0.007042254f,
            offInCycle: true);

        Register("F-PANO Fused", "6aece3759b55c16086112d9e",
            hot: new Color(1f, 1f, 0.6666667f, 1f),
            fov: 40f, zoom: 1f, distanceFade: 0.03661972f,
            zoneCount: 1,
            zoneCentersX: [0.5016901f, 0.41f, 0.59f, 0.78f],
            zoneCentersY: [0.48f, 0.5f, 0.5f, 0.48f],
            zoneEnabled: [true, false, false, false],
            zoneRadius: [0.4987794f, 0.2f, 0.2f, 0.2f],
            zoneSoftness: [0.2084977f, 0.07f, 0.07f, 0.07f],
            zoneShape: 1, rectFromHud: false, rectWidth: 532.3944f, rectHeight: 587.6526f, rectOffsetX: 225.3521f, rectInset: 21.12676f, rectSoftness: 0.009042257f,
            clipToTubes: true, tubeMaskScale: 0.7816901f, tubeMaskSoftness: 0.1030986f, softTubeMask: true,
            heatKeyOnly: true, heatKeyBackground: 0.1032864f,
            autoGain: true,
            traceThreshold: 0.2530517f, traceSoftness: 0.3685446f, traceIntensity: 1.838498f, outlineWidth: 0.003840375f,
            fxNoise: true, fxFpsStuck: true, fxMotionBlur: true, fxGlitch: true,
            overlayOpacity: 0.6995305f, overlayTint: new Color(0f, 0.9529412f, 1f, 1f),
            modes: [ThermalMode.Outline, ThermalMode.WhiteHot, ThermalMode.BlackHot],
            hud: "FPanoHud", hudScale: 0.6795775f,
            // The left eye: the right one's rectangle mirrored about screen centre.
            rightCue: true, rightCueOpacityRatio: 0.35f,
            rightCueRectWidth: 532.3944f, rightCueRectHeight: 587.6526f, rightCueRectOffsetX: -225.3521f, rightCueRectInset: 21.12676f, rightCueSoftness: 0.009042257f,
            offInCycle: true);

        Register("SkeetIR / PVS-14", "6af8bebd979735ba4efe9805",
            hot: new Color(1f, 1f, 1f, 1f), cold: new Color(0f, 0f, 0f, 1f),
            fov: 25.6338f, zoom: 1f,
            zoneCount: 1,
            zoneCentersX: [0.37f, 0.63f],
            zoneCentersY: [0.5f, 0.5f],
            zoneEnabled: [true, false],
            radius: 0.26f, softness: 0.10f,
            zoneShape: 1, rectFromHud: false, rectWidth: 754.9296f, rectHeight: 509.39f, rectOffsetX: -352.1127f, rectInset: 32.39437f, rectSoftness: 0.01690141f,
            clipToTubes: true, tubeMaskScale: 0.7394366f, tubeMaskSoftness: 0.2985916f,
            heatKeyOnly: false, heatKeyBackground: 1f,
            fxNoise: true, fxFpsStuck: true, fxMotionBlur: true, fxGlitch: true,
            modes: [ThermalMode.WhiteHot, ThermalMode.BlackHot, ThermalMode.EdgeDetect],
            zoomLevels: [1f, 2f, 0.5f],
            hud: "SkeetIrHud", hudNeedsThermal: true, hudOffsetX: -225.3521f, hudOffsetY: 45.6338f,
            // The other eye: the same rectangle mirrored about screen centre.
            rightCue: true, rightCueOpacityRatio: 0.35f,
            rightCueRectWidth: 754.9296f, rightCueRectHeight: 509.39f, rightCueRectOffsetX: 352.1127f, rightCueRectInset: 32.39437f, rightCueSoftness: 0.03f);

        // Active while an ECOTI is on a goggle with no thermal of its own. EcotiProjection draws it, so the
        // zone, tube mask and heat key settings don't apply. A straight curve (heat power 1) keeps the
        // background dim: everything the ECOTI shows is light added to the tube. No sensor noise for the same
        // reason (it lifts black to grey, which drew the whole circle); the tube adds its own grain.
        Register("ECOTI", "6b26570f771cd888fe9e8618",
            hot: Color.white, cold: Color.black,
            zoom: 1f, resolution: 640,   // the real sensor: 640 x 480 at 60 Hz
            clipToTubes: false,
            heatPower: 1f, heatFloor: 0.05f, outlineIntensity: 2.8f, outlineWidth: 0.008f,
            fxNoise: false, fxFpsStuck: true, fxMotionBlur: true,
            modes: [ThermalMode.WhiteHot, ThermalMode.BlackHot, ThermalMode.EdgeDetect],
            hud: "EcotiHud", hudNeedsThermal: true,
            offInCycle: true);

        _ecoti = ProfileCache[ProfileCache.Count - 1];
        _ecoti.ProjectsIntoTube = true;

        CagLog.Info($"[WTT-CAG] Registered {ProfileCache.Count} thermal device profile(s).");
    }

    public static void RefreshActive()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        var overlaysEnabled = !(ThermalConfigSection.DisableThermalOverlays?.Value ?? false);
        var templateId = overlaysEnabled ? player?.NightVisionObserver?.Component?.Item?.StringTemplateId : null;

        var ecoti = templateId != null && EcotiProjection.Fitted;

        if (templateId == _lastTemplateId && ecoti == _lastEcoti) { return; }

        _lastTemplateId = templateId;
        _lastEcoti = ecoti;

        FusionThermalState.Reset();

        var previous = Active;
        Active = templateId == null ? null : ProfileCache.Find(profile => profile.TemplateId == templateId) ?? (ecoti ? _ecoti : null);

        if (Active != previous)
        {
            CagLog.Info($"[WTT-CAG] Active thermal device: {Active?.Name ?? "none"}");
        }
    }

    private static void Register(
        string name,
        string templateId,
        Color? hot = null,
        Color? cold = null,
        float fov = 40f,
        int resolution = 640,
        int refreshRate = 60,
        float thermalRange = 910f,
        float distanceFade = 0f,
        float noiseIntensity = 0.07f,
        float[]? zoomLevels = null,
        bool softTubeMask = false,
        float zoom = 1.5f,
        float radius = 0.35f,
        float softness = 0.05f,
        float centerX = 0.5f,
        float centerY = 0.5f,
        float opacity = 1f,
        int zoneCount = 1,
        float[]? zoneCentersX = null,
        float[]? zoneCentersY = null,
        bool[]? zoneEnabled = null,
        float[]? zoneRadius = null,
        float[]? zoneSoftness = null,
        bool clipToTubes = true,
        float tubeMaskScale = 1f,
        float tubeMaskSoftness = 0.02f,
        bool useGoggleTubeMask = false,
        int zoneShape = 0,
        bool rectFromHud = true,
        float rectWidth = 1200f,
        float rectHeight = 960f,
        float rectOffsetX = 0f,
        float rectOffsetY = 0f,
        float rectInset = 0f,
        float rectSoftness = 0.002f,
        bool heatKeyOnly = false,
        float heatKeyThreshold = 0.15f,
        float heatKeySoftness = 0.08f,
        float heatKeyBackground = 0f,
        float heatFloor = 0f,
        bool autoGain = false,
        float heatGain = 2.5f,
        float heatPower = 0.6f,
        float traceThreshold = 0.30f,
        float traceSoftness = 0.15f,
        float traceIntensity = 1.2f,
        float outlineIntensity = 1.08f,
        float outlineWidth = 0.005f,
        bool fxNoise = false,
        bool fxFpsStuck = false,
        bool fxMotionBlur = false,
        bool fxGlitch = false,
        bool fxPixelate = false,
        string overlayTexture = "",
        float overlayOpacity = 1f,
        Color? overlayTint = null,
        ThermalMode[]? modes = null,
        string hud = "",
        bool hudNeedsThermal = false,
        float hudOffsetX = 0f,
        float hudOffsetY = 0f,
        float hudScale = 1f,
        bool holdZoomWhenAiming = false,
        bool offInCycle = false,
        float captureFov = 0f,
        float contourFadeStart = 150f,
        float contourFadeEnd = 600f,
        float contourFadeMin = 0.4f,
        float contourContrastGain = 4f,
        bool rightCue = false,
        float rightCueOpacityRatio = 0.35f,
        float rightCueRectWidth = 750f,
        float rightCueRectHeight = 510f,
        float rightCueRectOffsetX = 350f,
        float rightCueRectOffsetY = 0f,
        float rightCueRectInset = 0f,
        float rightCueSoftness = 0.03f)
    {
        var profile = new ThermalDeviceProfile(name, templateId);

        profile.Fov.Default = fov;
        profile.Resolution.Default = resolution;
        profile.RefreshRate.Default = refreshRate;
        profile.ThermalRange.Default = thermalRange;
        profile.DistanceFade.Default = distanceFade;
        profile.NoiseIntensity.Default = noiseIntensity;
        profile.ZoomLevels = zoomLevels is { Length: > 0 } ? zoomLevels : [1f];
        profile.SoftTubeMask.Default = softTubeMask;
        profile.Zoom.Default = zoom;
        profile.CullLayers.Default = false;
        profile.ExcludeLayers.Default = "Player,PlayerRenderers,HighPolyCollider";
        profile.ZoneEnabled.Default = true;
        profile.ZoneCount.Default = zoneCount;
        profile.Opacity.Default = opacity;

        for (var z = 0; z < ThermalDeviceProfile.MaxZones; z++)
        {
            var slot = profile.Zones[z];

            slot.Enabled.Default = zoneEnabled != null && z < zoneEnabled.Length ? zoneEnabled[z] : z == 0;
            slot.CenterX.Default = zoneCentersX != null && z < zoneCentersX.Length ? zoneCentersX[z] : centerX;
            slot.CenterY.Default = zoneCentersY != null && z < zoneCentersY.Length ? zoneCentersY[z] : centerY;
            slot.Radius.Default = zoneRadius != null && z < zoneRadius.Length ? zoneRadius[z] : radius;
            slot.Softness.Default = zoneSoftness != null && z < zoneSoftness.Length ? zoneSoftness[z] : softness;
        }

        profile.ClipToTubes.Default = clipToTubes;
        profile.ZoneShape.Default = zoneShape;
        profile.RectFromHud.Default = rectFromHud;
        profile.RectWidth.Default = rectWidth;
        profile.RectHeight.Default = rectHeight;
        profile.RectOffsetX.Default = rectOffsetX;
        profile.RectOffsetY.Default = rectOffsetY;
        profile.RectInset.Default = rectInset;
        profile.RectSoftness.Default = rectSoftness;
        profile.TubeMaskScale.Default = tubeMaskScale;
        profile.TubeMaskSoftness.Default = tubeMaskSoftness;
        profile.UseGoggleTubeMask.Default = useGoggleTubeMask;
        profile.TubeMaskChannel.Default = 0;
        profile.HeatKeyOnly.Default = heatKeyOnly;
        profile.HeatKeyThreshold.Default = heatKeyThreshold;
        profile.HeatKeySoftness.Default = heatKeySoftness;
        profile.HeatKeyBackground.Default = heatKeyBackground;
        profile.HotColor.Default = hot ?? new Color(1.0f, 0.357f, 0.0f, 1f);
        profile.ColdColor.Default = cold ?? new Color(0.0f, 0.02f, 0.0f, 1f);
        profile.HeatFloor.Default = heatFloor;
        // Off: the T-7 curve is experimental until it is calibrated against a live target.
        profile.GameCurve.Default = false;
        profile.CalColorCoef.Default = 0.2f;     // T-7 MainTexColorCoef
        profile.CalMinTemp.Default = 0.25f;      // T-7 MinimumTemperatureValue
        profile.CalRampShift.Default = -0.059f;  // T-7 RampShift
        profile.AutoGain.Default = autoGain;
        profile.HeatGain.Default = heatGain;
        profile.HeatPower.Default = heatPower;
        profile.TraceThreshold.Default = traceThreshold;
        profile.TraceSoftness.Default = traceSoftness;
        profile.TraceIntensity.Default = traceIntensity;
        profile.OutlineIntensity.Default = outlineIntensity;
        profile.OutlineWidth.Default = outlineWidth;
        profile.FxNoise.Default = fxNoise;
        profile.FxFpsStuck.Default = fxFpsStuck;
        profile.FxMotionBlur.Default = fxMotionBlur;
        profile.FxGlitch.Default = fxGlitch;
        profile.FxPixelate.Default = fxPixelate;
        profile.UnsharpRadius.Default = 0f;
        profile.UnsharpBias.Default = 0f;
        profile.OverlayTexture.Default = overlayTexture;
        profile.OverlayOpacity.Default = overlayOpacity;
        profile.OverlayTint.Default = overlayTint ?? Color.white;

        profile.Modes = modes is { Length: > 0 } ? modes : [ThermalMode.Outline];
        profile.HudPrefab = hud;
        profile.OffInCycle = offInCycle;
        profile.HudNeedsThermal = hudNeedsThermal;
        profile.HudOffsetX.Default = hudOffsetX;
        profile.HudOffsetY.Default = hudOffsetY;
        profile.HudScale.Default = hudScale;
        profile.HoldZoomWhenAiming.Default = holdZoomWhenAiming;

        profile.CaptureFov.Default = captureFov;
        profile.ContourFadeStart.Default = contourFadeStart;
        profile.ContourFadeEnd.Default = contourFadeEnd;
        profile.ContourFadeMin.Default = contourFadeMin;
        profile.ContourContrastGain.Default = contourContrastGain;

        profile.RightCueEnabled.Default = rightCue;
        profile.RightCueOpacityRatio.Default = rightCueOpacityRatio;
        profile.RightCueRectWidth.Default = rightCueRectWidth;
        profile.RightCueRectHeight.Default = rightCueRectHeight;
        profile.RightCueRectOffsetX.Default = rightCueRectOffsetX;
        profile.RightCueRectOffsetY.Default = rightCueRectOffsetY;
        profile.RightCueRectInset.Default = rightCueRectInset;
        profile.RightCueSoftness.Default = rightCueSoftness;

        ProfileCache.Add(profile);
    }
}