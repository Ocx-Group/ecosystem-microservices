using Ecosystem.WalletService.Application.Adapters;
using Ecosystem.WalletService.Application.Commands.MatrixQualification;
using Ecosystem.WalletService.Application.Services;
using Ecosystem.WalletService.Domain.Extensions;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.MatrixRequest;
using Ecosystem.WalletService.Domain.Responses;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ecosystem.WalletService.Application.Handlers.MatrixQualification;

public class CoinPaymentsMatrixActivationHandler : IRequestHandler<CoinPaymentsMatrixActivationCommand, bool>
{
    private readonly ITransactionRepository _transactionRepository;
    private readonly IMatrixQualificationRepository _matrixQualificationRepository;
    private readonly IWalletRepository _walletRepository;
    private readonly IWalletRequestRepository _walletRequestRepository;
    private readonly IAccountServiceAdapter _accountServiceAdapter;
    private readonly IConfigurationAdapter _configurationAdapter;
    private readonly IMatrixEarningsRepository _matrixEarningsRepository;
    private readonly ICoinPaymentsNoticeVerifier _verifier;
    private readonly ILogger<CoinPaymentsMatrixActivationHandler> _logger;

    public CoinPaymentsMatrixActivationHandler(
        ITransactionRepository transactionRepository,
        IMatrixQualificationRepository matrixQualificationRepository,
        IWalletRepository walletRepository,
        IWalletRequestRepository walletRequestRepository,
        IAccountServiceAdapter accountServiceAdapter,
        IConfigurationAdapter configurationAdapter,
        IMatrixEarningsRepository matrixEarningsRepository,
        ICoinPaymentsNoticeVerifier verifier,
        ILogger<CoinPaymentsMatrixActivationHandler> logger)
    {
        _transactionRepository = transactionRepository;
        _matrixQualificationRepository = matrixQualificationRepository;
        _walletRepository = walletRepository;
        _walletRequestRepository = walletRequestRepository;
        _accountServiceAdapter = accountServiceAdapter;
        _configurationAdapter = configurationAdapter;
        _matrixEarningsRepository = matrixEarningsRepository;
        _verifier = verifier;
        _logger = logger;
    }

    public async Task<bool> Handle(CoinPaymentsMatrixActivationCommand request, CancellationToken cancellationToken)
    {
        var ipn = request.Request;

        if (string.IsNullOrEmpty(ipn.txn_id)) return false;

        var transactionResult = await _transactionRepository.GetTransactionByTxnId(ipn.txn_id);
        if (transactionResult is null) return false;
        if (transactionResult.Status == 100) return false;

        var notice = await _verifier.VerifyAsync(ipn, request.Headers, request.RawBody);
        if (notice is null)
        {
            _logger.LogWarning("Rejected matrix activation notice for txn {TxnId}", ipn.txn_id);
            return false;
        }

        transactionResult.Status = notice.Status;
        transactionResult.AmountReceived = notice.AmountReceived;
        var matrixType = CommonExtensions.ExtractProductIdFromJson_JArray(transactionResult.Products);

        if (notice.Status == -1)
        {
            transactionResult.Acredited = false;
            await _transactionRepository.UpdateTransactionAsync(transactionResult);
            return false;
        }

        if (!transactionResult.Acredited && notice.Status == 100)
        {
            try
            {
                if (!await _transactionRepository.TryMarkAsCredited(transactionResult.Id)) return true;

                // The notice carries no brand of its own: it is the one of the purchase.
                var brandId = transactionResult.BrandId;
                var activationResult = await ProcessCoinPaymentsMatrixActivationAsync(
                    transactionResult.AffiliateId, matrixType, transactionResult.Amount, brandId);

                transactionResult.Acredited = activationResult;
                if (activationResult)
                    _logger.LogInformation("Matrix {MatrixType} activated for user {AffiliateId}", matrixType, transactionResult.AffiliateId);
                else
                    _logger.LogWarning("Failed to activate matrix {MatrixType} for user {AffiliateId}", matrixType, transactionResult.AffiliateId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error activating matrix for CoinPayments transaction {TxnId}", ipn.txn_id);
                transactionResult.Acredited = false;
            }
        }

        await _transactionRepository.UpdateTransactionAsync(transactionResult);
        return true;
    }

    private async Task<bool> ProcessCoinPaymentsMatrixActivationAsync(
        int userId, int matrixType, decimal amount, long brandId)
    {
        var matrixConfig = await _configurationAdapter.GetMatrixConfiguration(brandId, matrixType);
        if (matrixConfig is null) return false;

        // The buyer's page wrote the amount of the purchase.
        if (amount < matrixConfig.FeeAmount)
        {
            _logger.LogWarning(
                "Matrix {MatrixType} costs {Fee} and affiliate {AffiliateId} paid {Amount}",
                matrixType, matrixConfig.FeeAmount, userId, amount);
            return false;
        }

        var isActive = await _accountServiceAdapter.IsActiveInMatrix(
            new MatrixRequest { UserId = userId, MatrixType = matrixType }, brandId);
        if (isActive) return false;

        var qualification = await _matrixQualificationRepository.GetByUserAndMatrixTypeAsync(userId, matrixType);
        if (qualification?.IsQualified == true) return false;

        var availableBalance = await _walletRepository.GetAvailableBalanceByAffiliateId(userId, brandId);
        var pendingAmount = await _walletRequestRepository.GetTotalWalletRequestAmountByAffiliateId(userId, brandId);
        availableBalance -= pendingAmount;

        if (qualification == null)
        {
            qualification = new Domain.Models.MatrixQualification
            {
                UserId = userId, MatrixType = matrixType,
                TotalEarnings = matrixConfig.Threshold, WithdrawnAmount = 0,
                AvailableBalance = availableBalance, IsQualified = true, QualificationCount = 1,
                LastQualificationTotalEarnings = matrixConfig.Threshold,
                LastQualificationWithdrawnAmount = 0,
                CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now, LastQualificationDate = DateTime.Now
            };
            await _matrixQualificationRepository.CreateAsync(qualification);
        }
        else
        {
            qualification.IsQualified = true;
            qualification.QualificationCount += 1;
            qualification.AvailableBalance = availableBalance;
            qualification.LastQualificationTotalEarnings = qualification.TotalEarnings;
            qualification.LastQualificationWithdrawnAmount = qualification.WithdrawnAmount;
            qualification.LastQualificationDate = DateTime.Now;
            qualification.UpdatedAt = DateTime.Now;
            await _matrixQualificationRepository.UpdateAsync(qualification);
        }

        await _accountServiceAdapter.PlaceUserInMatrix(
            new MatrixRequest { UserId = userId, MatrixType = matrixType }, brandId);

        return true;
    }
}
