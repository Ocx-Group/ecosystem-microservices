using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.Events;
using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.CoinPayments;
using Ecosystem.WalletService.Application.Extensions;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.CustomModels;
using Ecosystem.WalletService.Domain.Enums;
using Ecosystem.WalletService.Domain.Extensions;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Models;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Ecosystem.WalletService.Domain.Services;
using MediatR;
using Microsoft.Extensions.Logging;
using ProductsRequests = Ecosystem.WalletService.Domain.Requests.WalletRequest.ProductsRequests;
using WalletRequestModel = Ecosystem.WalletService.Domain.Requests.WalletRequest.WalletRequest;

namespace Ecosystem.WalletService.Application.Handlers.CoinPayments;

public class ProcessCoinPaymentsIpnHandler : IRequestHandler<ProcessCoinPaymentsIpnCommand, bool>
{
    private readonly ICoinPaymentsNoticeVerifier _verifier;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IAccountServiceAdapter _accountAdapter;
    private readonly IProductValidationService _productValidator;
    private readonly IExternalPaymentStrategy _paymentStrategy;
    private readonly ICacheService _cacheService;
    private readonly IEventBus _eventBus;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<ProcessCoinPaymentsIpnHandler> _logger;

    public ProcessCoinPaymentsIpnHandler(
        ICoinPaymentsNoticeVerifier verifier,
        ITransactionRepository transactionRepository,
        IInvoiceRepository invoiceRepository,
        IAccountServiceAdapter accountAdapter,
        IProductValidationService productValidator,
        IExternalPaymentStrategy paymentStrategy,
        ICacheService cacheService,
        IEventBus eventBus,
        IUnitOfWork unitOfWork,
        ILogger<ProcessCoinPaymentsIpnHandler> logger)
    {
        _verifier = verifier;
        _transactionRepository = transactionRepository;
        _invoiceRepository = invoiceRepository;
        _accountAdapter = accountAdapter;
        _productValidator = productValidator;
        _paymentStrategy = paymentStrategy;
        _cacheService = cacheService;
        _eventBus = eventBus;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task<bool> Handle(ProcessCoinPaymentsIpnCommand command, CancellationToken cancellationToken)
    {
        var ipn = command.Request;

        var transaction = string.IsNullOrEmpty(ipn.txn_id)
            ? null
            : await _transactionRepository.GetTransactionByTxnId(ipn.txn_id);
        if (transaction is null)
        {
            _logger.LogWarning("No transaction found for CoinPayments txn {TxnId}", ipn.txn_id);
            return false;
        }

        // Idempotency: a completed transaction is never touched again, no matter how many times
        // the provider redelivers the notification.
        if (transaction.Status == Constants.CompletedStatusCode)
        {
            _logger.LogInformation("CoinPayments txn {TxnId} was already completed", ipn.txn_id);
            return false;
        }

        var notice = await _verifier.VerifyAsync(ipn, command.Headers, command.RawBody);
        if (notice is null)
        {
            _logger.LogWarning("Rejected CoinPayments IPN for txn {TxnId}", ipn.txn_id);
            return false;
        }

        // The IPN is anonymous, so the brand comes from the stored transaction rather than from
        // the (unresolved) tenant context.
        var brandId = transaction.BrandId;

        transaction.Status = notice.Status;
        transaction.AmountReceived = notice.AmountReceived;
        transaction.UpdatedAt = DateTime.UtcNow;

        if (notice.Status == Constants.ExpiredStatusCode)
        {
            await HandleCancelled(transaction, brandId);
            return false;
        }

        await _unitOfWork.BeginTransactionAsync();

        try
        {
            var credited = false;

            if (!transaction.Acredited)
                credited = await CreditPurchase(transaction, brandId);

            await _transactionRepository.UpdateTransactionAsync(transaction);
            await _unitOfWork.CommitAsync();

            if (credited)
                await _cacheService.InvalidateBalanceAsync(transaction.AffiliateId);

            _logger.LogInformation(
                "CoinPayments IPN processed for txn {TxnId} with status {Status}", ipn.txn_id, notice.Status);

            return true;
        }
        catch (Exception ex)
        {
            await _unitOfWork.RollbackAsync();
            _logger.LogError(ex, "Failed to process the CoinPayments IPN for txn {TxnId}", ipn.txn_id);
            return false;
        }
    }

    /// <summary>
    /// Undoes a purchase the buyer never completed: the invoice is rolled back through the stored
    /// procedure and, for memberships, the affiliate's activation is reverted.
    /// </summary>
    private async Task HandleCancelled(Transaction transaction, long brandId)
    {
        transaction.Acredited = false;
        await _transactionRepository.UpdateTransactionAsync(transaction);

        var invoice = await _invoiceRepository.GetInvoiceByReceiptNumber(transaction.IdTransaction, brandId);
        if (invoice is null)
        {
            _logger.LogInformation(
                "CoinPayments txn {TxnId} was cancelled before an invoice existed", transaction.IdTransaction);
            return;
        }

        var products = ReadProducts(transaction);

        if (products.Any(p => p.ProductId == CoinPaymentsConstants.MembershipProductId))
            await _eventBus.Publish(new RevertActivationDateEvent(invoice.AffiliateId, brandId));

        await _invoiceRepository.RevertCoinPaymentTransactions(
            [new InvoiceNumber { InvoiceNumberValue = invoice.Id }]);

        _logger.LogInformation("Reverted CoinPayments txn {TxnId}", transaction.IdTransaction);
    }

    /// <summary>Credits the purchase once funds arrived. Returns whether the wallet was touched.</summary>
    private async Task<bool> CreditPurchase(Transaction transaction, long brandId)
    {
        // Funds received (1) and complete (100) both credit, matching the old service: the
        // provider considers the payment good from the first confirmation onwards.
        if (transaction.Status is not (CoinPaymentsConstants.FundsReceivedStatusCode or Constants.CompletedStatusCode))
            return false;

        if (!await _transactionRepository.TryMarkAsCredited(transaction.Id))
        {
            // Another copy of this notice got here first. The row is saved again below.
            transaction.Acredited = true;
            return false;
        }

        if (await _invoiceRepository.InvoiceExistsByReceiptNumber(transaction.IdTransaction, brandId))
        {
            _logger.LogInformation(
                "Invoice already exists for CoinPayments txn {TxnId}", transaction.IdTransaction);
            return false;
        }

        var products = ReadProducts(transaction);
        if (products.Count == 0)
        {
            _logger.LogWarning("CoinPayments txn {TxnId} carries no products", transaction.IdTransaction);
            return false;
        }

        // Whoever opened the purchase, not whoever the notice names.
        var userInfo = await _accountAdapter.GetUserInfo(transaction.AffiliateId, brandId);
        if (userInfo?.UserName is null)
            throw new InvalidOperationException($"No account found for affiliate {transaction.AffiliateId}.");

        var walletRequest = new WalletRequestModel
        {
            AffiliateId = transaction.AffiliateId,
            AffiliateUserName = userInfo.UserName,
            PurchaseFor = Constants.EmptyValue,
            Bank = Constants.CoinPayments,
            PaymentMethod = CoinPaymentsConstants.PaymentMethodId,
            ReceiptNumber = transaction.IdTransaction,
            BrandId = brandId,
            ProductsList = products
                .Select(p => new ProductsRequests { IdProduct = p.ProductId, Count = p.Quantity })
                .ToList()
        };

        var productType = await ResolveProductType(walletRequest, transaction, brandId);
        if (productType is null)
        {
            // Usually the inventory service being unreachable. Throwing rolls the whole IPN back
            // so a retry can credit, instead of leaving the row flagged without an invoice.
            throw new InvalidOperationException(
                $"Could not resolve the product type for CoinPayments transaction {transaction.IdTransaction}.");
        }

        // ExecuteMembershipPayment already credits the referral bonus to the parent through
        // IMembershipBonusService, so the old GrantWelcomeBonus is deliberately not ported —
        // running both would pay the bonus twice.
        var succeeded = productType == ProductType.Membership
            ? await _paymentStrategy.ExecuteMembershipPayment(walletRequest, Constants.CoinPayments)
            : await _paymentStrategy.ExecuteProductPayment(
                walletRequest, ToCoinPaymentType(productType.Value), Constants.CoinPayments);

        if (!succeeded)
        {
            throw new InvalidOperationException(
                $"Crediting the CoinPayments purchase for transaction {transaction.IdTransaction} failed.");
        }

        transaction.Acredited = true;

        _logger.LogInformation(
            "CoinPayments purchase credited as {ProductType} for affiliate {AffiliateId}",
            productType, transaction.AffiliateId);

        return true;
    }

    private List<ProductRequest> ReadProducts(Transaction transaction)
    {
        if (string.IsNullOrWhiteSpace(transaction.Products))
            return [];

        try
        {
            return transaction.Products.ToJsonObject<List<ProductRequest>>() ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex, "Could not read the product list of CoinPayments txn {TxnId}", transaction.IdTransaction);
            return [];
        }
    }

    private async Task<ProductType?> ResolveProductType(
        WalletRequestModel request, Transaction transaction, long brandId)
    {
        var validation = await _productValidator.ValidateAndGetProducts(request.ProductsList, brandId);
        if (!validation.IsSuccess || validation.Products is null || validation.Products.Count == 0)
            return null;

        // The provider guarantees that the amount of the purchase was paid; the buyer wrote that amount.
        if (!PurchasePrice.IsCoveredBy(transaction.Amount, validation.Products, request.ProductsList))
            throw new InvalidOperationException(
                $"CoinPayments transaction {transaction.IdTransaction} paid {transaction.Amount}, less than its products cost.");

        return validation.Products.First().PaymentGroup switch
        {
            1 => ProductType.Membership,
            2 or 7 or 8 => ProductType.EcoPool,
            11 => ProductType.RecyCoin,
            12 => ProductType.HouseCoinPlan,
            13 => ProductType.ExitoJuntosPlan,
            _ => ProductType.Course
        };
    }

    private static CoinPaymentType ToCoinPaymentType(ProductType productType) => productType switch
    {
        ProductType.EcoPool => CoinPaymentType.EcoPool,
        ProductType.RecyCoin => CoinPaymentType.RecyCoin,
        ProductType.HouseCoinPlan => CoinPaymentType.HouseCoin,
        ProductType.ExitoJuntosPlan => CoinPaymentType.ExitoJuntos,
        _ => CoinPaymentType.Course
    };
}
