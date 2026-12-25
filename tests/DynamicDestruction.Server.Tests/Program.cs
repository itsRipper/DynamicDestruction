using System.Text.Json;
using DynamicDestruction.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

var options = new JsonSerializerOptions();
foreach (var converter in new SPTarkov.Server.Core.Utils.Json.SptJsonConverterRegistrator().GetJsonConverters())
    options.Converters.Add(converter);
var database = args[0];
using var items = JsonDocument.Parse(File.ReadAllBytes(System.IO.Path.Combine(database, "templates", "items.json")));
var stock = File.ReadAllText(System.IO.Path.Combine(database, "traders", Supplies.Prapor, "assort.json"));
var assort = JsonSerializer.Deserialize<TraderAssort>(stock, options)!;
var tools = Supplies.Tools();
if (tools[1].OverrideProperties?.Prefab != null) throw new Exception("BT-43 must keep its native prefab");
if (tools.Single(t => t.NewId == "693f43d6e781af92b311d103").OverrideProperties?.Prefab?.Path != "dynamicdestruction/dd_c4.bundle") throw new Exception("Missing charge prefab");
foreach (var tool in tools)
{
    var source = items.RootElement.GetProperty(tool.ItemTplToClone.ToString());
    if (items.RootElement.TryGetProperty(tool.NewId.ToString(), out _) ||
        source.GetProperty("_parent").GetString() != tool.ParentId.ToString() ||
        tool.OverrideProperties?.ExaminedByDefault != true) throw new Exception("Invalid tool template");
}
bool Exists(MongoId id) => tools.Any(t => t.NewId == id) || items.RootElement.TryGetProperty(id.ToString(), out _);
var initial = assort.Items.Count;
var expected = new Dictionary<string, int>
{
    ["693f43d6e781af92b311d101"] = 45000,
    ["693f43d6e781af92b311d102"] = 15000,
    ["60391b0fb847c71012789415"] = 35000,
    ["693f43d6e781af92b311d103"] = 65000
};
try
{
    Supplies.Register(assort, id => Exists(id) && id.ToString() != expected.Keys.Last());
    throw new Exception("Partial stock accepted");
}
catch (InvalidOperationException) { }
if (initial == 0 || assort.Items.Count != initial || Supplies.Register(assort, Exists) != 4 ||
    Supplies.Register(assort, Exists) != 0 || assort.Items.Count != initial + 4) throw new Exception("Bad offer count");
var copy = JsonSerializer.Deserialize<TraderAssort>(JsonSerializer.Serialize(assort, options), options)!;
foreach (var (template, price) in expected)
{
    var item = copy.Items.Single(x => x.Template.ToString() == template);
    var cost = copy.BarterScheme[item.Id].Single().Single();
    if (item.ParentId != "hideout" || item.SlotId != "hideout" || item.Upd?.UnlimitedCount != true ||
        item.Upd.StackObjectsCount < 1 || copy.LoyalLevelItems[item.Id] != 1 ||
        cost.Template.ToString() != "5449016a4bdc2d6f028b456f" || cost.Count != price)
        throw new Exception("Bad offer for " + template);
    Console.WriteLine($"Prapor LL1 {template} {price} RUB");
}
var inventory = items.RootElement.EnumerateObject().Single(x => x.Value.GetProperty("_name").GetString() == "Default Inventory");
var slot = inventory.Value.GetProperty("_props").GetProperty("Slots").EnumerateArray()
    .Single(s => s.GetProperty("_name").GetString() == "Scabbard");
var accepted = slot.GetProperty("_props").GetProperty("filters")[0].GetProperty("Filter").EnumerateArray().Select(f => f.GetString()).ToHashSet();
foreach (var tool in tools.Take(2))
{
    var category = tool.ParentId.ToString();
    while (category != "" && !accepted.Contains(category)) category = items.RootElement.GetProperty(category).GetProperty("_parent").GetString()!;
    if (category == "") throw new Exception("Melee slot rejects " + tool.NewItemName);
}
Console.WriteLine("Server stock round trip, repeat registration, missing template and melee slot checks passed");
