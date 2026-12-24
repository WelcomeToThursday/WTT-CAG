using BepInEx.Configuration;
using WTT_CAG.Client.Content.Celestial;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Content.Ground;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Config;

// Neck strain, footprints and the sun. Debug builds only; release uses the built-in values.
public class WorldConfigSection : IConfigSection
{
    public void Init(ConfigFile cfg)
    {
        if (!BuildFlags.DebugBuild) { return; }

        var goggles = new SectionBinder(cfg, ConfigSections.Goggles);

        goggles.Bind(NeckStrain.Enabled, "Neck Strain", "Goggles worn down tire your neck: heavier ones, and anything clipped to the front of the tubes, sooner. You turn more slowly as it builds, then your head starts to hurt. Flip them up to rest.");
        goggles.Bind(NeckStrain.LookSlowdown, "Weight Slows Looking", "How much weight on the front of the helmet slows your look speed. 1 = 1-2% with a PVS-14, up to about 13% with a dual tube, nothing with a counterweighted GPNVG-18. 0 = off.", new AcceptableValueRange<float>(0f, 2f));
        goggles.Bind(NeckStrain.Speed, "Neck Strain Speed", "How fast it builds and fades. 1 = a GPNVG-18 takes about 20 minutes to reach full strain.", new AcceptableValueRange<float>(0.1f, 5f));

        var world = new SectionBinder(cfg, ConfigSections.World);

        world.Bind(Footprints.Enabled, "Footprints", "Every player leaves footprints: pressed into snow, scuffed through autumn leaves, and in wet soft ground. New snow, falling leaves, wind and drying fill them in over time, so their state shows how long ago someone passed. Also shown in thermal.");
        world.Bind(FootprintDecals.Enabled, "Visible Footprints", "Draw the footprints in the normal view (and through scopes). Off: they only show in thermal.");
        world.Bind(FootprintDecals.DrawDistance, "Footprint Draw Distance", "How far away footprints are drawn, in metres.", new AcceptableValueRange<float>(20f, 150f), advanced: true);
        world.Bind(RealSun.Enabled, "Seasonal Sun Path", "The sun follows its real path for the season at Tarkov's latitude: low and short in winter (about 9 degrees at noon in January), high in summer (about 54). Off: the game's own path, the same all year.");
        world.Bind(RealSun.Latitude, "Latitude", "Where the sun is worked out for, degrees north. Tarkov's region, on the Gulf of Finland west of St Petersburg, is about 59.7.", new AcceptableValueRange<float>(40f, 70f), advanced: true);
    }
}
