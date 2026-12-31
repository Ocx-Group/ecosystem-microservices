using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;
using Yarp.ReverseProxy.Transforms;

namespace Ecosystem.GatewayService.Api.Security;

/// <summary>
/// Requires a valid login for the sensitive routes. The webs send the token they receive at login in
/// <see cref="HeaderName"/>, because Authorization already carries the key of each service.
/// </summary>
/// <remarks>
/// Each entry becomes a proxy route of its own, more specific than the "{**catch-all}" it derives from,
/// so the router itself decides what matches (casing, trailing slash, escaping) and other verbs on the
/// same path are not affected.
/// </remarks>
public static class SessionProtection
{
    public const string HeaderName = "X-Session-Token";

    /// <summary>Brand of the validated session. The services check it against X-Client-ID.</summary>
    public const string BrandHeaderName = "X-Session-Brand";

    /// <summary>
    /// The affiliate of the validated session. The services compare it with the account named inside the
    /// request. The administration works on every account, so its requests go without it.
    /// </summary>
    public const string AccountHeaderName = "X-Session-Account";

    /// <summary>The same while sessions are not enforced: the services report a mismatch, but let it through.</summary>
    public const string ObservedAccountHeaderName = "X-Session-Account-Observed";

    /// <summary>The panel user of the session, for the operations that record who made them.</summary>
    public const string PanelUserHeaderName = "X-Session-Panel-User";

    /// <summary>
    /// Browsers cannot add headers to a WebSocket, so the ticket chat sends its token in the address.
    /// </summary>
    private const string QueryTokenName = "access_token";

    public const string Scheme = "Session";

    /// <summary>
    /// Who decides who the administrators are. The administrators do not: with one of their sessions, anyone would
    /// make themselves another account to come back with.
    /// </summary>
    private const string SuperAdminPolicy = "super-admin-session";

    /// <summary>The administrators of the panel.</summary>
    private const string AdminPolicy = "admin-session";

    /// <summary>The screens of purchases, which the menu also shows to the subadministrator.</summary>
    private const string PurchasesPolicy = "purchases-session";

    /// <summary>Every panel user: what the first screen shows, which has no role.</summary>
    private const string PanelPolicy = "panel-session";

    /// <summary>Panel users reach their own user. The administrators, all of them.</summary>
    private const string PanelOwnerPolicy = "panel-owner-session";

    /// <summary>Panel users change their own user. The super administrator, all of them.</summary>
    private const string PanelSelfPolicy = "panel-self-session";

    /// <summary>Any session, of the panel or of an affiliate.</summary>
    private const string AnyUserPolicy = "user-session";

    /// <summary>Affiliates, and the administrators on their behalf.</summary>
    private const string AffiliatePolicy = "affiliate-session";

    /// <summary>Affiliates reach their own account. The administrators, all of them.</summary>
    private const string OwnerPolicy = "owner-session";

    private const string AccountId = "accountId";
    private const string CatchAll = "{**catch-all}";

    /// <summary>The names of the roles as the menu of the panel compares them.</summary>
    private static readonly string[] SuperAdministrators = ["SUPER_ADMIN"];

    private static readonly string[] Administrators = ["Administrador", .. SuperAdministrators];

    private static readonly Dictionary<string, SessionRequirement> Policies = new()
    {
        [SuperAdminPolicy] = new() { PanelRoles = SuperAdministrators },
        [AdminPolicy] = new(),
        [PurchasesPolicy] = new() { PanelRoles = [.. Administrators, "subAdministrador"] },
        [PanelPolicy] = new() { PanelRoles = null },
        [PanelOwnerPolicy] = new() { PanelRoles = null, OwnAccountOnly = true },
        [PanelSelfPolicy] = new() { PanelRoles = null, OwnAccountOnly = true, EveryAccountRoles = SuperAdministrators },
        [AnyUserPolicy] = new() { Affiliates = true, PanelRoles = null },
        [AffiliatePolicy] = new() { Affiliates = true },
        [OwnerPolicy] = new() { Affiliates = true, OwnAccountOnly = true },
    };

    /// <summary>
    /// Owner routes mark where the account goes with {accountId}, either in the path or in the query.
    /// Where it goes inside the body, the service checks it: see OwnAccountOnlyAttribute.
    /// The ticket chat takes its policy from appsettings.json.
    /// What each role of the panel reaches is what its menu shows, in sidebar-admin-items.ts of the webs.
    /// </summary>
    private static readonly (string Method, string Path, string Policy)[] Routes =
    [
        // Payments and balance.
        ("POST", "/api/{version}/coinPay/sendFunds", AdminPolicy),
        ("POST", "/api/{version}/conPayments/createMassWithdrawal", AdminPolicy),
        ("POST", "/api/{version}/wallet/createCreditAdmin", AdminPolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/wallet/rejectOrCancelRevertDebitTransaction", PurchasesPolicy),
        ("DELETE", "/api/{version}/wallet/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletModel1A/createServiceBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/walletModel1B/createServiceBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/walletRequest/processOption", AdminPolicy),
        ("POST", "/api/{version}/walletRequest/administrativePaymentAsync", AdminPolicy),
        ("POST", "/api/{version}/paymentTransaction/confirmPayment", PurchasesPolicy),
        ("POST", "/api/{version}/invoice/processAndReturnBalancesForModels1A1B2", PurchasesPolicy),
        ("POST", "/api/{version}/invoice/handleDebitTransaction", AdminPolicy),
        ("POST", "/api/{version}/invoice/revertCoinPaymentTransactions", AdminPolicy),

        // What affiliates pay, buy and withdraw.
        ("POST", "/api/{version}/wallet/payWithMyBalance", AffiliatePolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceForOthers", AffiliatePolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceModel2", AffiliatePolicy),
        ("POST", "/api/{version}/wallet/payMembershipWithMyBalance", AffiliatePolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceCourses", AffiliatePolicy),
        ("POST", "/api/{version}/wallet/transferBalance", AffiliatePolicy),
        ("POST", "/api/{version}/wallet/transferBalanceForNewAffiliates", AffiliatePolicy),
        ("POST", "/api/{version}/walletModel1A/payWithMyBalance1A", AffiliatePolicy),
        ("POST", "/api/{version}/walletModel1A/payWithMyServiceBalance", AffiliatePolicy),
        ("POST", "/api/{version}/walletModel1B/payWithMyBalance1B", AffiliatePolicy),
        ("POST", "/api/{version}/walletModel1B/payWithMyServiceBalance", AffiliatePolicy),
        ("POST", "/api/{version}/walletRequest", AffiliatePolicy),
        ("POST", "/api/{version}/walletRequest/createWalletRequestRevert", AffiliatePolicy),
        ("POST", "/api/{version}/matrixQualification/process_direct_payment_matrix_activation_async", AffiliatePolicy),
        ("POST", "/api/{version}/paymentTransaction", AffiliatePolicy),
        ("POST", "/api/{version}/coinPay/createTransaction", AffiliatePolicy),
        ("POST", "/api/{version}/coinPay/createChannel", AffiliatePolicy),
        ("GET", "/api/{version}/coinPay/getNetworksByIdCurrency", AffiliatePolicy),
        ("GET", "/api/{version}/coinPay/getTransactionByReference", AffiliatePolicy),
        ("POST", "/api/{version}/conPayments/createPayment", AffiliatePolicy),
        ("GET", "/api/{version}/conPayments/getTransactionInfo", AffiliatePolicy),
        ("POST", "/api/{version}/pagadito/create_transaction", AffiliatePolicy),

        // Their balances, invoices and history.
        ("GET", "/api/{version}/wallet/getBalanceInformationByAffiliateId/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/walletModel1A/getBalanceInformationByAffiliateId/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/walletModel1B/getBalanceInformationByAffiliateId/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/wallet/getWalletByAffiliateId/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/wallet/getPurchasesMadeInMyNetwork/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/walletRequest/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/userStatistics/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoicesByUserId?id={accountId}", OwnerPolicy),
        ("GET", "/api/{version}/matrixQualification/has-reached-withdrawal-limit?userId={accountId}", OwnerPolicy),
        ("GET", "/api/{version}/invoice/create_invoice", AffiliatePolicy),
        ("GET", "/api/{version}/invoice/create_invoice_by_reference", AffiliatePolicy),

        // Balances, purchases and withdrawals of everyone.
        ("GET", "/api/{version}/wallet/getAllWallets", AdminPolicy),
        ("GET", "/api/{version}/wallet/getWalletsRequest", AdminPolicy),
        ("GET", "/api/{version}/wallet/{id}", AdminPolicy),
        ("GET", "/api/{version}/wallet/getWalletByUserId/{id}", AdminPolicy),
        ("GET", "/api/{version}/wallet/getBalanceInformationAdmin", PanelPolicy),
        ("GET", "/api/{version}/wallet/getAllAffiliatesWithPositiveBalance", AdminPolicy),
        ("POST", "/api/{version}/wallet/removeKeys", AdminPolicy),
        ("GET", "/api/{version}/walletRequest/getAllWalletsRequests", AdminPolicy),
        ("GET", "/api/{version}/walletRequest/getAllWalletRequestRevertTransaction", PurchasesPolicy),
        ("GET", "/api/{version}/paymentTransaction/getAllWireTransfer", PurchasesPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoices", PurchasesPolicy),
        ("GET", "/api/{version}/invoice/getMonthlyPurchasesSummary", PanelPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoicesForTradingAcademyPurchases", AdminPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoicesForModelOneAndTwo", PurchasesPolicy),
        ("GET", "/api/{version}/invoice/exportToExcel", PurchasesPolicy),
        ("GET", "/api/{version}/invoiceDetail/getAllInvoicesDetails", AdminPolicy),
        ("GET", "/api/{version}/resultsEcoPool/getAllResultsEcoPool", AdminPolicy),
        ("GET", "/api/{version}/walletHistory/getAllWalletsHistories", AdminPolicy),
        ("GET", "/api/{version}/walletHistory/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletHistory", AdminPolicy),
        ("PUT", "/api/{version}/walletHistory/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/walletHistory/{id}", AdminPolicy),
        ("GET", "/api/{version}/walletPeriod/getAllWalletsPeriods", AdminPolicy),
        ("GET", "/api/{version}/walletPeriod/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletPeriod", AdminPolicy),
        ("DELETE", "/api/{version}/walletPeriod/{id}", AdminPolicy),
        ("GET", "/api/{version}/walletRetentionConfig/getAllWalletsRetentionConfig", AdminPolicy),
        ("GET", "/api/{version}/walletRetentionConfig/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletRetentionConfig", AdminPolicy),
        ("DELETE", "/api/{version}/walletRetentionConfig/{id}", AdminPolicy),
        ("GET", "/api/{version}/walletWait/getAllWalletsWaits", AdminPolicy),
        ("GET", "/api/{version}/walletWait/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletWait", AdminPolicy),
        ("PUT", "/api/{version}/walletWait/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/walletWait/{id}", AdminPolicy),
        ("GET", "/api/{version}/walletWithdrawal/getAllWalletsWithdrawals", AdminPolicy),
        ("GET", "/api/{version}/walletWithdrawal/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletWithdrawal", AdminPolicy),
        ("PUT", "/api/{version}/walletWithdrawal/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/walletWithdrawal/{id}", AdminPolicy),

        // Commissions: running them, or changing who qualifies.
        ("POST", "/api/{version}/modelProcess/execute_process_first", AdminPolicy),
        ("POST", "/api/{version}/modelProcess/execute_process_second", AdminPolicy),
        ("POST", "/api/{version}/modelProcess/eco_pool_configuration", AdminPolicy),
        ("GET", "/api/{version}/modelProcess", AdminPolicy),
        ("GET", "/api/{version}/modelProcess/getProgressPercentage/{id}", AdminPolicy),
        ("POST", "/api/{version}/matrixEarnings", AdminPolicy),
        ("PUT", "/api/{version}/matrixQualification", AdminPolicy),
        ("GET", "/api/{version}/matrixQualification/get_by_user_and_matrix_type", AdminPolicy),
        ("GET", "/api/{version}/matrixQualification/process_qualification", AdminPolicy),
        ("POST", "/api/{version}/matrixQualification/process_qualification_admin", AdminPolicy),
        ("POST", "/api/{version}/matrixQualification/check_qualification", AdminPolicy),
        ("POST", "/api/{version}/matrixQualification/all_inconsistent_records", AdminPolicy),
        ("POST", "/api/{version}/matrixQualification/process_all_qualifications", AdminPolicy),
        ("POST", "/api/{version}/matrix/have_2_children", AdminPolicy),
        ("GET", "/api/{version}/matrix/is_active_in_matrix", AdminPolicy),
        ("GET", "/api/{version}/matrix/get_upline_position_async", AdminPolicy),
        ("POST", "/api/{version}/leaderBoard/model4/getResultTree", AdminPolicy),
        ("POST", "/api/{version}/leaderBoard/model4/deleteTree", AdminPolicy),
        ("POST", "/api/{version}/leaderBoard/model5/addTree", AdminPolicy),
        ("POST", "/api/{version}/leaderBoard/model5/deleteTree", AdminPolicy),
        ("POST", "/api/{version}/leaderBoard/model6/addTree", AdminPolicy),
        ("POST", "/api/{version}/leaderBoard/model6/deleteTree", AdminPolicy),

        // The accounts of the company at the payment providers.
        ("GET", "/api/{version}/conPayments/profile", AdminPolicy),
        ("GET", "/api/{version}/conPayments/getDepositAddress", AdminPolicy),
        ("GET", "/api/{version}/conPayments/getCoinBalances", AdminPolicy),
        ("POST", "/api/{version}/coinPay/createAddress", AdminPolicy),
        ("GET", "/api/{version}/coinPay/getTransactionById", AdminPolicy),

        // Products. The catalog itself is open: the public pages show it.
        ("GET", "/api/{version}/product/getAllProductsAdmin", AdminPolicy),
        ("POST", "/api/{version}/product", AdminPolicy),
        ("PUT", "/api/{version}/product/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/product/{id}", AdminPolicy),

        // Settings of the business. Affiliates only read what their screens show.
        ("GET", "/api/{version}/configuration/get_general_configuration", AffiliatePolicy),
        ("GET", "/api/{version}/configuration/get_withdrawals_wallet_configuration", AffiliatePolicy),
        ("GET", "/api/{version}/matrixConfiguration/get_all_matrix_configurations", AffiliatePolicy),
        ("GET", "/api/{version}/matrixConfiguration/get_matrix_configuration", AffiliatePolicy),
        ("GET", "/api/{version}/grading", AffiliatePolicy),
        ("GET", "/api/{version}/grading/get_grading", AffiliatePolicy),
        ("POST", "/api/{version}/configuration/matrix_configuration", AdminPolicy),
        ("GET", "/api/{version}/configuration/get_matrix_configuration", AdminPolicy),
        ("POST", "/api/{version}/configuration/product_configuration", AdminPolicy),
        ("GET", "/api/{version}/configuration/get_product_configuration", AdminPolicy),
        ("POST", "/api/{version}/configuration/compensation_plans_configuration", AdminPolicy),
        ("GET", "/api/{version}/configuration/get_compensation_plans_configuration", AdminPolicy),
        ("POST", "/api/{version}/configuration/withdrawals_wallet_configuration", AdminPolicy),
        ("POST", "/api/{version}/configuration/additional_parameters_wallet_configuration", AdminPolicy),
        ("GET", "/api/{version}/configuration/get_additional_parameters_wallet_configuration", AdminPolicy),
        ("GET", "/api/{version}/configuration/get_points_configuration", AdminPolicy),
        ("POST", "/api/{version}/configuration/set_general_configuration", AdminPolicy),
        ("GET", "/api/{version}/concept", AdminPolicy),
        ("GET", "/api/{version}/concept/get_concept", AdminPolicy),
        ("POST", "/api/{version}/concept", AdminPolicy),
        ("PUT", "/api/{version}/concept/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/concept/{id}", AdminPolicy),
        ("GET", "/api/{version}/conceptConfiguration/get_all_concept_configuration", AdminPolicy),
        ("POST", "/api/{version}/conceptConfiguration", AdminPolicy),
        ("PUT", "/api/{version}/conceptConfiguration/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/conceptConfiguration/{id}", AdminPolicy),
        ("POST", "/api/{version}/grading", AdminPolicy),
        ("PUT", "/api/{version}/grading/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/grading/{id}", AdminPolicy),
        ("GET", "/api/{version}/groups", AdminPolicy),
        ("POST", "/api/{version}/groups", AdminPolicy),
        ("PUT", "/api/{version}/groups/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/groups/{id}", AdminPolicy),
        ("GET", "/api/{version}/incentives", AdminPolicy),
        ("POST", "/api/{version}/incentives", AdminPolicy),
        ("PUT", "/api/{version}/incentives/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/incentives/{id}", AdminPolicy),

        // File storage. Affiliates only upload through the account service, which keeps each one
        // inside their own folders.
        ("POST", "/api/{version}/account-storage/upload", AnyUserPolicy),
        ("POST", "/api/{version}/inventory-storage/upload", AdminPolicy),
        ("POST", "/api/{version}/storage/upload", AdminPolicy),

        // The account of each affiliate: only its owner and the administration.
        ("PUT", "/api/{version}/userAffiliateInfo/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_user_profile/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_password_user/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_pin/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/secret_question/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_image/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_image/card_id/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_image_id_path/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_card_id_authorization/{accountId}", OwnerPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_message_alert/{accountId}", OwnerPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/generateVerificationCode/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_user_id/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getPersonalNetwork/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/auth/login_movements/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getNetworkDetails/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/url_signup_generate/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/affiliateAddress/getAffiliateAddressByAffiliateId/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/affiliateBtc/get_affiliate_btc_by_affiliate_id/{accountId}", OwnerPolicy),
        ("GET", "/api/{version}/ticket/getAllTickets/{accountId}", OwnerPolicy),
        ("POST", "/api/{version}/affiliateAddress", AffiliatePolicy),
        ("POST", "/api/{version}/affiliateBtc", AffiliatePolicy),
        ("PUT", "/api/{version}/affiliateBtc", AffiliatePolicy),
        ("POST", "/api/{version}/userAffiliateInfo/validationCode", AffiliatePolicy),
        ("POST", "/api/{version}/ticket", AffiliatePolicy),
        ("GET", "/api/{version}/ticketCategories/get_all", AffiliatePolicy),
        ("POST", "/api/{version}/matrix/get_matrix_tree", AffiliatePolicy),
        ("GET", "/api/{version}/matrix/uni_level", AffiliatePolicy),
        ("GET", "/api/{version}/leaderBoard/model4/getTree", AffiliatePolicy),
        ("GET", "/api/{version}/leaderBoard/model5/getTree", AffiliatePolicy),
        ("GET", "/api/{version}/leaderBoard/model6/getTree", AffiliatePolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getTotalAffiliatesByCountries", AnyUserPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getTotalActiveMembers", AffiliatePolicy),

        // Lists of affiliates and what the administration decides about them.
        ("GET", "/api/{version}/userAffiliateInfo/get_all", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_all_paged", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_all_without_authorization", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_last_registered_users", PanelPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getUserByEmail/{email}", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/get_accounts_eco_pool", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/authorization_affiliates", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/send_email_confirmation/{id}", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/resendEmailConfirmation/{id}", AdminPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_activation_date/{id}", AdminPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/revert_activation/{id}", AdminPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_grading/{id}/{gradingId}", AdminPolicy),
        ("POST", "/api/{version}/auth/generate_hash", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getMonthlyRegistrationsSummary", PanelPolicy),
        ("GET", "/api/{version}/affiliateAddress", AdminPolicy),
        ("POST", "/api/{version}/affiliateBtc/get_affiliates_btc_by_ids", AdminPolicy),

        // Users, roles and privileges.
        ("GET", "/api/{version}/user/get_all", AdminPolicy),
        ("GET", "/api/{version}/user/get_user?id={accountId}", PanelOwnerPolicy),
        ("GET", "/api/{version}/user/get_users_rol_id", AdminPolicy),
        ("PUT", "/api/{version}/user/update_password_user/{accountId}", PanelSelfPolicy),
        ("PUT", "/api/{version}/user/update_image_profile_url/{accountId}", PanelSelfPolicy),
        ("POST", "/api/{version}/user", SuperAdminPolicy),
        ("PUT", "/api/{version}/user/{accountId}", PanelSelfPolicy),
        ("DELETE", "/api/{version}/user/{id}", SuperAdminPolicy),
        ("POST", "/api/{version}/role", SuperAdminPolicy),
        ("PUT", "/api/{version}/role/{id}", SuperAdminPolicy),
        ("DELETE", "/api/{version}/role/{id}", SuperAdminPolicy),
        ("POST", "/api/{version}/privilege", SuperAdminPolicy),
        ("PUT", "/api/{version}/privilege/{id}", SuperAdminPolicy),
        ("GET", "/api/{version}/role/get_all", AdminPolicy),
        ("GET", "/api/{version}/role/get_rol", AdminPolicy),
        ("GET", "/api/{version}/privilege/get_all", AdminPolicy),
        ("GET", "/api/{version}/privilege/get_privilege_rol_id", AdminPolicy),
        ("GET", "/api/{version}/menuConfiguration/get_all", AdminPolicy),

        // Outgoing mail and its templates.
        ("POST", "/api/{version}/email/send", AdminPolicy),
        ("POST", "/api/{version}/template", AdminPolicy),
        ("PUT", "/api/{version}/template/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/template/{id}", AdminPolicy),
        ("GET", "/api/{version}/template", AdminPolicy),
        ("GET", "/api/{version}/template/{templateKey}", AdminPolicy),
        ("GET", "/api/{version}/email-sender-config", AdminPolicy),
        ("POST", "/api/{version}/invoice/sendInvitationsForUpcomingCourses", AdminPolicy),
    ];

    /// <summary>Open to everyone, but with a limit of their own: see <see cref="RequestLimits"/>.</summary>
    private static readonly (string Method, string Path)[] SignInRoutes =
    [
        ("POST", "/api/{version}/auth/login"),
        ("POST", "/api/{version}/userAffiliateInfo/sendEmailToChangePassword"),
        ("POST", "/api/{version}/userAffiliateInfo/resetPassword"),
    ];

    public static IReverseProxyBuilder AddSessionProtection(
        this IReverseProxyBuilder proxy, IConfiguration configuration, string jwtKey)
    {
        proxy.Services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = configuration["Jwt:Issuer"],
                ValidAudience = configuration["Jwt:Audience"],
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    context.Token = context.Request.Headers[HeaderName].ToString();
                    if (context.Token.Length == 0 && context.Request.Path.StartsWithSegments("/hubs"))
                        context.Token = context.Request.Query[QueryTokenName].ToString();
                    // Otherwise the handler would go on to read Authorization.
                    if (context.Token.Length == 0) context.NoResult();
                    return Task.CompletedTask;
                },
                OnTokenValidated = async context =>
                {
                    if (!await context.HttpContext.RequestServices.GetRequiredService<OpenSessions>()
                            .IsOpenAsync(context.Principal!))
                        context.Fail("The password has changed since this session was opened.");
                },
                OnChallenge = context =>
                {
                    context.HandleResponse();
                    return AskToSignInAsync(context.Response);
                },
                OnForbidden = context => RejectAsync(context.Response, StatusCodes.Status403Forbidden,
                    "session_forbidden", "Tu cuenta no tiene permiso para esta operación."),
            };
        });

        proxy.Services.AddMemoryCache();
        proxy.Services.AddSingleton(TimeProvider.System);
        // Its requests are the same over and over, and the log is read by people.
        proxy.Services.AddHttpClient(nameof(OpenSessions)).RemoveAllLoggers();
        proxy.Services.AddSingleton<OpenSessions>();
        proxy.Services.AddSingleton<IAuthorizationHandler, SessionHandler>();
        var policies = proxy.Services.AddAuthorizationBuilder();
        foreach (var (name, requirement) in Policies)
            policies.AddPolicy(name, policy => policy.AddAuthenticationSchemes(Scheme).AddRequirements(requirement));

        return proxy
            .LoadFromMemory(CreateRoutes(configuration), [])
            .AddTransforms(context =>
            {
                var isProtected = Policies.ContainsKey(context.Route.AuthorizationPolicy ?? "");
                context.AddRequestTransform(transform =>
                {
                    var headers = transform.ProxyRequest.Headers;
                    headers.Remove(BrandHeaderName);
                    headers.Remove(AccountHeaderName);
                    headers.Remove(ObservedAccountHeaderName);
                    headers.Remove(PanelUserHeaderName);
                    // The address of each request is logged, here and in the services.
                    transform.Query.Collection.Remove(QueryTokenName);
                    if (!isProtected) return ValueTask.CompletedTask;

                    var user = transform.HttpContext.User;
                    var isEnforced = IsEnforced(configuration);
                    if (isEnforced && user.FindFirstValue("brand_id") is { } brandId)
                        headers.TryAddWithoutValidation(BrandHeaderName, brandId);
                    if (user.FindFirstValue("token_type") == "affiliate")
                        headers.TryAddWithoutValidation(
                            isEnforced ? AccountHeaderName : ObservedAccountHeaderName,
                            user.FindFirstValue(ClaimTypes.NameIdentifier));
                    if (isEnforced && user.FindFirstValue("token_type") == "admin")
                        headers.TryAddWithoutValidation(
                            PanelUserHeaderName, user.FindFirstValue(ClaimTypes.NameIdentifier));
                    return ValueTask.CompletedTask;
                });
            });
    }

    /// <summary>
    /// Closes what the policies of the routes do not see: the session that some services read from
    /// Authorization, and the ticket chat, which stays connected for hours after being let through.
    /// </summary>
    public static IApplicationBuilder UseSessionClosing(this IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            var sessions = context.RequestServices.GetRequiredService<OpenSessions>();
            if (!IsEnforced(context.RequestServices.GetRequiredService<IConfiguration>()))
            {
                await next(context);
                return;
            }

            if (!await sessions.IsOpenAsync(context.User))
            {
                await AskToSignInAsync(context.Response);
                return;
            }

            if (!context.Request.Path.StartsWithSegments("/hubs"))
            {
                await next(context);
                return;
            }

            using var finished = new CancellationTokenSource();
            var watching = AbortWhenClosedAsync(context, context.User, sessions, finished.Token);
            try
            {
                await next(context);
            }
            finally
            {
                await finished.CancelAsync();
                await watching;
            }
        });

    private static async Task AbortWhenClosedAsync(
        HttpContext context, ClaimsPrincipal session, OpenSessions sessions, CancellationToken finished)
    {
        using var timer = new PeriodicTimer(sessions.Recheck);
        try
        {
            while (await timer.WaitForNextTickAsync(finished))
            {
                if (await sessions.IsOpenAsync(session)) continue;
                context.Abort();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Disconnected on its own.
        }
    }

    private static Task AskToSignInAsync(HttpResponse response)
        => RejectAsync(response, StatusCodes.Status401Unauthorized,
            "session_required", "Tu sesión ha caducado. Vuelve a iniciar sesión.");

    /// <summary>When off, a missing session is only logged. Meant for the days the webs are being updated.</summary>
    private static bool IsEnforced(IConfiguration configuration)
        => configuration.GetValue("SessionProtection:Enforce", true);

    /// <summary>Copies cluster, headers, rate limit and destination from the route each entry narrows down.</summary>
    private static List<RouteConfig> CreateRoutes(IConfiguration configuration)
    {
        var configured = configuration.GetSection("ReverseProxy:Routes").GetChildren().ToList();
        var routes = new List<RouteConfig>();

        var signInRoutes = SignInRoutes.Select(route => (route.Method, route.Path, Policy: (string?)null));
        foreach (var (method, address, policy) in Routes.Select(route => (route.Method, route.Path, (string?)route.Policy))
                     .Concat(signInRoutes))
        {
            var (path, accountParameter) = SplitAccountParameter(address);
            var segments = path.Split('/');
            var parentPath = string.Join('/', segments.Take(4)) + "/" + CatchAll;
            var rest = string.Join('/', segments.Skip(4));
            var parents = configured
                .Where(route => parentPath.Equals(route["Match:Path"], StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Better not to start than to leave the route unprotected without anyone noticing.
            if (parents.Count == 0)
                throw new InvalidOperationException($"No proxy route matches the protected path '{path}'.");

            routes.AddRange(parents.Select(parent => new RouteConfig
            {
                RouteId = $"{parent.Key}:{method}:{rest}",
                ClusterId = parent["ClusterId"],
                AuthorizationPolicy = policy,
                RateLimiterPolicy = policy is null ? RequestLimits.SignInPolicy : parent["RateLimiterPolicy"],
                Metadata = accountParameter is null
                    ? null
                    : new Dictionary<string, string> { [AccountId] = accountParameter },
                Match = new RouteMatch
                {
                    Path = path,
                    Methods = [method],
                    Headers = parent.GetSection("Match:Headers").Get<RouteHeader[]>(),
                },
                Transforms =
                [
                    new Dictionary<string, string>
                    {
                        ["PathPattern"] = parent["Transforms:0:PathPattern"]!.Replace(CatchAll, rest).TrimEnd('/'),
                    },
                ],
            }));
        }

        return routes;
    }

    /// <summary>"/path?id={accountId}" is the path plus the name of the parameter that carries the account.</summary>
    private static (string Path, string? AccountParameter) SplitAccountParameter(string address)
        => address.Split('?') is [var path, var query]
            ? (path, query[..query.IndexOf('=')])
            : (address, null);

    private static Task RejectAsync(HttpResponse response, int status, string reason, string message)
    {
        response.StatusCode = status;
        return response.WriteAsJsonAsync(new { success = false, code = status, reason, message });
    }

    /// <summary>Who gets through. Whoever is not named does not.</summary>
    private sealed class SessionRequirement : IAuthorizationRequirement
    {
        public bool Affiliates { get; init; }

        /// <summary>Null when it does not depend on the role.</summary>
        public string[]? PanelRoles { get; init; } = Administrators;

        /// <summary>Only what belongs to the account of the session, except for <see cref="EveryAccountRoles"/>.</summary>
        public bool OwnAccountOnly { get; init; }

        public string[] EveryAccountRoles { get; init; } = Administrators;
    }

    private sealed class SessionHandler(IConfiguration configuration, ILogger<SessionRequirement> logger)
        : AuthorizationHandler<SessionRequirement>
    {
        protected override Task HandleRequirementAsync(
            AuthorizationHandlerContext context, SessionRequirement requirement)
        {
            var tokenType = context.User.FindFirstValue("token_type");
            var role = context.User.FindFirstValue(ClaimTypes.Role);
            var request = (context.Resource as HttpContext)?.Request;
            var reachesEveryAccount = tokenType == "admin" && requirement.EveryAccountRoles.Contains(role);
            var isNamed = tokenType switch
            {
                "admin" => requirement.PanelRoles?.Contains(role) ?? true,
                "affiliate" => requirement.Affiliates,
                _ => false,
            };
            var isAllowed = isNamed
                            && (!requirement.OwnAccountOnly || reachesEveryAccount || IsOwnAccount(context.User, request));
            if (isAllowed)
            {
                context.Succeed(requirement);
                return Task.CompletedTask;
            }

            logger.LogWarning(
                "[Gateway] Protected route without the required session: {Method} {Route}, session: {TokenType}, role: {Role}, origin: {Origin}",
                request?.Method,
                (request?.HttpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText,
                tokenType ?? "none",
                role,
                request?.Headers.Origin.ToString());

            if (!IsEnforced(configuration)) context.Succeed(requirement);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Compared as text: "010" or "+10" are not how the webs write an account. A parameter that
        /// comes twice is not taken either: the service would read just one of them.
        /// </summary>
        private static bool IsOwnAccount(ClaimsPrincipal user, HttpRequest? request)
        {
            var parameter = request?.HttpContext.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?
                .Config.Metadata?.GetValueOrDefault(AccountId);
            var account = parameter is null
                ? request?.RouteValues[AccountId] as string
                : request!.Query[parameter] is [var only] ? only : null;
            return user.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } id
                   && id.Equals(account, StringComparison.Ordinal);
        }
    }
}
