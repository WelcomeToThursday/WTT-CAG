using System.Reflection;
using EFT.UI.WeaponModding;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// WeaponPreview.Zoom: skipped for the edited preview while the accessory editor is open.
public class WeaponPreviewZoomPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(WeaponPreview), nameof(WeaponPreview.Zoom));
    }

    [PatchPrefix]
    public static bool Prefix(WeaponPreview __instance)
    {
        return !HelmetAccessoryEditor.SuppressRotate(__instance);
    }
}
