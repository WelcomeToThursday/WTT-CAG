using System.Reflection;
using EFT.UI.WeaponModding;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// WeaponPreview.PositionGameObject: a preview's finished model has just been placed. Fits it and
// tells an editor bound to this preview that its model was replaced.
public class WeaponPreviewPositionPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(WeaponPreview), nameof(WeaponPreview.PositionGameObject));
    }

    [PatchPostfix]
    public static void Postfix(WeaponPreview __instance, GameObject __0)
    {
        if (__0) { InspectPreviews.OnModelPlaced(__instance, __0); }
    }
}
