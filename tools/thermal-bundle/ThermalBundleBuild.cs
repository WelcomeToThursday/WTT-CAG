using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class ThermalBundleBuild
{
    private const string UnityVersion = "6000.5.7f1";
    private const string BundleName = "thermaltraceoverlay.bundle";
    private const BuildTarget Target = BuildTarget.StandaloneWindows64;
    private const string TracePath = "Assets/Thermals/ThermalTraceOverlay.shader";
    private const string FusionPath = "Assets/Thermals/FusionNVG.shader";

    public static void Build()
    {
        if (Application.unityVersion != UnityVersion)
        {
            throw new InvalidOperationException($"Use Unity {UnityVersion}. This Editor is {Application.unityVersion}.");
        }

        PlayerSettings.SetUseDefaultGraphicsAPIs(Target, false);
        PlayerSettings.SetGraphicsAPIs(Target, new[] { GraphicsDeviceType.Direct3D11 });

        var output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "AssetBundles");
        Directory.CreateDirectory(output);
        var assets = new[] { TracePath, FusionPath };
        var build = new AssetBundleBuild { assetBundleName = BundleName, assetNames = assets };
        var options = BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode;
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { build }, options, Target);
        if (!manifest || manifest.GetAllDependencies(BundleName).Length != 0)
        {
            throw new InvalidOperationException($"Failed to build a standalone {BundleName}.");
        }

        var bundle = AssetBundle.LoadFromFile(Path.Combine(output, BundleName));
        if (!bundle)
        {
            throw new InvalidOperationException($"Failed to load {BundleName}.");
        }

        try
        {
            var actualAssets = new HashSet<string>(bundle.GetAllAssetNames(), StringComparer.OrdinalIgnoreCase);
            if (!actualAssets.SetEquals(assets))
            {
                throw new InvalidOperationException($"{BundleName} has unexpected assets: {string.Join(", ", actualAssets)}");
            }

            var trace = CheckShader(bundle, TracePath, "Thermals/ThermalTraceOverlay",
                "TRACE_MAIN", "PASSTHROUGH_1", "PREPASS_2", "AGC_SAMPLE_3");
            CheckShader(bundle, FusionPath, "Thermals/FusionNVG", "FUSION_GOGGLE_OVERLAY");
            if (!new[] { "_AgcOn", "_AgcLow", "_AgcHigh" }.All(property => trace.FindPropertyIndex(property) >= 0))
            {
                throw new InvalidOperationException("The trace shader is missing the auto gain properties.");
            }
        }
        finally
        {
            bundle.Unload(true);
        }

        Debug.Log("CAG thermal bundle verified.");
    }

    private static Shader CheckShader(AssetBundle bundle, string path, string name, params string[] expectedPasses)
    {
        var shader = bundle.LoadAsset<Shader>(path);
        if (!shader || shader.name != name || !shader.isSupported || ShaderUtil.ShaderHasError(shader))
        {
            throw new InvalidOperationException($"Failed to load a supported {name} for {SystemInfo.graphicsDeviceType}.");
        }

        var material = new Material(shader);
        try
        {
            var passes = Enumerable.Range(0, material.passCount).Select(material.GetPassName);
            if (!passes.SequenceEqual(expectedPasses))
            {
                throw new InvalidOperationException($"{name} has unexpected passes: {string.Join(", ", passes)}");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(material);
        }

        return shader;
    }
}
