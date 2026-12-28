using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// When the account travels inside the request, the service that reads it compares it with the
/// session. Maria is the affiliate 9.
/// </summary>
public sealed class OwnAccountRequestTests(ReadingGatewayFixture gateway) : IClassFixture<ReadingGatewayFixture>
{
    private const string Purchase =
        """{"affiliateId":#,"affiliateUserName":"maria","purchaseFor":10,"productsList":[{"idProduct":1,"count":1}]}""";

    public static TheoryData<string, string, string> Requests => new()
    {
        { "POST", "/api/v1/wallet/payWithMyBalance", Purchase },
        { "POST", "/api/v1/wallet/payWithMyBalanceForOthers", Purchase },
        { "POST", "/api/v1/wallet/payWithMyBalanceModel2", Purchase },
        { "POST", "/api/v1/wallet/payMembershipWithMyBalance", Purchase },
        { "POST", "/api/v1/wallet/payWithMyBalanceCourses", Purchase },
        { "POST", "/api/v1/walletModel1A/payWithMyBalance1A", Purchase },
        { "POST", "/api/v1/walletModel1A/payWithMyServiceBalance", Purchase },
        { "POST", "/api/v1/walletModel1B/payWithMyBalance1B", Purchase },
        { "POST", "/api/v1/walletModel1B/payWithMyServiceBalance", Purchase },
        {
            "POST", "/api/v1/wallet/transferBalanceForNewAffiliates",
            """{"fromAffiliateId":#,"fromUserName":"maria","toUserName":"pedro","amount":10,"securityCode":"1"}"""
        },
        {
            "POST", "/api/v1/walletRequest",
            """{"affiliateId":#,"affiliateName":"maria","verificationCode":"1","userPassword":"x","amount":10}"""
        },
        {
            "POST", "/api/v1/walletRequest/createWalletRequestRevert",
            """{"affiliateId":#,"invoiceId":5,"concept":"x"}"""
        },
        { "POST", "/api/v1/paymentTransaction", """{"idTransaction":"x","affiliateId":#,"amount":10,"products":"x"}""" },
        {
            "POST", "/api/v1/matrixQualification/process_direct_payment_matrix_activation_async",
            """{"userId":#,"matrixType":1,"recipientId":10}"""
        },
        {
            "POST", "/api/v1/affiliateAddress",
            """
            {"affiliateId":#,"addressName":"x","name":"x","lastName":"x","address":"x","country":1,
             "landlinePhone":"x","mobilePhone":"x","countryName":"x","email":"x@example.com"}
            """
        },
        { "POST", "/api/v1/affiliateBtc", """{"affiliateId":#,"password":"x","verificationCode":"1"}""" },
        { "PUT", "/api/v1/affiliateBtc", """{"affiliateId":#,"password":"x","verificationCode":"1"}""" },
        { "POST", "/api/v1/ticket", """{"affiliateId":#,"categoryId":1,"subject":"x","description":"x"}""" },
        { "POST", "/api/v1/userAffiliateInfo/validationCode", """{"userId":#,"code":"1","password":"x"}""" },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Affiliate_ActsOnlyOnTheirOwnAccount(string method, string path, string body)
    {
        Assert.StartsWith(GatewayFixture.ReachedPrefix, await ReadAsync(method, path, body, 9, SessionTokens.Affiliate()));

        using var response = await SendAsync(gateway, method, path, body, 10, SessionTokens.Affiliate());
        var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("session_forbidden", answer.GetProperty("reason").GetString());
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Administration_ActsOnEveryAccount(string method, string path, string body)
        => Assert.StartsWith(GatewayFixture.ReachedPrefix, await ReadAsync(method, path, body, 10, SessionTokens.Admin()));

    /// <summary>Whatever the service ends up reading is what has to be theirs.</summary>
    [Theory]
    [InlineData("""{"affiliateId":9,"affiliateId":10,"invoiceId":5,"concept":"x"}""")]
    [InlineData("""{"affiliateId":9,"AffiliateId":10,"invoiceId":5,"concept":"x"}""")]
    [InlineData("""{"affiliateId":9,"\u0061ffiliateId":10,"invoiceId":5,"concept":"x"}""")]
    [InlineData("""{"invoiceId":5,"concept":"x"}""")]
    [InlineData("""{"affiliateId":-9,"invoiceId":5,"concept":"x"}""")]
    [InlineData("null")]
    [InlineData("")]
    public async Task DisguisedAccount_IsStillTheAccountOfSomeoneElse(string body)
        => Assert.DoesNotContain(GatewayFixture.ReachedPrefix, await ReadAsync(
            "POST", "/api/v1/walletRequest/createWalletRequestRevert", body, 0, SessionTokens.Affiliate()));

    /// <summary>Paying for someone else or looking at the network: these name another account on purpose.</summary>
    [Theory]
    [InlineData("/api/v1/coinPay/createChannel", """{"affiliateId":10,"userName":"pedro","amount":10,"networkId":56,"currencyId":19}""")]
    [InlineData("/api/v1/pagadito/create_transaction", """{"affiliate_id":10,"amount":10}""")]
    [InlineData("/api/v1/matrix/get_matrix_tree", """{"userId":10,"matrixType":1}""")]
    public async Task RequestForSomeoneElse_KeepsWorking(string path, string body)
        => Assert.StartsWith(GatewayFixture.ReachedPrefix, await ReadAsync("POST", path, body, 0, SessionTokens.Affiliate()));

    private async Task<string> ReadAsync(string method, string path, string body, int account, string session)
    {
        using var response = await SendAsync(gateway, method, path, body, account, session);
        return await response.Content.ReadAsStringAsync();
    }

    internal static Task<HttpResponseMessage> SendAsync(
        GatewayFixture gateway, string method, string path, string body, int account, string? session)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent(body.Replace("#", account.ToString()), Encoding.UTF8, "application/json"),
        };
        if (session is not null) request.Headers.Add("X-Session-Token", session);
        return gateway.Client.SendAsync(request);
    }
}

/// <summary>While the webs are being updated, naming another account is reported and nothing else.</summary>
public sealed class OwnAccountObservationTests(ObservingReadingGatewayFixture gateway)
    : IClassFixture<ObservingReadingGatewayFixture>
{
    [Theory]
    [MemberData(nameof(OwnAccountRequestTests.Requests), MemberType = typeof(OwnAccountRequestTests))]
    public async Task Request_KeepsWorkingForEveryone(string method, string path, string body)
    {
        foreach (var session in new[] { null, SessionTokens.Affiliate(), SessionTokens.Admin(), "not-a-token" })
        {
            using var response = await OwnAccountRequestTests.SendAsync(gateway, method, path, body, 10, session);
            Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
        }
    }
}
