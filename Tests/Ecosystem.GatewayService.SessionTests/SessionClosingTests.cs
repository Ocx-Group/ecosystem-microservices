using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// Changing the password closes the sessions opened with the previous one. Each test uses accounts of its
/// own, because the gateway remembers for a while what it has learnt about each.
/// </summary>
public sealed class SessionClosingTests(ClosingGatewayFixture gateway) : IClassFixture<ClosingGatewayFixture>
{
    private const string UserRoute = "/api/v1/ticketCategories/get_all";
    private const string AdminRoute = "/api/v1/user/get_all";
    private const string HomeRoute = "/api/v1/userAffiliateInfo/get_last_registered_users";

    private static int _unknownAccount = 5000;

    [Theory]
    [InlineData("affiliate", 1001, UserRoute)]
    [InlineData("admin", 1002, AdminRoute)]
    public async Task ChangingThePassword_ClosesTheSessionsOpenedBefore(string tokenType, int account, string route)
    {
        gateway.Sessions.Set(tokenType, account, "old");
        var session = Session(tokenType, account, "old");
        Assert.True(await IsOpenAsync(session, route));

        gateway.Sessions.Set(tokenType, account, "new");
        await Task.Delay(ClosingGatewayFixture.Recheck * 1.2);

        Assert.False(await IsOpenAsync(session, route));
    }

    /// <summary>Whoever changes it goes on at once, although the gateway has just learnt the previous one.</summary>
    [Fact]
    public async Task NewSession_IsGoodRightAway()
    {
        gateway.Sessions.Set("affiliate", 1010, "old");
        Assert.True(await IsOpenAsync(Session("affiliate", 1010, "old")));

        gateway.Sessions.Set("affiliate", 1010, "new");

        Assert.True(await IsOpenAsync(Session("affiliate", 1010, "new", openedAgo: TimeSpan.Zero)));
        // And with that, the gateway knows about the others.
        Assert.False(await IsOpenAsync(Session("affiliate", 1010, "old")));
    }

    [Fact]
    public async Task SessionWithoutStamp_GoesOnUntilThePasswordChanges()
    {
        gateway.Sessions.Set("affiliate", 1020, "old", acceptsUnstamped: true);
        Assert.True(await IsOpenAsync(Session("affiliate", 1020)));

        gateway.Sessions.Set("affiliate", 1020, "new", acceptsUnstamped: false);
        await Task.Delay(ClosingGatewayFixture.Recheck * 1.2);

        Assert.False(await IsOpenAsync(Session("affiliate", 1020)));
    }

    [Fact]
    public async Task DeletedAccount_HasNoSessions()
    {
        gateway.Sessions.Set("admin", 1030, stamp: null);

        Assert.False(await IsOpenAsync(Session("admin", 1030, "old"), AdminRoute));
        Assert.False(await IsOpenAsync(Session("admin", 1030), AdminRoute));
    }

    /// <summary>What the session may do is written in it, so with another role they have to sign in again.</summary>
    [Fact]
    public async Task ChangingTheRole_ClosesTheSessionsOpenedWithThePreviousOne()
    {
        gateway.Sessions.Set("admin", 1035, "same", role: "Administrador");
        Assert.True(await IsOpenAsync(PanelSession(1035, "Administrador"), AdminRoute));

        gateway.Sessions.Set("admin", 1035, "same", role: "subAdministrador");
        await Task.Delay(ClosingGatewayFixture.Recheck * 1.2);

        Assert.False(await IsOpenAsync(PanelSession(1035, "Administrador"), AdminRoute));
        Assert.True(await IsOpenAsync(PanelSession(1035, "subAdministrador"), HomeRoute));
    }

    /// <summary>The account service may be the previous version for some minutes, or the user may have no role.</summary>
    [Theory]
    [InlineData(1036, null, "Administrador", true)]
    [InlineData(1037, "", "", true)]
    [InlineData(1038, "", "Administrador", false)]
    public async Task RoleThatIsNotKnown_ClosesNothing(int account, string? stored, string inSession, bool isOpen)
    {
        gateway.Sessions.Set("admin", account, "same", role: stored);

        Assert.Equal(isOpen, await IsOpenAsync(PanelSession(account, inSession), HomeRoute));
    }

    /// <summary>The panel numbers its users on its own, so the same number is someone else.</summary>
    [Fact]
    public async Task ClosingTheSessionsOfAnAccount_LeavesTheRestAlone()
    {
        gateway.Sessions.Set("affiliate", 1040, "new");
        gateway.Sessions.Set("admin", 1040, "old");
        gateway.Sessions.Set("affiliate", 1041, "old");

        Assert.False(await IsOpenAsync(Session("affiliate", 1040, "old")));
        Assert.True(await IsOpenAsync(Session("admin", 1040, "old")));
        Assert.True(await IsOpenAsync(Session("affiliate", 1041, "old")));
    }

    [Fact]
    public async Task ClosedSession_StillSeesWhatIsPublic()
    {
        gateway.Sessions.Set("affiliate", 1050, "new");

        Assert.True(await IsOpenAsync(Session("affiliate", 1050, "old"), "/api/v1/auth/countries"));
    }

    /// <summary>These two read the session of the panel from Authorization and check it on their own.</summary>
    [Theory]
    [InlineData(1060, "GET", "/api/v1/brandConfiguration/admin/current")]
    [InlineData(1061, "POST", "/api/v1/monthlyCommission/calculate")]
    public async Task SessionInAuthorization_IsClosedToo(int account, string method, string path)
    {
        gateway.Sessions.Set("admin", account, "new");

        Assert.False(await IsBearerOpenAsync(method, path, Session("admin", account, "old")));
        Assert.True(await IsBearerOpenAsync(method, path, Session("admin", account, "new")));
    }

    // ---- When the account service does not answer ------------------------------------------------

    [Fact]
    public async Task ServiceDown_NobodyIsLeftOutAndClosedSessionsStayClosed()
    {
        gateway.Sessions.Set("affiliate", 1070, "new");
        Assert.False(await IsOpenAsync(Session("affiliate", 1070, "old")));

        gateway.Sessions.Fails = true;
        try
        {
            await Task.Delay(ClosingGatewayFixture.Recheck * 1.2);

            Assert.True(await IsOpenAsync(Session("affiliate", 1071, "any")));
            Assert.True(await IsOpenAsync(Session("affiliate", 1070, "new")));
            Assert.False(await IsOpenAsync(Session("affiliate", 1070, "old")));
            // It may carry a password changed since: that cannot be known now.
            Assert.True(await IsOpenAsync(Session("affiliate", 1070, "newer", openedAgo: TimeSpan.Zero)));
        }
        finally
        {
            gateway.Sessions.Fails = false;
            await WaitUntilItAsksAgainAsync();
        }
    }

    [Fact]
    public async Task ServiceThatDoesNotAnswer_HoldsUpOneRequestAndNotEveryone()
    {
        gateway.Sessions.Hangs = true;
        try
        {
            var first = Stopwatch.StartNew();
            Assert.True(await IsOpenAsync(Session("affiliate", 1080, "any")));
            Assert.InRange(first.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4));

            var rest = Stopwatch.StartNew();
            for (var account = 1081; account < 1089; account++)
                Assert.True(await IsOpenAsync(Session("affiliate", account, "any")));
            Assert.InRange(rest.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }
        finally
        {
            gateway.Sessions.Hangs = false;
            await WaitUntilItAsksAgainAsync();
        }
    }

    // ---- How often it asks -----------------------------------------------------------------------

    /// <summary>Whoever has a closed session must not make the services work more by insisting.</summary>
    [Theory]
    [InlineData(1090, "good", true)]
    [InlineData(1091, "closed", false)]
    public async Task ManyRequests_AskOnceInAWhile(int account, string stamp, bool isOpen)
    {
        gateway.Sessions.Set("affiliate", account, "good");
        var time = Stopwatch.StartNew();

        for (var i = 0; i < 100; i++) Assert.Equal(isOpen, await IsOpenAsync(Session("affiliate", account, stamp)));

        Assert.InRange(gateway.Sessions.TimesAsked("affiliate", account), 1, 2 + (int)(time.Elapsed / ClosingGatewayFixture.Recheck));
    }

    [Fact]
    public async Task InventedSession_AsksNothing()
    {
        var invented = SessionTokens.Create(
            "affiliate", key: "another-signing-key-with-at-least-32-bytes", account: "1095", stamp: "old");

        Assert.False(await IsOpenAsync(invented));

        Assert.Equal(0, gateway.Sessions.TimesAsked("affiliate", 1095));
    }

    [Theory]
    [InlineData("/internal/sessions/affiliate/9?brandId=1")]
    [InlineData("/api/v1/auth/../../../internal/sessions/affiliate/9?brandId=1")]
    [InlineData("/api/v1/auth/%2e%2e/%2e%2e/%2e%2e/internal/sessions/affiliate/9?brandId=1")]
    [InlineData("/api/v1/auth/..%2f..%2f..%2finternal/sessions/affiliate/9?brandId=1")]
    [InlineData("//internal/sessions/affiliate/9?brandId=1")]
    public async Task StateOfTheSessions_CannotBeAskedFromOutside(string target)
        => Assert.DoesNotContain("acceptsUnstamped", await gateway.SendRawAsync("GET", target, SessionTokens.Admin()));

    // ---- Ticket chat -----------------------------------------------------------------------------

    [Fact]
    public async Task OpenTicketChat_IsCutOffWhenItsSessionCloses()
    {
        gateway.Sessions.Set("affiliate", 1100, "old");
        gateway.Sessions.Set("affiliate", 1101, "old");
        using var closed = await OpenChatAsync(Session("affiliate", 1100, "old"));
        using var other = await OpenChatAsync(Session("affiliate", 1101, "old"));
        await SayAsync(closed);

        gateway.Sessions.Set("affiliate", 1100, "new");
        await Task.Delay(ClosingGatewayFixture.Recheck * 3);

        await Assert.ThrowsAnyAsync<Exception>(() => SayAsync(closed));
        await SayAsync(other);
    }

    private static string PanelSession(int account, string role)
        => SessionTokens.Create("admin", account: account.ToString(), stamp: "same", role: role);

    private static string Session(string tokenType, int account, string? stamp = null, TimeSpan? openedAgo = null)
        => SessionTokens.Create(tokenType, account: account.ToString(), stamp: stamp, openedAgo: openedAgo);

    private Task<bool> IsOpenAsync(string session, string route = UserRoute)
        => IsLetThroughAsync(SessionProtectionTests.CreateRequest("GET", route, session));

    private Task<bool> IsBearerOpenAsync(string method, string path, string session)
    {
        var request = SessionProtectionTests.CreateRequest(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
        return IsLetThroughAsync(request);
    }

    private async Task<bool> IsLetThroughAsync(HttpRequestMessage request)
    {
        using var response = await gateway.Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (body.StartsWith(GatewayFixture.ReachedPrefix)) return true;

        // The webs tell this apart from other 401 answers to ask for a new login.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("session_required", JsonDocument.Parse(body).RootElement.GetProperty("reason").GetString());
        return false;
    }

    /// <summary>After a failure the gateway leaves the service alone for some seconds.</summary>
    private async Task WaitUntilItAsksAgainAsync()
    {
        // One the gateway knows nothing about, or it would answer without asking.
        var account = Interlocked.Increment(ref _unknownAccount);
        gateway.Sessions.Set("affiliate", account, stamp: null);
        for (var i = 0; i < 100; i++)
        {
            if (!await IsOpenAsync(Session("affiliate", account, "any"))) return;
            await Task.Delay(100);
        }

        throw new TimeoutException("The gateway did not ask again.");
    }

    private async Task<ClientWebSocket> OpenChatAsync(string session)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(
            new Uri($"ws://{gateway.GatewayAddress.Authority}/hubs/tickets?access_token={session}"), default);
        return socket;
    }

    private static async Task SayAsync(ClientWebSocket socket)
    {
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await socket.SendAsync("hola"u8.ToArray(), WebSocketMessageType.Text, true, time.Token);
        var buffer = new byte[100];
        var answer = await socket.ReceiveAsync(buffer, time.Token);
        Assert.Equal("hola", Encoding.UTF8.GetString(buffer, 0, answer.Count));
    }
}

/// <summary>While sessions are not enforced nobody is rejected, whatever their session says.</summary>
public sealed class SessionClosingObservationTests(ObservingGatewayFixture gateway) : IClassFixture<ObservingGatewayFixture>
{
    [Fact]
    public async Task ClosedSession_KeepsWorking()
    {
        gateway.Sessions.Set("admin", 1200, "new");
        var session = SessionTokens.Create("admin", account: "1200", stamp: "old");

        using var withSession = await gateway.Client.SendAsync(
            SessionProtectionTests.CreateRequest("GET", "/api/v1/user/get_all", session));
        using var request = SessionProtectionTests.CreateRequest("GET", "/api/v1/brandConfiguration/admin/current");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
        using var withAuthorization = await gateway.Client.SendAsync(request);

        Assert.StartsWith(GatewayFixture.ReachedPrefix, await withSession.Content.ReadAsStringAsync());
        Assert.StartsWith(GatewayFixture.ReachedPrefix, await withAuthorization.Content.ReadAsStringAsync());
    }
}
