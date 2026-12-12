using System;
using System.Collections.Generic;
using System.Reflection;
using System.Globalization;
using System.Linq;
using System.Text;
using Comfort.Common;
using EFT;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Thermals;

// Debug: on the Heat Probe key, logs what the thermal camera is looking at and why it reads as it does.
// Uses the goggles' sensor when it is on, otherwise the last camera the thermal model rendered (T-7,
// thermal scope, Holosun).
//
//  1. The thermal model's inputs (air, sun, sky, weather) and, once read back from the GPU, the
//     temperatures it worked out: the display range, the spread over the view and the crosshair, in C.
//  2. The object under the crosshair: name and shader. For a player, the temperatures the model
//     draws them at. For reference, the game's own heat values for its material (_Temperature = min,
//     max, factor; _HeatThermalFactor; HotObject C), which only matter with Thermal Simulation off:
//        game brightness = clamp(max(surface red x factor, min x HeatThermalFactor), up to max)
//  3. Every warm object (HotObject) in the sensor's view within 200 m, nearest first.
//  4. Goggles: once the next sensor sample arrives, the heat FusionSensor measured at the crosshair,
//     on the same scale as Hot Threshold (centre of the sensor image = the crosshair).
internal static class ThermalHeatProbe
{
    private const float MaxRange = 1000f;
    private const float ListRange = 200f;
    private const int ListCount = 12;

    private static readonly int TemperatureId = Shader.PropertyToID("_Temperature");
    private static readonly int HeatThermalFactorId = Shader.PropertyToID("_HeatThermalFactor");
    private static readonly int HeatTempId = Shader.PropertyToID("_HeatTemp");

    private static readonly MaterialPropertyBlock Block = new();

    // Points to measure once the sensor sample arrives: a label and where it sits in the sensor image.
    private static readonly List<(string label, Vector2 uv)> Pending = new();

    public static void Probe()
    {
        var zone = FusionThermalZoneCamera.Instance;
        var zoneCamera = zone && zone!.IsActive ? zone.SensorCamera : null;
        var model = CagThermalCamera.Current;
        var camera = zoneCamera ? zoneCamera : model ? model!.Camera : null;

        if (!camera)
        {
            CagLog.Info("[WTT-CAG] Heat probe: no thermal camera - turn on a thermal device (goggles, T-7 or a thermal scope) first.");
            return;
        }

        var log = new StringBuilder();
        var origin = camera!.transform.position;
        var ray = new Ray(origin, camera.transform.forward);
        var me = Singleton<GameWorld>.Instance?.MainPlayer;

        log.AppendLine($"[WTT-CAG] ===== Heat probe ({camera.name}) =====");
        log.AppendLine(ThermalWorld.Active
            ? $"Thermal model: on, {ThermalHeatLayer.ScanSummary}. Its temperatures follow in a separate entry."
            : "Thermal model: off (F12 > Thermal > Thermal Simulation, or the bundle lacks its shaders) - the game's own thermal.");

        if (zoneCamera)
        {
            log.AppendLine($"Goggle sensor render: {zone!.LastRenderingPath}, _ThermalVisionOn = {zone.LastThermalVisionOn:F0} (0 with the thermal model, 1 with the game's thermal)");
        }

        Pending.Clear();
        Pending.Add(("crosshair: " + DescribeCrosshair(log, ray, me), new Vector2(0.5f, 0.5f)));
        ListWarmObjects(log, camera, me);

        CagLog.Info(log.ToString().TrimEnd());

        var modelCamera = camera.GetComponent<CagThermalCamera>();

        if (ThermalWorld.Active && modelCamera) { modelCamera!.RequestProbe(text => CagLog.Info(text)); }

        if (!zoneCamera)
        {
            Pending.Clear();
            return;
        }

        if (!zone!.RequestProbeSample())
        {
            CagLog.Info("[WTT-CAG] Heat probe: the goggle sensor can't be sampled right now (no sample buffer).");
            Pending.Clear();
        }
    }

    // From FusionThermalZoneCamera when the requested sample is read back. 'heat' is the sample
    // texture, row by row, on the scale FusionSensor thresholds against.
    public static void OnSample(float[] heat, int width, int height)
    {
        if (Pending.Count == 0) { return; }

        var sorted = heat.Where(v => v > 1e-3f).OrderBy(v => v).ToArray();
        var median = sorted.Length > 0 ? sorted[sorted.Length / 2] : 0f;
        var log = new StringBuilder();

        log.AppendLine($"[WTT-CAG] Heat probe - measured by the sensor (Hot Threshold compares against these; view median {F(median)}, max {F(sorted.Length > 0 ? sorted[sorted.Length - 1] : 0f)}):");

        foreach (var (label, uv) in Pending)
        {
            // 3x3 samples (about 15x15 sensor pixels) around the point. The second figure reads the
            // image upside down, in case the sample's rows run the other way on this GPU.
            var (avg, max) = Window(heat, width, height, uv.x, uv.y);
            var (_, maxFlipped) = Window(heat, width, height, uv.x, 1f - uv.y);

            log.AppendLine($"  {label}: avg {F(avg)}, max {F(max)} (flipped-row check max {F(maxFlipped)})");
        }

        CagLog.Info(log.ToString().TrimEnd());
        Pending.Clear();
    }

    private static (float avg, float max) Window(float[] heat, int width, int height, float u, float v)
    {
        var cx = Mathf.Clamp((int)(u * width), 0, width - 1);
        var cy = Mathf.Clamp((int)(v * height), 0, height - 1);
        float sum = 0f, max = 0f;
        var n = 0;

        for (var y = cy - 1; y <= cy + 1; y++)
        {
            for (var x = cx - 1; x <= cx + 1; x++)
            {
                if (x < 0 || y < 0 || x >= width || y >= height) { continue; }

                var value = heat[y * width + x];
                sum += value;
                max = Mathf.Max(max, value);
                n++;
            }
        }

        return (n > 0 ? sum / n : 0f, max);
    }

    // ── Crosshair target ────────────────────────────────────────────────────

    private static string DescribeCrosshair(StringBuilder log, Ray ray, Player? me)
    {
        var hits = Physics.RaycastAll(ray, MaxRange, ~0, QueryTriggerInteraction.Ignore);
        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (var hit in hits)
        {
            var player = hit.collider.GetComponentInParent<Player>();

            if (me != null && player == me) { continue; }  // our own head and gear

            if (player != null)
            {
                DescribePlayer(log, player, hit.distance);
                return $"{player.Profile?.Nickname ?? player.name}, {hit.distance:F0} m";
            }

            var name = hit.collider.transform.root.name;

            log.AppendLine($"Crosshair: '{name}' / '{hit.collider.name}' at {hit.distance:F1} m");

            // Unity terrain has no Renderer: its material lives on the Terrain component. The terrain
            // types sit in Unity modules this project doesn't reference, so they're read by name.
            if (hit.collider.GetType().Name == "TerrainCollider")
            {
                log.AppendLine("  " + DescribeTerrain(hit.collider.GetComponent("Terrain")));

                return $"terrain, {hit.distance:F0} m";
            }

            var renderers = RenderersFor(hit.collider);

            if (renderers.Count == 0) { log.AppendLine("  (no renderer found on this collider)"); }

            foreach (var renderer in renderers.Take(3)) { log.AppendLine("  " + DescribeRenderer(renderer)); }

            return $"'{name}', {hit.distance:F0} m";
        }

        log.AppendLine("Crosshair: nothing hit within 1000 m (sky).");
        return "sky";
    }

    private static void DescribePlayer(StringBuilder log, Player player, float distance)
    {
        log.AppendLine($"Crosshair: player '{player.Profile?.Nickname ?? player.name}' at {distance:F1} m ({(player.HealthController?.IsAlive == false ? "dead" : "alive")})");

        var body = player.PlayerBody;

        if (body == null) { log.AppendLine("  (no PlayerBody)"); return; }

        HotObject? torso = null;

        if (body.BodySkins.TryGetValue(EBodyModelPart.Body, out var torsoSkin) && torsoSkin && torsoSkin._lods is { Length: > 0 } && torsoSkin._lods[0])
        {
            torso = torsoSkin._lods[0].GetComponent<HotObject>();
        }

        log.AppendLine("  Thermal model draws them at: " + ThermalHeatLayer.DescribeBody(torso) + $", exertion {ThermalHeatLayer.ExertionOf(player):F2} (not included above)");
        log.AppendLine("  Game values (only used with Thermal Simulation off):");

        // Skin parts carry the body temperature (HotObject); worn items have their own materials.
        foreach (var pair in body.BodySkins)
        {
            var renderer = pair.Value ? pair.Value.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.enabled) : null;

            if (renderer) { log.AppendLine($"  Skin {pair.Key}: " + DescribeRenderer(renderer!)); }
        }

        foreach (var view in body.SlotViews.GetValuesEnumerator())
        {
            if (view?.Model == null) { continue; }

            var renderer = view.Renderers.FirstOrDefault(r => r && r.enabled)
                           ?? view.Dresses?.SelectMany(d => d.GetBodyRenderer().Renderers).FirstOrDefault(r => r && r.enabled);

            if (renderer) { log.AppendLine($"  Worn {view.EquipmentSlot}: " + DescribeRenderer(renderer!)); }
        }
    }

    private static List<Renderer> RenderersFor(Collider collider)
    {
        var list = new List<Renderer>();

        // A collider usually sits on, under or beside its visible mesh: own object, children,
        // then the first LOD of an enclosing LODGroup, then the nearest renderer above it.
        list.AddRange(collider.GetComponentsInChildren<Renderer>().Where(r => r.enabled));

        if (list.Count == 0)
        {
            var group = collider.GetComponentInParent<LODGroup>();
            var lods = group ? group!.GetLODs() : null;

            if (lods is { Length: > 0 }) { list.AddRange(lods[0].renderers.Where(r => r && r.enabled)); }
        }

        if (list.Count == 0)
        {
            var parent = collider.GetComponentInParent<Renderer>();

            if (parent) { list.Add(parent!); }
        }

        return list;
    }

    // ── Warm objects in view ────────────────────────────────────────────────

    private static void ListWarmObjects(StringBuilder log, Camera camera, Player? me)
    {
        var planes = GeometryUtility.CalculateFrustumPlanes(camera);
        var origin = camera.transform.position;
        var found = new List<(float distance, HotObject hot, Renderer renderer)>();

        foreach (var hot in UnityEngine.Object.FindObjectsOfType<HotObject>())
        {
            var renderer = hot.GetComponent<Renderer>();

            if (!renderer || !renderer.enabled || !renderer.isVisible) { continue; }
            if (me != null && hot.transform.IsChildOf(me.gameObject.transform)) { continue; }
            if (!GeometryUtility.TestPlanesAABB(planes, renderer.bounds)) { continue; }

            var distance = Vector3.Distance(origin, renderer.bounds.center);

            if (distance <= ListRange) { found.Add((distance, hot, renderer)); }
        }

        log.AppendLine($"Warm objects (HotObject) in the sensor's view within {ListRange:F0} m: {found.Count}");

        foreach (var (distance, hot, renderer) in found.OrderBy(f => f.distance).Take(ListCount))
        {
            log.AppendLine($"  {distance,6:F1} m  '{hot.transform.root.name}' / '{hot.name}': {hot.TemperatureCelsio:F1} C | " + DescribeRenderer(renderer));

            // Measure it in the sensor image too, where its centre lands.
            var viewport = camera.WorldToViewportPoint(renderer.bounds.center);

            if (viewport.z > 0f && viewport.x is >= 0f and <= 1f && viewport.y is >= 0f and <= 1f)
            {
                Pending.Add(($"{distance:F1} m '{hot.name}'", new Vector2(viewport.x, viewport.y)));
            }
        }
    }

    // ── Shared ──────────────────────────────────────────────────────────────

    // The terrain's material and shader, read by reflection (UnityEngine.TerrainModule isn't referenced).
    private static string DescribeTerrain(Component? terrain)
    {
        if (!terrain) { return "Terrain: no Terrain component found"; }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
        var type = terrain!.GetType();
        var material = type.GetProperty("materialTemplate", flags)?.GetValue(terrain) as Material;
        var data = type.GetProperty("terrainData", flags)?.GetValue(terrain);
        var layers = data?.GetType().GetProperty("terrainLayers", flags)?.GetValue(data) as Array;
        var layerCount = layers?.Length ?? 0;

        return material
            ? $"Terrain '{terrain.name}': material '{material!.name}' [{material.shader.name}], {layerCount} texture layer(s)"
            : $"Terrain '{terrain.name}': no material template (Unity's built-in terrain shader), {layerCount} texture layer(s)";
    }

    // The values the heat-aware shaders read, from the renderer's property block (where HotObject
    // writes them) or else its material, and the thermal brightness range they produce.
    private static string DescribeRenderer(Renderer renderer)
    {
        var material = renderer.sharedMaterial;
        var shader = material ? material!.shader.name : "no material";

        renderer.GetPropertyBlock(Block, 0);

        if (Block.isEmpty) { renderer.GetPropertyBlock(Block); }

        Vector4? temperature = null;
        var source = "material";

        if (!Block.isEmpty && Block.HasVector(TemperatureId))
        {
            temperature = Block.GetVector(TemperatureId);
            source = "HotObject";
        }
        else if (material && material!.HasProperty(TemperatureId))
        {
            temperature = material.GetVector(TemperatureId);
        }

        var factor = !Block.isEmpty && Block.HasFloat(HeatThermalFactorId) ? Block.GetFloat(HeatThermalFactorId)
                   : material && material!.HasProperty(HeatThermalFactorId) ? material.GetFloat(HeatThermalFactorId)
                   : Shader.GetGlobalFloat(HeatThermalFactorId);

        var celsius = !Block.isEmpty && Block.HasFloat(HeatTempId) ? $", {Block.GetFloat(HeatTempId):F1} C" : "";

        if (temperature == null)
        {
            return $"'{renderer.name}' [{shader}] - no _Temperature: not heat-aware, draws its normal colour";
        }

        var t = temperature.Value;
        var floor = Mathf.Min(t.x * factor, t.y);

        return $"'{renderer.name}' [{shader}] _Temperature ({source}{celsius}) min {F(t.x)} max {F(t.y)} factor {F(t.z)}, HeatThermalFactor {F(factor)} -> thermal brightness {F(floor)}-{F(t.y)} (surface red x {F(t.z)})";
    }

    private static string F(float value) => value.ToString("F3", CultureInfo.InvariantCulture);
}
