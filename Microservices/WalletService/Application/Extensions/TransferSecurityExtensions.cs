using Ecosystem.WalletService.Domain.Requests.TransferBalanceRequest;
using Ecosystem.WalletService.Domain.Responses;

namespace Ecosystem.WalletService.Application.Extensions;

public static class TransferSecurityExtensions
{
    /// <summary>
    /// The code was mailed to the account that pays. Without a pending code there is nothing to compare with,
    /// so an empty one is never valid.
    /// </summary>
    public static bool IsAuthorizedBy(this TransferBalanceRequest request, UserInfoResponse sender)
        => !string.IsNullOrEmpty(request.SecurityCode)
           && request.SecurityCode == sender.VerificationCode
           && request.FromAffiliateId == sender.Id;
}
