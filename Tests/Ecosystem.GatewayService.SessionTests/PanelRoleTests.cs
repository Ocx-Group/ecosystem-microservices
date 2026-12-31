using System.IdentityModel.Tokens.Jwt;
using System.Net;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// Each panel user reaches what the menu of their role shows, and nothing else. The user of the tests is number 9.
/// </summary>
public sealed class PanelRoleTests(GatewayFixture gateway) : IClassFixture<GatewayFixture>
{
    private const string Administrator = "Administrador";
    private const string SuperAdministrator = "SUPER_ADMIN";
    private const string SubAdministrator = "subAdministrador";

    /// <summary>The screens of purchases, change of model, returns and wire transfers.</summary>
    private static readonly string[] Purchases =
    [
        "GET /api/v1/invoice/GetAllInvoices?pageSize=5",
        "GET /api/v1/invoice/ExportToExcel",
        "GET /api/v1/invoice/GetAllInvoicesForModelOneAndTwo",
        "POST /api/v1/invoice/ProcessAndReturnBalancesForModels1A1B2",
        "GET /api/v1/walletRequest/getAllWalletRequestRevertTransaction",
        "POST /api/v1/wallet/rejectOrCancelRevertDebitTransaction?option=1",
        "GET /api/v1/paymentTransaction/getAllWireTransfer",
        "POST /api/v1/PaymentTransaction/confirmPayment",
    ];

    /// <summary>The first screen of the panel and the profile picture, which have no role.</summary>
    private static readonly string[] Everyone =
    [
        "GET /api/v1/wallet/GetBalanceInformationAdmin",
        "GET /api/v1/invoice/GetMonthlyPurchasesSummary?months=3",
        "GET /api/v1/userAffiliateInfo/getMonthlyRegistrationsSummary?months=3",
        "GET /api/v1/userAffiliateInfo/get_last_registered_users",
        "GET /api/v1/userAffiliateInfo/getTotalAffiliatesByCountries",
        "POST /api/v1/account-storage/upload",
    ];

    /// <summary>What the panel asks for about the user who is in it. The tests of the other list use number 5.</summary>
    private static readonly string[] OwnUser =
    [
        "GET /api/v1/user/get_user?id={0}",
        "PUT /api/v1/user/{0}",
        "PUT /api/v1/user/update_password_user/{0}",
        "PUT /api/v1/user/update_image_profile_url/{0}",
    ];

    public static TheoryData<string> PurchaseRoutes => [.. Purchases];
    public static TheoryData<string> EveryoneRoutes => [.. Everyone];
    public static TheoryData<string> OwnUserRoutes => [.. OwnUser];

    /// <summary>Every protected route that is not in the lists above, so a new one starts closed.</summary>
    public static TheoryData<string> AdministratorRoutes => [.. AllRoutes().Except(Purchases).Except(Everyone)];

    public static TheoryData<string> SuperAdministratorRoutes => [.. Named(SessionProtectionTests.SuperAdministratorRoutes)];
    public static TheoryData<string> OtherRoutes => [.. AllRoutes().Except(Named(SessionProtectionTests.SuperAdministratorRoutes))];

    private static IEnumerable<string> AllRoutes()
        => Named(SessionProtectionTests.SuperAdministratorRoutes, SessionProtectionTests.AdminRoutes,
            SessionProtectionTests.UserRoutes, SessionProtectionTests.OwnAccountRoutes);

    private static IEnumerable<string> Named(params TheoryData<string, string>[] lists)
        => lists.SelectMany(routes => routes).Select(route => $"{route[0]} {string.Format((string)route[1], 9)}");

    [Theory]
    [MemberData(nameof(OtherRoutes))]
    public async Task Administrators_ReachEverythingElse(string route)
    {
        Assert.True(await IsReachedAsync(route, Administrator));
        Assert.True(await IsReachedAsync(route, SuperAdministrator));
    }

    /// <summary>
    /// An administrator could otherwise make another one: by creating them, by changing the role of a user or the
    /// name of a role, or by leaving another administrator with an email of theirs, which opens the session with Google.
    /// </summary>
    [Theory]
    [MemberData(nameof(SuperAdministratorRoutes))]
    public async Task WhoAdministrates_IsUpToTheSuperAdministratorOnly(string route)
    {
        Assert.True(await IsReachedAsync(route, SuperAdministrator));
        foreach (var role in new[] { Administrator, "super_admin", "SUPER_ADMIN ", "SUPERADMIN" })
            Assert.False(await IsReachedAsync(route, role), role);
    }

    [Theory]
    [InlineData("POST", "/API/V1/USER")]
    [InlineData("POST", "/api/v1/user/")]
    [InlineData("POST", "/api/v1/user//")]
    [InlineData("POST", "/api/v1.0/user")]
    [InlineData("POST", "/api/v1/%75ser")]
    [InlineData("POST", "/api/v1/auth/../user")]
    [InlineData("POST", "/api/v1/user/9/..")]
    [InlineData("PUT", "/api/v1/ROLE/5/")]
    [InlineData("PUT", "/api/v1/user/9/../../role/5")]
    public async Task DisguisedAddress_DoesNotLetAnAdministratorDecideIt(string method, string target)
        => Assert.DoesNotContain(
            GatewayFixture.ReachedPrefix, await gateway.SendRawAsync(method, target, PanelSession(Administrator)));

    /// <summary>
    /// Written as the menu compares them. Affiliate 9 is not panel user 9, so neither is theirs what belongs to
    /// the affiliate with their number.
    /// </summary>
    [Theory]
    [MemberData(nameof(AdministratorRoutes))]
    public async Task OtherRoles_DoNotReachWhatTheirMenuDoesNotShow(string route)
    {
        foreach (var role in new[] { SubAdministrator, "Soporte", "administrador", "Administrador ", "" })
            Assert.False(await IsReachedAsync(route, role), role);
    }

    [Theory]
    [MemberData(nameof(PurchaseRoutes))]
    public async Task Purchases_AreForTheSubadministratorToo(string route)
    {
        Assert.True(await IsReachedAsync(route, SubAdministrator));
        foreach (var role in new[] { "Soporte", "SUBADMINISTRADOR", "" })
            Assert.False(await IsReachedAsync(route, role), role);
    }

    [Theory]
    [MemberData(nameof(EveryoneRoutes))]
    public async Task FirstScreen_IsForEveryPanelUser(string route)
    {
        foreach (var role in new[] { SubAdministrator, "Soporte", "" })
            Assert.True(await IsReachedAsync(route, role), role);
    }

    [Theory]
    [MemberData(nameof(OwnUserRoutes))]
    public async Task OwnUser_IsForEveryPanelUserAndTheRestForTheSuperAdministrator(string route)
    {
        var (own, other) = (string.Format(route, 9), string.Format(route, 10));

        foreach (var role in new[] { SubAdministrator, "Soporte", "" })
        {
            Assert.True(await IsReachedAsync(own, role), role);
            Assert.False(await IsReachedAsync(other, role), role);
        }

        // Administrators see the others, but only change themselves.
        Assert.True(await IsReachedAsync(own, Administrator));
        Assert.Equal(route.StartsWith("GET"), await IsReachedAsync(other, Administrator));
        Assert.True(await IsReachedAsync(other, SuperAdministrator));
        // Affiliate 9 is not panel user 9.
        Assert.False(await IsOpenToAsync(SessionTokens.Affiliate(), own));
    }

    /// <summary>The service reads only one of them, and it may not be the one that was checked.</summary>
    [Theory]
    [InlineData("GET", "/api/v1/user/get_user?id=9&id=10")]
    [InlineData("GET", "/api/v1/user/get_user?id=9&ID=10")]
    [InlineData("GET", "/api/v1/user/get_user")]
    [InlineData("PUT", "/api/v1/user/09")]
    [InlineData("PUT", "/api/v1/user/+9")]
    [InlineData("PUT", "/api/v1/user/9/../10")]
    [InlineData("PUT", "/api/v1/user/%31%30")]
    public async Task DisguisedUser_IsStillSomeoneElse(string method, string target)
        => Assert.DoesNotContain(
            GatewayFixture.ReachedPrefix, await gateway.SendRawAsync(method, target, PanelSession(SubAdministrator)));

    /// <summary>With the sessions that the login really opens: if the role did not arrive, nobody could work.</summary>
    [Theory]
    [InlineData(2001, Administrator, true, true)]
    [InlineData(2002, SuperAdministrator, true, true)]
    [InlineData(2003, SubAdministrator, true, false)]
    [InlineData(2004, null, false, false)]
    public async Task SessionOfTheLogin_CarriesTheRole(int id, string? role, bool purchases, bool credit)
    {
        var user = new User { Id = id, Username = "luis", BrandId = 1, Rol = role is null ? null! : new Role { Name = role } };
        var session = new AdminAccessTokenIssuer(Options.Create(new JwtSettings
        {
            Key = SessionTokens.Key, Issuer = SessionTokens.Issuer, Audience = SessionTokens.Issuer,
        })).Issue(user);
        // What the account service answers about that user.
        var stamp = new JwtSecurityTokenHandler().ReadJwtToken(session).Claims.Single(claim => claim.Type == "pwd_stamp");
        gateway.Sessions.Set("admin", id, stamp.Value, role: AdminAccessTokenIssuer.RoleOf(user));

        Assert.True(await IsOpenToAsync(session, "GET /api/v1/wallet/GetBalanceInformationAdmin"));
        Assert.True(await IsOpenToAsync(session, $"PUT /api/v1/user/{id}"));
        Assert.Equal(purchases, await IsOpenToAsync(session, "GET /api/v1/invoice/GetAllInvoices"));
        Assert.Equal(credit, await IsOpenToAsync(session, "POST /api/v1/wallet/createCreditAdmin"));
    }

    /// <summary>The bell in the header is in every screen of the panel.</summary>
    [Theory]
    [InlineData(SubAdministrator)]
    [InlineData("Soporte")]
    public async Task TicketChat_IsForEveryPanelUser(string role)
    {
        using var response = await gateway.Client.GetAsync($"/hubs/tickets?access_token={PanelSession(role)}");

        Assert.Equal(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The role says nothing without being a session of the panel.</summary>
    [Fact]
    public async Task RoleInTheSessionOfAnAffiliate_OpensNothing()
        => Assert.False(await IsOpenToAsync(
            SessionTokens.Create("affiliate", role: Administrator), "POST /api/v1/wallet/createCreditAdmin"));

    private Task<bool> IsReachedAsync(string route, string role) => IsOpenToAsync(PanelSession(role), route);

    private async Task<bool> IsOpenToAsync(string session, string route)
    {
        var parts = route.Split(' ');
        using var response = await gateway.Client.SendAsync(
            SessionProtectionTests.CreateRequest(parts[0], parts[1], session));
        if ((await response.Content.ReadAsStringAsync()).StartsWith(GatewayFixture.ReachedPrefix)) return true;

        // Not 401: the webs would close a session that is good.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        return false;
    }

    private static string PanelSession(string role) => SessionTokens.Create("admin", role: role);
}

/// <summary>While sessions are not enforced nobody is rejected, whatever their role.</summary>
public sealed class PanelRoleObservationTests(ObservingGatewayFixture gateway) : IClassFixture<ObservingGatewayFixture>
{
    [Theory]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin")]
    [InlineData("POST", "/api/v1/PaymentTransaction/confirmPayment")]
    [InlineData("PUT", "/api/v1/user/10")]
    [InlineData("PUT", "/api/v1/userAffiliateInfo/10")]
    [InlineData("POST", "/api/v1/wallet/payWithMyBalance")]
    public async Task OtherRoles_KeepWorking(string method, string path)
    {
        using var response = await gateway.Client.SendAsync(
            SessionProtectionTests.CreateRequest(method, path, SessionTokens.Create("admin", role: "Soporte")));

        Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
    }
}
