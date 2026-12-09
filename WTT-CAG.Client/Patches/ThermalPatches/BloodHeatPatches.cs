using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using Systems.Effects;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Fusion;

namespace WTT_CAG.Client.Patches.ThermalPatches;

// Blood for the goggle heat model (ThermalBloodHeat). Each postfix only records where blood landed;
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

// A hit on a player. Only flesh hits (material Body, not BodyArmor) leave a wound. Shot and
// PlayerHitInfo are read by member name, so this doesn't depend on where the game declares them.
public class PlayHitEffectPatch : ModulePatch
{
    private static readonly Dictionary<(Type, string), Func<object, object?>?> Readers = new();

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EffectsCommutator), nameof(EffectsCommutator.PlayHitEffect));
    }

    [PatchPostfix]
    public static void Postfix(object info, object playerHitInfo)
    {
        try
        {
            if (playerHitInfo == null || info == null) { return; }
            if (Read(playerHitInfo, "Material")?.ToString() != "Body") { return; }

            if (Read(info, "HittedBallisticCollider") is not Component collider || !collider) { return; }
            if (Read(info, "HitPoint") is not Vector3 point) { return; }

            var victim = collider.GetComponentInParent<Player>();

            if (victim == null) { return; }

            ThermalBloodHeat.AddWound(victim, collider.transform, point);
        }
        catch (Exception e)
        {
            Plugin.logger?.LogWarning($"[WTT-CAG] Blood heat: could not read a hit ({e.Message}).");
        }
    }

    // A field or property by name, looked up once per type.
    private static object? Read(object target, string name)
    {
        var key = (target.GetType(), name);

        if (!Readers.TryGetValue(key, out var reader))
        {
            var field = AccessTools.Field(key.Item1, name);
            var property = field == null ? AccessTools.Property(key.Item1, name) : null;

            reader = field != null ? field.GetValue
                   : property?.GetGetMethod(true) != null ? property.GetValue
                   : null;

            Readers[key] = reader;
        }

        return reader?.Invoke(target);
    }
}
