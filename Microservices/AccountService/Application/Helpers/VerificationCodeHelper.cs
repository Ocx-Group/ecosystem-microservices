using System.Security.Cryptography;

namespace Ecosystem.AccountService.Application.Helpers;

public static class VerificationCodeHelper
{
    public static string GenerateVerificationCode(long userId = 0)
    {
        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        return userId > 0 ? $"{userId}-{code}" : code;
    }

    /// <summary>The kind that is mailed to withdraw, and not the others an account may be keeping.</summary>
    public static bool IsShortCode(string? code)
        => code is { Length: 6 } && code.All(char.IsAsciiDigit);
}
