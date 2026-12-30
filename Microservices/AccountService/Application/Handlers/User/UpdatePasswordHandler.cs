using AutoMapper;
using Ecosystem.AccountService.Application.Commands.User;
using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.User;

public class UpdatePasswordHandler : IRequestHandler<UpdatePasswordCommand, UserDto?>
{
    private readonly IUserRepository _userRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly IPasswordAttemptGuard _attempts;
    private readonly ISessionStates _sessions;
    private readonly IAdminAccessTokenIssuer _tokens;

    public UpdatePasswordHandler(
        IUserRepository userRepository, ITenantContext tenantContext, IMapper mapper, IPasswordAttemptGuard attempts,
        ISessionStates sessions, IAdminAccessTokenIssuer tokens)
    {
        _userRepository = userRepository;
        _tenantContext = tenantContext;
        _mapper = mapper;
        _attempts = attempts;
        _sessions = sessions;
        _tokens = tokens;
    }

    public async Task<UserDto?> Handle(UpdatePasswordCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Password) || string.IsNullOrEmpty(request.NewPassword))
            return null;

        var user = await _userRepository.GetUserByIdAsync(request.Id, _tenantContext.TenantId);

        if (user is null)
            return null;

        if (await _attempts.TryAsync($"session:user:{user.Id}", "session",
                () => Task.FromResult(PasswordHelper.VerifyPassword(user.Password, request.Password))) is not PasswordAttempt.Accepted)
            return null;

        user.Password = PasswordHelper.HashPassword(request.NewPassword);
        user = await _userRepository.UpdateUserAsync(user);
        await _sessions.PasswordChangedAsync(AdminAccessTokenIssuer.TokenType, user.Id);

        // Theirs was closed with the others.
        var changed = _mapper.Map<UserDto>(user);
        changed.Token = _tokens.Issue(user);
        return changed;
    }
}
