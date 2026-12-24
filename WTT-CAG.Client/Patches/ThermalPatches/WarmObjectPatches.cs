using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Fusion;

namespace WTT_CAG.Client.Patches.ThermalPatches;

// What the heat layer keeps a list of tells it when it changes, so nothing has to be searched for:
// a body is made, gets a skin, or gear goes on or off it; or the game makes a warm object. Attachments on
// weapons come through SlotViewInsertItemPatch and SlotViewRemoveItemPatch.

// A skin put on a body. Every new body gets its skins this way (PlayerBody.Init).
public class PlayerBodySetSkinPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody), nameof(PlayerBody.SetSkin));

    [PatchPostfix]
    public static void Postfix(PlayerBody __instance) => ThermalHeatLayer.BodyChanged(__instance);
}

// Gear on.
public class BodyGearOnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateAndParent));

    [PatchPostfix]
    public static void Postfix(PlayerBody __0) => ThermalHeatLayer.BodyChanged(__0);
}

// Gear off: its model goes back to the pool, and may be on someone else next.
public class BodyGearOffPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.DestroyCurrentModel));

    [PatchPostfix]
    public static void Postfix(PlayerBody.SlotView __instance) => ThermalHeatLayer.BodyChanged(__instance._playerBody);
}

public class HotObjectAwakePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(HotObject), nameof(HotObject.Awake));

    [PatchPostfix]
    public static void Postfix(HotObject __instance) => ThermalHeatLayer.HotObjectMade(__instance);
}
