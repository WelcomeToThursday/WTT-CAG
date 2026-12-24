using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.Visual;
using MultiFlare;
using UnityEngine;

namespace WTT_CAG.Client.Content.HelmetAccessories;

// CORE Survival HEL-STAR 6 (HS-640-01): 60 flashes a minute. The bundle has one child per mode, as every light in the
// game does, and in it what flashes is named "flash". Runs only while the strobe is on.
public class HelmetStrobe : MonoBehaviour
{
    public const string TemplateId = "6b2ff24d81c6a7530e9b4d16";

    private const float Period = 1f;
    private const float Pulse = 0.1f;

    // One per flashing mode. Infrared flares need an owner to raise them: IkLight only ever hides them.
    private readonly List<(GameObject Mode, GameObject Flash, FlareLight? Infrared)> _flashes = [];

    private float _start;

    // Set while the strobe's own keys are doing the switching.
    public static bool OwnKey { get; private set; }

    // The strobe's keys, from Plugin.Update: on or off, and the next mode.
    public static void Switch(bool nextMode)
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        if (!player) { return; }

        OwnKey = true;
        try { player!.SwitchHeadLights(!nextMode, nextMode); }
        finally { OwnKey = false; }
    }

    public static bool Is(TacticalComboVisualController light)
    {
        return light && light.LightMod?.Item?.StringTemplateId == TemplateId;
    }

    public static void Refresh(TacticalComboVisualController controller)
    {
        if (!Is(controller)) { return; }

        if (!controller.TryGetComponent<HelmetStrobe>(out var strobe)) { strobe = controller.gameObject.AddComponent<HelmetStrobe>(); }

        strobe.enabled = controller.LightMod.IsActive;
    }

    private void Awake()
    {
        foreach (Transform mode in transform)
        {
            var flash = mode.name.StartsWith("mode_") ? mode.Find("flash") : null;

            if (!flash) { continue; }

            var infrared = flash!.GetComponentInChildren<IkLight>(true) ? flash.GetComponentInChildren<FlareLight>(true) : null;

            _flashes.Add((mode.gameObject, flash.gameObject, infrared));
        }
    }

    private void OnEnable()
    {
        _start = Time.time;
    }

    private void LateUpdate()
    {
        var on = Mathf.Repeat(Time.time - _start, Period) < Pulse;

        foreach (var (mode, flash, infrared) in _flashes)
        {
            if (!mode.activeSelf) { continue; }
            if (flash.activeSelf != on) { flash.SetActive(on); }
            if (!on || !infrared) { continue; }

            var goggles = CameraManager.Instance?.NightVision;

            infrared!.SetAlpha(goggles && goggles!.On ? 1f : -1f);
        }
    }
}
