using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Extensions;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Enums;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Services;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Services;

/// <summary>A request that was taken to be paid, with what is stored and not with what the caller says.</summary>
public sealed record WithdrawalPayout(
    long RequestId, int AffiliateId, string UserName, decimal Amount, string Address, long BrandId);

/// <summary>
/// The steps around sending a withdrawal, whoever sends it: take the request, send the money, and either
/// record it or give the request back. If nobody knows whether the money left, it is neither recorded nor
/// given back.
/// </summary>
public interface IWithdrawalPayouts
{
    /// <summary>Takes a pending request of this brand. If it cannot be paid, says why.</summary>
    Task<(WithdrawalPayout? Payout, string? Problem)> TakeAsync(long requestId, int affiliateId, decimal amount);

    /// <summary>The provider refused it, so it can be paid later.</summary>
    Task GiveBackAsync(WithdrawalPayout payout);

    /// <summary>Charges the account and closes the request. False when it could not be written down.</summary>
    Task<bool> TryRecordAsync(WithdrawalPayout payout, string? adminUserName, string detail, string adminObservation);
}

public sealed class WithdrawalPayouts : IWithdrawalPayouts
{
    public const string Unconfirmed =
        "envío sin confirmar. Compruébalo en el proveedor: si salió, ciérralo con el pago administrativo; si no salió, deniégalo para que lo pidan de nuevo.";

    public const string NotRecorded =
        "el dinero salió, pero no se pudo registrar. Ciérralo con el pago administrativo.";

    /// <summary>The panel sends back the amount it was given, and JavaScript may round it.</summary>
    private const decimal Rounding = 0.005m;

    private readonly IWalletRequestRepository _requests;
    private readonly IWalletRepository _walletRepository;
    private readonly IWalletWithDrawalRepository _withdrawalRepository;
    private readonly IBalanceValidationService _balance;
    private readonly IAccountServiceAdapter _accounts;
    private readonly ICacheService _cacheService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<WithdrawalPayouts> _logger;

    public WithdrawalPayouts(
        IWalletRequestRepository requests,
        IWalletRepository walletRepository,
        IWalletWithDrawalRepository withdrawalRepository,
        IBalanceValidationService balance,
        IAccountServiceAdapter accounts,
        ICacheService cacheService,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ILogger<WithdrawalPayouts> logger)
    {
        _requests = requests;
        _walletRepository = walletRepository;
        _withdrawalRepository = withdrawalRepository;
        _balance = balance;
        _accounts = accounts;
        _cacheService = cacheService;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    public async Task<(WithdrawalPayout? Payout, string? Problem)> TakeAsync(long requestId, int affiliateId, decimal amount)
    {
        var (payout, problem) = await FindAsync(requestId, affiliateId, amount);

        if (payout is not null && !await _requests.TryStartPayoutAsync(requestId))
            (payout, problem) = (null, "ya no está pendiente.");

        if (payout is null)
            _logger.LogWarning("Withdrawal request {RequestId} was not paid: {Problem}", requestId, problem);

        return (payout, problem);
    }

    public async Task GiveBackAsync(WithdrawalPayout payout) => await _requests.TryReturnToPendingAsync(payout.RequestId);

    public async Task<bool> TryRecordAsync(
        WithdrawalPayout payout, string? adminUserName, string detail, string adminObservation)
    {
        try
        {
            await RecordAsync(payout, adminUserName, detail, adminObservation);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Withdrawal request {RequestId} was paid but not recorded: {Amount} to affiliate {AffiliateId}",
                payout.RequestId, payout.Amount, payout.AffiliateId);
            return false;
        }

        try
        {
            await _cacheService.InvalidateBalanceAsync(payout.AffiliateId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The cached balance of affiliate {AffiliateId} was not refreshed", payout.AffiliateId);
        }

        return true;
    }

    private async Task<(WithdrawalPayout? Payout, string? Problem)> FindAsync(long requestId, int affiliateId, decimal amount)
    {
        var brandId = _tenantContext.TenantId;
        var request = await _requests.GetByIdAsync((int)requestId);

        if (request is null || request.BrandId != brandId || request.Type != nameof(WalletRequestType.withdrawal_request))
            return (null, "no existe.");
        if (request.Status == (short)WalletRequestStatus.paying)
            return (null, Unconfirmed);
        if (request.Status != (short)WalletRequestStatus.pending)
            return (null, "ya no está pendiente.");
        if (request.AffiliateId != affiliateId || Math.Abs(request.Amount - amount) > Rounding)
            return (null, "los datos no coinciden con lo que se pidió. Recarga la lista.");
        if (request.Amount <= 0)
            return (null, "el monto no es válido.");

        var balance = await _balance.GetPayableBalance(request.AffiliateId, brandId);
        if (balance < request.Amount)
            return (null, FormattableString.Invariant($"la cuenta tiene {balance:0.##} y se piden {request.Amount:0.##}."));

        var user = await _accounts.GetUserInfo(request.AffiliateId, brandId);
        if (user?.UserName is null)
            return (null, "no se encontró al afiliado.");

        var addresses = await _accounts.GetAffiliateBtcByAffiliateId(request.AffiliateId, brandId);
        var address = addresses?.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Address))?.Address;
        if (address is null)
            return (null, "el afiliado no tiene una dirección de retiro.");

        return (new WithdrawalPayout(request.Id, request.AffiliateId, user.UserName, request.Amount, address, brandId), null);
    }

    private async Task RecordAsync(WithdrawalPayout payout, string? adminUserName, string detail, string adminObservation)
    {
        var now = DateTime.UtcNow;

        await _unitOfWork.BeginTransactionAsync();
        try
        {
            // One after the other: they share the DbContext.
            await _walletRepository.CreateWalletAsync(new Wallet
            {
                AffiliateId = payout.AffiliateId,
                UserId = Constants.AdminUserId,
                Credit = Constants.EmptyValue,
                Debit = payout.Amount,
                Deferred = Constants.EmptyValue,
                Status = true,
                Concept = Constants.SendFundsConcept,
                Support = 1,
                Date = now,
                Compression = true,
                // An account cannot have two movements with the same concept and detail.
                Detail = $"{detail} - Solicitud {payout.RequestId}",
                CreatedAt = now,
                UpdatedAt = now,
                AffiliateUserName = payout.UserName,
                AdminUserName = adminUserName,
                ConceptType = nameof(WalletConceptType.balance_transfer),
                BrandId = payout.BrandId
            });

            await _withdrawalRepository.CreateWalletWithdrawalAsync(new WalletsWithdrawal
            {
                AffiliateId = payout.AffiliateId,
                AffiliateUserName = payout.UserName,
                Amount = payout.Amount,
                IsProcessed = true,
                Observation = $"{Constants.SendFundsConcept} {payout.RequestId}",
                AdminObservation = adminObservation,
                Date = now,
                ResponseDate = now,
                RetentionPercentage = Constants.EmptyValue,
                Status = true,
                CreatedAt = now,
                UpdatedAt = now
            });

            await _requests.MarkAsPaidAsync(payout.RequestId);
            await _unitOfWork.CommitAsync();
        }
        catch
        {
            await _unitOfWork.RollbackAsync();
            throw;
        }
    }
}
