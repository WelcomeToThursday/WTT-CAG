using UnityEngine;

using BepInEx.Configuration;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Core;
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
        // Release F12: this, plus the mode and zoom keys (KeyboardConfigSection), all in one section.
        DisableThermalOverlays = new SectionBinder(cfg, ConfigSections.Thermal).Entry("Disable Thermal Overlays", false, "Turn off the thermal overlay and HUD on the fusion night vision goggles, leaving plain night vision.");

        ThermalDeviceProfiles.Init();

        if (!TuningEnabled) { return; }

        var general = new SectionBinder(cfg, ConfigSections.DebugGeneral);
        const string note = " Takes effect the next time the goggles go on.";

        general.Bind(CompassNorthOffset, "HUD Compass North Offset", "Degrees added to the HUD compass heading. Adjust until it agrees with the in-game compass.", new AcceptableValueRange<float>(-180f, 180f));
        general.Bind(CompositeMode, "Composite Mode", "Where the goggle overlay is drawn. 2 (default) draws after upscaling when the game upscales.", new AcceptableValueRange<int>(0, 2), advanced: true);
        general.Bind(ZoneDebugFill, "Zone Debug Fill", "Fill the thermal zones with flat colour (magenta; the right-eye cue cyan) to check their placement.");
        general.Bind(DebugShowRawHeat, "Show Raw Heat", "Goggles: red = heat used to decide what is hot, green = heat after Auto Gain. Also affects the Holosun.");
        general.Bind(DebugShowSensorInput, "Show Sensor Input", "Goggles only: show the image the game renders for the thermal sensor, before any of this mod's processing.");

        DiagSkipOverlayCamera = general.Entry("Diagnostics: Skip Overlay Camera", false, "Do not build the camera that draws the thermal and HUD onto the screen. The view will have no overlay." + note, advanced: true);
        DiagSkipHud = general.Entry("Diagnostics: Skip HUD", false, "Do not build the HUD or its camera." + note, advanced: true);
        DiagSkipThermalCamera = general.Entry("Diagnostics: Skip Thermal Camera", false, "Do not build the thermal camera. The overlay will have no thermal image." + note, advanced: true);
        DiagSkipThermalCameraExtras = general.Entry("Diagnostics: Skip Thermal Camera Extras", false, "Build the thermal camera without the VolumetricLightRenderer and ChromaticAberration it normally gets. The thermal camera may fail to build; the log will say." + note, advanced: true);

        // The goggles' own heat model (all goggles).
        var heat = new SectionBinder(cfg, ConfigSections.DebugHeatModel);

        heat.Bind(ThermalHeatLayer.Enabled, "Enabled", "Goggles: draw bodies, worn gear and weapon barrels at temperatures this mod works out, instead of relying on the game's colour-based values (and on whichever material shaders are installed). Off: the game's values only.");
        heat.Bind(ThermalHeatLayer.AmbientC, "Ambient Temperature", "Degrees C that reads as no heat. Skin at 37 C reads 0.9, anything at 60 C or more reads 1.", new AcceptableValueRange<float>(-20f, 35f));
        heat.Bind(ThermalHeatLayer.ClothingWarmth, "Clothing Warmth", "How much of the body's heat clothing shows: 0 = ambient, 1 = as hot as skin.", new AcceptableValueRange<float>(0f, 1f));
        heat.Bind(ThermalHeatLayer.GearWarmth, "Gear Warmth", "The same for worn gear (vests, rigs, backpacks, helmets).", new AcceptableValueRange<float>(0f, 1f));
        heat.Bind(ThermalHeatLayer.BarrelCPerOverheat, "Barrel Heating", "Degrees C a barrel gains per 1% of the game's weapon overheat. 2.5 puts a barrel near 100 C after about one magazine.", new AcceptableValueRange<float>(0f, 10f));
        heat.Bind(ThermalBloodHeat.Enabled, "Blood", "Fresh blood (on walls and floors, under bleeding players, and on wounds) reads warm and cools to ambient. Needs Enabled.");
        heat.Bind(ThermalBloodHeat.CoolingTime, "Blood Cooling Time", "Seconds for spilled blood to lose about two thirds of its heat. Wounds on a body keep the body's own temperature instead.", new AcceptableValueRange<float>(5f, 600f));
        heat.Bind(ThermalBloodHeat.Size, "Blood Size", "Scales the warm patch drawn for each blood mark.", new AcceptableValueRange<float>(0.25f, 3f));
        heat.Bind(ThermalHeatLayer.Range, "Range", "Metres. Warm objects farther away are left to the game's values.", new AcceptableValueRange<float>(25f, 1000f));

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

        foreach (var profile in ThermalDeviceProfiles.All)
        {
            new ThermalDeviceConfigSection(profile).Init(cfg);
        }
    }
}
