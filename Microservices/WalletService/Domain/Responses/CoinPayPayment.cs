using System.Globalization;
using System.Text.Json;
using Ecosystem.WalletService.Domain.Constants;

namespace Ecosystem.WalletService.Domain.Responses;

/// <summary>What CoinPay itself says about a payment, read when a notice claims that it was paid.</summary>
/// <param name="Values">Every text and number of the answer: that is where the purchase is recognised.</param>
/// <param name="IsUsdt">Whether the amount is in USDT. Null when the answer does not name the currency.</param>
public sealed record CoinPayPayment(int StatusId, decimal Amount, IReadOnlySet<string> Values, bool? IsUsdt)
{
    /// <summary>True when the payment belongs to the purchase with this deposit address or reference.</summary>
    public bool Mentions(params string?[] candidates)
        => candidates.Any(candidate => !string.IsNullOrWhiteSpace(candidate) && Values.Contains(candidate));

    /// <summary>
    /// The fields come at the root of the answer or inside "data". Null when the status or the amount is
    /// missing: nothing is credited over an answer that is not understood.
    /// </summary>
    public static CoinPayPayment? Parse(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            var payment = Find(root, "data") is { ValueKind: JsonValueKind.Object } data ? data : root;

            if (Find(payment, "transactionStatus") is not { ValueKind: JsonValueKind.Object } status
                || ReadNumber(Find(status, "id")) is not { } statusId
                || ReadNumber(Find(payment, "amount")) is not { } amount)
                return null;

            var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(payment, values);
            return new CoinPayPayment((int)statusId, amount, values, ReadIsUsdt(Find(payment, "currency")));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Find(JsonElement? element, string name)
    {
        if (element is not { ValueKind: JsonValueKind.Object } parent) return null;
        foreach (var property in parent.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return null;
    }

    private static decimal? ReadNumber(JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.Number } number when number.TryGetDecimal(out var value) => value,
        { ValueKind: JsonValueKind.String } text when decimal.TryParse(
            text.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };

    /// <summary>The currency comes as an object, or as its number or code alone.</summary>
    private static bool? ReadIsUsdt(JsonElement? currency)
    {
        var id = currency is { ValueKind: JsonValueKind.Object } details ? Find(details, "id") : currency;
        return CoinPayConstants.IsUsdt(
            ReadNumber(id), ReadText(currency), ReadText(Find(currency, "code")), ReadText(Find(currency, "name")));
    }

    private static string? ReadText(JsonElement? element)
        => element is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static void Collect(JsonElement element, HashSet<string> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject()) Collect(property.Value, values);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) Collect(item, values);
                break;
            case JsonValueKind.String:
                values.Add(element.GetString()!);
                break;
            case JsonValueKind.Number:
                values.Add(element.GetRawText());
                break;
        }
    }
}
