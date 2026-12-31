using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>While the webs are being updated nothing may stop working, with or without a session.</summary>
public sealed class SessionObservationTests(ObservingGatewayFixture gateway) : IClassFixture<ObservingGatewayFixture>
{
    [Theory]
    [MemberData(nameof(SessionProtectionTests.SuperAdministratorRoutes), MemberType = typeof(SessionProtectionTests))]
    [MemberData(nameof(SessionProtectionTests.AdminRoutes), MemberType = typeof(SessionProtectionTests))]
    [MemberData(nameof(SessionProtectionTests.UserRoutes), MemberType = typeof(SessionProtectionTests))]
    [MemberData(nameof(SessionProtectionTests.OwnAccountRoutes), MemberType = typeof(SessionProtectionTests))]
    public async Task ProtectedRoute_KeepsWorkingForEveryone(string method, string path)
    {
        foreach (var session in new[] { null, SessionTokens.Affiliate(), SessionTokens.Admin(), "not-a-token" })
        {
            using var response = await gateway.Client.SendAsync(
                SessionProtectionTests.CreateRequest(method, string.Format(path, 10), session));

            Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
        }
    }

    /// <summary>The services are told the account under another name, so they report but never refuse.</summary>
    [Fact]
    public async Task Service_IsToldTheAccountOnlyToReportIt()
    {
        using var request = SessionProtectionTests.CreateRequest(
            "POST", "/api/v1/wallet/payWithMyBalance", SessionTokens.Affiliate());
        request.Headers.Add("X-Session-Account", "10");
        request.Headers.Add("X-Session-Panel-User", "10");
        using var response = await gateway.Client.SendAsync(request);

        Assert.Equal("", string.Concat(response.Headers.GetValues(GatewayFixture.SeenAccountHeader)));
        Assert.Equal("", string.Concat(response.Headers.GetValues(GatewayFixture.SeenPanelUserHeader)));
        Assert.Equal("9", string.Concat(response.Headers.GetValues(GatewayFixture.ObservedAccountHeader)));
    }

    [Theory]
    [InlineData("/hubs/tickets")]
    [InlineData("/hubs/tickets?access_token=x")]
    public async Task TicketChat_KeepsWorkingForEveryone(string path)
    {
        using var response = await gateway.Client.GetAsync(path);

        Assert.Equal(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
    }
}
