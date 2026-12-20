using System;
using Comfort.Common;
using EFT;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Celestial;

// The sun's real path for the season. The game's sky (TOD_Sky) already works the sun out
// astronomically, from a date, a latitude and the clock, but the date it is given doesn't follow the
// game's seasons, so the sun runs a summer path all year: 33 degrees up at a quarter to ten in winter,
// where the real winter sun at 60 N has barely risen.
//
// While TOD_Sky.UpdateCelestials runs (RealSunPatch), the sky is lent:
//   - a date in the current season: the game's own date if it is already in the season's months,
//     otherwise the middle of the season (winter 15 Jan, early spring 25 Mar, spring 1 May,
//     summer 1 Jul, autumn 1 Oct, late autumn 15 Nov);
//   - Tarkov's real latitude, about 59.7 N (the Gulf of Finland coast west of St Petersburg).
// Both are given back straight after, so nothing else in the game sees them. The clock, the longitude
// and the time zone are left alone, so the sun still peaks when the game's clock says it does.
//
// Highest the sun gets at 59.7 N: about 9 degrees in mid-January, 30 at the equinoxes, 54 at midsummer.
// Winter days are short: about six and a half hours of sun in mid-January, centred on the sky's noon.
public static class RealSun
{
    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> Latitude = new() { Default = 59.7f };

    // True when the sky is being given the season's path this raid.
    public static bool Active => Enabled.Value && _applied;
    private static bool _applied;

    private static GameWorld? _loggedWorld;

    public struct Lent
    {
        public bool Changed;
        public float Latitude;
        public int Year, Month, Day;
    }

    // From RealSunPatch's prefix.
    public static Lent Lend(TOD_Sky sky)
    {
        var lent = new Lent();

        if (!Enabled.Value || sky.World == null || sky.Cycle == null) { _applied = false; return lent; }

        var season = Season();

        if (season == null) { _applied = false; return lent; }

        var cycle = sky.Cycle;

        lent.Changed = true;
        lent.Latitude = sky.World.Latitude;
        lent.Year = cycle.Year;
        lent.Month = cycle.Month;
        lent.Day = cycle.Day;

        var (month, day) = DateFor(season.Value, cycle.Month, cycle.Day);

        sky.World.Latitude = Mathf.Clamp(Latitude.Value, -89f, 89f);
        cycle.Month = month;
        cycle.Day = day;

        _applied = true;
        Log(season.Value, lent, month, day);

        return lent;
    }

    // From RealSunPatch's postfix.
    public static void GiveBack(TOD_Sky sky, Lent lent)
    {
        if (!lent.Changed || sky.World == null || sky.Cycle == null) { return; }

        sky.World.Latitude = lent.Latitude;
        sky.Cycle.Year = lent.Year;
        sky.Cycle.Month = lent.Month;
        sky.Cycle.Day = lent.Day;
    }

    private static ESeasonStatus? Season()
    {
        var world = Singleton<GameWorld>.Instance;

        return world != null && world.SeasonsController != null ? world.SeasonsController.Status : null;
    }

    // The game's date if it is already in this season's months; otherwise the middle of the season.
    private static (int Month, int Day) DateFor(ESeasonStatus season, int gameMonth, int gameDay)
    {
        var (months, middle) = season switch
        {
            ESeasonStatus.Winter => (new[] { 12, 1, 2 }, (1, 15)),
            ESeasonStatus.SpringEarly => (new[] { 3 }, (3, 25)),
            ESeasonStatus.Spring => (new[] { 4, 5 }, (5, 1)),
            ESeasonStatus.Summer or ESeasonStatus.Storm => (new[] { 6, 7, 8 }, (7, 1)),
            ESeasonStatus.Autumn => (new[] { 9, 10 }, (10, 1)),
            ESeasonStatus.AutumnLate => (new[] { 11 }, (11, 15)),
            _ => (Array.Empty<int>(), (gameMonth, gameDay))
        };

        return Array.IndexOf(months, gameMonth) >= 0 ? (gameMonth, Mathf.Clamp(gameDay, 1, 28)) : middle;
    }

    private static void Log(ESeasonStatus season, Lent game, int month, int day)
    {
        var world = Singleton<GameWorld>.Instance;

        if (world == _loggedWorld) { return; }

        _loggedWorld = world;

        CagLog.Info($"[WTT-CAG] Sun: season {season} - the sky's date {game.Year:D4}-{game.Month:D2}-{game.Day:D2} at {game.Latitude:F1} N "
                    + $"(noon sun {NoonElevation(game.Latitude, game.Month, game.Day):F0} deg) becomes {month:D2}-{day:D2} at {Latitude.Value:F1} N "
                    + $"(noon sun {NoonElevation(Latitude.Value, month, day):F0} deg).");
    }

    // Highest sun of the day, degrees: 90 - latitude + the sun's declination.
    private static float NoonElevation(float latitude, int month, int day)
    {
        var dayOfYear = new DateTime(2001, Mathf.Clamp(month, 1, 12), 1).DayOfYear + Mathf.Clamp(day, 1, 28) - 1;
        var declination = -23.44f * Mathf.Cos(2f * Mathf.PI / 365f * (dayOfYear + 10));

        return 90f - Mathf.Abs(latitude - declination);
    }
}
