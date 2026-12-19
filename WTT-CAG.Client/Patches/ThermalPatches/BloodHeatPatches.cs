using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.Ballistics;
using HarmonyLib;
using SPT.Reflection.Patching;
using Systems.Effects;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Fusion;

namespace WTT_CAG.Client.Patches.ThermalPatches;

// Blood for the thermal model (ThermalBloodHeat). Each postfix only records where blood landed;
// the game's own blood is untouched.

// Blood thrown onto walls and floors behind a target the shot passed through.
public class EmitBloodOnEnvironmentPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Effects), nameof(Effects.EmitBloodOnEnvironment));
    }

    [PatchPostfix]
    public static void Postfix(Effects __instance, Vector3 position, Vector3 normal)
    {
        if (__instance.DeferredDecals == null) { return; }  // the game drew no blood either

        ThermalBloodHeat.AddSplatter(position, normal);
    }
}

// Drips under a bleeding player, every 1-3 s while they bleed.
public class EmitBleedingPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Effects), nameof(Effects.EmitBleeding));
    }

    [PatchPostfix]
    public static void Postfix(Effects __instance, Vector3 position, Vector3 normal)
    {
        if (__instance.DeferredDecals == null) { return; }

        ThermalBloodHeat.AddDrip(position, normal);
    }
}

// Wounds: a bullet hitting a body. Uses the game's own Shot type, the same way EffectsCommutator does
// (HitPoint is a property, which the old by-name lookup only found after a Harmony warning).
public class PlayHitEffectPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EffectsCommutator), nameof(EffectsCommutator.PlayHitEffect));
    }

    [PatchPostfix]
    public static void Postfix(Shot info)
    {
        try
        {
            var collider = info?.HittedBallisticCollider;

            if (collider == null || !collider || collider.TypeOfMaterial != MaterialType.Body) { return; }

            var victim = collider.GetComponentInParent<Player>();

            if (victim == null) { return; }

            ThermalBloodHeat.AddWound(victim, collider.transform, info!.HitPoint);
        }
        catch (Exception e)
        {
            Plugin.logger?.LogWarning($"[WTT-CAG] Blood heat: could not read a hit ({e.Message}).");
        }
    }
}
