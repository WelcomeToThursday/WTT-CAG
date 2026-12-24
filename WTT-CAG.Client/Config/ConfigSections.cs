using BepInEx.Configuration;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Config;

// F12 layout. Release builds show Thermal and World. Debug builds add the "(debug)" sections, which sort
// after it: General, Holosun Optic, one per goggle, and Helmet Accessories.
internal static class ConfigSections
{
    public const string Thermal = "Thermal";
    public const string World = "World";
    public const string Goggles = "Goggles";
    public const string DebugGeneral = "Thermal (debug) - General";
    public const string DebugHolosun = "Thermal (debug) - Holosun Optic";
    public const string DebugHeatModel = "Thermal (debug) - Heat Model";
    public const string DebugGogglePrefix = "Thermal (debug) - Goggle: ";
    public const string HelmetAccessories = "Helmet Accessories (debug)";
    public const string DebugTubeAccessories = "Thermal (debug) - Tube Accessories";
}

// Binds one section's settings in the order they are written: ConfigurationManager lists higher
// Order first, so each call gets the next lower number.
internal sealed class SectionBinder(ConfigFile cfg, string section, int startOrder = 1000)
{
    private int _order = startOrder;

    public void Bind<T>(ThermalSetting<T> setting, string key, string description, AcceptableValueBase? range = null, bool advanced = false)
    {
        setting.Bind(cfg, section, key, description, range, Attributes(advanced));
    }

    public ConfigEntry<T> Entry<T>(string key, T value, string description, AcceptableValueBase? range = null, bool advanced = false)
    {
        return cfg.Bind(section, key, value, new ConfigDescription(description, range, Attributes(advanced)));
    }

    private CAGConfigurationManagerAttributes Attributes(bool advanced)
    {
        return new CAGConfigurationManagerAttributes { Order = _order--, IsAdvanced = advanced ? true : null };
    }
}
