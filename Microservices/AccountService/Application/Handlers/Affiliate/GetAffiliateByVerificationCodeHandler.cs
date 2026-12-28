using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Queries.Affiliate;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class GetAffiliateByVerificationCodeHandler
    : IRequestHandler<GetAffiliateByVerificationCodeQuery, PasswordResetLinkDto?>
{
    private readonly IPasswordRecoveryLinks _links;
    private readonly ITenantContext _tenantContext;

    public GetAffiliateByVerificationCodeHandler(IPasswordRecoveryLinks links, ITenantContext tenantContext)
    {
        _links = links;
        _tenantContext = tenantContext;
    }

    public async Task<PasswordResetLinkDto?> Handle(GetAffiliateByVerificationCodeQuery request, CancellationToken ct)
        => await _links.FindAsync(request.VerificationCode, _tenantContext.TenantId) is var (affiliate, sentAt)
            ? new PasswordResetLinkDto(affiliate.Username, sentAt)
            : null;
}
