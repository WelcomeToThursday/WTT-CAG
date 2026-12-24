using System.Reflection;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.HelmetAccessories;
using WTT_CAG.Client.Content.Thermals.Fusion;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// ContainerCollectionView.SlotView.RemoveItem: put a fitted root back to stock and drop references
// before the view forgets it (removal, pool return, model disposal).
public class SlotViewRemoveItemPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ContainerCollectionView.SlotView), nameof(ContainerCollectionView.SlotView.RemoveItem));
    }

    [PatchPrefix]
    public static void Prefix(ContainerCollectionView.SlotView __instance)
    {
        ThermalWeaponHeat.ItemChanged(__instance.Bone);
        HelmetAccessoryFitter.OnRemove(__instance);
    }
}
