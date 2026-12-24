using BSG.CameraEffects;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Compat;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Fusion;

// Composites the goggle's thermal and HUD on the FPS camera: as a rear-projection display inside Borkel's renderer
// when his API is there, otherwise blended over the finished frame (or by the overlay camera when upscaling).
public class FusionThermalOverlay : MonoBehaviour
{
    public Material? OverlayMaterial;
    public NightVision? HostNVG;

    // True while this frame's composite goes into Borkel's renderer. The controller keeps the
    // overlay camera off while it is.
    public static bool DisplayPathActive { get; private set; }

    private Camera? _camera;
    private CommandBuffer? _commandBuffer;

    private static readonly AccessTools.FieldRef<NightVision, SSAA>? SsaaField = GameField.Ref<NightVision, SSAA>("_ssaa");

    // Borkel's API keeps values per owner; this one is the fused goggles' display.
    private static readonly object DisplayOwner = new();
    private static readonly int TubeClipId = Shader.PropertyToID("_TubeClip");

    private RenderTexture? _displayTexture;
    private Component? _displayRenderer;

    private string? _lastLoggedState;
    private bool _attached;
    private CameraEvent _attachedEvent;
    private bool _usingSSAATarget;

    private void Awake()
    {
        _camera = GetComponent<Camera>();

        _commandBuffer = new CommandBuffer { name = "Fusion Zone Composite" };
    }

    private void SetAttached(bool attach, CameraEvent cameraEvent)
    {
        if (!_camera || _commandBuffer == null) { return; }

        if (_attached && (!attach || cameraEvent != _attachedEvent))
        {
            _camera!.RemoveCommandBuffer(_attachedEvent, _commandBuffer);
            _attached = false;
        }

        if (attach && !_attached)
        {
            _camera!.AddCommandBuffer(cameraEvent, _commandBuffer);
            _attached = true;
            _attachedEvent = cameraEvent;
        }
    }

    public void RebuildCommandBuffer()
    {
        if (_commandBuffer == null) { return; }

        _commandBuffer.Clear();

        EcotiProjection.Build(_camera, HostNVG, OverlayMaterial);

        // The ECOTI's picture is light in the tube: nothing is drawn over the view.
        if (ThermalDeviceProfiles.Active?.ProjectsIntoTube == true)
        {
            DisplayPathActive = true;
            ReleaseDisplay();
            SetAttached(false, _attachedEvent);
            LogStateOnce("Idle - the ECOTI projects into the tube.");
            return;
        }

        var displayRenderer = DisplayRendererThisFrame();

        DisplayPathActive = displayRenderer != null;

        if (displayRenderer)
        {
            BuildDisplay(displayRenderer!);
            return;
        }

        ReleaseDisplay();

        SetAttached(!FusionThermalController.PostUpscaleActive, CameraEvent.AfterImageEffects);

        if (!OverlayMaterial || !HostNVG || !HostNVG!.On)
        {
            LogStateOnce("Idle - no material, or the night vision is off.");
            return;
        }

        var profile = ThermalDeviceProfiles.Active;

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

        var pass = ThermalAssets.FusionCompositePass;

        if (pass < 0)
        {
            LogStateOnce("Idle - FusionNVG composite pass unavailable.");
            return;
        }

        var target = ResolveTargetIdentifier();

        _commandBuffer.Blit(Texture2D.blackTexture, target, OverlayMaterial, pass);

        LogStateOnce(_usingSSAATarget ? "Compositing - after image effects, into the supersampled target." : "Compositing - after image effects.");
    }

    // Borkel's renderer, when this frame's composite should go to him as a display: his API is
    // there, the setting is on, the bundle has the display pass, the goggle is on with its zone
    // enabled, and his renderer is drawing this camera.
    private Component? DisplayRendererThisFrame()
    {
        if (!BorkelNvg.Api || !FusedDisplayOn) { return null; }
        if (ThermalAssets.FusionDisplayPass < 0 || !OverlayMaterial || !_camera) { return null; }
        if (!HostNVG || !HostNVG!.On) { return null; }

        var profile = ThermalDeviceProfiles.Active;

        if (profile == null || !profile.ZoneEnabled.Value) { return null; }

        var renderer = BorkelNvg.ActiveRenderer(_camera!);

        // His DLL can have the API while his shader bundle is an older one that would ignore the display.
        return renderer && BorkelNvg.ShaderHasApi(renderer!) ? renderer : null;
    }

    // On unless a debug build switches it off; release builds don't bind the setting.
    private static bool FusedDisplayOn => ThermalConfigSection.FusedDisplayThroughBorkel?.Value ?? true;

    private void BuildDisplay(Component renderer)
    {
        EnsureDisplayTexture();

        if (!_displayTexture)
        {
            LogStateOnce("Idle - display texture could not be created.");
            return;
        }

        // Borkel clips to his own tubes; the game's tube mask (which his mod turns off) would only
        // misalign the edge.
        OverlayMaterial!.SetFloat(TubeClipId, 0f);

        SetAttached(true, CameraEvent.BeforeImageEffects);
        _commandBuffer!.Blit(Texture2D.blackTexture, _displayTexture, OverlayMaterial, ThermalAssets.FusionDisplayPass);

        // His renderer clears what other mods set whenever a goggle's settings are applied, so
        // this is sent every frame. Tubes the layout doesn't have are ignored on his side.
        var combiner = Mathf.Clamp01(ThermalConfigSection.FusedCombinerTransmission.Value);

        BorkelNvg.SetDisplayTexture(renderer, DisplayOwner, _displayTexture!);

        for (var lens = 0; lens < BorkelNvg.MaxTubes; lens++)
        {
            BorkelNvg.SetLensDisplay(renderer, DisplayOwner, lens, 1f, combiner);
        }

        if (_displayRenderer && _displayRenderer != renderer) { BorkelNvg.ClearOwner(_displayRenderer, DisplayOwner); }

        _displayRenderer = renderer;

        LogStateOnce("Compositing - display inside Borkel's night vision.");
    }

    // Same size as the camera's render, kept between frames. ARGBHalf keeps the colours exactly as
    // the overlay would have written them to the screen.
    private void EnsureDisplayTexture()
    {
        var width = Mathf.Max(_camera!.pixelWidth, 1);
        var height = Mathf.Max(_camera.pixelHeight, 1);

        if (_displayTexture && _displayTexture!.width == width && _displayTexture.height == height) { return; }

        if (_displayTexture)
        {
            _displayTexture!.Release();
            Destroy(_displayTexture);
        }

        _displayTexture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf)
        {
            name = "WTT-CAG Fused Display",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            useMipMap = false,
            hideFlags = HideFlags.DontSave,
        };
        _displayTexture.Create();
    }

    // Takes the display back out of Borkel's renderer and frees the texture.
    private void ReleaseDisplay()
    {
        if (_displayRenderer)
        {
            BorkelNvg.ClearOwner(_displayRenderer, DisplayOwner);
        }

        _displayRenderer = null;

        if (_displayTexture)
        {
            _displayTexture!.Release();
            Destroy(_displayTexture);
        }

        _displayTexture = null;
    }

    private RenderTargetIdentifier ResolveTargetIdentifier()
    {
        _usingSSAATarget = false;

        if (ThermalConfigSection.CompositeMode.Value != 0 || SsaaField == null || !HostNVG) { return BuiltinRenderTextureType.CameraTarget; }

        var ssaa = SsaaField(HostNVG!);

        if (!ssaa) { return BuiltinRenderTextureType.CameraTarget; }

        _usingSSAATarget = true;

        return ssaa.GetRTIdentifier();
    }

    private void LogStateOnce(string state)
    {
        if (state == _lastLoggedState) { return; }

        _lastLoggedState = state;

        CagLog.Info($"[WTT-CAG] {state}");
    }

    private void OnDestroy()
    {
        SetAttached(false, _attachedEvent);
        ReleaseDisplay();
        EcotiProjection.Release();
        DisplayPathActive = false;

        _commandBuffer?.Release();
        _commandBuffer = null;
    }
}
