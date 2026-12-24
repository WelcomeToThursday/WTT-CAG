using UnityEngine;

using BepInEx.Configuration;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Holosun;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Compat;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Config;

public class ThermalConfigSection : IConfigSection
{
    public static bool TuningEnabled => BuildFlags.DebugBuild;

    private static readonly Color DefaultHotColour = new(0.02f, 1.0f, 0.2f, 1f);
    private static readonly Color DefaultColdColour = new(0.0f, 0.02f, 0.0f, 1f);

    // Each Diagnostics switch leaves out one part of the fusion pipeline, for tracking down rendering problems.
    public static bool DiagnosticsEnabled => BuildFlags.DebugBuild;

    public static ConfigEntry<bool>? DiagSkipOverlayCamera;
    public static ConfigEntry<bool>? DiagSkipHud;
    public static ConfigEntry<bool>? DiagSkipThermalCamera;
    public static ConfigEntry<bool>? DiagSkipThermalCameraExtras;

    public static bool Diag(ConfigEntry<bool>? entry) => DiagnosticsEnabled && entry != null && entry.Value;

    public static ConfigEntry<bool>? DisableThermalOverlays;

    // Null in release builds and without Borkel's external API; null counts as on.
    public static ConfigEntry<bool>? FusedDisplayThroughBorkel;

    // Light of the tube image that passes the fused goggles' beam combiner. Release value fixed
    // here; tunable in a debug build.
    public static readonly ThermalSetting<float> FusedCombinerTransmission = new() { Default = 0.8f };

    // Holosun optic.
    public static readonly ThermalSetting<float> HeatFloor = new() { Default = 0.1403756f };
    public static readonly ThermalSetting<float> HeatGain = new() { Default = 2.5f };
    public static readonly ThermalSetting<float> HeatContrast = new() { Default = 0.6f };

    public static readonly ThermalSetting<float> TraceThreshold = new() { Default = 0.5f };
    public static readonly ThermalSetting<float> TraceSoftness = new() { Default = 0.15f };
    public static readonly ThermalSetting<float> TraceBrightness = new() { Default = 1.2f };
    public static readonly ThermalSetting<float> OutlineIntensity = new() { Default = 3.0f };
    public static readonly ThermalSetting<float> OutlineWidth = new() { Default = 0.005f };
    public static readonly ThermalSetting<float> GlowWidth = new() { Default = 0.004f };
    public static readonly ThermalSetting<float> GlowIntensity = new() { Default = 0.3f };

    public static readonly ThermalSetting<Color> HotColor = new() { Default = DefaultHotColour };
    public static readonly ThermalSetting<Color> ColdColor = new() { Default = DefaultColdColour };

    public static readonly ThermalSetting<int> CompositeMode = new() { Default = 2 };

    public static readonly ThermalSetting<float> CompassNorthOffset = new() { Default = 0f };

    public static readonly ThermalSetting<bool> DebugShowRawHeat = new() { Default = false };
    public static readonly ThermalSetting<bool> DebugShowSensorInput = new() { Default = false };
    public static readonly ThermalSetting<bool> ZoneDebugFill = new() { Default = false };

    public void Init(ConfigFile cfg)
    {
        // Release F12: these three, plus the keys (KeyboardConfigSection). Everything else uses its built-in value.
        var release = new SectionBinder(cfg, ConfigSections.Thermal);

        DisableThermalOverlays = release.Entry("Disable Thermal Overlays", false, "Turn off the thermal overlay and HUD on the fusion night vision goggles, leaving plain night vision.");
        ThermalWorld.Enabled = release.Entry("Thermal Simulation", true, "Every thermal device (T-7, thermal scopes, Holosun, the goggles) shows temperatures worked out by this mod: sun and shade, sky, weather, distance, bodies, gear, hot barrels and blood. Off: the game's own thermal image.");
        ThermalWorld.SunShadows = release.Entry("Thermal Sun Shadows", true, "Shaded ground and walls read cooler than sunlit ones. Costs a shadow render on each thermal camera (the goggles' sensor, the T-7, thermal scopes).");

        ThermalDeviceProfiles.Init();

        if (!TuningEnabled) { return; }

        ThermalWorld.ShadowDistance = release.Entry("Thermal Shadow Distance", 80f, "Metres. How far the thermal sun shadows reach. Shorter is cheaper.", new AcceptableValueRange<float>(20f, 300f));
        ThermalWorld.ShadowCascades = release.Entry("Thermal Shadow Cascades", 2, "1, 2 or 4. How many slices the thermal sun shadows are drawn in; each slice redraws the shadow-casting scene. Fewer is cheaper and softer. Never more than your own shadow setting; your normal view keeps its own.", new AcceptableValueList<int>(1, 2, 4));

        if (BorkelNvg.Api)
        {
            FusedDisplayThroughBorkel = release.Entry("Fused Display Through Borkel NVGs", true, "The fusion goggles show their thermal and HUD as a display inside Borkel's night vision, behind the tubes, like the real rear-projection goggles: in its own colour, not amplified, and through the same eyepiece (distortion, vignette, housing). Off: drawn on top of his image as before.");
        }

        if (BorkelNvg.Api)
        {
            release.Bind(EcotiProjection.Brightness, "ECOTI Brightness", "How brightly the ECOTI clip-on shines its picture into the tube. The tube amplifies it with the scene, so it looks bolder on dark nights.", new AcceptableValueRange<float>(0.01f, 0.4f));
        }

        release.Bind(HolosunHud.Enabled, "Holosun HUD", "Show the zoom and battery on the Holosun DRS-TH's and DRS-NV's screens.");

        if (BorkelNvg.Api)
        {
            new SectionBinder(cfg, ConfigSections.DebugTubeAccessories, 900).Bind(EcotiProjection.Transmission, "ECOTI Combiner", "How much of the scene's light still gets into the objective past the ECOTI, 0-1. An estimate.", new AcceptableValueRange<float>(0.3f, 1f));
            new SectionBinder(cfg, ConfigSections.DebugTubeAccessories).Bind(FusedCombinerTransmission, "Fused Display Combiner", "How much of the tube image passes the fused goggles' beam combiner, 0-1. An estimate; real combiners lose some of the tube's light.", new AcceptableValueRange<float>(0.3f, 1f));
        }

        var general = new SectionBinder(cfg, ConfigSections.DebugGeneral);
        const string note = " Takes effect the next time the goggles go on.";

        general.Bind(AimView.OtherEyeLight, "Other Eye While Aiming", "Brightness of the other eye's dim thermal while aiming, against not aiming. 1 = no change.", new AcceptableValueRange<float>(0f, 1f));
        general.Bind(AimView.SlideInstead, "Slide Goggle When Aiming", "Slide the goggle view over the gun instead of bringing the gun over to one eye. Off: none of it runs.");

        foreach (var side in AimView.Sides)
        {
            general.Bind(side.Shift, $"Aim Side: {side.Name}", "Where the sights come up while aiming with this goggle down, in screen heights right of the middle (negative: left).", new AcceptableValueRange<float>(-0.4f, 0.4f));
        }

        general.Bind(CompassNorthOffset, "HUD Compass North Offset", "Degrees added to the HUD compass heading. Adjust until it agrees with the in-game compass.", new AcceptableValueRange<float>(-180f, 180f));
        general.Bind(CompositeMode, "Composite Mode", "Where the goggle overlay is drawn. 2 (default) draws after upscaling when the game upscales.", new AcceptableValueRange<int>(0, 2), advanced: true);
        general.Bind(ZoneDebugFill, "Zone Debug Fill", "Fill the thermal zones with flat colour (magenta; the right-eye cue cyan) to check their placement.");
        general.Bind(DebugShowRawHeat, "Show Raw Heat", "Goggles: red = heat used to decide what is hot, green = heat after Auto Gain. Also affects the Holosun.");
        general.Bind(DebugShowSensorInput, "Show Sensor Input", "Goggles only: show the image the game renders for the thermal sensor, before any of this mod's processing.");

        DiagSkipOverlayCamera = general.Entry("Diagnostics: Skip Overlay Camera", false, "Do not build the camera that draws the thermal and HUD onto the screen. The view will have no overlay." + note, advanced: true);
        DiagSkipHud = general.Entry("Diagnostics: Skip HUD", false, "Do not build the HUD or its camera." + note, advanced: true);
        DiagSkipThermalCamera = general.Entry("Diagnostics: Skip Thermal Camera", false, "Do not build the thermal camera. The overlay will have no thermal image." + note, advanced: true);
        DiagSkipThermalCameraExtras = general.Entry("Diagnostics: Skip Thermal Camera Extras", false, "Build the thermal camera without the VolumetricLightRenderer and ChromaticAberration it normally gets. The thermal camera may fail to build; the log will say." + note, advanced: true);

        // The thermal model (all devices). Needs Thermal Simulation on.
        var heat = new SectionBinder(cfg, ConfigSections.DebugHeatModel);

        // Environment.
        heat.Bind(ThermalWorld.SeasonOffset, "Season Temperature Offset", "Degrees C added to every season's typical air temperature (summer 18, spring 9, autumn 8, early spring and late autumn 2, winter -8, each swinging cooler at dawn and warmer mid-afternoon).", new AcceptableValueRange<float>(-15f, 15f));
        heat.Bind(ThermalWorld.UseWeatherTemperature, "Use Weather Temperature", "Use the game's weather temperature instead of the season's. Off by default: the game's value doesn't follow the season (8 C in a winter raid).");
        heat.Bind(ThermalWorld.AirTemperature, "Air Temperature", "Degrees C, the day's mean air temperature when the season isn't known (outside raids).", new AcceptableValueRange<float>(-30f, 45f));
        heat.Bind(ThermalWorld.DiurnalSwing, "Day/Night Swing", "Degrees C between the coolest air (dawn) and the warmest (mid-afternoon) when the season isn't known. Seasons use their own. Reduced under cloud.", new AcceptableValueRange<float>(0f, 20f));
        heat.Bind(ThermalWorld.SolarHeating, "Solar Heating", "Degrees C a black surface facing a clear midday summer sun rises above the air. Paler surfaces absorb less; other seasons' weaker sun scales this down.", new AcceptableValueRange<float>(0f, 50f));
        heat.Bind(ThermalWorld.StoredHeat, "Stored Heat", "Degrees C a black surface still holds after a full day of sun. Keeps roads and walls warm into the night.", new AcceptableValueRange<float>(0f, 30f));
        heat.Bind(ThermalWorld.StoredHeatHours, "Stored Heat Hours", "Game hours for stored heat to build up and fade.", new AcceptableValueRange<float>(0.5f, 12f));
        heat.Bind(ThermalWorld.SkyCooling, "Sky Cooling", "Degrees C a surface facing a clear sky drops below the air (strongest on clear nights).", new AcceptableValueRange<float>(0f, 15f));
        heat.Bind(ThermalWorld.MaterialEmissivity, "Metal Reflections", "Bare metal emits little heat and mirrors its surroundings (cold sky above, air below). Off: everything is treated as matte.");
        heat.Bind(ThermalWorld.ClearAirExtinction, "Clear Air Extinction", "Per km. How fast clear air pulls distant temperatures towards the air temperature.", new AcceptableValueRange<float>(0f, 2f));
        heat.Bind(ThermalWorld.FogExtinction, "Fog Extinction", "Per km, added at full fog.", new AcceptableValueRange<float>(0f, 30f));
        heat.Bind(ThermalWorld.FullFog, "Full Fog Value", "The game's weather fog value that counts as full fog (the heat probe logs the current value).", new AcceptableValueRange<float>(0.005f, 1f), advanced: true);
        heat.Bind(ThermalWorld.RainExtinction, "Rain Extinction", "Per km, added in heavy rain.", new AcceptableValueRange<float>(0f, 10f));

        // Display range (auto gain).
        heat.Bind(ThermalWorld.ImagerSigmaBelow, "Imager Range Below", "T-7 and thermal scopes: how far below the view's average temperature the cold end of the display sits, in standard deviations of the view.", new AcceptableValueRange<float>(0f, 5f));
        heat.Bind(ThermalWorld.ImagerSigmaAbove, "Imager Range Above", "T-7 and thermal scopes: how far above the average the hot end sits.", new AcceptableValueRange<float>(0.5f, 10f));
        heat.Bind(ThermalWorld.ImagerMinSpan, "Imager Minimum Span", "Degrees C. The display never stretches a narrower range than this, so a flat scene doesn't turn into noise.", new AcceptableValueRange<float>(1f, 60f));
        heat.Bind(ThermalWorld.FusedSigmaBelow, "Fused Range Below", "Goggles and Holosun: the same, kept low so the background stays near the bottom where the trace and heat-key thresholds expect it.", new AcceptableValueRange<float>(0f, 5f));
        heat.Bind(ThermalWorld.FusedSigmaAbove, "Fused Range Above", "Goggles and Holosun: how far above the average the hot end sits.", new AcceptableValueRange<float>(0.5f, 10f));
        heat.Bind(ThermalWorld.FusedMinSpan, "Fused Minimum Span", "Degrees C. Goggles and Holosun.", new AcceptableValueRange<float>(1f, 60f));
        heat.Bind(ThermalWorld.GainSeconds, "Auto Gain Speed", "T-7 and thermal scopes: seconds for the display range to settle after the view changes.", new AcceptableValueRange<float>(0.1f, 5f));
        heat.Bind(ThermalWorld.FusedGainSeconds, "Fused Auto Gain Speed", "Goggles and Holosun: seconds for the display range to settle after the view changes. Slower keeps the picture steady when you raise the sight or a person walks into view.", new AcceptableValueRange<float>(0.1f, 10f));
        heat.Bind(ThermalWorld.SkyGainWeight, "Sky Weight", "How much sky counts towards the display range: 0 = ignored, 1 = like ground.", new AcceptableValueRange<float>(0f, 1f), advanced: true);
        heat.Bind(ThermalWorld.HolosunFixedRange, "Holosun Steady Range", "The Holosun reads against the air temperature (a fixed span around it, the same in every season) instead of adjusting to the view, so it never re-settles when you aim or someone walks into view. Off: Fused auto gain like the goggles.");
        heat.Bind(ThermalWorld.FixedRange, "Fixed Range", "Debug: no auto gain; the display runs from 5 C under the air temperature to 25 C over it.", advanced: true);

        // Warm objects.
        heat.Bind(ThermalHeatLayer.Enabled, "Bodies and Gear", "Draw bodies, worn gear, weapon barrels and other warm objects at the temperatures below. Off: they read as plain surfaces.");
        heat.Bind(ThermalHeatLayer.SkinWarmth, "Skin Warmth", "How much of the body's heat bare skin shows: 0 = air temperature, 1 = core body temperature.", new AcceptableValueRange<float>(0f, 1f));
        heat.Bind(ThermalHeatLayer.ClothingWarmth, "Clothing Warmth", "How much of the body's heat clothing shows: 0 = air temperature, 1 = core body temperature.", new AcceptableValueRange<float>(0f, 1f));
        heat.Bind(ThermalHeatLayer.ExertionHeat, "Exertion Heat", "Degrees C a player's skin rises after a long sprint. Builds over about a minute of running and fades over a few minutes of rest; more of the heat also shows through clothing. 0 = off.", new AcceptableValueRange<float>(0f, 6f));
        heat.Bind(ThermalHeatLayer.GearWarmth, "Gear Warmth", "The same for worn gear (vests, rigs, backpacks, helmets).", new AcceptableValueRange<float>(0f, 1f));
        heat.Bind(ThermalHeatLayer.BarrelCPerOverheat, "Barrel Heating", "Degrees C a barrel's throat gains per 1% of the game's weapon overheat. Every other part of the weapon (gas block, muzzle device, suppressor, receiver, handguard, fittings) takes its own share of it, with its own delay. 2.5 puts a barrel near 100 C after about one magazine.", new AcceptableValueRange<float>(0f, 10f));
        heat.Bind(ThermalBloodHeat.Enabled, "Blood", "Fresh blood (on walls and floors, under bleeding players, and on wounds) reads warm and cools to the air temperature.");
        heat.Bind(ThermalBloodHeat.CoolingTime, "Blood Cooling Time", "Seconds for spilled blood to lose about two thirds of its heat. Wounds on a body keep the body's own temperature instead.", new AcceptableValueRange<float>(5f, 600f));
        heat.Bind(ThermalBloodHeat.Size, "Blood Size", "Scales the warm patch drawn for each blood mark.", new AcceptableValueRange<float>(0.25f, 3f));
        heat.Bind(ThermalFootprints.Enabled, "Footprints", "Footprints show in thermal. In snow the track itself shows - warmer than the snow around it at night (its floor sees less of the cold sky), cooler by day (its walls shade it) - until new snow fills it. Leaf litter the same, weaker. On cold ground a boot leaves a little warmth for about a minute.");
        heat.Bind(ThermalFootprints.Strength, "Footprint Strength", "Scales every footprint's temperature difference.", new AcceptableValueRange<float>(0f, 3f), advanced: true);
        heat.Bind(ThermalGlass.Enabled, "Opaque Glass", "Glass blocks thermal, as it does in reality: windows, visors, lenses and sight windows show their own temperature (near the air, plus a reflection of the sky) and hide whatever is behind them.");
        heat.Bind(ThermalHeatLayer.Range, "Range", "Metres. Warm objects farther away read as plain surfaces.", new AcceptableValueRange<float>(25f, 1500f));

        // These settings only drive the Holosun sight; the goggles have their own per-goggle sections.
        var holosun = new SectionBinder(cfg, ConfigSections.DebugHolosun);

        holosun.Bind(HotColor, "Hot Colour", "");
        holosun.Bind(ColdColor, "Cold Colour", "");
        holosun.Bind(HeatFloor, "Heat Floor", "Cold cutoff.", new AcceptableValueRange<float>(0f, 1f));
        holosun.Bind(HeatGain, "Heat Gain", "", new AcceptableValueRange<float>(1f, 4f));
        holosun.Bind(HeatContrast, "Heat Contrast", "Below 1 brightens mid heat.", new AcceptableValueRange<float>(0.2f, 3f));
        holosun.Bind(TraceThreshold, "Trace Threshold", "How hot something must be to show in Trace mode.", new AcceptableValueRange<float>(0f, 1f));
        holosun.Bind(TraceSoftness, "Trace Softness", "", new AcceptableValueRange<float>(0.01f, 0.5f));
        holosun.Bind(TraceBrightness, "Trace Brightness", "", new AcceptableValueRange<float>(0f, 2f));
        holosun.Bind(GlowWidth, "Trace Glow Width", "", new AcceptableValueRange<float>(0f, 0.02f));
        holosun.Bind(GlowIntensity, "Trace Glow Intensity", "", new AcceptableValueRange<float>(0f, 1f));
        holosun.Bind(OutlineIntensity, "Outline Intensity", "", new AcceptableValueRange<float>(0f, 5f));
        holosun.Bind(OutlineWidth, "Outline Width", "", new AcceptableValueRange<float>(0.001f, 0.02f));

        holosun.Bind(ThermalWorld.HolosunSensorColumns, "Sensor Resolution", "Columns of the DRS-TH's sensor. The real one is 256 x 192. 0 = as sharp as the scope is rendered.", new AcceptableValueRange<int>(0, 1024));
        holosun.Bind(HolosunNightVision.MaxGain, "NV: Max Gain", "DRS-NV: stops the sensor can brighten the scene by.", new AcceptableValueRange<float>(0f, 8f));
        holosun.Bind(HolosunNightVision.Noise, "NV: Noise", "DRS-NV: scales the sensor's noise.", new AcceptableValueRange<float>(0f, 4f));
        holosun.Bind(HolosunNightVision.TargetBrightness, "NV: Target Brightness", "DRS-NV: how bright the sensor tries to make the picture.", new AcceptableValueRange<float>(0.02f, 0.5f));
        holosun.Bind(HolosunNightVision.DisplayBrightness, "NV: Display Brightness", "DRS-NV: the screen in the sight.", new AcceptableValueRange<float>(0.1f, 2f));
        holosun.Bind(HolosunHud.Opacity, "HUD: Opacity", "", new AcceptableValueRange<float>(0f, 1f));
        holosun.Bind(HolosunHud.Scale, "HUD: Scale", "Scales the whole HUD about its centre.", new AcceptableValueRange<float>(0.25f, 2f));
        holosun.Bind(HolosunHud.OffsetX, "HUD: Offset X", "In HUD canvas units (the sight's screen is 1440 x 1080).", new AcceptableValueRange<float>(-720f, 720f));
        holosun.Bind(HolosunHud.OffsetY, "HUD: Offset Y", "In HUD canvas units.", new AcceptableValueRange<float>(-540f, 540f));

        foreach (var profile in ThermalDeviceProfiles.All)
        {
            new ThermalDeviceConfigSection(profile).Init(cfg);
        }
    }
}
