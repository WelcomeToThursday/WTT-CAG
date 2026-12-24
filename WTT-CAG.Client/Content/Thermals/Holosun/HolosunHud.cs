using EFT.CameraControl;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Content.Thermals.Fusion;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Thermals.Holosun;

// The Holosun's on-screen display: the HolosunHud prefab in thermalhud.bundle, drawn into the sight's
// picture by ThermalTraceOverlay. The sight's screen is 1024 x 768, so the prefab's canvas is 1440 x 1080
// units. Shown in the thermal modes; the red dot mode has the display off.
//
// Built the first time the sight is aimed in a raid and kept after that. It only renders when something
// on it changes, and not at all while the sight isn't aimed.
internal static class HolosunHud
{
    private const string PrefabName = "HolosunHud";
    private static readonly Vector2Int Pixels = new(1024, 768);

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> Opacity = new() { Default = 0.9f };
    public static readonly ThermalSetting<float> Scale = new() { Default = 1f };
    public static readonly ThermalSetting<float> OffsetX = new() { Default = 0f };
    public static readonly ThermalSetting<float> OffsetY = new() { Default = 0f };

    private static readonly int HudTex = Shader.PropertyToID("_HudTex");
    private static readonly int HudOpacity = Shader.PropertyToID("_HudOpacity");

    private static FusionThermalHud? _hud;
    private static bool _failed;

    private static string ModeLabel() => HolosunThermalOptic.ScopeMode switch
    {
        0 => "HIGHLIGHT",
        1 => "THERMAL",
        2 => "OUTLINE",
        _ => "",
    };

    // Every frame the sight is drawn.
    public static void Apply(Material material)
    {
        var show = Enabled.Value && !_failed;

        if (show && !_hud)
        {
            var host = CameraManager.Instance?.Camera;

            if (host)
            {
                _hud = FusionThermalHud.CreateDisplay(PrefabName, host!, Pixels, ModeLabel, () => "1X", OffsetX, OffsetY, Scale);
                _failed = !_hud;
            }
        }

        show = show && _hud && _hud!.Texture;

        if (_hud) { _hud!.SetVisible(show); }
        if (show) { material.SetTexture(HudTex, _hud!.Texture); }

        material.SetFloat(HudOpacity, show ? Opacity.Value : 0f);
    }

    public static void Hide()
    {
        if (_hud) { _hud!.SetVisible(false); }
    }
}
