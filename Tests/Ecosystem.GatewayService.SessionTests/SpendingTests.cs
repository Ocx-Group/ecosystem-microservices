using System.Collections.Concurrent;
using System.Reflection;
using AutoMapper;
using Ecosystem.Domain.Core.BrandConfiguration;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.CoinPay;
using Ecosystem.WalletService.Application.Commands.CoinPayments;
using Ecosystem.WalletService.Application.Commands.Wallet;
using Ecosystem.WalletService.Application.Commands.WalletRequest;
using Ecosystem.WalletService.Application.Handlers.CoinPay;
using Ecosystem.WalletService.Application.Handlers.CoinPayments;
using Ecosystem.WalletService.Application.Handlers.Wallet;
using Ecosystem.WalletService.Application.Handlers.WalletRequest;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Application.Strategies;
using Ecosystem.WalletService.Domain.CustomModels;
using Ecosystem.WalletService.Domain.DTOs.ProductWalletDto;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Requests.CoinPayRequest;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Ecosystem.WalletService.Domain.Requests.WalletRequest;
using Ecosystem.WalletService.Domain.Requests.WalletRequestRequest;
using Ecosystem.WalletService.Domain.Responses;
using Ecosystem.WalletService.Domain.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using WalletRequestModel = Ecosystem.WalletService.Domain.Requests.WalletRequest.WalletRequest;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>Nobody spends more than they have. Maria, the affiliate 9, starts with 100.</summary>
public sealed class SpendingTests
{
    private readonly InMemoryOperationLock _lock = new();
    private readonly List<ProductWalletDto> _products = [Product(50, paymentGroup: 2, baseAmount: 100, salePrice: 100)];
    private readonly List<Wallet> _movements = [];
    private decimal _balance = 100;
    private decimal _requested;
    private int _channels;
    private CreateChannelRequest? _channel;
    private long _brand = 1;
    private int? _panelUser;
    private Action? _onRead;

    // ---- What an account can spend

    [Theory]
    [InlineData(0, 100)]
    [InlineData(30, 70)]
    // Negative requests were accepted for a while.
    [InlineData(-50, 100)]
    public async Task Balance_LeavesOutWhatIsAlreadyRequested(int requested, int spendable)
    {
        _requested = requested;

        Assert.Equal(spendable, await Balance().GetSpendableBalance(9, 1));
    }

    /// <summary>When a withdrawal is paid, the balance and what is requested go down together.</summary>
    [Fact]
    public async Task Balance_WhileAWithdrawalIsPaid_IsNotCountedTwice()
    {
        _requested = 100;
        _onRead = () => (_balance, _requested, _onRead) = (0, 0, null);

        Assert.True(await Balance().GetSpendableBalance(9, 1) <= 0);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    [InlineData(0, false)]
    [InlineData(-50, false)]
    public async Task Balance_IsNeverChargedWithANegativeAmount(int amount, bool isAccepted)
        => Assert.Equal(isAccepted, (await Balance().ValidateBalance(9, 1, amount)).IsSuccess);

    // ---- Withdrawals

    [Fact]
    public async Task Withdrawal_OfWhatThereIs_IsRegistered()
    {
        await WithdrawAsync(100);

        Assert.Equal(100, _requested);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    [InlineData(101)]
    public async Task Withdrawal_OfAnImpossibleAmount_IsRejected(int amount)
    {
        Assert.False((await WithdrawAsync(amount)).IsSuccess);
        Assert.Equal(0, _requested);
    }

    [Fact]
    public async Task Withdrawal_SameBalance_IsNotRequestedTwice()
    {
        await WithdrawAsync(100);

        Assert.False((await WithdrawAsync(100)).IsSuccess);
        Assert.Equal(100, _requested);
    }

    [Fact]
    public async Task Withdrawal_ManyAtOnce_DoNotRequestTheSameBalance()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => WithdrawAsync(100)));

        Assert.Equal(100, _requested);
    }

    // ---- Purchases with balance

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purchase_ManyAtOnce_DoNotSpendTheSameBalance(bool isMembership)
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => BuyAsync(isMembership, 1)));

        Assert.Equal(1, results.Count(isPaid => isPaid));
        Assert.Equal(0, _balance);
    }

    /// <summary>A negative quantity turns the charge into a payment to the buyer.</summary>
    [Theory]
    [InlineData(true, -5)]
    [InlineData(false, -5)]
    [InlineData(true, 0)]
    public async Task Purchase_WithAnImpossibleQuantity_IsRejected(bool isMembership, int quantity)
    {
        Assert.False(await BuyAsync(isMembership, quantity));
        Assert.Equal(100, _balance);
    }

    // ---- Purchases paid outside

    [Theory]
    [InlineData(100, 1, true)]
    [InlineData(200, 2, true)]
    // A few cents of rounding are not a reason to reject a purchase.
    [InlineData(99, 1, true)]
    [InlineData(1, 1, false)]
    [InlineData(100, 2, false)]
    public async Task ExternalPurchase_HasToPayItsProducts(int amount, int quantity, bool isAccepted)
    {
        await OpenPurchasesAsync(amount, quantity);

        Assert.Equal(isAccepted ? 2 : 0, _channels);
    }

    /// <summary>A price that is missing is not a price of zero.</summary>
    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    public async Task ExternalPurchase_OfAProductWithOnlyOnePrice_HasToPayIt(int baseAmount, int salePrice)
    {
        _products[0] = Product(50, 2, baseAmount, salePrice);

        await OpenPurchasesAsync(1, 1);
        Assert.Equal(0, _channels);

        await OpenPurchasesAsync(100, 1);
        Assert.Equal(2, _channels);
    }

    /// <summary>The webs charge 10 for a membership, whatever its product says.</summary>
    [Fact]
    public async Task ExternalPurchase_OfAMembership_CostsTen()
    {
        _products[0] = Product(50, 1, 50, 50);

        await OpenPurchasesAsync(10, 1);

        Assert.Equal(2, _channels);
    }

    /// <summary>What it names is a matrix and not a product. Its notice compares the amount with the fee.</summary>
    [Fact]
    public async Task ExternalPurchase_OfAMatrix_IsNotComparedWithTheProducts()
    {
        _products.Clear();

        await OpenCoinPaymentsAsync(25, 1,
            "https://wallet.example.com/api/v1/MatrixQualification/coinpayments_matrix_activation_confirmation");

        Assert.Equal(1, _channels);
    }

    /// <summary>The prices are in dollars. ecosystem-web names neither the currency nor the network.</summary>
    [Theory]
    [InlineData(19, 56, 2, 56)]
    [InlineData(19, 202, 1, 202)]
    [InlineData(0, 0, 1, 99)]
    [InlineData(0, 0, 2, 56)]
    public async Task CoinPayPurchase_IsAlwaysOpenedInUsdt(int currency, int network, long brand, int openedNetwork)
    {
        _brand = brand;

        Assert.NotNull(await OpenCoinPayAsync(100, 1, currency, network));

        Assert.Equal((19, openedNetwork), (_channel!.IdCurrency, _channel.IdNetwork));
    }

    /// <summary>Opening it in USDT instead would show the buyer an address that does not take what they are sending.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(-19)]
    public async Task CoinPayPurchase_InAnotherCurrency_IsNotOpened(int currency)
    {
        Assert.Null(await OpenCoinPayAsync(100, 1, currency, 1));

        Assert.Equal(0, _channels);
    }

    // ---- Administrative credit

    [Theory]
    [InlineData(7, 7)]
    [InlineData(null, 1)]
    public async Task AdministrativeCredit_RecordsWhoGaveIt(int? panelUser, int recorded)
    {
        _panelUser = panelUser;

        Assert.True(await new CreateCreditAdminHandler(
                Fake<IWalletRepository>(), Fake<ICreditRepository>(), Fake<IAccountServiceAdapter>(), Fake<ICacheService>(),
                Fake<IUnitOfWork>(), Fake<ITenantContext>(), Fake<ISessionAccount>(), Fake<IConfigurationAdapter>(),
                NullLogger<CreateCreditAdminHandler>.Instance)
            .Handle(new CreateCreditAdminCommand(new CreditTransactionAdminRequest { AffiliateId = 9, Amount = 50 }),
                CancellationToken.None));

        Assert.Equal((9, recorded), (Assert.Single(_movements).AffiliateId, _movements[0].UserId));
    }

    // ---- Helpers

    private BalanceValidationService Balance()
        => new(Fake<IWalletRepository>(), Fake<IWalletRequestRepository>(), NullLogger<BalanceValidationService>.Instance);

    private ProductValidationService Products()
        => new(Fake<IInventoryServiceAdapter>(), NullLogger<ProductValidationService>.Instance);

    private Task<ResultResponse<Ecosystem.WalletService.Domain.DTOs.WalletRequestDto.WalletRequestDto>> WithdrawAsync(decimal amount)
        => new CreateWalletRequestHandler(
                Fake<IWalletRequestRepository>(), Fake<IWalletRepository>(), Fake<IWalletPeriodRepository>(), Balance(),
                _lock, Fake<IAccountServiceAdapter>(), Fake<ICacheService>(), Fake<IMapper>(), Fake<ITenantContext>(),
                Fake<IConfigurationAdapter>(), NullLogger<CreateWalletRequestHandler>.Instance)
            .Handle(new CreateWalletRequestCommand(new WalletRequestRequest { AffiliateId = 9, Amount = amount }),
                CancellationToken.None);

    private Task<bool> BuyAsync(bool isMembership, int quantity)
    {
        var strategy = new BalancePaymentStrategy(
            Products(), new PaymentCalculator(), new InvoiceDetailFactory(),
            new DebitTransactionBuilder(Fake<IConfigurationAdapter>()), Balance(), _lock,
            Fake<IPaymentNotificationService>(), Fake<IWalletRepository>(), Fake<IAccountServiceAdapter>(),
            Fake<IMembershipBonusService>(), Fake<IPurchaseBonusService>(), Fake<IEventBus>());
        var request = new WalletRequestModel
        {
            AffiliateId = 9, AffiliateUserName = "maria", BrandId = 1,
            ProductsList = [new ProductsRequests { IdProduct = 50, Count = quantity }],
        };
        return isMembership ? strategy.ExecuteMembershipPayment(request) : strategy.ExecuteProductPayment(request);
    }

    /// <summary>The same purchase with both providers.</summary>
    private async Task OpenPurchasesAsync(int amount, int quantity)
    {
        await OpenCoinPayAsync(amount, quantity);
        await OpenCoinPaymentsAsync(amount, quantity, "https://wallet.example.com/api/v1/ConPayments/coinPaymentsIPN");
    }

    private Task<CreateChannelResponse?> OpenCoinPayAsync(int amount, int quantity, int currency = 0, int network = 0)
        => new CreateCoinPayChannelHandler(
                Fake<ICoinPayAdapter>(), Fake<ITransactionRepository>(), Products(), Fake<ITenantContext>(),
                NullLogger<CreateCoinPayChannelHandler>.Instance)
            .Handle(new CreateCoinPayChannelCommand
            {
                AffiliateId = 1009, Amount = amount, IdCurrency = currency, IdNetwork = network,
                Products = [new ProductRequest { ProductId = 50, Quantity = quantity }],
            }, CancellationToken.None);

    private Task OpenCoinPaymentsAsync(int amount, int quantity, string noticeAddress)
        => new CreateCoinPaymentHandler(
                Fake<ICoinPaymentsAdapter>(), Fake<ITransactionRepository>(), Products(), Fake<ITenantContext>(),
                Fake<IMapper>(), NullLogger<CreateCoinPaymentHandler>.Instance)
            .Handle(new CreateCoinPaymentCommand
            {
                Amount = amount, ItemNumber = "9", IpnUrl = noticeAddress,
                Products = [new ProductRequest { ProductId = 50, Quantity = quantity }],
            }, CancellationToken.None);

    private static ProductWalletDto Product(int id, int paymentGroup, decimal baseAmount, decimal salePrice)
        => new() { Id = id, PaymentGroup = paymentGroup, BaseAmount = baseAmount, SalePrice = salePrice, Name = "x" };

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
            case nameof(IWalletRepository.GetAvailableBalanceByAffiliateId):
                return ReadAsync(() => _balance);
            case nameof(IWalletRequestRepository.GetTotalWalletRequestAmountByAffiliateId):
                return ReadAsync(() => _requested);
            case nameof(IWalletRequestRepository.CreateWalletRequestAsync):
                _requested += ((WalletsRequest)args[0]!).Amount;
                return Task.FromResult((WalletsRequest?)args[0]);
            case nameof(IWalletRepository.DebitEcoPoolTransactionSp):
            case nameof(IWalletRepository.MembershipDebitTransaction):
                _balance -= ((DebitTransactionRequest)args[0]!).Debit;
                return Task.FromResult<InvoicesSpResponse?>(new InvoicesSpResponse());
            case nameof(IWalletRepository.CreateAsync):
                _movements.Add((Wallet)args[0]!);
                break;
            case nameof(IInventoryServiceAdapter.GetProductsByIdsAsync):
                return Task.FromResult<List<ProductWalletDto>?>(_products);
            case nameof(IConfigurationAdapter.GetBrandConfiguration):
                return Task.FromResult<BrandConfigurationDto?>(
                    new BrandConfigurationDto { AdminUserName = "admin", WithdrawalValidationType = "None" });
            case nameof(IAccountServiceAdapter.GetUserInfo):
                return Task.FromResult<UserInfoResponse?>(new UserInfoResponse { Id = 9, UserName = "maria" });
            case nameof(IAccountServiceAdapter.VerificationCode):
                return Task.FromResult(true);
            case nameof(IAccountServiceAdapter.GetAffiliateBtcByAffiliateId):
                return Answers(method, 1);
            case "get_" + nameof(ISessionAccount.PanelUserId):
                return _panelUser;
            case nameof(IMapper.Map) when method.ReturnType == typeof(ConPaymentRequest):
                var command = (CreateCoinPaymentCommand)args[0]!;
                return new ConPaymentRequest { Amount = command.Amount, ItemNumber = command.ItemNumber, Products = command.Products };
            case "get_" + nameof(ITenantContext.TenantId):
                return _brand;
            case nameof(ICoinPayAdapter.CreateChannel):
                _channels++;
                _channel = (CreateChannelRequest)args[0]!;
                return Task.FromResult<CreateChannelResponse?>(new CreateChannelResponse
                {
                    StatusCode = 1, Data = new ChannelData { Id = 1, IdExternalIdentification = 4711, Address = "0xabc" },
                });
            case nameof(ITransactionRepository.CreateTransaction):
            case nameof(ITransactionRepository.UpdateTransactionAsync):
                return Task.FromResult((Transaction?)args[0]);
            case nameof(ICoinPaymentsAdapter.CreatePayment):
                _channels++;
                break;
        }

        return TransferOwnershipTests.Default(method.ReturnType);
    }

    /// <summary>Slow enough for the others to arrive between the question and the charge.</summary>
    private async Task<decimal> ReadAsync(Func<decimal> read)
    {
        var value = read();
        _onRead?.Invoke();
        await Task.Delay(5);
        return value;
    }

    private static object Answers(MethodInfo method, int count)
    {
        var list = method.ReturnType.GenericTypeArguments[0];
        var items = (System.Collections.IList)Activator.CreateInstance(list)!;
        for (var i = 0; i < count; i++) items.Add(Activator.CreateInstance(list.GenericTypeArguments[0]));
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(list).Invoke(null, [items])!;
    }
}

/// <summary>The same rules as the one in the database, for a single process.</summary>
internal sealed class InMemoryOperationLock : IOperationLock
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new();

    public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken = default)
    {
        var turn = _turns.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        if (!await turn.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)) throw new TimeoutException();
        return new Turn(turn);
    }

    /// <summary>Like the connection it stands for, it can be released more than once.</summary>
    private sealed class Turn(SemaphoreSlim turn) : IAsyncDisposable
    {
        private int _isReleased;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _isReleased, 1) == 0) turn.Release();
            return ValueTask.CompletedTask;
        }
    }
}
