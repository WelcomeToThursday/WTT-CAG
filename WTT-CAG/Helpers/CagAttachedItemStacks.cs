using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;

namespace WTTClothingAndGear.Helpers;

[Injectable(InjectionType.Singleton, TypePriority = OnLoadOrder.PostLoad)]
public class CagAttachedItemStacks(
    TemplateTable templateTable,
    GlobalTable globalTable,
    TradersTable tradersTable,
    SaveServer saveServer
) : IOnLoad
{
    private static readonly string TemplateNamePrefix = $"[{typeof(WTTClothingAndGear).Assembly.GetName().Name}]_(";

    public void FixOffersAndPresets()
    {
        foreach (var trader in tradersTable.Values)
        {
            FixAttachedItems(trader.Assort?.Items);
        }

        foreach (var preset in globalTable.ItemPresets.Values)
        {
            FixAttachedItems(preset.Items);
        }
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        foreach (var profile in saveServer.GetProfiles().Values)
        {
            FixAttachedItems(profile.CharacterData?.PmcData?.Inventory?.Items);
            FixAttachedItems(profile.CharacterData?.ScavData?.Inventory?.Items);
        }

        return Task.CompletedTask;
    }

    private void FixAttachedItems(List<Item>? items)
    {
        if (items is not { Count: > 0 })
        {
            return;
        }

        var itemsById = items.ToLookup(item => item.Id.ToString(), StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.Upd?.StackObjectsCount is > 0 || item.ParentId is null || item.SlotId is null)
            {
                continue;
            }

            var parent = itemsById[item.ParentId].FirstOrDefault();
            if (
                parent is null
                || !templateTable.Items.TryGetValue(parent.Template, out var parentTemplate)
                || !templateTable.Items.TryGetValue(item.Template, out var itemTemplate)
                || itemTemplate.Properties?.StackMaxSize != 1
                || (!IsCagTemplate(parentTemplate) && !IsCagTemplate(itemTemplate))
                || parentTemplate.Properties?.Slots?.Any(
                    slot => string.Equals(slot.Name, item.SlotId, StringComparison.OrdinalIgnoreCase)
                ) != true
            )
            {
                continue;
            }

            item.FixItemStackCount();
            // SPT fills missing counts, while old CAG items can contain an explicit zero.
            item.Upd!.StackObjectsCount = 1;
        }
    }

    private static bool IsCagTemplate(TemplateItem template)
    {
        return template.Name?.StartsWith(TemplateNamePrefix, StringComparison.Ordinal) == true;
    }
}
