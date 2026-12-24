using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.Thermal;

namespace WTT_CAG.Client.Content.Goggles;

// Neck strain from what hangs off the front of your helmet. A goggle isn't heavy, but it sits well ahead
// of the neck, which has to hold it up the whole time it is down:
//
//   load (newton metres) = 9.81 x the sum of each item's weight x how far ahead of the neck it sits
//
// so an ECOTI on the end of a tube costs more than its weight says, and flipping the goggle up brings it
// back over the head. A counterweight on the back of the helmet will be the same sum with a negative
// distance: give it a lever in Lever() and it takes load off.
//
//   Look speed  drops with the load the moment the goggle is down: the neck has to start and stop that
//               weight, a hand's width in front of it, on every turn. Less with it flipped up.
//   Strain 0-1 builds while the goggle is down, faster the bigger the load, and fades with it up or off.
//   From 0.3    the head turns more slowly still, down to another quarter less at 1.
//   At 0.5      a message says your neck is getting sore.
//   From 0.8    the game's own head pain, until it is back under 0.6. Painkillers work on it as usual.
//
// What is on the head is read again only when your gear can have changed (InventoryWatch). The strain is
// one small sum a second.
internal static class NeckStrain
{
    private const float Gravity = 9.81f;

    // Metres ahead of the neck's pivot.
    private const float GoggleDownLever = 0.19f;
    private const float TubeAccessoryLever = 0.25f;
    private const float MountLever = 0.13f;

    // Flipped up, all of it sits above the brow.
    private const float GoggleUpLever = 0.09f;
    private const float MountUpLever = 0.09f;
    private const float HelmetLever = 0.02f;

    // A load the neck holds without tiring, and one that takes FullMinutes to reach full strain (about a
    // GPNVG-18 on its mount, on a helmet).
    private const float FreeLoad = 0.5f;
    private const float ReferenceLoad = 2.05f;
    private const float FullMinutes = 20f;
    private const float LoadPower = 1.3f;
    private const float FastestRate = 2f;

    private const float RecoverMinutesUp = 8f;
    private const float RecoverMinutesOff = 5f;

    // Look speed lost per newton metre over the free load, and the least that is left.
    private const float SlowdownPerLoad = 0.22f;
    private const float SlowestByLoad = 0.4f;

    private const float SlowFrom = 0.3f;
    private const float SlowestTurn = 0.75f;
    private const float SoreAt = 0.5f;
    private const float PainAt = 0.8f;
    private const float PainUntil = 0.6f;
    private const float PainSeconds = 25f;
    private const float PainFadeSeconds = 10f;

    private const float StepSeconds = 1f;

    public static readonly ThermalSetting<bool> Enabled = new() { Default = true };
    public static readonly ThermalSetting<float> Speed = new() { Default = 1f };
    public static readonly ThermalSetting<float> LookSlowdown = new() { Default = 1f };

    private static Player? _player;
    private static TogglableComponent? _hinge;
    private static float _load;
    private static float _loadUp;
    private static int _readAt = -1;
    private static float _nextStep;
    private static float _lastStep;
    private static float _strain;
    private static bool _sore;
    private static bool _aching;

    // Multiplies how fast you turn. 1 with nothing on the front of the helmet.
    public static float TurnFactor { get; private set; } = 1f;

    // Called from Plugin.Update.
    public static void Tick()
    {
        if (Time.time < _nextStep && Time.time >= _lastStep) { return; }

        var dt = Mathf.Clamp(Time.time - _lastStep, 0f, 5f);
        _lastStep = Time.time;
        _nextStep = Time.time + StepSeconds;

        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        if (player != _player) { Reset(player); }

        if (player == null || !player || player is HideoutPlayer || !Enabled.Value)
        {
            if (_strain > 0f) { Reset(player); }
            return;
        }

        var version = InventoryWatch.Version;

        if (version != _readAt)
        {
            _readAt = version;
            ReadGear(player);
        }

        var minutes = dt / 60f * Mathf.Max(Speed.Value, 0f);

        if (_hinge == null) { _strain -= minutes / RecoverMinutesOff; }
        else if (!_hinge.On) { _strain -= minutes / RecoverMinutesUp; }
        else { _strain += minutes * BuildRate(_load) / FullMinutes; }

        _strain = Mathf.Clamp01(_strain);
        TurnFactor = LoadFactor() * Mathf.Lerp(1f, SlowestTurn, Mathf.InverseLerp(SlowFrom, 1f, _strain));

        Warn();
        Ache(player);
    }

    private static float LoadFactor()
    {
        if (_hinge == null) { return 1f; }

        return LoadFactor(_hinge.On ? _load : _loadUp);
    }

    private static float LoadFactor(float load)
    {
        return Mathf.Max(1f - Mathf.Max(load - FreeLoad, 0f) * SlowdownPerLoad * LookSlowdown.Value, SlowestByLoad);
    }

    private static float BuildRate(float load)
    {
        return Mathf.Min(Mathf.Pow(Mathf.Max(load - FreeLoad, 0f) / (ReferenceLoad - FreeLoad), LoadPower), FastestRate);
    }

    private static void Reset(Player? player)
    {
        _player = player;
        _readAt = -1;
        _hinge = null;
        _load = _loadUp = 0f;
        _strain = 0f;
        _sore = _aching = false;
        TurnFactor = 1f;
    }

    // ── What is on the head ─────────────────────────────────────────────────

    private static void ReadGear(Player player)
    {
        _hinge = null;
        _load = _loadUp = 0f;

        var helmet = player.Equipment?.GetSlot(EquipmentSlot.Headwear)?.ContainedItem;

        if (helmet == null) { return; }

        // The goggle: the first item with a night or thermal vision of its own. Parents come before what is
        // mounted on them, so an ECOTI (also one, to the game) is never taken for it.
        Item? goggle = null;

        foreach (var item in helmet.GetAllItems())
        {
            var hinge = item.GetItemComponent<NightVisionComponent>()?.Togglable ?? item.GetItemComponent<ThermalVisionComponent>()?.Togglable;

            if (hinge == null) { continue; }

            goggle = item;
            _hinge = hinge;
            break;
        }

        if (goggle == null) { return; }

        var onGoggle = new HashSet<Item>(goggle.GetAllItems());
        var mounts = new HashSet<Item>();

        for (var parent = goggle.CurrentAddress?.Container?.ParentItem; parent != null && parent != helmet; parent = parent.CurrentAddress?.Container?.ParentItem)
        {
            mounts.Add(parent);
        }

        var moment = 0f;
        var momentUp = 0f;

        foreach (var item in helmet.GetAllItems())
        {
            moment += item.Template.Weight * Lever(item, goggle, onGoggle, mounts);
            momentUp += item.Template.Weight * (onGoggle.Contains(item) ? GoggleUpLever : mounts.Contains(item) ? MountUpLever : HelmetLever);
        }

        _load = moment * Gravity;
        _loadUp = momentUp * Gravity;

        CagLog.Info($"[WTT-CAG] Neck load with the goggle down: {_load:F2} N m, full strain in about {FullMinutes / Mathf.Max(BuildRate(_load) * Speed.Value, 0.01f):F0} min. Look speed {LoadFactor(_load):P0} down, {LoadFactor(_loadUp):P0} up.");
    }

    private static float Lever(Item item, Item goggle, HashSet<Item> onGoggle, HashSet<Item> mounts)
    {
        if (item == goggle) { return GoggleDownLever; }
        if (onGoggle.Contains(item)) { return TubeAccessoryLever; }

        return mounts.Contains(item) ? MountLever : HelmetLever;
    }

    // ── What you notice ─────────────────────────────────────────────────────

    private static void Warn()
    {
        if (_strain >= SoreAt && !_sore)
        {
            _sore = true;
            NotificationManager.DisplayMessageNotification("Your neck is getting sore from the goggles. Flip them up for a while to rest it.");
        }
        else if (_strain < SoreAt * 0.7f)
        {
            _sore = false;
        }
    }

    private static void Ache(Player player)
    {
        if (_strain >= PainAt && !_aching)
        {
            _aching = true;
            NotificationManager.DisplayWarningNotification("Your neck hurts from the weight of the goggles.");
        }
        else if (_strain < PainUntil)
        {
            _aching = false;
        }

        if (!_aching) { return; }

        var health = player.ActiveHealthController;

        // One at a time, topped up when the last has run out; a wound's own pain is left to it.
        if (health == null || health.FindActiveEffect<IPain>(EBodyPart.Head) != null) { return; }

        health.DoPain(EBodyPart.Head, 0f, PainSeconds, PainFadeSeconds);
    }
}
