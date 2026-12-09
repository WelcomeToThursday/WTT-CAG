using BepInEx.Configuration;
using UnityEngine;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Config;

public class KeyboardConfigSection : IConfigSection
{
    internal static ConfigEntry<KeyboardShortcut>? ThermalModeKey;
    internal static ConfigEntry<KeyboardShortcut>? ThermalZoomKey;

    // Null unless BuildFlags.DebugBuild.
    internal static ConfigEntry<KeyboardShortcut>? HeatProbeKey;

    // Null unless BuildFlags.HelmetAccessoryEditing.
    internal static ConfigEntry<KeyboardShortcut>? HelmetAccessoryEditKey;

    public void Init(ConfigFile cfg)
    {
        // Listed under Disable Thermal Overlays (order 1000) in the Thermal section.
        var thermal = new SectionBinder(cfg, ConfigSections.Thermal, 900);

        ThermalModeKey = thermal.Entry("Thermal Mode Key", new KeyboardShortcut(KeyCode.None), "Steps the worn goggle through its thermal modes. On the fused goggles the last step switches the thermal off.");
        ThermalZoomKey = thermal.Entry("Thermal Zoom Key", new KeyboardShortcut(KeyCode.None), "Steps the worn goggle through its digital zoom levels, on goggles that have them.");

        if (BuildFlags.DebugBuild)
        {
            var debug = new SectionBinder(cfg, ConfigSections.DebugGeneral, 2000);

            HeatProbeKey = debug.Entry("Heat Probe Key", new KeyboardShortcut(KeyCode.None), "With a thermal device on (goggles, T-7 or a thermal scope), logs the thermal model's inputs and the temperatures it worked out (display range, the view, the crosshair), what is under the crosshair, every warm object in view, and on the goggles what the sensor measured there.");
        }

        if (!BuildFlags.HelmetAccessoryEditing) { return; }

        var accessories = new SectionBinder(cfg, ConfigSections.HelmetAccessories);

        HelmetAccessoryEditKey = accessories.Entry("Editor Key", new KeyboardShortcut(KeyCode.None), "With a helmet's inspect window open, starts or stops fitting the position and angle of its mounted accessories (lights, strobes, mounts). Saved per helmet model.");
    }
}
