using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Compat;

namespace WTT_CAG.Client.Content.Goggles;

// The worn goggle's own optics, from the real goggle's measurements, handed to Borkel's renderer
// through his external API (version 2). Nothing is drawn by CAG.
//
//   Objective offset   where each tube's objective sits relative to the eye it serves. A goggle whose
//                      objectives aren't in line with its eyepieces shows each eye the view from its
//                      objective: near things shift in the tube's image, while the direct view (and
//                      the rifle's sights in it) stays where the eye is.
//   See-through        the eyepiece's combiner passes part of the direct view and adds the tube's
//                      image on top, so the tube's image only stands out while the scene is dark.
//   Bright cutoff      the tube's bright-light protection shuts it off in bright light; through a
//                      see-through eyepiece the direct view is what's left.
//
// Tube indices follow Borkel's layout: monocular 0; binocular 0 left, 1 right; quad 0 outer left to
// 3 outer right.
internal static class GoggleGeometry
{
    private sealed class Optics(string name, Vector3[] objectives, float seeThrough, float brightCutoff)
    {
        public readonly string Name = name;
        public readonly Vector3[] Objectives = objectives;   // metres, view space: x right, y up, z forward
        public readonly float SeeThrough = seeThrough;       // share of the direct view the eyepiece passes
        public readonly float BrightCutoff = brightCutoff;   // 0 = none (see Borkel's SetLensSeeThrough)
    }

    private static readonly Dictionary<string, Optics> ByTemplate = new()
    {
        // Steiner AN/PVS-21 LPNVG. Folded optics: eyepieces 60 mm apart, objectives 90 mm apart and
        // 40 mm below the eyepieces (centre to centre), so each objective sits 15 mm further out
        // than its eye and 40 mm lower. See-through eyepieces; the combiner's share is not published,
        // so half (a plain 50/50 beam splitter). The tube cuts out once the scene is past what its
        // gain control can turn down.
        ["6b2593ad6b2ffc768a547048"] = new Optics(
            "AN/PVS-21",
            [new Vector3(-0.015f, -0.04f, 0f), new Vector3(0.015f, -0.04f, 0f)],
            seeThrough: 0.5f,
            brightCutoff: 1f),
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

        Log(optics, templateId!, renderer!);
    }

    private static Optics? WornOptics(out string? templateId)
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        templateId = player?.NightVisionObserver?.Component?.Item?.StringTemplateId;

        return templateId != null && ByTemplate.TryGetValue(templateId, out var optics) ? optics : null;
    }

    // Borkel's renderer on the head camera, while the goggle is down and he is drawing.
    private static Component? HeadRenderer()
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
