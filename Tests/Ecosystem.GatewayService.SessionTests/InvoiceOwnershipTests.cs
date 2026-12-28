using System.Reflection;
using AutoMapper;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.WalletRequest;
using Ecosystem.WalletService.Application.Handlers.Invoice;
using Ecosystem.WalletService.Application.Handlers.WalletRequest;
using Ecosystem.WalletService.Application.Queries.Invoice;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Requests.WalletRequestRequest;
using Ecosystem.WalletService.Domain.Responses;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>An invoice names its buyer, and cancelling it returns the money. Maria is the affiliate 9.</summary>
public sealed class InvoiceOwnershipTests
{
    /// <summary>Pagadito purchases have a reference that nobody can guess; those of CoinPay are numbers.</summary>
    private const string PagaditoReference = "0b0f7a52-5f0e-4b7e-9c2e-0d2f6c1f8a11";

    private long _buyer = 9;
    private bool _isAffiliate = true;
    private bool _exists = true;
    private bool _hasDetails = true;
    private int _credits;

    [Fact]
    public async Task Buyer_DownloadsTheInvoice()
    {
        Assert.NotEmpty(await DownloadAsync());
        Assert.NotNull(await DownloadByReferenceAsync("4711"));
        Assert.NotNull(await DownloadByReferenceAsync(PagaditoReference));
    }

    [Fact]
    public async Task Administration_DownloadsEveryInvoice()
    {
        (_isAffiliate, _buyer) = (false, 10);

        Assert.NotEmpty(await DownloadAsync());
        Assert.NotNull(await DownloadByReferenceAsync("4711"));
    }

    [Fact]
    public async Task InvoiceOfSomeoneElse_LooksLikeItDoesNotExist()
    {
        _buyer = 10;

        Assert.Empty(await DownloadAsync());
        Assert.Null(await DownloadByReferenceAsync("4711"));
    }

    /// <summary>Whoever pays for someone else gets the invoice when they come back from Pagadito.</summary>
    [Fact]
    public async Task PurchaseForSomeoneElse_IsDownloadedWithItsReference()
    {
        _buyer = 10;

        Assert.NotNull(await DownloadByReferenceAsync(PagaditoReference));
    }

    [Fact]
    public async Task Buyer_CancelsTheInvoice()
    {
        await CancelAsync();

        Assert.Equal(1, _credits);
    }

    /// <summary>With or without a session: the money of an invoice only goes back to its buyer.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvoiceOfSomeoneElse_ReturnsNoMoney(bool isAffiliate)
    {
        (_isAffiliate, _buyer) = (isAffiliate, 10);

        Assert.Null(await CancelAsync());
        Assert.Equal(0, _credits);
    }

    [Fact]
    public async Task InvoiceThatIsAlreadyCancelled_ReturnsNoMoney()
    {
        _exists = false;

        Assert.Null(await CancelAsync());
        Assert.Equal(0, _credits);
    }

    /// <summary>An invoice that could not be cancelled is still there to ask for its money again.</summary>
    [Fact]
    public async Task InvoiceThatCouldNotBeCancelled_ReturnsNoMoney()
    {
        _hasDetails = false;

        Assert.Null(await CancelAsync());
        Assert.Equal(0, _credits);
    }

    private Task<byte[]> DownloadAsync()
        => new CreateInvoicePdfByIdHandler(
                Fake<IInvoiceRepository>(), Fake<IAccountServiceAdapter>(), Fake<IPdfService>(), Fake<ITenantContext>(),
                Fake<ISessionAccount>(), NullLogger<CreateInvoicePdfByIdHandler>.Instance)
            .Handle(new CreateInvoicePdfByIdQuery(5), CancellationToken.None);

    private async Task<object?> DownloadByReferenceAsync(string reference)
        => await new CreateInvoicePdfByReferenceHandler(
                Fake<IInvoiceRepository>(), Fake<IAccountServiceAdapter>(), Fake<IPdfService>(), Fake<ITenantContext>(),
                Fake<ISessionAccount>(), NullLogger<CreateInvoicePdfByReferenceHandler>.Instance)
            .Handle(new CreateInvoicePdfByReferenceQuery(reference), CancellationToken.None);

    private async Task<object?> CancelAsync()
        => await new CreateWalletRequestRevertHandler(
                Fake<IWalletRequestRepository>(), Fake<IInvoiceRepository>(), Fake<IInvoiceDetailRepository>(),
                Fake<IWalletRepository>(), Fake<IBalancePaymentStrategy>(), new InMemoryOperationLock(),
                Fake<IAccountServiceAdapter>(),
                Fake<IMapper>(), Fake<ITenantContext>(), Fake<IConfigurationAdapter>(),
                NullLogger<CreateWalletRequestRevertHandler>.Instance)
            .Handle(new CreateWalletRequestRevertCommand(
                new WalletRequestRevertTransaction { AffiliateId = 9, InvoiceId = 5 }), CancellationToken.None);

    private T Fake<T>() where T : class
    {
        var proxy = DispatchProxy.Create<T, TransferOwnershipTests.Answering>();
        ((TransferOwnershipTests.Answering)(object)proxy).Answer = Answer;
        return proxy;
    }

    private object? Answer(MethodInfo method, object?[] args) => method.Name switch
    {
        nameof(ISessionAccount.CanUse) => !_isAffiliate || (long)args[0]! == 9,
        nameof(IInvoiceRepository.GetInvoiceById) or nameof(IInvoiceRepository.GetInvoiceByReceiptNumber) =>
            Task.FromResult(_exists ? new Invoice { Id = 5, AffiliateId = (int)_buyer, TotalInvoice = 100 } : null),
        nameof(IAccountServiceAdapter.GetUserInfo) => Task.FromResult<UserInfoResponse?>(
            new UserInfoResponse { Id = (int)_buyer, UserName = "buyer" }),
        nameof(IPdfService.RegenerateInvoice) => Task.FromResult(new byte[] { 1 }),
        nameof(IInvoiceDetailRepository.GetInvoiceDetailByInvoiceIdAsync) =>
            Task.FromResult<List<InvoicesDetail>>(_hasDetails ? [new InvoicesDetail()] : []),
        nameof(IWalletRepository.CreditTransaction) => Task.FromResult(++_credits > 0),
        _ => TransferOwnershipTests.Default(method.ReturnType),
    };
}
