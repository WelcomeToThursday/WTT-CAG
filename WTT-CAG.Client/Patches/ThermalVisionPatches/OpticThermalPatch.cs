using System.Reflection;
using HarmonyLib;
using RenderStackStructure.ThermalVisionStructure;
using SPTushonka.Reflection.Patching;
using WTT_CAG.Client.Content.Thermals.Holosun;

namespace WTT_CAG.Client.Patches.ThermalVisionPatches;

public class OpticThermalPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ThermalVisionRenderer), nameof(ThermalVisionRenderer.Render));
    }

    [PatchPrefix]
    public static void Prefix(ThermalVisionRenderer __instance)
    {
        HolosunThermalOptic.BeforeRender(__instance);
    }
}
