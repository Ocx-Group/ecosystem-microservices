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
        // Outgoing mail and its templates.
        { "POST", "/api/v1/email/send" },
        { "POST", "/api/v1/template" },
        { "PUT", "/api/v1/template/5" },
        { "DELETE", "/api/v1/template/5" },
        { "POST", "/api/v1/invoice/SendInvitationsForUpcomingCourses?link=x&code=y" },
        // Who the administrators are.
        { "GET", "/api/v1/user/get_all" },
        { "GET", "/api/v1/user/get_user?id=5" },
        { "GET", "/api/v1/user/get_users_rol_id?id=5" },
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
        { "GET", "/api/v1/userAffiliateInfo/getMonthlyRegistrationsSummary?months=3" },
        { "GET", "/api/v1/affiliateAddress" },
        { "POST", "/api/v1/affiliateBtc/get_affiliates_btc_by_ids" },
        { "GET", "/api/v1/role/get_all" },
        { "GET", "/api/v1/role/get_rol?id=5" },
        { "GET", "/api/v1/privilege/get_all" },
        { "GET", "/api/v1/privilege/get_privilege_rol_id?rolId=5" },
        { "GET", "/api/v1/menuConfiguration/get_all" },
        // The trees behind the commissions.
        { "POST", "/api/v1/matrix/have_2_children" },
        { "GET", "/api/v1/matrix/is_active_in_matrix?UserId=5&MatrixType=1&Cycle=1" },
        { "GET", "/api/v1/matrix/get_upline_position_async?UserId=5&MatrixType=1&Cycle=1" },
        { "POST", "/api/v1/leaderBoard/model4/getResultTree" },
        { "POST", "/api/v1/leaderBoard/model4/deleteTree" },
        { "POST", "/api/v1/leaderBoard/model5/addTree" },
        { "POST", "/api/v1/leaderBoard/model5/deleteTree" },
        { "POST", "/api/v1/leaderBoard/model6/addTree" },
        { "POST", "/api/v1/leaderBoard/model6/deleteTree" },
        // Balances, purchases and withdrawals of everyone.
        { "GET", "/api/v1/wallet/GetAllWallets" },
        { "GET", "/api/v1/wallet/GetWalletsRequest?userId=5" },
        { "GET", "/api/v1/wallet/5" },
        { "GET", "/api/v1/wallet/GetWalletByUserId/5" },
        { "GET", "/api/v1/wallet/GetBalanceInformationAdmin" },
        { "GET", "/api/v1/wallet/GetAllAffiliatesWithPositiveBalance" },
        { "POST", "/api/v1/wallet/RemoveKeys" },
        { "GET", "/api/v1/walletRequest/GetAllWalletsRequests" },
        { "GET", "/api/v1/walletRequest/getAllWalletRequestRevertTransaction" },
        { "GET", "/api/v1/paymentTransaction/getAllWireTransfer" },
        { "GET", "/api/v1/invoice/GetAllInvoices?pageSize=5" },
        { "GET", "/api/v1/invoice/GetMonthlyPurchasesSummary?months=3" },
        { "POST", "/api/v1/invoice/RevertCoinPaymentTransactions" },
        { "GET", "/api/v1/invoice/GetAllInvoicesForTradingAcademyPurchases" },
        { "GET", "/api/v1/invoice/GetAllInvoicesForModelOneAndTwo" },
        { "GET", "/api/v1/invoice/ExportToExcel" },
        { "GET", "/api/v1/invoiceDetail/GetAllInvoicesDetails" },
        { "GET", "/api/v1/resultsEcoPool/GetAllResultsEcoPool" },
        { "GET", "/api/v1/walletHistory/GetAllWalletsHistories" },
        { "GET", "/api/v1/walletHistory/5" },
        { "POST", "/api/v1/walletHistory" },
        { "PUT", "/api/v1/walletHistory/5" },
        { "DELETE", "/api/v1/walletHistory/5" },
        { "GET", "/api/v1/walletPeriod/GetAllWalletsPeriods" },
        { "GET", "/api/v1/walletPeriod/5" },
        { "POST", "/api/v1/walletPeriod" },
        { "DELETE", "/api/v1/walletPeriod/5" },
        { "GET", "/api/v1/walletRetentionConfig/GetAllWalletsRetentionConfig" },
        { "GET", "/api/v1/walletRetentionConfig/5" },
        { "POST", "/api/v1/walletRetentionConfig" },
        { "DELETE", "/api/v1/walletRetentionConfig/5" },
        { "GET", "/api/v1/walletWait/GetAllWalletsWaits" },
        { "GET", "/api/v1/walletWait/5" },
        { "POST", "/api/v1/walletWait" },
        { "PUT", "/api/v1/walletWait/5" },
        { "DELETE", "/api/v1/walletWait/5" },
        { "GET", "/api/v1/walletWithdrawal/GetAllWalletsWithdrawals" },
        { "GET", "/api/v1/walletWithdrawal/5" },
        { "POST", "/api/v1/walletWithdrawal" },
        { "PUT", "/api/v1/walletWithdrawal/5" },
        { "DELETE", "/api/v1/walletWithdrawal/5" },
        // Commissions: running them, or changing who qualifies.
        { "POST", "/api/v1/modelProcess/execute_process_first" },
        { "POST", "/api/v1/modelProcess/execute_process_second" },
        { "POST", "/api/v1/modelProcess/eco_pool_configuration" },
        { "GET", "/api/v1/modelProcess" },
        { "GET", "/api/v1/modelProcess/GetProgressPercentage/5" },
        { "POST", "/api/v1/matrixEarnings" },
        { "PUT", "/api/v1/matrixQualification" },
        { "GET", "/api/v1/matrixQualification/get_by_user_and_matrix_type?UserId=5&MatrixType=1" },
        { "GET", "/api/v1/matrixQualification/process_qualification?userId=5" },
        { "POST", "/api/v1/matrixQualification/process_qualification_admin" },
        { "POST", "/api/v1/matrixQualification/check_qualification" },
        { "POST", "/api/v1/matrixQualification/all_inconsistent_records" },
        { "POST", "/api/v1/matrixQualification/process_all_qualifications" },
        // The accounts of the company at the payment providers.
        { "GET", "/api/v1/conPayments/profile?pbntag=x" },
        { "GET", "/api/v1/conPayments/getDepositAddress?currency=x" },
        { "GET", "/api/v1/conPayments/getCoinBalances?includeZeroBalances=true" },
        { "POST", "/api/v1/coinPay/createAddress" },
        { "GET", "/api/v1/coinPay/getTransactionById?idTransaction=5" },
        // Products and their prices.
        { "GET", "/api/v1/product/getAllProductsAdmin" },
        { "POST", "/api/v1/product" },
        { "PUT", "/api/v1/product/5" },
        { "DELETE", "/api/v1/product/5" },
        // Mail settings and templates.
        { "GET", "/api/v1/email-sender-config" },
        { "GET", "/api/v1/template" },
        { "GET", "/api/v1/template/welcome" },
        // Settings of the business.
        { "POST", "/api/v1/configuration/matrix_configuration" },
        { "GET", "/api/v1/configuration/get_matrix_configuration" },
        { "POST", "/api/v1/configuration/product_configuration" },
        { "GET", "/api/v1/configuration/get_product_configuration" },
        { "POST", "/api/v1/configuration/compensation_plans_configuration" },
        { "GET", "/api/v1/configuration/get_compensation_plans_configuration" },
        { "POST", "/api/v1/configuration/withdrawals_wallet_configuration" },
        { "POST", "/api/v1/configuration/additional_parameters_wallet_configuration" },
        { "GET", "/api/v1/configuration/get_additional_parameters_wallet_configuration" },
        { "GET", "/api/v1/configuration/get_points_configuration" },
        { "POST", "/api/v1/configuration/set_general_configuration" },
        { "GET", "/api/v1/concept" },
        { "GET", "/api/v1/concept/get_concept?id=5" },
        { "POST", "/api/v1/concept" },
        { "PUT", "/api/v1/concept/5" },
        { "DELETE", "/api/v1/concept/5" },
        { "GET", "/api/v1/conceptConfiguration/get_all_concept_configuration?id=5" },
        { "POST", "/api/v1/conceptConfiguration" },
        { "PUT", "/api/v1/conceptConfiguration/5" },
        { "DELETE", "/api/v1/conceptConfiguration/5" },
        { "POST", "/api/v1/grading" },
        { "PUT", "/api/v1/grading/5" },
        { "DELETE", "/api/v1/grading/5" },
        { "GET", "/api/v1/groups" },
        { "POST", "/api/v1/groups" },
        { "PUT", "/api/v1/groups/5" },
        { "DELETE", "/api/v1/groups/5" },
        { "GET", "/api/v1/incentives" },
        { "POST", "/api/v1/incentives" },
        { "PUT", "/api/v1/incentives/5" },
        { "DELETE", "/api/v1/incentives/5" },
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
        { "GET", "/api/v1/userAffiliateInfo/getNetworkDetails/{0}" },
        { "GET", "/api/v1/userAffiliateInfo/url_signup_generate/{0}" },
        { "GET", "/api/v1/affiliateAddress/getAffiliateAddressByAffiliateId/{0}" },
        { "GET", "/api/v1/affiliateBtc/get_affiliate_btc_by_affiliate_id/{0}" },
        { "GET", "/api/v1/ticket/getAllTickets/{0}" },
        { "GET", "/api/v1/wallet/GetBalanceInformationByAffiliateId/{0}" },
        { "GET", "/api/v1/walletModel1A/GetBalanceInformationByAffiliateId/{0}" },
        { "GET", "/api/v1/walletModel1B/GetBalanceInformationByAffiliateId/{0}" },
        { "GET", "/api/v1/wallet/GetWalletByAffiliateId/{0}" },
        { "GET", "/api/v1/wallet/getPurchasesMadeInMyNetwork/{0}" },
        { "GET", "/api/v1/walletRequest/{0}" },
        { "GET", "/api/v1/userStatistics/{0}" },
        { "GET", "/api/v1/invoice/GetAllInvoicesByUserId?id={0}" },
        { "GET", "/api/v1/matrixQualification/has-reached-withdrawal-limit?userId={0}" },
    };

    /// <summary>
    /// What any logged in affiliate uses. Where the request names an account, the service checks it:
    /// see <see cref="OwnAccountRequestTests"/>.
    /// </summary>
    public static TheoryData<string, string> UserRoutes => new()
    {
        // Paying and withdrawing.
        { "POST", "/api/v1/wallet/payWithMyBalance" },
        { "POST", "/api/v1/wallet/payWithMyBalanceForOthers" },
        { "POST", "/api/v1/wallet/payWithMyBalanceModel2" },
        { "POST", "/api/v1/wallet/payMembershipWithMyBalance" },
        { "POST", "/api/v1/wallet/payWithMyBalanceCourses" },
        { "POST", "/api/v1/wallet/transferBalance" },
        { "POST", "/api/v1/wallet/transferBalanceForNewAffiliates" },
        { "POST", "/api/v1/walletModel1A/payWithMyBalance1A" },
        { "POST", "/api/v1/walletModel1A/payWithMyServiceBalance" },
        { "POST", "/api/v1/walletModel1B/payWithMyBalance1B" },
        { "POST", "/api/v1/walletModel1B/payWithMyServiceBalance" },
        { "POST", "/api/v1/walletRequest" },
        { "POST", "/api/v1/walletRequest/createWalletRequestRevert" },
        { "POST", "/api/v1/matrixQualification/process_direct_payment_matrix_activation_async" },
        { "POST", "/api/v1/paymentTransaction" },
        { "POST", "/api/v1/coinPay/createTransaction" },
        { "POST", "/api/v1/coinPay/createChannel" },
        { "GET", "/api/v1/coinPay/getNetworksByIdCurrency?idCurrency=5" },
        { "GET", "/api/v1/coinPay/getTransactionByReference?reference=x" },
        { "POST", "/api/v1/conPayments/createPayment" },
        { "GET", "/api/v1/conPayments/getTransactionInfo?idTransaction=x&fullInfo=true" },
        { "POST", "/api/v1/pagadito/create_transaction" },
        { "GET", "/api/v1/invoice/create_invoice?invoiceId=5" },
        { "GET", "/api/v1/invoice/create_invoice_by_reference?reference=x" },
        // Their account.
        { "POST", "/api/v1/affiliateAddress" },
        { "POST", "/api/v1/affiliateBtc" },
        { "PUT", "/api/v1/affiliateBtc" },
        { "POST", "/api/v1/userAffiliateInfo/validationCode" },
        { "POST", "/api/v1/ticket" },
        { "GET", "/api/v1/ticketCategories/get_all" },
        // What their screens show.
        { "POST", "/api/v1/matrix/get_matrix_tree" },
        { "GET", "/api/v1/matrix/uni_level?id=5" },
        { "GET", "/api/v1/leaderBoard/model4/getTree?id=5" },
        { "GET", "/api/v1/leaderBoard/model5/getTree?id=5" },
        { "GET", "/api/v1/leaderBoard/model6/getTree?id=5" },
        { "GET", "/api/v1/userAffiliateInfo/getTotalAffiliatesByCountries" },
        { "GET", "/api/v1/userAffiliateInfo/getTotalActiveMembers" },
        { "GET", "/api/v1/configuration/get_general_configuration" },
        { "GET", "/api/v1/configuration/get_withdrawals_wallet_configuration" },
        { "GET", "/api/v1/matrixConfiguration/get_all_matrix_configurations" },
        { "GET", "/api/v1/matrixConfiguration/get_matrix_configuration?matrixType=1" },
        { "GET", "/api/v1/grading" },
        { "GET", "/api/v1/grading/get_grading?id=5" },
        // Profile pictures, identity documents and ticket attachments.
        { "POST", "/api/v1/account-storage/upload" },
    };

    /// <summary>
    /// What makes someone an administrator, or lets in as one. Number 5 is another panel user: the session of the
    /// tests is of number 9.
    /// </summary>
    public static TheoryData<string, string> SuperAdministratorRoutes => new()
    {
        { "POST", "/api/v1/user" },
        { "PUT", "/api/v1/user/5" },
        { "PUT", "/api/v1/user/update_password_user/5" },
        { "PUT", "/api/v1/user/update_image_profile_url/5" },
        { "DELETE", "/api/v1/user/5" },
        { "POST", "/api/v1/role" },
        { "PUT", "/api/v1/role/5" },
        { "DELETE", "/api/v1/role/5" },
        { "POST", "/api/v1/privilege" },
        { "PUT", "/api/v1/privilege/5" },
    };

    [Theory]
    [MemberData(nameof(SuperAdministratorRoutes))]
    [MemberData(nameof(AdminRoutes))]
    [MemberData(nameof(UserRoutes))]
    public async Task ProtectedRoute_WithoutSession_IsRejected(string method, string path)
        => await AssertRejectedAsync(CreateRequest(method, path), HttpStatusCode.Unauthorized);

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    [MemberData(nameof(UserRoutes))]
    public async Task ProtectedRoute_WithAdministratorSession_KeepsWorking(string method, string path)
        => await AssertReachedAsync(CreateRequest(method, path, SessionTokens.Admin()));

    [Theory]
    [MemberData(nameof(SuperAdministratorRoutes))]
    [MemberData(nameof(AdminRoutes))]
    public async Task AdministratorRoute_WithAffiliateSession_IsRejected(string method, string path)
        => await AssertRejectedAsync(
            CreateRequest(method, path, SessionTokens.Affiliate()), HttpStatusCode.Forbidden);

    [Theory]
    [MemberData(nameof(UserRoutes))]
    public async Task UserRoute_WithAffiliateSession_KeepsWorking(string method, string path)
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
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?id=")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?id=9&id=10")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?id=10&id=9")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?id=9&ID=10")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?ID=10")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?%69d=10")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?id=%31%30")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?id=%2010")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId?userId=9&id=10")]
    [InlineData("/api/v1/invoice/GetAllInvoicesByUserId/?id=10")]
    [InlineData("/api/v1/matrixQualification/has-reached-withdrawal-limit?id=9&userId=10")]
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
    // Before having a session: signing up, logging in, confirming the email and recovering the password.
    [InlineData("POST", "/api/v1/auth/login", "Auth.UserAuthentication")]
    [InlineData("POST", "/api/v1/userAffiliateInfo", "UserAffiliateInfo.CreateAffiliate")]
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
    // What the public pages show: the brand, the maintenance notice and the products.
    [InlineData("GET", "/api/v1/brandConfiguration/public/current?host=x", "BrandConfiguration.GetPublicCurrent")]
    [InlineData("GET", "/api/v1/configuration/is_under_maintenance", "Configuration.IsUnderMaintenance")]
    [InlineData("GET", "/api/v1/product/by-brand", "Product.GetProductsByBrand")]
    [InlineData("GET", "/api/v1/product/get_all_recycoin", "Product.GetAllRecyCoin")]
    public async Task OtherRoute_KeepsWorkingWithoutSession(string method, string path, string action)
    {
        using var request = CreateRequest(method, path);
        if (action.Contains("Ipn") || action.Contains("MatrixActivation"))
            request.Content = new FormUrlEncodedContent([]);

        using var response = await gateway.Client.SendAsync(request);

        Assert.Equal(GatewayFixture.ReachedPrefix + action, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Fails when someone adds an action and forgets who may call it: it has to join
    /// SessionProtection, carry [Authorize], or be listed here as open to everyone.
    /// </summary>
    [Fact]
    public async Task EveryAction_NeedsASession_UnlessItIsKnownToBeOpen()
    {
        string[] open =
        [
            // Callbacks of the payment providers.
            "CoinPay.Webhook", "CoinPayments.CoinPaymentsIpn", "Pagadito.HandleWebhook",
            "MatrixQualification.CoinPaymentsMatrixActivationConfirmation",
            // Before logging in.
            "Auth.UserAuthentication", "Auth.GoogleAuthentication", "Auth.GetCountries",
            "UserAffiliateInfo.CreateAffiliate", "UserAffiliateInfo.GetAffiliateByUserName",
            "UserAffiliateInfo.EmailConfirmation", "UserAffiliateInfo.SendEmailToChangePasswordByEmail",
            "UserAffiliateInfo.GetAffiliateByVerificationCode", "UserAffiliateInfo.ResetPassword",
            "UserAffiliateInfo.ContactUs", "BrandConfiguration.GetPublicCurrent", "Configuration.IsUnderMaintenance",
            // The catalog, which the public pages show.
            "Product.GetProductsByBrand", "Product.GetAllEcoPools", "Product.GetProductsByIds", "Product.GetProductById",
            "Product.GetAllMembership", "Product.GetAllRecurring", "Product.GetAllServices",
            "Product.GetAllFundingAccounts", "Product.GetAllTradingAcademy", "Product.GetAllSavingsPlans",
            "Product.GetAllSavingsPlansOneB", "Product.GetAllAlternativeHealth",
            "Product.GetAllAlternativeHealthForEurope", "Product.GetAllRecyCoin", "Product.GetAllWithPaymentGroup",
        ];

        var reached = new SortedSet<string>();
        foreach (var (method, path) in gateway.UnauthorizedActions())
        {
            using var request = CreateRequest(method, path);
            if (path.EndsWith("IPN") || path.EndsWith("activation_confirmation"))
                request.Content = new FormUrlEncodedContent([]);
            using var response = await gateway.Client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (body.StartsWith(GatewayFixture.ReachedPrefix)) reached.Add(body[GatewayFixture.ReachedPrefix.Length..]);
        }

        Assert.Equal(open.Order(StringComparer.Ordinal), reached.Order(StringComparer.Ordinal));
    }

    /// <summary>The services compare this account with the one the request names.</summary>
    [Fact]
    public async Task Service_LearnsTheAccountFromTheSessionAndNeverFromTheCaller()
    {
        Assert.Equal("9", await SeenAccountAsync("POST", "/api/v1/wallet/payWithMyBalance", SessionTokens.Affiliate()));
        // The administration works on every account.
        Assert.Equal("", await SeenAccountAsync("POST", "/api/v1/wallet/payWithMyBalance", SessionTokens.Admin()));
        Assert.Equal("", await SeenAccountAsync("POST", "/api/v1/auth/login", null));
    }

    /// <summary>The administrative credits record this user, so only the session can say who it is.</summary>
    [Fact]
    public async Task Service_LearnsThePanelUserFromTheSessionAndNeverFromTheCaller()
    {
        foreach (var (method, path, session, panelUser) in new[]
                 {
                     ("POST", "/api/v1/wallet/createCreditAdmin", SessionTokens.Admin(), "9"),
                     ("POST", "/api/v1/wallet/payWithMyBalance", SessionTokens.Affiliate(), ""),
                     ("POST", "/api/v1/auth/login", null, ""),
                 })
        {
            using var request = CreateRequest(method, path, session);
            request.Headers.Add("X-Session-Panel-User", "99");
            using var response = await gateway.Client.SendAsync(request);

            Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
            Assert.Equal(panelUser, string.Concat(response.Headers.GetValues(GatewayFixture.SeenPanelUserHeader)));
        }
    }

    private async Task<string> SeenAccountAsync(string method, string path, string? session)
    {
        using var request = CreateRequest(method, path, session);
        request.Headers.Add("X-Session-Account", "10");
        request.Headers.Add("X-Session-Account-Observed", "10");
        using var response = await gateway.Client.SendAsync(request);

        Assert.StartsWith(GatewayFixture.ReachedPrefix, await response.Content.ReadAsStringAsync());
        Assert.Equal("", string.Concat(response.Headers.GetValues(GatewayFixture.ObservedAccountHeader)));
        return string.Concat(response.Headers.GetValues(GatewayFixture.SeenAccountHeader));
    }

    /// <summary>A browser cannot add headers to a WebSocket, so only there the session comes in the address.</summary>
    [Fact]
    public async Task TicketChat_NeedsASession()
    {
        await AssertRejectedAsync(CreateRequest("GET", "/hubs/tickets"), HttpStatusCode.Unauthorized);
        await AssertRejectedAsync(CreateRequest("GET", "/hubs/tickets?access_token=x"), HttpStatusCode.Unauthorized);
        await AssertRejectedAsync(CreateRequest("POST", "/hubs/tickets/negotiate"), HttpStatusCode.Unauthorized);
        await AssertRejectedAsync(
            CreateRequest("POST", "/api/v1/wallet/createCreditAdmin?access_token=" + SessionTokens.Admin()),
            HttpStatusCode.Unauthorized);

        foreach (var (session, account) in new[] { (SessionTokens.Affiliate(), "9"), (SessionTokens.Admin(), "") })
        {
            using var response = await gateway.Client.GetAsync($"/hubs/tickets?x=1&access_token={session}");

            // The address goes on without the token: it would end up in the logs.
            Assert.Equal(GatewayFixture.ReachedPrefix + "?x=1", await response.Content.ReadAsStringAsync());
            Assert.Equal(account, string.Concat(response.Headers.GetValues(GatewayFixture.SeenAccountHeader)));
            Assert.Equal("1", string.Concat(response.Headers.GetValues(GatewayFixture.SeenBrandHeader)));
        }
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
        if (path.Contains("storage/"))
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
