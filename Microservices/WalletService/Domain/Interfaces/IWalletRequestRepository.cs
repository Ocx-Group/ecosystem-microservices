using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Requests.WalletRequest;

namespace Ecosystem.WalletService.Domain.Interfaces;

public interface IWalletRequestRepository
{
    Task<List<WalletsRequest>> GetAllWalletsRequests(long brandId);
    Task<decimal>               GetTotalWalletRequestAmount(long brandId);
	Task<List<WalletsRequest>> GetAllWalletRequestByAffiliateId(int id);
    Task<List<WalletsRequest>> GetWalletRequestsByIds(List<long>     ids);
    Task<WalletsRequest?> CreateWalletRequestAsync(WalletsRequest   request);
    Task UpdateBulkWalletRequestsAsync(List<WalletsRequest>         request);
    Task<WalletsRequest> DeleteWalletRequestAsync(WalletsRequest   request);
    Task<decimal> GetTotalWalletRequestAmountByAffiliateId(int       id, long brandId);
    Task<List<WalletsRequest>> GetAllWalletRequestRevertTransaction(long brandId);
    Task<WalletsRequest?> GetWalletRequestsByInvoiceNumber(int     invoiceId);
    Task<WalletsRequest> UpdateWalletRequestsAsync(WalletsRequest requests);
    Task<decimal?> GetTotalWithdrawnByAffiliateId(long affiliateId);
    Task<WalletsRequest?> GetByIdAsync(int id);

    /// <summary>Takes a pending request to pay it. Only one caller gets it.</summary>
    Task<bool> TryStartPayoutAsync(long id);

    /// <summary>Gives back a request that was taken and not paid.</summary>
    Task<bool> TryReturnToPendingAsync(long id);

    Task MarkAsPaidAsync(long id);

    /// <summary>What was handed over to a provider and is not charged yet.</summary>
    Task<decimal> GetTotalBeingPaidAsync(int affiliateId, long brandId);

    Task<(bool Success, int ProcessedCount, string? ErrorMessage)> ProcessAdministrativePaymentAsync(List<WalletPaymentRequest> requests,
        long brandId, string adminUserName);
}