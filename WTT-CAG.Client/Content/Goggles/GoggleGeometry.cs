using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Compat;

namespace WTT_CAG.Client.Content.Goggles;

// The worn goggle's real optics (objective offsets, see-through eyepieces, bright cutoff), handed to Borkel's
// renderer through his external API, version 2. Tubes: binocular 0 left, 1 right; quad 0 to 3, left to right.
internal static class GoggleGeometry
{
    private sealed class Optics(string name, Vector3[] objectives, float seeThrough, Color filter, float brightCutoff)
    {
        public readonly string Name = name;
        public readonly Vector3[] Objectives = objectives;   // metres, view space: x right, y up, z forward
        public readonly float SeeThrough = seeThrough;       // share of the direct view the eyepiece passes
        public readonly Color Filter = filter;               // colour the eyepiece passes, linear
        public readonly float BrightCutoff = brightCutoff;   // 0 = none (see Borkel's SetLensSeeThrough)
    }

    private static readonly Dictionary<string, Optics> ByTemplate = new()
    {
        // Steiner AN/PVS-21: eyepieces 60 mm apart, objectives 90 mm apart and 40 mm lower. The ruby filter's
        // colour is from photos taken through a real one, softened a little; how much light it passes is set by eye. The
        // tube fades out from a lit room, where owners see both pictures, to daylight, where only the direct view is left.
        ["6b2593ad6b2ffc768a547048"] = new Optics(
            "AN/PVS-21",
            [new Vector3(-0.015f, -0.04f, 0f), new Vector3(0.015f, -0.04f, 0f)],
            seeThrough: 0.8f,
            filter: new Color(1f, 0.26f, 0.4f),
            brightCutoff: 0.25f),
    };

    private static readonly object Owner = new();
    private static Component? _renderer;
    private static string? _loggedFor;
    private static bool _warnedApi;

    // Called from Plugin.Update.
    public static void Tick()
    {
        if (!BorkelNvg.Available || !BorkelNvg.Api) { return; }

        var optics = WornOptics(out var templateId);
        var renderer = optics != null ? HeadRenderer() : null;

        if (renderer != _renderer && _renderer) { BorkelNvg.ClearOwner(_renderer, Owner); }

        _renderer = renderer;

        if (optics == null || !renderer) { return; }

        if (!BorkelNvg.GeometryApi)
        {
            if (!_warnedApi)
            {
                _warnedApi = true;
                Plugin.logger?.LogWarning($"[WTT-CAG] The {optics.Name}'s offset objectives and see-through eyepieces need Borkel's external API 2 - his installed version only has API 1.");
            }

            return;
        }

        // His renderer clears what other mods set whenever a goggle's settings are applied, so this
        // is sent every frame.
        for (var tube = 0; tube < optics.Objectives.Length; tube++)
        {
            BorkelNvg.SetLensObjectiveOffset(renderer!, Owner, tube, optics.Objectives[tube]);
            BorkelNvg.SetLensSeeThrough(renderer!, Owner, tube, optics.SeeThrough, optics.BrightCutoff);
        }

        BorkelNvg.SetSeeThroughTint(renderer!, Owner, optics.Filter);
        Log(optics, templateId!, renderer!);
    }

    private static Optics? WornOptics(out string? templateId)
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        templateId = player?.NightVisionObserver?.Component?.Item?.StringTemplateId;

        return templateId != null && ByTemplate.TryGetValue(templateId, out var optics) ? optics : null;
    }

    // Borkel's renderer on the head camera, while the goggle is down and he is drawing.
    public static Component? HeadRenderer()
    {
        var manager = CameraManager.Instance;
        var nightVision = manager != null ? manager.NightVision : null;

        if (!nightVision || !nightVision!.On || !nightVision.TryGetComponent<Camera>(out var camera)) { return null; }

        return BorkelNvg.ActiveRenderer(camera);
    }

    private static void Log(Optics optics, string templateId, Component renderer)
    {
        if (_loggedFor == templateId) { return; }

        _loggedFor = templateId;

        var objectives = string.Join("; ", System.Array.ConvertAll(optics.Objectives, o => $"{o.x * 1000f:F0}/{o.y * 1000f:F0}/{o.z * 1000f:F0} mm"));
        var shader = BorkelNvg.ShaderHasGeometryApi(renderer)
            ? ""
            : " His loaded brnvg_shaders.bundle predates API 2, so none of it shows: rebuild it from the PR's CustomNightVision.shader.";

        CagLog.Info($"[WTT-CAG] {optics.Name}: objectives (right/up/forward of each eye) {objectives}; see-through eyepieces passing {optics.SeeThrough:P0} of the direct view; bright-light cutoff {(optics.BrightCutoff > 0f ? "on" : "off")}.{shader}");
    }
}
