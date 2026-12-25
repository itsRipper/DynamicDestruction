using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace DynamicDestruction.Server;

// Register before TraderCallbacks captures the pristine assortment for resupply.
[Injectable(TypePriority = OnLoadOrder.TraderRegistration + 1)]
public sealed class Supplies(CustomItemService items, TradersTable traders, TemplateTable templates, ISptLogger<Supplies> logger) : IOnLoad
{
    public const string Prapor = "54cb50c76803fa8b248b4571";
    private const string Roubles = "5449016a4bdc2d6f028b456f";
    private static readonly (string Id, string Template, int Price)[] Offers =
    [
        ("693f43d6e781af92b311d001", ToolIds.Hammer, 45000),
        ("693f43d6e781af92b311d002", ToolIds.Torch, 15000),
        // EFT sells the TP-200 only as a Mechanic barter.
        ("693f43d6e781af92b311d003", ToolIds.Brick, 35000),
        ("693f43d6e781af92b311d004", ToolIds.Pack, 65000)
    ];

    public static NewItemFromCloneDetails[] Tools() =>
    [
        new()
        {
            NewId = ToolIds.Hammer, NewItemName = "dd_sledge_s9", ItemTplToClone = ToolIds.UtilityAxe,
            ParentId = "6ae86461a9a43f9f0608632f", HandbookParentId = "5b5f7a0886f77409407a7f96",
            HandbookPriceRoubles = 45000, FleaPriceRoubles = 45000,
            OverrideProperties = new TemplateItemProperties { ExaminedByDefault = true, CanSellOnRagfair = false },
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = "S-9 Black Sledgehammer", ShortName = "S-9",
                    Description = "Heavy double-faced sledgehammer with a black steel head and a ribbed fibreglass handle. Built for demolition: one full swing breaks through plaster, drywall and timber." }
            }
        },
        new()
        {
            // A knife (ER Bayonet) so EFT draws it into the right hand from a quick slot or the melee
            // slot with its own one-hand animation; the client dresses it with the torch mesh.
            NewId = ToolIds.Torch, NewItemName = "dd_blowtorch_bt43", ItemTplToClone = "54491bb74bdc2d09088b4567",
            ParentId = "6ae864612cb831a2b808632e", HandbookParentId = "5b5f7a0886f77409407a7f96",
            HandbookPriceRoubles = 15000, FleaPriceRoubles = 15000,
            OverrideProperties = new TemplateItemProperties { ExaminedByDefault = true, CanSellOnRagfair = false, Weight = 0.48 },
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = "BT-43 Industrial Blowtorch", ShortName = "BT-43",
                    Description = "Compact handheld gas torch with a brass nozzle and a refillable cartridge. Its narrow, hot flame cuts through sheet metal, wood and thin walls." }
            }
        },
        new()
        {
            NewId = ToolIds.Pack, NewItemName = "dd_c4_pack", ItemTplToClone = ToolIds.Brick,
            ParentId = "57864e4c24597754843f8723", HandbookParentId = "5b47574386f77428ca22b2f2",
            HandbookPriceRoubles = 65000, FleaPriceRoubles = 65000,
            OverrideProperties = new TemplateItemProperties
            {
                ExaminedByDefault = true, CanSellOnRagfair = false,
                Prefab = new Prefab { Path = "dynamicdestruction/dd_c4.bundle", Rcid = "" }
            },
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = "C4 breaching pack", ShortName = "C4",
                    Description = "Flat plastic explosive breaching charge with a keypad detonator and a radio receiver. Shaped to open a wide breach in walls, floors and doors." }
            }
        }
    ];

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        foreach (var tool in Tools())
        {
            var result = items.CreateItemFromClone(tool, typeof(Supplies).Assembly);
            if (result.Success) continue;
            logger.Error($"DD_SUPPLIES failed to register {tool.NewItemName} {string.Join(", ", result.Errors ?? [])}");
            return Task.CompletedTask;
        }
        if (!traders.TryGetValue(Prapor, out var trader) || trader.Assort == null)
            logger.Error("DD_SUPPLIES missing Prapor assortment");
        else
        {
            try
            {
                var added = Register(trader.Assort, id => templates.Items.ContainsKey(id));
                logger.Info($"DD_SUPPLIES trader=Prapor level=1 added={added}");
            }
            catch (InvalidOperationException error) { logger.Error($"DD_SUPPLIES {error.Message}"); }
        }
        return Task.CompletedTask;
    }

    public static int Register(TraderAssort assort, Func<MongoId, bool> exists)
    {
        // Check all offer keys before changing any tables. Never replace another mod's stock.
        if (!exists(Roubles)) throw new InvalidOperationException("missing rouble template");
        var pending = new List<(MongoId Id, MongoId Template, int Price)>();
        foreach (var offer in Offers)
        {
            var id = new MongoId(offer.Id);
            var template = new MongoId(offer.Template);
            if (!exists(template)) throw new InvalidOperationException($"missing item {template}");
            var current = assort.Items.Find(item => item.Id == id);
            if (current?.Template == template && assort.BarterScheme.ContainsKey(id) && assort.LoyalLevelItems.ContainsKey(id)) continue;
            if (current != null || assort.BarterScheme.ContainsKey(id) || assort.LoyalLevelItems.ContainsKey(id))
                throw new InvalidOperationException($"offer ID already used {id}");
            pending.Add((id, template, offer.Price));
        }
        foreach (var offer in pending)
        {
            assort.Items.Add(new Item
            {
                Id = offer.Id, Template = offer.Template, ParentId = "hideout", SlotId = "hideout",
                Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 999999 }
            });
            assort.BarterScheme.Add(offer.Id, [[new BarterScheme { Template = Roubles, Count = offer.Price }]]);
            assort.LoyalLevelItems.Add(offer.Id, 1);
        }
        return pending.Count;
    }
}
