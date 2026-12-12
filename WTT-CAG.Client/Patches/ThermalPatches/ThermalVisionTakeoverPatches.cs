using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Patches.ThermalPatches;

// Every thermal device in the game goes through ThermalVision (the T-7 on the FPS camera, thermal
// scopes on the pooled optic camera) and so does the goggles' zone camera. In OnPreCull it:
//
//   1. switches every material to its fake heat colour (_ThermalVisionOn = 1) and drops shadows;
//   2. queues a copy of that colour (GBuffer0) into the camera target before transparents;
//   3. queues its own display passes (sharpen, palette) and the device effects after transparents.
//
// The postfix undoes 1 and 2 and leaves 3 alone: the scene renders normally, CagThermalCamera
// writes this mod's temperature image where the GBuffer copy went, and the device's own display
// runs on that. Switching Thermal Simulation off in F12 gives the game's thermal back unchanged.
public class ThermalVisionPreCullPatch : ModulePatch
{
    private static readonly int ThermalVisionOnId = Shader.PropertyToID("_ThermalVisionOn");
    private static readonly int DepthFadeId = Shader.PropertyToID("_DepthFade");

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.OnPreCull));
    }

    [PatchPostfix]
    public static void Postfix(ThermalVision __instance)
    {
        if (!__instance.On || !ThermalWorld.Active)
        {
            CagThermalCamera.ClearFor(__instance);
            return;
        }

        // 2: no GBuffer copy.
        ThermalVisionAccess.GBufferCopy(__instance)?.Clear();

        // 1: materials render normally, so the G-buffer holds real albedo, specular and normals.
        Shader.SetGlobalFloat(ThermalVisionOnId, 0f);

        // ThermalVision saved the player's shadow distance before zeroing it and puts it back in OnPostRender.
        var shadows = ThermalWorld.ShadowsOn;
        QualitySettings.shadowDistance = shadows ? ThermalWorld.ShadowDistanceMetres : 0f;

        if (shadows) { ThermalShadowCascades.Apply(ThermalWorld.ShadowCascadeCount); }

        // The model already fades distant heat into the air; the game's own distance fade would do it twice.
        var material = ThermalVisionAccess.Material(__instance);

        if (material && material!.HasProperty(DepthFadeId)) { material.SetFloat(DepthFadeId, 0f); }

        CagThermalCamera.For(__instance)?.Render(shadows);
    }
}

public class ThermalVisionPostRenderPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.OnPostRender));
    }

    [PatchPostfix]
    public static void Postfix(ThermalVision __instance)
    {
        CagThermalCamera.ClearFor(__instance);
        ThermalShadowCascades.Restore();
    }
}

public class ThermalVisionDisablePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ThermalVision), nameof(ThermalVision.OnDisable));
    }

    [PatchPostfix]
    public static void Postfix(ThermalVision __instance)
    {
        CagThermalCamera.ClearFor(__instance);
    }
}

// The thermal cameras draw their sun shadows in fewer cascades than the player's view. Set in the
// thermal camera's OnPreCull and put back in its OnPostRender, the same way ThermalVision handles the
// shadow distance. If a thermal camera is switched off between the two, Plugin.Update puts the
// player's value back before the next frame.
internal static class ThermalShadowCascades
{
    private static int _saved = -1;
    private static bool _logged;

    public static void Apply(int cascades)
    {
        if (_saved < 0) { _saved = QualitySettings.shadowCascades; }

        // Fewer than the player's own setting only: never extra shadow work.
        var used = Mathf.Max(1, Mathf.Min(cascades, _saved));

        QualitySettings.shadowCascades = used;

        if (_logged) { return; }

        _logged = true;
        CagLog.Info($"[WTT-CAG] Thermal sun shadows: {used} cascade(s) (setting {cascades}, your view uses {_saved}).");
    }

    public static void Restore()
    {
        if (_saved < 0) { return; }

        QualitySettings.shadowCascades = _saved;
        _saved = -1;
    }

    public static void RestoreIfLeft() => Restore();
}

// ThermalVision's private fields, found by type rather than by name so a renamed field in another
// game build still resolves.
internal static class ThermalVisionAccess
{
    private const string GBufferCopyName = "CopyGBuffer0CB";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly List<FieldInfo> BufferFields = new();
    private static readonly FieldInfo? MaterialField;
    private static bool _warnedBuffer;

    static ThermalVisionAccess()
    {
        var materials = new List<FieldInfo>();

        foreach (var field in typeof(ThermalVision).GetFields(Flags))
        {
            if (field.FieldType == typeof(CommandBuffer)) { BufferFields.Add(field); }
            if (field.FieldType == typeof(Material)) { materials.Add(field); }
        }

        MaterialField = materials.Find(f => f.Name == "_material") ?? (materials.Count == 1 ? materials[0] : null);

        CagLog.Info($"[WTT-CAG] ThermalVision takeover: {BufferFields.Count} command buffer field(s), material field {(MaterialField != null ? MaterialField.Name : "not found")}.");
    }

    // The buffer is told apart by the name ThermalVision gives it.
    public static CommandBuffer? GBufferCopy(ThermalVision instance)
    {
        foreach (var field in BufferFields)
        {
            if (field.GetValue(instance) is CommandBuffer buffer && buffer.name == GBufferCopyName) { return buffer; }
        }

        if (!_warnedBuffer)
        {
            _warnedBuffer = true;
            CagLog.Info($"[WTT-CAG] ThermalVision has no '{GBufferCopyName}' buffer in this game build. Harmless: the thermal model overwrites the copy anyway.");
        }

        return null;
    }

    public static Material? Material(ThermalVision instance)
    {
        return MaterialField?.GetValue(instance) as Material;
    }
}
