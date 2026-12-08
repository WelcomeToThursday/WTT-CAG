using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.CameraControl;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Patches.ThermalVisionPatches;
using RenderStackThermal = RenderStackStructure.ThermalVisionStructure.ThermalVision;
using RenderStackThermalProfile = RenderStackStructure.ThermalVisionStructure.ThermalVisionProfile;
using ThermalVisionComponent = EFT.InventoryLogic.ThermalVisionComponent;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Second camera rendering the scene as thermal into a texture that FusionNVG composites into the zones.
public class FusionThermalZoneCamera(IntPtr pointer) : MonoBehaviour(pointer)
{
    private const string ThermalRtGlobalName = "_ThermalZoneRT";

    public const string CameraObjectName = "WTT_CAG_FusionThermalZoneCamera";

    private const float DepthOffset = -10f;

    private Camera? _hostCamera;
    private Camera? _thermalCamera;

    private ThermalVision? _hostThermal;
    private ThermalVision? _thermalVision;
    private Material? _traceMaterial;
    private RenderTexture? _thermalRt;
    private int _rtWidth, _rtHeight;
    private string? _lastExcludeLayers;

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
    // A real thermal imager stretches the scene's own temperature range across
    // its display, so the hottest thing in view reads hot whatever its absolute
    // temperature. Each render, the scene's heat (as the trace shader sees it,
    // distance fade included) is blitted through the trace shader's pass 3 into
    // a small float texture and read back. Its low and high percentiles, smoothed
    // over time like a real AGC, are handed back to the shader.
    private const int AgcSamplePass = 3;
    private const int AgcWidth = 128;
    private const float AgcLowPercentile = 0.01f;
    private const float AgcHighPercentile = 0.995f;  // a tiny hot spot can't set the scale on its own
    private const float AgcMinSpan = 0.12f;          // a flat scene isn't stretched into pure noise
    private const float AgcTimeConstant = 0.5f;      // seconds; real AGC settles over about a second
    private const float AgcUpdateInterval = 1f / 15f; // the range drifts slowly, so 15 updates a second is plenty
    private const CameraEvent AgcCameraEvent = CameraEvent.AfterForwardAlpha;  // whole scene, before image effects

    private static readonly int AgcOnID = Shader.PropertyToID("_AgcOn");
    private static readonly int AgcLowID = Shader.PropertyToID("_AgcLow");
    private static readonly int AgcHighID = Shader.PropertyToID("_AgcHigh");

    private Material? _agcMaterial;
    private RenderTexture? _agcRt;
    private Texture2D? _agcReadback;
    private CommandBuffer? _agcBuffer;
    private bool _agcBufferAttached;
    private float[]? _agcScratch;
    private float _agcLow;
    private float _agcHigh = 1f;
    private float _agcLastTime = -1f;
    private float _agcNextLog;
    private bool _agcValid;
    private bool _agcWarnedEmpty;

    // Lower-detail models for the thermal render, which is far smaller than the screen. Kept at or
    // above half so character silhouettes, which drive the outlines, keep their shape.
    private const float MinLodBiasFactor = 0.5f;
    private bool _loggedViewportReset;

    private static readonly int ThermalVisionOnID = Shader.PropertyToID("_ThermalVisionOn");
    private static readonly int ThermalRtID = Shader.PropertyToID(ThermalRtGlobalName);

    private static ThermalDeviceProfile? DeviceProfile => ThermalDeviceProfiles.Active;

    private static float ZoneFOV => DeviceProfile?.Fov.Value ?? 40f;
    private static int ZoneResolution => DeviceProfile?.Resolution.Value ?? 640;
    private static bool ZoneCullingEnabled => DeviceProfile?.CullLayers.Value ?? false;
    private static string ZoneExcludeLayers => DeviceProfile?.ExcludeLayers.Value ?? "";

    public static FusionThermalZoneCamera? Instance { get; private set; }

    // Debug builds log the numbers behind ZoneUVScale whenever they change.
    public static string ScaleReport
    {
        get
        {
            var self = Instance;

            if (!self || !self!._thermalCamera || !self._hostCamera) { return "no zone camera"; }

            return $"host FOV {self._hostCamera!.fieldOfView:F1} (held {self._referenceHostFov:F1}), zone FOV {self._thermalCamera!.fieldOfView:F1}, scale {ZoneUVScale:F3}";
        }
    }

    public static float ZoneUVScale
    {
        get
        {
            var self = Instance;

            if (!self || !self!._thermalCamera || !self._hostCamera) { return 1f; }

            var hostFov = float.IsNaN(self._referenceHostFov) ? self._hostCamera!.fieldOfView : self._referenceHostFov;
            var hostHalfRad = hostFov * 0.5f * Mathf.Deg2Rad;
            var zoneHalfRad = self._thermalCamera!.fieldOfView * 0.5f * Mathf.Deg2Rad;
            var zoneTangent = Mathf.Tan(zoneHalfRad);

            if (zoneTangent < 1e-4f) { return 1f; }

            return Mathf.Tan(hostHalfRad) / zoneTangent;
        }
    }

    public static FusionThermalZoneCamera? Create(Camera hostCamera, IThermalVision? thermalVision)
    {
        if (!hostCamera)
        {
            Plugin.logger!.LogError("[WTT-CAG] Host camera is null.");
            return null;
        }

        var hostThermal = thermalVision?.TryCast<ThermalVision>();
        var renderStackController = thermalVision?.TryCast<ThermalVisionController>();
        var renderStackProfile = renderStackController?._thermalVision?.TryCast<RenderStackThermal>()?.Profile;

        if (!hostThermal && (!renderStackProfile || renderStackController?._settings == null))
        {
            hostThermal = hostCamera.GetComponent<ThermalVision>();
            if (!hostThermal)
            {
                var stockOptic = Resources.Load<GameObject>("baseopticcamera");
                hostThermal = stockOptic ? stockOptic.GetComponentInChildren<ThermalVision>(true) : null;
            }
        }

        if (!hostThermal && (!renderStackProfile || renderStackController?._settings == null))
        {
            Plugin.logger!.LogError($"[WTT-CAG] {hostCamera.name} has no initialized thermal effect profile. Unable to build thermal camera.");
            return null;
        }

        var go = new GameObject(CameraObjectName);

        // Inactive until built: ThermalVision.Awake throws if its serialized fields are not set yet.
        go.SetActive(false);
        go.transform.SetParent(hostCamera.transform, false);

        var self = go.AddComponent<FusionThermalZoneCamera>();
        self._hostCamera = hostCamera;
        self._hostThermal = hostThermal;
        try
        {
            self.Build(renderStackController, renderStackProfile);
            return self;
        }
        catch
        {
            Destroy(go);
            throw;
        }
    }

    private void Build(ThermalVisionController? renderStackController, RenderStackThermalProfile? renderStackProfile)
    {
        _thermalCamera = gameObject.AddComponent<Camera>();
        _thermalCamera.CopyFrom(_hostCamera);
        _thermalCamera.enabled = false;

        _thermalCamera.depth = _hostCamera!.depth + DepthOffset;
        _thermalCamera.clearFlags = CameraClearFlags.SolidColor;
        _thermalCamera.backgroundColor = Color.black;
        _thermalCamera.fieldOfView = Mathf.Clamp(ZoneFOV, 5f, 90f);
        _thermalCamera.allowHDR = false;
        _thermalCamera.allowMSAA = false;

        if (renderStackController != null)
        {
            // The auxiliary camera uses the built-in thermal effect and its G-buffer input.
            _thermalCamera.renderingPath = RenderingPath.DeferredShading;
        }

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

        if (_hostThermal)
        {
            _thermalVision.BlackFlashGoingToOn = _hostThermal!.BlackFlashGoingToOn;
            _thermalVision.BlackFlashGoingToOff = _hostThermal.BlackFlashGoingToOff;
            CloneUtility("ThermalVisionUtilities");
            CloneUtility("StuckFpsUtilities");
            CloneUtility("MotionBlurUtilities");
            CloneUtility("GlitchUtilities");
            CloneUtility("PixelationUtilities");
        }
        else
        {
            CopyRenderStackUtilities(renderStackController!._settings, renderStackProfile!);
        }

        // No mask here; the host masks the final image. Never call StartSwitch on this instance.
        _thermalVision.TextureMask = null;

        _thermalVision.SwitchComponentsOn = new Il2CppReferenceArray<MonoBehaviour>(0);
        _thermalVision.SwitchComponentsOff = new Il2CppReferenceArray<MonoBehaviour>(0);

        ApplySensorEffects();
        LogUtilityValues();

        gameObject.SetActive(true);

        RegisterTraceMaterial();
        BuildAutoGain();

        _thermalVision.On = true;
        Instance = this;
        Shader.SetGlobalTexture(ThermalRtID, _thermalRt);

        CagLog.Info($"[WTT-CAG] Built zone on {_hostCamera.name} | dimensions: {_rtWidth}x{_rtHeight} | fov: {_thermalCamera.fieldOfView} | depth: {_thermalCamera.depth} (host: {_hostCamera.depth})");
    }

    private void CopyRenderStackUtilities(ThermalVisionController.Settings settings, RenderStackThermalProfile profile)
    {
        var thermal = _thermalVision!;
        var source = profile.ThermalVisionUtilities;
        var palettes = new Il2CppSystem.Collections.Generic.List<RampTexPalletteConnector>();
        foreach (var connector in source.RampTexPalletteConnectors)
        {
            palettes.Add(new RampTexPalletteConnector
            {
                SelectablePalette = (ThermalVisionComponent.SelectablePalette)connector.SelectablePalette,
                Texture = connector.Texture,
            });
        }

        thermal.BlackFlashGoingToOn = settings.BlackFlashGoingToOn;
        thermal.BlackFlashGoingToOff = settings.BlackFlashGoingToOff;
        thermal.ThermalVisionUtilities = new ThermalVisionUtilities
        {
            CurrentRampPalette = ThermalVisionComponent.SelectablePalette.WhiteHot,
            RampTexPalletteConnectors = palettes,
            ValuesCoefs = new ValuesCoefs { MainTexColorCoef = 1f },
            NoiseParameters = new Noise { NoiseTex = source.NoiseParameters.NoiseTex },
            MaskDescription = new MaskDescription { MaskSize = 1f },
        };
        var fps = profile.StuckFpsUtilities;
        thermal.StuckFpsUtilities = new StuckFPSUtilities
        {
            MinFramerate = fps.MinFramerate,
            MaxFramerate = fps.MaxFramerate,
        };
        var motion = profile.MotionBlurUtilities;
        thermal.MotionBlurUtilities = new MotionBlurUtilities
        {
            Shader = motion.Shader,
            BlurAmount = motion.BlurAmount,
        };
        var glitch = profile.GlitchUtilities;
        thermal.GlitchUtilities = new GlitchUtilities
        {
            Shader = glitch.Shader,
            DisplacementMap = glitch.DisplacementMap,
            DigitalMistakeIntensity = glitch.DigitalMistakeIntensity,
            DigitalMistakeFrequency = glitch.DigitalMistakeFrequency,
            VerticalFlipIntensity = glitch.VerticalFlipIntensity,
            VerticalFlipFrequency = glitch.VerticalFlipFrequency,
            ColorSwitchIntensity = glitch.ColorSwitchIntensity,
            ColorSwitchFrequency = glitch.ColorSwitchFrequency,
            VerticalJumpCoef = glitch.VerticalJumpCoef,
            VerticalJumpFrequency = glitch.VerticalJumpFrequency,
            VerticalJumpTimeScale = glitch.VerticalJumpTimeScale,
            ScanLineJitterCoef = glitch.ScanLineJitterCoef,
            ScanLineJitterFrequency = glitch.ScanLineJitterFrequency,
            HorizontalShake = glitch.HorizontalShake,
            HorizontalShakeFrequency = glitch.HorizontalShakeFrequency,
            ColorDriftCoef = glitch.ColorDriftCoef,
            ColorDriftFrequency = glitch.ColorDriftFrequency,
            MaxColorDrift = glitch.MaxColorDrift,
        };
        var pixelation = profile.PixelationUtilities;
        thermal.PixelationUtilities = new PixelationUtilities
        {
            Mode = (PixelationController.PixelationMode)pixelation.Mode,
            PixelationShader = pixelation.PixelationShader,
            BlockCount = 228f,
            Alpha = pixelation.Alpha,
            PixelationMask = pixelation.PixelationMask,
        };
    }

    private void RegisterTraceMaterial()
    {
        if (!ThermalAssets.TraceMaterial)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] No trace material - the thermal zone will use the stock thermal look.");
            return;
        }

        _traceMaterial = new Material(ThermalAssets.TraceMaterial) { name = $"{ThermalAssets.TraceMaterial!.name}_{name}_Instance" };

        SetMaterialPropertiesPatch.Register(_thermalVision!, _traceMaterial, EThermalDeviceType.FUSION_THERMAL_ZONE);
    }

    private void BuildAutoGain()
    {
        var source = ThermalAssets.TraceMaterial;

        if (!source) { return; }

        if (source!.passCount <= AgcSamplePass)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] The trace shader in the bundle has no auto gain pass - rebuild the shader bundle. Auto Gain is off until then.");
            return;
        }

        try
        {
            var height = Mathf.Max(8, Mathf.RoundToInt(AgcWidth / Mathf.Max(0.1f, _hostCamera!.aspect)));

            _agcMaterial = new Material(source) { name = $"{source.name}_{name}_AutoGain" };
            _agcRt = new RenderTexture(AgcWidth, height, 0, RenderTextureFormat.RFloat)
            {
                name = "CAG_ThermalAutoGainRT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };
            if (!_agcRt.Create())
            {
                throw new InvalidOperationException("Could not create the auto gain render texture.");
            }

            _agcReadback = new Texture2D(AgcWidth, height, TextureFormat.RFloat, false) { name = "CAG_ThermalAutoGainReadback" };

            _agcBuffer = new CommandBuffer { name = "CAG thermal auto gain" };
            _agcBuffer.Blit(BuiltinRenderTextureType.CameraTarget, _agcRt, _agcMaterial, AgcSamplePass);
            _agcBuffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);

            _thermalCamera!.AddCommandBuffer(AgcCameraEvent, _agcBuffer);
            _agcBufferAttached = true;

            CagLog.Info($"[WTT-CAG] Auto gain sampling at {AgcWidth}x{height}.");
        }
        catch (Exception e)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Auto gain setup failed. The thermal zone will keep rendering without auto gain. {e.Message}");
            ReleaseAutoGain();
        }
    }

    // The game strips CommandBuffer.RequestAsyncReadback, so the sample is read back synchronously after the render
    private void ReadAutoGain()
    {
        if (!_agcRt || !_agcReadback || DeviceProfile?.AutoGain.Value != true) { return; }

        // A synchronous read waits for the GPU, so it only runs at the update rate
        if (_agcValid && Time.unscaledTime - _agcLastTime < AgcUpdateInterval) { return; }

        var previous = RenderTexture.active;
        RenderTexture.active = _agcRt;
        _agcReadback!.ReadPixels(new Rect(0f, 0f, _agcRt!.width, _agcRt.height), 0, 0, false);
        RenderTexture.active = previous;

        var pixels = _agcReadback.GetPixels();
        var count = pixels.Length;

        if (count == 0) { return; }

        if (_agcScratch == null || _agcScratch.Length != count) { _agcScratch = new float[count]; }

        for (var i = 0; i < count; i++)
        {
            _agcScratch[i] = pixels[i].r;
        }
        Array.Sort(_agcScratch);

        var low = _agcScratch[(int)((count - 1) * AgcLowPercentile)];
        var high = _agcScratch[(int)((count - 1) * AgcHighPercentile)];

        if (float.IsNaN(low) || float.IsNaN(high) || high < 1e-4f)
        {
            _agcValid = false;

            if (!_agcWarnedEmpty)
            {
                _agcWarnedEmpty = true;
                Plugin.logger!.LogWarning("[WTT-CAG] Auto gain sample came back empty - Auto Gain is off. Please report this with your log.");
            }

            return;
        }

        high = Mathf.Max(high, low + AgcMinSpan);

        var now = Time.unscaledTime;

        if (!_agcValid || _agcLastTime < 0f)
        {
            _agcLow = low;
            _agcHigh = high;
        }
        else
        {
            var k = 1f - Mathf.Exp(-(now - _agcLastTime) / AgcTimeConstant);
            _agcLow += (low - _agcLow) * k;
            _agcHigh += (high - _agcHigh) * k;
        }

        _agcLastTime = now;
        _agcValid = true;

        if (now >= _agcNextLog)
        {
            _agcNextLog = now + 5f;
            CagLog.Debug($"[WTT-CAG] Auto gain: scene heat {low:F3}-{high:F3}, display range {_agcLow:F3}-{_agcHigh:F3}");
        }
    }

    private void ReleaseAutoGain()
    {
        if (_agcBuffer != null)
        {
            if (_agcBufferAttached && _thermalCamera)
            {
                _thermalCamera!.RemoveCommandBuffer(AgcCameraEvent, _agcBuffer);
            }

            _agcBufferAttached = false;
            _agcBuffer.Release();
            _agcBuffer = null;
        }

        if (_agcRt)
        {
            _agcRt!.Release();
            Destroy(_agcRt);
            _agcRt = null;
        }

        if (_agcReadback)
        {
            Destroy(_agcReadback);
            _agcReadback = null;
        }

        if (_agcMaterial)
        {
            Destroy(_agcMaterial);
            _agcMaterial = null;
        }

        _agcValid = false;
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
            var utilities = typeof(ThermalVision).GetProperty(fieldName, flags)?.GetValue(_thermalVision);

            if (utilities == null)
            {
                CagLog.Info($"[WTT-CAG] {fieldName}: none");
                continue;
            }

            var values = new List<string>();

            foreach (var property in utilities.GetType().GetProperties(flags))
            {
                if (property.PropertyType.IsEnum || property.PropertyType == typeof(float)
                    || property.PropertyType == typeof(int) || property.PropertyType == typeof(bool))
                {
                    values.Add($"{property.Name}={property.GetValue(utilities)}");
                }
            }

            CagLog.Info($"[WTT-CAG] {fieldName}: {string.Join(", ", values)}");
        }
    }

    private void CloneUtility(string fieldName)
    {
        try
        {
            var property = typeof(ThermalVision).GetProperty(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                return;
            }

            var source = property.GetValue(_hostThermal);
            if (source == null)
            {
                return;
            }

            var copy = source is UnityEngine.Object unityObject ? Instantiate(unityObject) : source;

            property.SetValue(_thermalVision, copy);
        }
        catch (Exception e)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Could not copy {fieldName}: {e.GetType().Name}");
        }
    }

    private void ApplyCullingMask()
    {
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

        if (!_traceMaterial) { return; }

        // Read by ThermalTraceOverlay only on this camera, so the Holosun keeps its own look.
        var noiseTexture = _thermalVision.ThermalVisionUtilities?.NoiseParameters?.NoiseTex;

        _traceMaterial!.SetFloat(ZoneSensorFxID, 1f);
        _traceMaterial.SetTexture(ZoneNoiseTexID, noiseTexture);
        _traceMaterial.SetFloat(ZoneNoiseIntensityID, profile.FxNoise.Value && noiseTexture ? profile.NoiseIntensity.Value : 0f);
        _traceMaterial.SetFloat(ZoneDepthFadeID, profile.DistanceFade.Value);

        // The sample pass reads the same distance fade, so the range matches what the shader shows.
        if (_agcMaterial)
        {
            _agcMaterial!.SetFloat(ZoneSensorFxID, 1f);
            _agcMaterial.SetFloat(ZoneDepthFadeID, profile.DistanceFade.Value);
        }

        var autoGain = profile.AutoGain.Value && _agcValid;

        _traceMaterial.SetFloat(AgcOnID, autoGain ? 1f : 0f);
        _traceMaterial.SetFloat(AgcLowID, _agcLow);
        _traceMaterial.SetFloat(AgcHighID, _agcHigh);
    }

    private void AllocateRenderTexture()
    {
        var width = Mathf.Clamp(ZoneResolution, 128, 1024);
        var height = Mathf.RoundToInt(width / Mathf.Max(0.1f, _hostCamera!.aspect));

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

        if (Instance == this)
        {
            Shader.SetGlobalTexture(ThermalRtID, _thermalRt);
        }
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
        if (Instance != this || !_hostCamera || !_thermalCamera)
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

        transform.position = _hostCamera!.transform.position;
        transform.rotation = _hostCamera!.transform.rotation;

        if (!Mathf.Approximately(_thermalCamera!.aspect, _hostCamera.aspect))
        {
            _thermalCamera.aspect = _hostCamera.aspect;
        }

        var hostFov = _hostCamera.fieldOfView;
        var holdZoom = DeviceProfile?.HoldZoomWhenAiming.Value ?? true;
        _referenceHostFov = holdZoom && !float.IsNaN(_referenceHostFov) ? Mathf.Max(_referenceHostFov, hostFov) : hostFov;

        var desiredFov = Mathf.Clamp(ZoneFOV, 5f, 90f);

        if (!Mathf.Approximately(_thermalCamera.fieldOfView, desiredFov))
        {
            _thermalCamera.fieldOfView = desiredFov;
        }

        ApplySensorEffects();

        var cullingKey = $"{ZoneCullingEnabled}|{ZoneExcludeLayers}";

        if (_lastExcludeLayers != cullingKey)
        {
            _lastExcludeLayers = cullingKey;
            ApplyCullingMask();
        }

        var desiredWidth = Mathf.Clamp(ZoneResolution, 128, 1024);

        if (desiredWidth != _rtWidth)
        {
            AllocateRenderTexture();
        }

        if (_hostCamera)
        {
            _thermalCamera.farClipPlane = Mathf.Min(_hostCamera!.farClipPlane, Mathf.Max(DeviceProfile?.ThermalRange.Value ?? 910f, _thermalCamera.nearClipPlane + 1f));
        }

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
            return;
        }

        _thermalCamera!.enabled = false;

        // Disabling between ThermalVision's OnPreCull and OnPostRender would leave the whole game rendering as heat.
        if (Instance == this)
        {
            Shader.SetGlobalFloat(ThermalVisionOnID, 0f);
        }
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
    }

    private void OnPostRender()
    {
        QualitySettings.lodBias = _savedLodBias;

        ReadAutoGain();
    }

    public RenderTexture? ThermalTexture => _thermalRt;

    private void OnDestroy()
    {
        if (_thermalVision)
        {
            SetMaterialPropertiesPatch.Unregister(_thermalVision!);
        }

        if (_traceMaterial)
        {
            Destroy(_traceMaterial);
            _traceMaterial = null;
        }

        if (Instance == this)
        {
            Instance = null;
            Shader.SetGlobalTexture(ThermalRtID, Texture2D.blackTexture);
            Shader.SetGlobalFloat(ThermalVisionOnID, 0f);
        }

        ReleaseAutoGain();
        ReleaseRenderTexture();

        CagLog.Info($"[WTT-CAG] Destroyed {name}");
    }
}
