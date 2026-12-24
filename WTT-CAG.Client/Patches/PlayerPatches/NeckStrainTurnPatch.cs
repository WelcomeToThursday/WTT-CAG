using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Content.Thermals.Holosun;

namespace WTT_CAG.Client.Patches.PlayerPatches;

// A tired neck turns the head more slowly (NeckStrain), and the Holosuns' digital zoom slows the aim to
// match the picture: they stay 1x sights to the game, so the game doesn't.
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

        if (!__instance.IsYourPlayer) { return; }

        var zoom = HolosunNightVision.Zoom * HolosunThermalOptic.Zoom;

        if (zoom > 1f) { __result /= zoom; }
    }
}
