using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services;
using WTTServerCommonLib.Helpers;
using SPTarkov.Server.Core.Helpers.Server;
using System.Reflection;
using Path = System.IO.Path;

namespace WTTClothingAndGear.Utilities;

[Injectable(typePriority: OnLoadOrder.Preload + 3)]
public class BaseGameItemEdits(
    ISptLogger<BaseGameItemEdits> logger,
    TemplateTable templateTable,
    SlotHelper slotHelper,
    TradersTable tradersTable
):IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        EditFilters();
        RemoveTraderOffers("54cb50c76803fa8b248b4571", "67506ca81f18589016006aa6"); // Prapor's PNV-57E barter: TraderHoser sells it for cash
        return Task.CompletedTask;
    }

    // Takes every offer of an item, with whatever is attached to it, out of a trader's stock.
    private void RemoveTraderOffers(string traderId, string itemTpl)
    {
        if (!tradersTable.TryGetValue(traderId, out var trader) || trader.Assort?.Items == null)
        {
            logger.Warning($"[WTT-CAG] Trader {traderId} not found - its offers of {itemTpl} stay.");
            return;
        }

        var assort = trader.Assort;
        var removed = assort.Items.Where(item => item.Template == itemTpl && item.ParentId == "hideout").Select(item => item.Id.ToString()).ToHashSet();

        foreach (var id in removed)
        {
            assort.BarterScheme?.Remove(id);
            assort.LoyalLevelItems?.Remove(id);
        }

        // The offer itself, then its attachments down the tree.
        for (var before = -1; before != removed.Count;)
        {
            before = removed.Count;
            removed.UnionWith(assort.Items.Where(item => item.ParentId != null && removed.Contains(item.ParentId)).Select(item => item.Id.ToString()));
        }

        assort.Items = assort.Items.Where(item => !removed.Contains(item.Id.ToString())).ToList();
        logger.Info($"[WTT-CAG] Removed {removed.Count} item(s) of {itemTpl} offers from trader {traderId}.");
    }

    private void EditFilters()
    {
        var dbItems = templateTable.Items;
        foreach (var (id, item) in dbItems)
        {
            switch (id)
            {
                case "5a16b8a9fcdbcb00165aa6ca":
                    ModifySlotFilters(item, 0, 0, [
                        "6974ce066e50d4be623b8d9b",
                        "6974cf52ee1fb8a0683b8d9d",
                        "6af8bebd979735ba4efe9805",
                        "6b2593ad6b2ffc768a547048" // PVS-21
                    ]);
                    break; //Pushing DTNVGs to TATM mount
                case "689dbded6c7e684817080c29":
                    ModifySlotFilters(item, 0, 0, [
                        "6974ce066e50d4be623b8d9b",
                        "6974cf52ee1fb8a0683b8d9d",
                        "6af8bebd979735ba4efe9805",
                        "5c11046cd174af02a012e42b",
                        "6b2593ad6b2ffc768a547048" // PVS-21
                    ]);
                    break; //Pushing DTNVGs to Black Wilcox
                case "689b8883b49f27df1c0873f8":
                    ModifySlotFilters(item, 0, 0, [
                        "6974ce066e50d4be623b8d9b",
                        "6974cf52ee1fb8a0683b8d9d",
                        "6af8bebd979735ba4efe9805",
                        "6af9ccf0250e9b143053f7c8",
                        "6b2593ad6b2ffc768a547048" // PVS-21
                    ]);
                    break; //Pushing DTNVGs to Tan Wilcox
                case "5f60b34a41e30a4ab12a6947":
                    item.Properties.Prefab.Path = "Headwear/helmets/galvion_caiman/helmet_caiman_bump_grey.bundle";
                    break; // Replacing the Caiman Helmet without overwriting the bundle because i need shit from that bundle lmao
                case "657bbad7a1c61ee0c3036323":
                    item.Properties.ArmorClass = 1;
                    item.Properties.Durability = 10;
                    item.Properties.MaxDurability = 10;
                    break; // Making the Caiman bump shit (Armor Top)
                case "657bbb31b30eca9763051183":
                    item.Properties.ArmorClass = 1;
                    item.Properties.Durability = 10;
                    item.Properties.MaxDurability = 10;
                    break; // Making the Caiman bump shit (Armor Back)
                case "65719f0775149d62ce0a670b":
                    item.Properties.Prefab.Path = "Headwear/helmets/tor-2/helmet_npp_tor_2_l.bundle"; // Tor-2 Prefab Path
                    item.Properties.ConflictingItems =
                    [
                        "5aa2ba71e5b5b000137b758f",
                        "5a16b9fffcdbcb0176308b34",
                        "66b5f69ea7f72d197e70bcdb",
                        "66b5f6a28ca68c6461709ed8",
                        "628e4e576d783146b124c64d",
                        "66b5f68de98be930d701c00e",
                        "6033fa48ffd42c541047f728",
                        "5c165d832e2216398b5a7e36",
                        "5e4d34ca86f774264f758330",
                        "5f60cd6cf2bcbb675b00dac6"
                    ]; // Fix Headset Compatibilities
                    slotHelper.EnsureSlot(item, "mod_cover", "55d30c4c4bdc2db4468b457e", false, false, 0);

                    slotHelper.AddIdsToNamedSlot(item, "mod_cover",
                        "69d6dcfb46cc268b92906d4e",
                        "69d6df1e2053bc5e41906d4f",
                        "69d6df883c2d93f229906d51",
                        "69d6dfa9f3b8a5d1b4906d52",
                        "69d6dfc41d822714a7906d53",
                        "6b146559455f5d2253f9b5d8"); // Tor-2 Modslots
                    break;
                case "5b432d215acfc4771e1c6624":
                    item.Properties.Prefab.Path = "Headwear/helmets/lshz/item_equipment_helmet_lshz_highcut.bundle"; // LShZ prefab path
                    slotHelper.EnsureSlot(item, "mod_cover", "55d30c4c4bdc2db4468b457e", false, false, 0);
                    slotHelper.AddIdsToNamedSlot(item, "mod_cover",
                        "6a32bd63cdc9d6712b6ffae0",
                        "6a32b342d54ecde6786ffadf",
                        "6a32bd8954d48c508b6ffae1",
                        "6a32c1e01b484ff5e86ffae2",
                        "6a32c3bfef7e9753a16ffae3"); // LShZ (HC) new slot

                    ModifySlotFilters(item, 0, 0, [
                        "5a16b672fcdbcb001912fa83",
                        "5a16b7e1fcdbcb00165aa6c9"
                    ]); // LShZ removal of side armor
                    break;
                case "544a5caa4bdc2d1a388b4568":
                    item.Properties.Prefab.Path = "Bodywear/armoredRigs/AVS/item_equipment_armor_crye_avs_green.bundle";
                    break; // Replace AVS (Green) bundle
                case "67ab49aab9c7a1e18c095686":
                    item.Properties.Prefab.Path = "Bodywear/armoredRigs/AVS/item_equipment_armor_crye_avs_mc.bundle";
                    break; // Replace AVS (MultiCam) bundle
                case "5b44cad286f77402a54ae7e5":
                    item.Properties.Prefab.Path = "Bodywear/armoredRigs/TACTEC_replace/cr_511_tactec_tan.bundle";
                    break; // Replace TacTec bundle
                case "67ab4b2d6f7ae4aa550bbcf6":
                    item.Properties.Prefab.Path = "Bodywear/armoredRigs/TACTEC_replace/cr_511_tactec_storm.bundle";
                    break; // Replace TacTec bundle (Storm)
                case "6745895717824b1ec20570a6":
                    item.Properties.Prefab.Path = "Headwear/helmets/6b47/helmet_6b47_mobilisation.bundle";
                    ReplaceSlotFilters(item, 0, 0, []);
                    ReplaceSlotFilters(item, 1, 0, []);
                    break; // 6B47 Mobilisation stuff
                case "5aa7cfc0e5b5b00015693143":
                    item.Properties.Prefab.Path = "Headwear/helmets/6b47/helmet_6b47_tan.bundle"; // LShZ prefab path
                    slotHelper.EnsureSlot(item, "mod_cover", "55d30c4c4bdc2db4468b457e", false, false, 0);
                    slotHelper.AddIdsToNamedSlot(item, "mod_cover",
                        "6ac3e98d3b9c90d2f7f1016d",
                        "6ac3e97bbff9d7e291f1016c",
                        "6ac3e96f813c8d4718f1016b",
                        "6ac3e95ea990adde97f1016a",
                        "6ac3e949fffff507f5f10169"); // Cover Slot
                    break;
                case "5a7c4850e899ef00150be885":
                    item.Properties.Prefab.Path = "Headwear/helmets/6b47/helmet_6b47_olive.bundle"; // LShZ prefab path
                    slotHelper.EnsureSlot(item, "mod_cover", "55d30c4c4bdc2db4468b457e", false, false, 0);
                    slotHelper.AddIdsToNamedSlot(item, "mod_cover",
                        "6ac3e98d3b9c90d2f7f1016d",
                        "6ac3e97bbff9d7e291f1016c",
                        "6ac3e96f813c8d4718f1016b",
                        "6ac3e95ea990adde97f1016a",
                        "6ac3e949fffff507f5f10169"); // Cover Slot
                    break;
            }
        }
    }
    
    private void ReplaceSlotFilters(TemplateItem item, int slotIndex, int filterIndex, HashSet<MongoId> ids)
    {
        var slot = GetSlotAtIndex(item, slotIndex);
        var filter = GetSlotFilterAtIndex(slot, filterIndex);

        filter.Filter = ids;
    }

    private void ModifySlotFilters(TemplateItem item, int slotIndex, int filterIndex, List<MongoId> ids, bool isCartridge = false)
    {
        var slot = GetSlotAtIndex(item, slotIndex, isCartridge);
        var filter = GetSlotFilterAtIndex(slot, filterIndex);

        filter.Filter!.UnionWith(ids);
    }
    
    private Slot GetSlotAtIndex(TemplateItem item, int index, bool isCartridge = false)
    {
        var slots = isCartridge ? item.Properties?.Cartridges?.ToArray() : item.Properties?.Slots?.ToArray();

        if (index >= 0 && index < slots?.Length)
        {
            return slots[index];
        }

        throw new IndexOutOfRangeException($"Index on item slot property `{item.Name}` is out of range");
    }

    private SlotFilter GetSlotFilterAtIndex(Slot slot, int index)
    {  
        var slotFilter = slot.Properties?.Filters?.ToArray() ?? [];

        if (index >= 0 && index < slotFilter.Length)
        {
            return slotFilter[index];
        }

        throw new IndexOutOfRangeException($"Index on slot property `{slot.Name}` is out of range");
    }
}

// The base-game goggles whose bundles CAG replaces with versions that have a slot in front of each
// tube, and what those slots take. Real-world fitment:
//   Tarsier Eclipse  friction-fits the objective barrels of the GPNVG-18, Armasight N-15, PVS-14
//                    and PVS-31A (and the PVS-14 of the SkeetIR combo, in goggles.jsonc).
//   ECOTI brackets   PVS-31 bracket on the PVS-31A and the GPNVG-18 (Safran's L3 BNVD bracket is
//                    sold for both), PVS-14 bracket on the PVS-14 and the N-15, PNV-57 bracket on the
//                    PNV-57E and PNV-10T bracket on the PNV-10T (both custom adapter bands).
// One item per tube slot, so a tube has either a Tarsier or an ECOTI, never both.
//
// Slot names are the slot transforms in the replacement bundles (mod_mount_000... per tube; the
// PNV-10T's and PVS-14's single tube is mod_mount).
//
// A goggle whose replacement bundle isn't in the mod yet (in bundles\ and in bundles.json) is left as
// it is: slots on a model without the slot transforms would have nothing to attach to.
//
// Runs last (PostLoad), after the mods' own items are made, so goggles cloned from these
// (F-PANO from the GPNVG, DTNVS from the PNV-10T, PVS-21 from the N-15) don't inherit the tube
// slots or the replaced bundles.
[Injectable(typePriority: OnLoadOrder.PostLoad + 1)]
public class BaseGameGoggleEdits(
    ISptLogger<BaseGameGoggleEdits> logger,
    TemplateTable templateTable,
    SlotHelper slotHelper,
    ModHelper modHelper
) : IOnLoad
{
    private const string SlotProto = "55d30c4c4bdc2db4468b457e";

    private const string Tarsier = "6b269baaac05933d51e751e6";
    private const string EcotiMountPnv57 = "6b26eb705ee9038bad6c7a2d";
    private const string EcotiMountPnv10T = "6b26b52d3a90c4885eca76c7";
    private const string EcotiMountPvs14 = "6b264641136ebfb7b25064df";
    private const string EcotiMountPvs31 = "6b26bd9df390ce1798de7c92";

    private sealed record Goggle(string Name, string Id, string Bundle, string[] Slots, string[] Fits);

    private static readonly Goggle[] Goggles =
    [
        new("GPNVG-18", "5c0558060db834001b735271", "Headwear/nvgs/nvg_replacement/nvg_l3_gpnvg-18_anvis.bundle",
            ["mod_mount_000", "mod_mount_001", "mod_mount_002", "mod_mount_003"], [Tarsier, EcotiMountPvs31]),
        new("Armasight N-15", "5c066e3a0db834001b7353f0", "Headwear/nvgs/nvg_replacement/nvg_armasight_n-15.bundle",
            ["mod_mount_000", "mod_mount_001"], [Tarsier, EcotiMountPvs14]),
        new("PNV-57E", "67506ca81f18589016006aa6", "Headwear/nvgs/nvg_replacement/nvg_57e.bundle",
            ["mod_mount_000", "mod_mount_001"], [EcotiMountPnv57]),
        new("PNV-10T", "5c0696830db834001d23f5da", "Headwear/nvgs/nvg_replacement/nvg_alfa_pnv-10t.bundle",
            ["mod_mount"], [EcotiMountPnv10T]),
        new("PVS-14", "57235b6f24597759bf5a30f1", "Headwear/nvgs/nvg_replacement/nvg_pvs_14.bundle",
            ["mod_mount"], [Tarsier, EcotiMountPvs14]),
        // WTT Content Backport's PVS-31A.
        new("PVS-31A", "689b889473ebd6871805edd6", "Headwear/nvgs/nvg_replacement/nvg_l3_pvs31a.bundle",
            ["mod_mount_000", "mod_mount_001"], [Tarsier, EcotiMountPvs31])
    ];

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var items = templateTable.Items;
        var modFolder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
        var manifest = File.ReadAllText(Path.Combine(modFolder, "bundles.json"));

        foreach (var goggle in Goggles)
        {
            if (!File.Exists(Path.Combine(modFolder, "bundles", goggle.Bundle)) || !manifest.Contains($"\"{goggle.Bundle}\""))
            {
                logger.Info($"[WTT-CAG] {goggle.Name}: no replacement bundle yet ({goggle.Bundle}) - left without tube slots.");
                continue;
            }

            if (!items.TryGetValue(goggle.Id, out var item))
            {
                logger.Warning($"[WTT-CAG] {goggle.Name}: no item '{goggle.Id}' in the database - its bundle and tube slots are not set.");
                continue;
            }

            item.Properties!.Prefab!.Path = goggle.Bundle;

            foreach (var slot in goggle.Slots)
            {
                slotHelper.EnsureSlot(item, slot, SlotProto);

                foreach (var fit in goggle.Fits)
                {
                    slotHelper.AddIdsToNamedSlot(item, slot, fit);
                }
            }

            logger.Info($"[WTT-CAG] {goggle.Name}: bundle {goggle.Bundle}, slot(s) {string.Join(", ", goggle.Slots)} taking {string.Join(", ", Array.ConvertAll(goggle.Fits, Describe))}.");
        }

        return Task.CompletedTask;
    }

    private static string Describe(string id) => id switch
    {
        Tarsier => "Tarsier",
        EcotiMountPnv57 => "ECOTI PNV-57 bracket",
        EcotiMountPnv10T => "ECOTI PNV-10T bracket",
        EcotiMountPvs14 => "ECOTI PVS-14 bracket",
        EcotiMountPvs31 => "ECOTI PVS-31 bracket",
        _ => id
    };
}