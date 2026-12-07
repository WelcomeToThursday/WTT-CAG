using System;
using BSG.CameraEffects;
using RenderStackStructure.Core;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Added to the FPS camera while a fusion goggle is worn; owns the zone camera, HUD and composite paths.
public class FusionThermalController(IntPtr pointer) : MonoBehaviour(pointer)
{
    private const int PostUpscaleCompositeMode = 2;

    private INightVision? _nightVision;
    private NightVision? _legacyNightVision;
    private NightVisionController? _renderStackNightVision;
    private bool _usesRenderStack;
    private FusionThermalZoneCamera? _zoneCamera;
    private FusionThermalOverlayCamera? _overlayCamera;
    private FusionThermalHud? _hud;
    private ThermalDeviceProfile? _hudProfile;
    private bool _hudFailed;
    private Camera? _hostCamera;

    private FusionThermalOverlay? _overlay;

    // The overlay camera is only used while the game upscales. With DLSS/FSR off, SSAAImpl draws the
    // final frame with a fixed-orientation mesh, and any extra camera rendering to the screen after it
    // flips the whole view. Without an upscaler the FPS camera is already full resolution, so the
    // composite is drawn there instead.
    public static bool PostUpscaleActive { get; private set; }

    private string? _lastPathLog;

    private bool GameIsUpscaling(out int renderWidth)
    {
        renderWidth = _hostCamera ? _hostCamera!.pixelWidth : Screen.width;

        return renderWidth < Screen.width * 0.99f;
    }

    private void UpdateCompositePath()
    {
        if (_usesRenderStack) { return; }

        var upscaling = GameIsUpscaling(out var renderWidth);

        PostUpscaleActive = ThermalConfigSection.CompositeMode.Value == PostUpscaleCompositeMode && upscaling;

        var line = PostUpscaleActive
            ? $"Composite path: overlay camera - the game renders at {renderWidth} of {Screen.width} px and upscales."
            : $"Composite path: FPS camera - the game renders at {renderWidth} of {Screen.width} px, no upscaling.";

        if (line == _lastPathLog) { return; }

        _lastPathLog = line;
        CagLog.Info($"[WTT-CAG] {line}");
    }

    private bool ZoneWanted
    {
        get
        {
            var profile = ThermalDeviceProfiles.Active;

            return profile != null && profile.ZoneEnabled.Value && FusionThermalState.ThermalOn && _nightVision?.On == true;
        }
    }

    internal void Initialize(Camera hostCamera, INightVision nightVision, IThermalVision? thermalVision, CameraRenderer? renderer)
    {
        _hostCamera = hostCamera;
        _nightVision = nightVision;
        _legacyNightVision = nightVision.TryCast<NightVision>();
        _renderStackNightVision = nightVision.TryCast<NightVisionController>();
        _usesRenderStack = renderer != null;
        PostUpscaleActive = false;

        _overlay = gameObject.AddComponent<FusionThermalOverlay>();
        _overlay.Initialize(_legacyNightVision, renderer);

        if (ThermalAssets.FusionMaterial)
        {
            _overlay.OverlayMaterial = new Material(ThermalAssets.FusionMaterial) { name = $"{ThermalAssets.FusionMaterial!.name}_{name}_Instance" };
        }
        else
        {
            Plugin.logger!.LogWarning("[WTT-CAG] No fusion material - the goggles will look stock.");
        }

        CagLog.Info($"[WTT-CAG] Fusion thermal attached to {hostCamera.name} ({(renderer != null ? "RenderStack" : "legacy camera")}).");
        try
        {
            if (ThermalConfigSection.Diag(ThermalConfigSection.DiagSkipThermalCamera))
            {
                Plugin.logger!.LogWarning("[WTT-CAG] Diagnostics: thermal camera skipped.");
                throw new SkippedForDiagnosticsException();
            }

            _zoneCamera = FusionThermalZoneCamera.Create(hostCamera, thermalVision);

            if (_zoneCamera) { _zoneCamera!.SetActive(ZoneWanted); }
        }
        catch (SkippedForDiagnosticsException)
        {
            _zoneCamera = null;
        }
        catch (Exception e)
        {
            Plugin.logger!.LogError($"[WTT-CAG] Thermal zone camera failed to build: {e}");
            _zoneCamera = null;
        }

        if (!_overlay.OverlayMaterial || renderer != null) { return; }

        if (ThermalConfigSection.Diag(ThermalConfigSection.DiagSkipOverlayCamera))
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Diagnostics: overlay camera skipped.");
            return;
        }

        try
        {
            _overlayCamera = FusionThermalOverlayCamera.Create(hostCamera, _overlay.OverlayMaterial!);

            UpdateCompositePath();

            if (_overlayCamera) { _overlayCamera!.SetCameraEnabled(PostUpscaleActive); }
        }
        catch (Exception e)
        {
            Plugin.logger!.LogError($"[WTT-CAG] Overlay camera failed to build: {e}");
            _overlayCamera = null;
        }
    }

    private void Update()
    {
        var wanted = ZoneWanted;

        if (_zoneCamera && _zoneCamera!.IsActive != wanted)
        {
            _zoneCamera.SetActive(wanted);
        }

        var zoomProfile = ThermalDeviceProfiles.Active;

        if (_zoneCamera && zoomProfile != null)
        {
            _zoneCamera!.SetPointFiltering(FusionThermalState.ZoomFactor(zoomProfile) > 1.01f);
        }

        UpdateCompositePath();

        var tubeOn = _nightVision?.On == true;

        var activeProfile = ThermalDeviceProfiles.Active;

        if (tubeOn && activeProfile != null) { FusionThermalState.AddRunTime(activeProfile, Time.deltaTime); }

        UpdateHud(tubeOn);

        if (!_overlayCamera) { return; }

        _overlayCamera!.Active = tubeOn;
        _overlayCamera.SetCameraEnabled(PostUpscaleActive);
    }

    private void LateUpdate()
    {
        if (!_overlay || !_overlay!.OverlayMaterial || !_hostCamera) { return; }

        var profile = ThermalDeviceProfiles.Active;
        var tubeOn = _nightVision?.On == true;
        if (tubeOn && profile != null)
        {
            ThermalMaterialProperties.ApplyComposite(_overlay.OverlayMaterial!, profile, _hostCamera!, _legacyNightVision, _renderStackNightVision);
        }

        _overlay.RebuildCommandBuffer(tubeOn);
    }

    private void UpdateHud(bool tubeOn)
    {
        var profile = ThermalDeviceProfiles.Active;

        if (_hud && _hud!.Profile != profile)
        {
            Destroy(_hud.gameObject);
            _hud = null;
        }

        if (!_hud && profile != null && _hostCamera && !_hudFailed && ThermalConfigSection.Diag(ThermalConfigSection.DiagSkipHud))
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Diagnostics: HUD skipped.");
            _hudFailed = true;
            _hudProfile = profile;
        }

        if (!_hud && profile != null && _hostCamera && !_hudFailed)
        {
            try
            {
                _hud = FusionThermalHud.Create(_hostCamera!, profile);
            }
            catch (Exception e)
            {
                Plugin.logger!.LogError($"[WTT-CAG] HUD failed to build: {e}");
            }

            _hudFailed = !_hud;
            _hudProfile = profile;
        }
        else if (profile != _hudProfile)
        {
            _hudFailed = false;
            _hudProfile = profile;
        }

        if (_hud) { _hud!.SetVisible(tubeOn && (profile == null || !profile.HudNeedsThermal || FusionThermalState.ThermalOn)); }
    }

    private void OnDestroy()
    {
        if (_zoneCamera)
        {
            Destroy(_zoneCamera!.gameObject);
            _zoneCamera = null;
        }

        if (_overlayCamera)
        {
            Destroy(_overlayCamera!.gameObject);
            _overlayCamera = null;
        }

        if (_hud)
        {
            Destroy(_hud!.gameObject);
            _hud = null;
        }

        if (_overlay)
        {
            if (_overlay!.OverlayMaterial) { Destroy(_overlay.OverlayMaterial); }

            Destroy(_overlay);
            _overlay = null;
        }

        CagLog.Info($"[WTT-CAG] Fusion thermal torn down on {name}.");
    }

    private void OnDisable()
    {
        if (_zoneCamera) { _zoneCamera!.SetActive(false); }
        if (_overlay) { _overlay!.RebuildCommandBuffer(false); }
        if (_overlayCamera) { _overlayCamera!.SetCameraEnabled(false); }
        if (_hud) { _hud!.SetVisible(false); }
    }
}

internal sealed class SkippedForDiagnosticsException : Exception
{
}
