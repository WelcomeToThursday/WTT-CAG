using System;
using System.Collections.Generic;
using System.Text;

namespace WTT_CAG.Client.Core.HelmetAccessories;

// One hop from a parent item down into one of its slots. The first segment's parent is the helmet;
// later segments name the adapter template that owns the slot, so identical slot names on different
// mount chains stay distinct.
public readonly struct SlotPathSegment(string parentTpl, string slotId) : IEquatable<SlotPathSegment>
{
    public readonly string ParentTpl = parentTpl;
    public readonly string SlotId = slotId;

    public bool Equals(SlotPathSegment other)
    {
        return string.Equals(ParentTpl, other.ParentTpl, StringComparison.Ordinal)
            && string.Equals(SlotId, other.SlotId, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is SlotPathSegment other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StringComparer.Ordinal.GetHashCode(ParentTpl ?? "") * 397) ^ StringComparer.Ordinal.GetHashCode(SlotId ?? "");
        }
    }

    public override string ToString() => $"{ParentTpl}/{SlotId}";
}

// Helmet template + accessory template + full slot path. Shared by every instance of that helmet
// template; never keyed by display name, prefab clone name or item instance ID.
public sealed class AccessoryPoseKey : IEquatable<AccessoryPoseKey>
{
    public readonly string HelmetTpl;
    public readonly string AccessoryTpl;
    public readonly SlotPathSegment[] SlotPath;

    // Canonical ordinal string, e.g. "helmet|accessory|helmet/mod_equipment_000>adapter/mod_flashlight".
    public readonly string Canonical;

    private readonly int _hash;

    public AccessoryPoseKey(string helmetTpl, string accessoryTpl, IReadOnlyList<SlotPathSegment> slotPath)
    {
        HelmetTpl = helmetTpl;
        AccessoryTpl = accessoryTpl;
        SlotPath = new SlotPathSegment[slotPath.Count];

        for (var i = 0; i < slotPath.Count; i++) { SlotPath[i] = slotPath[i]; }

        var builder = new StringBuilder(64 + SlotPath.Length * 48);
        builder.Append(HelmetTpl).Append('|').Append(AccessoryTpl).Append('|');

        for (var i = 0; i < SlotPath.Length; i++)
        {
            if (i > 0) { builder.Append('>'); }
            builder.Append(SlotPath[i].ParentTpl).Append('/').Append(SlotPath[i].SlotId);
        }

        Canonical = builder.ToString();
        _hash = StringComparer.Ordinal.GetHashCode(Canonical);
    }

    // The template that directly owns the accessory's slot (the helmet for a top-level mount).
    public string DirectParentTpl => SlotPath.Length > 0 ? SlotPath[SlotPath.Length - 1].ParentTpl : HelmetTpl;

    public bool Equals(AccessoryPoseKey? other) => other != null && string.Equals(Canonical, other.Canonical, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is AccessoryPoseKey other && Equals(other);

    public override int GetHashCode() => _hash;

    public override string ToString() => Canonical;

    // Returns null when valid, otherwise the reason. Used for both loaded records and live keys.
    public string? Validate()
    {
        if (!AccessoryPoseValidation.IsTemplateId(HelmetTpl)) { return $"bad helmet template '{HelmetTpl}'"; }
        if (!AccessoryPoseValidation.IsTemplateId(AccessoryTpl)) { return $"bad accessory template '{AccessoryTpl}'"; }
        if (SlotPath.Length == 0) { return "empty slot path"; }

        if (!string.Equals(SlotPath[0].ParentTpl, HelmetTpl, StringComparison.Ordinal))
        {
            return $"slot path starts at '{SlotPath[0].ParentTpl}', not the helmet";
        }

        foreach (var segment in SlotPath)
        {
            if (!AccessoryPoseValidation.IsTemplateId(segment.ParentTpl)) { return $"bad parent template '{segment.ParentTpl}' in slot path"; }
            if (!AccessoryPoseValidation.IsSlotId(segment.SlotId)) { return $"bad slot id '{segment.SlotId}' in slot path"; }
        }

        return null;
    }
}

internal static class AccessoryPoseValidation
{
    // SPT/BSG and WTT template IDs are 24-character lowercase hex (MongoID). Uppercase is accepted
    // on read but anything else is rejected, so a display name can never become a key.
    public static bool IsTemplateId(string? value)
    {
        if (value == null || value.Length != 24) { return false; }

        foreach (var c in value)
        {
            var hex = c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

            if (!hex) { return false; }
        }

        return true;
    }

    // Slot IDs ("mod_equipment_000", "mod_flashlight") must not contain the canonical separators.
    public static bool IsSlotId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value!.Length > 128) { return false; }

        foreach (var c in value)
        {
            if (c is '/' or '>' or '|' || char.IsControl(c) || char.IsWhiteSpace(c)) { return false; }
        }

        return true;
    }
}
