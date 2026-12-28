namespace Ecosystem.WalletService.Domain.Services;

public record BalanceValidationResult(
    bool IsSuccess,
    decimal AvailableBalance = 0,
    string? ErrorMessage = null
)
{
    public static BalanceValidationResult Success(decimal balance) => new(true, balance);
    public static BalanceValidationResult InsufficientFunds(decimal available) =>
        new(false, available, $"Saldo insuficiente. Disponible: {available}");
}

public interface IBalanceValidationService
{
    Task<BalanceValidationResult> ValidateBalance(int affiliateId, long brandId, decimal requiredAmount);

    /// <summary>
    /// What the account can still spend: the same amount the webs show as available, without what it has
    /// already asked to withdraw. Read from the database, never from the cache.
    /// </summary>
    Task<decimal> GetSpendableBalance(int affiliateId, long brandId);

    /// <summary>What there is to pay a withdrawal that is already requested.</summary>
    Task<decimal> GetPayableBalance(int affiliateId, long brandId);
}
