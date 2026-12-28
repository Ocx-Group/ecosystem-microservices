using System.Globalization;
using System.Text.Json;

namespace Ecosystem.WalletService.Domain.Responses;

/// <summary>What CoinPay itself says about a payment, read when a notice claims that it was paid.</summary>
/// <param name="Values">Every text and number of the answer: that is where the purchase is recognised.</param>
public sealed record CoinPayPayment(int StatusId, decimal Amount, IReadOnlySet<string> Values)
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
            return new CoinPayPayment((int)statusId, amount, values);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Find(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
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
