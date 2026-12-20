using BepInEx.Configuration;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Config;

// Accessories on the goggle tubes (Tarsier Eclipse iris; the ECOTI clip-on to follow). The iris key is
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
        IrisMinOpening = debug.Entry("Iris Pinhole", 0.04f, "How open the iris is when fully closed, as a fraction of the full diameter. The real one closes to a pinhole. 0.04 is about 9.3 stops.", new AcceptableValueRange<float>(0.01f, 0.5f));
        TestTarsierTubes = debug.Entry("Test Tarsier Tubes", "", "Until the items are wired up: tube numbers that act as if they had a Tarsier, e.g. 0 for a monocular, 0,1 for both eyes, 0,1,2,3 for a quad. Tubes follow Borkel's layout order: binocular 0 left, 1 right; quad 0 outer left to 3 outer right. Empty turns it off.");
    }
}
