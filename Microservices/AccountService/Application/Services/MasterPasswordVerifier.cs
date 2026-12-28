using Ecosystem.AccountService.Application.Helpers;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Caching;
using Microsoft.Extensions.Logging;

namespace Ecosystem.AccountService.Application.Services;

public interface IMasterPasswordVerifier
{
    Task<bool> IsValidAsync(long brandId, string password);
}

/// <summary>
/// The password support uses on the accounts of a brand. It is one for all of them, so its failures are
/// counted together. When there are too many it stops being accepted for a while, and only it: everyone's own
/// password goes on working.
/// </summary>
public sealed class MasterPasswordVerifier(
    IMasterPasswordRepository repository, IAttemptCounter counter, ILogger<MasterPasswordVerifier> logger)
    : IMasterPasswordVerifier
{
    private const int MaxFailures = 100;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public async Task<bool> IsValidAsync(long brandId, string password)
    {
        var stored = await repository.GetMasterPasswordByBrandId((int)brandId);
        if (stored is null) return false;

        var key = $"login:master:{brandId}";
        var isPaused = await counter.AddAsync(key, Window) > MaxFailures;
        if (isPaused)
            logger.LogWarning("Too many failed logins in brand {BrandId}: its master password is paused", brandId);

        var isValid = !isPaused && PasswordHelper.VerifyPassword(stored.Password, password);
        if (isPaused || isValid) await counter.TakeBackAsync(key);
        return isValid;
    }
}
