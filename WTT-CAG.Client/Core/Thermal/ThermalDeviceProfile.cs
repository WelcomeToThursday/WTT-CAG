using UnityEngine;

namespace WTT_CAG.Client.Core.Thermal;

public class ThermalDeviceProfile(string name, string templateId)
{
    public readonly string Name = name;
    public readonly string TemplateId = templateId;

    public readonly ThermalSetting<float> Fov = new();

    // Field of view the sensor actually captures. 0 (default) = Fov. Wider captures more scene for the
    // right-eye cue while the left keeps its logical Fov crop and zoom range, through separate mappings.
    public readonly ThermalSetting<float> CaptureFov = new();
    public readonly ThermalSetting<int> Resolution = new();
    public readonly ThermalSetting<float> Zoom = new();
    public readonly ThermalSetting<bool> CullLayers = new();

    // Sensor refresh rate: the thermal camera only renders this many times a second.
    public readonly ThermalSetting<int> RefreshRate = new();

    // Thermal camera's far clip, in metres.
    public readonly ThermalSetting<float> ThermalRange = new();

    // Heat fades with distance as exp(-metres * this) ^ 0.25, as in the game's thermal. 0 disables.
    public readonly ThermalSetting<float> DistanceFade = new();

    // Sensor noise strength, used while Noise (FxNoise) is on.
    public readonly ThermalSetting<float> NoiseIntensity = new();

    // Digital zoom steps the zoom key cycles through. One entry means no zoom control.
    public float[] ZoomLevels = [1f];
    public readonly ThermalSetting<string> ExcludeLayers = new();

    // On: the thermal keeps its hip-fire size when aiming. Off (default): it zooms with the view and stays registered on the night vision.
    public readonly ThermalSetting<bool> HoldZoomWhenAiming = new();

    public const int MaxZones = 4;

    public readonly ThermalSetting<bool> ZoneEnabled = new();
    public readonly ThermalSetting<int> ZoneCount = new();

    // 0 = circles (Zones), 1 = one rectangle.
    public readonly ThermalSetting<int> ZoneShape = new();

    public readonly ThermalSetting<bool> RectFromHud = new();

    // Rectangle in HUD canvas units (the screen is 1080 tall). Used when RectFromHud is off.
    public readonly ThermalSetting<float> RectWidth = new();
    public readonly ThermalSetting<float> RectHeight = new();
    public readonly ThermalSetting<float> RectOffsetX = new();
    public readonly ThermalSetting<float> RectOffsetY = new();

    public readonly ThermalSetting<float> RectInset = new();
    public readonly ThermalSetting<float> RectSoftness = new();
    public readonly ThermalSetting<float> Opacity = new();

    public readonly ThermalZoneSlot[] Zones = [new(), new(), new(), new()];

    public ThermalMode[] Modes = [ThermalMode.Outline];

    // An accessory in front of a tube (ECOTI): its picture goes into the tube, not over the view.
    public bool ProjectsIntoTube;

    // A clip-on's HUD goes dark with its thermal; a fused goggle keeps its HUD up.
    public bool HudNeedsThermal;

    public string HudPrefab = "";

    // The mode key's cycle includes thermal off (fused goggles).
    public bool OffInCycle;

    // Moves the prefab's Display panel, in HUD canvas units.
    public readonly ThermalSetting<float> HudOffsetX = new();
    public readonly ThermalSetting<float> HudOffsetY = new();
    public readonly ThermalSetting<float> HudScale = new();

    public readonly ThermalSetting<bool> ClipToTubes = new();
    public readonly ThermalSetting<float> TubeMaskScale = new();
    public readonly ThermalSetting<float> TubeMaskSoftness = new();

    public readonly ThermalSetting<bool> UseGoggleTubeMask = new();
    public readonly ThermalSetting<int> TubeMaskChannel = new();

    // Clip with the mask's alpha as a soft fade, like the game's own mask, instead of a hard cut.
    public readonly ThermalSetting<bool> SoftTubeMask = new();

    public readonly ThermalSetting<bool> HeatKeyOnly = new();
    public readonly ThermalSetting<float> HeatKeyThreshold = new();
    public readonly ThermalSetting<float> HeatKeySoftness = new();

    public readonly ThermalSetting<float> HeatKeyBackground = new();

    public readonly ThermalSetting<bool> FxNoise = new();
    public readonly ThermalSetting<bool> FxFpsStuck = new();
    public readonly ThermalSetting<bool> FxMotionBlur = new();
    public readonly ThermalSetting<bool> FxGlitch = new();
    public readonly ThermalSetting<bool> FxPixelate = new();
    public readonly ThermalSetting<float> UnsharpRadius = new();
    public readonly ThermalSetting<float> UnsharpBias = new();

    public readonly ThermalSetting<string> OverlayTexture = new();
    public readonly ThermalSetting<float> OverlayOpacity = new();
    public readonly ThermalSetting<Color> OverlayTint = new();

    public readonly ThermalSetting<Color> HotColor = new();
    public readonly ThermalSetting<Color> ColdColor = new();
    public readonly ThermalSetting<float> HeatFloor = new();

    // The game's own heat curve (Hidden/ThermalVision pass 0): ramp position =
    //   saturate(brightness x ColorCoef) x distance fade + MinTemp / 2 - RampShift / (1 - RampShift),
    // looked up in the game's BlackHot palette and inverted, so 0 = cold and 1 = hot exactly as the
    // T-7 decides. Defaults are the T-7's item values.
    public readonly ThermalSetting<bool> GameCurve = new();
    public readonly ThermalSetting<float> CalColorCoef = new();
    public readonly ThermalSetting<float> CalMinTemp = new();
    public readonly ThermalSetting<float> CalRampShift = new();

    // Automatic gain control: heat is stretched to the scene's own range before Heat Floor and the rest.
    public readonly ThermalSetting<bool> AutoGain = new();
    public readonly ThermalSetting<float> HeatGain = new();
    public readonly ThermalSetting<float> HeatPower = new();
    public readonly ThermalSetting<float> TraceThreshold = new();
    public readonly ThermalSetting<float> TraceSoftness = new();
    public readonly ThermalSetting<float> TraceIntensity = new();
    public readonly ThermalSetting<float> OutlineIntensity = new();
    public readonly ThermalSetting<float> OutlineWidth = new();

    // Contour (Outline / Edge Detect) shaping, FusionSensor only. Strokes fade from full at
    // ContourFadeStart metres to ContourFadeMin at ContourFadeEnd; ContourContrastGain sets how fast a
    // line reaches full brightness with local heat contrast.
    public readonly ThermalSetting<float> ContourFadeStart = new();
    public readonly ThermalSetting<float> ContourFadeEnd = new();
    public readonly ThermalSetting<float> ContourFadeMin = new();
    public readonly ThermalSetting<float> ContourContrastGain = new();

    // Faint thermal cue in the other eye's tube (SkeetIR on the right PVS-14). Rectangle in HUD canvas
    // units like the main rectangle; opacity is this ratio of the main zone's Opacity.
    public readonly ThermalSetting<bool> RightCueEnabled = new();
    public readonly ThermalSetting<float> RightCueOpacityRatio = new();
    public readonly ThermalSetting<float> RightCueRectWidth = new();
    public readonly ThermalSetting<float> RightCueRectHeight = new();
    public readonly ThermalSetting<float> RightCueRectOffsetX = new();
    public readonly ThermalSetting<float> RightCueRectOffsetY = new();
    public readonly ThermalSetting<float> RightCueRectInset = new();
    public readonly ThermalSetting<float> RightCueSoftness = new();

    private Texture? _resolvedOverlay;
    private string? _resolvedOverlayName;

    public Texture? ResolveOverlayTexture()
    {
        var want = OverlayTexture.Value ?? string.Empty;

        if (want == _resolvedOverlayName)
        {
            return _resolvedOverlay;
        }

        _resolvedOverlayName = want;
        _resolvedOverlay = null;

        if (string.IsNullOrEmpty(want)) return null;

        if (!Plugin.Bundle)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] {Name}: bundle unavailable, cannot load overlay '{want}'.");
            return null;
        }

        _resolvedOverlay = Plugin.Bundle!.LoadAsset<Texture2D>(want);

        if (!_resolvedOverlay)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] {Name}: overlay texture '{want}' not found in the bundle. Use the full asset path, e.g. 'Assets/Thermal Testing/Overlay_{Name.Replace(" ", "")}.png'.");
        }
        else
        {
            CagLog.Info($"[WTT-CAG] {Name}: overlay '{want}' loaded ({_resolvedOverlay!.width}x{_resolvedOverlay.height}).");
        }

        return _resolvedOverlay;
    }
}