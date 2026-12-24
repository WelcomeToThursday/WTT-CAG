using BepInEx.Configuration;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Config;

// One F12 section per goggle (debug builds only), in tuning order: Camera, Zone, Tube Mask, Heat Key,
// Image, Contour, Sensor, HUD, then the goggle-specific groups. Rarely touched settings are advanced.
// Circle settings appear only on goggles that use circles, and the right-eye cue only where it is on.
public class ThermalDeviceConfigSection(ThermalDeviceProfile profile) : IConfigSection
{
    public void Init(ConfigFile cfg)
    {
        var s = new SectionBinder(cfg, ConfigSections.DebugGogglePrefix + profile.Name);

        // ── Camera ──
        s.Bind(profile.Fov, "Camera: FOV", "Field of view of the thermal sensor. Narrower than the night vision means the image is magnified, as on the real device.", new AcceptableValueRange<float>(5f, 90f));
        s.Bind(profile.Zoom, "Camera: Zoom", "1 keeps the thermal registered 1:1 with the world. Above 1 magnifies.", new AcceptableValueRange<float>(0.25f, 4f));
        s.Bind(profile.Resolution, "Camera: Resolution", profile.ProjectsIntoTube ? "Columns of the ECOTI's sensor (4:3). The real one is 640 x 480." : "Horizontal resolution of the thermal render. 320 approximates a real sensor.", new AcceptableValueRange<int>(128, 2048));
        s.Bind(profile.RefreshRate, "Camera: Refresh Rate", "Sensor refresh rate in Hz. The thermal camera only renders this often.", new AcceptableValueRange<int>(5, 240));
        s.Bind(profile.ThermalRange, "Camera: Range", "How far the thermal camera sees, in metres.", new AcceptableValueRange<float>(50f, 3000f));
        s.Bind(profile.DistanceFade, "Camera: Distance Fade", "Heat fades with distance, as in the game's thermal (the T-7 uses 0.03). 0 disables.", new AcceptableValueRange<float>(0f, 0.2f));
        s.Bind(profile.HoldZoomWhenAiming, "Camera: Hold Zoom When Aiming", "On: the thermal keeps its hip-fire size when aiming. Off: it zooms with the view and stays registered on the night vision.");
        s.Bind(profile.CaptureFov, "Camera: Capture FOV", "What the sensor actually captures. 0 = FOV. Wider gives the right-eye cue more scene; the main zone keeps its FOV crop and zoom.", new AcceptableValueRange<float>(0f, 90f), advanced: true);
        s.Bind(profile.CullLayers, "Camera: Cull Layers", "Off by default: a real thermal sees whatever is in front of it, including your own hands.", advanced: true);
        s.Bind(profile.ExcludeLayers, "Camera: Exclude Layers", "Comma-separated layer names hidden when Cull Layers is on.", advanced: true);

        // ── Zone placement ──
        s.Bind(profile.ZoneEnabled, "Zone: Enabled", "Master switch for this goggle's thermal channel.");
        s.Bind(profile.Opacity, "Zone: Opacity", "How strongly the thermal replaces the night vision image.", new AcceptableValueRange<float>(0f, 1f));
        s.Bind(profile.ZoneShape, "Zone: Shape", "0 = circles, 1 = one rectangle.", new AcceptableValueRange<int>(0, 1));
        s.Bind(profile.RectFromHud, "Zone: Rectangle Follows HUD", "Fit the rectangle to the HUD's Display panel. The size and offset below are used when this is off.");
        s.Bind(profile.RectWidth, "Zone: Rectangle Width", "In HUD canvas units (the screen is 1080 tall).", new AcceptableValueRange<float>(50f, 4000f));
        s.Bind(profile.RectHeight, "Zone: Rectangle Height", "In HUD canvas units.", new AcceptableValueRange<float>(50f, 1080f));
        s.Bind(profile.RectOffsetX, "Zone: Rectangle Offset X", "From screen centre, in HUD canvas units.", new AcceptableValueRange<float>(-1500f, 1500f));
        s.Bind(profile.RectOffsetY, "Zone: Rectangle Offset Y", "From screen centre, in HUD canvas units.", new AcceptableValueRange<float>(-540f, 540f));
        s.Bind(profile.RectInset, "Zone: Rectangle Inset", "Shrinks the rectangle on every side, in HUD canvas units.", new AcceptableValueRange<float>(-100f, 200f));
        s.Bind(profile.RectSoftness, "Zone: Rectangle Edge", "Edge softness. 0 is a hard edge.", new AcceptableValueRange<float>(0f, 0.05f));

        if (profile.ZoneShape.Default == 0)
        {
            s.Bind(profile.ZoneCount, "Zone: Circle Count", "How many circles to draw.", new AcceptableValueRange<int>(1, ThermalDeviceProfile.MaxZones));

            for (var z = 0; z < ThermalDeviceProfile.MaxZones; z++)
            {
                var slot = profile.Zones[z];
                var name = $"Zone: Circle {z + 1}";

                s.Bind(slot.Enabled, $"{name} Enabled", "Draw thermal in this circle.");
                s.Bind(slot.CenterX, $"{name} Center X", "Horizontal centre, in screen fractions.", new AcceptableValueRange<float>(0f, 1f));
                s.Bind(slot.CenterY, $"{name} Center Y", "Vertical centre, in screen fractions.", new AcceptableValueRange<float>(0f, 1f));
                s.Bind(slot.Radius, $"{name} Radius", "", new AcceptableValueRange<float>(0.02f, 1.5f));
                s.Bind(slot.Softness, $"{name} Edge", "Edge softness.", new AcceptableValueRange<float>(0f, 0.5f));
            }
        }

        // ── Tube mask ──
        s.Bind(profile.ClipToTubes, "Tube Mask: Clip To Tubes", "Clip thermal to the tube mask so nothing spills outside the tubes.");
        s.Bind(profile.TubeMaskScale, "Tube Mask: Scale", "Fine adjustment if the clip does not line up with the tubes.", new AcceptableValueRange<float>(0.5f, 2f));
        s.Bind(profile.TubeMaskSoftness, "Tube Mask: Edge", "Softens the clip edge.", new AcceptableValueRange<float>(0f, 0.3f));
        s.Bind(profile.SoftTubeMask, "Tube Mask: Soft", "Fade with the mask's own alpha, like the game draws its tubes, instead of a hard cut.", advanced: true);
        s.Bind(profile.UseGoggleTubeMask, "Tube Mask: Use Goggle Mask", "Cut with this goggle's own tube mask instead of the game's thermal mask the baked values were tuned against.", advanced: true);
        s.Bind(profile.TubeMaskChannel, "Tube Mask: Channel", "0 = alpha, 1 = red.", new AcceptableValueRange<int>(0, 1), advanced: true);

        // ── Heat key ──
        s.Bind(profile.HeatKeyOnly, "Heat Key: Heat Only", "Draw only hot pixels and let the night vision show through the cold ones. Off: the zone replaces the night vision.");
        s.Bind(profile.HeatKeyThreshold, "Heat Key: Threshold", "How hot a pixel must be to be drawn when Heat Only is on.", new AcceptableValueRange<float>(0f, 1f));
        s.Bind(profile.HeatKeySoftness, "Heat Key: Softness", "Edge softness of the Heat Only cutoff.", new AcceptableValueRange<float>(0.001f, 0.5f));
        s.Bind(profile.HeatKeyBackground, "Heat Key: Background", "How opaque the cold areas are in a heat-keyed mode. On the SkeetIR, the black behind Edge Detect.", new AcceptableValueRange<float>(0f, 1f));

        // ── Image ──
        s.Bind(profile.HotColor, "Image: Hot Colour", "Colour of hot objects (modes that set their own colours override it).");
        s.Bind(profile.ColdColor, "Image: Cold Colour", "Colour of cold areas.");
        s.Bind(profile.GameCurve, "Image: Game Heat Curve", "Experimental: read heat through the T-7's scaling and palette. Off (default): scene brightness, which the other image settings are tuned for.");
        s.Bind(profile.CalColorCoef, "Calibration: Color Coef", "The T-7's MainTexColorCoef (0.2).", new AcceptableValueRange<float>(0.01f, 10f), advanced: true);
        s.Bind(profile.CalMinTemp, "Calibration: Minimum Temperature", "The T-7's MinimumTemperatureValue (0.25).", new AcceptableValueRange<float>(0f, 2f), advanced: true);
        s.Bind(profile.CalRampShift, "Calibration: Ramp Shift", "The T-7's RampShift (-0.059).", new AcceptableValueRange<float>(-0.5f, 0.5f), advanced: true);
        s.Bind(profile.AutoGain, "Image: Auto Gain", "Stretch the scene's own heat range to the full display range, as a real imager does.");
        s.Bind(profile.HeatFloor, "Image: Heat Floor", "Cold cutoff. With Auto Gain on, the share of the scene's range to drop.", new AcceptableValueRange<float>(0f, 1f));
        s.Bind(profile.HeatGain, "Image: Heat Gain", "Overall heat strength. With Auto Gain on it only decides what counts as hot for outlines; Auto Gain sets the brightness.", new AcceptableValueRange<float>(1f, 4f));
        s.Bind(profile.HeatPower, "Image: Heat Power", "Contrast curve. Below 1 brightens mid heat.", new AcceptableValueRange<float>(0.2f, 3f));
        s.Bind(profile.TraceThreshold, "Image: Hot Threshold", "How hot something must be to be outlined. Show Raw Heat logs the scene's heat spread.", new AcceptableValueRange<float>(0f, 1f));
        s.Bind(profile.TraceSoftness, "Image: Hot Softness", "Softness of that threshold.", new AcceptableValueRange<float>(0.01f, 0.5f));
        s.Bind(profile.TraceIntensity, "Image: Brightness", "Outline line brightness. White/Black Hot can only be dimmed with it (values above 1 act as 1).", new AcceptableValueRange<float>(0f, 2f));

        // ── Contour (Outline / Edge Detect) ──
        s.Bind(profile.OutlineIntensity, "Contour: Strength", "", new AcceptableValueRange<float>(0f, 5f));
        s.Bind(profile.OutlineWidth, "Contour: Width", "Below about 0.005 the line is one sensor pixel.", new AcceptableValueRange<float>(0.001f, 0.02f));
        s.Bind(profile.ContourContrastGain, "Contour: Contrast Gain", "How quickly a line reaches full brightness as the heat step across it grows.", new AcceptableValueRange<float>(0.5f, 20f));
        s.Bind(profile.ContourFadeStart, "Contour: Fade Start", "Lines are full strength up to this distance, in metres.", new AcceptableValueRange<float>(0f, 2000f));
        s.Bind(profile.ContourFadeEnd, "Contour: Fade End", "Distance where lines reach Fade Min.", new AcceptableValueRange<float>(1f, 3000f));
        s.Bind(profile.ContourFadeMin, "Contour: Fade Min", "Line strength at and beyond Fade End.", new AcceptableValueRange<float>(0f, 1f));

        // ── Sensor effects ──
        s.Bind(profile.FxNoise, "Sensor: Noise", "The game's own thermal noise.");
        s.Bind(profile.NoiseIntensity, "Sensor: Noise Intensity", "The game's T-7 uses 0.07.", new AcceptableValueRange<float>(0f, 0.5f));
        s.Bind(profile.FxFpsStuck, "Sensor: Frame Hold", "The image updates in steps, like a slow sensor.");
        s.Bind(profile.FxMotionBlur, "Sensor: Motion Blur", "");
        s.Bind(profile.FxGlitch, "Sensor: Glitch", "Occasional frame corruption.");
        s.Bind(profile.FxPixelate, "Sensor: Pixelate", "Prefer lowering Camera: Resolution.", advanced: true);
        s.Bind(profile.UnsharpRadius, "Sensor: Sharpen Radius", "0 disables (and skips the pass).", new AcceptableValueRange<float>(0f, 4f), advanced: true);
        s.Bind(profile.UnsharpBias, "Sensor: Sharpen Bias", "", new AcceptableValueRange<float>(0f, 4f), advanced: true);

        // ── HUD and device overlay ──
        s.Bind(profile.HudOffsetX, "HUD: Offset X", profile.ProjectsIntoTube ? "In HUD canvas units (the ECOTI's round display is 1080 across)." : "In HUD canvas units (the screen is 1080 tall).", new AcceptableValueRange<float>(-1500f, 1500f));
        s.Bind(profile.HudOffsetY, "HUD: Offset Y", "In HUD canvas units.", new AcceptableValueRange<float>(-540f, 540f));
        s.Bind(profile.HudScale, "HUD: Scale", "Scales the whole HUD about its centre.", new AcceptableValueRange<float>(0.25f, 2f));
        s.Bind(profile.OverlayOpacity, "HUD: Overlay Opacity", "How strongly the HUD (or overlay texture) is drawn.", new AcceptableValueRange<float>(0f, 1f));
        s.Bind(profile.OverlayTint, "HUD: Overlay Tint", profile.ProjectsIntoTube ? "Not used: the ECOTI's HUD is light into the tube, so it takes the tube's phosphor colour." : "Multiplied into the HUD (or overlay texture).");
        s.Bind(profile.OverlayTexture, "HUD: Overlay Texture", "A bundle texture drawn over the view when the goggle has no HUD prefab. Empty for none.", advanced: true);

        // ── The other eye ──
        if (!profile.RightCueEnabled.Default) { return; }

        s.Bind(profile.RightCueEnabled, "Right Cue: Enabled", "Faint thermal in the other eye's tube.");
        s.Bind(profile.RightCueOpacityRatio, "Right Cue: Opacity Ratio", "How bright the other eye's thermal is, as a fraction of Zone: Opacity.", new AcceptableValueRange<float>(0f, 0.5f));
        s.Bind(profile.RightCueRectWidth, "Right Cue: Width", "In HUD canvas units.", new AcceptableValueRange<float>(50f, 4000f));
        s.Bind(profile.RightCueRectHeight, "Right Cue: Height", "In HUD canvas units.", new AcceptableValueRange<float>(50f, 1080f));
        s.Bind(profile.RightCueRectOffsetX, "Right Cue: Offset X", "From screen centre, in HUD canvas units.", new AcceptableValueRange<float>(-1500f, 1500f));
        s.Bind(profile.RightCueRectOffsetY, "Right Cue: Offset Y", "From screen centre, in HUD canvas units.", new AcceptableValueRange<float>(-540f, 540f));
        s.Bind(profile.RightCueRectInset, "Right Cue: Inset", "Shrinks the rectangle on every side.", new AcceptableValueRange<float>(-100f, 200f));
        s.Bind(profile.RightCueSoftness, "Right Cue: Edge", "Feather of the rectangle.", new AcceptableValueRange<float>(0f, 0.2f));
    }
}
