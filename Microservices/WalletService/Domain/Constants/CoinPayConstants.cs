namespace Ecosystem.WalletService.Domain.Constants;

public static class CoinPayConstants
{
    /// <summary>Named <see cref="System.Net.Http.IHttpClientFactory"/> client pointing at CoinPay's base URL.</summary>
    public const string HttpClientName = "CoinPay";

    /// <summary>Route the provider posts notifications to; excluded from tenant resolution.</summary>
    public const string WebhookPath = "/api/v1/CoinPay/Webhook";

    public const string WithdrawalDetail = "Retiro de fondos en coinpay";

    /// <summary>Network where each brand moves its USDT.</summary>
    public static int UsdtNetworkOf(long brandId) => brandId == 1 ? Constants.UsdtIdNetwork : Constants.BnbIdNetwork;

    /// <summary>
    /// Whether a currency is USDT, by its number or by its code. Null when neither was given.
    /// </summary>
    public static bool? IsUsdt(decimal? id, params string?[] codes)
    {
        if (id is null or 0 && codes.All(string.IsNullOrWhiteSpace)) return null;
        return id == Constants.UsdtIdCurrency
               || codes.Any(code => code?.Trim().StartsWith("USDT", StringComparison.OrdinalIgnoreCase) == true);
    }
}
