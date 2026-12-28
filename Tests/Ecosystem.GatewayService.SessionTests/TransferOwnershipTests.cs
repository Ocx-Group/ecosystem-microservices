using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutoMapper;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.Wallet;
using Ecosystem.WalletService.Application.Handlers.Wallet;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.TransferBalanceRequest;
using Ecosystem.WalletService.Domain.Responses;
using Ecosystem.WalletService.Domain.Services;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>A balance only moves with the code mailed to its owner. Maria is the affiliate 9.</summary>
public sealed class TransferOwnershipTests
{
    private const string Code = "123456";
    private int _transfers;
    private string? _pendingCode = Code;
    private decimal _balance = 1000;

    [Fact]
    public async Task Owner_KeepsTransferring()
    {
        await TransferAsync(Request());
        Assert.Equal(1, _transfers);

        await TransferToNewAffiliateAsync(Request());
        Assert.Equal(2, _transfers);
    }

    [Theory]
    [InlineData("000000", Code)]
    [InlineData("", Code)]
    // An account without a pending code: an empty one must not be taken for it.
    [InlineData("", "")]
    [InlineData("", null)]
    public async Task WrongCode_MovesNothing(string sent, string? pending)
    {
        _pendingCode = pending;
        var request = Request();
        request.SecurityCode = sent;

        await TransferAsync(request);
        await TransferToNewAffiliateAsync(request);

        Assert.Equal(0, _transfers);
    }

    /// <summary>With a code of their own, someone could name another account as the one that pays.</summary>
    [Fact]
    public async Task CodeOfOneAccount_DoesNotSpendTheBalanceOfAnother()
    {
        var request = Request();
        request.FromAffiliateId = 10;

        await TransferAsync(request);
        await TransferToNewAffiliateAsync(request);

        Assert.Equal(0, _transfers);
    }

    /// <summary>A negative transfer would take the money from whoever receives it.</summary>
    [Theory]
    [InlineData(-50)]
    [InlineData(0)]
    [InlineData(null)]
    public async Task AmountThatIsNotPositive_MovesNothing(int? amount)
    {
        var request = Request();
        request.Amount = amount;

        await TransferAsync(request);

        Assert.Equal(0, _transfers);
    }

    [Fact]
    public async Task MoreThanTheBalance_MovesNothing()
    {
        // The transfer to a new affiliate is always of 10: the price of the membership.
        _balance = 9;

        await TransferAsync(Request());
        await TransferToNewAffiliateAsync(Request());

        Assert.Equal(0, _transfers);
    }

    private static TransferBalanceRequest Request() => new()
    {
        FromAffiliateId = 9, FromUserName = "maria", ToUserName = "pedro", Amount = 50, SecurityCode = Code,
    };

    private Task TransferAsync(TransferBalanceRequest request)
        => new TransferBalanceHandler(
                Fake<IWalletRepository>(), Fake<IAccountServiceAdapter>(), Fake<IBalanceValidationService>(),
                new InMemoryOperationLock(), Fake<ICacheService>(),
                Fake<ITenantContext>(), Fake<IMapper>(), Fake<IConfigurationAdapter>(),
                NullLogger<TransferBalanceHandler>.Instance)
            .Handle(new TransferBalanceCommand(Encrypt(request)), CancellationToken.None);

    private Task TransferToNewAffiliateAsync(TransferBalanceRequest request)
        => new TransferBalanceForNewAffiliateHandler(
                Fake<IWalletRepository>(), Fake<IAccountServiceAdapter>(), null!, Fake<IMediator>(),
                Fake<IBalanceValidationService>(), new InMemoryOperationLock(), Fake<ICacheService>(), Fake<ITenantContext>(), Fake<IMapper>(), Fake<IConfigurationAdapter>())
            .Handle(new TransferBalanceForNewAffiliateCommand(request), CancellationToken.None);

    private T Fake<T>() where T : class
    {
        var proxy = DispatchProxy.Create<T, Answering>();
        ((Answering)(object)proxy).Answer = Answer;
        return proxy;
    }

    private object? Answer(MethodInfo method, object?[] args) => method.Name switch
    {
        nameof(IAccountServiceAdapter.GetAffiliateByUserName) => Task.FromResult<UserInfoResponse?>(
            (string)args[0]! == "maria"
                ? new UserInfoResponse { Id = 9, UserName = "maria", Status = 1, VerificationCode = _pendingCode }
                : new UserInfoResponse { Id = 10, UserName = "pedro", Status = 1 }),
        nameof(IWalletRepository.CreateTransferBalance) => Task.FromResult(++_transfers > 0),
        nameof(IWalletRepository.IsActivePoolGreaterThanOrEqualTo25) => Task.FromResult(true),
        nameof(IBalanceValidationService.GetSpendableBalance) => Task.FromResult(_balance),
        _ => Default(method.ReturnType),
    };

    /// <summary>An empty answer of the expected type, with a balance of 1000 where there is one.</summary>
    internal static object? Default(Type type)
    {
        if (type == typeof(Task)) return Task.CompletedTask;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            return typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(type.GenericTypeArguments[0]).Invoke(null, [Default(type.GenericTypeArguments[0])]);
        if (type == typeof(void) || type == typeof(string) || type.IsInterface || type.IsArray) return null;

        var value = Activator.CreateInstance(type);
        type.GetProperty("AvailableBalance")?.SetValue(value, 1000m);
        return value;
    }

    /// <summary>As the webs send it. The key is read from the service so it is not copied into another file.</summary>
    private static string Encrypt(TransferBalanceRequest request)
    {
        var source = File.ReadAllText(Path.Combine(
            GatewayFixture.FindRepositoryRoot(), "Microservices", "WalletService", "Domain", "Extensions", "CommonExtensions.cs"));
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString(Regex.Match(source, "keyEncrypted = \"([0-9a-f]+)\"").Groups[1].Value);
        aes.IV = Convert.FromHexString(Regex.Match(source, " iv = \"([0-9a-f]+)\"").Groups[1].Value);
        return Convert.ToBase64String(aes.EncryptCbc(JsonSerializer.SerializeToUtf8Bytes(request), aes.IV));
    }

    public class Answering : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Answer { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Answer(method!, args ?? []);
    }
}
