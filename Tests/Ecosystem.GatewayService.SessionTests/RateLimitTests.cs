using System.Net;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// One caller using up its requests must not leave the others without theirs. Each test uses accounts and
/// addresses of its own, because they all share the same gateway.
/// </summary>
public sealed class RateLimitTests(LimitedGatewayFixture gateway) : IClassFixture<LimitedGatewayFixture>
{
    private const string PublicPage = "/api/v1/auth/countries";
    private const string Login = "/api/v1/auth/login";

    [Fact]
    public async Task VisitorsUsingUpTheirs_DoNotAffectWhoeverIsSignedIn()
    {
        Assert.Equal(LimitedGatewayFixture.PermitLimit, await CountAcceptedAsync("GET", PublicPage, "203.0.113.1"));

        Assert.True(await IsAcceptedAsync("GET", PublicPage, "203.0.113.1", Session("affiliate", 101)));
    }

    [Fact]
    public async Task EachAccount_HasItsOwn()
    {
        Assert.Equal(LimitedGatewayFixture.PermitLimit, await CountAcceptedAsync(
            "GET", PublicPage, "203.0.113.2", _ => Session("affiliate", 201)));

        Assert.True(await IsAcceptedAsync("GET", PublicPage, "203.0.113.2", Session("affiliate", 202)));
        // The panel numbers its users on its own, so the same number is someone else.
        Assert.True(await IsAcceptedAsync("GET", PublicPage, "203.0.113.2", Session("admin", 201)));
    }

    /// <summary>What counts is the account: signing in again does not start over.</summary>
    [Fact]
    public async Task NewSession_DoesNotGiveMore()
        => Assert.Equal(LimitedGatewayFixture.PermitLimit, await CountAcceptedAsync(
            "GET", PublicPage, "203.0.113.3",
            i => SessionTokens.Create("affiliate", expiresIn: TimeSpan.FromMinutes(5 + i), account: "301")));

    [Fact]
    public async Task SessionThatIsNotValid_CountsAsAVisitor()
        => Assert.Equal(LimitedGatewayFixture.PermitLimit, await CountAcceptedAsync(
            "GET", PublicPage, "203.0.113.4",
            i => SessionTokens.Create("affiliate", key: "another-signing-key-with-at-least-32-bytes", account: $"{400 + i}")));

    /// <summary>Otherwise whoever still has an old one could leave the owner without service.</summary>
    [Fact]
    public async Task SessionClosedByAPasswordChange_DoesNotUseUpTheOnesOfTheOwner()
    {
        gateway.Sessions.Set("affiliate", 501, "new");
        var (old, current) = (
            SessionTokens.Create("affiliate", account: "501", stamp: "old"),
            SessionTokens.Create("affiliate", account: "501", stamp: "new"));

        Assert.Equal(LimitedGatewayFixture.PermitLimit, await CountAcceptedAsync("GET", PublicPage, "203.0.113.10", _ => old));

        Assert.True(await IsAcceptedAsync("GET", PublicPage, "198.51.100.10", current));
    }

    [Fact]
    public async Task EachAddress_HasItsOwn()
    {
        await CountAcceptedAsync("GET", PublicPage, "203.0.113.5");

        Assert.True(await IsAcceptedAsync("GET", PublicPage, "198.51.100.5"));
    }

    [Theory]
    [InlineData("203.0.113.61", "POST", "/api/v1/auth/login")]
    [InlineData("203.0.113.62", "POST", "/api/v1/AUTH/Login/")]
    [InlineData("203.0.113.63", "POST", "/api/v1/auth/%6Cogin")]
    [InlineData("203.0.113.64", "POST", "/api/v1/userAffiliateInfo/sendEmailToChangePassword")]
    [InlineData("203.0.113.65", "POST", "/api/v1/userAffiliateInfo/resetPassword")]
    public async Task SigningIn_HasALowerLimitAndLeavesTheRestAlone(string address, string method, string path)
    {
        Assert.Equal(LimitedGatewayFixture.LoginPermitLimit, await CountAcceptedAsync(method, path, address));

        Assert.True(await IsAcceptedAsync("GET", PublicPage, address));
        Assert.True(await IsAcceptedAsync("POST", Login, "198.51.100.6" + address[^1]));
    }

    [Fact]
    public async Task VisitorsUsingUpTheirs_DoNotKeepAnyoneFromSigningIn()
    {
        await CountAcceptedAsync("GET", PublicPage, "203.0.113.7");

        Assert.True(await IsAcceptedAsync("POST", Login, "203.0.113.7"));
    }

    /// <summary>A session does not give more attempts to sign in.</summary>
    [Fact]
    public async Task SigningIn_IsLimitedWithASessionToo()
        => Assert.Equal(LimitedGatewayFixture.LoginPermitLimit, await CountAcceptedAsync(
            "POST", Login, "203.0.113.8", i => Session("affiliate", 800 + i)));

    [Fact]
    public async Task ProtectedRoutes_CountForTheAccount()
    {
        Assert.Equal(LimitedGatewayFixture.PermitLimit, await CountAcceptedAsync(
            "GET", "/api/v1/wallet/getAllWallets", "203.0.113.9", _ => Session("admin", 901)));

        Assert.True(await IsAcceptedAsync("GET", "/api/v1/wallet/getAllWallets", "203.0.113.9", Session("admin", 902)));
    }

    private static string Session(string tokenType, int account) => SessionTokens.Create(tokenType, account: $"{account}");

    private async Task<int> CountAcceptedAsync(
        string method, string path, string address, Func<int, string>? session = null)
    {
        var accepted = 0;
        for (var i = 0; i < 2 * LimitedGatewayFixture.PermitLimit; i++)
            if (await IsAcceptedAsync(method, path, address, session?.Invoke(i))) accepted++;
        return accepted;
    }

    private async Task<bool> IsAcceptedAsync(string method, string path, string address, string? session = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-Real-IP", address);
        if (session is not null) request.Headers.Add("X-Session-Token", session);
        using var response = await gateway.Client.SendAsync(request);
        if (response.StatusCode is HttpStatusCode.TooManyRequests) return false;

        Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
        return true;
    }
}
