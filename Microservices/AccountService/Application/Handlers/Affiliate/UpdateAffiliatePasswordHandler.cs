using AutoMapper;
using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Events;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class UpdateAffiliatePasswordHandler : IRequestHandler<UpdateAffiliatePasswordCommand, UsersAffiliatesDto?>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly IPasswordAttemptGuard _attempts;
    private readonly IEventBus _eventBus;
    private readonly ISessionStates _sessions;
    private readonly IAffiliateAccessTokenIssuer _tokens;

    public UpdateAffiliatePasswordHandler(
        IUserAffiliateInfoRepository repo,
        ITenantContext tenantContext,
        IMapper mapper,
        IPasswordAttemptGuard attempts,
        IEventBus eventBus,
        ISessionStates sessions,
        IAffiliateAccessTokenIssuer tokens)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _mapper = mapper;
        _attempts = attempts;
        _eventBus = eventBus;
        _sessions = sessions;
        _tokens = tokens;
    }

    public async Task<UsersAffiliatesDto?> Handle(UpdateAffiliatePasswordCommand request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.Password) || !PasswordHelper.IsAcceptable(request.NewPassword))
            return null;

        var user = await _repo.GetAffiliateByIdAsync(request.Id, _tenantContext.TenantId);
        if (user is null) return null;

        if (await _attempts.TryAsync($"session:affiliate:{user.Id}", "session",
                () => Task.FromResult(PasswordHelper.VerifyPassword(user.Password, request.Password))) is not PasswordAttempt.Accepted)
            return null;

        user.Password = PasswordHelper.HashPassword(request.NewPassword!);
        user = await _repo.UpdateAffiliateAsync(user);
        await _sessions.PasswordChangedAsync(AffiliateAccessTokenIssuer.TokenType, user.Id);

        // If it was not them, this is how they find out, and they can still recover the account.
        await _eventBus.Publish(new SendEmailEvent(
            "password_change_confirmation",
            _tenantContext.TenantId,
            user.Email,
            user.Username,
            new Dictionary<string, string>
            {
                { "userName", user.Username }
            }));

        // Theirs was closed with the others.
        var changed = _mapper.Map<UsersAffiliatesDto>(user);
        changed.Token = _tokens.Issue(user);
        return changed;
    }
}
