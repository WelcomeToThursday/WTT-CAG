using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// PlayerBody.SlotView.CreateAndParent(PlayerBody, GameObject): the finished model has just been put on
// a body. Headwear only. Local headwear comes back through here on every Item.ChildrenChanged.
public class PlayerBodyCreateAndParentPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateAndParent));
    }

    [PatchPostfix]
    public static void Postfix(PlayerBody.SlotView __instance, GameObject __1)
    {
        if (__instance.EquipmentSlot != EquipmentSlot.Headwear) { return; }

        HelmetAccessoryFitter.FitBodyModel(__1, __instance._item);
    }
}
