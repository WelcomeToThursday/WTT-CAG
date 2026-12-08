using System.Collections.Generic;
using EFT.InventoryLogic;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.HelmetAccessories;

namespace WTT_CAG.Client.Content.HelmetAccessories;

// Lives on a fitted accessory root (the GameObject a ContainerCollectionView.SlotView inserted).
// Holds the stock local pose captured right after the game placed it, so a pose is always applied
// from that base and never stacks. No Update: it only does work when told to.
//
// Pooled roots keep this component across pool trips. Every insert releases it first, and its
// Generation changes on every capture, so a reused root can never be mistaken for the old one.
[DisallowMultipleComponent]
public sealed class FittedAccessory : MonoBehaviour
{
    // Live fitted roots by key, so a Save refreshes only the models bound to that key.
    private static readonly Dictionary<AccessoryPoseKey, List<FittedAccessory>> Live = new();

    public AccessoryPoseKey? Key { get; private set; }
    public Item? Item { get; private set; }
    public int Generation { get; private set; }
    public bool IsCaptured => Key != null;

    private Vector3 _basePosition;
    private Quaternion _baseRotation;
    private bool _skipRotation;
    private bool _registered;

    // Captures the current (stock) local pose as the base. A fresh insert starts from the latest
    // authored base; repeated edits to the same live model keep reusing this capture.
    public void Capture(AccessoryPoseKey key, Item item, bool skipRotation)
    {
        Release(false);

        Key = key;
        Item = item;
        Generation++;
        _basePosition = transform.localPosition;
        _baseRotation = transform.localRotation;
        _skipRotation = skipRotation;

        Register();
    }

    public bool Matches(Item? item) => IsCaptured && ReferenceEquals(Item, item);

    public void Apply(AccessoryPose pose)
    {
        if (!IsCaptured) { return; }

        transform.localPosition = pose.ApplyPosition(_basePosition);

        if (!_skipRotation) { transform.localRotation = pose.ApplyRotation(_baseRotation); }

        AccessoryFitStats.TransformWrites++;
    }

    // Applies the stored pose, or the stock pose when there is none.
    public void ApplyStored()
    {
        if (!IsCaptured) { return; }

        Apply(AccessoryPoseStore.TryGet(Key!, out var pose) ? pose : AccessoryPose.Identity);
    }

    public void RestoreBase()
    {
        if (!IsCaptured) { return; }

        transform.localPosition = _basePosition;
        transform.localRotation = _baseRotation;
        AccessoryFitStats.Restores++;
    }

    // Drops all state. restore: put the stock pose back first (removal); not needed right after a
    // fresh insert, which has already placed the root.
    public void Release(bool restore)
    {
        if (!IsCaptured) { return; }

        if (restore) { RestoreBase(); }

        Unregister();
        Key = null;
        Item = null;
    }

    public bool SkipsRotation => _skipRotation;

    private void Register()
    {
        if (_registered || Key == null) { return; }

        if (!Live.TryGetValue(Key, out var list))
        {
            list = new List<FittedAccessory>(2);
            Live[Key] = list;
        }

        list.Add(this);
        _registered = true;
    }

    private void Unregister()
    {
        if (!_registered || Key == null) { return; }

        if (Live.TryGetValue(Key, out var list))
        {
            list.Remove(this);

            if (list.Count == 0) { Live.Remove(Key); }
        }

        _registered = false;
    }

    // Pool return and preview close deactivate the root: stop being a refresh target, but keep the
    // capture in case the same owner re-enables it. A new insert releases it properly.
    private void OnDisable() => Unregister();

    private void OnEnable()
    {
        if (IsCaptured) { Register(); }
    }

    private void OnDestroy() => Unregister();

    // Reapplies the stored pose to every live root bound to this key (after Save or Reset).
    public static void RefreshKey(AccessoryPoseKey key)
    {
        if (!Live.TryGetValue(key, out var list)) { return; }

        for (var i = list.Count - 1; i >= 0; i--)
        {
            var fitted = list[i];

            if (!fitted)
            {
                list.RemoveAt(i);
                continue;
            }

            fitted.ApplyStored();
        }

        CagLog.Debug($"[WTT-CAG] Helmet accessories: refreshed {list.Count} live model(s) for {key}.");
    }
}
