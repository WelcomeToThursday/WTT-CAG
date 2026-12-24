using System;
using EFT.CameraControl;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Holosun;

// The DRS's on-screen display, laid out as in its manual. Drawn into the sight's picture by the sight's shader, and
// rendered only when something on it changes.
internal sealed class HolosunHud(string prefabName, Func<string> zoom)
{
    private static readonly Vector2Int Pixels = new(1024, 768);

    public static readonly HolosunHud Thermal = new("HolosunHud", () => HolosunThermalOptic.ZoomLabel);
    public static readonly HolosunHud NightVision = new("HolosunNvHud", () => HolosunNightVision.ZoomLabel);

    // Both sights' displays.
    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> Opacity = new() { Default = 0.9f };
    public static readonly ThermalSetting<float> Scale = new() { Default = 1f };
    public static readonly ThermalSetting<float> OffsetX = new() { Default = 0f };
    public static readonly ThermalSetting<float> OffsetY = new() { Default = 0f };

    private static readonly int HudTex = Shader.PropertyToID("_HudTex");
    private static readonly int HudOpacity = Shader.PropertyToID("_HudOpacity");

    private FusionThermalHud? _hud;
    private bool _failed;

    // Every frame the sight is drawn.
    public void Apply(Material material)
    {
        var show = Enabled.Value && !_failed;

        if (show && !_hud)
        {
            var host = CameraManager.Instance?.Camera;

            if (host)
            {
                _hud = FusionThermalHud.CreateDisplay(prefabName, host!, Pixels, () => "", zoom, OffsetX, OffsetY, Scale);
                _failed = !_hud;
            }
        }

        show = show && _hud && _hud!.Texture;

        if (_hud) { _hud!.SetVisible(show); }
        if (show) { material.SetTexture(HudTex, _hud!.Texture); }

        material.SetFloat(HudOpacity, show ? Opacity.Value : 0f);
    }

    public void Hide()
    {
        if (_hud) { _hud!.SetVisible(false); }
    }
}
