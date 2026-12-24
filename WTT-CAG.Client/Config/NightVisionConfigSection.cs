using BepInEx.Configuration;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Config;

// Accessories on the goggle tubes (Tarsier Eclipse iris; the ECOTI's settings are in ThermalConfigSection). The iris key is
// in KeyboardConfigSection with the other keys.
public class NightVisionConfigSection : IConfigSection
{
    // Null unless BuildFlags.DebugBuild.
    internal static ConfigEntry<float>? IrisStepStops;
    internal static ConfigEntry<float>? IrisMinOpening;
    internal static ConfigEntry<string>? TestTarsierTubes;

    public void Init(ConfigFile cfg)
    {
        // Everything here is for the Tarsier, which only runs alongside Borkel's NVGs.
        if (!BuildFlags.DebugBuild || !Core.Compat.BorkelNvg.Available) { return; }

        var debug = new SectionBinder(cfg, ConfigSections.DebugTubeAccessories);

        IrisStepStops = debug.Entry("Iris Step (stops)", 1f / 3f, "How far one scroll notch turns the Tarsier iris, in stops. One stop halves the light.", new AcceptableValueRange<float>(0.1f, 2f));
        IrisMinOpening = debug.Entry("Iris Pinhole", 0.09f, "How open the iris is when fully closed, as a fraction of the full diameter. 0.09 is about 7 stops, and brings sharp focus in to about 0.45 m (18 inches), what the maker claims for it.", new AcceptableValueRange<float>(0.01f, 0.5f));
        TestTarsierTubes = debug.Entry("Test Tarsier Tubes", "", "Until the items are wired up: tube numbers that act as if they had a Tarsier, e.g. 0 for a monocular, 0,1 for both eyes, 0,1,2,3 for a quad. Tubes follow Borkel's layout order: binocular 0 left, 1 right; quad 0 outer left to 3 outer right. Empty turns it off.");
    }
}
