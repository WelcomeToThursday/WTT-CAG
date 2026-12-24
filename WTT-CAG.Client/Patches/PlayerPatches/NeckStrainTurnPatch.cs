using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.Goggles;

namespace WTT_CAG.Client.Patches.PlayerPatches;

// A tired neck turns the head more slowly (NeckStrain).
public class NeckStrainTurnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player), nameof(Player.GetRotationMultiplier));
    }

    [PatchPostfix]
    public static void Postfix(Player __instance, ref float __result)
    {
        if (NeckStrain.TurnFactor < 1f && __instance.IsYourPlayer) { __result *= NeckStrain.TurnFactor; }
    }
}
