using System.Collections.Generic;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.WeaponModding;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.HelmetAccessories;

// The inspect windows that are open right now, each with the exact WeaponPreview and CameraImage it
// shows. Filled from ItemSpecificationPanel.Show/Close, so nothing ever searches the scene for cameras
// or images. Usually one or two entries.
public static class InspectPreviews
{
    public sealed class Binding(ItemSpecificationPanel panel, WeaponPreview preview, CameraImage image, Item item)
    {
        public readonly ItemSpecificationPanel Panel = panel;
        public readonly WeaponPreview Preview = preview;
        public readonly CameraImage Image = image;
        public readonly RawImage? Raw = image ? image.GetComponent<RawImage>() : null;
        public readonly Item Item = item;

        // The finished model, set when the preview positions it; replaced on every rebuild.
        public GameObject? Model;
        public int ModelVersion;
        public float ShownAt = Time.unscaledTime;

        private readonly Vector3[] _corners = new Vector3[4];

        public bool Alive => Panel && Preview && Image && Raw;

        // Screen rect (bottom-left origin, like Input.mousePosition) where this preview is displayed.
        public bool TryGetViewRect(out Rect view)
        {
            view = default;

            if (!Raw || !Raw!.isActiveAndEnabled) { return false; }

            Raw.rectTransform.GetWorldCorners(_corners);

            var canvas = Raw.canvas;
            var uiCamera = canvas && canvas!.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var min = RectTransformUtility.WorldToScreenPoint(uiCamera, _corners[0]);
            var max = RectTransformUtility.WorldToScreenPoint(uiCamera, _corners[2]);

            view = new Rect(min, max - min);

            return view.width > 1f && view.height > 1f;
        }
    }

    private static readonly List<Binding> Bindings = new(4);

    private static AccessTools.FieldRef<ItemSpecificationPanel, WeaponPreview>? _panelPreview;
    private static AccessTools.FieldRef<ItemSpecificationPanel, Item>? _panelItem;
    private static AccessTools.FieldRef<WeaponPreview, Item>? _previewItem;
    private static bool _resolved;
    private static bool _usable;

    public static IReadOnlyList<Binding> All => Bindings;

    // Private fields read through Harmony field refs. Resolved once; on a build where a name changed,
    // the editor stays off (logged once) and fitting of preview models still works where it can.
    private static bool Resolve()
    {
        if (_resolved) { return _usable; }

        _resolved = true;

        try
        {
            _panelPreview = AccessTools.FieldRefAccess<ItemSpecificationPanel, WeaponPreview>("_weaponPreview");
            _panelItem = AccessTools.FieldRefAccess<ItemSpecificationPanel, Item>("_item");
            _previewItem = AccessTools.FieldRefAccess<WeaponPreview, Item>("_currentItem");
            _usable = true;
        }
        catch (System.Exception e)
        {
            Plugin.logger!.LogWarning($"[WTT-CAG] Helmet accessories: inspect window fields not found in this game build - the editor is unavailable. {e.Message}");
            _usable = false;
        }

        return _usable;
    }

    public static Item? PreviewItem(WeaponPreview preview)
    {
        return Resolve() ? _previewItem!(preview) : null;
    }

    public static void OnPanelShown(ItemSpecificationPanel panel)
    {
        if (!Resolve()) { return; }

        Remove(panel);

        var preview = _panelPreview!(panel);
        var item = _panelItem!(panel);

        if (!preview || item == null || !panel._cameraImage) { return; }

        Bindings.Add(new Binding(panel, preview, panel._cameraImage, item));
    }

    public static void OnPanelClosing(ItemSpecificationPanel panel)
    {
        var binding = Find(panel);

        if (binding == null) { return; }

        HelmetAccessoryEditor.OnBindingClosing(binding);
        Bindings.Remove(binding);
    }

    // Postfix of WeaponPreview.PositionGameObject: a finished model was just placed in a preview.
    public static void OnModelPlaced(WeaponPreview preview, GameObject model)
    {
        HelmetAccessoryFitter.FitPreviewModel(model, PreviewItem(preview));

        for (var i = 0; i < Bindings.Count; i++)
        {
            var binding = Bindings[i];

            if (binding.Preview != preview) { continue; }

            binding.Model = model;
            binding.ModelVersion++;
            HelmetAccessoryEditor.OnModelReplaced(binding);
        }
    }

    // The open preview under the mouse, else the newest one.
    public static Binding? Pick(Vector2 mouse)
    {
        Binding? newest = null;

        for (var i = Bindings.Count - 1; i >= 0; i--)
        {
            var binding = Bindings[i];

            if (!binding.Alive)
            {
                Bindings.RemoveAt(i);
                continue;
            }

            if (binding.TryGetViewRect(out var view) && view.Contains(mouse)) { return binding; }

            if (newest == null || binding.ShownAt > newest.ShownAt) { newest = binding; }
        }

        return newest;
    }

    private static Binding? Find(ItemSpecificationPanel panel)
    {
        for (var i = 0; i < Bindings.Count; i++)
        {
            if (Bindings[i].Panel == panel) { return Bindings[i]; }
        }

        return null;
    }

    private static void Remove(ItemSpecificationPanel panel)
    {
        var existing = Find(panel);

        if (existing == null) { return; }

        HelmetAccessoryEditor.OnBindingClosing(existing);
        Bindings.Remove(existing);
    }
}
