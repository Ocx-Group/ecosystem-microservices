using Ecosystem.AccountService.Application.Settings;
using Google.Apis.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

public interface IGoogleTokenValidator
{
    /// <summary>Who signed in with Google, or null when the token is not valid for these webs.</summary>
    Task<GoogleJsonWebSignature.Payload?> ValidateAsync(string idToken);
}

public sealed class GoogleTokenValidator(
    IOptions<GoogleAuthSettings> settings, ILogger<GoogleTokenValidator> logger) : IGoogleTokenValidator
{
    public async Task<GoogleJsonWebSignature.Payload?> ValidateAsync(string idToken)
    {
        var clientIds = settings.Value.ClientIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (clientIds.Length == 0)
        {
            logger.LogWarning("GoogleAuth:ClientIds is not configured.");
            return null;
        }

        try
        {
            return await GoogleJsonWebSignature.ValidateAsync(idToken, new GoogleJsonWebSignature.ValidationSettings
            {
                Audience = clientIds
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Google token validation failed.");
            return null;
        }
    }
}
