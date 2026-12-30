using System.Globalization;
using System.Text.Json;

// What the BOM of an assembly costs: the unit price of each component times how many of it go into
// the assembly. A purchased subassembly with a price is bought whole, so its own BOM is not added on
// top; a manufactured one costs what its contents cost. What the client supplies costs nothing.
// Currencies, net and gross are never mixed: one total for each. Components without a price are
// named, because a total that silently leaves them out would look complete.
static class BomCost
{
    public sealed record Line(Guid Id, string ItemType, string Label, decimal ExtendedQuantity, int Depth, string PropertiesJson);

    public static object Of(IReadOnlyList<Line> lines)   // in the order of the tree
    {
        var totals = new SortedDictionary<(string Currency, string PriceType), decimal>();
        var missing = new Dictionary<Guid, string>();
        var skipBelow = int.MaxValue;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Depth > skipBelow)
                continue;
            skipBelow = int.MaxValue;

            var props = JsonDocument.Parse(line.PropertiesJson).RootElement;
            var kind = Text(props, "rodzaj");
            if (kind == "Klienta")
            {
                skipBelow = line.Depth;
                continue;
            }
            // Only a purchased assembly has a price of its own in the panel.
            if ((line.ItemType == "part" || kind == "Zakupowe") && Price(props) is { } price)
            {
                var key = (Text(props, "currency") is { Length: > 0 } c ? c : "PLN", Text(props, "priceType"));
                totals[key] = totals.GetValueOrDefault(key) + price * line.ExtendedQuantity;
                skipBelow = line.Depth;
                continue;
            }
            var hasContents = i + 1 < lines.Count && lines[i + 1].Depth > line.Depth;
            if (!hasContents)
                missing[line.Id] = line.Label;
        }
        return new
        {
            totals = totals.Select(t => new { currency = t.Key.Currency, priceType = t.Key.PriceType, amount = t.Value }),
            missing = missing.Select(m => new { id = m.Key, label = m.Value }),
        };
    }

    // The panel saves the price as text, a script may send a number.
    public static decimal? Price(JsonElement props) =>
        props.TryGetProperty("price", out var value)
        && decimal.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString()!.Replace(',', '.') : value.GetRawText(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var price) && price is >= 0 and < 1_000_000_000_000m
            ? price : null;

    private static string Text(JsonElement props, string key) =>
        props.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
