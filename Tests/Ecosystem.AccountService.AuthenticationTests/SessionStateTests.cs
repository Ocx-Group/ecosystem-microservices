using System.IdentityModel.Tokens.Jwt;
using System.Net;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Infra.Cache;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// Changing the password closes the sessions opened with the previous one. Each session carries the stamp of
/// its password, and the gateway asks this service which one is good now.
/// </summary>
public sealed class SessionStateTests : IAsyncLifetime
{
    private readonly AccountApi _api = new();

    public Task InitializeAsync() => _api.InitializeAsync();
    public Task DisposeAsync() => _api.DisposeAsync();

    [Fact]
    public async Task Login_OpensASessionWithTheStampOfTheAccount()
    {
        var affiliate = (string)(await _api.LoginAsync("maria", AccountApi.Password))["data"]!["token"]!;
        var admin = (string)(await _api.LoginAsync("admin", "Admin#2026"))["data"]!["token"]!;

        Assert.Equal(await StampAsync("affiliate", 9), StampOf(affiliate));
        Assert.Equal(await StampAsync("admin", 1), StampOf(admin));
    }

    [Fact]
    public async Task AffiliateChangingThePassword_KeepsOnlyTheSessionTheyAreUsing()
    {
        var before = StampOf(_api.SessionOf(_api.Maria));

        var answer = await ChangeAffiliateAsync(AccountApi.Password);

        var now = await StampAsync("affiliate", 9);
        Assert.NotEqual(before, now);
        Assert.Equal(now, StampOf((string)answer["data"]!["token"]!));
        Assert.Equal("9", new JwtSecurityTokenHandler().ReadJwtToken((string)answer["data"]!["token"]!).Subject);
    }

    [Fact]
    public async Task PanelUserChangingThePassword_KeepsOnlyTheSessionTheyAreUsing()
    {
        var before = StampOf(_api.AdminSession());

        var answer = await ChangePanelAsync("Admin#2026");

        var now = await StampAsync("admin", 1);
        Assert.NotEqual(before, now);
        Assert.Equal(now, StampOf((string)answer["data"]!["token"]!));
        var claims = new JwtSecurityTokenHandler().ReadJwtToken((string)answer["data"]!["token"]!).Claims.ToList();
        Assert.Contains(claims, claim => claim is { Type: "token_type", Value: "admin" });
        Assert.Contains(claims, claim => claim.Value == "Administrador");
    }

    [Fact]
    public async Task RecoveringThePassword_ClosesEverySession()
    {
        var before = await StampAsync("affiliate", 9);
        await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com");

        await _api.SendAsync("POST", "useraffiliateinfo/resetPassword",
            new { verificationCode = _api.MailedCode("password_recovery"), password = AccountApi.NewPassword });

        Assert.NotEqual(before, await StampAsync("affiliate", 9));
    }

    /// <summary>Nobody but whoever knows the password, or has the mailbox, can close the sessions of an account.</summary>
    [Fact]
    public async Task NothingElse_ClosesThem()
    {
        var before = (Affiliate: await StateAsync("affiliate", 9), Admin: await StateAsync("admin", 1));

        Assert.False((bool)(await ChangeAffiliateAsync("Otra#2026"))["success"]!);
        Assert.False((bool)(await ChangePanelAsync("Otra#2026"))["success"]!);
        await _api.LoginAsync("maria", "Otra#2026");
        await _api.LoginAsync("maria", AccountApi.Password);
        await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com");
        await _api.SendAsync("POST", "useraffiliateinfo/generateVerificationCode/9?checkDate=false");
        await _api.SendAsync("POST", "useraffiliateinfo/resetPassword",
            new { verificationCode = "9-1-00", password = AccountApi.NewPassword });
        var maria = _api.Maria;
        (maria.Name, maria.Email, maria.UpdatedAt) = ("María", "nueva@example.com", DateTime.Now);

        Assert.Equal(before.Affiliate, await StateAsync("affiliate", 9), JToken.EqualityComparer);
        Assert.Equal(before.Admin, await StateAsync("admin", 1), JToken.EqualityComparer);
    }

    // ---- Sessions opened before they carried a stamp --------------------------------------------

    [Fact]
    public async Task SessionsWithoutStamp_GoOnUntilThePasswordChanges()
    {
        Assert.True(await AcceptsUnstampedAsync("affiliate", 9));
        Assert.True(await AcceptsUnstampedAsync("admin", 1));

        await ChangeAffiliateAsync(AccountApi.Password);

        Assert.False(await AcceptsUnstampedAsync("affiliate", 9));
        // Neither the panel nor the other affiliates changed theirs.
        Assert.True(await AcceptsUnstampedAsync("admin", 1));
        Assert.True(await AcceptsUnstampedAsync("affiliate", 10));

        await ChangePanelAsync("Admin#2026");
        Assert.False(await AcceptsUnstampedAsync("admin", 1));
    }

    [Fact]
    public async Task SessionsWithoutStamp_EndWithTheRecoveryToo()
    {
        await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com");
        await _api.SendAsync("POST", "useraffiliateinfo/resetPassword",
            new { verificationCode = _api.MailedCode("password_recovery"), password = AccountApi.NewPassword });

        Assert.False(await AcceptsUnstampedAsync("affiliate", 9));
    }

    /// <summary>They last thirty days, so none is left when the change is forgotten.</summary>
    [Fact]
    public async Task ChangedPassword_IsRememberedForAsLongAsThoseSessionsLast()
    {
        await ChangeAffiliateAsync(AccountApi.Password);

        _api.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));

        Assert.False(await AcceptsUnstampedAsync("affiliate", 9));
    }

    [Fact]
    public async Task ChangedPassword_IsKnownToEveryCopyOfTheService()
    {
        var counter = new MemoryAttemptCounter(TimeProvider.System);
        AccountApi[] copies = [new() { Counter = counter }, new() { Counter = counter }];
        foreach (var copy in copies) await copy.InitializeAsync();

        await copies[0].SendAsync("PUT", "useraffiliateinfo/update_password_user/9",
            new { password = AccountApi.Password, new_password = AccountApi.NewPassword });

        Assert.False((bool)(await StateAsync("affiliate", 9, api: copies[1]))["acceptsUnstamped"]!);
        foreach (var copy in copies) await copy.DisposeAsync();
    }

    // ---- What is answered -----------------------------------------------------------------------

    [Theory]
    [InlineData("affiliate", 999, 7)]
    [InlineData("admin", 999, 7)]
    [InlineData("affiliate", 9, 8)]
    [InlineData("admin", 1, 8)]
    [InlineData("admin", long.MaxValue, 7)]
    public async Task AccountThatDoesNotExist_HasNoSessions(string tokenType, long account, long brand)
    {
        var state = await StateAsync(tokenType, account, brand);

        Assert.Equal(JTokenType.Null, state["stamp"]!.Type);
        Assert.False((bool)state["acceptsUnstamped"]!);
    }

    [Fact]
    public async Task UnknownKindOfSession_IsNotAnswered()
    {
        using var response = await _api.Client.GetAsync("/internal/sessions/other/9?brandId=7");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Otherwise the stamp would tell who shares a password, or serve for another account.</summary>
    [Fact]
    public async Task Stamp_IsDifferentInEachAccountAndSaysNothingOfThePassword()
    {
        var stored = _api.Maria.Password;
        _api.Affiliates.Rows.Single(row => row.Id == 10).Password = stored;
        _api.Users.Rows.Add(new User
        {
            Id = 9, Username = "otro", Email = "otro@example.com", BrandId = AccountApi.BrandId, Password = stored,
            Rol = new Role { Name = "Soporte" },
        });

        string[] stamps =
            [await StampAsync("affiliate", 9), await StampAsync("affiliate", 10), await StampAsync("admin", 9)];

        Assert.Equal(3, stamps.Distinct().Count());
        Assert.All(stamps, stamp => Assert.Matches("^[0-9a-f]{32}$", stamp));
    }

    private static string? StampOf(string token)
        => new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .SingleOrDefault(claim => claim.Type == "pwd_stamp")?.Value;

    private async Task<string> StampAsync(string tokenType, long account)
        => (string)(await StateAsync(tokenType, account))["stamp"]!;

    private async Task<bool> AcceptsUnstampedAsync(string tokenType, long account)
        => (bool)(await StateAsync(tokenType, account))["acceptsUnstamped"]!;

    /// <summary>Asks like the gateway: from inside, without the key of the service.</summary>
    private async Task<JObject> StateAsync(
        string tokenType, long account, long brand = AccountApi.BrandId, AccountApi? api = null)
    {
        using var response = await (api ?? _api).Client.GetAsync($"/internal/sessions/{tokenType}/{account}?brandId={brand}");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return JObject.Parse(text);
    }

    private Task<JObject> ChangeAffiliateAsync(string password)
        => _api.SendAsync("PUT", "useraffiliateinfo/update_password_user/9",
            new { password, new_password = AccountApi.NewPassword });

    private Task<JObject> ChangePanelAsync(string password)
        => _api.SendAsync("PUT", "user/update_password_user/1", new { password, new_password = "Admin#2027-nueva" });
}
