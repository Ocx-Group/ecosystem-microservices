using AutoMapper;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.Wallet;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Enums;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.WalletRequest;
using WalletRequestModel = Ecosystem.WalletService.Domain.Requests.WalletRequest.WalletRequest;
using Ecosystem.WalletService.Domain.Requests.WalletTransactionRequest;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.WalletService.Application.Extensions;
using Ecosystem.WalletService.Domain.Services;
using MediatR;

namespace Ecosystem.WalletService.Application.Handlers.Wallet;

public class TransferBalanceForNewAffiliateHandler : IRequestHandler<TransferBalanceForNewAffiliateCommand, bool>
{
    private readonly IWalletRepository _walletRepository;
    private readonly IAccountServiceAdapter _accountServiceAdapter;
    private readonly IMediator _mediator;
    private readonly IBalanceValidationService _balanceValidator;
    private readonly IOperationLock _operationLock;
    private readonly ICacheService _cacheService;
    private readonly ITenantContext _tenantContext;
    private readonly IMapper _mapper;
    private readonly IConfigurationAdapter _configurationAdapter;

    public TransferBalanceForNewAffiliateHandler(
        IWalletRepository walletRepository,
        IAccountServiceAdapter accountServiceAdapter,
        IBalancePaymentStrategy balancePaymentStrategy,
        IMediator mediator,
        IBalanceValidationService balanceValidator,
        IOperationLock operationLock,
        ICacheService cacheService,
        ITenantContext tenantContext,
        IMapper mapper,
        IConfigurationAdapter configurationAdapter)
    {
        _walletRepository = walletRepository;
        _accountServiceAdapter = accountServiceAdapter;
        _mediator = mediator;
        _balanceValidator = balanceValidator;
        _operationLock = operationLock;
        _cacheService = cacheService;
        _tenantContext = tenantContext;
        _mapper = mapper;
        _configurationAdapter = configurationAdapter;
    }

    public async Task<bool> Handle(TransferBalanceForNewAffiliateCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var brandId = _tenantContext.TenantId;
        var brandConfiguration = await _configurationAdapter.GetBrandConfiguration(
            brandId,
            cancellationToken);
        if (brandConfiguration is null)
            return false;

        var today = DateTime.Now;
        var amount = 10;

        var userInfo = await _accountServiceAdapter.GetAffiliateByUserName(request.ToUserName, brandId);
        var currentUser = await _accountServiceAdapter.GetAffiliateByUserName(request.FromUserName, brandId);

        if (userInfo is null)
            return false;

        if (currentUser is null)
            return false;

        if (!request.IsAuthorizedBy(currentUser))
            return false;

        await using var turn = await _operationLock.AcquireAsync(
            OperationLockKeys.Balance(request.FromAffiliateId, brandId), cancellationToken);

        if (amount > await _balanceValidator.GetSpendableBalance(request.FromAffiliateId, brandId))
            return false;

        if (userInfo.Status != 1)
            return false;

        if (userInfo.ActivationDate != null)
            return false;

        var adminUserName = brandConfiguration.AdminUserName;

        var debitTransaction = new WalletTransactionRequest
        {
            Debit = amount,
            Deferred = Constants.EmptyValue,
            Detail = null,
            AffiliateId = request.FromAffiliateId,
            AdminUserName = adminUserName,
            Status = true,
            UserId = Constants.AdminUserId,
            Credit = Constants.EmptyValue,
            Concept = $"{Constants.TransferForMembership} {request.ToUserName}",
            Support = null!,
            Date = today,
            Compression = false,
            AffiliateUserName = request.FromUserName,
            ConceptType = WalletConceptType.balance_transfer
        };

        var creditTransaction = new WalletTransactionRequest
        {
            Debit = Constants.EmptyValue,
            Deferred = Constants.EmptyValue,
            Detail = null,
            AffiliateId = userInfo.Id,
            AdminUserName = adminUserName,
            Status = true,
            UserId = Constants.AdminUserId,
            Credit = amount,
            Concept = $"{Constants.TransferToMembership} {request.FromUserName}",
            Support = null!,
            Date = today,
            Compression = false,
            AffiliateUserName = userInfo.UserName,
            ConceptType = WalletConceptType.balance_transfer
        };

        var debitWallet = _mapper.Map<Domain.Models.Wallet>(debitTransaction);
        var creditWallet = _mapper.Map<Domain.Models.Wallet>(creditTransaction);

        var success = await _walletRepository.CreateTransferBalance(debitWallet, creditWallet);

        if (!success)
            return false;

        await _cacheService.InvalidateBalanceAsync(debitTransaction.AffiliateId, creditTransaction.AffiliateId);

        var membershipRequest = new WalletRequestModel
        {
            AffiliateId = creditTransaction.AffiliateId,
            AffiliateUserName = creditTransaction.AffiliateUserName!,
            PurchaseFor = Constants.EmptyValue,
            Bank = Constants.WalletBalance,
            PaymentMethod = 0,
            SecretKey = null,
            ReceiptNumber = null,
            ProductsList = new List<ProductsRequests>
            {
                new() { IdProduct = 1, Count = 1 }
            }
        };

        // The membership is paid from the other account, which takes a turn of its own.
        await turn.DisposeAsync();
        return await _mediator.Send(new PayMembershipWithBalanceCommand(membershipRequest), cancellationToken);
    }
}
