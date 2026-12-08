using Comfort.Common;
using EFT;
using EFT.CameraControl;
using RenderStackStructure.ThermalVisionStructure;
using UnityEngine;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Thermals.Holosun;

// Drives the pooled optic camera's thermal while the Holosun is the aimed sight
public static class HolosunThermalOptic
{
    public const string TemplateId = "b0b2840b9daf26136be3884c";

    private static Material? _material;
    private static Material? _original;
    private static ThermalVisionRenderer? _renderer;

    public static bool IsAimed
    {
        get
        {
            var sight = Singleton<GameWorld>.Instance?.MainPlayer?.ProceduralWeaponAnimation?.CurrentAimingMod;

            return sight != null && sight.Item.StringTemplateId == TemplateId;
        }
    }

    public static int ScopeMode => Singleton<GameWorld>.Instance?.MainPlayer?.ProceduralWeaponAnimation?.CurrentAimingMod?.SelectedScopeMode ?? 0;

    private static OpticCameraManagerRs? OpticManager => CameraManager.Exist ? CameraManager.Instance.OpticCameraManager as OpticCameraManagerRs : null;

    // Red dot mode needs nothing here because its scope mode has thermal turned off in the bundle's OpticSettings
    public static void BeforeRender(ThermalVisionRenderer renderer)
    {
        var optic = OpticManager;
        var camera = renderer._featureContext?.Camera;

        if (optic == null || !camera || camera != optic.Camera) { return; }

        if (!IsAimed || !ThermalAssets.TraceMaterial)
        {
            Restore();
            return;
        }

        _material ??= new Material(ThermalAssets.TraceMaterial) { name = $"{ThermalAssets.TraceMaterial!.name}_Holosun_Instance" };

        var current = renderer._material;

        if (current != _material)
        {
            _original = current;
            _renderer = renderer;
            renderer._material = _material;
            CagLog.Info($"[WTT-CAG] Holosun thermal attached to {camera!.name}.");
        }

        ThermalMaterialProperties.ApplyOptic(_material, ScopeMode);
    }

    private static void Restore()
    {
        if (_renderer == null) { return; }

        if (_renderer._material == _material) { _renderer._material = _original; }

        _renderer = null;
        _original = null;

        CagLog.Info("[WTT-CAG] Holosun thermal detached.");
    }
}
