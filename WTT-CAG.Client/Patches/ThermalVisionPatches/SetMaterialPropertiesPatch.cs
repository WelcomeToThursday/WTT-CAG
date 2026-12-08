using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;
namespace WTT_CAG.Client.Patches.ThermalVisionPatches;

public class SetMaterialPropertiesPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.SetMaterialProperties));
    }

    private static readonly Dictionary<ThermalVision, RegisteredThermalDevice> _registeredThermalDevices = [];
    private static readonly Dictionary<ThermalVision, Material> _originalMaterials = [];
    private static readonly HashSet<ThermalVision> _cachedInstances = [];

    public static bool Register(ThermalVision instance, Material material, EThermalDeviceType type)
    {
        if (!instance || !material)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Cannot register thermal material - instance: {(bool)instance} material: {(bool)material}");
            return false;
        }

        if (!_originalMaterials.ContainsKey(instance) && instance._material is { } original)
        {
            _originalMaterials.Add(instance, original);
        }

        _registeredThermalDevices[instance] = new RegisteredThermalDevice(material, type);

        CagLog.Info($"[WTT-CAG] Registered {type} on {instance.gameObject.name}.");

        return true;
    }

    public static void Unregister(ThermalVision instance)
    {
        _registeredThermalDevices.Remove(instance);
        _cachedInstances.Remove(instance);

        if (_originalMaterials.TryGetValue(instance, out var original) && instance)
        {
            instance._material = original;
        }

        _originalMaterials.Remove(instance);
    }

    [PatchPrefix]
    public static void Prefix(ThermalVision __instance)
    {
        if (!_registeredThermalDevices.TryGetValue(__instance, out var device))
        {
            if (_cachedInstances.Add(__instance))
            {
                CagLog.Debug($"[WTT-CAG] ThermalVision found on {__instance.gameObject.name}.");
            }

            return;
        }

        if (device.DeviceType == EThermalDeviceType.FUSION_THERMAL_ZONE
            && __instance.gameObject.name != FusionThermalZoneCamera.CameraObjectName)
        {
            Unregister(__instance);
            return;
        }

        __instance._material = device.MaterialInstance;

        switch (device.DeviceType)
        {
            case EThermalDeviceType.FUSION_THERMAL_ZONE:
                ThermalMaterialProperties.ApplyZone(device.MaterialInstance, ThermalDeviceProfiles.Active);
                break;
        }
    }
}
