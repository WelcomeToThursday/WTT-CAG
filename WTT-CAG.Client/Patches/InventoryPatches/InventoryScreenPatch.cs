using System.Reflection;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Patches.InventoryPatches;

// Gear only changes through the inventory screen (your own, or a body's or container's, which opens
// the same screen), so what CAG reads off your gear is re-read when it closes (InventoryWatch).
public class InventoryScreenClosePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InventoryScreen), nameof(InventoryScreen.Close));
    }

    [PatchPostfix]
    public static void Postfix()
    {
        InventoryWatch.Changed();
    }
}
