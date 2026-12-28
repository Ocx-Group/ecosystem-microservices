using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>While the webs are being updated nothing may stop working, with or without a session.</summary>
public sealed class SessionObservationTests(ObservingGatewayFixture gateway) : IClassFixture<ObservingGatewayFixture>
{
    [Theory]
    [MemberData(nameof(SessionProtectionTests.AdminRoutes), MemberType = typeof(SessionProtectionTests))]
    [MemberData(nameof(SessionProtectionTests.UploadRoutes), MemberType = typeof(SessionProtectionTests))]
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
}
