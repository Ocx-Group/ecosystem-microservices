using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Events;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class SendEmailToChangePasswordHandler : IRequestHandler<SendEmailToChangePasswordCommand, bool>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IEventBus _eventBus;
    private readonly TimeProvider _clock;

    public SendEmailToChangePasswordHandler(IUserAffiliateInfoRepository repo, ITenantContext tenantContext, IEventBus eventBus, TimeProvider clock)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _eventBus = eventBus;
        _clock = clock;
    }

    public async Task<bool> Handle(SendEmailToChangePasswordCommand request, CancellationToken ct)
    {
        var user = await _repo.GetAffiliateByEmailAsync(request.Email.Trim().ToLower(), _tenantContext.TenantId);
        if (user is null) return false;

        // Asking again and again must not flood the mailbox nor cancel the link that is on its way.
        if (PasswordResetCode.IsStored(user.VerificationCode) &&
            user.UpdatedAt > _clock.GetLocalNow().DateTime.AddMinutes(-1))
            return true;

        var code = PasswordResetCode.Create(_clock.GetUtcNow());
        user.VerificationCode = PasswordResetCode.ToStored(code);
        await _repo.UpdateAffiliateAsync(user);

        await _eventBus.Publish(new SendEmailEvent(
            "password_recovery",
            _tenantContext.TenantId,
            user.Email,
            user.Username,
            new Dictionary<string, string>
            {
                { "userName", user.Username },
                { "verificationCode", code }
            }));

        return true;
    }
}
