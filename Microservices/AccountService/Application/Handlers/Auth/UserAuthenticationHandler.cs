using Ecosystem.AccountService.Application.Commands.Auth;
using AutoMapper;
using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.DTOs.Auth;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ecosystem.AccountService.Application.Handlers.Auth;

public class UserAuthenticationHandler : IRequestHandler<UserAuthenticationCommand, AuthResultDto>
{
    private readonly IUserAffiliateInfoRepository _userAffiliateInfoRepository;
    private readonly IUserRepository _userRepository;
    private readonly ILoginMovementsRepository _loginMovementsRepository;
    private readonly IMasterPasswordVerifier _masterPassword;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly ILogger<UserAuthenticationHandler> _logger;
    private readonly IAdminAccessTokenIssuer _adminAccessTokenIssuer;
    private readonly IAffiliateAccessTokenIssuer _affiliateAccessTokenIssuer;
    private readonly ILoginAttemptGuard _attempts;

    public UserAuthenticationHandler(
        IUserAffiliateInfoRepository userAffiliateInfoRepository,
        IUserRepository userRepository,
        ILoginMovementsRepository loginMovementsRepository,
        IMasterPasswordVerifier masterPassword,
        ITenantContext tenantContext,
        IMapper mapper,
        IAdminAccessTokenIssuer adminAccessTokenIssuer,
        IAffiliateAccessTokenIssuer affiliateAccessTokenIssuer,
        ILoginAttemptGuard attempts,
        ILogger<UserAuthenticationHandler> logger)
    {
        _userAffiliateInfoRepository = userAffiliateInfoRepository;
        _userRepository = userRepository;
        _loginMovementsRepository = loginMovementsRepository;
        _masterPassword = masterPassword;
        _tenantContext = tenantContext;
        _mapper = mapper;
        _adminAccessTokenIssuer = adminAccessTokenIssuer;
        _affiliateAccessTokenIssuer = affiliateAccessTokenIssuer;
        _attempts = attempts;
        _logger = logger;
    }

    public async Task<AuthResultDto> Handle(UserAuthenticationCommand request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("[UserAuthenticationHandler] | Request: {UserName}", request.UserName);

        // 1) Try affiliate login
        var affiliate = await _userAffiliateInfoRepository.GetAffiliateByUserNameAuthAsync(
            request.UserName, _tenantContext.TenantId);
        var affiliateAttempt = affiliate?.Password is null
            ? PasswordAttempt.Rejected
            : await TryPassword(LoginAccounts.Affiliate(affiliate.Id), affiliate.Id, affiliate.Password, request);

        if (affiliate is not null && affiliateAttempt is PasswordAttempt.Accepted)
        {
            _logger.LogInformation("[UserAuthenticationHandler] | Affiliate validated: {UserName}", request.UserName);

            var movement = _mapper.Map<LoginMovement>(request);
            movement.AffiliateId = affiliate.Id;
            movement.BrandId = _tenantContext.TenantId;
            await _loginMovementsRepository.CreateAsync(movement);

            var affiliateDto = _mapper.Map<UsersAffiliatesDto>(affiliate);
            affiliateDto.Token = _affiliateAccessTokenIssuer.Issue(affiliate);
            return new AuthResultDto { Affiliate = affiliateDto };
        }

        // 2) Try user login, also when an affiliate has the same name: anyone can sign up with it
        var user = await _userRepository.GetUserByUserNameAsync(
            request.UserName, _tenantContext.TenantId);
        var userAttempt = user?.Password is null
            ? PasswordAttempt.Rejected
            // Support knows the master password, and must not get to decide who the administrators are.
            : await TryPassword(LoginAccounts.PanelUser(user.Id), user.Id, user.Password, request,
                acceptsMasterPassword: !AdminAccessTokenIssuer.IsSuperAdministrator(user));

        if (user is not null && userAttempt is PasswordAttempt.Accepted)
        {
            if (user.Status is false)
            {
                _logger.LogWarning("[UserAuthenticationHandler] | Inactive user: {UserName}", request.UserName);
                return new AuthResultDto { ErrorMessage = "El usuario existe, pero no está activo." };
            }

            _logger.LogInformation("[UserAuthenticationHandler] | User validated: {UserName}", request.UserName);

            var movement = _mapper.Map<LoginMovement>(request);
            movement.AffiliateId = user.Id;
            movement.BrandId = _tenantContext.TenantId;
            await _loginMovementsRepository.CreateAsync(movement);

            var userDto = _mapper.Map<UserDto>(user);
            userDto.Token = _adminAccessTokenIssuer.Issue(user);
            return new AuthResultDto { User = userDto };
        }

        if (affiliateAttempt is not PasswordAttempt.Blocked && userAttempt is not PasswordAttempt.Blocked)
            return new AuthResultDto();

        _logger.LogWarning("[UserAuthenticationHandler] | Too many failed logins: {UserName}, from {Address}",
            request.UserName, request.CallerAddress);
        return new AuthResultDto { ErrorMessage = "Demasiados intentos fallidos. Espera 15 minutos o usa «olvidé mi contraseña»." };
    }

    private Task<PasswordAttempt> TryPassword(
        string account, long accountId, string? hash, UserAuthenticationCommand request, bool acceptsMasterPassword = true)
        => _attempts.TryAsync(
            new LoginAttempt(account, accountId, _tenantContext.TenantId, request.Password,
                request.CallerAddress, request.IpAddress),
            async () => PasswordHelper.VerifyPassword(hash, request.Password)
                        || (acceptsMasterPassword
                            && await _masterPassword.IsValidAsync(_tenantContext.TenantId, request.Password)));
}
