using AutoMapper;
using Ecosystem.AccountService.Application.Commands.User;
using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.User;

public class UpdateUserHandler : IRequestHandler<UpdateUserCommand, UserDto?>
{
    private readonly IUserRepository _userRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly ISessionAccount _sessionAccount;
    private readonly ISuperAdministration _superAdministration;

    public UpdateUserHandler(
        IUserRepository userRepository, ITenantContext tenantContext, IMapper mapper, ISessionAccount sessionAccount,
        ISuperAdministration superAdministration)
    {
        _userRepository = userRepository;
        _tenantContext = tenantContext;
        _mapper = mapper;
        _sessionAccount = sessionAccount;
        _superAdministration = superAdministration;
    }

    public async Task<UserDto?> Handle(UpdateUserCommand request, CancellationToken cancellationToken)
    {
        // The email of a panel user opens their session with Google, so nobody else changes it either.
        var isSuperAdministrator = await _superAdministration.IsAskingAsync();
        if (!isSuperAdministrator && _sessionAccount.PanelUserId != request.Id)
            return null;

        var user = await _userRepository.GetUserByIdAsync(request.Id, _tenantContext.TenantId);

        if (user is null || string.IsNullOrEmpty(user.Username) || string.IsNullOrEmpty(user.Email))
            return null;

        // A field absent from the payload must leave the stored value untouched.
        user.Username = request.UserName ?? user.Username;
        user.Name = request.Name ?? user.Name;
        user.LastName = request.LastName ?? user.LastName;
        user.Email = request.Email ?? user.Email;
        user.Phone = request.Phone ?? user.Phone;
        user.Address = request.Address ?? user.Address;
        user.Observation = request.Observation ?? user.Observation;
        user.BrandId = _tenantContext.TenantId;

        // The profile of the panel sends these two back with the rest, so they are left as they were without a word.
        if (isSuperAdministrator)
        {
            user.RolId = request.RolId ?? user.RolId;
            user.Status = request.Status ?? user.Status;
        }

        user = await _userRepository.UpdateUserAsync(user);
        return _mapper.Map<UserDto>(user);
    }
}
