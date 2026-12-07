using System;
using BSG.CameraEffects;
using RenderStackStructure.Core;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Composite on the FPS camera itself, used whenever the overlay camera is not. Only attached while drawing.
public class FusionThermalOverlay(IntPtr pointer) : MonoBehaviour(pointer)
{
    public Material? OverlayMaterial;

    private Camera? _camera;
    private CommandBuffer? _commandBuffer;
    private NightVision? _legacyNightVision;
    private FeatureContext? _renderStack;
    private InjectionPoint? _imageEffectsPoint;

    private string? _lastLoggedState;
    private bool _attached;
    private bool _usingSSAATarget;

    private void Awake()
    {
        _camera = GetComponent<Camera>();

        _commandBuffer = new CommandBuffer { name = "Fusion Zone Composite" };
    }

    internal void Initialize(NightVision? legacyNightVision, CameraRenderer? renderer)
    {
        _legacyNightVision = legacyNightVision;
        _renderStack = renderer?._context;
        _imageEffectsPoint = renderer?._imageEffects?._injectionPoint;
    }

    private void SetAttached(bool attach)
    {
        if (attach == _attached || !_camera || _commandBuffer == null) { return; }

        _attached = attach;

        if (_renderStack != null && _imageEffectsPoint)
        {
            if (attach) { _renderStack.AddCommandBuffer(_imageEffectsPoint!, _commandBuffer); }
            else { _renderStack.RemoveCommandBuffer(_imageEffectsPoint!, _commandBuffer); }
        }
        else if (attach)
        {
            _camera!.AddCommandBuffer(CameraEvent.AfterImageEffects, _commandBuffer);
        }
        else
        {
            _camera!.RemoveCommandBuffer(CameraEvent.AfterImageEffects, _commandBuffer);
        }
    }

    public void RebuildCommandBuffer(bool tubeOn)
    {
        if (_commandBuffer == null) { return; }

        _commandBuffer.Clear();

        var profile = ThermalDeviceProfiles.Active;
        var active = tubeOn && OverlayMaterial && profile?.ZoneEnabled.Value == true &&
                     !FusionThermalController.PostUpscaleActive && Time.timeScale > 0.0001f;
        SetAttached(active);

        if (!tubeOn || !OverlayMaterial)
        {
            LogStateOnce($"Idle - material: {OverlayMaterial} tube on: {tubeOn}");
            return;
        }

        if (profile == null)
        {
            LogStateOnce("Idle - no device equipped.");
            return;
        }

        if (!profile.ZoneEnabled.Value)
        {
            LogStateOnce("Idle - device zone disabled.");
            return;
        }

        if (FusionThermalController.PostUpscaleActive)
        {
            LogStateOnce("Idle - overlay camera owns the composite.");
            return;
        }

        if (!active) { return; }

        var target = ResolveTargetIdentifier();

        _commandBuffer.Blit(Texture2D.blackTexture, target, OverlayMaterial);

        var path = _renderStack != null ? "RenderStack image effects" : "AfterImageEffects";
        LogStateOnce($"Compositing - event: {path} ssaaTarget: {_usingSSAATarget} zoneRt: {FusionThermalZoneCamera.Instance?.ThermalTexture != null}");
    }

    private RenderTargetIdentifier ResolveTargetIdentifier()
    {
        _usingSSAATarget = false;

        if (_renderStack != null && _imageEffectsPoint)
        {
            return _renderStack.GetCameraTarget(_imageEffectsPoint!);
        }

        if (ThermalConfigSection.CompositeMode.Value != 0 || !_legacyNightVision)
        {
            return BuiltinRenderTextureType.CameraTarget;
        }

        try
        {
            var ssaa = _legacyNightVision!._ssaa;

            if (!ssaa)
            {
                return BuiltinRenderTextureType.CameraTarget;
            }

            var target = ssaa.GetRTIdentifier();

            _usingSSAATarget = true;

            return target;
        }
        catch
        {
            return BuiltinRenderTextureType.CameraTarget;
        }
    }

    private void LogStateOnce(string state)
    {
        if (state == _lastLoggedState) { return; }

        _lastLoggedState = state;

        CagLog.Info($"[WTT-CAG] {state}");
    }

    private void OnDestroy()
    {
        SetAttached(false);

        _commandBuffer?.Release();
        _commandBuffer = null;
    }
}
