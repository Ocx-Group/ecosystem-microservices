using System.Globalization;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Domain.Configuration;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ecosystem.WalletService.Application.Services;

/// <summary>What can be believed of a notice: the status and the amount, and nothing else of it.</summary>
public sealed record CoinPaymentsNotice(int Status, decimal AmountReceived);

public interface ICoinPaymentsNoticeVerifier
{
    /// <summary>Null when the notice does not come from CoinPayments, or it cannot be proved.</summary>
    Task<CoinPaymentsNotice?> VerifyAsync(IpnRequest notice, IReadOnlyDictionary<string, string> headers, string rawBody);
}

/// <summary>
/// The notices arrive without a session, so anybody can write one. It counts when CoinPayments signed it
/// and, when the signature does not match, only with what CoinPayments answers about that payment.
/// </summary>
public sealed class CoinPaymentsNoticeVerifier : ICoinPaymentsNoticeVerifier
{
    private readonly ICoinPaymentsAdapter _adapter;
    private readonly ConPayments? _settings;
    private readonly ILogger<CoinPaymentsNoticeVerifier> _logger;

    public CoinPaymentsNoticeVerifier(
        ICoinPaymentsAdapter adapter,
        IOptions<ApplicationConfiguration> appSettings,
        ILogger<CoinPaymentsNoticeVerifier> logger)
    {
        _adapter = adapter;
        _settings = appSettings.Value.ConPayments;
        _logger = logger;
    }

    public async Task<CoinPaymentsNotice?> VerifyAsync(
        IpnRequest notice, IReadOnlyDictionary<string, string> headers, string rawBody)
    {
        if (string.IsNullOrEmpty(notice.txn_id)
            || !string.Equals(notice.ipn_mode, CoinPaymentsConstants.IpnModeHmac, StringComparison.OrdinalIgnoreCase)
            || !headers.TryGetValue(CoinPaymentsConstants.SignatureHeader, out var signature)
            || string.IsNullOrEmpty(signature)
            || string.IsNullOrEmpty(notice.merchant)
            || notice.ipn_type != CoinPaymentsConstants.IpnTypeApi
            || !CoinPaymentsConstants.ValidCurrencies.Contains(notice.currency1))
            return null;

        if (IsSigned(notice, signature, rawBody))
            return new CoinPaymentsNotice(notice.status, ReadAmount(notice.received_amount));

        if (_settings?.RequireIpnSignature == true)
        {
            _logger.LogWarning("CoinPayments notice for {TxnId} rejected: wrong signature", notice.txn_id);
            return null;
        }

        return await AskProviderAsync(notice.txn_id);
    }

    private bool IsSigned(IpnRequest notice, string signature, string rawBody)
        => !string.IsNullOrWhiteSpace(_settings?.IpnSecret)
           && string.Equals(notice.merchant, _settings.MerchantId, StringComparison.Ordinal)
           && _adapter.VerifyIpnSignature(rawBody, signature);

    private async Task<CoinPaymentsNotice?> AskProviderAsync(string txnId)
    {
        var payment = await _adapter.GetTransactionInfo(txnId, full: false);
        if (payment?.Result is null
            || !string.Equals(payment.Error, CoinPaymentsConstants.SuccessError, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogError(
                "CoinPayments notice for {TxnId} ignored: the signature does not match and CoinPayments does not confirm it ({Error})",
                txnId, payment?.Error);
            return null;
        }

        _logger.LogWarning(
            "CoinPayments notice for {TxnId} has a wrong signature; using the status CoinPayments gives: {Status}",
            txnId, payment.Result.Status);

        return new CoinPaymentsNotice(payment.Result.Status, ReadAmount(payment.Result.Receivedf));
    }

    private static decimal ReadAmount(string? amount)
        => decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
