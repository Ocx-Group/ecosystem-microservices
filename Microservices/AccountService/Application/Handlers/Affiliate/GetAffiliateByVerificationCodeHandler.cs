using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Queries.Affiliate;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class GetAffiliateByVerificationCodeHandler
    : IRequestHandler<GetAffiliateByVerificationCodeQuery, PasswordResetLinkDto?>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly TimeProvider _clock;

    public GetAffiliateByVerificationCodeHandler(IUserAffiliateInfoRepository repo, ITenantContext tenantContext, TimeProvider clock)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _clock = clock;
    }

    public async Task<PasswordResetLinkDto?> Handle(GetAffiliateByVerificationCodeQuery request, CancellationToken ct)
    {
        var stored = PasswordResetCode.ToStoredIfCurrent(request.VerificationCode, _clock.GetUtcNow());
        if (stored is null) return null;

        var result = await _repo.GetAffiliateByVerificationCodeAsync(stored, _tenantContext.TenantId);
        return result is null ? null : new PasswordResetLinkDto(result.Username, result.UpdatedAt);
    }
}
