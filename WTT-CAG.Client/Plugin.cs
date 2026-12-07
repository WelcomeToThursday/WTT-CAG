using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT.CameraControl;
using Il2CppInterop.Runtime.Injection;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.Thermals.Bodies;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Holosun;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Patches.PlayerPatches;
using WTT_CAG.Client.Patches.ThermalVisionPatches;

namespace WTT_CAG.Client;

[BepInDependency("com.sptushonka.core")]
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BasePlugin
{
    private const string ThermalBundleName = "thermaltraceoverlay.bundle";
    private const string HudBundleName = "thermalhud.bundle";

    internal static ManualLogSource? logger;
    private static readonly string PluginFolder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;

    // Kept open after startup so device overlay textures can be loaded by name later.
    internal static AssetBundle? Bundle;

    public override void Load()
    {
        logger = Log;

        new KeyboardConfigSection().Init(Config);
        new ThermalConfigSection().Init(Config);

        // The thermal patches do nothing without their shaders, so they are only enabled once the
        // bundle has loaded. A missing bundle does not stop the rest of the plugin.
        if (LoadThermalAssets())
        {
            ClassInjector.RegisterTypeInIl2Cpp<CorpseCooling>();
            ClassInjector.RegisterTypeInIl2Cpp<HolosunThermalOptic>();
            ClassInjector.RegisterTypeInIl2Cpp<FusionThermalHud>();
            ClassInjector.RegisterTypeInIl2Cpp<FusionThermalOverlay>();
            ClassInjector.RegisterTypeInIl2Cpp<FusionThermalOverlayCamera>();
            ClassInjector.RegisterTypeInIl2Cpp<FusionThermalZoneCamera>();
            ClassInjector.RegisterTypeInIl2Cpp<FusionThermalController>();
            AddComponent<ThermalUpdater>();

            EnablePatch(new SetMaterialPropertiesPatch());
            EnablePatch(new PlayerOnDeadPatch());
        }
    }

    private static bool LoadThermalAssets()
    {
        var bundlePath = Path.Combine(PluginFolder, ThermalBundleName);

        if (!File.Exists(bundlePath))
        {
            logger!.LogError($"[WTT-CAG] {ThermalBundleName} not found. Expected: {bundlePath}");
            return false;
        }

        Bundle = AssetBundle.LoadFromFile(bundlePath);

        if (!Bundle)
        {
            logger!.LogError($"[WTT-CAG] Found {ThermalBundleName} but Unity failed to load it. Check it was built for the correct Unity version.");
            return false;
        }

        ThermalAssets.Load(Bundle!);

        LoadHudBundle();

        return true;
    }

    // The HUD bundle is optional. Without it the goggles work, just with no HUD.
    private static void LoadHudBundle()
    {
        var bundlePath = Path.Combine(PluginFolder, HudBundleName);

        if (!File.Exists(bundlePath))
        {
            logger!.LogWarning($"[WTT-CAG] {HudBundleName} not found - goggles will have no HUD. Expected: {bundlePath}");
            return;
        }

        ThermalAssets.HudBundle = AssetBundle.LoadFromFile(bundlePath);

        if (!ThermalAssets.HudBundle)
        {
            logger!.LogError($"[WTT-CAG] Found {HudBundleName} but Unity failed to load it. Check it was built for the correct Unity version.");
            return;
        }

        CagLog.Info($"[WTT-CAG] Loaded {HudBundleName}.");
    }

    private static void EnablePatch(ModulePatch patch)
    {
        try
        {
            patch.Enable();
            CagLog.Debug($"[WTT-CAG] Enabled {patch.GetType().Name}.");
        }
        catch (Exception e)
        {
            logger!.LogError($"[WTT-CAG] Failed to enable {patch.GetType().Name}: {e}");
        }
    }
}

internal sealed class ThermalUpdater(IntPtr pointer) : MonoBehaviour(pointer)
{
    private Camera? _fusionHost;
    private FusionThermalController? _fusionController;

    private void Update()
    {
        ThermalDeviceProfiles.RefreshActive();

        if (KeyboardConfigSection.ThermalModeKey?.Value.IsDown() == true) { FusionThermalState.CycleMode(); }
        if (KeyboardConfigSection.ThermalZoomKey?.Value.IsDown() == true) { FusionThermalState.CycleZoom(); }

        UpdateFusionHost();
    }

    private void UpdateFusionHost()
    {
        var manager = ThermalDeviceProfiles.Active != null && ThermalAssets.FusionMaterial && CameraManager.Exist
            ? CameraManager.Instance
            : null;
        var host = manager?.Camera;

        if (_fusionController && host == _fusionHost) { return; }

        if (_fusionController)
        {
            _fusionController!.enabled = false;
            Destroy(_fusionController);
        }
        _fusionController = null;
        _fusionHost = host;

        if (!host || !host!.isActiveAndEnabled) { return; }

        // The RenderStack camera exposes its effects through the same interface as the legacy camera.
        var effects = manager!.EffectsController;
        var nightVision = effects?.NightVision;
        if (nightVision == null || !nightVision.On) { return; }

        var renderStackManager = manager.TryCast<CameraManagerRs>();
        var renderer = renderStackManager?._renderStack?.FindRenderer(host);
        if (renderStackManager != null && !renderer?._imageEffects?._injectionPoint) { return; }

        _fusionController = host.gameObject.AddComponent<FusionThermalController>();
        _fusionController.Initialize(host, nightVision, effects!.ThermalVision, renderer);
    }
}
