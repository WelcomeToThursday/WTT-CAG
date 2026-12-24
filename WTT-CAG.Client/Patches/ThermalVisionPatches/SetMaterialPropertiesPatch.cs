using System.Collections.Generic;
using System;
using System.Reflection;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Holosun;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Patches.ThermalPatches;

namespace WTT_CAG.Client.Patches.ThermalVisionPatches;

public class SetMaterialPropertiesPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.SetMaterialProperties));
    }

    private static readonly Dictionary<ThermalVision, RegisteredThermalDevice> _registeredThermalDevices = [];
    private static readonly Dictionary<ThermalVision, Material> _originalMaterials = [];
    private static readonly Dictionary<ThermalVision, Func<ThermalVision, bool>> _opticValidators = [];
    private static readonly HashSet<ThermalVision> _cachedInstances = [];
    private static readonly AccessTools.FieldRef<ThermalVision, Material>? _materialField = ThermalVisionAccess.MaterialField;

    public static bool Register(ThermalVision instance, Material material, EThermalDeviceType type, Func<ThermalVision, bool>? isCurrentOptic = null)
    {
        if (!instance || !material || _materialField == null)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Cannot register thermal material - instance: {(bool)instance} material: {(bool)material} material field: {_materialField != null}");
            return false;
        }

        if (type == EThermalDeviceType.HOLOSUN && isCurrentOptic == null)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Holosun registration requires a current optic validator.");
            return false;
        }

        if (!_originalMaterials.ContainsKey(instance) && _materialField(instance) is { } original)
        {
            _originalMaterials.Add(instance, original);
        }

        _registeredThermalDevices[instance] = new RegisteredThermalDevice(material, type);

        if (isCurrentOptic != null)
        {
            _opticValidators[instance] = isCurrentOptic;
        }

        CagLog.Info($"[WTT-CAG] Registered {type} on {instance.gameObject.name}.");

        return true;
    }

    public static void Unregister(ThermalVision instance)
    {
        _registeredThermalDevices.Remove(instance);
        _opticValidators.Remove(instance);
        _cachedInstances.Remove(instance);

        if (_originalMaterials.TryGetValue(instance, out var original) && instance && _materialField != null)
        {
            _materialField(instance) = original;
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

            // The pooled optic camera is picked up here; the zone camera registers itself.
            if (!HolosunThermalOptic.TryAttach(__instance) || !_registeredThermalDevices.TryGetValue(__instance, out device))
            {
                return;
            }
        }

        if (device.DeviceType == EThermalDeviceType.FUSION_THERMAL_ZONE
            && !__instance.TryGetComponent<FusionThermalZoneCamera>(out _))
        {
            Unregister(__instance);
            return;
        }

        // The pooled optic camera serves whichever sight is aimed, so the claim is re-checked every frame.
        if (device.DeviceType == EThermalDeviceType.HOLOSUN
            && (!_opticValidators.TryGetValue(__instance, out var isCurrentOptic) || !isCurrentOptic(__instance)))
        {
            HolosunThermalOptic.Detach(__instance);
            Unregister(__instance);
            return;
        }

        if (_materialField == null)
        {
            return;
        }

        _materialField(__instance) = device.MaterialInstance;

        switch (device.DeviceType)
        {
            case EThermalDeviceType.HOLOSUN:
                __instance.IsGlitch = false;
                __instance.IsPixelated = false;
                __instance.IsMotionBlurred = false;

                ThermalMaterialProperties.ApplyOptic(device.MaterialInstance, HolosunThermalOptic.RenderMode);
                HolosunHud.Thermal.Apply(device.MaterialInstance);
                break;

            case EThermalDeviceType.FUSION_THERMAL_ZONE:
                ThermalMaterialProperties.ApplyZone(device.MaterialInstance, ThermalDeviceProfiles.Active);
                break;
        }
    }
}
