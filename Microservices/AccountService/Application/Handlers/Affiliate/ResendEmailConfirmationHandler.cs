using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class ResendEmailConfirmationHandler : IRequestHandler<ResendEmailConfirmationCommand, bool>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IEmailConfirmations _confirmations;

    public ResendEmailConfirmationHandler(
        IUserAffiliateInfoRepository repo, ITenantContext tenantContext, IEmailConfirmations confirmations)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _confirmations = confirmations;
    }

    public async Task<bool> Handle(ResendEmailConfirmationCommand request, CancellationToken ct)
    {
        var user = await _repo.GetAffiliateByIdAsync(request.AffiliateId, _tenantContext.TenantId);
        if (user is null) return false;

        await _confirmations.SendAsync(user);
        return true;
    }
}
