using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Thermals.Simulation;

// Your own head gear, kept out of the thermal cameras. The game keeps it out of your first-person
// view, but a thermal camera has its own view (the goggles' camera sits at the eye with a wider field
// of view, a sight's camera sits in the sight), so the brim of a helmet cover, the helmet's edge or the
// goggle's own housing could show in the thermal image, and the scene model would read it as warm.
//
// Hidden from each thermal camera only for the length of its own render (CagThermalCamera.Render in
// its OnPreCull, back in Clear in its OnPostRender) with Renderer.forceRenderingOff; every other
// camera, and your normal view, is untouched.
//
// What counts: everything on your head bone (helmet, its covers and mounts, the goggle, headset,
// glasses) and whatever your head-slot items draw (headwear, earpiece, face cover, eyewear). Read
// again only when your gear can have changed: the inventory screen closed, or a new raid
// (InventoryWatch).
internal static class OwnHeadGear
{
    private static readonly List<Renderer> Gear = new();
    private static readonly List<Renderer> Hidden = new();
    private static readonly List<Renderer> Buffer = new();
    private static int _readAt = -1;

    public static void Hide()
    {
        Restore();
        Refresh();

        foreach (var renderer in Gear)
        {
            if (!renderer || renderer.forceRenderingOff) { continue; }

            renderer.forceRenderingOff = true;
            Hidden.Add(renderer);
        }
    }

    public static void Restore()
    {
        foreach (var renderer in Hidden)
        {
            if (renderer) { renderer.forceRenderingOff = false; }
        }

        Hidden.Clear();
    }

    private static void Refresh()
    {
        var version = InventoryWatch.Version;

        if (version == _readAt) { return; }

        _readAt = version;
        Gear.Clear();

        var player = Singleton<GameWorld>.Instance?.MainPlayer;

        if (player == null || !player) { return; }

        // Rigidly parented head gear: under the head bone.
        var head = FindBone(player.gameObject.transform, "Base HumanHead");

        if (head)
        {
            Buffer.Clear();
            head!.GetComponentsInChildren(true, Buffer);
            Gear.AddRange(Buffer);
        }

        // Head-slot items that are skinned or drawn elsewhere.
        var body = player.PlayerBody;

        if (body == null) { return; }

        foreach (var view in body.SlotViews.GetValuesEnumerator())
        {
            if (view == null || !IsHeadSlot(view.EquipmentSlot)) { continue; }

            if (view.Renderers != null) { Gear.AddRange(view.Renderers); }

            if (view.Dresses == null) { continue; }

            foreach (var dress in view.Dresses)
            {
                if (dress) { Gear.AddRange(dress.GetBodyRenderer().Renderers); }
            }
        }
    }

    private static bool IsHeadSlot(EquipmentSlot slot)
    {
        return slot is EquipmentSlot.Headwear or EquipmentSlot.Earpiece or EquipmentSlot.FaceCover or EquipmentSlot.Eyewear;
    }

    private static Transform? FindBone(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name) { return t; }
        }

        return null;
    }
}
