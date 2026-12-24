namespace WTT_CAG.Client.Core;

// true: every setting in F12, the accessory editor and all info logging. Saved .cfg values override the built-in ones.
// false (release): F12 has the thermal, simulation and sun shadow switches and the keys; only warnings and errors are logged.
public static class BuildFlags
{
    // static readonly rather than const, so code behind a false flag does not warn as unreachable.
    public static readonly bool DebugBuild = true;

    // The helmet accessory editor (its key, inspect-window hooks and pose saving). Saved poses are
    // applied in every build; only editing them is limited to debug builds.
    public static bool HelmetAccessoryEditing => DebugBuild;
}
