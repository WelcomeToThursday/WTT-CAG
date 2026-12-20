using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Compat;
using WTT_CAG.Client.Core.Thermal;
using NightVisionEffect = BSG.CameraEffects.NightVision;

namespace WTT_CAG.Client.Content.Goggles;

// Optics in front of the goggle's objectives. For now the Tarsier Eclipse iris: it cuts the light each
// tube receives before the tube amplifies it, so Borkel's auto gain, bloom and noise respond on their
// own, and a smaller opening keeps closer objects sharp.
//
// Only runs when Borkel's Realistic NVGs passed the startup check (BorkelNvg.Available).
//   - With his external API, Tick hands him each tube's transmission and relative aperture every
//     frame, and he applies both inside his own effect. No command buffer of CAG's is involved.
//   - With an older version, this component sits on the head camera (the one carrying the game's
//     NightVision) while the goggle is on and a tube has an iris, and darkens each tube's area of
//     the frame before his pass runs, in CAG's own command buffer. No focus change in that case.
[RequireComponent(typeof(Camera))]
internal sealed class TubeOptics : MonoBehaviour
{
    private const CameraEvent Event = CameraEvent.BeforeImageEffects;

    // Edge softness of each tube circle, in screen heights.
    private const float TubeSoftness = 0.006f;

    private static readonly int TubeId = Shader.PropertyToID("_WttTube");
    private static readonly int IrisId = Shader.PropertyToID("_WttTubeIris");
    private static readonly int AspectId = Shader.PropertyToID("_WttAspect");
    private static readonly int SoftId = Shader.PropertyToID("_WttTubeSoft");

    // Stops closed from fully open, per tube. Kept between raids, like the ring on the real thing.
    private static readonly float[] Stops = new float[TubeAccessories.MaxTubes];

    private static TubeOptics? _instance;

    // Borkel's API keeps values per owner; this one is the Tarsier.
    private static readonly object IrisOwner = new();
    private static Component? _apiRenderer;

    private Camera? _camera;
    private CommandBuffer? _buffer;

    private readonly BorkelNvg.Tube[] _tubes = new BorkelNvg.Tube[BorkelNvg.MaxTubes];
    private readonly Vector4[] _tubeUpload = new Vector4[BorkelNvg.MaxTubes];

    // Called from Plugin.Update.
    public static void Tick()
    {
        if (!BorkelNvg.Available) { return; }

        TubeAccessories.Refresh();

        var nightVision = HeadNightVision();

        if (BorkelNvg.Api && ApiDrawsIris(nightVision))
        {
            TickApi(nightVision);
            return;
        }

        // Drawing it ourselves: take back anything sent to his renderer while it could use it.
        if (_apiRenderer) { BorkelNvg.ClearOwner(_apiRenderer, IrisOwner); }
        _apiRenderer = null;

        var wanted = nightVision && nightVision!.On && TubeAccessories.AnyTarsier && ThermalAssets.TubeOpticsMaterial;

        if (!wanted)
        {
            if (_instance) { _instance!.enabled = false; }
            return;
        }

        if (!_instance || _instance!.gameObject != nightVision!.gameObject)
        {
            if (_instance) { Destroy(_instance); }

            // TryGetComponent, not ??: a Unity object that is gone is not null to ??.
            _instance = nightVision!.TryGetComponent<TubeOptics>(out var existing) ? existing : nightVision.gameObject.AddComponent<TubeOptics>();
        }

        _instance!.enabled = true;

        HandleIrisInput();
    }

    // His renderer dims the tubes itself only when its shader reads the API. With no goggle on, or
    // his renderer not drawing yet, TickApi just clears what was sent.
    private static bool ApiDrawsIris(NightVisionEffect? nightVision)
    {
        if (!nightVision || !nightVision!.On || !nightVision.TryGetComponent<Camera>(out var camera)) { return true; }

        var renderer = BorkelNvg.ActiveRenderer(camera);

        return !renderer || BorkelNvg.ShaderHasApi(renderer!);
    }

    // With Borkel's API: send each tube's iris to his renderer. His renderer clears what other mods
    // set whenever a goggle's settings are applied, so it is sent every frame while in use.
    private static void TickApi(NightVisionEffect? nightVision)
    {
        if (_instance) { _instance!.enabled = false; }

        Component? renderer = null;

        if (nightVision && nightVision!.On && TubeAccessories.AnyTarsier && nightVision.TryGetComponent<Camera>(out var camera))
        {
            renderer = BorkelNvg.ActiveRenderer(camera);
        }

        if (renderer != _apiRenderer && _apiRenderer) { BorkelNvg.ClearOwner(_apiRenderer, IrisOwner); }

        _apiRenderer = renderer;

        if (!renderer) { return; }

        var smallest = 1f;

        for (var i = 0; i < TubeAccessories.MaxTubes; i++)
        {
            var transmission = Transmission(i);

            BorkelNvg.SetLensTransmission(renderer!, IrisOwner, i, transmission);

            // Aperture diameter goes with the square root of the light through it. Depth of field
            // goes with the diameter: half open, sharp focus reaches in to half the distance.
            var aperture = Mathf.Sqrt(transmission);

            BorkelNvg.SetLensRelativeAperture(renderer!, IrisOwner, i, aperture);
            smallest = Mathf.Min(smallest, aperture);
        }

        ReportFocus(renderer!, smallest);

        HandleIrisInput();
    }

    // Once per goggle, the first time the iris is closed past a stop: whether his near focus is
    // running, so an iris that only dims says why.
    private static int _reportedRenderer;

    private static void ReportFocus(Component renderer, float smallest)
    {
        if (smallest > 0.71f || renderer.GetInstanceID() == _reportedRenderer) { return; }

        _reportedRenderer = renderer.GetInstanceID();

        var report = BorkelNvg.DescribeNearFocus(renderer, smallest);

        if (report != null) { CagLog.Info($"[WTT-CAG] Tarsier iris: {report}"); }
    }

    private static NightVisionEffect? HeadNightVision()
    {
        var manager = CameraManager.Instance;

        if (manager == null) { return null; }

        var nightVision = manager.NightVision;

        return nightVision ? nightVision : null;
    }

    // Hold the iris key and scroll: up opens, down closes. Every iris on the goggle turns together.
    private static void HandleIrisInput()
    {
        var key = KeyboardConfigSection.IrisKey;

        if (key == null || !key.Value.IsPressed()) { return; }

        var scroll = Input.mouseScrollDelta.y;

        if (Mathf.Approximately(scroll, 0f)) { return; }

        var step = NightVisionConfigSection.IrisStepStops?.Value ?? 1f / 3f;
        var max = MaxStops();
        var changed = false;

        for (var i = 0; i < TubeAccessories.MaxTubes; i++)
        {
            if (!TubeAccessories.Tarsier[i]) { continue; }

            var next = Mathf.Clamp(Stops[i] - Mathf.Sign(scroll) * step, 0f, max);

            if (Mathf.Approximately(next, Stops[i])) { continue; }

            Stops[i] = next;
            changed = true;
        }

        if (changed)
        {
            var first = FirstTarsier();
            CagLog.Info($"[WTT-CAG] Tarsier iris: {Stops[first]:F1} stops closed ({Transmission(first) * 100f:F1}% light, {Mathf.Sqrt(Transmission(first)) * 100f:F0}% open).");
        }
    }

    // The fully closed iris still leaves a pinhole, MinOpening of the full diameter.
    private static float MaxStops()
    {
        var minOpening = Mathf.Clamp(NightVisionConfigSection.IrisMinOpening?.Value ?? 0.04f, 0.005f, 1f);
        return -2f * Mathf.Log(minOpening, 2f);
    }

    // Light through the iris goes with its open area: half the diameter is a quarter of the light (2 stops).
    private static float Transmission(int tube)
    {
        return TubeAccessories.Tarsier[tube] ? Mathf.Pow(2f, -Stops[tube]) : 1f;
    }

    private static int FirstTarsier()
    {
        for (var i = 0; i < TubeAccessories.MaxTubes; i++)
        {
            if (TubeAccessories.Tarsier[i]) { return i; }
        }

        return 0;
    }

    private void OnEnable()
    {
        _camera = GetComponent<Camera>();

        var material = ThermalAssets.TubeOpticsMaterial;

        if (!_camera || !material)
        {
            enabled = false;
            return;
        }

        _buffer = new CommandBuffer { name = "WTT-CAG Tube Optics" };
        _buffer.Blit(Texture2D.whiteTexture, BuiltinRenderTextureType.CameraTarget, material, 0);
        _camera.AddCommandBuffer(Event, _buffer);
    }

    private void OnDisable()
    {
        if (_buffer != null)
        {
            if (_camera) { _camera!.RemoveCommandBuffer(Event, _buffer); }

            _buffer.Release();
            _buffer = null;
        }
    }

    private void OnDestroy()
    {
        if (_instance == this) { _instance = null; }
    }

    private void OnPreRender()
    {
        var material = ThermalAssets.TubeOpticsMaterial;

        if (!material || !_camera) { return; }

        // No tubes uploaded = transmission 1 everywhere: when Borkel isn't drawing this goggle (or
        // hasn't drawn yet), the pass leaves the frame as it is.
        var borkel = BorkelNvg.ActiveRenderer(_camera!);
        var tubeCount = borkel ? BorkelNvg.TryGetTubes(borkel!, _camera!, _tubes) : 0;
        var iris = Vector4.one;

        for (var i = 0; i < BorkelNvg.MaxTubes; i++)
        {
            var tube = _tubes[i];
            _tubeUpload[i] = tubeCount > 0 && tube.Enabled ? new Vector4(tube.Center.x, tube.Center.y, tube.Radius, 1f) : Vector4.zero;
            iris[i] = Transmission(i);
        }

        material!.SetVectorArray(TubeId, _tubeUpload);
        material.SetVector(IrisId, iris);
        material.SetFloat(AspectId, _camera!.pixelHeight > 0 ? (float)_camera.pixelWidth / _camera.pixelHeight : 16f / 9f);
        material.SetFloat(SoftId, TubeSoftness);
    }
}
