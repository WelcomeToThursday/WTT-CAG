using System.Reflection;
using EFT.UI.WeaponModding;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// WeaponPreview.Rotate: skipped for the edited preview while the accessory editor is open.
public class WeaponPreviewRotatePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(WeaponPreview), nameof(WeaponPreview.Rotate));
    }

    [PatchPrefix]
    public static bool Prefix(WeaponPreview __instance)
    {
        return !HelmetAccessoryEditor.SuppressRotate(__instance);
    }
}
