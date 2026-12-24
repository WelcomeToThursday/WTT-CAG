using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.Thermals.Holosun;

namespace WTT_CAG.Client.Patches.ThermalPatches;

// The Holosuns are 1x reflex sights, but their thermal and night vision pictures need an optic camera, so the game takes it
// for a magnified optic and narrows your whole view to 35 degrees when you aim. It gets the red dot's
// view instead: your own field of view less 15. Mods that set their own aiming view (FOVFix) pass other
// values and are left alone.
public class HolosunAimFovPatch : ModulePatch
{
    private const float OpticAimFov = 35f;
    private const float RedDotReduction = 15f;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(CameraManager), nameof(CameraManager.SetFov));
    }

    [PatchPrefix]
    public static void Prefix(ref float x)
    {
        // Exact on purpose: the game passes the constant 35.
        if (x != OpticAimFov || !(HolosunThermalOptic.IsAimed || HolosunNightVision.IsAimed)) { return; }

        var animation = Singleton<GameWorld>.Instance?.MainPlayer?.ProceduralWeaponAnimation;

        if (animation != null) { x = animation.HeadBobbing - RedDotReduction; }
    }
}
