using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// ContainerCollectionView.SlotView.InsertItem(Item, GameObject): runs after the stock SetParent and
// ModPlacer pose. Only clears a pooled root's stale capture; fitting happens on finished models.
public class SlotViewInsertItemPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ContainerCollectionView.SlotView), nameof(ContainerCollectionView.SlotView.InsertItem), [typeof(Item), typeof(GameObject)]);
    }

    [PatchPostfix]
    public static void Postfix(GameObject __1)
    {
        HelmetAccessoryFitter.OnInsert(__1);
    }
}
