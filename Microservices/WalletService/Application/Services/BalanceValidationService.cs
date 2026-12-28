using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Services;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Services;

public class BalanceValidationService : IBalanceValidationService
{
    private readonly IWalletRepository _walletRepository;
    private readonly IWalletRequestRepository _walletRequestRepository;
    private readonly ILogger<BalanceValidationService> _logger;

    public BalanceValidationService(
        IWalletRepository walletRepository,
        IWalletRequestRepository walletRequestRepository,
        ILogger<BalanceValidationService> logger)
    {
        _walletRepository = walletRepository;
        _walletRequestRepository = walletRequestRepository;
        _logger = logger;
    }

    public async Task<BalanceValidationResult> ValidateBalance(
        int affiliateId,
        long brandId,
        decimal requiredAmount)
    {
        var availableBalance = await GetSpendableBalance(affiliateId, brandId);

        // Charging a negative amount would add money instead of taking it.
        if (requiredAmount <= 0 || requiredAmount > availableBalance)
        {
            _logger.LogWarning(
                "Insufficient balance for affiliate {AffiliateId}: required {Required}, available {Available}",
                affiliateId, requiredAmount, availableBalance);
            return BalanceValidationResult.InsufficientFunds(availableBalance);
        }

        return BalanceValidationResult.Success(availableBalance);
    }

    public async Task<decimal> GetSpendableBalance(int affiliateId, long brandId)
    {
        // Read first: if a withdrawal is paid in between, it is seen in both places and never in neither.
        var requested = await _walletRequestRepository.GetTotalWalletRequestAmountByAffiliateId(affiliateId, brandId);

        // Negative requests were accepted for a while. They must not give anything back.
        return await GetBalance(affiliateId, brandId) - Math.Max(requested, 0);
    }

    public async Task<decimal> GetPayableBalance(int affiliateId, long brandId)
    {
        var beingPaid = await _walletRequestRepository.GetTotalBeingPaidAsync(affiliateId, brandId);
        return await GetBalance(affiliateId, brandId) - beingPaid;
    }

    private async Task<decimal> GetBalance(int affiliateId, long brandId)
    {
        var balance = await _walletRepository.GetAvailableBalanceByAffiliateId(affiliateId, brandId);
        var reverse = await _walletRepository.GetReverseBalanceByAffiliateId(affiliateId, brandId) ?? 0;
        return balance - reverse;
    }
}
