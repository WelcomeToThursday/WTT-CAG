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

// Neck load (Nm) = 9.81 x the sum of weight x distance ahead of the neck; a rear battery pack counts the other way.
// What pulls on the front of the helmet slows looking a little; a counterweight cancels that. Strain builds while the
// goggle is down: slower still from 0.3, a warning at 0.5, the game's head pain from 0.8 until it is back under 0.6.
internal static class NeckStrain
{
    private const float Gravity = 9.81f;

    // Metres ahead of the neck's pivot.
    private const float GoggleDownLever = 0.19f;
    // Goggles that sit closer to the face than a straight tube does.
    private static readonly Dictionary<string, float> CloseLevers = new()
    {
        ["6b2593ad6b2ffc768a547048"] = 0.11f,   // PVS-21: folded optics, under 8 cm deep
    };

    // Real weight where the game's is well off, kg.
    private static readonly Dictionary<string, float> RealWeights = new()
    {
        ["57235b6f24597759bf5a30f1"] = 0.36f,   // PVS-14
    };

    private const float TubeAccessoryLever = 0.25f;
    private const float MountLever = 0.13f;

    // Flipped up, all of it sits above the brow.
    private const float GoggleUpLever = 0.09f;
    private const float MountUpLever = 0.09f;
    private const float HelmetLever = 0.02f;

    // On the back of the helmet, behind the neck's pivot.
    private const float RearPackLever = -0.14f;

    // Goggles whose batteries sit in a pack on the back of the helmet, and the pack's share of their weight
    // (the item weighs both together). Estimates.
    private static readonly Dictionary<string, float> RearPacks = new()
    {
        ["5c0558060db834001b735271"] = 0.22f,   // GPNVG-18
        ["6aece3759b55c16086112d9e"] = 0.22f,   // F-PANO
        ["67506ca81f18589016006aa6"] = 0.35f,   // PNV-57E: a steel battery box
    };

    // Of those, the ones whose pack balances the goggle and its mount: they turn like a bare helmet.
    private static readonly HashSet<string> Balanced = ["5c0558060db834001b735271", "6aece3759b55c16086112d9e"];

    // Counterweights for the back of the helmet. One balances the goggle and its mount, as a battery pack does.
    private static readonly HashSet<string> Counterweights =
    [
        "6b2f1a7c94d3e05b68c2a917", // Shaw Concepts BRAIN pouch, with weights
        "6b2ff1a3c05d7e4b92681fa5"  // PVS-31A battery pack
    ];

    // A load the neck holds without tiring, and one that takes FullMinutes to reach full strain (about a
    // GPNVG-18 on its mount, on a helmet).
    private const float FreeLoad = 0.5f;
    private const float ReferenceLoad = 2.05f;
    private const float FullMinutes = 20f;
    private const float LoadPower = 1.3f;
    private const float FastestRate = 2f;

    private const float RecoverMinutesUp = 8f;
    private const float RecoverMinutesOff = 5f;

    // Look speed lost per newton metre on the front of the helmet (the helmet itself doesn't count), what is free,
    // and the least that is left. A balanced helmet has less to spare: the counterweight has to be turned too.
    private const float SlowdownPerPull = 0.14f;
    private const float FreePull = 0.87f;
    private const float FreePullBalanced = 0.3f;
    private const float SlowestByPull = 0.75f;

    private const float SlowFrom = 0.3f;
    private const float SlowestTurn = 0.9f;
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
    private static float _slowdown;     // share of look speed lost, goggle down
    private static float _slowdownUp;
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
        return _hinge == null ? 1f : Mathf.Max(1f - (_hinge.On ? _slowdown : _slowdownUp) * LookSlowdown.Value, SlowestByPull);
    }

    private static float Slowdown(float pull, bool balanced)
    {
        return Mathf.Max(pull * Gravity - (balanced ? FreePullBalanced : FreePull), 0f) * SlowdownPerPull;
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
        _load = _loadUp = _slowdown = _slowdownUp = 0f;
        _strain = 0f;
        _sore = _aching = false;
        TurnFactor = 1f;
    }

    // ── What is on the head ─────────────────────────────────────────────────

    private static void ReadGear(Player player)
    {
        _hinge = null;
        _load = _loadUp = _slowdown = _slowdownUp = 0f;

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
        var pull = 0f;
        var pullUp = 0f;
        var balanced = Balanced.Contains(goggle.StringTemplateId);

        foreach (var item in helmet.GetAllItems()) { balanced |= Counterweights.Contains(item.StringTemplateId); }

        foreach (var item in helmet.GetAllItems())
        {
            var weight = RealWeights.TryGetValue(item.StringTemplateId, out var real) ? real : item.Template.Weight;

            if (Counterweights.Contains(item.StringTemplateId))
            {
                moment += weight * RearPackLever;
                momentUp += weight * RearPackLever;
                continue;
            }

            var ownPack = 0f;

            if (item == goggle && RearPacks.TryGetValue(item.StringTemplateId, out var share))
            {
                ownPack = weight * share * RearPackLever;
                weight *= 1f - share;
            }

            var down = weight * Lever(item, goggle, onGoggle, mounts) + ownPack;
            var up = weight * (onGoggle.Contains(item) ? GoggleUpLever : mounts.Contains(item) ? MountUpLever : HelmetLever) + ownPack;

            moment += down;
            momentUp += up;

            // The helmet and what is on it turn at the game's own speed, and so does what a pack balances.
            if (!onGoggle.Contains(item) && !mounts.Contains(item)) { continue; }
            if (balanced && (item == goggle || mounts.Contains(item))) { continue; }

            pull += down;
            pullUp += up;
        }

        _load = moment * Gravity;
        _loadUp = momentUp * Gravity;
        _slowdown = Slowdown(pull, balanced);
        _slowdownUp = Slowdown(pullUp, balanced);

        CagLog.Info($"[WTT-CAG] Neck load with the goggle down: {_load:F2} N m, full strain in about {FullMinutes / Mathf.Max(BuildRate(_load) * Speed.Value, 0.01f):F0} min. Look speed {1f - _slowdown:P0} down, {1f - _slowdownUp:P0} up{(balanced ? " (counterweighted)" : "")}.");
    }

    private static float Lever(Item item, Item goggle, HashSet<Item> onGoggle, HashSet<Item> mounts)
    {
        if (item == goggle) { return CloseLevers.TryGetValue(item.StringTemplateId, out var close) ? close : GoggleDownLever; }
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
