using System.Reflection;
using EFT.NextObservedPlayer;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// ObservedPlayerEquipmentViewController.ApplyChangeModOnItemCommand: an observed player (Fika) adds or
// removes a mod on an existing model without rebuilding it. Refit the finished helmet afterwards;
// by then the added subtree has been merged into the helmet's ContainerCollectionView.
public class ObservedModChangePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ObservedPlayerEquipmentViewController), nameof(ObservedPlayerEquipmentViewController.ApplyChangeModOnItemCommand));
    }

    [PatchPostfix]
    public static void Postfix(ObservedPlayerEquipmentViewController __instance)
    {
        HelmetAccessoryFitter.FitObservedHeadwear(__instance._playerBody);
    }
}
