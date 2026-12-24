using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Patches.ThermalVisionPatches;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Second camera rendering the scene as thermal into a texture that FusionNVG composites into the zones.
public class FusionThermalZoneCamera : MonoBehaviour
{
    private const string ThermalRtGlobalName = "_ThermalZoneRT";

    public const string CameraObjectName = "WTT_CAG_FusionThermalZoneCamera";

    private const float DepthOffset = -10f;

    private Camera? _hostCamera;
    private Camera? _thermalCamera;

    private ThermalVision? _hostThermal;
    private ThermalVision? _thermalVision;

    // The goggle sensor material: FusionSensor when the bundle has it, otherwise a ThermalTraceOverlay
    // instance as before. Never shared with the Holosun's material.
    private Material? _sensorMaterial;
    private bool _usesSensorShader;

    private RenderTexture? _thermalRt;
    private int _rtWidth, _rtHeight;
    private bool _lastCullEnabled;
    private string? _lastExcludeLayers;
    private bool _cullingApplied;

    // With HoldZoomWhenAiming on: the widest host FOV seen (hip-fire), so aiming does not magnify the thermal.
    private float _referenceHostFov = float.NaN;

    // The thermal camera only renders at the sensor's refresh rate; between renders the texture keeps its last frame.
    private bool _wanted;
    private float _nextRenderTime;
    private float _savedLodBias;

    private static readonly int ZoneSensorFxID = Shader.PropertyToID("_ZoneSensorFx");
    private static readonly int ZoneNoiseTexID = Shader.PropertyToID("_ZoneNoiseTex");
    private static readonly int ZoneNoiseIntensityID = Shader.PropertyToID("_ZoneNoiseIntensity");
    private static readonly int ZoneDepthFadeID = Shader.PropertyToID("_ZoneDepthFade");

    // ── Automatic gain control ──────────────────────────────────────────────
    // A real thermal imager stretches the scene's own temperature range across its display.
    //
    // WHAT is metered: the scalar heat the display pass consumes - the thermal model's grey heat image
    // (or, with Thermal Simulation off, the game's GBuffer copy) - before AGC, palette, contours and
    // the temporal effects.
    //
    // WHEN: the heat image is in the camera target at the start of AfterForwardAlpha (the thermal
    // model's buffer goes first on that event), then ThermalVision's own buffer overwrites it with the
    // displayed image. The sample buffer therefore sits AHEAD of ThermalVision's buffer on
    // AfterForwardAlpha and behind the model's. Sampling after ThermalVision metered the display
    // output and fed AGC back into itself.
    //
    // HOW OFTEN: only while Auto Gain is on, at most AgcUpdateInterval apart, one readback in flight.
    // Bounds start neutral (0..1, identical to AGC off) and ramp; empty or stale samples keep the last
    // bounds; a profile change or re-entry reseeds.
    private const int AgcWidth = 128;
    private const float AgcLowPercentile = 0.02f;
    private const float AgcEmptyLevel = 1e-3f;       // sky and clear colour: no heat data, not "cold"
    private const float AgcMinLiveShare = 0.05f;     // fewer real samples than this: keep the last range
    private const float AgcHighPercentile = 0.995f;   // a tiny hot spot can't set the scale on its own
    private const float AgcMinSpan = 0.12f;           // a flat scene isn't stretched into pure noise
    private const float AgcTimeConstant = 0.5f;       // seconds; real AGC settles over about a second
    private const float AgcMaxStep = 0.25f;           // longest elapsed time one update may integrate
    private const float AgcDeadband = 0.004f;         // ignore sub-visible wobble
    private const float AgcUpdateInterval = 1f / 15f;
    private const float AgcInFlightTimeout = 1f;      // a lost readback never blocks sampling for good
    private const CameraEvent AgcCameraEvent = CameraEvent.AfterForwardAlpha;

    private static readonly int AgcOnID = Shader.PropertyToID("_AgcOn");
    private static readonly int AgcLowID = Shader.PropertyToID("_AgcLow");
    private static readonly int AgcHighID = Shader.PropertyToID("_AgcHigh");

    private Material? _agcMaterial;
    private int _agcPass = -1;
    private RenderTexture? _agcRt;
    private CommandBuffer? _agcBuffer;
    private Action<AsyncGPUReadbackRequest>? _agcCallback;
    private float[]? _agcScratch;
    private float _agcLow;
    private float _agcHigh = 1f;
    private float _agcLastTime = -1f;
    private float _agcNextSample;
    private float _agcNextLog;
    private bool _agcInFlight;
    private float _agcRequestTime;
    private int _agcGeneration;
    private int _agcPendingGeneration;
    private bool _agcWarnedEmpty;
    private ThermalDeviceProfile? _agcProfile;

    // Lower-detail models for the thermal render, which is far smaller than the screen. Kept at or
    // above half so character silhouettes, which drive the outlines, keep their shape.
    private const float MinLodBiasFactor = 0.5f;
    private bool _loggedViewportReset;

    private static readonly int ThermalVisionOnID = Shader.PropertyToID("_ThermalVisionOn");
    private static readonly int ThermalRtID = Shader.PropertyToID(ThermalRtGlobalName);

    private static ThermalDeviceProfile? DeviceProfile => ThermalDeviceProfiles.Active;

    // The thermal model already stretches the view to its display range (ThermalScene AGC, never
    // narrower than Fused Minimum Span). A second stretch here undid that minimum: a flat scene blew up
    // into noise. So the goggle's own auto gain only runs on the game's thermal.
    private static bool OwnAutoGain => !ThermalWorld.Active && (DeviceProfile?.AutoGain.Value ?? false);

    private static float LogicalFov => Mathf.Clamp(DeviceProfile?.Fov.Value ?? 40f, 5f, 90f);

    // What the camera renders: the widest of FOV, Capture FOV and what an ECOTI's circle needs.
    private static float CaptureFov => Mathf.Clamp(Mathf.Max(DeviceProfile?.CaptureFov.Value ?? 0f, LogicalFov, EcotiProjection.NeededFov), 5f, 90f);

    private static int ZoneResolution => DeviceProfile?.Resolution.Value ?? 640;
    private static bool ZoneCullingEnabled => DeviceProfile?.CullLayers.Value ?? false;
    private static string ZoneExcludeLayers => DeviceProfile?.ExcludeLayers.Value ?? "";

    public static FusionThermalZoneCamera? Instance { get; private set; }

    // True when the zone renders with FusionSensor, so its alpha carries heat/coverage.
    public static bool UsesSensorShader => Instance && Instance!._usesSensorShader;

    // True when the zone's ThermalVision feeds the game's BlackHot palette to the sensor as _RampTex.
    public static bool GameRampReady => Instance && Instance!._gameRampReady;
    private bool _gameRampReady;

    // Debug builds log the numbers behind ZoneUVScale whenever they change.
    public static string ScaleReport
    {
        get
        {
            var self = Instance;

            if (!self || !self!._thermalCamera || !self._hostCamera) { return "no zone camera"; }

            return $"host FOV {self._hostCamera!.fieldOfView:F1} (held {self._referenceHostFov:F1}), zone FOV {LogicalFov:F1} captured at {self._thermalCamera!.fieldOfView:F1}, scale {ZoneUVScale:F3}";
        }
    }

    // Screen-to-sensor UV scale for the main zone, using the held hip-fire FOV when Hold Zoom is on.
    public static float ZoneUVScale
    {
        get
        {
            var self = Instance;

            if (!self || !self!._thermalCamera || !self._hostCamera) { return 1f; }

            var hostFov = float.IsNaN(self._referenceHostFov) ? self._hostCamera!.fieldOfView : self._referenceHostFov;

            return TanRatio(hostFov, self._thermalCamera!.fieldOfView);
        }
    }

    // Screen-to-sensor UV scale that keeps the sensor image on the world at the CURRENT view.
    public static float RegisteredUVScale
    {
        get
        {
            var self = Instance;

            if (!self || !self!._thermalCamera || !self._hostCamera) { return 1f; }

            return TanRatio(self._hostCamera!.fieldOfView, self._thermalCamera!.fieldOfView);
        }
    }

    // Extra zoom that puts the main zone back on its logical FOV when the capture is wider:
    // tan(fov/2) / tan(capture/2). Exactly 1 when Capture FOV is unused.
    public static float LogicalCropZoom
    {
        get
        {
            var self = Instance;

            if (!self || !self!._thermalCamera) { return 1f; }

            var captured = self._thermalCamera!.fieldOfView;
            var logical = LogicalFov;

            return Mathf.Approximately(captured, logical) ? 1f : TanRatio(logical, captured);
        }
    }

    private static float TanRatio(float numeratorFov, float denominatorFov)
    {
        var denominator = Mathf.Tan(denominatorFov * 0.5f * Mathf.Deg2Rad);

        return denominator < 1e-4f ? 1f : Mathf.Tan(numeratorFov * 0.5f * Mathf.Deg2Rad) / denominator;
    }

    public static FusionThermalZoneCamera? Create(Camera hostCamera)
    {
        if (!hostCamera)
        {
            Plugin.logger!.LogError("[WTT-CAG] Host camera is null.");
            return null;
        }

        var hostThermal = hostCamera.GetComponent<ThermalVision>();

        if (!hostThermal)
        {
            Plugin.logger!.LogError($"[WTT-CAG] {hostCamera.name} has no ThermalVision to copy settings from. Unable to build thermal camera.");
            return null;
        }

        var go = new GameObject(CameraObjectName);

        // Inactive until built: ThermalVision.Awake throws if its serialized fields are not set yet.
        go.SetActive(false);
        go.transform.SetParent(hostCamera.transform, false);

        var self = go.AddComponent<FusionThermalZoneCamera>();
        self._hostCamera = hostCamera;
        self._hostThermal = hostThermal;
        self.Build();

        return self;
    }

    private void Build()
    {
        _thermalCamera = gameObject.AddComponent<Camera>();
        _thermalCamera.CopyFrom(_hostCamera);

        _thermalCamera.RemoveAllCommandBuffers();
        _thermalCamera.depth = _hostCamera!.depth + DepthOffset;
        _thermalCamera.clearFlags = CameraClearFlags.SolidColor;
        _thermalCamera.backgroundColor = Color.black;
        _thermalCamera.fieldOfView = CaptureFov;
        _thermalCamera.allowHDR = false;
        _thermalCamera.allowMSAA = false;

        _thermalCamera.allowDynamicResolution = false;

        // SSAAImpl shrinks the FPS camera's rect while upscaling, and CopyFrom copies it.
        ResetViewport();

        ApplyCullingMask();
        AllocateRenderTexture();

        if (ThermalConfigSection.Diag(ThermalConfigSection.DiagSkipThermalCameraExtras))
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Diagnostics: thermal camera built without VolumetricLightRenderer and ChromaticAberration.");
        }
        else
        {
            // ThermalVision dereferences both of these without null checks.
            if (!gameObject.GetComponent<ChromaticAberration>())
            {
                gameObject.AddComponent<ChromaticAberration>();
            }

            if (!gameObject.GetComponent<VolumetricLightRenderer>())
            {
                gameObject.AddComponent<VolumetricLightRenderer>();
            }
        }

        _thermalVision = gameObject.AddComponent<ThermalVision>();

        _thermalVision.BlackFlashGoingToOn = _hostThermal!.BlackFlashGoingToOn;
        _thermalVision.BlackFlashGoingToOff = _hostThermal.BlackFlashGoingToOff;

        CloneUtility("ThermalVisionUtilities");
        UseGameBlackHotRamp();
        CloneUtility("StuckFpsUtilities");
        CloneUtility("MotionBlurUtilities");
        CloneUtility("GlitchUtilities");
        CloneUtility("PixelationUtilities");

        // No mask here; the host masks the final image. Never call StartSwitch on this instance.
        _thermalVision.TextureMask = null;

        _thermalVision.SwitchComponentsOn = [];
        _thermalVision.SwitchComponentsOff = [];

        ApplySensorEffects();
        LogUtilityValues();

        Instance = this;

        // ThermalVision.Awake -> Init adds its command buffers here.
        gameObject.SetActive(true);

        RegisterSensorMaterial();
        BuildAutoGain();

        _thermalVision.On = true;

        CagLog.Info($"[WTT-CAG] Built zone on {_hostCamera.name} | dimensions: {_rtWidth}x{_rtHeight} | fov: {_thermalCamera.fieldOfView} | depth: {_thermalCamera.depth} (host: {_hostCamera.depth}) | sensor: {(_usesSensorShader ? "FusionSensor" : "trace (legacy)")}");
    }

    private void RegisterSensorMaterial()
    {
        var source = ThermalAssets.SensorMaterial ? ThermalAssets.SensorMaterial : ThermalAssets.TraceMaterial;

        if (!source)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] No sensor or trace material - the thermal zone will use the stock thermal look.");
            return;
        }

        _usesSensorShader = source == ThermalAssets.SensorMaterial;
        _sensorMaterial = new Material(source) { name = $"{source!.name}_{name}_Instance" };

        SetMaterialPropertiesPatch.Register(_thermalVision!, _sensorMaterial, EThermalDeviceType.FUSION_THERMAL_ZONE);
    }

    private void BuildAutoGain()
    {
        if (!_sensorMaterial) { return; }

        // FusionSensor's pass 3 is validated at load; the legacy trace shader also has its sample at 3.
        _agcPass = _usesSensorShader ? ThermalAssets.SensorAgcPass : (_sensorMaterial!.passCount > 3 ? 3 : -1);

        if (_agcPass < 0)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] The sensor shader in the bundle has no auto gain pass - rebuild the shader bundle. Auto Gain is off until then.");
            return;
        }

        if (!SystemInfo.supportsAsyncGPUReadback)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] This GPU can't read textures back asynchronously. Auto Gain is off.");
            return;
        }

        _agcMaterial = new Material(_sensorMaterial) { name = $"{_sensorMaterial!.name}_AutoGain" };
        AllocateAutoGainTexture();

        _agcCallback = OnAutoGainReadback;
        _agcBuffer = new CommandBuffer { name = "CAG thermal auto gain" };

        // Put the sample ahead of ThermalVision's own buffer on the same event. ThermalVision adds its
        // buffer once, in Init, and refills that same object every frame, so this order holds.
        var existing = _thermalCamera!.GetCommandBuffers(AgcCameraEvent);

        _thermalCamera.RemoveCommandBuffers(AgcCameraEvent);
        _thermalCamera.AddCommandBuffer(AgcCameraEvent, _agcBuffer);

        foreach (var buffer in existing)
        {
            _thermalCamera.AddCommandBuffer(AgcCameraEvent, buffer);
        }

        ReseedAutoGain();

        CagLog.Info($"[WTT-CAG] Auto gain sampling at {_agcRt!.width}x{_agcRt.height}, pass {_agcPass}, ahead of {existing.Length} ThermalVision buffer(s).");
    }

    private void AllocateAutoGainTexture()
    {
        var height = Mathf.Max(8, Mathf.RoundToInt(AgcWidth / Mathf.Max(0.1f, _hostCamera!.aspect)));

        if (_agcRt && _agcRt!.width == AgcWidth && _agcRt.height == height) { return; }

        ReleaseAutoGainTexture();

        _agcRt = new RenderTexture(AgcWidth, height, 0, RenderTextureFormat.RFloat)
        {
            name = "CAG_ThermalAutoGainRT",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            useMipMap = false,
            autoGenerateMips = false
        };
        _agcRt.Create();

        // A readback already issued against the old texture is discarded.
        _agcGeneration++;
    }

    private void ReleaseAutoGainTexture()
    {
        if (!_agcRt) { return; }

        _agcRt!.Release();
        Destroy(_agcRt);
        _agcRt = null;
    }

    // Neutral bounds (identical to AGC off), then ramp towards the scene.
    private void ReseedAutoGain()
    {
        _agcLow = 0f;
        _agcHigh = 1f;
        _agcLastTime = -1f;
        _agcNextSample = 0f;
        _agcProfile = DeviceProfile;
        _agcGeneration++;
    }

    // Called from OnPreCull, i.e. only on frames the sensor actually renders.
    private void PrepareAutoGainSample()
    {
        if (_agcBuffer == null) { return; }

        _agcBuffer.Clear();

        var profile = DeviceProfile;

        // Also sampled for Show Raw Heat, which logs the scene's heat spread for tuning.
        if (profile == null || !(OwnAutoGain || ThermalConfigSection.DebugShowRawHeat.Value || _probeRequested) || !_agcRt || !_agcMaterial) { return; }

        var now = Time.unscaledTime;

        if (_agcInFlight)
        {
            if (now - _agcRequestTime < AgcInFlightTimeout) { return; }

            _agcInFlight = false;
        }

        if (now < _agcNextSample) { return; }

        _agcNextSample = now + AgcUpdateInterval;
        _agcInFlight = true;
        _agcRequestTime = now;
        _agcPendingGeneration = _agcGeneration;

        _agcBuffer.Blit(BuiltinRenderTextureType.CameraTarget, _agcRt!, _agcMaterial, _agcPass);
        _agcBuffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        _agcBuffer.RequestAsyncReadback(_agcRt!, _agcCallback!);
    }

    private void OnAutoGainReadback(AsyncGPUReadbackRequest request)
    {
        if (this == null) { return; }

        // One request in flight: whatever came back, it was that one.
        _agcInFlight = false;

        // Issued before a reseed, a texture change or a release: its data no longer applies.
        if (_agcPendingGeneration != _agcGeneration || request.hasError) { return; }

        var data = request.GetData<float>();
        var count = data.Length;

        if (count == 0) { return; }

        if (_agcScratch == null || _agcScratch.Length != count) { _agcScratch = new float[count]; }

        data.CopyTo(_agcScratch);

        // The heat probe wants the sample in screen order, so hand it a copy before sorting.
        if (_probeRequested)
        {
            _probeRequested = false;

            if (_probeCopy == null || _probeCopy.Length != count) { _probeCopy = new float[count]; }

            Array.Copy(_agcScratch, _probeCopy, count);
            ThermalHeatProbe.OnSample(_probeCopy, _agcRt!.width, _agcRt.height);
        }

        Array.Sort(_agcScratch);

        // Sky and the camera's clear colour read as zero heat. Counting them pinned the low end at 0,
        // so ordinary ground sat in the top of the range and White/Black Hot washed out. The range is
        // taken over pixels that actually carry heat.
        var first = 0;

        while (first < count && !(_agcScratch[first] > AgcEmptyLevel)) { first++; }

        var live = count - first;

        if (live < count * AgcMinLiveShare)
        {
            return;  // almost all sky or blank: keep the last range
        }

        var low = _agcScratch[first + (int)((live - 1) * AgcLowPercentile)];
        var high = _agcScratch[first + (int)((live - 1) * AgcHighPercentile)];

        // Broken sample: keep the last bounds rather than snapping.
        if (float.IsNaN(low) || float.IsNaN(high) || float.IsInfinity(high) || high < 1e-4f)
        {
            if (!_agcWarnedEmpty)
            {
                _agcWarnedEmpty = true;
                CagLog.Info("[WTT-CAG] Auto gain sample came back empty - keeping the last range.");
            }

            return;
        }

        var now = Time.unscaledTime;

        if (now >= _agcNextLog)
        {
            _agcNextLog = now + 5f;

            float At(float p) => _agcScratch[first + (int)((live - 1) * p)];

            CagLog.Info($"[WTT-CAG] Scene heat over {live * 100 / count}% of the view: 2% {At(0.02f):F3} | 50% {At(0.5f):F3} | 90% {At(0.9f):F3} | 99% {At(0.99f):F3} | max {_agcScratch[count - 1]:F3}. Auto gain range {_agcLow:F3}-{_agcHigh:F3}.");
        }

        if (!OwnAutoGain) { return; }

        high = Mathf.Max(high, low + AgcMinSpan);

        var elapsed = _agcLastTime < 0f ? AgcUpdateInterval : Mathf.Min(now - _agcLastTime, AgcMaxStep);
        var k = 1f - Mathf.Exp(-elapsed / AgcTimeConstant);

        if (Mathf.Abs(low - _agcLow) > AgcDeadband) { _agcLow += (low - _agcLow) * k; }
        if (Mathf.Abs(high - _agcHigh) > AgcDeadband) { _agcHigh += (high - _agcHigh) * k; }

        _agcLastTime = now;
    }

    private void ReleaseAutoGain()
    {
        if (_agcBuffer != null)
        {
            if (_thermalCamera) { _thermalCamera!.RemoveCommandBuffer(AgcCameraEvent, _agcBuffer); }

            _agcBuffer.Release();
            _agcBuffer = null;
        }

        ReleaseAutoGainTexture();

        if (_agcMaterial)
        {
            Destroy(_agcMaterial);
            _agcMaterial = null;
        }

        _agcGeneration++;
        _agcInFlight = false;
    }

    private void ResetViewport()
    {
        _thermalCamera!.rect = new Rect(0f, 0f, 1f, 1f);
        _thermalCamera.ResetProjectionMatrix();
    }

    private static bool IsFullViewport(Rect rect)
    {
        return Mathf.Abs(rect.x) < 0.0001f && Mathf.Abs(rect.y) < 0.0001f && Mathf.Abs(rect.width - 1f) < 0.0001f && Mathf.Abs(rect.height - 1f) < 0.0001f;
    }

    // Debug builds log the sensor-effect values copied from the FPS camera's ThermalVision, since the
    // camera prefab that holds them is not available to read directly.
    private void LogUtilityValues()
    {
        if (!BuildFlags.DebugBuild) { return; }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        foreach (var fieldName in new[] { "StuckFpsUtilities", "MotionBlurUtilities", "GlitchUtilities", "PixelationUtilities" })
        {
            var utilities = typeof(ThermalVision).GetField(fieldName, flags)?.GetValue(_thermalVision);

            if (utilities == null)
            {
                CagLog.Info($"[WTT-CAG] {fieldName}: none");
                continue;
            }

            var values = new List<string>();

            foreach (var field in utilities.GetType().GetFields(flags))
            {
                var value = field.GetValue(utilities);

                if (value is int or float or bool or Enum) { values.Add($"{field.Name}={value}"); }
            }

            CagLog.Info($"[WTT-CAG] {fieldName}: {string.Join(", ", values)}");
        }
    }

    // ThermalVisionUtilities is a plain class, so CloneUtility shares the FPS camera's instance. Give the
    // zone its own copy (same palettes and coefficients) and pin it to BlackHot: the T-7's palette, which
    // FusionSensor inverts to read heat the way the T-7 does. The host's palette is left alone.
    private void UseGameBlackHotRamp()
    {
        _gameRampReady = false;

        var shared = _thermalVision!.ThermalVisionUtilities;
        if (shared == null)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] No ThermalVisionUtilities to copy - game heat curve off.");
            return;
        }

        var own = new ThermalVisionUtilities
        {
            CurrentRampPalette = shared.CurrentRampPalette,
            DepthFade = shared.DepthFade,
            RampTexPalletteConnectors = shared.RampTexPalletteConnectors,
            ValuesCoefs = shared.ValuesCoefs,
            NoiseParameters = shared.NoiseParameters,
            MaskDescription = shared.MaskDescription
        };

        _thermalVision.ThermalVisionUtilities = own;

        if (!Enum.TryParse<EFT.InventoryLogic.ThermalVisionComponent.SelectablePalette>("BlackHot", out var blackHot))
        {
            Plugin.logger!.LogWarning("[WTT-CAG] No BlackHot palette in this game version - game heat curve off.");
            return;
        }

        var connectors = own.RampTexPalletteConnectors;
        if (connectors != null)
        {
            foreach (var connector in connectors)
            {
                if (connector != null && connector.SelectablePalette.Equals(blackHot) && connector.Texture)
                {
                    own.CurrentRampPalette = blackHot;
                    _gameRampReady = true;
                    break;
                }
            }
        }

        CagLog.Info(_gameRampReady
            ? "[WTT-CAG] Zone sensor uses the game's BlackHot palette for its heat curve."
            : "[WTT-CAG] The FPS camera has no BlackHot palette texture - game heat curve off, using raw brightness.");
    }

    private void CloneUtility(string fieldName)
    {
        try
        {
            var field = typeof(ThermalVision).GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                return;
            }

            var source = field.GetValue(_hostThermal);
            if (source == null)
            {
                return;
            }

            var copy = source is UnityEngine.Object unityObject ? Instantiate(unityObject) : source;

            field.SetValue(_thermalVision, copy);
        }
        catch (Exception e)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Could not copy {fieldName}: {e.GetType().Name}");
        }
    }

    private void ApplyCullingMask()
    {
        _lastCullEnabled = ZoneCullingEnabled;
        _lastExcludeLayers = ZoneExcludeLayers;
        _cullingApplied = true;

        if (!ZoneCullingEnabled)
        {
            _thermalCamera!.cullingMask = _hostCamera!.cullingMask;

            CagLog.Info("[WTT-CAG] Culling disabled - rendering all host layers.");

            return;
        }

        var mask = _hostCamera!.cullingMask;
        var excluded = new List<string>();
        var unknown = new List<string>();

        foreach (var name in ZoneExcludeLayers.Split(','))
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var layer = LayerMask.NameToLayer(trimmed);

            if (layer < 0)
            {
                unknown.Add(trimmed);
                continue;
            }

            mask &= ~(1 << layer);
            excluded.Add($"{trimmed}({layer})");
        }

        _thermalCamera!.cullingMask = mask;

        CagLog.Info($"[WTT-CAG] Culling excluded: [{string.Join(", ", excluded)}]");

        if (unknown.Count == 0) { return; }

        var present = new List<string>();

        for (var i = 0; i < 32; i++)
        {
            var name = LayerMask.LayerToName(i);

            if (!string.IsNullOrEmpty(name)) { present.Add($"{i}:{name}"); }
        }

        Plugin.logger!.LogWarning($"[WTT-CAG] Culling layers not found: [{string.Join(", ", unknown)}]. Layers in this build: {string.Join(", ", present)}");
    }

    private void ApplySensorEffects()
    {
        if (!_thermalVision)
        {
            return;
        }

        var profile = ThermalDeviceProfiles.Active;

        if (profile == null)
        {
            return;
        }

        _thermalVision!.IsNoisy = profile.FxNoise.Value;
        _thermalVision.IsFpsStuck = profile.FxFpsStuck.Value;
        _thermalVision.IsMotionBlurred = profile.FxMotionBlur.Value;
        _thermalVision.IsGlitch = profile.FxGlitch.Value;
        _thermalVision.IsPixelated = profile.FxPixelate.Value;
        _thermalVision.UnsharpRadiusBlur = profile.UnsharpRadius.Value;
        _thermalVision.UnsharpBias = profile.UnsharpBias.Value;

        if (!_sensorMaterial) { return; }

        // Read only on this camera's own material, so the Holosun keeps its own look.
        var noiseTexture = _thermalVision.ThermalVisionUtilities?.NoiseParameters?.NoiseTex;

        _sensorMaterial!.SetFloat(ZoneSensorFxID, 1f);
        _sensorMaterial.SetTexture(ZoneNoiseTexID, noiseTexture);
        _sensorMaterial.SetFloat(ZoneNoiseIntensityID, profile.FxNoise.Value && noiseTexture ? profile.NoiseIntensity.Value : 0f);
        // The thermal model fades distant heat into the air itself; the goggle's own fade would do it twice.
        var distanceFade = ThermalWorld.Active ? 0f : profile.DistanceFade.Value;

        _sensorMaterial.SetFloat(ZoneDepthFadeID, distanceFade);

        // The sample pass reads the same distance fade, so the range matches what the display uses.
        if (_agcMaterial)
        {
            _agcMaterial!.SetFloat(ZoneSensorFxID, 1f);
            _agcMaterial.SetFloat(ZoneDepthFadeID, distanceFade);
        }

        // Neutral bounds equal AGC off, so this can be on from the first frame and ramp.
        // With the thermal model on, the image arrives already ranged: auto gain is "on" with neutral
        // bounds, which leaves Heat Gain out of what is drawn. Applying it too clipped everything more
        // than a few degrees over the background to flat white in White Hot. Heat Gain still decides
        // what is hot enough to outline.
        var ranged = ThermalWorld.Active;
        var autoGain = ranged || (OwnAutoGain && _agcMaterial);

        _sensorMaterial.SetFloat(AgcOnID, autoGain ? 1f : 0f);
        _sensorMaterial.SetFloat(AgcLowID, ranged ? 0f : _agcLow);
        _sensorMaterial.SetFloat(AgcHighID, ranged ? 1f : _agcHigh);
    }

    private static bool ForEcoti => DeviceProfile?.ProjectsIntoTube == true;

    // Resolution is the render's width; for the ECOTI it is the sensor's own (see EcotiProjection.RenderRows).
    private int DesiredWidth => ForEcoti
        ? Mathf.RoundToInt(DesiredHeight * Mathf.Max(0.1f, _hostCamera!.aspect))
        : Mathf.Clamp(ZoneResolution, 128, 2048);

    private int DesiredHeight => ForEcoti
        ? EcotiProjection.RenderRows(ZoneResolution)
        : Mathf.Max(16, Mathf.RoundToInt(DesiredWidth / Mathf.Max(0.1f, _hostCamera!.aspect)));

    private void AllocateRenderTexture()
    {
        var width = DesiredWidth;
        var height = DesiredHeight;

        if (_thermalRt && _rtWidth == width && _rtHeight == height)
        {
            return;
        }

        ReleaseRenderTexture();

        _thermalRt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
        {
            name = "CAG_ThermalZoneRT",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            antiAliasing = 1,
            useMipMap = false,
            autoGenerateMips = false
        };

        _thermalRt.Create();

        _rtWidth = width;
        _rtHeight = height;

        _thermalCamera!.targetTexture = _thermalRt;

        Shader.SetGlobalTexture(ThermalRtID, _thermalRt);

        // The AGC sample follows the screen shape too.
        if (_agcBuffer != null) { AllocateAutoGainTexture(); }
    }

    private void ReleaseRenderTexture()
    {
        if (!_thermalRt)
        {
            return;
        }

        if (_thermalCamera && _thermalCamera!.targetTexture == _thermalRt)
        {
            _thermalCamera.targetTexture = null;
        }

        _thermalRt!.Release();
        Destroy(_thermalRt);
        _thermalRt = null;
    }

    private void LateUpdate()
    {
        if (!_hostCamera || !_thermalCamera)
        {
            return;
        }

        if (!IsFullViewport(_thermalCamera!.rect))
        {
            if (!_loggedViewportReset)
            {
                _loggedViewportReset = true;
                Plugin.logger!.LogWarning($"[WTT-CAG] Thermal camera viewport was changed to {_thermalCamera.rect} after it was built - resetting it every frame.");
            }

            ResetViewport();
        }

        // An ECOTI sees from beside the objective it is clipped to; a fused goggle's sensor counts as at the eye.
        transform.position = ForEcoti
            ? _hostCamera!.transform.TransformPoint(EcotiProjection.SensorOffset)
            : _hostCamera!.transform.position;
        transform.rotation = _hostCamera!.transform.rotation;

        if (!Mathf.Approximately(_thermalCamera!.aspect, _hostCamera.aspect))
        {
            _thermalCamera.aspect = _hostCamera.aspect;
        }

        var hostFov = _hostCamera.fieldOfView;
        var holdZoom = DeviceProfile?.HoldZoomWhenAiming.Value ?? true;
        _referenceHostFov = holdZoom && !float.IsNaN(_referenceHostFov) ? Mathf.Max(_referenceHostFov, hostFov) : hostFov;

        var desiredFov = CaptureFov;

        if (!Mathf.Approximately(_thermalCamera.fieldOfView, desiredFov))
        {
            _thermalCamera.fieldOfView = desiredFov;
        }

        if (DeviceProfile != _agcProfile && _agcBuffer != null)
        {
            ReseedAutoGain();
        }

        ApplySensorEffects();

        // No per-frame string building: compare the values themselves.
        if (!_cullingApplied || _lastCullEnabled != ZoneCullingEnabled || !string.Equals(_lastExcludeLayers, ZoneExcludeLayers, StringComparison.Ordinal))
        {
            ApplyCullingMask();
        }

        // Width (resolution) and height (screen shape) both reallocate.
        if (DesiredWidth != _rtWidth || DesiredHeight != _rtHeight)
        {
            AllocateRenderTexture();
        }

        _thermalCamera.farClipPlane = Mathf.Min(_hostCamera!.farClipPlane, Mathf.Max(DeviceProfile?.ThermalRange.Value ?? 910f, _thermalCamera.nearClipPlane + 1f));

        UpdateRenderGate();
    }

    private void UpdateRenderGate()
    {
        var due = false;

        if (_wanted)
        {
            var interval = 1f / Mathf.Clamp(DeviceProfile?.RefreshRate.Value ?? 60, 5, 240);
            var now = Time.unscaledTime;

            if (now >= _nextRenderTime)
            {
                due = true;

                // Keep a steady cadence, but never try to catch up after a stall.
                _nextRenderTime = now - _nextRenderTime < interval ? _nextRenderTime + interval : now + interval;
            }
        }

        if (_thermalCamera!.enabled != due) { _thermalCamera.enabled = due; }
    }

    public void SetActive(bool on)
    {
        if (!_thermalCamera) { return; }
        if (_wanted == on) { return; }

        _wanted = on;

        if (on)
        {
            _nextRenderTime = 0f;

            // Coming back on: start neutral and ramp, rather than resuming a stale range.
            if (_agcBuffer != null) { ReseedAutoGain(); }

            return;
        }

        _thermalCamera!.enabled = false;

        // Disabling between ThermalVision's OnPreCull and OnPostRender would leave the whole game rendering as heat.
        Shader.SetGlobalFloat(ThermalVisionOnID, 0f);
        CagLog.Info("[WTT-CAG] Thermal zone camera disabled.");
    }

    public bool IsActive => _wanted;

    // Hard pixels when digitally zoomed in, as a real sensor shows when it crops.
    public void SetPointFiltering(bool point)
    {
        if (!_thermalRt) { return; }

        var mode = point ? FilterMode.Point : FilterMode.Bilinear;

        if (_thermalRt!.filterMode != mode) { _thermalRt.filterMode = mode; }
    }

    private void OnPreCull()
    {
        _savedLodBias = QualitySettings.lodBias;

        var hostHeight = _hostCamera ? Mathf.Max(_hostCamera!.pixelHeight, 1) : Screen.height;
        QualitySettings.lodBias = _savedLodBias * Mathf.Clamp((float)_rtHeight / hostHeight, MinLodBiasFactor, 1f);

        PrepareAutoGainSample();
    }

    // For the heat probe: what the sensor's render actually ran with. ThermalVision.OnPreCull has run
    // by now, so this is the value the scene's heat-aware shaders see (0 with the thermal model on).
    public float LastThermalVisionOn { get; private set; } = -1f;
    public RenderingPath LastRenderingPath { get; private set; }
    private static readonly int ThermalVisionOnId = Shader.PropertyToID("_ThermalVisionOn");

    private void OnPreRender()
    {
        LastThermalVisionOn = Shader.GetGlobalFloat(ThermalVisionOnId);
        LastRenderingPath = _thermalCamera ? _thermalCamera!.actualRenderingPath : RenderingPath.UsePlayerSettings;
    }

    private void OnPostRender()
    {
        QualitySettings.lodBias = _savedLodBias;
    }

    public RenderTexture? ThermalTexture => _thermalRt;

    // For the heat probe: the camera the sensor sees through, and a one-off sample of what it measured.
    public Camera? SensorCamera => _thermalCamera;

    private bool _probeRequested;
    private float[]? _probeCopy;

    public bool RequestProbeSample()
    {
        if (_agcBuffer == null || !_agcRt || !_agcMaterial) { return false; }

        _probeRequested = true;
        return true;
    }

    private void OnDestroy()
    {
        if (_thermalVision)
        {
            SetMaterialPropertiesPatch.Unregister(_thermalVision!);
        }

        if (_sensorMaterial)
        {
            Destroy(_sensorMaterial);
            _sensorMaterial = null;
        }

        if (Instance == this)
        {
            Instance = null;
        }

        ReleaseAutoGain();
        ReleaseRenderTexture();
        Shader.SetGlobalTexture(ThermalRtID, Texture2D.blackTexture);

        Shader.SetGlobalFloat(ThermalVisionOnID, 0f);

        CagLog.Info($"[WTT-CAG] Destroyed {name}");
    }
}
