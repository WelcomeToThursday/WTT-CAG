using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.HelmetAccessories;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// TacticalComboVisualController.UpdateBeams: a light was switched, or its helmet's model was built again.
public class HelmetStrobeUpdatePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(TacticalComboVisualController), nameof(TacticalComboVisualController.UpdateBeams));
    }

    [PatchPostfix]
    public static void Postfix(TacticalComboVisualController __instance)
    {
        HelmetStrobe.Refresh(__instance);
    }
}

// HeadLightsValidator.AddLight: the game moves the lights on your own helmet to just in front of your eyes, to aim them
// where you look. A strobe shines all round, so it stays on the helmet; its model is hidden from you as the game does.
public class HelmetStrobeOwnViewPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(HeadLightsValidator), nameof(HeadLightsValidator.AddLight));
    }

    [PatchPrefix]
    public static bool Prefix(Transform tactical)
    {
        if (!tactical.TryGetComponent<TacticalComboVisualController>(out var light) || !HelmetStrobe.Is(light)) { return true; }

        foreach (var renderer in tactical.GetComponentsInChildren<MeshRenderer>(true)) { renderer.enabled = false; }

        return false;
    }
}

// Player.SwitchHeadLights: the game's key switches every light on the helmet together. The strobe has keys of its own, so
// the game's leave it alone, unless its key isn't set or it is the only light there.
public class HelmetStrobeSwitchPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player), nameof(Player.SwitchHeadLights));
    }

    [PatchPrefix]
    public static void Prefix(ref IEnumerable<TacticalComboVisualController> ____helmetLightControllers, out IEnumerable<TacticalComboVisualController> __state)
    {
        var all = ____helmetLightControllers;
        __state = all;

        if (HelmetStrobe.OwnKey) { ____helmetLightControllers = all.Where(HelmetStrobe.Is).ToList(); }
        else if (KeyboardConfigSection.StrobeKey?.Value.MainKey is not (null or KeyCode.None))
        {
            var others = all.Where(light => !HelmetStrobe.Is(light)).ToList();

            if (others.Count > 0) { ____helmetLightControllers = others; }
        }
    }

    [PatchFinalizer]
    public static void Finalizer(ref IEnumerable<TacticalComboVisualController> ____helmetLightControllers, IEnumerable<TacticalComboVisualController> __state)
    {
        if (__state != null) { ____helmetLightControllers = __state; }
    }
}
