using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Constants;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class EmailConfirmationHandler : IRequestHandler<EmailConfirmationCommand, bool>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IEmailConfirmations _confirmations;

    public EmailConfirmationHandler(
        IUserAffiliateInfoRepository repo, ITenantContext tenantContext, IEmailConfirmations confirmations)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _confirmations = confirmations;
    }

    public async Task<bool> Handle(EmailConfirmationCommand request, CancellationToken ct)
    {
        var user = await _confirmations.FindAsync(request.Code, _tenantContext.TenantId);
        if (user is null) return false;

        user.EmailVerification = true;
        // Whoever already sent their document, or was approved, does not start again.
        if (string.IsNullOrEmpty(user.StatusActivation)
            || user.StatusActivation == nameof(AccountServiceConstants.AffiliateStatus.Confirmación_Pendiente))
            user.StatusActivation = nameof(AccountServiceConstants.AffiliateStatus.Identificación_Pendiente);

        await _repo.UpdateAffiliateAsync(user);
        return true;
    }
}
