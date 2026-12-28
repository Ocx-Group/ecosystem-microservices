using Ecosystem.AccountService.Domain.Models;

namespace Ecosystem.AccountService.Domain.Interfaces;

public interface ILoginMovementsRepository
{
    Task<List<LoginMovement>> GetLoginMovementsByAffiliateId(int affiliateId, long brandId);

    /// <summary>Only the logins that succeed are kept.</summary>
    Task<bool> HasLoggedInFromAsync(long accountId, long brandId, string ipAddress);

    Task<LoginMovement> CreateAsync(LoginMovement loginMovements);
    Task<LoginMovement> UpdateAsync(LoginMovement loginMovements);
}
