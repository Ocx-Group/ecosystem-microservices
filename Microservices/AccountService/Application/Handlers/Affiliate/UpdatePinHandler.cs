using AutoMapper;
using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class UpdatePinHandler : IRequestHandler<UpdatePinCommand, UsersAffiliatesDto?>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly IPasswordAttemptGuard _attempts;

    public UpdatePinHandler(
        IUserAffiliateInfoRepository repo,
        ITenantContext tenantContext,
        IMapper mapper,
        IPasswordAttemptGuard attempts)
    {
        _repo = repo;
        _tenantContext = tenantContext;
        _mapper = mapper;
        _attempts = attempts;
    }

    public async Task<UsersAffiliatesDto?> Handle(UpdatePinCommand request, CancellationToken ct)
    {
        var user = await _repo.GetAffiliateByIdAsync(request.Id, _tenantContext.TenantId);
        if (user is null) return null;

        if (await _attempts.TryAsync($"session:affiliate:{user.Id}", "session",
                () => Task.FromResult(PasswordHelper.VerifyPassword(user.Password, request.Password))) is not PasswordAttempt.Accepted)
            return null;

        user.SecurityPin = request.SecurityPin;
        user.Usepin = true;
        user = await _repo.UpdateAffiliateAsync(user);
        return _mapper.Map<UsersAffiliatesDto>(user);
    }
}
