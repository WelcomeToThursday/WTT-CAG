using System.Reflection;
using EFT.CameraControl;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.Goggles;

namespace WTT_CAG.Client.Patches.PlayerPatches;

// The other half of AimView's body turn: the view stays where it was looking while the body, and the gun with it, turns.
public class AimGunSidePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(FirstPersonCameraState), nameof(FirstPersonCameraState.ManualLateUpdate));
    }

    [PatchPostfix]
    public static void Postfix(FirstPersonCameraState __instance)
    {
        if (AimView.BodyYaw == 0f || !__instance._cameraTransform) { return; }

        __instance._cameraTransform.rotation = Quaternion.AngleAxis(-AimView.BodyYaw, Vector3.up) * __instance._cameraTransform.rotation;
    }
}
