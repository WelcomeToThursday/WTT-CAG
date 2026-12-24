using System.Reflection;
using EFT;
using CommonAssets.Scripts.Audio;
using HarmonyLib;
using SPT.Reflection.Patching;
using WTT_CAG.Client.Content.Ground;

namespace WTT_CAG.Client.Patches.ThermalPatches;

// Footprints (Content/Ground/Footprints): visible prints and their heat. The game plays a sound for every step a
// player takes on foot: walking and crouching through PlayStepSound, sprinting through DefaultPlay
// with the Sprint state. The postfixes only record where the step landed.
public class PlayStepSoundPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player), nameof(Player.PlayStepSound));
    }

    [PatchPostfix]
    public static void Postfix(Player __instance)
    {
        try
        {
            Footprints.OnStep(__instance);
        }
        catch
        {
            // Never let a footprint get in the way of a step.
        }
    }
}

public class SprintStepSoundPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player), nameof(Player.DefaultPlay));
    }

    [PatchPostfix]
    public static void Postfix(Player __instance, EAudioMovementState movementState)
    {
        if (movementState != EAudioMovementState.Sprint) { return; }

        try
        {
            Footprints.OnStep(__instance);
        }
        catch
        {
            // Never let a footprint get in the way of a step.
        }
    }
}
