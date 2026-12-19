using System.Reflection;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.Celestial;

namespace WTT_CAG.Client.Patches.SkyPatches;

// The sun's real path for the season (RealSun): the sky works its sun out with the season's date and
// Tarkov's latitude, and gets its own back straight after.
public class RealSunPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(TOD_Sky), nameof(TOD_Sky.UpdateCelestials));
    }

    [PatchPrefix]
    public static void Prefix(TOD_Sky __instance, out RealSun.Lent __state)
    {
        __state = default;

        try
        {
            __state = RealSun.Lend(__instance);
        }
        catch
        {
            // Never stop the sky.
        }
    }

    [PatchPostfix]
    public static void Postfix(TOD_Sky __instance, RealSun.Lent __state)
    {
        try
        {
            RealSun.GiveBack(__instance, __state);
        }
        catch
        {
            // Never stop the sky.
        }
    }
}
