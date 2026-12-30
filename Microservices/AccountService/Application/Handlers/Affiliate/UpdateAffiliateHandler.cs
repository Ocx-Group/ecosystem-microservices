using AutoMapper;
using Ecosystem.AccountService.Application.Commands.Affiliate;
using Ecosystem.AccountService.Application.DTOs;
using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Enums;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;

namespace Ecosystem.AccountService.Application.Handlers.Affiliate;

public class UpdateAffiliateHandler : IRequestHandler<UpdateAffiliateCommand, UsersAffiliatesDto?>
{
    private readonly IUserAffiliateInfoRepository _repo;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly IPasswordAttemptGuard _attempts;

    public UpdateAffiliateHandler(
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

    public async Task<UsersAffiliatesDto?> Handle(UpdateAffiliateCommand request, CancellationToken ct)
    {
        var user = await _repo.GetAffiliateByIdAsync(request.Id, _tenantContext.TenantId);
        if (user is null) return null;

        // Affiliates send these along unchanged; only the administration decides them.
        if (request.IsOwnProfile)
            request = request with { UserName = null, Status = null, Sponsor = null };

        // Without the password it is not a change either, but the copy of the account kept in the browser.
        if (request.IsOwnProfile && string.IsNullOrEmpty(request.CurrentPassword))
            request = request with { Email = null };

        if (!await CanBeIdentifiedByAsync(user, request)) return null;

        // An empty value is not a change. The email is kept as sign-up does: that is how it is looked up.
        if (!string.IsNullOrWhiteSpace(request.UserName)) user.Username = request.UserName.Trim();
        if (IsChange(user.Email, request.Email))
        {
            // Nobody has shown yet that they read the new mailbox, and the codes mailed to the old one end here.
            user.EmailVerification = false;
            user.VerificationCode = null;
        }

        if (!string.IsNullOrWhiteSpace(request.Email)) user.Email = request.Email.Trim().ToLower();
        user.Status = request.Status ?? user.Status;
        user.Name = request.Name ?? user.Name;
        user.LastName = request.LastName ?? user.LastName;
        user.Address = request.Address ?? user.Address;
        user.Identification = request.Identification ?? user.Identification;
        user.Phone = request.Phone ?? user.Phone;
        user.Zipcode = request.ZipCode ?? user.Zipcode;
        user.Country = request.Country ?? user.Country;
        user.Birthday = request.Birthday ?? user.Birthday;
        user.TaxId = request.TaxId ?? user.TaxId;
        user.BeneficiaryName = request.BeneficiaryName ?? user.BeneficiaryName;
        user.LegalAuthorizedFirst = request.LegalAuthorizedFirst ?? user.LegalAuthorizedFirst;
        user.LegalAuthorizedSecond = request.LegalAuthorizedSecond ?? user.LegalAuthorizedSecond;
        user.Sponsor = request.Sponsor ?? user.Sponsor;
        user.TermsConditions = request.TermsConditions ?? user.TermsConditions;
        user.BrandId = _tenantContext.TenantId;
        user.BeneficiaryEmail = request.BeneficiaryEmail ?? user.BeneficiaryEmail;
        user.BeneficiaryPhone = request.BeneficiaryPhone ?? user.BeneficiaryPhone;

        user = await _repo.UpdateAffiliateAsync(user);
        return _mapper.Map<UsersAffiliatesDto>(user);
    }

    /// <summary>
    /// The user name and the email decide who logs in, who receives a transfer and where the link to
    /// recover the password goes, so nobody can take the ones of another account.
    /// </summary>
    private async Task<bool> CanBeIdentifiedByAsync(UsersAffiliate user, UpdateAffiliateCommand request)
    {
        var newEmail = IsChange(user.Email, request.Email) ? request.Email! : string.Empty;
        var newUserName = IsChange(user.Username, request.UserName) ? request.UserName! : string.Empty;
        if (newEmail.Length == 0 && newUserName.Length == 0) return true;

        // A session left open or stolen is not enough to take the account away from its owner.
        if (request.IsOwnProfile &&
            await _attempts.TryAsync($"session:affiliate:{user.Id}", "session", () => Task.FromResult(
                PasswordHelper.VerifyPassword(user.Password, request.CurrentPassword!))) is not PasswordAttempt.Accepted)
            return false;

        return await _repo.CheckAffiliateExistenceAsync(newEmail, newUserName, _tenantContext.TenantId)
            is ExistenceStatus.None;
    }

    private static bool IsChange(string current, string? requested)
        => !string.IsNullOrWhiteSpace(requested)
           && !requested.Trim().Equals(current.Trim(), StringComparison.OrdinalIgnoreCase);
}
