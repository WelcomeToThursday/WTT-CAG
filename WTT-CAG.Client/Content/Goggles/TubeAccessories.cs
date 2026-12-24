using System;
using System.Collections.Generic;
using System.Text;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core;

namespace WTT_CAG.Client.Content.Goggles;

// What is mounted on each tube of the worn goggle, by tube index in Borkel's lens layout order:
//   monocular: 0
//   binocular: 0 left, 1 right
//   quad:      0 outer left, 1 inner left, 2 inner right, 3 outer right
//
// Read from the goggle's tube slots (set up server-side in BaseGameGoggleEdits): a Tarsier Eclipse
// sits in a tube slot directly; an ECOTI sits in an ECOTI bracket that sits in a tube slot. Each
// goggle's slots are mapped to tubes by where they are on the model. Read again only when your gear
// can have changed (InventoryWatch: the inventory screen closed, or a new raid). The debug setting
// "Test Tarsier Tubes", when filled in, overrides the Tarsiers so the iris can be tried on any goggle.
internal static class TubeAccessories
{
    public const int MaxTubes = 4;

    private const string TarsierTpl = "6b269baaac05933d51e751e6";
    private const string EcotiTpl = "6b26570f771cd888fe9e8618";

    private static readonly HashSet<string> EcotiBrackets =
    [
        "6b26eb705ee9038bad6c7a2d", // PNV-57
        "6b26b52d3a90c4885eca76c7", // PNV-10T
        "6b264641136ebfb7b25064df", // PVS-14 / N-15
        "6b26bd9df390ce1798de7c92"  // PVS-31 / GPNVG-18
    ];

    // Per goggle: its tube count and which tube each slot sits in front of. Taken from the slot
    // positions in the replacement bundles (the model's -x is the wearer's left).
    // A class, not a record: netstandard2.1 has no init-only setters.
    private sealed class Layout(string name, int tubes, Dictionary<string, int> slotTube)
    {
        public readonly string Name = name;
        public readonly int Tubes = tubes;
        public readonly Dictionary<string, int> SlotTube = slotTube;
    }

    private static readonly Dictionary<string, Layout> Layouts = new()
    {
        // GPNVG-18: slots aren't numbered left to right. 003 outer left, 000 inner left,
        // 001 inner right, 002 outer right.
        ["5c0558060db834001b735271"] = new Layout("GPNVG-18", 4, new Dictionary<string, int>
        {
            ["mod_mount_003"] = 0, ["mod_mount_000"] = 1, ["mod_mount_001"] = 2, ["mod_mount_002"] = 3
        }),
        // Armasight N-15
        ["5c066e3a0db834001b7353f0"] = new Layout("Armasight N-15", 2, new Dictionary<string, int> { ["mod_mount_000"] = 0, ["mod_mount_001"] = 1 }),
        // PNV-57E
        ["67506ca81f18589016006aa6"] = new Layout("PNV-57E", 2, new Dictionary<string, int> { ["mod_mount_000"] = 0, ["mod_mount_001"] = 1 }),
        // PNV-10T
        ["5c0696830db834001d23f5da"] = new Layout("PNV-10T", 1, new Dictionary<string, int> { ["mod_mount"] = 0 }),
        // PVS-14
        ["57235b6f24597759bf5a30f1"] = new Layout("PVS-14", 1, new Dictionary<string, int> { ["mod_mount"] = 0 }),
        // PVS-31A (WTT Content Backport)
        ["689b889473ebd6871805edd6"] = new Layout("PVS-31A", 2, new Dictionary<string, int> { ["mod_mount_000"] = 0, ["mod_mount_001"] = 1 }),
        // PVS-14 + SkeetIR on a dual mount: the SkeetIR is the left eye, the PVS-14 (and its mod_mount,
        // at x=+0.031 on the model) the right.
        ["6af8bebd979735ba4efe9805"] = new Layout("PVS-14 + SkeetIR", 2, new Dictionary<string, int> { ["mod_mount"] = 1 }),
    };

    // A Tarsier Eclipse on this tube.
    public static readonly bool[] Tarsier = new bool[MaxTubes];

    // An ECOTI bracket on this tube, and whether it holds an ECOTI.
    public static readonly bool[] EcotiBracket = new bool[MaxTubes];
    public static readonly bool[] Ecoti = new bool[MaxTubes];

    // How many tubes the worn goggle has (1, 2 or 4).
    public static int TubeCount { get; private set; } = 1;

    public static bool AnyTarsier { get; private set; }
    public static bool AnyEcoti { get; private set; }

    private static int _readAt = -1;
    private static string? _lastTest;
    private static string? _lastSummary;

    // Called every frame from TubeOptics.Tick.
    public static void Refresh()
    {
        var test = NightVisionConfigSection.TestTarsierTubes?.Value;
        var testChanged = test != _lastTest;

        var version = InventoryWatch.Version;

        if (!testChanged && version == _readAt) { return; }

        _lastTest = test;
        _readAt = version;

        Array.Clear(Tarsier, 0, MaxTubes);
        Array.Clear(EcotiBracket, 0, MaxTubes);
        Array.Clear(Ecoti, 0, MaxTubes);
        TubeCount = 1;

        var goggle = Singleton<GameWorld>.Instance?.MainPlayer?.NightVisionObserver?.Component?.Item;

        if (goggle != null) { ReadGoggle(goggle); }

        if (!string.IsNullOrWhiteSpace(test)) { ApplyTest(test); }

        AnyTarsier = Array.IndexOf(Tarsier, true) >= 0;
        AnyEcoti = Array.IndexOf(Ecoti, true) >= 0;

        Report(goggle, test);
    }

    private static void ReadGoggle(Item goggle)
    {
        var layout = Layouts.GetValueOrDefault(goggle.StringTemplateId);

        if (layout != null) { TubeCount = layout.Tubes; }

        foreach (var item in goggle.GetAllItems())
        {
            if (item == goggle) { continue; }

            var template = item.StringTemplateId;
            var isTarsier = template == TarsierTpl;
            var isBracket = EcotiBrackets.Contains(template);

            if (!isTarsier && !isBracket) { continue; }

            // Only what sits directly in one of this goggle's slots.
            if (item.CurrentAddress?.Container is not Slot slot || slot.ParentItem != goggle) { continue; }

            var tube = TubeOf(slot.ID, layout);

            if (tube < 0) { continue; }

            if (isTarsier)
            {
                Tarsier[tube] = true;
                continue;
            }

            EcotiBracket[tube] = true;
            Ecoti[tube] = HoldsEcoti(item);
        }
    }

    // The goggle's own map, or for a goggle CAG doesn't know yet, its slot number (mod_mount_00N -> N).
    private static int TubeOf(string slotId, Layout? layout)
    {
        if (layout != null) { return layout.SlotTube.TryGetValue(slotId, out var mapped) ? mapped : -1; }

        if (slotId == "mod_mount") { return 0; }

        const string prefix = "mod_mount_";

        if (slotId.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(slotId.Substring(prefix.Length), out var index) && index < MaxTubes)
        {
            TubeCount = Math.Max(TubeCount, index + 1 == 3 ? 4 : index + 1);
            return index;
        }

        return -1;
    }

    private static bool HoldsEcoti(Item bracket)
    {
        foreach (var item in bracket.GetAllItems())
        {
            if (item != bracket && item.StringTemplateId == EcotiTpl) { return true; }
        }

        return false;
    }

    // Debug: the listed tubes get a Tarsier, whatever is on the goggle.
    private static void ApplyTest(string test)
    {
        Array.Clear(Tarsier, 0, MaxTubes);

        foreach (var part in test.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, out var index) || index < 0 || index >= MaxTubes) { continue; }

            Tarsier[index] = true;
            TubeCount = Math.Max(TubeCount, index + 1);
        }

        // A goggle has 1, 2 or 4 tubes.
        if (TubeCount == 3) { TubeCount = 4; }
    }

    // Logged when what's on the goggle changes.
    private static void Report(Item? goggle, string? test)
    {
        var summary = new StringBuilder();

        if (goggle != null)
        {
            var name = Layouts.TryGetValue(goggle.StringTemplateId, out var layout) ? layout.Name : goggle.StringTemplateId;
            summary.Append($"{name} ({TubeCount} tube{(TubeCount == 1 ? "" : "s")}):");

            for (var tube = 0; tube < TubeCount; tube++)
            {
                var on = Tarsier[tube] ? "Tarsier" : Ecoti[tube] ? "ECOTI" : EcotiBracket[tube] ? "empty ECOTI bracket" : "-";
                summary.Append($" {tube} {on};");
            }

            if (!string.IsNullOrWhiteSpace(test)) { summary.Append($" (Test Tarsier Tubes: {test.Trim()})"); }
        }
        else
        {
            summary.Append("no goggle");
        }

        var text = summary.ToString();

        if (text == _lastSummary) { return; }

        _lastSummary = text;
        CagLog.Info($"[WTT-CAG] Tubes: {text}{(AnyTarsier ? " Tarsier iris starts fully open: hold the Tarsier Iris Key and scroll down to close it." : "")}");
    }
}
