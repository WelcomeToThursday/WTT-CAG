using System.Reflection;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// ItemSpecificationPanel.Close: runs before the panel hides its preview and returns it to the pool,
// so the editor lets go while its camera and model still exist.
public class ItemSpecificationPanelClosePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.DeclaredMethod(typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.Close));
    }

    [PatchPrefix]
    public static void Prefix(ItemSpecificationPanel __instance)
    {
        InspectPreviews.OnPanelClosing(__instance);
    }
}
