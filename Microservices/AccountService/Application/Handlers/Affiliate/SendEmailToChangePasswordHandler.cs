using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.Events;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class SendEmailToChangePasswordHandler : IRequestHandler<SendEmailToChangePasswordCommand, bool>
{
    // Half of what the reset screen gives to open the link, so the last one sent can always be opened.
    private static readonly TimeSpan MailInterval = TimeSpan.FromMinutes(5);

    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IEventBus _eventBus;
    private readonly IPasswordRecoveryLinks _links;
    private readonly IAttemptCounter _counter;

    public SendEmailToChangePasswordHandler(
        IUserAffiliateInfoRepository repo, ITenantContext tenantContext, IEventBus eventBus,
        IPasswordRecoveryLinks links, IAttemptCounter counter)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _eventBus = eventBus;
        _links = links;
        _counter = counter;
    }

    public async Task<bool> Handle(SendEmailToChangePasswordCommand request, CancellationToken ct)
    {
        var user = await _repo.GetAffiliateByEmailAsync(request.Email.Trim().ToLower(), _tenantContext.TenantId);
        // The answer is always the same: it does not tell who is registered.
        if (user is null) return true;

        var key = $"recovery-mail:{user.Id}";
        if (await _counter.AddAsync(key, MailInterval) > 1) return true;

        try
        {
            await SendAsync(user);
            return true;
        }
        catch
        {
            await _counter.ClearAsync(key);
            throw;
        }
    }

    private async Task SendAsync(UsersAffiliate user)
        => await _eventBus.Publish(new SendEmailEvent(
            "password_recovery",
            _tenantContext.TenantId,
            user.Email,
            user.Username,
            new Dictionary<string, string>
            {
                { "userName", user.Username },
                { "verificationCode", await _links.CreateAsync(user) }
            }));
}
