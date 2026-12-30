using System.Reflection;
using System.Text.Json;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.CoinPay;
using Ecosystem.WalletService.Application.Commands.CoinPayments;
using Ecosystem.WalletService.Application.Commands.MatrixQualification;
using Ecosystem.WalletService.Application.Commands.Pagadito;
using Ecosystem.WalletService.Application.Handlers.CoinPay;
using Ecosystem.WalletService.Application.Handlers.CoinPayments;
using Ecosystem.WalletService.Application.Handlers.MatrixQualification;
using Ecosystem.WalletService.Application.Handlers.Pagadito;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Domain.Configuration;
using Ecosystem.WalletService.Domain.DTOs.ProductWalletDto;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Requests.CoinPayRequest;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Ecosystem.WalletService.Domain.Responses;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using NoticeCurrency = Ecosystem.WalletService.Domain.Requests.CoinPayRequest.Currency;
using WalletRequestModel = Ecosystem.WalletService.Domain.Requests.WalletRequest.WalletRequest;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// The payment notices arrive without a session, so anybody can write one. Maria, the affiliate 9, has a
/// purchase of 100 waiting to be paid.
/// </summary>
public sealed class PaymentNoticeTests
{
    private readonly ApplicationConfiguration _settings = new()
    {
        CoinPay = new CoinPay(),
        ConPayments = new ConPayments { IpnSecret = "test-secret", MerchantId = "test-merchant" },
    };

    private readonly Transaction _purchase = new()
    {
        Id = 1, IdTransaction = "CPL1", AffiliateId = 9, BrandId = 1, Amount = 100, Reference = "4711", Address = "0xabc",
        Products = """[{"ProductId":50,"Quantity":1}]""", PaymentMethod = "CoinPay",
    };

    private readonly List<WalletRequestModel> _credited = [];
    private bool _isCreditedInTheDatabase;
    private bool _isSigned;
    private int _questionsToTheProvider;
    private int _activations;
    private int _cancellations;
    private string? _coinPayAnswer = CoinPayAnswer(status: 2, amount: 100);
    private GetTransactionInfoResponse _coinPaymentsAnswer = CoinPaymentsAnswer(100);

    // ---- CoinPay

    [Fact]
    public async Task CoinPay_PaidPurchase_IsCredited()
    {
        Assert.True(await CoinPayNoticeAsync());

        Assert.Equal(9, Assert.Single(_credited).AffiliateId);
        Assert.True(_purchase.Acredited);
    }

    [Fact]
    public async Task CoinPay_NoticeItDoesNotConfirm_CreditsNothingAndAsksForAnotherNotice()
    {
        _coinPayAnswer = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => CoinPayNoticeAsync());
        Assert.Empty(_credited);
    }

    /// <summary>A real payment of someone else does not pay this purchase.</summary>
    [Fact]
    public async Task CoinPay_PaymentOfAnotherPurchase_CreditsNothing()
    {
        _coinPayAnswer = CoinPayAnswer(status: 2, amount: 100, address: "0xdef");

        await Assert.ThrowsAsync<InvalidOperationException>(() => CoinPayNoticeAsync());
        Assert.Empty(_credited);
    }

    [Fact]
    public async Task CoinPay_NoticeThatSaysPaidBeforeCoinPayDoes_CreditsNothing()
    {
        _coinPayAnswer = CoinPayAnswer(status: 1, amount: 100);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CoinPayNoticeAsync());
        Assert.Empty(_credited);
    }

    [Fact]
    public async Task CoinPay_AmountOfTheNotice_IsNotBelieved()
    {
        _coinPayAnswer = CoinPayAnswer(status: 2, amount: 1);

        Assert.False(await CoinPayNoticeAsync(amount: 100));
        Assert.Empty(_credited);
    }

    [Fact]
    public async Task CoinPay_NoticeThatCancels_DoesNotCancelAPaidPurchase()
    {
        Assert.True(await CoinPayNoticeAsync(status: 5));

        Assert.Single(_credited);
    }

    /// <summary>The buyer's page writes the amount: a purchase of 1 does not pay for a product of 100.</summary>
    [Fact]
    public async Task CoinPay_PurchaseThatDoesNotPayItsProducts_CreditsNothing()
    {
        _purchase.Amount = 1;

        Assert.False(await CoinPayNoticeAsync());
        Assert.Empty(_credited);
    }

    [Fact]
    public async Task CoinPay_SameNoticeTwiceAtOnce_IsCreditedOnce()
    {
        // The other notice was credited after this one had read the purchase.
        _isCreditedInTheDatabase = true;

        Assert.False(await CoinPayNoticeAsync());
        Assert.Empty(_credited);
    }

    /// <summary>The way back if their API fails: a setting, without publishing anything.</summary>
    [Fact]
    public async Task CoinPay_WithoutConfirmation_CreditsWithTheNotice()
    {
        _settings.CoinPay!.ConfirmWithProvider = false;
        _coinPayAnswer = null;

        Assert.True(await CoinPayNoticeAsync());
        Assert.Single(_credited);
    }

    /// <summary>The purchase is in dollars: 100 of any other currency are not 100 dollars.</summary>
    [Theory]
    [InlineData("""{"id":5,"name":"Dogecoin","code":"DOGE"}""")]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"id":40,"name":"Tether MXN","code":"MXNT"}""")]
    [InlineData("""{"code":"BTC"}""")]
    [InlineData("\"DOGE\"")]
    [InlineData("5")]
    [InlineData("99999999999999")]
    public async Task CoinPay_PaymentInAnotherCurrency_CreditsNothing(string currency)
    {
        _coinPayAnswer = CoinPayAnswerIn(currency);

        Assert.False(await CoinPayNoticeAsync());
        Assert.Empty(_credited);
        Assert.False(_purchase.Acredited);
    }

    /// <summary>A payment is opened in USDT, so an answer that does not name the currency is not a reason to reject it.</summary>
    [Theory]
    [InlineData("""{"id":19}""")]
    [InlineData("""{"id":"19","name":"Tether","code":"USDT"}""")]
    [InlineData("""{"id":40,"name":"Tether","code":"usdt.bep20"}""")]
    [InlineData("""{"Id":0,"Name":"USDT BEP20"}""")]
    [InlineData("\"USDT\"")]
    [InlineData("19")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("\"\"")]
    public async Task CoinPay_PaymentInUsdt_IsCredited(string currency)
    {
        _coinPayAnswer = CoinPayAnswerIn(currency);

        Assert.True(await CoinPayNoticeAsync());
        Assert.Single(_credited);
    }

    [Theory]
    [InlineData(5, "DOGE", false)]
    [InlineData(19, "USDT", true)]
    public async Task CoinPay_WithoutConfirmation_LooksAtTheCurrencyOfTheNotice(int id, string code, bool isCredited)
    {
        _settings.CoinPay!.ConfirmWithProvider = false;

        Assert.Equal(isCredited, await CoinPayNoticeAsync(currency: new NoticeCurrency { Id = id, Code = code }));
        Assert.Equal(isCredited ? 1 : 0, _credited.Count);
    }

    [Fact]
    public void CoinPay_IsAskedUnlessSomeoneTurnsItOff() => Assert.True(new CoinPay().ConfirmWithProvider);

    [Theory]
    [InlineData("""{"statusCode":1,"data":{"amount":100.5,"address":"0xABC","transactionStatus":{"id":2}}}""")]
    [InlineData("""{"Amount":"100.5","Address":"0xabc","TransactionStatus":{"Id":"2"}}""")]
    [InlineData("""{"amount":100.5,"userChannel":{"idExternalIdentification":4711},"transactionStatus":{"id":2}}""")]
    public void CoinPay_Answer_IsReadInAnyOfItsShapes(string content)
    {
        var payment = CoinPayPayment.Parse(content);

        Assert.NotNull(payment);
        Assert.Equal((2, 100.5m), (payment.StatusId, payment.Amount));
        Assert.True(payment.Mentions("4711", "0xabc"));
        Assert.False(payment.Mentions("4712", "0xdef"));
        Assert.False(payment.Mentions(null, ""));
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData("""{"statusCode":404,"message":"not found","data":null}""")]
    [InlineData("""{"data":{"address":"0xabc","transactionStatus":{"id":2}}}""")]
    public void CoinPay_AnswerThatIsNotUnderstood_ConfirmsNothing(string content)
        => Assert.Null(CoinPayPayment.Parse(content));

    // ---- CoinPayments

    [Fact]
    public async Task CoinPayments_SignedNotice_IsCreditedWithoutAsking()
    {
        _isSigned = true;

        Assert.True(await CoinPaymentsNoticeAsync(received: "100.75"));

        Assert.Single(_credited);
        Assert.Equal(100.75m, _purchase.AmountReceived);
        Assert.Equal(0, _questionsToTheProvider);
    }

    /// <summary>A secret that does not match must not stop the real payments.</summary>
    [Fact]
    public async Task CoinPayments_WrongSignatureOfARealPayment_IsCredited()
    {
        Assert.True(await CoinPaymentsNoticeAsync());

        Assert.Single(_credited);
        Assert.Equal(1, _questionsToTheProvider);
    }

    [Theory]
    [InlineData("ok", 0)]
    [InlineData("That transaction does not exist!", 100)]
    public async Task CoinPayments_InventedNotice_CreditsNothing(string error, int status)
    {
        _coinPaymentsAnswer = CoinPaymentsAnswer(status, error);

        await CoinPaymentsNoticeAsync();

        Assert.Empty(_credited);
        Assert.False(_purchase.Acredited);
    }

    [Fact]
    public async Task CoinPayments_InventedCancellation_CancelsNothing()
    {
        (_purchase.Acredited, _purchase.Status) = (true, 1);

        await CoinPaymentsNoticeAsync(status: -1);

        Assert.Equal(0, _cancellations);
        Assert.True(_purchase.Acredited);
    }

    [Fact]
    public async Task CoinPayments_OnlySignedNotices_WhenTheSettingSaysSo()
    {
        _settings.ConPayments!.RequireIpnSignature = true;

        Assert.False(await CoinPaymentsNoticeAsync());

        Assert.Empty(_credited);
        Assert.Equal(0, _questionsToTheProvider);
    }

    /// <summary>The signature proves nothing when it is from another merchant.</summary>
    [Fact]
    public async Task CoinPayments_SignedNoticeOfAnotherMerchant_IsAskedToTheProvider()
    {
        _isSigned = true;
        _coinPaymentsAnswer = CoinPaymentsAnswer(0);

        await CoinPaymentsNoticeAsync(merchant: "another");

        Assert.Empty(_credited);
        Assert.Equal(1, _questionsToTheProvider);
    }

    [Fact]
    public async Task CoinPayments_Purchase_IsForWhoOpenedItAndNotForWhoTheNoticeNames()
    {
        _isSigned = true;

        await CoinPaymentsNoticeAsync(affiliate: "10");

        Assert.Equal((9, "maria"), (Assert.Single(_credited).AffiliateId, _credited[0].AffiliateUserName));
    }

    [Fact]
    public async Task CoinPayments_PurchaseThatDoesNotPayItsProducts_CreditsNothing()
    {
        (_isSigned, _purchase.Amount) = (true, 1.01m);

        Assert.False(await CoinPaymentsNoticeAsync());
        Assert.Empty(_credited);
    }

    [Fact]
    public async Task CoinPayments_SameNoticeTwiceAtOnce_IsCreditedOnce()
    {
        (_isSigned, _isCreditedInTheDatabase) = (true, true);

        await CoinPaymentsNoticeAsync();

        Assert.Empty(_credited);
        Assert.True(_purchase.Acredited);
    }

    // ---- Matrix activation, paid with CoinPayments

    [Theory]
    [InlineData(100, 100, false, 1)]
    // Not paid, paid with less than the fee, and already activated by the same notice.
    [InlineData(0, 100, false, 0)]
    [InlineData(100, 1, false, 0)]
    [InlineData(100, 100, true, 0)]
    public async Task Matrix_IsActivatedOnceAndOnlyWhenItIsPaid(int status, int amount, bool isCredited, int activations)
    {
        (_purchase.Amount, _isCreditedInTheDatabase) = (amount, isCredited);
        _coinPaymentsAnswer = CoinPaymentsAnswer(status);

        await new CoinPaymentsMatrixActivationHandler(
                Fake<ITransactionRepository>(), Fake<IMatrixQualificationRepository>(), Fake<IWalletRepository>(),
                Fake<IWalletRequestRepository>(), Fake<IAccountServiceAdapter>(), Fake<IConfigurationAdapter>(),
                Fake<IMatrixEarningsRepository>(), Verifier(), NullLogger<CoinPaymentsMatrixActivationHandler>.Instance)
            .Handle(new CoinPaymentsMatrixActivationCommand(Notice(), Headers, "body"), CancellationToken.None);

        Assert.Equal(activations, _activations);
    }

    // ---- Pagadito

    /// <summary>Nothing proves that these notices come from Pagadito, and they cannot touch other purchases.</summary>
    [Theory]
    [InlineData("pagadito", "COMPLETED")]
    [InlineData("CoinPay", "COMPLETED")]
    [InlineData("CoinPay", "EXPIRED")]
    public async Task Pagadito_InventedNotice_ChangesNothing(string paymentMethod, string status)
    {
        _purchase.PaymentMethod = paymentMethod;

        Assert.False(await PagaditoNoticeAsync(status));
        Assert.Equal((false, 0), (_purchase.Acredited, _purchase.Status));
    }

    [Fact]
    public async Task Pagadito_ExpiredPurchase_IsStillClosed()
    {
        _purchase.PaymentMethod = "pagadito";

        Assert.True(await PagaditoNoticeAsync("EXPIRED"));
        Assert.Equal(-1, _purchase.Status);
    }

    // ---- Helpers

    private static Dictionary<string, string> Headers => new() { ["Hmac"] = "signature" };

    private Task<bool> CoinPayNoticeAsync(int status = 2, decimal amount = 100, NoticeCurrency? currency = null)
        => new ProcessCoinPayWebhookHandler(
                Fake<ICoinPayAdapter>(), Fake<ITransactionRepository>(), Fake<IInvoiceRepository>(),
                Fake<IAccountServiceAdapter>(), Products(), Fake<IExternalPaymentStrategy>(), Fake<ICacheService>(),
                Fake<IUnitOfWork>(), Options.Create(_settings), NullLogger<ProcessCoinPayWebhookHandler>.Instance)
            .Handle(new ProcessCoinPayWebhookCommand(new WebhookNotificationRequest
            {
                IdTransaction = 77, Amount = amount, Address = "0xabc", Currency = currency,
                UserChannel = new() { IdExternalIdentification = "4711" }, TransactionStatus = new() { Id = status },
            }), CancellationToken.None);

    private Task<bool> CoinPaymentsNoticeAsync(
        int status = 100, string received = "100", string merchant = "test-merchant", string affiliate = "9")
        => new ProcessCoinPaymentsIpnHandler(
                Verifier(), Fake<ITransactionRepository>(), Fake<IInvoiceRepository>(), Fake<IAccountServiceAdapter>(),
                Products(), Fake<IExternalPaymentStrategy>(), Fake<ICacheService>(), Fake<IEventBus>(),
                Fake<IUnitOfWork>(), NullLogger<ProcessCoinPaymentsIpnHandler>.Instance)
            .Handle(new ProcessCoinPaymentsIpnCommand(Notice(status, received, merchant, affiliate), Headers, "body"),
                CancellationToken.None);

    private Task<bool> PagaditoNoticeAsync(string status)
        => new ProcessPagaditoWebhookHandler(
                Fake<ITransactionRepository>(), Fake<ITenantContext>(), NullLogger<ProcessPagaditoWebhookHandler>.Instance)
            .Handle(new ProcessPagaditoWebhookCommand([], JsonSerializer.Serialize(new
            {
                resource = new { ern = "CPL1", status, amount = new { total = "100" }, reference = "x" },
            })), CancellationToken.None);

    private static IpnRequest Notice(
        int status = 100, string received = "100", string merchant = "test-merchant", string affiliate = "9") => new()
    {
        ipn_mode = "hmac", ipn_type = "api", merchant = merchant, txn_id = "CPL1", currency1 = "USDT.BEP20",
        status = status, received_amount = received, item_number = affiliate, item_name = "pedro",
    };

    private static string CoinPayAnswer(int status, decimal amount, string address = "0xabc")
        => JsonSerializer.Serialize(new { statusCode = 1, data = new { amount, address, transactionStatus = new { id = status } } });

    private static string CoinPayAnswerIn(string currency)
        => """{"data":{"amount":100,"address":"0xabc","transactionStatus":{"id":2},"currency":""" + currency + "}}";

    private static GetTransactionInfoResponse CoinPaymentsAnswer(int status, string error = "ok")
        => new() { Error = error, Result = new TransactionResult { Status = status, Receivedf = "100.00" } };

    private CoinPaymentsNoticeVerifier Verifier()
        => new(Fake<ICoinPaymentsAdapter>(), Options.Create(_settings), NullLogger<CoinPaymentsNoticeVerifier>.Instance);

    private ProductValidationService Products()
        => new(Fake<IInventoryServiceAdapter>(), NullLogger<ProductValidationService>.Instance);

    private T Fake<T>() where T : class
    {
        var proxy = DispatchProxy.Create<T, TransferOwnershipTests.Answering>();
        ((TransferOwnershipTests.Answering)(object)proxy).Answer = Answer;
        return proxy;
    }

    private object? Answer(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(ITransactionRepository.GetTransactionByReference):
            case nameof(ITransactionRepository.GetTransactionByTxnId):
            case nameof(ITransactionRepository.GetTransactionByIdTransaction):
                return Task.FromResult<Transaction?>(_purchase);
            case nameof(ITransactionRepository.TryMarkAsCredited):
                return Task.FromResult(!_isCreditedInTheDatabase);
            case nameof(ICoinPayAdapter.GetPayment):
                return Task.FromResult(_coinPayAnswer is null ? null : CoinPayPayment.Parse(_coinPayAnswer));
            case nameof(ICoinPaymentsAdapter.VerifyIpnSignature):
                return _isSigned;
            case nameof(ICoinPaymentsAdapter.GetTransactionInfo):
                _questionsToTheProvider++;
                return Task.FromResult<GetTransactionInfoResponse?>(_coinPaymentsAnswer);
            case nameof(IInventoryServiceAdapter.GetProductsByIdsAsync):
                return Task.FromResult<List<ProductWalletDto>?>(
                    [new ProductWalletDto { Id = 50, PaymentGroup = 2, BaseAmount = 100, SalePrice = 100 }]);
            case nameof(IAccountServiceAdapter.GetUserInfo):
                return Task.FromResult<UserInfoResponse?>(new UserInfoResponse { Id = 9, UserName = "maria" });
            case nameof(IExternalPaymentStrategy.ExecuteProductPayment):
                _credited.Add((WalletRequestModel)args[0]!);
                return Task.FromResult(true);
            case nameof(IConfigurationAdapter.GetMatrixConfiguration):
                return Task.FromResult<MatrixConfiguration?>(new MatrixConfiguration { FeeAmount = 100 });
            case nameof(IMatrixQualificationRepository.GetByUserAndMatrixTypeAsync):
                return Task.FromResult<MatrixQualification?>(null);
            case nameof(IMatrixQualificationRepository.CreateAsync):
                _activations++;
                break;
            case nameof(IInvoiceRepository.RevertCoinPaymentTransactions):
                _cancellations++;
                break;
        }

        return TransferOwnershipTests.Default(method.ReturnType);
    }
}
