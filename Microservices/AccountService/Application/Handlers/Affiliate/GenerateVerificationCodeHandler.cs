using Ecosystem.AccountService.Application.Adapters;
using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.Events;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class GenerateVerificationCodeHandler : IRequestHandler<GenerateVerificationCodeCommand, bool>
{
    private const int MaxMailsPerHour = 10;

    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IEventBus _eventBus;
    private readonly IWalletServiceAdapter _walletAdapter;
    private readonly IAttemptCounter _counter;

    public GenerateVerificationCodeHandler(
        IUserAffiliateInfoRepository repo,
        ITenantContext tenantContext,
        IEventBus eventBus,
        IWalletServiceAdapter walletAdapter,
        IAttemptCounter counter)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _eventBus = eventBus;
        _walletAdapter = walletAdapter;
        _counter = counter;
    }

    public async Task<bool> Handle(GenerateVerificationCodeCommand request, CancellationToken ct)
    {
        if (request.CheckDate)
        {
            var isDateValid = await _walletAdapter.IsWithdrawalDateAllowed(_tenantContext.TenantId);
            if (!isDateValid) return false;
        }

        var user = await _repo.GetAffiliateByIdAsync(request.Id, _tenantContext.TenantId);
        if (user is null) return false;

        // The last code still works, so whoever needs it already has it in the mailbox.
        if (await _counter.AddAsync($"security-code-mail:{user.Id}", TimeSpan.FromHours(1)) > MaxMailsPerHour
            && VerificationCodeHelper.IsShortCode(user.VerificationCode))
            return true;

        user.VerificationCode = VerificationCodeHelper.GenerateVerificationCode();
        user.Attempts = 0;

        await _eventBus.Publish(new SendEmailEvent(
            "verification_code",
            _tenantContext.TenantId,
            user.Email,
            user.Username,
            new Dictionary<string, string>
            {
                { "userName", user.Username },
                { "verificationCode", user.VerificationCode }
            }));

        await _repo.UpdateVerificationCodeAffiliateAsync(user);
        return true;
    }
}
