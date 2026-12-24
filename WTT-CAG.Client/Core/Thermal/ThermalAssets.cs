using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace WTT_CAG.Client.Core.Thermal;

public static class ThermalAssets
{
    private const string TraceShaderName = "ThermalTraceOverlay";
    private const string FusionShaderName = "FusionNVG";
    private const string SensorShaderName = "FusionSensor";
    private const string HeatLayerShaderName = "HeatLayer";
    private const string SceneShaderName = "ThermalScene";
    private const string TubeOpticsShaderName = "TubeOptics";
    private const string FootprintShaderName = "FootprintDecal";
    private const string DigitalNvShaderName = "DigitalNightVision";

    // Optics in front of the goggle tubes (Tarsier iris). Null if the bundle predates it.
    public static Material? TubeOpticsMaterial { get; private set; }

    // Visible footprints (FootprintDecals). Null if the bundle predates it: then only thermal shows them.
    public static Material? FootprintMaterial { get; private set; }
    public static Material? DigitalNvMaterial { get; private set; }

    // The thermal model (ThermalWorld / CagThermalCamera). Warm objects (ThermalHeatLayer) need
    // HeatLayer; the scene itself needs ThermalScene. Without both, every device keeps the game's thermal.
    public static Material? HeatLayerMaterial { get; private set; }

    public static Material? SceneMaterial { get; private set; }

    public static bool SceneReady => SceneMaterial && HeatLayerMaterial;

    // CagThermalCamera blits these by index.
    private static readonly string[] ScenePasses = ["SCENE_HEAT", "STATS", "AGC", "ENCODE"];

    public static Material? TraceMaterial { get; private set; }

    public static Material? FusionMaterial { get; private set; }

    // Goggle-only sensor shader for the zone camera's ThermalVision. Null with an older bundle; the
    // zone camera then falls back to TraceMaterial (old look, no coverage channel, no right-eye cue).
    public static Material? SensorMaterial { get; private set; }

    // Pass 3 of the sensor shader, the auto gain sample; -1 when SensorMaterial is null.
    public static int SensorAgcPass { get; private set; } = -1;

    // True when FusionNVG reads the coverage channel and draws the right-eye cue, and the sensor
    // shader writes that channel. Both must come from the same rebuilt bundle.
    public static bool CoverageSupported { get; private set; }

    // A compiled shader missing any of these was built from older source.
    private static readonly string[] TraceProperties = ["_TraceThreshold", "_OutlineIntensity", "_HotColor", "_ColdColor", "_HeatPower", "_HeatGain", "_HeatFloor", "_DebugHeat", "_ZoneSensorFx"];
    private static readonly string[] FusionProperties = ["_ThermalZoneEnabled", "_ZoneCount", "_ThermalZoneUvScale", "_ThermalZoneZoom", "_HeatKeyOnly", "_OverlayTex", "_ZoneDebugFill", "_ZoneShape", "_HeatKeyBackground", "_TubeMaskSoft"];

    // Optional: present only in a FusionNVG built with the coverage channel and right-eye cue.
    private static readonly string[] FusionCoverageProperties = ["_ThermalCoverageMode", "_RightCueEnabled", "_RightCueRect", "_RightCueOpacity", "_RightCueUvScale"];

    private static readonly string[] SensorProperties = ["_RenderMode", "_HotColor", "_HeatFloor", "_ZoneSensorFx", "_AgcOn", "_ContourFadeStart", "_ContourFadeEnd", "_ContourFadeMin", "_ContourContrastGain"];

    // EFT's ThermalVision blits passes 0 and 2 by index, so each name must sit at its index.
    private static readonly string[] SensorPasses = ["SENSOR_DISPLAY_0", "PASSTHROUGH_1", "SENSOR_PREPROCESS_2", "AGC_SAMPLE_3"];

    public static AssetBundle? HudBundle;

    public static GameObject? LoadHudPrefab(string prefabName)
    {
        // == null rather than !bundle: same Unity lifetime check, but the compiler reads it as a null check.
        var bundle = HudBundle;
        if (bundle == null) { return null; }

        var prefab = LoadByName<GameObject>(bundle, prefabName);

        if (prefab == null)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] HUD prefab '{prefabName}' not found in the HUD bundle. In it: {string.Join(", ", bundle.GetAllAssetNames())}");
        }

        return prefab;
    }

    // Scriptable Build Pipeline bundles only answer to full paths, so fall back to the bundle's asset list.
    private static T? LoadByName<T>(AssetBundle bundle, string assetName) where T : UnityEngine.Object
    {
        var asset = bundle.LoadAsset<T>(assetName);

        if (asset) { return asset; }

        foreach (var path in bundle.GetAllAssetNames())
        {
            if (!string.Equals(Path.GetFileNameWithoutExtension(path) ?? "", assetName, StringComparison.OrdinalIgnoreCase)) { continue; }

            asset = bundle.LoadAsset<T>(path);

            if (asset) { return asset; }
        }

        return null;
    }

    // The fullscreen goggle composite is drawn with this pass only. A Blit without a pass index runs
    // every pass in the shader, which would also run any goggle sensor/AGC passes added to FusionNVG.
    private const string FusionCompositePassName = "FUSION_GOGGLE_OVERLAY";
    private const string FusionDisplayPassName = "FUSION_GOGGLE_DISPLAY";

    // -1 when the composite cannot be drawn safely; callers then skip the blit.
    public static int FusionCompositePass { get; private set; } = -1;

    // The same composite written straight into a texture for Borkel's rear-projection display.
    // -1 if the bundle predates it; the goggles then stay on the overlay path.
    public static int FusionDisplayPass { get; private set; } = -1;

    public static void Load(AssetBundle bundle)
    {
        TraceMaterial = BuildMaterial(bundle, TraceShaderName, "ThermalTraceOverlayMat_Runtime", TraceProperties);
        FusionMaterial = BuildMaterial(bundle, FusionShaderName, "FusionNVGMat_Runtime", FusionProperties);
        FusionCompositePass = ResolveCompositePass(FusionMaterial);
        FusionDisplayPass = FusionMaterial ? FusionMaterial!.FindPass(FusionDisplayPassName) : -1;

        if (FusionMaterial && FusionDisplayPass < 0 && Compat.BorkelNvg.Api)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] FusionNVG in the bundle has no '{FusionDisplayPassName}' pass - the fused goggles stay drawn on top instead of inside Borkel's night vision. Rebuild the bundle.");
        }
        SensorMaterial = BuildSensorMaterial(bundle);
        SensorAgcPass = SensorMaterial ? 3 : -1;
        CoverageSupported = SensorMaterial && FusionMaterial && HasAll(FusionMaterial!, FusionCoverageProperties);
        HeatLayerMaterial = BuildHeatLayerMaterial(bundle);
        SceneMaterial = BuildSceneMaterial(bundle);
        TubeOpticsMaterial = BuildTubeOpticsMaterial(bundle);
        FootprintMaterial = BuildFootprintMaterial(bundle);
        DigitalNvMaterial = BuildDigitalNvMaterial(bundle);

        CagLog.Info(SceneReady
            ? "[WTT-CAG] Thermal model ready: every thermal device uses this mod's heat model (F12 > Thermal > Thermal Simulation)."
            : "[WTT-CAG] Thermal model unavailable - every thermal device uses the game's own thermal. Rebuild the bundle with ThermalScene and HeatLayer.");

        if (SensorMaterial && FusionMaterial && !CoverageSupported)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] FusionSensor is in the bundle but FusionNVG is older - the goggles key on colour and have no right-eye cue. Rebuild both shaders together.");
        }

        CagLog.Info($"[WTT-CAG] Goggle sensor: {(SensorMaterial ? "FusionSensor" : "shared trace shader (legacy)")}, coverage channel: {CoverageSupported}.");
    }

    private static Material? BuildHeatLayerMaterial(AssetBundle bundle)
    {
        var shader = LoadByName<Shader>(bundle, HeatLayerShaderName);

        if (!shader)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{HeatLayerShaderName}' not in the bundle - the thermal model is off. Rebuild the bundle.");
            return null;
        }

        if (!shader!.isSupported)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' is not supported on this GPU - the thermal model is off.");
            return null;
        }

        var material = new Material(shader) { name = "HeatLayerMat_Runtime", hideFlags = HideFlags.DontSave };

        if (material.passCount < 2)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' in the bundle is out of date ({material.passCount} pass) - the thermal model is off. Rebuild the bundle.");
            UnityEngine.Object.Destroy(material);
            return null;
        }

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}' (warm objects).");
        return material;
    }

    private static Material? BuildDigitalNvMaterial(AssetBundle bundle)
    {
        var shader = LoadByName<Shader>(bundle, DigitalNvShaderName);

        if (!shader || !shader!.isSupported)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{DigitalNvShaderName}' {(shader ? "is not supported on this GPU" : "is not in the bundle")} - the Holosun DRS-NV shows the game's plain night vision.");
            return null;
        }

        var material = new Material(shader) { name = "DigitalNightVisionMat_Runtime", hideFlags = HideFlags.DontSave };

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}' (Holosun DRS-NV).");
        return material;
    }

    private static Material? BuildFootprintMaterial(AssetBundle bundle)
    {
        var shader = LoadByName<Shader>(bundle, FootprintShaderName);

        if (!shader)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{FootprintShaderName}' not in the bundle - footprints only show in thermal. Add Shaders/FootprintDecal.shader to the bundle.");
            return null;
        }

        if (!shader!.isSupported)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' is not supported on this GPU - footprints only show in thermal.");
            return null;
        }

        var material = new Material(shader) { name = "FootprintDecalMat_Runtime", hideFlags = HideFlags.DontSave, enableInstancing = true };

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}' (footprints).");
        return material;
    }

    private static Material? BuildTubeOpticsMaterial(AssetBundle bundle)
    {
        // Only the Tarsier uses it, and only when Borkel's renderer can't dim the tubes itself: no
        // external API, or his shader bundle is older than his DLL. Decided per frame in TubeOptics.
        if (!Compat.BorkelNvg.Available) { return null; }

        var shader = LoadByName<Shader>(bundle, TubeOpticsShaderName);

        if (!shader)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{TubeOpticsShaderName}' not in the bundle - the Tarsier iris does nothing. Rebuild the bundle.");
            return null;
        }

        if (!shader!.isSupported)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' is not supported on this GPU - the Tarsier iris does nothing.");
            return null;
        }

        var material = new Material(shader) { name = "TubeOpticsMat_Runtime", hideFlags = HideFlags.DontSave };

        if (material.FindPass("IRIS") != 0)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' in the bundle is out of date (no IRIS pass) - the Tarsier iris does nothing. Rebuild the bundle.");
            UnityEngine.Object.Destroy(material);
            return null;
        }

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}' (tube optics).");
        return material;
    }

    private static Material? BuildSceneMaterial(AssetBundle bundle)
    {
        var shader = LoadByName<Shader>(bundle, SceneShaderName);

        if (!shader)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{SceneShaderName}' not in the bundle - the thermal model is off. Rebuild the bundle.");
            return null;
        }

        if (!shader!.isSupported)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' is not supported on this GPU - the thermal model is off.");
            return null;
        }

        foreach (var format in new[] { RenderTextureFormat.RHalf, RenderTextureFormat.ARGBFloat })
        {
            if (!SystemInfo.SupportsRenderTextureFormat(format))
            {
                Plugin.logger!.LogWarning($"[WTT-CAG] This GPU can't render to {format} - the thermal model is off.");
                return null;
            }
        }

        var material = new Material(shader) { name = "ThermalSceneMat_Runtime", hideFlags = HideFlags.DontSave };

        for (var i = 0; i < ScenePasses.Length; i++)
        {
            if (material.FindPass(ScenePasses[i]) == i) { continue; }

            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' in the bundle is out of date (pass '{ScenePasses[i]}' is not at index {i}) - the thermal model is off. Rebuild the bundle.");
            UnityEngine.Object.Destroy(material);
            return null;
        }

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}' (thermal scene model).");
        return material;
    }

    private static bool HasAll(Material material, string[] properties)
    {
        foreach (var property in properties)
        {
            if (!material.HasProperty(property)) { return false; }
        }

        return true;
    }

    // Optional. Anything wrong with it is a warning and the goggles fall back to the shared trace
    // shader, exactly as before this shader existed.
    private static Material? BuildSensorMaterial(AssetBundle bundle)
    {
        var shader = LoadByName<Shader>(bundle, SensorShaderName);

        if (shader == null)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{SensorShaderName}' not in the bundle - the goggles use the shared trace shader. Rebuild the bundle for the goggle contour, auto gain and right-eye fixes.");
            return null;
        }

        var material = new Material(shader) { name = "FusionSensorMat_Runtime" };
        string? problem = null;

        if (!HasAll(material, SensorProperties))
        {
            problem = "it is missing expected properties";
        }
        else if (material.passCount < SensorPasses.Length)
        {
            problem = $"it has {material.passCount} passes, expected {SensorPasses.Length}";
        }
        else
        {
            for (var i = 0; i < SensorPasses.Length; i++)
            {
                if (material.FindPass(SensorPasses[i]) != i)
                {
                    problem = $"pass '{SensorPasses[i]}' is not at index {i}";
                    break;
                }
            }
        }

        if (problem != null)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Shader '{shader.name}' in the bundle is unusable ({problem}) - the goggles use the shared trace shader.");
            UnityEngine.Object.Destroy(material);
            return null;
        }

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}'.");
        return material;
    }

    private static int ResolveCompositePass(Material? material)
    {
        if (!material) { return -1; }

        var named = material!.FindPass(FusionCompositePassName);

        if (named >= 0)
        {
            CagLog.Info($"[WTT-CAG] FusionNVG composite pass '{FusionCompositePassName}' = {named} of {material.passCount}.");
            return named;
        }

        // A single-pass FusionNVG under another name is still the composite.
        if (material.passCount == 1)
        {
            CagLog.Info($"[WTT-CAG] FusionNVG has one pass and no '{FusionCompositePassName}' name; using pass 0.");
            return 0;
        }

        Plugin.logger!.LogError($"[WTT-CAG] FusionNVG has {material.passCount} passes but none is named '{FusionCompositePassName}'. The goggle composite is disabled until the bundle is rebuilt.");
        return -1;
    }

    private static Material? BuildMaterial(AssetBundle bundle, string shaderName, string materialName, string[] expectedProperties)
    {
        var shader = LoadByName<Shader>(bundle, shaderName);

        if (shader == null)
        {
            Plugin.logger!.LogError($"[WTT-CAG] Shader '{shaderName}' not found in bundle. In it: {string.Join(", ", bundle.GetAllAssetNames())}");
            return null;
        }

        CagLog.Info($"[WTT-CAG] Loaded shader '{shader.name}'.");

        var material = new Material(shader) { name = materialName };
        var missing = new List<string>();

        foreach (var property in expectedProperties)
        {
            if (!material.HasProperty(property)) { missing.Add(property); }
        }

        if (missing.Count > 0)
        {
            Plugin.logger!.LogError($"[WTT-CAG] Shader '{shader.name}' in the bundle is out of date - it does not declare: {string.Join(", ", missing)}. Rebuild the bundle from the current shader source.");
        }

        return material;
    }
}