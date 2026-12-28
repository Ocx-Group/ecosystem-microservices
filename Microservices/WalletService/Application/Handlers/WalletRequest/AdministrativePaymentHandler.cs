using Ecosystem.Domain.Core.Caching;
using Ecosystem.WalletService.Application.Extensions;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.WalletRequest;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Enums;
using Ecosystem.WalletService.Domain.Extensions;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.WalletRequest;
using WalletRequestModel = Ecosystem.WalletService.Domain.Requests.WalletRequest.WalletRequest;
using Ecosystem.WalletService.Domain.Responses;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Handlers.WalletRequest;

public class AdministrativePaymentHandler : IRequestHandler<AdministrativePaymentCommand, ResultResponse<int>>
{
    private readonly IWalletRequestRepository _walletRequestRepository;
    private readonly IAccountServiceAdapter _accountServiceAdapter;
    private readonly ICacheService _cacheService;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<AdministrativePaymentHandler> _logger;
    private readonly IConfigurationAdapter _configurationAdapter;
    private readonly IOperationLock _operationLock;

    public AdministrativePaymentHandler(
        IWalletRequestRepository walletRequestRepository,
        IAccountServiceAdapter accountServiceAdapter,
        ICacheService cacheService,
        ITenantContext tenantContext,
        IConfigurationAdapter configurationAdapter,
        IOperationLock operationLock,
        ILogger<AdministrativePaymentHandler> logger)
    {
        _walletRequestRepository = walletRequestRepository;
        _accountServiceAdapter = accountServiceAdapter;
        _cacheService = cacheService;
        _tenantContext = tenantContext;
        _configurationAdapter = configurationAdapter;
        _operationLock = operationLock;
        _logger = logger;
    }

    public async Task<ResultResponse<int>> Handle(AdministrativePaymentCommand command, CancellationToken cancellationToken)
    {
        var requestIds = command.RequestIds;
        var brandId = _tenantContext.TenantId;
        var brandConfiguration = await _configurationAdapter.GetBrandConfiguration(
            brandId,
            cancellationToken);

        if (brandConfiguration is null)
            return ResultResponse<int>.Fail("Configuración de marca no disponible");

        if (requestIds.Length == 0)
            return ResultResponse<int>.Fail("No se proporcionaron IDs de solicitudes");

        await using var turn = await _operationLock.AcquireAsync(OperationLockKeys.Payouts(brandId), cancellationToken);
        var requests = (await _walletRequestRepository.GetWalletRequestsByIds(requestIds.ToList()))
            .Where(r => r.BrandId == brandId && r.Type == nameof(WalletRequestType.withdrawal_request))
            .ToList();

        if (!requests.Any())
            return ResultResponse<int>.Fail("No se encontraron solicitudes pendientes");

        // With the turn taken nobody else is paying them: one that is still "paying" was left unconfirmed.
        var unconfirmed = requests.Where(r => r.Status == WalletRequestStatus.paying.ToByte()).Select(r => r.Id).ToList();
        var nonPendingRequests = requests
            .Where(r => r.Status != WalletRequestStatus.pending.ToByte() && !unconfirmed.Contains(r.Id)).ToList();
        if (nonPendingRequests.Any())
            return ResultResponse<int>.Fail(
                $"Existen {nonPendingRequests.Count} solicitudes que no están en estado pendiente");

        var userIds = requests.Select(x => x.AffiliateId).Distinct().ToList();
        var userInfoTasks = userIds.Select(id =>
            _accountServiceAdapter.GetUserInfo(id, brandId)).ToArray();
        var userInfoArray = await Task.WhenAll(userInfoTasks);
        var userInfoMap = userInfoArray
            .Where(u => u != null)
            .ToDictionary(u => u!.Id, u => u);

        var paymentRequests = requests
            .Where(r => userInfoMap.ContainsKey(r.AffiliateId))
            .Select(r => new WalletPaymentRequest
            {
                Id = r.Id,
                AffiliateId = r.AffiliateId,
                AffiliateUserName = userInfoMap[r.AffiliateId]!.UserName!,
                Amount = r.Amount
            })
            .ToList();

        if (!paymentRequests.Any())
            return ResultResponse<int>.Fail("No se pudo obtener información de los usuarios");

        var adminUserName = brandConfiguration.AdminUserName;

        var (success, processedCount, errorMessage) = await ProcessAsync(paymentRequests, unconfirmed, brandId, adminUserName);

        if (!success)
            return ResultResponse<int>.Fail($"Error al procesar pagos: {errorMessage}");

        var affiliateIds = paymentRequests.Select(p => p.AffiliateId).Distinct();
        await Task.WhenAll(affiliateIds.Select(id => _cacheService.InvalidateBalanceAsync(id)));

        return ResultResponse<int>.Ok(processedCount);
    }

    private async Task<(bool Success, int ProcessedCount, string? ErrorMessage)> ProcessAsync(
        List<WalletPaymentRequest> requests, List<long> unconfirmed, long brandId, string adminUserName)
    {
        // The stored procedure works with pending requests.
        foreach (var id in unconfirmed) await _walletRequestRepository.TryReturnToPendingAsync(id);

        try
        {
            return await _walletRequestRepository.ProcessAdministrativePaymentAsync(requests, brandId, adminUserName);
        }
        finally
        {
            // Whatever it did not close stays unconfirmed, so that nobody sends it again.
            foreach (var id in unconfirmed) await _walletRequestRepository.TryStartPayoutAsync(id);
        }
    }
}
