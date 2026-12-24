using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Holosun;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Simulation;

// Runs the thermal model on one ThermalVision camera (T-7, scopes, goggles). BeforeForwardAlpha: G-buffer to degrees C.
// AfterForwardAlpha: warm objects, gain, then the grey heat image where the game's copy went, ahead of
// ThermalVision's own buffer, which still adds the palette and effects.
internal sealed class CagThermalCamera : MonoBehaviour
{
    private const CameraEvent SceneEvent = CameraEvent.BeforeForwardAlpha;
    private const CameraEvent FinishEvent = CameraEvent.AfterForwardAlpha;

    private const int PassScene = 0;
    private const int PassStats = 1;
    private const int PassAgc = 2;
    private const int PassEncode = 3;

    // Power-of-two so its last mip is the exact average of the view.
    private const int StatsWidth = 64;
    private const int StatsHeight = 32;
    private const int StatsLastMip = 6;

    // Not rendered for this long: the display range starts over instead of easing from stale values.
    // Long, because a real device keeps its gain while it is on: the optic camera only renders while
    // aiming, and starting over on every aim made the picture pump each time the sight came up.
    private const float ResetAfter = 30f;

    private static readonly int Gb0Id = Shader.PropertyToID("_WttGB0");
    private static readonly int Gb1Id = Shader.PropertyToID("_WttGB1");
    private static readonly int Gb2Id = Shader.PropertyToID("_WttGB2");
    private static readonly int ShadowId = Shader.PropertyToID("_WttShadow");
    private static readonly int ShadowOnId = Shader.PropertyToID("_WttShadowOn");
    private static readonly int ProjId = Shader.PropertyToID("_WttProj");
    private static readonly int CamToWorldId = Shader.PropertyToID("_WttCamToWorld");
    private static readonly int StatsId = Shader.PropertyToID("_WttStats");
    private static readonly int StatsLodId = Shader.PropertyToID("_WttStatsLod");
    private static readonly int AgcPrevId = Shader.PropertyToID("_WttAgcPrev");
    private static readonly int AgcId = Shader.PropertyToID("_WttAgc");
    private static readonly int AgcParamsId = Shader.PropertyToID("_WttAgcParams");
    private static readonly int AgcFixedId = Shader.PropertyToID("_WttAgcFixed");
    private static readonly int SceneColorId = Shader.PropertyToID("_WttSceneColor");
    private static readonly int[] HalvingIds =
    [
        Shader.PropertyToID("_WttSensor0"), Shader.PropertyToID("_WttSensor1"), Shader.PropertyToID("_WttSensor2"),
        Shader.PropertyToID("_WttSensor3"), Shader.PropertyToID("_WttSensor4"), Shader.PropertyToID("_WttSensor5")
    ];

    private static readonly int SceneColorOnId = Shader.PropertyToID("_WttSceneColorOn");

    private Camera? _camera;
    private CommandBuffer? _sceneBuffer;
    private CommandBuffer? _finishBuffer;
    private RenderTexture? _stats;
    private RenderTexture? _agcA;
    private RenderTexture? _agcB;
    private RenderTexture? _shadow;

    // The temperature image, degrees C. A texture of our own rather than a temporary one: a temporary
    // texture made in the BeforeForwardAlpha buffer was not there any more in the AfterForwardAlpha
    // buffer (the second buffer silently read the camera image instead).
    private RenderTexture? _heat;

    // Holosun: the real view, copied before the heat image replaces it, for the see-through parts.
    private RenderTexture? _scene;
    private bool _sceneShared;
    private bool _flip;
    private bool _shadowInUse;
    private float _lastRender = -10f;
    private bool _logged;
    private bool _goggles;    // the goggles' own sensor camera
    private bool _holosun;    // this frame, the optic camera is showing the Holosun

    // The most recent camera to render with the model, for the heat probe.
    public static CagThermalCamera? Current { get; private set; }

    public Camera? Camera => _camera;

    // Goggles and the Holosun threshold the heat, so they keep the background low in the range.
    public bool IsFused => _goggles || _holosun;

    public string Label => $"'{gameObject.name}' ({(IsFused ? "fused display range" : "imager display range")})";

    public static CagThermalCamera? For(Component thermalVision)
    {
        if (!thermalVision) { return null; }

        var existing = thermalVision.GetComponent<CagThermalCamera>();

        return existing ? existing : thermalVision.gameObject.AddComponent<CagThermalCamera>();
    }

    // After the frame, or when thermal (or the model) is off on this camera: nothing of ours runs.
    public static void ClearFor(Component thermalVision)
    {
        var self = thermalVision ? thermalVision.GetComponent<CagThermalCamera>() : null;

        if (self) { self!.Clear(); }
    }

    private void Awake()
    {
        _camera = GetComponent<Camera>();
        _goggles = GetComponent<FusionThermalZoneCamera>();
    }

    // ── Per frame ───────────────────────────────────────────────────────────

    // From ThermalVision.OnPreCull (postfix), only while thermal is on.
    public void Render(bool shadows)
    {
        var material = ThermalAssets.SceneMaterial;

        if (!material || !_camera) { return; }

        // A reflex sight: you look through glass with the thermal laid over it.
        _holosun = TryGetComponent<HolosunThermalOptic>(out _);

        ThermalWorld.Refresh();
        EnsureBuffers();
        EnsureTextures();

        var now = Time.unscaledTime;
        var reset = now - _lastRender > ResetAfter;
        var dt = reset ? 0f : now - _lastRender;
        _lastRender = now;
        Current = this;

        _shadowInUse = shadows && SunShadowCopy.Begin(_shadow!);

        FillScene(material!);
        FillFinish(material!, reset, dt);

        if (!_logged)
        {
            _logged = true;
            CagLog.Info($"[WTT-CAG] Thermal model running on {Label}: {_camera!.pixelWidth}x{_camera.pixelHeight}, {_camera.actualRenderingPath}, sun shadows {(_shadowInUse ? "on" : "off")}.");
        }
    }

    // From ThermalVision.OnPostRender (postfix). Our buffers only hold anything between the two, so
    // a camera whose thermal is switched off mid-way never runs a stale frame.
    public void Clear()
    {
        if (_sceneShared)
        {
            Shader.SetGlobalFloat(SceneColorOnId, 0f);
            _sceneShared = false;
        }

        _sceneBuffer?.Clear();
        _finishBuffer?.Clear();

        if (_shadowInUse)
        {
            SunShadowCopy.End();
            _shadowInUse = false;
        }
    }

    private void FillScene(Material material)
    {
        var buffer = _sceneBuffer!;
        buffer.Clear();

        buffer.SetGlobalTexture(Gb0Id, BuiltinRenderTextureType.GBuffer0);
        buffer.SetGlobalTexture(Gb1Id, BuiltinRenderTextureType.GBuffer1);
        buffer.SetGlobalTexture(Gb2Id, BuiltinRenderTextureType.GBuffer2);

        var projection = _camera!.projectionMatrix;
        buffer.SetGlobalVector(ProjId, new Vector4(projection.m00, projection.m11, projection.m02, projection.m12));
        buffer.SetGlobalMatrix(CamToWorldId, _camera.cameraToWorldMatrix);

        buffer.SetGlobalFloat(ShadowOnId, _shadowInUse ? 1f : 0f);
        buffer.SetGlobalTexture(ShadowId, _shadowInUse ? _shadow! : Texture2D.whiteTexture);

        buffer.Blit(Texture2D.blackTexture, _heat!, material, PassScene);
        buffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    private void FillFinish(Material material, bool reset, float dt)
    {
        var buffer = _finishBuffer!;
        buffer.Clear();

        // Warm objects into the temperature image.
        var heatMaterial = ThermalAssets.HeatLayerMaterial;

        if (heatMaterial)
        {
            buffer.SetRenderTarget(_heat!);
            ThermalHeatLayer.Draw(buffer, _camera!, heatMaterial!, _heat!, _heat!.width, _heat.height, _goggles);
        }

        // The view's temperature spread, then the display range eased towards it.
        buffer.Blit(_heat!, _stats!, material, PassStats);
        buffer.GenerateMips(_stats!);

        var previous = _flip ? _agcB! : _agcA!;
        var next = _flip ? _agcA! : _agcB!;
        _flip = !_flip;

        var holosun = _holosun;
        // Black Hot on the goggles is a picture of the whole scene, not hot things over a dark ground: it
        // gets the imager's range, with the background held off the end of it so it keeps its detail.
        var picture = _goggles && ThermalDeviceProfiles.Active is { } device && FusionThermalState.CurrentMode(device).BrightBackground;
        var fused = IsFused && !picture && !(_holosun && HolosunThermalOptic.RenderMode == HolosunThermalOptic.FullRenderMode);
        var below = fused ? ThermalWorld.FusedSigmaBelow.Value : ThermalWorld.ImagerSigmaBelow.Value;
        var above = fused ? ThermalWorld.FusedSigmaAbove.Value : ThermalWorld.ImagerSigmaAbove.Value;
        var span = fused ? ThermalWorld.FusedMinSpan.Value : ThermalWorld.ImagerMinSpan.Value;
        var seconds = fused ? ThermalWorld.FusedGainSeconds.Value : ThermalWorld.GainSeconds.Value;
        var blend = reset ? 1f : 1f - Mathf.Exp(-dt / Mathf.Max(seconds, 0.05f));
        var air = ThermalWorld.AirC;

        buffer.SetGlobalTexture(StatsId, _stats!);
        buffer.SetGlobalFloat(StatsLodId, StatsLastMip);
        buffer.SetGlobalTexture(AgcPrevId, previous);
        buffer.SetGlobalVector(AgcParamsId, new Vector4(below, above, Mathf.Max(span, 1f), blend));
        // Highlight and outline read against the air temperature, so what counts as hot never shifts with the view. The full
        // picture needs auto gain: most of a scene is within a few degrees and a fixed span turned it one flat shade.
        var fullPicture = holosun && HolosunThermalOptic.RenderMode == HolosunThermalOptic.FullRenderMode;

        if (holosun && !fullPicture && ThermalWorld.HolosunFixedRange.Value)
        {
            buffer.SetGlobalVector(AgcFixedId, new Vector4(1f, air - 2.8f, air + 22.2f, 0f));
            buffer.SetGlobalVector(AgcParamsId, new Vector4(below, above, Mathf.Max(span, 1f), 1f));
        }
        else
        {
            buffer.SetGlobalVector(AgcFixedId, ThermalWorld.FixedRange.Value ? new Vector4(1f, air - 5f, air + 25f, 0f) : new Vector4(0f, 0f, 0f, picture || fullPicture ? 0.25f : 0f));
        }

        buffer.Blit(_stats!, next, material, PassAgc);

        if (holosun)
        {
            EnsureSceneTexture();
            buffer.Blit(BuiltinRenderTextureType.CameraTarget, _scene!);
            buffer.SetGlobalTexture(SceneColorId, _scene!);
            buffer.SetGlobalFloat(SceneColorOnId, 1f);
            _sceneShared = true;
        }

        // Grey heat image where the game's thermal pass reads it.
        buffer.SetGlobalTexture(AgcId, next);

        // The DRS-TH's sensor is 256 x 192; digital zoom spreads fewer of its pixels over the same screen. The
        // picture is square and the window shows the middle 4:3 of it. Halved step by step, so every pixel of
        // the scene counts.
        var columns = holosun ? Mathf.RoundToInt(ThermalWorld.HolosunSensorColumns.Value / HolosunThermalOptic.Zoom) : 0;

        if (columns > 0 && columns < _heat!.width)
        {
            RenderTargetIdentifier from = _heat;
            var step = 0;

            for (var size = _heat.width / 2; step < HalvingIds.Length - 1 && size >= columns * 2; size /= 2, step++)
            {
                buffer.GetTemporaryRT(HalvingIds[step], size, size, 0, FilterMode.Bilinear, RenderTextureFormat.RHalf);
                buffer.Blit(from, HalvingIds[step]);
                from = HalvingIds[step];
            }

            buffer.GetTemporaryRT(HalvingIds[step], columns, columns, 0, FilterMode.Bilinear, RenderTextureFormat.RHalf);
            buffer.Blit(from, HalvingIds[step]);
            buffer.Blit(HalvingIds[step], BuiltinRenderTextureType.CameraTarget, material, PassEncode);

            for (var i = 0; i <= step; i++) { buffer.ReleaseTemporaryRT(HalvingIds[i]); }
        }
        else
        {
            buffer.Blit(_heat!, BuiltinRenderTextureType.CameraTarget, material, PassEncode);
        }

        // Lit everywhere until the sun light copies a new mask in.
        if (_shadowInUse)
        {
            buffer.SetRenderTarget(_shadow!);
            buffer.ClearRenderTarget(false, true, Color.white);
        }

        if (_probe != null)
        {
            var job = new ProbeJob(_probe, Label, _stats!.width, _stats.height);
            _probe = null;

            buffer.RequestAsyncReadback(_stats!, 0, job.OnStats);
            buffer.RequestAsyncReadback(next, 0, job.OnRange);
        }

        buffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    // ── Setup ───────────────────────────────────────────────────────────────

    private void EnsureBuffers()
    {
        if (_sceneBuffer != null) { return; }

        _sceneBuffer = new CommandBuffer { name = "CAG thermal scene" };
        _finishBuffer = new CommandBuffer { name = "CAG thermal finish" };

        _camera!.AddCommandBuffer(SceneEvent, _sceneBuffer);

        // First on its event: ahead of the goggles' auto gain sample and ThermalVision's buffer.
        var existing = _camera.GetCommandBuffers(FinishEvent);

        _camera.RemoveCommandBuffers(FinishEvent);
        _camera.AddCommandBuffer(FinishEvent, _finishBuffer);

        foreach (var other in existing) { _camera.AddCommandBuffer(FinishEvent, other); }

        CagLog.Info($"[WTT-CAG] Thermal model attached to '{name}', ahead of {existing.Length} buffer(s) on {FinishEvent}.");
    }

    private void EnsureTextures()
    {
        if (!_stats)
        {
            _stats = new RenderTexture(StatsWidth, StatsHeight, 0, RenderTextureFormat.ARGBFloat)
            {
                name = "CAG_ThermalStats",
                useMipMap = true,
                autoGenerateMips = false,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _stats.Create();
        }

        if (!_agcA) { _agcA = NewRangeTexture("CAG_ThermalRangeA"); }
        if (!_agcB) { _agcB = NewRangeTexture("CAG_ThermalRangeB"); }

        var width = Mathf.Max(_camera!.pixelWidth, 1);
        var height = Mathf.Max(_camera.pixelHeight, 1);

        if (!_heat || _heat!.width != width || _heat.height != height)
        {
            ReleaseTexture(ref _heat);

            _heat = new RenderTexture(width, height, 0, RenderTextureFormat.RHalf)
            {
                name = "CAG_ThermalHeat",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _heat.Create();
        }

        if (_shadow && _shadow!.width == width && _shadow.height == height) { return; }

        ReleaseTexture(ref _shadow);

        var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;

        _shadow = new RenderTexture(width, height, 0, format)
        {
            name = "CAG_ThermalSunShadow",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        _shadow.Create();

        var active = RenderTexture.active;
        RenderTexture.active = _shadow;
        GL.Clear(false, true, Color.white);
        RenderTexture.active = active;
    }

    private void EnsureSceneTexture()
    {
        var width = Mathf.Max(_camera!.pixelWidth, 1);
        var height = Mathf.Max(_camera.pixelHeight, 1);

        if (_scene && _scene!.width == width && _scene.height == height) { return; }

        ReleaseTexture(ref _scene);

        _scene = new RenderTexture(width, height, 0, _camera.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default)
        {
            name = "CAG_ThermalSceneCopy",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        _scene.Create();
    }

    private static RenderTexture NewRangeTexture(string textureName)
    {
        var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGFloat) ? RenderTextureFormat.RGFloat : RenderTextureFormat.ARGBFloat;

        var texture = new RenderTexture(1, 1, 0, format)
        {
            name = textureName,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.Create();

        return texture;
    }

    private static void ReleaseTexture(ref RenderTexture? texture)
    {
        if (!texture) { return; }

        texture!.Release();
        Destroy(texture);
        texture = null;
    }

    private void OnDestroy()
    {
        Clear();

        if (_camera)
        {
            if (_sceneBuffer != null) { _camera!.RemoveCommandBuffer(SceneEvent, _sceneBuffer); }
            if (_finishBuffer != null) { _camera!.RemoveCommandBuffer(FinishEvent, _finishBuffer); }
        }

        _sceneBuffer?.Release();
        _finishBuffer?.Release();
        _sceneBuffer = null;
        _finishBuffer = null;

        ReleaseTexture(ref _stats);
        ReleaseTexture(ref _agcA);
        ReleaseTexture(ref _agcB);
        ReleaseTexture(ref _shadow);
        ReleaseTexture(ref _heat);
        ReleaseTexture(ref _scene);

        if (Current == this) { Current = null; }
    }

    // ── Heat probe ──────────────────────────────────────────────────────────

    private Action<string>? _probe;

    // The next frame reads back what this camera measured and reports it.
    public void RequestProbe(Action<string> report) => _probe = report;

    private sealed class ProbeJob(Action<string> report, string label, int width, int height)
    {
        private Vector4[]? _stats;
        private Vector2? _range;
        private bool _failed;

        public void OnStats(AsyncGPUReadbackRequest request)
        {
            if (request.hasError) { _failed = true; }
            else { _stats = request.GetData<Vector4>().ToArray(); }

            TryReport();
        }

        public void OnRange(AsyncGPUReadbackRequest request)
        {
            if (request.hasError) { _failed = true; }
            else if (request.layerDataSize >= 16) { var v = request.GetData<Vector4>()[0]; _range = new Vector2(v.x, v.y); }
            else { _range = request.GetData<Vector2>()[0]; }

            TryReport();
        }

        private void TryReport()
        {
            if (_failed)
            {
                _failed = false;
                report($"[WTT-CAG] Heat probe: the thermal model on {label} could not be read back.");
                return;
            }

            if (_stats == null || _range == null) { return; }

            var c = CultureInfo.InvariantCulture;
            var ground = new List<float>();
            var sky = new List<float>();

            foreach (var s in _stats)
            {
                if (s.z <= 1e-6f) { continue; }

                (s.z > 0.5f ? ground : sky).Add(s.x / s.z);
            }

            ground.Sort();

            float At(float p) => ground.Count == 0 ? float.NaN : ground[Mathf.Clamp((int)((ground.Count - 1) * p), 0, ground.Count - 1)];

            // The four texels round the centre of the image: the crosshair.
            var centre = new List<float>();
            for (var y = height / 2 - 1; y <= height / 2; y++)
            {
                for (var x = width / 2 - 1; x <= width / 2; x++)
                {
                    var s = _stats[y * width + x];
                    if (s.z > 1e-6f) { centre.Add(s.x / s.z); }
                }
            }

            var text = new StringBuilder();
            text.AppendLine($"[WTT-CAG] Heat probe - thermal model on {label}:");
            text.AppendLine("  " + ThermalWorld.Describe());
            text.AppendLine(string.Format(c, "  display range {0:F1} to {1:F1} C (black/cold end to white/hot end)", _range.Value.x, _range.Value.y));
            text.AppendLine(string.Format(c, "  view ({0} samples): 2% {1:F1} | 25% {2:F1} | 50% {3:F1} | 75% {4:F1} | 98% {5:F1} | max {6:F1} C; sky {7}",
                ground.Count, At(0.02f), At(0.25f), At(0.5f), At(0.75f), At(0.98f), At(1f),
                sky.Count > 0 ? string.Format(c, "{0:F1} C over {1} samples", sky.Average(), sky.Count) : "none"));
            text.Append(centre.Count > 0
                ? string.Format(c, "  crosshair: {0:F1} C (min {1:F1}, max {2:F1})", centre.Average(), centre.Min(), centre.Max())
                : "  crosshair: no sample");

            report(text.ToString());
        }
    }

    // ── Sun shadow mask ─────────────────────────────────────────────────────

    // The sun light's screen-space shadow mask is copied while the thermal camera renders (the
    // command buffer is only filled between that camera's OnPreCull and OnPostRender, so every other
    // camera runs it empty). Without a shadowed sun the copy never happens and the mask stays white.
    private static class SunShadowCopy
    {
        private static Light? _light;
        private static CommandBuffer? _buffer;
        private static bool _warned;

        public static bool Begin(RenderTexture target)
        {
            var light = FindSun();

            if (!light || light!.shadows == LightShadows.None)
            {
                if (!_warned)
                {
                    _warned = true;
                    CagLog.Info("[WTT-CAG] Thermal model: no shadowed sun light found - thermal sun shadows are off.");
                }

                return false;
            }

            if (light != _light)
            {
                Detach();

                _buffer ??= new CommandBuffer { name = "CAG thermal sun shadow" };
                _light = light;
                _light.AddCommandBuffer(LightEvent.AfterScreenspaceMask, _buffer);

                CagLog.Info($"[WTT-CAG] Thermal model: copying the shadow mask of '{light.name}'.");
            }

            _buffer!.Clear();
            _buffer.Blit(BuiltinRenderTextureType.CurrentActive, target);

            return true;
        }

        public static void End() => _buffer?.Clear();

        private static void Detach()
        {
            if (_light && _buffer != null) { _light!.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, _buffer); }

            _light = null;
        }

        private static Light? FindSun()
        {
            var sun = RenderSettings.sun;

            if (sun && sun.type == LightType.Directional) { return sun; }

            var sky = ThermalWorld.Sky;

            return sky != null ? sky.LightObject : null;
        }
    }
}
