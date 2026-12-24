using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace WTT_CAG.Client.Content.HelmetAccessories;

// An invisible layer over an inspect window's preview while its accessories are edited. It takes the mouse before the
// window does, because other mods (Item Preview QoL) turn the model from their own drag handlers.
public sealed class PreviewInputLayer : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler,
    IInitializePotentialDragHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
{
    private const int SortAbove = 50;

    private Action<Vector2>? _turn;
    private Action<float>? _zoom;

    public static PreviewInputLayer Cover(RawImage preview, Action<Vector2> turn, Action<float> zoom)
    {
        var go = new GameObject("WTT-CAG accessory editor input", typeof(RectTransform));
        var rect = (RectTransform)go.transform;

        rect.SetParent(preview.rectTransform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;

        // Its own canvas, above whatever the window has over the preview.
        var canvas = go.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingLayerID = preview.canvas.sortingLayerID;
        canvas.sortingOrder = preview.canvas.sortingOrder + SortAbove;
        go.AddComponent<GraphicRaycaster>();
        go.AddComponent<Image>().color = Color.clear;

        var layer = go.AddComponent<PreviewInputLayer>();
        layer._turn = turn;
        layer._zoom = zoom;

        return layer;
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Right) { _turn?.Invoke(eventData.delta); }
    }

    public void OnScroll(PointerEventData eventData) => _zoom?.Invoke(eventData.scrollDelta.y);

    // Taken so that they don't reach the window underneath.
    public void OnPointerDown(PointerEventData eventData) { }
    public void OnPointerUp(PointerEventData eventData) { }
    public void OnPointerClick(PointerEventData eventData) { }
    public void OnInitializePotentialDrag(PointerEventData eventData) => eventData.useDragThreshold = false;
    public void OnBeginDrag(PointerEventData eventData) { }
    public void OnEndDrag(PointerEventData eventData) { }
}
