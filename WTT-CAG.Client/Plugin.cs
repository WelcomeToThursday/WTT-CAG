using System.Collections.Generic;
using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Configuration;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Content.HelmetAccessories;
using WTT_CAG.Client.Content.Goggles;
using WTT_CAG.Client.Content.Ground;
using WTT_CAG.Client.Core.Compat;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Content.Thermals.Holosun;
using WTT_CAG.Client.Content.Thermals.Simulation;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.HelmetAccessories;
using WTT_CAG.Client.Core.Thermal;
using WTT_CAG.Client.Patches.ClothingPatches;
using WTT_CAG.Client.Patches.HelmetAccessoryPatches;
using WTT_CAG.Client.Patches.NightVisionPatches;
using WTT_CAG.Client.Patches.PlayerPatches;
using WTT_CAG.Client.Patches.InventoryPatches;
using WTT_CAG.Client.Patches.SkyPatches;
using WTT_CAG.Client.Patches.ThermalPatches;
using WTT_CAG.Client.Patches.ThermalVisionPatches;

namespace WTT_CAG.Client;

[BepInPlugin(PluginConstants.Guid, PluginConstants.Name, PluginConstants.Version)]
[BepInIncompatibility("com.lennoxp90.coti")]
// Loads after Borkel's Realistic NVGs when it is installed, so BorkelNvg.Check() can find it.
[BepInDependency(BorkelNvg.Guid, BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BaseUnityPlugin
{
    private const string ThermalBundleName = "ThermalTraceOverlay.bundle";
    private const string HudBundleName = "thermalhud.bundle";

    internal static ManualLogSource? logger;
    private static ConfigFile? _configFile;
    internal static string? PluginFolder;

    // Kept open after startup so device overlay textures can be loaded by name later.
    internal static AssetBundle? Bundle;

    private void Awake()
    {
        logger = Logger;
        _configFile = Config;
        PluginFolder = Path.GetDirectoryName(Info.Location);

        // An exception escaping Awake is not reliably logged, and it silently stops every patch below
        // from being enabled, so it is caught and written out here.
        try
        {
            Startup();
        }
        catch (Exception e)
        {
            logger!.LogError($"[WTT-CAG] Startup failed - the mod is not running: {e}");
        }
    }

    private void Startup()
    {

        // Before any config is bound: the Tarsier key and settings only exist when Borkel's NVGs is here.
        BorkelNvg.Check();

        new KeyboardConfigSection().Init(Config);
        new ThermalConfigSection().Init(Config);
        new NightVisionConfigSection().Init(Config);
        new WorldConfigSection().Init(Config);

        // The thermal patches do nothing without their shaders, so they are only enabled once the
        // bundle has loaded. A missing bundle does not stop the rest of the plugin.
        if (LoadThermalAssets())
        {
            EnablePatch(new SetMaterialPropertiesPatch());
            EnablePatch(new OnPreCullPatch());
            EnablePatch(new PlayerOnDeadPatch());
            EnablePatch(new EmitBloodOnEnvironmentPatch());
            EnablePatch(new EmitBleedingPatch());
            EnablePatch(new PlayHitEffectPatch());
            EnablePatch(new PlayStepSoundPatch());
            EnablePatch(new SprintStepSoundPatch());
            FootprintDecals.Install();

            // The thermal model: every ThermalVision renders this mod's heat image instead of the game's.
            EnablePatch(new ThermalVisionPreCullPatch());
            EnablePatch(new ThermalVisionPostRenderPatch());
            EnablePatch(new ThermalVisionDisablePatch());
            EnablePatch(new HolosunAimFovPatch());
            EnablePatch(new PlayerBodySetSkinPatch());
            EnablePatch(new BodyGearOnPatch());
            EnablePatch(new BodyGearOffPatch());
            EnablePatch(new HotObjectAwakePatch());
        }

        // The sun's seasonal path needs nothing from the bundle.
        EnablePatch(new RealSunPatch());

        EnablePatch(new NeckStrainTurnPatch());
        EnablePatch(new AimGunSidePatch());
        EnablePatch(new InventoryScreenClosePatch());

        // Clothing icons: vanilla's renderer jams for the session if the clothing screen closes mid-batch.
        EnablePatch(new ClothingIconRenderPatch());

        EnableHelmetAccessories();
    }

    // Independent of the thermal assets. Each patch fails inert on its own if its target is missing
    // in this game build; the log names it.
    private void EnableHelmetAccessories()
    {
        AccessoryPoseStore.Load(BepInEx.Paths.ConfigPath);
        AccessoryPoseStore.Changed += HelmetAccessoryFitter.OnPoseChanged;

        // Fitting: every build.
        EnablePatch(new HelmetSlotBonePatch());
        EnablePatch(new SlotViewInsertItemPatch());
        EnablePatch(new SlotViewRemoveItemPatch());
        EnablePatch(new PlayerBodyCreateAndParentPatch());
        EnablePatch(new ObservedModChangePatch());
        EnablePatch(new WeaponPreviewPositionPatch());
        EnablePatch(new HelmetIconPosePatch());
        EnablePatch(new HelmetIconHashPatch());

        // The strobe on a helmet.
        EnablePatch(new HelmetStrobeUpdatePatch());
        EnablePatch(new HelmetStrobeOwnViewPatch());
        EnablePatch(new HelmetStrobeSwitchPatch());

        // Editing: debug builds only (BuildFlags.HelmetAccessoryEditing).
        if (!BuildFlags.HelmetAccessoryEditing) { return; }

        EnablePatch(new WeaponPreviewRotatePatch());
        EnablePatch(new WeaponPreviewZoomPatch());
        EnablePatch(new ItemSpecificationPanelShowPatch());
        EnablePatch(new ItemSpecificationPanelClosePatch());

        HelmetAccessoryEditor.Install(gameObject);
    }

    private void Update()
    {
        ThermalDeviceProfiles.RefreshActive();
        ThermalShadowCascades.RestoreIfLeft();

        // Only with Borkel's NVGs installed, and once the bundle loaded.
        if (BorkelNvg.Available && Bundle) { TubeOptics.Tick(); }
        if (BorkelNvg.Available) { GoggleGeometry.Tick(); }

        AimView.Tick();
        NeckStrain.Tick();
        HolosunNightVision.Tick();
        Footprints.Tick();

        if (KeyboardConfigSection.ThermalModeKey?.Value.IsDown() == true) { FusionThermalState.CycleMode(); }
        if (KeyboardConfigSection.ThermalZoomKey?.Value.IsDown() == true) { FusionThermalState.CycleZoom(); }
        if (KeyboardConfigSection.StrobeKey?.Value.IsDown() == true) { HelmetStrobe.Switch(false); }
        if (KeyboardConfigSection.StrobeModeKey?.Value.IsDown() == true) { HelmetStrobe.Switch(true); }
        // Null unless the debug build bound it.
        if (KeyboardConfigSection.HeatProbeKey?.Value.IsDown() == true) { ThermalHeatProbe.Probe(); }
        // Null unless BuildFlags.HelmetAccessoryEditing bound it.
        if (KeyboardConfigSection.HelmetAccessoryEditKey?.Value.IsDown() == true) { HelmetAccessoryEditor.Toggle(); }
    }

    private static bool LoadThermalAssets()
    {
        var bundlePath = Path.Combine(PluginFolder!, ThermalBundleName);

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
        var bundlePath = Path.Combine(PluginFolder!, HudBundleName);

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
