using System;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals;
using WTT_CAG.Client.Core.Compat;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Goggles;

// What the goggles do while aiming. The other eye's thermal dims, and on the goggles listed here the gun comes up in
// one eye's tube instead of the middle: the body turns and the view stays put (AimGunSidePatch), so the sights stay
// lined up and shots go where they point.
internal static class AimView
{
    public sealed class Side(string templateId, string name, float shift)
    {
        public readonly string TemplateId = templateId;
        public readonly string Name = name;

        // Where the sights come up, in screen heights: right of the middle, negative for left.
        public readonly ThermalSetting<float> Shift = new() { Default = shift };
    }

    // Goggles the gun is brought to one side for. Add one per line: item id, name, where. 0.22 is the middle of the
    // right tube of a two-tube view, -0.22 of the left.
    public static readonly Side[] Sides =
    [
        new("6af8bebd979735ba4efe9805", "SkeetIR + PVS-14", 0.22f),
    ];

    private const float SettleSeconds = 0.12f;

    // Brightness of the other eye's thermal while aiming, against not aiming.
    public static readonly ThermalSetting<float> OtherEyeLight = new() { Default = 0.4f };

    // Debug: slide the goggle view over the gun instead of bringing the gun over (needs Borkel's external API).
    public static readonly ThermalSetting<bool> SlideInstead = new() { Default = false };

    private static readonly object Owner = new();

    private static Component? _renderer;
    private static Player? _player;
    private static float _speed;
    private static float _side;

    // 0 not aiming to 1 aiming.
    public static float Blend { get; private set; }

    // How far the goggle view is slid this frame, in screen heights; negative is left. 0 unless SlideInstead is on.
    public static float Slide { get; private set; }

    // Degrees the body is turned right of the view.
    public static float BodyYaw { get; private set; }

    // Called from Plugin.Update.
    public static void Tick()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        if (player != _player)
        {
            _player = player;
            _speed = Blend = BodyYaw = 0f;
        }

        var aiming = false;

        if (player != null && player.ProceduralWeaponAnimation != null && player.ProceduralWeaponAnimation.IsAiming)
        {
            var goggle = player.NightVisionObserver?.Component;
            var side = goggle?.Togglable?.On == true ? SideFor(goggle.Item.StringTemplateId) : null;

            aiming = side != null || ThermalDeviceProfiles.Active != null;

            // Kept while the blend runs out, so flipping the goggle up mid-aim doesn't jump.
            if (aiming) { _side = side?.Shift.Value ?? 0f; }
        }

        if (!aiming && Blend == 0f) { return; }

        Blend = Mathf.SmoothDamp(Blend, aiming ? 1f : 0f, ref _speed, SettleSeconds);

        if (!aiming && Blend < 0.001f) { Blend = _speed = 0f; }

        var shift = _side * Blend;

        TurnBody(player, SlideInstead.Value ? 0f : shift);

        if (SlideInstead.Value || _renderer) { SlideView(SlideInstead.Value ? -shift : 0f); }
    }

    private static Side? SideFor(string templateId)
    {
        foreach (var side in Sides)
        {
            if (string.Equals(side.TemplateId, templateId, StringComparison.Ordinal)) { return side; }
        }

        return null;
    }

    private static void TurnBody(Player? player, float screenHeights)
    {
        if (screenHeights == 0f && BodyYaw == 0f) { return; }

        var camera = CameraManager.Instance?.Camera;

        if (player == null || player.MovementContext == null || !camera) { return; }

        var wanted = Mathf.Atan(2f * screenHeights * Mathf.Tan(camera!.fieldOfView * 0.5f * Mathf.Deg2Rad)) * Mathf.Rad2Deg;
        var before = player.MovementContext.Rotation;

        player.MovementContext.Rotation = new Vector2(before.x + wanted - BodyYaw, before.y);

        // What it really turned: prone and mounted, the game limits how far you can.
        BodyYaw = screenHeights == 0f ? 0f : BodyYaw + Mathf.DeltaAngle(before.x, player.MovementContext.Rotation.x);
    }

    private static void SlideView(float screenHeights)
    {
        var renderer = screenHeights != 0f && BorkelNvg.GeometryApi ? GoggleGeometry.HeadRenderer() : null;

        if (renderer != _renderer && _renderer) { BorkelNvg.ClearOwner(_renderer, Owner); }

        _renderer = renderer;
        Slide = renderer ? screenHeights : 0f;

        if (renderer) { BorkelNvg.SetViewOffset(renderer!, Owner, new Vector2(Slide, 0f)); }
    }
}
