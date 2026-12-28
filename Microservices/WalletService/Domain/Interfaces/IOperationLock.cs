namespace Ecosystem.WalletService.Domain.Interfaces;

/// <summary>
/// One operation at a time over the same money. Checking a balance and charging it are two steps, so two
/// requests that arrive together would both see the money that only one of them can take.
/// </summary>
public interface IOperationLock
{
    /// <summary>Waits for its turn. The turn ends when the result is disposed.</summary>
    /// <exception cref="TimeoutException">The previous operation is taking too long.</exception>
    Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken = default);
}

public static class OperationLockKeys
{
    public static string Balance(int affiliateId, long brandId) => $"balance:{brandId}:{affiliateId}";

    /// <summary>Withdrawals of a brand are paid by one administrator at a time.</summary>
    public static string Payouts(long brandId) => $"payouts:{brandId}";
}
