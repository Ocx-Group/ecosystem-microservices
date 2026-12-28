using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

public sealed class SessionProtectionTests(GatewayFixture gateway) : IClassFixture<GatewayFixture>
{
    /// <summary>Operations of the administration panel.</summary>
    public static TheoryData<string, string> AdminRoutes => new()
    {
        // Payments and balance.
        { "POST", "/api/v1/coinpay/sendFunds" },
        { "POST", "/api/v1/conPayments/createMassWithdrawal" },
        { "POST", "/api/v1/wallet/createCreditAdmin" },
        { "POST", "/api/v1/wallet/payWithMyBalanceAdmin" },
        { "POST", "/api/v1/wallet/rejectOrCancelRevertDebitTransaction?option=1" },
        { "DELETE", "/api/v1/wallet/5" },
        { "POST", "/api/v1/walletModel1A/CreateServiceBalanceAdmin" },
        { "POST", "/api/v1/walletModel1B/CreateServiceBalanceAdmin" },
        { "POST", "/api/v1/walletRequest/processOption?option=1" },
        { "POST", "/api/v1/walletRequest/administrativePaymentAsync" },
        { "POST", "/api/v1/PaymentTransaction/confirmPayment" },
        { "POST", "/api/v1/invoice/ProcessAndReturnBalancesForModels1A1B2" },
        { "POST", "/api/v1/invoice/HandleDebitTransaction" },
        // Product images. Affiliates never upload them, and this service does not check the folder.
        { "POST", "/api/v1/inventory-storage/upload" },
        // Users, roles and privileges.
        { "POST", "/api/v1/user" },
        { "PUT", "/api/v1/user/5" },
        { "DELETE", "/api/v1/user/5" },
        { "POST", "/api/v1/role" },
        { "PUT", "/api/v1/role/5" },
        { "DELETE", "/api/v1/role/5" },
        { "POST", "/api/v1/privilege" },
        { "PUT", "/api/v1/privilege/5" },
        // Outgoing mail and its templates.
        { "POST", "/api/v1/email/send" },
        { "POST", "/api/v1/template" },
        { "PUT", "/api/v1/template/5" },
        { "DELETE", "/api/v1/template/5" },
        { "POST", "/api/v1/invoice/SendInvitationsForUpcomingCourses?link=x&code=y" },
        // Who the administrators are, and their own password and picture.
        { "GET", "/api/v1/user/get_all" },
        { "GET", "/api/v1/user/get_user?id=5" },
        { "GET", "/api/v1/user/get_users_rol_id?id=5" },
        { "PUT", "/api/v1/user/update_password_user/5" },
        { "PUT", "/api/v1/user/update_image_profile_url/5" },
        // Lists of affiliates and what the administration decides about them.
        { "GET", "/api/v1/userAffiliateInfo/get_all" },
        { "GET", "/api/v1/userAffiliateInfo/get_all_paged?pageSize=5" },
        { "GET", "/api/v1/userAffiliateInfo/get_all_without_authorization" },
        { "GET", "/api/v1/userAffiliateInfo/get_last_registered_users" },
        { "GET", "/api/v1/userAffiliateInfo/getUserByEmail/maria@example.com" },
        { "POST", "/api/v1/userAffiliateInfo/get_accounts_eco_pool" },
        { "POST", "/api/v1/userAffiliateInfo/authorization_affiliates" },
        { "POST", "/api/v1/userAffiliateInfo/send_email_confirmation/9" },
        { "POST", "/api/v1/userAffiliateInfo/resendEmailConfirmation/9" },
        { "PUT", "/api/v1/userAffiliateInfo/update_activation_date/9" },
        { "PUT", "/api/v1/userAffiliateInfo/revert_activation/9" },
        { "PUT", "/api/v1/userAffiliateInfo/update_grading/9/2" },
        { "POST", "/api/v1/auth/generate_hash" },
    };

    /// <summary>What affiliates see and change of their own account. The session of the tests is number 9.</summary>
    public static TheoryData<string, string> OwnAccountRoutes => new()
    {
        { "PUT", "/api/v1/userAffiliateInfo/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_user_profile/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_password_user/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_pin/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/secret_question/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_image/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_image/card_id/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_image_id_path/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_card_id_authorization/{0}" },
        { "PUT", "/api/v1/userAffiliateInfo/update_message_alert/{0}" },
        { "POST", "/api/v1/userAffiliateInfo/generateVerificationCode/{0}?checkDate=true" },
        { "GET", "/api/v1/userAffiliateInfo/get_user_id/{0}" },
        { "GET", "/api/v1/userAffiliateInfo/getPersonalNetwork/{0}" },
        { "GET", "/api/v1/auth/login_movements/{0}" },
    };

    /// <summary>Profile pictures, identity documents and ticket attachments.</summary>
    public static TheoryData<string, string> UploadRoutes => new()
    {
        { "POST", "/api/v1/account-storage/upload" },
    };

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    [MemberData(nameof(UploadRoutes))]
    public async Task ProtectedRoute_WithoutSession_IsRejected(string method, string path)
        => await AssertRejectedAsync(CreateRequest(method, path), HttpStatusCode.Unauthorized);

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    [MemberData(nameof(UploadRoutes))]
    public async Task ProtectedRoute_WithAdministratorSession_KeepsWorking(string method, string path)
        => await AssertReachedAsync(CreateRequest(method, path, SessionTokens.Admin()));

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    public async Task AdministratorRoute_WithAffiliateSession_IsRejected(string method, string path)
        => await AssertRejectedAsync(
            CreateRequest(method, path, SessionTokens.Affiliate()), HttpStatusCode.Forbidden);

    [Theory]
    [MemberData(nameof(UploadRoutes))]
    public async Task Upload_WithAffiliateSession_KeepsWorking(string method, string path)
        => await AssertReachedAsync(CreateRequest(method, path, SessionTokens.Affiliate()));

    [Theory]
    [MemberData(nameof(OwnAccountRoutes))]
    public async Task Account_IsOpenToItsOwnerAndTheAdministrationOnly(string method, string path)
    {
        var (own, other) = (string.Format(path, 9), string.Format(path, 10));

        await AssertReachedAsync(CreateRequest(method, own, SessionTokens.Affiliate()));
        await AssertReachedAsync(CreateRequest(method, other, SessionTokens.Admin()));
        await AssertRejectedAsync(CreateRequest(method, other, SessionTokens.Affiliate()), HttpStatusCode.Forbidden);
        await AssertRejectedAsync(CreateRequest(method, own), HttpStatusCode.Unauthorized);
    }

    /// <summary>The service must act on the same account whose owner the gateway checked.</summary>
    [Theory]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/9/../10")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/9%2F..%2F10")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/9%252F..%252F10")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/%31%30")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/010")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/+10")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/%2010")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/10/")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id//10")]
    [InlineData("/api/v1/userAffiliateInfo/get_user_id/10?id=9")]
    [InlineData("/API/V1/USERAFFILIATEINFO/GET_USER_ID/10")]
    [InlineData("/api/v1.0/userAffiliateInfo/get_user_id/10")]
    [InlineData("/api/v1/auth/../userAffiliateInfo/get_user_id/10")]
    [InlineData("/api/v1/auth/%252e%252e/userAffiliateInfo/get_user_id/10")]
    public async Task DisguisedAccount_IsStillTheAccountOfSomeoneElse(string target)
    {
        foreach (var session in new[] { null, SessionTokens.Affiliate() })
            Assert.DoesNotContain(GatewayFixture.ReachedPrefix, await gateway.SendRawAsync("GET", target, session));
    }

    /// <summary>The legacy prefix picks the service from the Authorization header.</summary>
    [Theory]
    [InlineData("account-storage-legacy-route")]
    [InlineData("inventory-storage-legacy-route")]
    public async Task LegacyUpload_NeedsAnAdministratorSession(string route)
    {
        var anonymous = CreateRequest("POST", "/api/v1/storage/upload");
        anonymous.Headers.TryAddWithoutValidation("Authorization", ReadAuthorizationValue(route));
        await AssertRejectedAsync(anonymous, HttpStatusCode.Unauthorized);

        var affiliate = CreateRequest("POST", "/api/v1/storage/upload", SessionTokens.Affiliate());
        affiliate.Headers.TryAddWithoutValidation("Authorization", ReadAuthorizationValue(route));
        await AssertRejectedAsync(affiliate, HttpStatusCode.Forbidden);

        var admin = CreateRequest("POST", "/api/v1/storage/upload", SessionTokens.Admin());
        admin.Headers.TryAddWithoutValidation("Authorization", ReadAuthorizationValue(route));
        await AssertReachedAsync(admin);
    }

    public static TheoryData<string, string> UnusableTokens => new()
    {
        { "expired", SessionTokens.Create("admin", expiresIn: TimeSpan.FromMinutes(-10)) },
        { "signed with another key", SessionTokens.Create("admin", key: "another-signing-key-with-at-least-32-bytes") },
        { "other audience", SessionTokens.Create("admin", audience: "Someone.Else") },
        { "other issuer", SessionTokens.Create("admin", issuer: "Someone.Else") },
        { "unsigned", SessionTokens.Unsigned("admin") },
        { "altered", SessionTokens.Altered() },
        { "not a token", "admin" },
    };

    [Theory]
    [MemberData(nameof(UnusableTokens))]
    public async Task UnusableToken_IsNotASession(string reason, string token)
    {
        Assert.NotEmpty(reason);
        await AssertRejectedAsync(
            CreateRequest("POST", "/api/v1/wallet/createCreditAdmin", token), HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Administrador")]
    [InlineData("ADMIN")]
    public async Task TokenOfAnotherKind_IsRejected(string tokenType)
        => await AssertRejectedAsync(
            CreateRequest("POST", "/api/v1/wallet/createCreditAdmin", SessionTokens.Create(tokenType)),
            HttpStatusCode.Forbidden);

    /// <summary>A stale session must not get in the way of logging in again.</summary>
    [Fact]
    public async Task ExpiredSession_DoesNotAffectOtherRoutes()
        => await AssertReachedAsync(CreateRequest(
            "POST", "/api/v1/auth/login", SessionTokens.Create("admin", expiresIn: TimeSpan.FromDays(-1))));

    /// <summary>The services compare this brand with the one in X-Client-ID.</summary>
    [Fact]
    public async Task Service_LearnsTheBrandFromTheSessionAndNeverFromTheCaller()
    {
        var protectedRequest = CreateRequest(
            "POST", "/api/v1/wallet/createCreditAdmin", SessionTokens.Create("admin", brandId: 7));
        protectedRequest.Headers.Add("X-Session-Brand", "1");
        using var protectedResponse = await gateway.Client.SendAsync(protectedRequest);

        var openRequest = CreateRequest("POST", "/api/v1/auth/login");
        openRequest.Headers.Add("X-Session-Brand", "1");
        using var openResponse = await gateway.Client.SendAsync(openRequest);

        Assert.Equal("7", Assert.Single(protectedResponse.Headers.GetValues(GatewayFixture.SeenBrandHeader)));
        Assert.False(openResponse.Headers.TryGetValues(GatewayFixture.SeenBrandHeader, out var seen)
                     && seen.Any(value => value.Length > 0));
    }

    [Theory]
    // Payment provider callbacks: losing these would leave paid orders unconfirmed.
    [InlineData("POST", "/api/v1/CoinPay/Webhook", "CoinPay.Webhook")]
    [InlineData("POST", "/api/v1/ConPayments/coinPaymentsIPN", "CoinPayments.CoinPaymentsIpn")]
    [InlineData("POST", "/api/v1/Pagadito/webhook", "Pagadito.HandleWebhook")]
    [InlineData("POST", "/api/v1/MatrixQualification/coinpayments_matrix_activation_confirmation",
        "MatrixQualification.CoinPaymentsMatrixActivationConfirmation")]
    // What affiliates use every day.
    [InlineData("POST", "/api/v1/auth/login", "Auth.UserAuthentication")]
    [InlineData("POST", "/api/v1/userAffiliateInfo", "UserAffiliateInfo.CreateAffiliate")]
    [InlineData("POST", "/api/v1/wallet/payWithMyBalance", "Wallet.PayWithMyBalance")]
    [InlineData("POST", "/api/v1/walletRequest", "WalletRequest.Create")]
    [InlineData("POST", "/api/v1/coinpay/createTransaction", "CoinPay.CreateTransaction")]
    [InlineData("POST", "/api/v1/conPayments/createPayment", "CoinPayments.CreatePayment")]
    // Same path as a protected route, different verb.
    [InlineData("GET", "/api/v1/wallet/5", "Wallet.GetWalletById")]
    // Before having a session: signing up, logging in, confirming the email and recovering the password.
    [InlineData("POST", "/api/v1/auth/google", "Auth.GoogleAuthentication")]
    [InlineData("GET", "/api/v1/auth/countries", "Auth.GetCountries")]
    [InlineData("GET", "/api/v1/userAffiliateInfo/get_user_username/maria", "UserAffiliateInfo.GetAffiliateByUserName")]
    [InlineData("PUT", "/api/v1/userAffiliateInfo/email_confirmation/maria", "UserAffiliateInfo.EmailConfirmation")]
    [InlineData("POST", "/api/v1/userAffiliateInfo/sendEmailToChangePassword",
        "UserAffiliateInfo.SendEmailToChangePasswordByEmail")]
    [InlineData("GET", "/api/v1/userAffiliateInfo/getAffiliateByVerificationCode/1-a",
        "UserAffiliateInfo.GetAffiliateByVerificationCode")]
    [InlineData("POST", "/api/v1/userAffiliateInfo/resetPassword", "UserAffiliateInfo.ResetPassword")]
    [InlineData("POST", "/api/v1/userAffiliateInfo/contact_us", "UserAffiliateInfo.ContactUs")]
    [InlineData("GET", "/api/v1/userAffiliateInfo/getTotalAffiliatesByCountries",
        "UserAffiliateInfo.GetTotalAffiliatesByCountries")]
    [InlineData("GET", "/api/v1/role/get_all", "Role.GetRoles")]
    [InlineData("GET", "/api/v1/privilege/get_all", "Privilege.GetAllPrivileges")]
    public async Task OtherRoute_KeepsWorkingWithoutSession(string method, string path, string action)
    {
        using var request = CreateRequest(method, path);
        if (action.Contains("Ipn") || action.Contains("MatrixActivation"))
            request.Content = new FormUrlEncodedContent([]);

        using var response = await gateway.Client.SendAsync(request);

        Assert.Equal(GatewayFixture.ReachedPrefix + action, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("POST", "/API/V1/WALLET/CREATECREDITADMIN")]
    [InlineData("POST", "/api/v1.0/wallet/createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin/")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin//")]
    [InlineData("POST", "/api/v1/wallet//createCreditAdmin")]
    [InlineData("POST", "/api//v1/wallet/createCreditAdmin")]
    [InlineData("POST", "//api/v1/wallet/createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/%63reateCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/%2563reateCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet%2FcreateCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/%2FcreateCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin%2F")]
    [InlineData("POST", "/api/v1/wallet/./createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/%2e/createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/x/../createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/x/%2e%2e/createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/x/%252e%252e/createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/x%2F..%2FcreateCreditAdmin")]
    [InlineData("POST", "/api/v1/invoice/../wallet/createCreditAdmin")]
    [InlineData("POST", "/api/v1/invoice/%252e%252e/wallet/createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin;x=1")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin%20")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin%00")]
    [InlineData("POST", "/api/v1/wallet\\createCreditAdmin")]
    [InlineData("POST", "/api/v1/wallet/createCreditAdmin?a=/api/v1/auth/login")]
    [InlineData("POST", "http://127.0.0.1/api/v1/wallet/createCreditAdmin")]
    [InlineData("post", "/api/v1/wallet/createCreditAdmin")]
    [InlineData("PoSt", "/api/v1/wallet/createCreditAdmin")]
    [InlineData("delete", "/api/v1/wallet/5/")]
    [InlineData("DELETE", "/api/v1/wallet/%35")]
    [InlineData("DELETE", "/api/v1/wallet/+5")]
    [InlineData("DELETE", "/api/v1/wallet/%205")]
    [InlineData("POST", "/api/v1/user/")]
    [InlineData("POST", "/api/v1/user//")]
    [InlineData("POST", "/api/v1/user?x=1")]
    [InlineData("PUT", "/api/v1/user/5/")]
    [InlineData("PUT", "/api/v1/user/%35")]
    public async Task DisguisedRequest_WithoutAdministratorSession_NeverReachesTheService(string method, string target)
    {
        foreach (var session in new[] { null, SessionTokens.Affiliate() })
        {
            var response = await gateway.SendRawAsync(method, target, session);

            Assert.StartsWith("HTTP/1.1 ", response);
            Assert.DoesNotContain(GatewayFixture.ReachedPrefix, response);
        }
    }

    /// <summary>Without the CORS headers the browser hides the answer and the panel only sees a network error.</summary>
    [Fact]
    public async Task RejectedRequest_IsReadableFromTheBrowser()
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/wallet/createCreditAdmin");
        preflight.Headers.Add("Origin", "https://panel.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,x-client-id,x-session-token");
        using var preflightResponse = await gateway.Client.SendAsync(preflight);

        using var request = CreateRequest("POST", "/api/v1/wallet/createCreditAdmin");
        request.Headers.Add("Origin", "https://panel.example");
        using var response = await gateway.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
        Assert.Contains("x-session-token",
            preflightResponse.Headers.GetValues("Access-Control-Allow-Headers").Single().ToLowerInvariant());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private async Task AssertReachedAsync(HttpRequestMessage request)
    {
        using var response = await gateway.Client.SendAsync(request);
        Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
    }

    private async Task AssertRejectedAsync(HttpRequestMessage request, HttpStatusCode status)
    {
        using var response = await gateway.Client.SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(GatewayFixture.ReachedPrefix, body);
        Assert.Equal(status, response.StatusCode);
        var answer = JsonDocument.Parse(body).RootElement;
        Assert.False(answer.GetProperty("success").GetBoolean());
        // The webs tell this apart from other 401 answers to ask for a new login.
        Assert.Equal(
            status == HttpStatusCode.Unauthorized ? "session_required" : "session_forbidden",
            answer.GetProperty("reason").GetString());
    }

    internal static HttpRequestMessage CreateRequest(string method, string path, string? sessionToken = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (path.Contains("storage"))
        {
            request.Content = new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "x.png" } };
        }
        else if (method != "GET")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        }

        if (sessionToken is not null) request.Headers.Add("X-Session-Token", sessionToken);
        return request;
    }

    /// <summary>Read from the gateway configuration so the key is not copied into another file.</summary>
    private string ReadAuthorizationValue(string route)
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(gateway.GatewaySettingsPath));
        return settings.RootElement.GetProperty("ReverseProxy").GetProperty("Routes").GetProperty(route)
            .GetProperty("Match").GetProperty("Headers")[0].GetProperty("Values")[0].GetString()!;
    }
}
