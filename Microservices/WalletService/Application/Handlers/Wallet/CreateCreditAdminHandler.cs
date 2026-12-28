using Ecosystem.Domain.Core.Caching;
using Ecosystem.WalletService.Application.Extensions;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.Wallet;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Enums;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Handlers.Wallet;

public class CreateCreditAdminHandler : IRequestHandler<CreateCreditAdminCommand, bool>
{
    private readonly IWalletRepository _walletRepository;
    private readonly ICreditRepository _creditRepository;
    private readonly IAccountServiceAdapter _accountServiceAdapter;
    private readonly ICacheService _cacheService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ISessionAccount _sessionAccount;
    private readonly ILogger<CreateCreditAdminHandler> _logger;
    private readonly IConfigurationAdapter _configurationAdapter;

    public CreateCreditAdminHandler(
        IWalletRepository walletRepository,
        ICreditRepository creditRepository,
        IAccountServiceAdapter accountServiceAdapter,
        ICacheService cacheService,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ISessionAccount sessionAccount,
        IConfigurationAdapter configurationAdapter,
        ILogger<CreateCreditAdminHandler> logger)
    {
        _walletRepository = walletRepository;
        _creditRepository = creditRepository;
        _accountServiceAdapter = accountServiceAdapter;
        _cacheService = cacheService;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _sessionAccount = sessionAccount;
        _configurationAdapter = configurationAdapter;
        _logger = logger;
    }

    public async Task<bool> Handle(CreateCreditAdminCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var brandId = _tenantContext.TenantId;
        var brandConfiguration = await _configurationAdapter.GetBrandConfiguration(
            brandId,
            cancellationToken);
        if (brandConfiguration is null)
            return false;

        if (request.Amount == 0)
            return false;

        var user = await _accountServiceAdapter.GetUserInfo(request.AffiliateId, brandId);

        if (user is null)
            return false;

        var today = DateTime.Now;

        var adminUserName = brandConfiguration.AdminUserName;

        var wallet = new Domain.Models.Wallet
        {
            AffiliateId = user.Id,
            // Whoever gave it, so a credit nobody recognises can be traced.
            UserId = _sessionAccount.PanelUserId ?? Constants.AdminUserId,
            Credit = (decimal)request.Amount,
            Debit = 0,
            Deferred = 0,
            Status = true,
            Concept = "Crédito administrativo",
            Date = today,
            Compression = false,
            AffiliateUserName = user.UserName,
            AdminUserName = adminUserName,
            ConceptType = WalletConceptType.balance_transfer.ToString(),
            BrandId = brandId,
        };

        var credit = new Credit
        {
            AffiliateId = user.Id,
            Concept = "Crédito administrativo",
            Credit1 = wallet.Credit,
            Debit = 0,
            Paid = 1,
            Request = 1,
            RequestDenied = 0,
            Iva = 0,
            Islr = 0
        };

        try
        {
            await _unitOfWork.BeginTransactionAsync();

            await _walletRepository.CreateAsync(wallet);
            await _creditRepository.CreateCredit(credit);

            await _unitOfWork.CommitAsync();
            await _cacheService.InvalidateBalanceAsync(user.Id);

            _logger.LogInformation(
                "Administrative credit of {Amount} for affiliate {AffiliateId} of brand {BrandId}, given by panel user {PanelUserId}",
                wallet.Credit, user.Id, brandId, _sessionAccount.PanelUserId);

            return true;
        }
        catch
        {
            await _unitOfWork.RollbackAsync();
            throw;
        }
    }
}
