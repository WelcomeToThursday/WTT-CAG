using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.AssetsManager;
using EFT.InventoryLogic;
using EFT.UI;
using UnityEngine;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.HelmetAccessories;

namespace WTT_CAG.Client.Content.HelmetAccessories;

// Applies saved poses to finished models only: a helmet on a body, another player's changed mod, the inspect
// window and inventory icons. Always from the captured stock pose, so applying twice gives the same result.
public static class HelmetAccessoryFitter
{
    public const string HeadwearSlotId = "Headwear";

    // Reused by every key derivation (main thread only).
    private static readonly List<SlotPathSegment> PathScratch = new(8);

    private static readonly Dictionary<Type, bool> HeadwearTypes = new();
    private static readonly HashSet<string> LoggedOnce = new(StringComparer.Ordinal);

    // ── Entry points ─────────────────────────────────────────────────────────

    public static void FitBodyModel(GameObject? model, Item? helmet)
    {
        if (!model || helmet == null) { return; }
        if (!AccessoryPoseStore.AnyForHelmet(helmet.StringTemplateId)) { return; }

        FitModel(model!, helmet, false);
    }

    public static void FitPreviewModel(GameObject? model, Item? helmet)
    {
        if (!model || helmet == null) { return; }
        if (!AccessoryPoseStore.AnyForHelmet(helmet.StringTemplateId)) { return; }

        FitModel(model!, helmet, false);
    }

    // An icon's model is built from a copy of the item, so the helmet is found from the model's own slots.
    public static void FitIconModel(GameObject? model)
    {
        if (!model || !model!.TryGetComponent<AssetPoolObject>(out var pooled) || pooled.ContainerCollectionView == null) { return; }

        foreach (var container in pooled.ContainerCollectionView.ContainerBones.Keys)
        {
            var top = container.ParentItem;

            for (var guard = 0; guard < 16 && top?.CurrentAddress?.Container is Slot slot && slot.ParentItem is { } parent; guard++) { top = parent; }

            if (top != null && AccessoryPoseStore.AnyForHelmet(top.StringTemplateId)) { FitModel(model, top, false); }

            return;
        }
    }

    // Changes when a saved position that shows on this helmet does. 0 for everything else. The same in every session:
    // icons are cached on disk under it.
    public static int IconHash(Item? helmet)
    {
        if (helmet == null || !AccessoryPoseStore.AnyForHelmet(helmet.StringTemplateId)) { return 0; }

        var hash = 0;

        foreach (var item in helmet.GetAllItems())
        {
            if (item == helmet || !AccessoryPoseStore.AnyForAccessory(item.StringTemplateId)) { continue; }

            var key = DeriveKey(item, helmet);

            if (key != null && AccessoryPoseStore.TryGet(key, out var pose)) { hash ^= Stable(key.Canonical, pose); }
        }

        return hash;
    }

    private static int Stable(string text, AccessoryPose pose)
    {
        unchecked
        {
            var hash = (int)2166136261;

            foreach (var c in text) { hash = (hash ^ c) * 16777619; }

            for (var i = 0; i < 3; i++) { hash = (hash ^ Mathf.RoundToInt(pose.PositionDelta[i] * 10000f)) * 16777619; }
            for (var i = 0; i < 4; i++) { hash = (hash ^ Mathf.RoundToInt(pose.RotationDelta[i] * 10000f)) * 16777619; }

            return hash;
        }
    }

    // Postfix of SlotView.InsertItem. The game has just placed the root at its stock pose. A pooled
    // root may still carry a capture from its previous owner: drop it (no restore needed). Nothing is
    // fitted here: models are fitted once complete, by the entry points above.
    public static void OnInsert(GameObject? itemView)
    {
        AccessoryFitStats.InsertCallbacks++;

        if (itemView && itemView!.TryGetComponent<FittedAccessory>(out var stale) && stale.IsCaptured)
        {
            stale.Release(false);
        }
    }

    // An observed player's helmet changed a mod in place (no new body model): refit the finished
    // helmet. Already-fitted roots reapply from their captured base; the new subtree, built before it
    // was in the helmet and merged into the helmet's view by the caller, is captured now.
    public static void FitObservedHeadwear(PlayerBody? body)
    {
        if (!body || !body!.SlotViews.TryGetByKey(EquipmentSlot.Headwear, out var slotView) || slotView == null) { return; }

        FitBodyModel(slotView.Model, slotView._item);
    }

    // Prefix of SlotView.RemoveItem: put the stock pose back and drop references.
    public static void OnRemove(ContainerCollectionView.SlotView slotView)
    {
        var view = slotView.ItemView;

        if (view && view!.TryGetComponent<FittedAccessory>(out var fitted) && fitted.Matches(slotView.Item))
        {
            fitted.Release(true);
        }
    }

    // After Save or Reset of one key: refresh every live root bound to it, then refit the local
    // player's worn helmet, so a pose saved for the first time on an accessory also reaches the
    // helmet on your head without re-equipping it.
    public static void OnPoseChanged(AccessoryPoseKey key)
    {
        FittedAccessory.RefreshKey(key);

        var body = Singleton<GameWorld>.Instance?.MainPlayer?.PlayerBody;

        if (!body || !body!.SlotViews.TryGetByKey(EquipmentSlot.Headwear, out var slotView) || slotView?._item == null) { return; }

        if (string.Equals(slotView._item.StringTemplateId, key.HelmetTpl, StringComparison.Ordinal))
        {
            FitBodyModel(slotView.Model, slotView._item);
        }
    }

    // The one place an item's display name is read, in case the extension moves between builds.
    public static string ShortName(Item item) => item.LocalizedShortName();

    // ── Fitting ──────────────────────────────────────────────────────────────

    private static void FitModel(GameObject model, Item helmet, bool captureAll)
    {
        var view = model.GetComponent<AssetPoolObject>()?.ContainerCollectionView;

        if (view == null) { return; }

        FitViews(view, helmet, captureAll);
    }

    private static void FitViews(ContainerCollectionView view, Item helmet, bool captureAll)
    {
        foreach (var pair in view.ContainerBones)
        {
            var slotView = pair.Value;
            var item = slotView?.Item;
            var root = slotView?.ItemView;

            if (item == null || !root) { continue; }
            if (!captureAll && !AccessoryPoseStore.AnyForAccessory(item.StringTemplateId)) { continue; }

            FitOne(item, root!, helmet, captureAll);
        }
    }

    // Fits one root. Returns its marker (null if the item is not under this helmet).
    public static FittedAccessory? FitOne(Item item, Transform root, Item helmet, bool captureEvenWithoutPose)
    {
        if (root.TryGetComponent<FittedAccessory>(out var fitted) && fitted.Matches(item))
        {
            // Already captured for this item: reapply from the same base (idempotent).
            fitted.ApplyStored();
            return fitted;
        }

        var key = DeriveKey(item, helmet);

        if (key == null) { return null; }

        var hasPose = AccessoryPoseStore.TryGet(key, out var pose);

        if (!hasPose && !captureEvenWithoutPose) { return null; }

        if (!fitted) { fitted = root.gameObject.AddComponent<FittedAccessory>(); }

        fitted.Capture(key, item, RotationDrivenByHinge(root, key));

        if (hasPose) { fitted.Apply(pose); }

        return fitted;
    }

    // ── Editor support ───────────────────────────────────────────────────────

    public readonly struct Fittable(Item item, Transform root, FittedAccessory fitted, string label)
    {
        public readonly Item Item = item;
        public readonly Transform Root = root;
        public readonly FittedAccessory Fitted = fitted;
        public readonly string Label = label;
    }

    // Every accessory on a finished preview model, captured so it can be edited. Editor only.
    public static void CollectFittables(GameObject model, Item helmet, List<Fittable> into)
    {
        into.Clear();

        var view = model.GetComponent<AssetPoolObject>()?.ContainerCollectionView;

        if (view == null) { return; }

        foreach (var pair in view.ContainerBones)
        {
            var slotView = pair.Value;
            var item = slotView?.Item;
            var root = slotView?.ItemView;

            if (item == null || !root || item is ArmorPlate) { continue; }

            var fitted = FitOne(item, root!, helmet, true);

            if (fitted == null) { continue; }

            into.Add(new Fittable(item, root!, fitted, Label(fitted.Key!, item)));
        }

        // Stable order: by slot path.
        into.Sort((a, b) => string.CompareOrdinal(a.Fitted.Key!.Canonical, b.Fitted.Key!.Canonical));
    }

    private static string Label(AccessoryPoseKey key, Item item)
    {
        var name = ShortName(item);
        var slot = key.SlotPath[key.SlotPath.Length - 1].SlotId;

        return key.SlotPath.Length > 1 ? $"{slot} ({key.SlotPath.Length - 1} deep) - {name}" : $"{slot} - {name}";
    }

    // ── Ancestry ─────────────────────────────────────────────────────────────

    // Helmet template + accessory template + slot path from the helmet down, from the real item tree.
    public static AccessoryPoseKey? DeriveKey(Item accessory, Item helmet)
    {
        PathScratch.Clear();

        var current = accessory;

        for (var guard = 0; guard < 16; guard++)
        {
            if (current.CurrentAddress?.Container is not Slot slot) { return null; }

            var parent = slot.ParentItem;

            if (parent == null) { return null; }

            PathScratch.Add(new SlotPathSegment(parent.StringTemplateId, slot.ID));

            if (ReferenceEquals(parent, helmet))
            {
                PathScratch.Reverse();
                AccessoryFitStats.PathsDerived++;

                var key = new AccessoryPoseKey(helmet.StringTemplateId, accessory.StringTemplateId, PathScratch);
                var problem = key.Validate();

                if (problem == null) { return key; }

                LogOnce($"key:{key.Canonical}", $"[WTT-CAG] Helmet accessories: cannot key {key.Canonical} ({problem}).");
                return null;
            }

            current = parent;
        }

        return null;
    }

    // The equipped helmet an item sits under, or null. Walks slots up to the equipment's Headwear slot.
    public static Item? EquippedHelmetOf(Item item)
    {
        var current = item;

        for (var guard = 0; guard < 16; guard++)
        {
            if (current.CurrentAddress?.Container is not Slot slot) { return null; }

            var parent = slot.ParentItem;

            if (parent == null) { return null; }

            if (parent is InventoryEquipment)
            {
                return string.Equals(slot.ID, HeadwearSlotId, StringComparison.Ordinal) ? current : null;
            }

            current = parent;
        }

        return null;
    }

    // Worn in a Headwear slot, or an item whose class is a headwear class. Used to decide what the
    // editor may open.
    public static bool IsHeadwear(Item item)
    {
        if (item.CurrentAddress?.Container is Slot slot && slot.ParentItem is InventoryEquipment)
        {
            return string.Equals(slot.ID, HeadwearSlotId, StringComparison.Ordinal);
        }

        var type = item.GetType();

        if (HeadwearTypes.TryGetValue(type, out var known)) { return known; }

        var isHeadwear = false;

        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
        {
            if (t.Name.IndexOf("Headwear", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isHeadwear = true;
                break;
            }
        }

        HeadwearTypes[type] = isHeadwear;
        CagLog.Info($"[WTT-CAG] Helmet accessories: item class {type.Name} is {(isHeadwear ? "" : "not ")}treated as headwear.");

        return isHeadwear;
    }

    // A CurveRotator that turns this very root (an NVG mount hinge) owns its rotation. Fitting it
    // would fight the flip, so only position is fitted there.
    private static bool RotationDrivenByHinge(Transform root, AccessoryPoseKey key)
    {
        foreach (var rotator in root.GetComponentsInParent<CurveRotator>(true))
        {
            if (rotator.RotatedTransform == root) { return Skip(); }
        }

        foreach (var rotator in root.GetComponentsInChildren<CurveRotator>(true))
        {
            if (rotator.RotatedTransform == root) { return Skip(); }
        }

        return false;

        bool Skip()
        {
            LogOnce($"hinge:{key.Canonical}", $"[WTT-CAG] Helmet accessories: {key.Canonical} is rotated by a hinge (CurveRotator); only its position is fitted.");
            return true;
        }
    }

    private static void LogOnce(string id, string message)
    {
        if (LoggedOnce.Add(id)) { Plugin.logger?.LogWarning(message); }
    }
}
