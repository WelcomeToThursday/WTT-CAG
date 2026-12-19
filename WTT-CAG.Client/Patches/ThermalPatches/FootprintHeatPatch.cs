using System.Reflection;
using EFT;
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

    // DefaultPlay(bank, volume, EAudioMovementState): the state is read by name from the third
    // argument, so this doesn't depend on which namespace the enum lives in.
    [PatchPostfix]
    public static void Postfix(Player __instance, object[] __args)
    {
        if (__args is not { Length: >= 3 } || __args[2]?.ToString() != "Sprint") { return; }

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
