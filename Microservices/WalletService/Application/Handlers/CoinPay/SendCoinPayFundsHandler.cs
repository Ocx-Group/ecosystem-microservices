using System.Net;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.CoinPay;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.DTOs.CoinPayDto;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.CoinPayRequest;
using Ecosystem.WalletService.Domain.Responses;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Handlers.CoinPay;

public class SendCoinPayFundsHandler : IRequestHandler<SendCoinPayFundsCommand, SendFundsDto>
{
    private readonly ICoinPayAdapter _coinPayAdapter;
    private readonly IConfigurationAdapter _configurationAdapter;
    private readonly IWithdrawalPayouts _payouts;
    private readonly IOperationLock _operationLock;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<SendCoinPayFundsHandler> _logger;

    public SendCoinPayFundsHandler(
        ICoinPayAdapter coinPayAdapter,
        IConfigurationAdapter configurationAdapter,
        IWithdrawalPayouts payouts,
        IOperationLock operationLock,
        ITenantContext tenantContext,
        ILogger<SendCoinPayFundsHandler> logger)
    {
        _coinPayAdapter = coinPayAdapter;
        _configurationAdapter = configurationAdapter;
        _payouts = payouts;
        _operationLock = operationLock;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    public async Task<SendFundsDto> Handle(SendCoinPayFundsCommand command, CancellationToken cancellationToken)
    {
        var result = new SendFundsDto();

        if (command.Requests.Length == 0)
            return result;

        var brandId = _tenantContext.TenantId;
        await using var turn = await _operationLock.AcquireAsync(OperationLockKeys.Payouts(brandId), cancellationToken);
        var brandConfig = await _configurationAdapter.GetBrandConfiguration(brandId, cancellationToken);
        var canContinue = true;

        // From here on it is not cancelled: somebody closing the page must not leave a payment halfway.
        foreach (var request in command.Requests)
        {
            if (!canContinue)
            {
                result.FailedResponses.Add(Failed(request, "no se intentó, porque el anterior no se pudo registrar."));
                continue;
            }

            try
            {
                (var response, canContinue) = await PayAsync(request, brandConfig?.AdminUserName);
                (response.StatusCode == Constants.SuccessStatusCode && canContinue
                    ? result.SuccessfulResponses
                    : result.FailedResponses).Add(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Withdrawal {RequestId} could not be processed", request.Id);
                result.FailedResponses.Add(Failed(request, "no se pudo procesar. Recarga la lista para ver cómo quedó."));
            }
        }

        return result;
    }

    /// <summary>The second value is false when nothing else should be sent.</summary>
    private async Task<(SendFundsResponse Response, bool CanContinue)> PayAsync(
        WithDrawalRequest request, string? adminUserName)
    {
        if (request.Amount != decimal.Truncate(request.Amount))
            return (Failed(request, "CoinPay solo envía montos sin decimales."), true);

        var (payout, problem) = await _payouts.TakeAsync(request.Id, request.AffiliateId, request.Amount);
        if (payout is null)
            return (Failed(request, problem!), true);

        var response = await SendAsync(payout);

        if (response is null)
            return (Failed(request, WithdrawalPayouts.Unconfirmed), true);

        if (response.StatusCode != Constants.SuccessStatusCode)
        {
            _logger.LogWarning(
                "CoinPay refused the withdrawal {RequestId} with status {StatusCode}", request.Id, response.StatusCode);
            await _payouts.GiveBackAsync(payout);
            response.Message = Describe(request, $"CoinPay no lo envió. {response.Message}");
            return (response, true);
        }

        return await _payouts.TryRecordAsync(
            payout, adminUserName, CoinPayConstants.WithdrawalDetail,
            $"{response.Data?.IdTransaction} - {response.Data?.Address ?? "No Address"}")
            ? (response, true)
            : (Failed(request, WithdrawalPayouts.NotRecorded), false);
    }

    /// <summary>Null when it is not known whether the money left.</summary>
    private async Task<SendFundsResponse?> SendAsync(WithdrawalPayout payout)
    {
        try
        {
            return await _coinPayAdapter.SendFunds(new SendFundRequest
            {
                IdCurrency = Constants.UsdtIdCurrency,
                IdNetwork = payout.BrandId == 1 ? Constants.UsdtIdNetwork : Constants.BnbIdNetwork,
                Address = payout.Address,
                Amount = (int)decimal.Round(payout.Amount),
                Details = Constants.SendFundsConcept,
                AmountPlusFee = false
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "It is not known whether the withdrawal {RequestId} left CoinPay", payout.RequestId);
            return null;
        }
    }

    private static SendFundsResponse Failed(WithDrawalRequest request, string problem)
        => new() { StatusCode = (int)HttpStatusCode.Conflict, Message = Describe(request, problem) };

    private static string Describe(WithDrawalRequest request, string problem) => $"Solicitud {request.Id}: {problem}";
}
