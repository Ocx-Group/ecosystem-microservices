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
    private const string AdminPolicy = "admin-session";
    private const string AnyUserPolicy = "user-session";
    private const string OwnerPolicy = "owner-session";
    private const string AccountId = "accountId";
    private const string CatchAll = "{**catch-all}";

    /// <summary>
    /// Owner routes mark where the account goes with {accountId}, either in the path or in the query.
    /// Where it goes inside the body, the service checks it: see OwnAccountOnlyAttribute.
    /// The ticket chat takes its policy from appsettings.json.
    /// </summary>
    private static readonly (string Method, string Path, string Policy)[] Routes =
    [
        // Payments and balance.
        ("POST", "/api/{version}/coinPay/sendFunds", AdminPolicy),
        ("POST", "/api/{version}/conPayments/createMassWithdrawal", AdminPolicy),
        ("POST", "/api/{version}/wallet/createCreditAdmin", AdminPolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/wallet/rejectOrCancelRevertDebitTransaction", AdminPolicy),
        ("DELETE", "/api/{version}/wallet/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletModel1A/createServiceBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/walletModel1B/createServiceBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/walletRequest/processOption", AdminPolicy),
        ("POST", "/api/{version}/walletRequest/administrativePaymentAsync", AdminPolicy),
        ("POST", "/api/{version}/paymentTransaction/confirmPayment", AdminPolicy),
        ("POST", "/api/{version}/invoice/processAndReturnBalancesForModels1A1B2", AdminPolicy),
        ("POST", "/api/{version}/invoice/handleDebitTransaction", AdminPolicy),
        ("POST", "/api/{version}/invoice/revertCoinPaymentTransactions", AdminPolicy),

        // What affiliates pay, buy and withdraw.
        ("POST", "/api/{version}/wallet/payWithMyBalance", AnyUserPolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceForOthers", AnyUserPolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceModel2", AnyUserPolicy),
        ("POST", "/api/{version}/wallet/payMembershipWithMyBalance", AnyUserPolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceCourses", AnyUserPolicy),
        ("POST", "/api/{version}/wallet/transferBalance", AnyUserPolicy),
        ("POST", "/api/{version}/wallet/transferBalanceForNewAffiliates", AnyUserPolicy),
        ("POST", "/api/{version}/walletModel1A/payWithMyBalance1A", AnyUserPolicy),
        ("POST", "/api/{version}/walletModel1A/payWithMyServiceBalance", AnyUserPolicy),
        ("POST", "/api/{version}/walletModel1B/payWithMyBalance1B", AnyUserPolicy),
        ("POST", "/api/{version}/walletModel1B/payWithMyServiceBalance", AnyUserPolicy),
        ("POST", "/api/{version}/walletRequest", AnyUserPolicy),
        ("POST", "/api/{version}/walletRequest/createWalletRequestRevert", AnyUserPolicy),
        ("POST", "/api/{version}/matrixQualification/process_direct_payment_matrix_activation_async", AnyUserPolicy),
        ("POST", "/api/{version}/paymentTransaction", AnyUserPolicy),
        ("POST", "/api/{version}/coinPay/createTransaction", AnyUserPolicy),
        ("POST", "/api/{version}/coinPay/createChannel", AnyUserPolicy),
        ("GET", "/api/{version}/coinPay/getNetworksByIdCurrency", AnyUserPolicy),
        ("GET", "/api/{version}/coinPay/getTransactionByReference", AnyUserPolicy),
        ("POST", "/api/{version}/conPayments/createPayment", AnyUserPolicy),
        ("GET", "/api/{version}/conPayments/getTransactionInfo", AnyUserPolicy),
        ("POST", "/api/{version}/pagadito/create_transaction", AnyUserPolicy),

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
        ("GET", "/api/{version}/invoice/create_invoice", AnyUserPolicy),
        ("GET", "/api/{version}/invoice/create_invoice_by_reference", AnyUserPolicy),

        // Balances, purchases and withdrawals of everyone.
        ("GET", "/api/{version}/wallet/getAllWallets", AdminPolicy),
        ("GET", "/api/{version}/wallet/getWalletsRequest", AdminPolicy),
        ("GET", "/api/{version}/wallet/{id}", AdminPolicy),
        ("GET", "/api/{version}/wallet/getWalletByUserId/{id}", AdminPolicy),
        ("GET", "/api/{version}/wallet/getBalanceInformationAdmin", AdminPolicy),
        ("GET", "/api/{version}/wallet/getAllAffiliatesWithPositiveBalance", AdminPolicy),
        ("POST", "/api/{version}/wallet/removeKeys", AdminPolicy),
        ("GET", "/api/{version}/walletRequest/getAllWalletsRequests", AdminPolicy),
        ("GET", "/api/{version}/walletRequest/getAllWalletRequestRevertTransaction", AdminPolicy),
        ("GET", "/api/{version}/paymentTransaction/getAllWireTransfer", AdminPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoices", AdminPolicy),
        ("GET", "/api/{version}/invoice/getMonthlyPurchasesSummary", AdminPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoicesForTradingAcademyPurchases", AdminPolicy),
        ("GET", "/api/{version}/invoice/getAllInvoicesForModelOneAndTwo", AdminPolicy),
        ("GET", "/api/{version}/invoice/exportToExcel", AdminPolicy),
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
        ("GET", "/api/{version}/configuration/get_general_configuration", AnyUserPolicy),
        ("GET", "/api/{version}/configuration/get_withdrawals_wallet_configuration", AnyUserPolicy),
        ("GET", "/api/{version}/matrixConfiguration/get_all_matrix_configurations", AnyUserPolicy),
        ("GET", "/api/{version}/matrixConfiguration/get_matrix_configuration", AnyUserPolicy),
        ("GET", "/api/{version}/grading", AnyUserPolicy),
        ("GET", "/api/{version}/grading/get_grading", AnyUserPolicy),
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
        ("POST", "/api/{version}/affiliateAddress", AnyUserPolicy),
        ("POST", "/api/{version}/affiliateBtc", AnyUserPolicy),
        ("PUT", "/api/{version}/affiliateBtc", AnyUserPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/validationCode", AnyUserPolicy),
        ("POST", "/api/{version}/ticket", AnyUserPolicy),
        ("GET", "/api/{version}/ticketCategories/get_all", AnyUserPolicy),
        ("POST", "/api/{version}/matrix/get_matrix_tree", AnyUserPolicy),
        ("GET", "/api/{version}/matrix/uni_level", AnyUserPolicy),
        ("GET", "/api/{version}/leaderBoard/model4/getTree", AnyUserPolicy),
        ("GET", "/api/{version}/leaderBoard/model5/getTree", AnyUserPolicy),
        ("GET", "/api/{version}/leaderBoard/model6/getTree", AnyUserPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getTotalAffiliatesByCountries", AnyUserPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getTotalActiveMembers", AnyUserPolicy),

        // Lists of affiliates and what the administration decides about them.
        ("GET", "/api/{version}/userAffiliateInfo/get_all", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_all_paged", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_all_without_authorization", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/get_last_registered_users", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getUserByEmail/{email}", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/get_accounts_eco_pool", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/authorization_affiliates", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/send_email_confirmation/{id}", AdminPolicy),
        ("POST", "/api/{version}/userAffiliateInfo/resendEmailConfirmation/{id}", AdminPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_activation_date/{id}", AdminPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/revert_activation/{id}", AdminPolicy),
        ("PUT", "/api/{version}/userAffiliateInfo/update_grading/{id}/{gradingId}", AdminPolicy),
        ("POST", "/api/{version}/auth/generate_hash", AdminPolicy),
        ("GET", "/api/{version}/userAffiliateInfo/getMonthlyRegistrationsSummary", AdminPolicy),
        ("GET", "/api/{version}/affiliateAddress", AdminPolicy),
        ("POST", "/api/{version}/affiliateBtc/get_affiliates_btc_by_ids", AdminPolicy),

        // Users, roles and privileges.
        ("GET", "/api/{version}/user/get_all", AdminPolicy),
        ("GET", "/api/{version}/user/get_user", AdminPolicy),
        ("GET", "/api/{version}/user/get_users_rol_id", AdminPolicy),
        ("PUT", "/api/{version}/user/update_password_user/{id}", AdminPolicy),
        ("PUT", "/api/{version}/user/update_image_profile_url/{id}", AdminPolicy),
        ("POST", "/api/{version}/user", AdminPolicy),
        ("PUT", "/api/{version}/user/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/user/{id}", AdminPolicy),
        ("POST", "/api/{version}/role", AdminPolicy),
        ("PUT", "/api/{version}/role/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/role/{id}", AdminPolicy),
        ("POST", "/api/{version}/privilege", AdminPolicy),
        ("PUT", "/api/{version}/privilege/{id}", AdminPolicy),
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
        proxy.Services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .AddRequirements(new SessionRequirement("admin")))
            .AddPolicy(AnyUserPolicy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .AddRequirements(new SessionRequirement("admin", "affiliate")))
            .AddPolicy(OwnerPolicy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .AddRequirements(new SessionRequirement("admin", "affiliate") { OwnAccountOnly = true }));

        return proxy
            .LoadFromMemory(CreateRoutes(configuration), [])
            .AddTransforms(context =>
            {
                var isProtected = context.Route.AuthorizationPolicy is AdminPolicy or AnyUserPolicy or OwnerPolicy;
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

    private sealed class SessionRequirement(params string[] tokenTypes) : IAuthorizationRequirement
    {
        public string[] TokenTypes { get; } = tokenTypes;

        /// <summary>Affiliates only reach the account in the path when it is theirs.</summary>
        public bool OwnAccountOnly { get; init; }
    }

    private sealed class SessionHandler(IConfiguration configuration, ILogger<SessionRequirement> logger)
        : AuthorizationHandler<SessionRequirement>
    {
        protected override Task HandleRequirementAsync(
            AuthorizationHandlerContext context, SessionRequirement requirement)
        {
            var tokenType = context.User.FindFirstValue("token_type");
            var request = (context.Resource as HttpContext)?.Request;
            var isAllowed = requirement.TokenTypes.Contains(tokenType)
                            && (!requirement.OwnAccountOnly || tokenType == "admin" || IsOwnAccount(context.User, request));
            if (isAllowed)
            {
                context.Succeed(requirement);
                return Task.CompletedTask;
            }

            logger.LogWarning(
                "[Gateway] Protected route without the required session: {Method} {Route}, session: {TokenType}, origin: {Origin}",
                request?.Method,
                (request?.HttpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText,
                tokenType ?? "none",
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
