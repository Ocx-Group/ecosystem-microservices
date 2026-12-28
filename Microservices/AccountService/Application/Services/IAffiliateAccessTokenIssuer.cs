using Ecosystem.AccountService.Domain.Models;

namespace Ecosystem.AccountService.Application.Services;

public interface IAffiliateAccessTokenIssuer
{
    string Issue(UsersAffiliate affiliate);
}
