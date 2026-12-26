using System.Globalization;
using System.Text.Json;

namespace WinZap;

/// <summary>Money as WhatsApp writes it: thousandths, and its currency's code.</summary>
internal sealed record Money(long Amount, string Currency)
{
    /// <summary>"₺3.490", "$12.50", "CHF 80": the pennies only when there are some.</summary>
    public override string ToString()
    {
        decimal value = Amount / 1000m;
        string number = value.ToString(value == decimal.Truncate(value) ? "N0" : "N2", CultureInfo.CurrentCulture);
        string sign = Currency switch
        {
            "TRY" => "\u20BA",
            "USD" => "$",
            "EUR" => "\u20AC",
            "GBP" => "\u00A3",
            "INR" => "\u20B9",
            "BRL" => "R$",
            "RUB" => "\u20BD",
            "UAH" => "\u20B4",
            "AZN" => "\u20BC",
            "KZT" => "\u20B8",
            "GEL" => "\u20BE",
            "ILS" => "\u20AA",
            "NGN" => "\u20A6",
            "VND" => "\u20AB",
            "PHP" => "\u20B1",
            "KRW" => "\u20A9",
            "JPY" or "CNY" => "\u00A5",
            // One with no sign everybody knows: its code, and a space that isn't broken at.
            "" => "",
            _ => Currency + "\u00A0",
        };
        return sign + number;
    }
}

/// <summary>A business's button.</summary>
/// <param name="Kind">"reply", "url", "call", "copy", "list" (opens the
/// message's list), "phone" (only the phone answers it), or our own "ask"
/// under a product.</param>
/// <param name="Value">The address, number or code; what the phone does with it.</param>
/// <param name="Index">Its place in a template, which its answer says.</param>
internal sealed record BusinessButton(string Kind, string Id, string Text, string Value = "", uint Index = 0, Money? Sum = null);

/// <summary>A list to pick one row from.</summary>
internal sealed record PickSection(string Title, List<BusinessButton> Rows, List<string> About);

/// <summary>One of the cards to swipe through; its picture's file is asked
/// for by its place among them.</summary>
/// <param name="Media">"image", "video" or nothing.</param>
/// <param name="Thumb">Its small preview (base64), or nothing.</param>
internal sealed record BusinessCard(string Media, string Thumb, string Title, string Text, Money? Price, List<BusinessButton> Buttons);

internal sealed record ProductPart(string Title, string About, Money? Price, Money? Sale, string Url, int Pictures, string Note);

/// <param name="Status">"waiting", "accepted", "declined" or nothing.</param>
internal sealed record OrderPart(string Title, string Note, int Items, Money? Total, string Status);

/// <param name="What">"request", "payment", "invite", "invoice", "catalog",
/// "form", "stickers", "channel" or "unknown".</param>
internal sealed record PhonePart(string What, string Title, string Note, Money? Sum);

/// <summary>One line of an order, and its picture once it came (base64).</summary>
internal sealed class OrderLine(string name, int count, Money? price, string choice)
{
    public string Name { get; } = name;
    public int Count { get; } = count;
    public Money? Price { get; } = price;
    public string Choice { get; } = choice;
    public string Picture { get; set; } = "";
}

/// <summary>
/// What a business's message has beside its words, as the engine keeps it with
/// the message (core/src/engine/business.rs, shop.rs).
/// </summary>
internal sealed class BusinessParts
{
    public static readonly BusinessParts None = new();

    public List<BusinessButton> Buttons { get; private init; } = [];
    public List<PickSection> Sections { get; private init; } = [];
    public List<BusinessCard> Deck { get; private init; } = [];
    public ProductPart? Product { get; private init; }
    public OrderPart? Order { get; private init; }
    public PhonePart? Phone { get; private init; }

    public static BusinessParts Read(string json)
    {
        if (json.Length == 0)
        {
            return None;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            return new BusinessParts
            {
                Buttons = Each(root, "buttons", Button),
                Sections = Has(root, "list", out JsonElement list) ? Each(list, "sections", Section) : [],
                Deck = Each(root, "deck", card => new BusinessCard(
                    Text(card, "media"), Text(card, "thumb"), Text(card, "title"), Text(card, "text"), Sum(card, "price"), Each(card, "buttons", Button))),
                Product = Has(root, "product", out JsonElement product)
                    ? new ProductPart(Text(product, "title"), Text(product, "about"), Sum(product, "price"), Sum(product, "sale"),
                        Text(product, "url"), Number(product, "pictures"), Text(product, "note"))
                    : null,
                Order = Has(root, "order", out JsonElement order)
                    ? new OrderPart(Text(order, "title"), Text(order, "note"), Number(order, "items"), Sum(order, "total"), Text(order, "status"))
                    : null,
                Phone = Has(root, "phone", out JsonElement phone)
                    ? new PhonePart(Text(phone, "what"), Text(phone, "title"), Text(phone, "note"), Sum(phone, "sum"))
                    : null,
            };
        }
        catch (JsonException)
        {
            // What can't be read: the message's words still show.
            return None;
        }
    }

    /// <summary>An order's lines, from the "order" event.</summary>
    public static List<OrderLine> Lines(JsonElement json) =>
        Each(json, "lines", line => new OrderLine(Text(line, "name"), Math.Max(1, Number(line, "count")), Sum(line, "price"), Text(line, "choice")));

    public static Money? Sum(JsonElement json, string key) =>
        Has(json, key, out JsonElement sum) && sum.TryGetProperty("amount", out JsonElement amount) && amount.ValueKind == JsonValueKind.Number && amount.TryGetInt64(out long many)
            ? new Money(many, Text(sum, "currency"))
            : null;

    private static BusinessButton Button(JsonElement json) => new(
        Text(json, "kind"), Text(json, "id"), Text(json, "text"), Text(json, "value"), (uint)Math.Max(0, Number(json, "index")), Sum(json, "sum"));

    private static PickSection Section(JsonElement json) => new(
        Text(json, "title"),
        Each(json, "rows", row => new BusinessButton("reply", Text(row, "id"), Text(row, "title"))),
        Each(json, "rows", row => Text(row, "description")));

    private static bool Has(JsonElement json, string key, out JsonElement value) =>
        json.TryGetProperty(key, out value) && value.ValueKind == JsonValueKind.Object;

    private static string Text(JsonElement json, string key) =>
        json.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static int Number(JsonElement json, string key) =>
        json.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : 0;

    private static List<T> Each<T>(JsonElement json, string key, Func<JsonElement, T> made)
    {
        var all = new List<T>();
        if (json.TryGetProperty(key, out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement one in list.EnumerateArray())
            {
                if (one.ValueKind == JsonValueKind.Object)
                {
                    all.Add(made(one));
                }
            }
        }
        return all;
    }
}
