using System.Collections.Generic;
using System.Reflection;
using BSG.CameraEffects;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Holosun;
using WTT_CAG.Client.Core.Thermal;
namespace WTT_CAG.Client.Patches.NightVisionPatches;

public class OnPreCullPatch : ModulePatch
{
    // NightVision also sits on the pooled optic camera; only the head camera is used.
    private const string HostCameraName = "FPS Camera";

    // Whether each NightVision is on the head camera, by instance ID. Reading gameObject.name makes a
    // new string every call, and this runs every frame on every NightVision camera.
    private static readonly Dictionary<int, bool> IsHost = new();

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(NightVision), nameof(NightVision.OnPreCull));
    }

    private static bool OnHostCamera(NightVision nightVision)
    {
        var id = nightVision.GetInstanceID();

        if (!IsHost.TryGetValue(id, out var host))
        {
            // Cameras come and go between raids; the IDs of destroyed ones are never reused, so the
            // table only needs clearing now and then to stay small.
            if (IsHost.Count > 32) { IsHost.Clear(); }

            host = nightVision.gameObject.name.Contains(HostCameraName);
            IsHost[id] = host;
        }

        return host;
    }

    [PatchPrefix]
    public static void Prefix(NightVision __instance)
    {
        if (!ThermalAssets.FusionMaterial) { return; }
        if (!OnHostCamera(__instance)) { return; }

        var profile = ThermalDeviceProfiles.Active;
        __instance.TryGetComponent<FusionThermalController>(out var controller);

        if (profile == null)
        {
            if (controller) { Object.Destroy(controller); }
            return;
        }

        if (!controller)
        {
            __instance.gameObject.AddComponent<FusionThermalController>();
            return;
        }

        var overlay = controller.Overlay;

        if (overlay && overlay!.OverlayMaterial)
        {
            ThermalMaterialProperties.ApplyComposite(overlay.OverlayMaterial!, profile, __instance);
        }
    }

    [PatchPostfix]
    public static void Postfix(NightVision __instance)
    {
        // Only the head camera ever gets a controller; on the optic camera it may be the Holosun DRS-NV.
        if (!OnHostCamera(__instance))
        {
            HolosunNightVision.Render(__instance);
            return;
        }

        if (__instance.TryGetComponent<FusionThermalController>(out var controller) && controller.Overlay)
        {
            controller.Overlay!.RebuildCommandBuffer();
        }
    }
}
