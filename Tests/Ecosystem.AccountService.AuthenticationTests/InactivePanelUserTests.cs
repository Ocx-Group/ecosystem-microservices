using Ecosystem.AccountService.Domain.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// A panel user marked as inactive cannot sign in, and the sessions they had open are closed. Marking them as
/// active again is all they need to come back.
/// </summary>
public sealed class InactivePanelUserTests : IAsyncLifetime
{
    private const string Password = "Admin#2026";
    private const string Inactive = "El usuario existe, pero no está activo.";

    private readonly AccountApi _api = new();

    private User Admin => _api.Users.Rows.Single(row => row.Id == 1);

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _api.Users.Rows.Add(new User
        {
            Id = 7, Username = "raiz", Email = "raiz@example.com", BrandId = AccountApi.BrandId, Status = true,
            Rol = new Role { Name = "SUPER_ADMIN" },
        });
    }

    public Task DisposeAsync() => _api.DisposeAsync();

    [Fact]
    public async Task CannotSignInAndIsToldWhy()
    {
        Admin.Status = false;

        var login = await _api.LoginAsync("admin", Password);

        Assert.False((bool)login["success"]!);
        Assert.Equal(Inactive, (string?)login["message"]);
        Assert.DoesNotContain("token", login.ToString());
        Assert.Empty(_api.Logins);
    }

    [Fact]
    public async Task MasterPassword_DoesNotOpenIt()
    {
        _api.MasterPassword = "Maestra#2026";
        Admin.Status = false;

        Assert.False((bool)(await _api.LoginAsync("admin", "Maestra#2026"))["success"]!);
    }

    /// <summary>Only whoever knows the password is told about the account.</summary>
    [Fact]
    public async Task WrongPassword_IsAnsweredLikeAnyOther()
    {
        var active = await _api.LoginAsync("admin", "mala");
        Admin.Status = false;

        var inactive = await _api.LoginAsync("admin", "mala");

        Assert.False((bool)inactive["success"]!);
        Assert.Equal((string?)active["message"], (string?)inactive["message"]);
    }

    [Fact]
    public async Task Deactivating_ClosesTheirSessions()
    {
        await SetActiveAsync(false);

        var state = await StateAsync();

        Assert.Equal(JTokenType.Null, state["stamp"]!.Type);
        Assert.False((bool)state["acceptsUnstamped"]!);
    }

    [Fact]
    public async Task ActivatingAgain_LetsThemIn()
    {
        await SetActiveAsync(false);
        await SetActiveAsync(true);

        Assert.True((bool)(await _api.LoginAsync("admin", Password))["success"]!);
        Assert.Equal(JTokenType.String, (await StateAsync())["stamp"]!.Type);
    }

    /// <summary>Only what says they are inactive keeps them out, not what does not say.</summary>
    [Fact]
    public async Task UserWithoutThatInformation_StaysIn()
    {
        Admin.Status = null;

        Assert.True((bool)(await _api.LoginAsync("admin", Password))["success"]!);
        Assert.Equal(JTokenType.String, (await StateAsync())["stamp"]!.Type);
    }

    /// <summary>Their profile does not always send it.</summary>
    [Fact]
    public async Task EditingSomethingElse_DoesNotDeactivateThem()
    {
        await _api.SendAsync("PUT", "user/1", new { phone = "555" }, panelUser: 1);

        Assert.Equal((true, "555"), (Admin.Status, Admin.Phone));
        Assert.True((bool)(await _api.LoginAsync("admin", Password))["success"]!);
    }

    /// <summary>An affiliate with the same name is another account.</summary>
    [Fact]
    public async Task AffiliateWithTheSameName_StillSignsIn()
    {
        _api.Affiliates.Rows.Add(AccountApi.NewAffiliate(11, "admin", "Afiliado#2026"));
        Admin.Status = false;

        Assert.True((bool)(await _api.LoginAsync("admin", "Afiliado#2026"))["success"]!);
        Assert.False((bool)(await _api.LoginAsync("admin", Password))["success"]!);
    }

    private Task<JObject> SetActiveAsync(bool active)
        => _api.SendAsync("PUT", "user/1", new { status = active }, panelUser: 7);

    private async Task<JObject> StateAsync()
        => JObject.Parse(await _api.Client.GetStringAsync($"/internal/sessions/admin/1?brandId={AccountApi.BrandId}"));
}
