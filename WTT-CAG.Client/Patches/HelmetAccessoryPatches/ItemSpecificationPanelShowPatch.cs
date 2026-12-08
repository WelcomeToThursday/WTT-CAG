using System.Reflection;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// ItemSpecificationPanel.Show: an inspect window opened. Records its WeaponPreview and CameraImage.
public class ItemSpecificationPanelShowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.FirstMethod(typeof(ItemSpecificationPanel), m => m.Name == nameof(ItemSpecificationPanel.Show) && m.DeclaringType == typeof(ItemSpecificationPanel));
    }

    [PatchPostfix]
    public static void Postfix(ItemSpecificationPanel __instance)
    {
        InspectPreviews.OnPanelShown(__instance);
    }
}
