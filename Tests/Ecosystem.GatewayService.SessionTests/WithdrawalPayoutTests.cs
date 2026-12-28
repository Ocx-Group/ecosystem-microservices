using System.Net;
using System.Reflection;
using System.Text;
using AutoMapper;
using Ecosystem.Domain.Core.BrandConfiguration;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.CoinPay;
using Ecosystem.WalletService.Application.Commands.CoinPayments;
using Ecosystem.WalletService.Application.Commands.WalletRequest;
using Ecosystem.WalletService.Application.Handlers.CoinPay;
using Ecosystem.WalletService.Application.Handlers.CoinPayments;
using Ecosystem.WalletService.Application.Handlers.WalletRequest;
using Ecosystem.WalletService.Application.Mappings;
using Ecosystem.WalletService.Application.Queries.WalletRequest;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Domain.Configuration;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Requests.CoinPayRequest;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Ecosystem.WalletService.Domain.Requests.WalletRequest;
using Ecosystem.WalletService.Domain.Responses;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// Only what somebody asked to withdraw leaves the company, and only once. Maria, the affiliate 9, has 100
/// and asked for them in the request 5.
/// </summary>
public sealed class WithdrawalPayoutTests
{
    private const string CoinPay = "CoinPay";
    private const string CoinPayments = "CoinPayments";
    private const short Pending = 0, Paid = 1, Cancelled = 2, Paying = 3;

    private readonly InMemoryOperationLock _lock = new();
    private readonly List<WalletsRequest> _requests = [Request(5, 9, 100)];
    private readonly List<Wallet> _debits = [];
    private readonly List<string> _sent = [];
    private readonly List<long> _closedByHand = [];
    private readonly Dictionary<int, decimal> _balances = new() { [9] = 100, [10] = 100 };
    private Provider _provider = Provider.Pays;
    private string? _address = "0x9";
    private int _readingTime = 5;
    private Func<Task>? _onSending;
    private Task _arrivedMeanwhile = Task.CompletedTask;
    private bool _isDatabaseDown;
    private bool _isStoredPaymentFailing;

    private enum Provider { Pays, Refuses, DoesNotAnswer, Breaks }

    // ---- What is paid

    [Theory]
    [InlineData(CoinPay, "0x9:100")]
    [InlineData(CoinPayments, "0x9:99")] // It keeps 1 for the fee.
    public async Task PendingRequest_IsPaidAndCharged(string provider, string sent)
    {
        await PayAsync(provider, (5, 9, 100));

        Assert.Equal(sent, Assert.Single(_sent));
        Assert.Equal((9, 100m), (Assert.Single(_debits).AffiliateId, _debits[0].Debit));
        Assert.Equal(Paid, _requests[0].Status);
    }

    [Theory]
    [InlineData(CoinPay, 5, 9, 5000)]
    [InlineData(CoinPay, 5, 9, 1)]
    [InlineData(CoinPay, 5, 10, 100)]
    [InlineData(CoinPay, 999, 9, 100)]
    [InlineData(CoinPayments, 5, 9, 5000)]
    [InlineData(CoinPayments, 5, 9, 2)]
    [InlineData(CoinPayments, 5, 10, 100)]
    [InlineData(CoinPayments, 999, 9, 100)]
    public async Task WhatNobodyAskedFor_IsNotSent(string provider, int id, int affiliateId, int amount)
    {
        await PayAsync(provider, (id, affiliateId, amount));

        AssertNothingWasSent();
        Assert.Equal(Pending, _requests[0].Status);
    }

    [Theory]
    [InlineData(CoinPay, Paid, 1, "withdrawal_request")]
    [InlineData(CoinPay, Cancelled, 1, "withdrawal_request")]
    [InlineData(CoinPay, Pending, 2, "withdrawal_request")]
    [InlineData(CoinPay, Pending, 1, "revert_invoice_request")]
    [InlineData(CoinPayments, Paid, 1, "withdrawal_request")]
    [InlineData(CoinPayments, Cancelled, 1, "withdrawal_request")]
    [InlineData(CoinPayments, Pending, 2, "withdrawal_request")]
    [InlineData(CoinPayments, Pending, 1, "revert_invoice_request")]
    public async Task WhatIsNotAPendingWithdrawalOfThisBrand_IsNotSent(string provider, short status, long brand, string type)
    {
        _requests[0] = Request(5, 9, 100, status, brand, type);

        await PayAsync(provider, (5, 9, 100));

        AssertNothingWasSent();
        Assert.Equal(status, _requests[0].Status);
    }

    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task SameRequest_IsNotPaidTwice(string provider)
    {
        _balances[9] = 1000;

        await PayAsync(provider, (5, 9, 100), (5, 9, 100));
        await PayAsync(provider, (5, 9, 100));

        Assert.Single(_sent);
        Assert.Single(_debits);
    }

    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task NextWithdrawalOfTheSameAccount_IsAlsoRecorded(string provider)
    {
        _balances[9] = 1000;
        _requests.Add(Request(6, 9, 80));

        await PayAsync(provider, (5, 9, 100));
        await PayAsync(provider, (6, 9, 80));

        Assert.Equal(2, _debits.Count);
        Assert.All(_requests, r => Assert.Equal(Paid, r.Status));
    }

    /// <summary>The account is empty after the first payment, but that is not the reason.</summary>
    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task SameRequest_SaysThatItIsNoLongerPending(string provider)
    {
        await PayAsync(provider, (5, 9, 100));

        Assert.Contains("ya no está pendiente", await PayAsync(provider, (5, 9, 100)));
    }

    /// <summary>Even if the turns failed: the database gives each request to a single caller.</summary>
    [Fact]
    public async Task SameRequest_WithoutTurns_IsTakenOnce()
    {
        _readingTime = 50;
        var callers = Enumerable.Range(0, 8).Select(_ => Create<WithdrawalPayouts>()).ToList();

        var taken = await Task.WhenAll(callers.Select(c => c.TakeAsync(5, 9, 100)));

        Assert.Single(taken, t => t.Payout is not null);
    }

    [Fact]
    public async Task SameRequest_WithBothProvidersAndByHandAtOnce_IsPaidOnce()
    {
        _balances[9] = 1000;

        await Task.WhenAll(Enumerable.Range(0, 6).SelectMany(_ => new Task[]
        {
            PayAsync(CoinPay, (5, 9, 100)), PayAsync(CoinPayments, (5, 9, 100)), PayByHandAsync(5),
        }));

        Assert.Equal(1, _sent.Count + _closedByHand.Count);
    }

    /// <summary>For a while the same balance could be requested several times.</summary>
    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task Requests_ForMoreThanTheAccountHas_AreNotAllPaid(string provider)
    {
        _requests.Add(Request(6, 9, 100));

        await PayAsync(provider, (5, 9, 100), (6, 9, 100));

        Assert.Single(_sent);
        Assert.Equal((Paid, Pending), (_requests[0].Status, _requests[1].Status));
    }

    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task OneThatCannotBePaid_DoesNotStopTheOthers(string provider)
    {
        _requests.Add(Request(6, 10, 80));

        var answer = await PayAsync(provider, (999, 9, 100), (6, 10, 80));

        Assert.Single(_sent);
        Assert.Equal(Paid, _requests[1].Status);
        Assert.Contains("999", answer);
    }

    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task WithoutAPayoutAddress_StaysPending(string provider)
    {
        _address = null;

        await PayAsync(provider, (5, 9, 100));

        AssertNothingWasSent();
        Assert.Equal(Pending, _requests[0].Status);
    }

    /// <summary>CoinPay takes whole amounts. CoinPayments keeps 1, so there would be nothing left to send.</summary>
    [Theory]
    [InlineData(CoinPay, 50.5)]
    [InlineData(CoinPayments, 1)]
    public async Task AmountTheProviderCannotSend_StaysPending(string provider, double amount)
    {
        _requests[0] = Request(5, 9, (decimal)amount);

        await PayAsync(provider, (5, 9, (decimal)amount));

        AssertNothingWasSent();
        Assert.Equal(Pending, _requests[0].Status);
    }

    // ---- When the provider does not pay

    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task Refused_CanBePaidLater(string provider)
    {
        _provider = Provider.Refuses;
        await PayAsync(provider, (5, 9, 100));

        Assert.Empty(_debits);
        Assert.Equal(Pending, _requests[0].Status);

        _provider = Provider.Pays;
        await PayAsync(provider, (5, 9, 100));

        Assert.Equal((1, Paid), (_debits.Count, _requests[0].Status));
    }

    /// <summary>The money may have left. Paying again without looking would pay twice.</summary>
    [Theory]
    [InlineData(CoinPay, false)]
    [InlineData(CoinPay, true)]
    [InlineData(CoinPayments, false)]
    [InlineData(CoinPayments, true)]
    public async Task WithoutAnAnswer_IsNotSentAgain(string provider, bool breaks)
    {
        _provider = breaks ? Provider.Breaks : Provider.DoesNotAnswer;
        var answer = await PayAsync(provider, (5, 9, 100));

        Assert.Contains("sin confirmar", answer);
        Assert.Equal((1, Paying), (_sent.Count, _requests[0].Status));

        _provider = Provider.Pays;
        Assert.Contains("sin confirmar", await PayAsync(CoinPay, (5, 9, 100)));
        Assert.Contains("sin confirmar", await PayAsync(CoinPayments, (5, 9, 100)));

        Assert.Single(_sent);
    }

    [Theory]
    [InlineData(CoinPay)]
    [InlineData(CoinPayments)]
    public async Task PaidButNotRecorded_IsNotSentAgain(string provider)
    {
        _isDatabaseDown = true;
        await PayAsync(provider, (5, 9, 100));
        _isDatabaseDown = false;
        await PayAsync(provider, (5, 9, 100));

        Assert.Equal((1, Paying), (_sent.Count, _requests[0].Status));
    }

    /// <summary>If what is sent cannot be written down, nothing else is sent.</summary>
    [Fact]
    public async Task PaidButNotRecorded_StopsTheRest()
    {
        _requests.Add(Request(6, 10, 80));
        _isDatabaseDown = true;

        await PayAsync(CoinPay, (5, 9, 100), (6, 10, 80));

        Assert.Single(_sent);
        Assert.Equal(Pending, _requests[1].Status);
    }

    // ---- Closed by hand, without sending anything

    [Theory]
    [InlineData(Pending)]
    [InlineData(Paying)] // Somebody checked that it had left.
    public async Task ByHand_ClosesWhatIsOpen(short status)
    {
        _requests[0].Status = status;

        Assert.True((await PayByHandAsync(5)).IsSuccess);
        Assert.Equal((5L, Paid), (Assert.Single(_closedByHand), _requests[0].Status));
    }

    [Theory]
    [InlineData(Paid, 1, "withdrawal_request")]
    [InlineData(Cancelled, 1, "withdrawal_request")]
    [InlineData(Pending, 2, "withdrawal_request")]
    [InlineData(Pending, 1, "revert_invoice_request")]
    public async Task ByHand_LeavesTheRestAsItIs(short status, long brand, string type)
    {
        _requests[0] = Request(5, 9, 100, status, brand, type);

        Assert.False((await PayByHandAsync(5)).IsSuccess);
        Assert.Empty(_closedByHand);
    }

    [Fact]
    public async Task ByHand_IfItFails_TheUnconfirmedOneIsStillNotSentAgain()
    {
        _requests[0].Status = Paying;
        _isStoredPaymentFailing = true;

        await PayByHandAsync(5);

        Assert.Equal(Paying, _requests[0].Status);
    }

    /// <summary>It is not an unconfirmed one: another administrator is sending it right now.</summary>
    [Fact]
    public async Task ByHand_WhileItIsBeingPaid_IsNotChargedAgain()
    {
        _onSending = () => PayByHandAsync(5);

        await PayAsync(CoinPay, (5, 9, 100));
        await _arrivedMeanwhile;

        Assert.Equal((1, 0), (_debits.Count, _closedByHand.Count));
    }

    // ---- Denied

    [Theory]
    [InlineData(Pending, 1, Cancelled)]
    [InlineData(Paying, 1, Cancelled)] // Somebody checked that it had not left.
    [InlineData(Paid, 1, Paid)]
    [InlineData(Pending, 2, Pending)]
    public async Task Denied_OnlyIfItIsOpenAndOfThisBrand(short status, long brand, short expected)
    {
        _requests[0] = Request(5, 9, 100, status, brand);

        await DenyAsync(5);

        Assert.Equal(expected, _requests[0].Status);
    }

    [Fact]
    public async Task Denied_WhileItIsBeingPaid_IsPaid()
    {
        // It reads before the payment ends and would write after it.
        _onSending = () =>
        {
            _readingTime = 150;
            return DenyAsync(5);
        };

        await PayAsync(CoinPay, (5, 9, 100));
        await _arrivedMeanwhile;

        Assert.Equal((1, Paid), (_debits.Count, _requests[0].Status));
    }

    // ---- What the panel and the affiliate see

    [Fact]
    public async Task List_ShowsTheUnconfirmedOnesAsOpenAndMarked()
    {
        _requests[0].Status = Paying;
        _requests.Add(Request(6, 10, 80));

        var list = (await Create<GetAllWalletRequestsHandler>().Handle(new GetAllWalletRequestsQuery(), CancellationToken.None)).ToList();

        Assert.Equal([0, 0], list.Select(r => (int)r.Status!));
        Assert.Equal(["[ENVÍO SIN CONFIRMAR] Retiro", "Retiro"], list.Select(r => r.Concept));
        Assert.Equal([5, 6], list.Select(r => r.Id));
    }

    [Fact]
    public async Task List_OfTheAffiliate_ShowsTheUnconfirmedOnesAsPending()
    {
        _requests[0].Status = Paying;

        var list = await Create<GetWalletRequestByAffiliateIdHandler>()
            .Handle(new GetWalletRequestByAffiliateIdQuery(9), CancellationToken.None);

        Assert.Equal((0, "Retiro"), ((int)Assert.Single(list!).Status!, list!.First().Concept));
    }

    // ---- What the providers answer

    [Theory]
    [InlineData(200, """{"statusCode":1}""", "paid")]
    [InlineData(200, """{"statusCode":7,"message":"x"}""", "refused")]
    [InlineData(400, """{"statusCode":7}""", "refused")]
    [InlineData(401, "", "refused")]
    [InlineData(503, "", "refused")]
    [InlineData(408, "", "unknown")]
    [InlineData(500, """{"statusCode":7}""", "unknown")]
    [InlineData(504, "", "unknown")]
    [InlineData(200, "<html>", "unknown")]
    [InlineData(200, "", "unknown")]
    public async Task CoinPay_AnswerIsRead(int status, string body, string expected)
    {
        var answer = await CoinPayAdapter(new Answer(status, body), "token").SendFunds(new SendFundRequest());

        Assert.Equal(expected, answer switch { null => "unknown", { StatusCode: 1 } => "paid", _ => "refused" });
    }

    [Theory]
    [InlineData(200, """{"error":"ok","result":{"wd1":{"error":"ok","id":"C1","status":0,"amount":"99.00"}}}""", "paid")]
    [InlineData(200, """{"error":"That amount is larger than your balance!","result":[]}""", "refused")]
    [InlineData(200, """{"error":"Invalid key"}""", "refused")]
    [InlineData(403, "", "refused")]
    [InlineData(500, "", "unknown")]
    [InlineData(200, "<html>", "unknown")]
    [InlineData(200, """{"error":"ok","result":[]}""", "unknown")]
    public async Task CoinPayments_AnswerIsRead(int status, string body, string expected)
    {
        var answer = await CoinPaymentsAdapter(new Answer(status, body)).CreateMassWithdrawal([Withdrawal()]);

        Assert.Equal(expected, answer switch { null => "unknown", { Result: not null } => "paid", _ => "refused" });
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError, false)]
    [InlineData(HttpRequestError.NameResolutionError, false)]
    [InlineData(HttpRequestError.ResponseEnded, true)]
    public async Task BrokenConnection_IsUnknownOnlyIfTheOrderLeft(HttpRequestError error, bool isUnknown)
    {
        var failure = new HttpRequestException(error);

        Assert.Equal(isUnknown, await CoinPayAdapter(new Answer(failure), "token").SendFunds(new SendFundRequest()) is null);
        Assert.Equal(isUnknown, await CoinPaymentsAdapter(new Answer(failure)).CreateMassWithdrawal([Withdrawal()]) is null);
    }

    [Fact]
    public async Task Timeout_IsUnknown()
    {
        var failure = new TaskCanceledException();

        Assert.Null(await CoinPayAdapter(new Answer(failure), "token").SendFunds(new SendFundRequest()));
        Assert.Null(await CoinPaymentsAdapter(new Answer(failure)).CreateMassWithdrawal([Withdrawal()]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("breaks")]
    public async Task CoinPay_WithoutAccess_NothingWasSent(string? token)
    {
        var provider = new Answer(200, """{"statusCode":1}""");

        var answer = await CoinPayAdapter(provider, token).SendFunds(new SendFundRequest());

        Assert.NotNull(answer);
        Assert.NotEqual(1, answer.StatusCode);
        Assert.Equal(0, provider.Calls);
    }

    // ---- Helpers

    private static WalletsRequest Request(
        long id, int affiliateId, decimal amount, short status = Pending, long brand = 1, string type = "withdrawal_request")
        => new() { Id = id, AffiliateId = affiliateId, Amount = amount, Status = status, BrandId = brand, Type = type, Concept = "Retiro", OrderNumber = "1" };

    private static CoinPaymentMassWithdrawalRequest Withdrawal() => new() { Amount = 99, Address = "0x9", Currency = "USDT.BEP20" };

    private void AssertNothingWasSent()
    {
        Assert.Empty(_sent);
        Assert.Empty(_debits);
    }

    /// <summary>What the panel receives, as text.</summary>
    private async Task<string> PayAsync(string provider, params (int Id, int AffiliateId, decimal Amount)[] rows)
    {
        // As the panel sends it: the amounts of the withdrawals are read from the body.
        var body = "[" + string.Join(",", rows.Select(r => FormattableString.Invariant(
            $$"""{"id":{{r.Id}},"affiliateId":{{r.AffiliateId}},"amount":{{r.Amount}}}"""))) + "]";
        object? answer = provider == CoinPay
            ? await Create<SendCoinPayFundsHandler>().Handle(new SendCoinPayFundsCommand(Read<WithDrawalRequest>(body)), CancellationToken.None)
            : await Create<CreateMassWithdrawalHandler>().Handle(new CreateMassWithdrawalCommand(Read<CoinPaymentsWithdrawalRequest>(body)), CancellationToken.None);
        return System.Text.Json.JsonSerializer.Serialize(answer,
            new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static T[] Read<T>(string body)
        => System.Text.Json.JsonSerializer.Deserialize<T[]>(body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

    private Task<ResultResponse<int>> PayByHandAsync(params long[] ids)
        => Create<AdministrativePaymentHandler>().Handle(new AdministrativePaymentCommand(ids), CancellationToken.None);

    private Task DenyAsync(params long[] ids)
        => Create<ProcessWalletRequestOptionHandler>().Handle(new ProcessWalletRequestOptionCommand(1, [.. ids]), CancellationToken.None);

    /// <summary>Real services all the way down to the database, the providers and the other microservices.</summary>
    private T Create<T>() => (T)Create(typeof(T));

    private object Create(Type type)
    {
        if (type == typeof(IOperationLock)) return _lock;
        if (type == typeof(IMapper)) return new MapperConfiguration(c => c.AddProfile<WalletMappingProfile>()).CreateMapper();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ILogger<>))
            return Activator.CreateInstance(typeof(NullLogger<>).MakeGenericType(type.GenericTypeArguments))!;

        var service = !type.IsInterface
            ? type
            : typeof(WalletMappingProfile).Assembly.GetTypes().SingleOrDefault(t =>
                t is { IsClass: true, Namespace: "Ecosystem.WalletService.Application.Services" } && type.IsAssignableFrom(t));
        if (service is not null)
        {
            var constructor = service.GetConstructors().Single();
            return constructor.Invoke(constructor.GetParameters().Select(p => Create(p.ParameterType)).ToArray());
        }

        return typeof(WithdrawalPayoutTests).GetMethod(nameof(Fake), BindingFlags.NonPublic | BindingFlags.Instance)!
            .MakeGenericMethod(type).Invoke(this, null)!;
    }

    private T Fake<T>() where T : class
    {
        var proxy = DispatchProxy.Create<T, TransferOwnershipTests.Answering>();
        ((TransferOwnershipTests.Answering)(object)proxy).Answer = Respond;
        return proxy;
    }

    private object? Respond(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            // The database. Changing the status is a single step there, so it is a single step here.
            case nameof(IWalletRequestRepository.GetByIdAsync):
                return SlowlyAsync(() => _requests.Where(r => r.Id == (int)args[0]!).Select(Copy).FirstOrDefault());
            case nameof(IWalletRequestRepository.GetWalletRequestsByIds):
                return SlowlyAsync(() => _requests.Where(r => ((List<long>)args[0]!).Contains(r.Id)).Select(Copy).ToList());
            case nameof(IWalletRequestRepository.GetAllWalletsRequests):
            case nameof(IWalletRequestRepository.GetAllWalletRequestByAffiliateId):
                return Task.FromResult(_requests.Select(Copy).ToList());
            case nameof(IWalletRequestRepository.TryStartPayoutAsync):
                return Task.FromResult(Move((long)args[0]!, Pending, Paying));
            case nameof(IWalletRequestRepository.TryReturnToPendingAsync):
                return Task.FromResult(Move((long)args[0]!, Paying, Pending));
            case nameof(IWalletRequestRepository.MarkAsPaidAsync):
                _requests.Single(r => r.Id == (long)args[0]!).Status = Paid;
                return Task.CompletedTask;
            case nameof(IWalletRequestRepository.GetTotalBeingPaidAsync):
                return Task.FromResult(_requests.Where(r => r.AffiliateId == (int)args[0]! && r.Status == Paying).Sum(r => r.Amount));
            case nameof(IWalletRequestRepository.UpdateBulkWalletRequestsAsync):
                foreach (var row in (List<WalletsRequest>)args[0]!) _requests.Single(r => r.Id == row.Id).Status = row.Status;
                return Task.CompletedTask;
            case nameof(IWalletRequestRepository.ProcessAdministrativePaymentAsync):
                return CloseByHandAsync((List<WalletPaymentRequest>)args[0]!);
            case nameof(IWalletRepository.GetAvailableBalanceByAffiliateId):
                return Task.FromResult(_balances[(int)args[0]!]);
            case nameof(IWalletRepository.CreateWalletAsync):
                if (_isDatabaseDown) return Task.FromException<Wallet>(new InvalidOperationException("The database is down"));
                var debit = (Wallet)args[0]!;
                lock (_debits)
                {
                    // The unique index ux_wallet_unique.
                    if (_debits.Any(d => (d.AffiliateId, d.Concept, d.Detail) == (debit.AffiliateId, debit.Concept, debit.Detail)))
                        return Task.FromException<Wallet>(new InvalidOperationException("Duplicate key"));
                    _debits.Add(debit);
                }

                _balances[(int)debit.AffiliateId] -= debit.Debit ?? 0;
                return Task.FromResult(debit);

            // The other microservices.
            case "get_" + nameof(ITenantContext.TenantId):
                return 1L;
            case nameof(IConfigurationAdapter.GetBrandConfiguration):
                return Task.FromResult<BrandConfigurationDto?>(new BrandConfigurationDto { AdminUserName = "admin" });
            case nameof(IAccountServiceAdapter.GetUserInfo):
                return Task.FromResult<UserInfoResponse?>(new UserInfoResponse { Id = (int)args[0]!, UserName = "maria" });
            case nameof(IAccountServiceAdapter.GetAffiliateBtcByAffiliateId):
                return Addresses(method);

            // The providers.
            case nameof(ICoinPayAdapter.SendFunds):
                var funds = (SendFundRequest)args[0]!;
                return SendAsync([$"{funds.Address}:{funds.Amount}"], _ => _provider == Provider.Pays
                    ? new SendFundsResponse { StatusCode = 1 }
                    : new SendFundsResponse { StatusCode = 7, Message = "No funds" });
            case nameof(ICoinPaymentsAdapter.CreateMassWithdrawal):
                var withdrawals = ((IEnumerable<CoinPaymentMassWithdrawalRequest>)args[0]!).ToList();
                return SendAsync(withdrawals.Select(w => FormattableString.Invariant($"{w.Address}:{w.Amount}")), sent =>
                    new CoinPaymentWithdrawalResponse
                    {
                        Error = "ok",
                        Result = Enumerable.Range(1, sent).ToDictionary(i => $"wd{i}",
                            _ => new WithdrawalInfo { Error = _provider == Provider.Pays ? "ok" : "No funds" }),
                    });
        }

        return TransferOwnershipTests.Default(method.ReturnType);
    }

    private async Task<T?> SendAsync<T>(IEnumerable<string> orders, Func<int, T> answer) where T : class
    {
        var list = orders.ToList();
        lock (_sent) _sent.AddRange(list);
        if (_onSending is not null)
        {
            _arrivedMeanwhile = Task.Run(_onSending);
            await Task.Delay(100);
        }

        await Task.Delay(5);
        return _provider switch
        {
            Provider.DoesNotAnswer => null,
            Provider.Breaks => throw new HttpRequestException("The connection broke"),
            _ => answer(list.Count),
        };
    }

    private async Task<(bool, int, string?)> CloseByHandAsync(List<WalletPaymentRequest> requests)
    {
        await Task.Delay(5);
        if (_isStoredPaymentFailing) return (false, 0, "x");

        // The stored procedure is not in the repository. It is only trusted with pending requests.
        foreach (var request in requests.Where(r => Move(r.Id, Pending, Paid)))
            lock (_closedByHand) _closedByHand.Add(request.Id);
        return (true, requests.Count, null);
    }

    private bool Move(long id, short from, short to)
    {
        lock (_requests)
        {
            if (_requests.SingleOrDefault(r => r.Id == id && r.Status == from) is not { } request) return false;
            request.Status = to;
            return true;
        }
    }

    private static WalletsRequest Copy(WalletsRequest request)
        => Request(request.Id, request.AffiliateId, request.Amount, request.Status, request.BrandId!.Value, request.Type);

    /// <summary>Slow enough for the others to arrive between the question and the payment.</summary>
    private async Task<T> SlowlyAsync<T>(Func<T> read)
    {
        var value = read();
        await Task.Delay(_readingTime);
        return value;
    }

    private object Addresses(MethodInfo method)
    {
        var list = method.ReturnType.GenericTypeArguments[0];
        var items = (System.Collections.IList)Activator.CreateInstance(list)!;
        if (_address is not null)
        {
            var item = Activator.CreateInstance(list.GenericTypeArguments[0])!;
            item.GetType().GetProperty("Address")!.SetValue(item, _address);
            items.Add(item);
        }

        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(list).Invoke(null, [items])!;
    }

    private static IOptions<ApplicationConfiguration> Settings()
    {
        var settings = new ApplicationConfiguration();
        Fill(settings, "CoinPay", ("SecretKey", "x"));
        Fill(settings, "ConPayments", ("Key", "x"), ("Secret", "x"));
        return Options.Create(settings);

        static void Fill(object target, string section, params (string Name, string Value)[] values)
        {
            var property = target.GetType().GetProperty(section)!;
            var value = property.GetValue(target) ?? Activator.CreateInstance(property.PropertyType)!;
            foreach (var (name, text) in values) value.GetType().GetProperty(name)!.SetValue(value, text);
            property.SetValue(target, value);
        }
    }

    private static CoinPayAdapter CoinPayAdapter(Answer provider, string? token)
        => new(Client(provider), new Token(token), Settings(), NullLogger<CoinPayAdapter>.Instance);

    private static CoinPaymentsAdapter CoinPaymentsAdapter(Answer provider)
        => new(Client(provider), Settings(), NullLogger<CoinPaymentsAdapter>.Instance);

    private static HttpClient Client(HttpMessageHandler provider) => new(provider) { BaseAddress = new Uri("https://provider.example.com") };

    private sealed class Token(string? token) : ICoinPayTokenProvider
    {
        public Task<string?> GetTokenAsync(CancellationToken cancellationToken = default)
            => token == "breaks" ? Task.FromException<string?>(new TaskCanceledException()) : Task.FromResult(token);

        public void Invalidate()
        {
        }
    }

    private sealed class Answer : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _answer;

        public Answer(int status, string body)
            => _answer = () => new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        public Answer(Exception failure) => _answer = () => throw failure;

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_answer());
        }
    }
}
