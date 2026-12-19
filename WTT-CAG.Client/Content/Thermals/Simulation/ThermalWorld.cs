using System;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Weather;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Simulation;

// The environment side of the thermal model: air temperature, sun, sky, stored heat, wetness and the
// air between sensor and target. Worked out once per frame from the game's time of day (TOD_Sky) and
// weather (WeatherController), and handed to ThermalScene.shader as a few global vectors.
//
// Season (GameWorld.SeasonsController): the game's weather temperature doesn't follow the season, so
// each season sets the air temperature (mean and day/night swing). The game's sun runs a summer path
// all year; with RealSun on (the default) it follows the season's real path, and only snow's
// reflectance cuts the heating further. With it off, each season also scales how strongly the sun
// heats. Snow on the ground (winter, early spring) can't be above 0 C.
//
//   surface C  = air + absorbed x (sun gain x facing the sun x lit + stored heat) - sky cooling x sky seen
//                (green surfaces - leaves, grass - absorb a third as much: they sweat the heat off)
//   wet        pulls surfaces towards air temperature (evaporation)
//   seen C     = emissivity x surface + (1 - emissivity) x what the surface mirrors (sky or air)
//   at range   = air + (seen - air) x exp(-distance x extinction)
//
// Bodies, gear, barrels and blood come from ThermalHeatLayer / ThermalBloodHeat, which also read the
// air temperature from here.
internal static class ThermalWorld
{
    // ── Release settings (F12 > Thermal), bound by ThermalConfigSection ─────

    public static ConfigEntry<bool>? Enabled;
    public static ConfigEntry<bool>? SunShadows;
    public static ConfigEntry<float>? ShadowDistance;
    public static ConfigEntry<int>? ShadowCascades;

    public static bool ShadowsOn => SunShadows?.Value ?? true;
    public static float ShadowDistanceMetres => Mathf.Clamp(ShadowDistance?.Value ?? 80f, 10f, 500f);
    public static int ShadowCascadeCount => ShadowCascades?.Value is 1 or 2 or 4 ? ShadowCascades!.Value : 2;

    // ── Tuning (debug builds: F12 > Thermal (debug) - Heat Model) ───────────

    public static readonly ThermalSetting<float> AirTemperature = new() { Default = 15f };
    public static readonly ThermalSetting<float> DiurnalSwing = new() { Default = 8f };
    public static readonly ThermalSetting<float> SolarHeating = new() { Default = 22f };
    public static readonly ThermalSetting<float> SkyCooling = new() { Default = 4f };
    public static readonly ThermalSetting<float> StoredHeat = new() { Default = 10f };
    public static readonly ThermalSetting<float> StoredHeatHours = new() { Default = 4f };
    public static readonly ThermalSetting<bool> MaterialEmissivity = new() { Default = true };
    public static readonly ThermalSetting<float> SeasonOffset = new() { Default = 0f };
    public static readonly ThermalSetting<bool> UseWeatherTemperature = new() { Default = false };
    public static readonly ThermalSetting<float> ClearAirExtinction = new() { Default = 0.15f };
    public static readonly ThermalSetting<float> FogExtinction = new() { Default = 6f };
    public static readonly ThermalSetting<float> FullFog = new() { Default = 0.1f };
    public static readonly ThermalSetting<float> RainExtinction = new() { Default = 0.8f };

    // Display range (auto gain). "Imager": palette displays (T-7, thermal scopes). "Fused": displays
    // that threshold the heat (the goggles' trace and outline modes, the Holosun), which need the
    // background near the bottom of the range.
    public static readonly ThermalSetting<float> ImagerSigmaBelow = new() { Default = 1.5f };
    public static readonly ThermalSetting<float> ImagerSigmaAbove = new() { Default = 3f };
    public static readonly ThermalSetting<float> ImagerMinSpan = new() { Default = 10f };
    public static readonly ThermalSetting<float> FusedSigmaBelow = new() { Default = 0.5f };
    public static readonly ThermalSetting<float> FusedSigmaAbove = new() { Default = 4f };
    public static readonly ThermalSetting<float> FusedMinSpan = new() { Default = 15f };
    public static readonly ThermalSetting<float> GainSeconds = new() { Default = 0.8f };
    public static readonly ThermalSetting<float> FusedGainSeconds = new() { Default = 2f };
    public static readonly ThermalSetting<float> SkyGainWeight = new() { Default = 0.05f };
    public static readonly ThermalSetting<bool> FixedRange = new() { Default = false };
    public static readonly ThermalSetting<bool> HolosunFixedRange = new() { Default = true };

    public static bool Active => (Enabled?.Value ?? true) && ThermalAssets.SceneReady;

    // ── Current state ───────────────────────────────────────────────────────

    public static float AirC { get; private set; } = 15f;

    // True once Refresh has worked the environment out in this raid.
    public static bool Refreshed => _refreshedWorld != null && _refreshedWorld == Singleton<GameWorld>.Instance;
    private static GameWorld? _refreshedWorld;

    // The season's mean air temperature (C), for things that need it while no thermal device runs.
    public static float? SeasonAirC(ESeasonStatus? status) => status is { } s && ClimateFor(s) is { } climate ? climate.MeanC + SeasonOffset.Value : null;

    // For things drawn on top of the scene model (footprints, glass): how much snow lies on the
    // ground (0-1), how far a surface open to the sky cools below the air, how far full sun warms
    // one above it, and the sky's own temperature (C).
    public static float SnowCover => _snow;
    public static float SkyCoolingC => _skyCooling;
    public static float SunGainC => _sunGain;
    public static float SkyC => _skyC;

    private static float _hour = 12f;
    private static float _sunGain;
    private static float _skyCooling;
    private static float _skyC;
    private static float _storedC;
    private static float _wetness;
    private static float _extinction;
    private static float _cloud01;
    private static float _rain;
    private static float _fog;
    private static float _wind;
    private static float _sunElevation;
    private static Vector3 _toSun = Vector3.up;
    private static string _airSource = "setting";

    // Typical air for a region around 60 N (Tarkov's setting): day mean, coolest-to-warmest swing,
    // and how strongly the sun heats compared with summer (lower sun, shorter days).
    private readonly struct SeasonClimate(string name, float meanC, float swingC, float sun, bool snow)
    {
        public readonly string Name = name;
        public readonly float MeanC = meanC;
        public readonly float SwingC = swingC;
        public readonly float Sun = sun;
        public readonly bool Snow = snow;
    }

    private static SeasonClimate? _season;
    private static float _snow;
    private static GameWorld? _loggedSeasonWorld;

    private static SeasonClimate? ClimateFor(ESeasonStatus status) => status switch
    {
        ESeasonStatus.Summer => new SeasonClimate("summer", 18f, 9f, 1f, false),
        ESeasonStatus.Storm => new SeasonClimate("summer storm", 16f, 4f, 1f, false),
        ESeasonStatus.Spring => new SeasonClimate("spring", 9f, 9f, 0.75f, false),
        ESeasonStatus.SpringEarly => new SeasonClimate("early spring", 2f, 7f, 0.55f, true),
        ESeasonStatus.Autumn => new SeasonClimate("autumn", 8f, 7f, 0.5f, false),
        ESeasonStatus.AutumnLate => new SeasonClimate("late autumn", 2f, 5f, 0.35f, false),
        ESeasonStatus.Winter => new SeasonClimate("winter", -8f, 5f, 0.25f, true),
        _ => null
    };

    private static void ReadSeason()
    {
        _season = null;
        _snow = 0f;

        var world = Singleton<GameWorld>.Instance;
        var seasons = world != null ? world.SeasonsController : null;

        if (seasons == null) { return; }

        _season = ClimateFor(seasons.Status);

        // In winter the game's "wetting" is how much snow lies on the ground.
        if (_season is { Snow: true }) { _snow = Mathf.Clamp01(seasons.SnowLevelOnTerrain); }

        if (_loggedSeasonWorld == world) { return; }

        _loggedSeasonWorld = world;
        CagLog.Info(_season is { } climate
            ? $"[WTT-CAG] Thermal model: season {seasons.Status} - air around {climate.MeanC + SeasonOffset.Value:F0} C (swing {climate.SwingC:F0} C), sun {(Content.Celestial.RealSun.Enabled.Value ? "on its seasonal path" : $"{climate.Sun:P0} of summer")}, snow {_snow:F2}."
            : $"[WTT-CAG] Thermal model: season {seasons.Status} not recognised - using the Air Temperature setting.");
    }

    // Diurnal memory: an easing average of how hard the sun has been heating horizontal ground.
    private static float _sunMemory;
    private static float _lastHour = float.NaN;
    private static GameWorld? _world;

    private static readonly int AirId = Shader.PropertyToID("_WttAir");
    private static readonly int SunId = Shader.PropertyToID("_WttSun");
    private static readonly int SkyId = Shader.PropertyToID("_WttSky");
    private static readonly int ModelId = Shader.PropertyToID("_WttModel");

    // Weather temperature, if this game build's weather curve has one (read by name).
    private static Type? _curveType;
    private static Func<object, float>? _curveTemperature;

    // Weather, sun and stored heat change slowly: worked out four times a second, and only while a
    // thermal camera is rendering (CagThermalCamera calls this), so it costs nothing otherwise.
    private const float RefreshSeconds = 0.25f;
    private static float _nextRefresh = float.NegativeInfinity;

    public static void Refresh()
    {
        if (!Active || Time.unscaledTime < _nextRefresh) { return; }

        _nextRefresh = Time.unscaledTime + RefreshSeconds;

        ReadTimeOfDay();
        ReadWeather();
        _refreshedWorld = Singleton<GameWorld>.Instance;

        var windFactor = 1f / (1f + 0.1f * _wind);
        var clear01 = 1f - _cloud01;
        var fog01 = Mathf.Clamp01(_fog / Mathf.Max(FullFog.Value, 1e-4f));

        // Sun: elevation thins the beam through more air; cloud blocks most of it.
        var sinElevation = Mathf.Max(0f, Mathf.Sin(_sunElevation * Mathf.Deg2Rad));
        var irradiance = sinElevation > 0f ? Mathf.Pow(sinElevation, 0.3f) * (1f - 0.8f * _cloud01) * (1f - 0.7f * fog01) : 0f;

        _sunGain = SolarHeating.Value * irradiance * windFactor * SeasonSun;

        UpdateMemory(irradiance * sinElevation);
        _storedC = StoredHeat.Value * _sunMemory * windFactor * SeasonSun;

        // Rain wets surfaces within a couple of minutes; they take about twenty to dry.
        UpdateWetness();

        // Clear sky: cold, and ground facing it radiates heat away. Cloud, fog and rain sit near air temperature.
        var murk = Mathf.Max(fog01, Mathf.Clamp01(_rain));
        _skyCooling = SkyCooling.Value * clear01 * (1f - 0.7f * murk) * (1f - 0.5f * _wetness);
        _skyC = AirC - Mathf.Lerp(5f, 35f, clear01) * (1f - 0.7f * murk);

        var perKm = ClearAirExtinction.Value + fog01 * FogExtinction.Value + Mathf.Clamp01(_rain) * RainExtinction.Value;
        _extinction = Mathf.Max(0f, perKm) / 1000f;

        Shader.SetGlobalVector(AirId, new Vector4(AirC, _extinction, 0f, 0f));
        Shader.SetGlobalVector(SunId, new Vector4(_toSun.x, _toSun.y, _toSun.z, _sunGain));
        Shader.SetGlobalVector(SkyId, new Vector4(_skyCooling, _skyC, _storedC, _wetness));
        Shader.SetGlobalVector(ModelId, new Vector4(MaterialEmissivity.Value ? 1f : 0f, Mathf.Clamp01(SkyGainWeight.Value), _snow, 0f));
    }

    // The scene's sky, looked up when the raid changes (or at most every few seconds while there is none)
    // rather than through the singleton accessor every frame.
    private static TOD_Sky? _sky;
    private static GameWorld? _skyWorld;
    private static float _nextSkySearch;

    public static TOD_Sky? Sky
    {
        get
        {
            var world = Singleton<GameWorld>.Instance;

            if (world != _skyWorld || (!_sky && Time.unscaledTime >= _nextSkySearch))
            {
                _skyWorld = world;
                _nextSkySearch = Time.unscaledTime + 3f;
                _sky = world != null ? UnityEngine.Object.FindFirstObjectByType<TOD_Sky>() : null;
            }

            return _sky ? _sky : null;
        }
    }

    private static void ReadTimeOfDay()
    {
        var sky = Sky;

        if (sky == null)
        {
            _sunElevation = -10f;
            return;
        }

        _hour = sky.Cycle != null ? sky.Cycle.Hour : 12f;
        _sunElevation = 90f - sky.SunZenith;

        var toSun = sky.SunDirection;
        _toSun = toSun.sqrMagnitude > 1e-6f ? toSun.normalized : Vector3.up;

        // Sunrise and sunset fade the way the game's own light does.
        if (sky.SunVisibility <= 0f) { _sunElevation = Mathf.Min(_sunElevation, 0f); }
    }

    private static void ReadWeather()
    {
        ReadSeason();

        var controller = WeatherController.Instance;
        var curve = controller ? controller.WeatherCurve : null;

        if (curve == null)
        {
            _cloud01 = 0.3f;
            _rain = 0f;
            _fog = 0f;
            _wind = 1f;
            SetAirFromSeasonOrSetting(" (no weather)");
            return;
        }

        _cloud01 = Mathf.InverseLerp(-0.5f, 0.6f, curve.Cloudiness);
        _rain = Mathf.Max(0f, curve.Rain);
        _fog = Mathf.Max(0f, curve.Fog);
        _wind = curve.Wind.magnitude;

        if (UseWeatherTemperature.Value && TryWeatherTemperature(curve, out var celsius))
        {
            AirC = celsius;
            _airSource = "weather";
        }
        else
        {
            SetAirFromSeasonOrSetting("");
        }
    }

    private static void SetAirFromSeasonOrSetting(string note)
    {
        if (_season is { } climate)
        {
            AirC = Diurnal(climate.MeanC + SeasonOffset.Value, climate.SwingC);
            _airSource = climate.Name + note;
        }
        else
        {
            AirC = Diurnal(AirTemperature.Value, DiurnalSwing.Value);
            _airSource = "setting" + note;
        }
    }

    // How strongly the sun heats this season, relative to summer. With the real sun path the low winter
    // sun already heats less (lower beam, more air); snow still reflects most of it (absorbs about a
    // fifth to a third of what bare ground does).
    private static float SeasonSun => Content.Celestial.RealSun.Active ? Mathf.Lerp(1f, 0.35f, _snow) : _season?.Sun ?? 1f;

    // Air temperature through the day: coolest near dawn, warmest mid-afternoon.
    private static float Diurnal(float mean, float swing)
    {
        return mean + swing * 0.5f * Mathf.Cos((_hour - 15f) / 24f * 2f * Mathf.PI) * (1f - 0.6f * _cloud01);
    }

    private static bool TryWeatherTemperature(object curve, out float celsius)
    {
        celsius = 0f;

        var type = curve.GetType();

        if (type != _curveType)
        {
            _curveType = type;
            _curveTemperature = null;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var property = type.GetProperty("Temperature", flags);
            var field = property == null ? type.GetField("Temperature", flags) : null;

            if (property != null && property.PropertyType == typeof(float) && property.CanRead)
            {
                _curveTemperature = o => (float)property.GetValue(o);
            }
            else if (field != null && field.FieldType == typeof(float))
            {
                _curveTemperature = o => (float)field.GetValue(o);
            }

            CagLog.Info(_curveTemperature != null
                ? $"[WTT-CAG] Thermal model: air temperature from the weather ({type.Name}.Temperature)."
                : $"[WTT-CAG] Thermal model: the weather ({type.Name}) has no temperature - using the Air Temperature setting with a day/night swing.");
        }

        if (_curveTemperature == null) { return false; }

        try
        {
            celsius = _curveTemperature(curve);
            return !float.IsNaN(celsius) && celsius > -60f && celsius < 60f;
        }
        catch
        {
            _curveTemperature = null;
            return false;
        }
    }

    // ── Diurnal memory ──────────────────────────────────────────────────────

    private static void UpdateMemory(float load)
    {
        var world = Singleton<GameWorld>.Instance;
        var tau = Mathf.Max(StoredHeatHours.Value, 0.25f);

        var step = float.IsNaN(_lastHour) ? float.NaN : _hour - _lastHour;

        if (step < -12f) { step += 24f; }

        // A new raid, the first frame, or a jump in time: rebuild the memory from a typical day.
        if (world != _world || float.IsNaN(step) || step < 0f || step > 1.5f)
        {
            _world = world;
            _sunMemory = SimulatedMemory(_hour, tau);
            _wetness = Mathf.Clamp01(_rain) * 0.8f;
        }
        else if (step > 0f)
        {
            _sunMemory += (load - _sunMemory) * (1f - Mathf.Exp(-step / tau));
        }

        _lastHour = _hour;
    }

    // Two days of a clear-ish sun curve (up 06:00, down 18:00) eased the same way.
    private static float SimulatedMemory(float hour, float tau)
    {
        const float step = 0.1f;
        var memory = 0f;
        var k = 1f - Mathf.Exp(-step / tau);

        for (var h = hour - 48f; h < hour; h += step)
        {
            var local = Mathf.Repeat(h, 24f);
            var elevation = local is > 6f and < 18f ? Mathf.Sin((local - 6f) / 12f * Mathf.PI) : 0f;
            var load = elevation > 0f ? Mathf.Pow(elevation, 0.3f) * elevation * (1f - 0.8f * _cloud01) : 0f;

            memory += (load - memory) * k;
        }

        return memory;
    }

    private static float _wetLastTime = -1f;

    private static void UpdateWetness()
    {
        var now = Time.time;
        // Refreshed only while thermal is in use, so the gap can be long; the easing handles any gap.
        var dt = _wetLastTime < 0f ? 0f : Mathf.Max(now - _wetLastTime, 0f);
        _wetLastTime = now;

        var target = Mathf.Clamp01(_rain * 3f) * 0.8f;
        var seconds = target > _wetness ? 120f : 1200f;

        _wetness += (target - _wetness) * (1f - Mathf.Exp(-dt / seconds));
    }

    // ── For the heat probe ──────────────────────────────────────────────────

    public static string Describe()
    {
        var c = CultureInfo.InvariantCulture;

        return string.Format(c,
            "air {0:F1} C ({1}), snow {16:F2} | {2:00}:{3:00} | sun {4:F0} deg up, gain {5:F1} C | stored heat {6:F1} C | sky {7:F1} C, cooling {8:F1} C | cloud {9:F2}, rain {10:F2}, fog {11:F4}, wind {12:F1}, wet {13:F2} | extinction {14:F2}/km | shadows {15}",
            AirC, _airSource, Mathf.Floor(_hour), Mathf.Floor(Mathf.Repeat(_hour, 1f) * 60f), _sunElevation, _sunGain, _storedC,
            _skyC, _skyCooling, _cloud01, _rain, _fog, _wind, _wetness, _extinction * 1000f,
            ShadowsOn ? $"on, {ShadowDistanceMetres:F0} m, {ShadowCascadeCount} cascade(s)" : "off", _snow);
    }
}
