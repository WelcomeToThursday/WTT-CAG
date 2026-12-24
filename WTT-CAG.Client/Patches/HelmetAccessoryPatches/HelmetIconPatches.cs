using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// ItemIconCreator.PoseModelByPivot: a finished model is about to be framed and drawn as an inventory icon.
public class HelmetIconPosePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ItemIconCreator), nameof(ItemIconCreator.PoseModelByPivot));
    }

    [PatchPrefix]
    public static void Prefix(GameObject model)
    {
        HelmetAccessoryFitter.FitIconModel(model);
    }
}

// IconsHash.GetItemHash: the name an icon is cached under, in memory and on disk. Saved positions are part of it, so
// moving an accessory draws a new icon.
public class HelmetIconHashPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(IconsHash), nameof(IconsHash.GetItemHash));
    }

    [PatchPostfix]
    public static void Postfix(Item item, ref int __result)
    {
        __result ^= HelmetAccessoryFitter.IconHash(item);
    }
}
