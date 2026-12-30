using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Events;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class ResetPasswordHandler : IRequestHandler<ResetPasswordCommand, bool>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IEventBus _eventBus;
    private readonly IPasswordRecoveryLinks _links;
    private readonly IPasswordAttemptGuard _attempts;
    private readonly ISessionStates _sessions;

    public ResetPasswordHandler(
        IUserAffiliateInfoRepository repo, ITenantContext tenantContext, IEventBus eventBus,
        IPasswordRecoveryLinks links, IPasswordAttemptGuard attempts, ISessionStates sessions)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _eventBus = eventBus;
        _links = links;
        _attempts = attempts;
        _sessions = sessions;
    }

    public async Task<bool> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        if (!PasswordHelper.IsAcceptable(request.Password)) return false;

        var link = await _links.FindAsync(request.VerificationCode, _tenantContext.TenantId);
        if (link is not { Affiliate: var user }) return false;

        user.Password = PasswordHelper.HashPassword(request.Password);
        user.VerificationCode = null;
        if (!user.EmailVerification)
        {
            // Until now the account was of whoever wrote this email in it, and their Google account may be linked.
            user.EmailVerification = true;
            user.GoogleAuthCode = null;
            user.IsGoogleAuth = false;
        }

        await _repo.UpdateAffiliateAsync(user);
        await _sessions.PasswordChangedAsync(AffiliateAccessTokenIssuer.TokenType, user.Id);
        await _attempts.ForgetAsync(LoginAccounts.Affiliate(user.Id));

        await _eventBus.Publish(new SendEmailEvent(
            "password_change_confirmation",
            _tenantContext.TenantId,
            user.Email,
            user.Username,
            new Dictionary<string, string>
            {
                { "userName", user.Username }
            }));

        return true;
    }
}
