using BepInEx.Configuration;
using WTT_CAG.Client.Content.Celestial;
using WTT_CAG.Client.Content.Ground;

namespace WTT_CAG.Client.Config;

// Footprints and the sun: changes to the world itself, not to any device.
public class WorldConfigSection : IConfigSection
{
    public void Init(ConfigFile cfg)
    {
        var world = new SectionBinder(cfg, ConfigSections.World);

        world.Bind(Footprints.Enabled, "Footprints", "Every player leaves footprints: pressed into snow, scuffed through autumn leaves, and in wet soft ground. New snow, falling leaves, wind and drying fill them in over time, so their state shows how long ago someone passed. Also shown in thermal.");
        world.Bind(FootprintDecals.Enabled, "Visible Footprints", "Draw the footprints in the normal view (and through scopes). Off: they only show in thermal.");
        world.Bind(FootprintDecals.DrawDistance, "Footprint Draw Distance", "How far away footprints are drawn, in metres.", new AcceptableValueRange<float>(20f, 150f), advanced: true);
        world.Bind(RealSun.Enabled, "Seasonal Sun Path", "The sun follows its real path for the season at Tarkov's latitude: low and short in winter (about 9 degrees at noon in January), high in summer (about 54). Off: the game's own path, the same all year.");
        world.Bind(RealSun.Latitude, "Latitude", "Where the sun is worked out for, degrees north. Tarkov's region, on the Gulf of Finland west of St Petersburg, is about 59.7.", new AcceptableValueRange<float>(40f, 70f), advanced: true);
    }
}
