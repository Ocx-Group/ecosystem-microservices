using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Helpers;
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
    private readonly TimeProvider _clock;

    public ResetPasswordHandler(IUserAffiliateInfoRepository repo, ITenantContext tenantContext, IEventBus eventBus, TimeProvider clock)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _eventBus = eventBus;
        _clock = clock;
    }

    public async Task<bool> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        if (!PasswordHelper.IsAcceptable(request.Password)) return false;

        var stored = PasswordResetCode.ToStoredIfCurrent(request.VerificationCode, _clock.GetUtcNow());
        if (stored is null) return false;

        var user = await _repo.GetAffiliateByVerificationCodeAsync(stored, _tenantContext.TenantId);
        if (user is null) return false;

        user.Password = PasswordHelper.HashPassword(request.Password);
        user.VerificationCode = null;
        await _repo.UpdateAffiliateAsync(user);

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
