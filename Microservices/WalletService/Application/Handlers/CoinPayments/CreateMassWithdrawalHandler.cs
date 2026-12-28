using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.CoinPayments;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Ecosystem.WalletService.Domain.Responses;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Handlers.CoinPayments;

public class CreateMassWithdrawalHandler : IRequestHandler<CreateMassWithdrawalCommand, CoinPaymentWithdrawalResponse?>
{
    private readonly ICoinPaymentsAdapter _adapter;
    private readonly IConfigurationAdapter _configurationAdapter;
    private readonly IWithdrawalPayouts _payouts;
    private readonly IOperationLock _operationLock;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<CreateMassWithdrawalHandler> _logger;

    public CreateMassWithdrawalHandler(
        ICoinPaymentsAdapter adapter,
        IConfigurationAdapter configurationAdapter,
        IWithdrawalPayouts payouts,
        IOperationLock operationLock,
        ITenantContext tenantContext,
        ILogger<CreateMassWithdrawalHandler> logger)
    {
        _adapter = adapter;
        _configurationAdapter = configurationAdapter;
        _payouts = payouts;
        _operationLock = operationLock;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    public async Task<CoinPaymentWithdrawalResponse?> Handle(
        CreateMassWithdrawalCommand command, CancellationToken cancellationToken)
    {
        if (command.Requests.Count == 0)
            return null;

        var brandId = _tenantContext.TenantId;
        await using var turn = await _operationLock.AcquireAsync(OperationLockKeys.Payouts(brandId), cancellationToken);
        var brandConfig = await _configurationAdapter.GetBrandConfiguration(brandId, cancellationToken);

        // The webs list each entry with its reason, and only when the answer as a whole is "ok".
        var result = new Dictionary<string, WithdrawalInfo>();
        var payouts = await TakeAsync(command.Requests, result);

        if (payouts.Count > 0)
        {
            var response = await SendAsync(payouts);

            // From here on it is not cancelled: somebody closing the page must not leave a payment halfway.
            for (var i = 0; i < payouts.Count; i++)
                result[Name(payouts[i].RequestId)] = await CloseAsync(payouts[i], response, i, brandConfig?.AdminUserName);
        }

        return new CoinPaymentWithdrawalResponse { Error = CoinPaymentsConstants.SuccessError, Result = result };
    }

    /// <summary>Takes the requests that can be paid and notes down why the others cannot.</summary>
    private async Task<List<WithdrawalPayout>> TakeAsync(
        IReadOnlyList<CoinPaymentsWithdrawalRequest> requests, Dictionary<string, WithdrawalInfo> result)
    {
        var payouts = new List<WithdrawalPayout>();

        foreach (var request in requests.DistinctBy(r => r.Id))
        {
            WithdrawalPayout? payout = null;
            string? problem;

            try
            {
                (payout, problem) = request.Amount > Constants.CoinPaymentTax
                    ? await _payouts.TakeAsync(request.Id, request.AffiliateId, request.Amount)
                    : (null, "el monto no cubre la comisión.");
            }
            catch (Exception ex)
            {
                // The ones already taken still have to be sent, or they would be left halfway.
                _logger.LogError(ex, "Withdrawal {RequestId} could not be prepared", request.Id);
                problem = "no se pudo procesar. Recarga la lista para ver cómo quedó.";
            }

            if (payout is not null) payouts.Add(payout);
            else result[Name(request.Id)] = new WithdrawalInfo { Error = problem };
        }

        return payouts;
    }

    /// <summary>Null when it is not known whether the money left.</summary>
    private async Task<CoinPaymentWithdrawalResponse?> SendAsync(List<WithdrawalPayout> payouts)
    {
        try
        {
            return await _adapter.CreateMassWithdrawal(payouts.Select(payout => new CoinPaymentMassWithdrawalRequest
            {
                // The account is charged the full amount; the tax is only withheld from what is sent.
                Amount = payout.Amount - Constants.CoinPaymentTax,
                Address = payout.Address,
                Currency = Constants.CoinPaymentsBnbCurrency
            }));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "It is not known whether {Count} withdrawals left CoinPayments", payouts.Count);
            return null;
        }
    }

    private async Task<WithdrawalInfo> CloseAsync(
        WithdrawalPayout payout, CoinPaymentWithdrawalResponse? response, int position, string? adminUserName)
    {
        // The adapter names them wd1..wdN in the order it was given.
        var answer = response is null ? null
            : response.Result is null ? new WithdrawalInfo { Error = response.Error }
            : response.Result.GetValueOrDefault($"wd{position + 1}");

        if (answer?.Error is null)
        {
            _logger.LogError("It is not known whether the withdrawal {RequestId} left CoinPayments", payout.RequestId);
            return new WithdrawalInfo { Error = WithdrawalPayouts.Unconfirmed };
        }

        try
        {
            if (string.Equals(answer.Error, CoinPaymentsConstants.SuccessError, StringComparison.OrdinalIgnoreCase))
                return await _payouts.TryRecordAsync(
                    payout, adminUserName, CoinPaymentsConstants.WithdrawalDetail,
                    $"MassWithdrawal - ConPayments - {payout.Address}")
                    ? answer
                    : new WithdrawalInfo { Error = WithdrawalPayouts.NotRecorded };

            _logger.LogWarning("CoinPayments refused the withdrawal {RequestId}: {Error}", payout.RequestId, answer.Error);
            await _payouts.GiveBackAsync(payout);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Withdrawal {RequestId} was refused but could not be given back", payout.RequestId);
        }

        return answer;
    }

    private static string Name(long requestId) => $"Solicitud {requestId}";
}
