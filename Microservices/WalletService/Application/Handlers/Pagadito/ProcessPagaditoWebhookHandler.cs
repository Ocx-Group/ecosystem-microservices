using Ecosystem.WalletService.Application.Commands.Pagadito;
using Ecosystem.WalletService.Domain.Constants;
using Ecosystem.WalletService.Domain.Interfaces;
using Ecosystem.WalletService.Domain.Requests.PagaditoRequest;
using Ecosystem.Domain.Core.MultiTenancy;
using MediatR;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace Ecosystem.WalletService.Application.Handlers.Pagadito;

public class ProcessPagaditoWebhookHandler : IRequestHandler<ProcessPagaditoWebhookCommand, bool>
{
    private readonly ITransactionRepository _transactionRepository;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<ProcessPagaditoWebhookHandler> _logger;

    public ProcessPagaditoWebhookHandler(
        ITransactionRepository transactionRepository,
        ITenantContext tenantContext,
        ILogger<ProcessPagaditoWebhookHandler> logger)
    {
        _transactionRepository = transactionRepository;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    public async Task<bool> Handle(ProcessPagaditoWebhookCommand request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Processing Pagadito webhook");

        var webhookRequest = JsonConvert.DeserializeObject<WebHookRequest>(request.RequestBody);
        if (webhookRequest?.Resource == null)
            return false;

        var brandId = _tenantContext.TenantId;
        var existingTransaction = await _transactionRepository.GetTransactionByIdTransaction(
            webhookRequest.Resource.Ern!, brandId);

        if (existingTransaction is null)
        {
            _logger.LogWarning("Transaction not found for ERN {Ern}", webhookRequest.Resource.Ern);
            return false;
        }

        // Purchases made with another provider are confirmed by that provider.
        if (!string.Equals(existingTransaction.PaymentMethod, Constants.Pagadito, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Transaction {Ern} was not paid with Pagadito", webhookRequest.Resource.Ern);
            return false;
        }

        if (existingTransaction.Acredited)
            return false;

        if (webhookRequest.Resource.Status == "REGISTERED")
        {
            existingTransaction.Status = 0;
            existingTransaction.Acredited = false;
        }
        else if (webhookRequest.Resource.Status == "EXPIRED")
        {
            existingTransaction.Status = -1;
            existingTransaction.Acredited = false;
        }
        else if (webhookRequest.Resource.Status == "COMPLETED")
        {
            // Nothing here proves that Pagadito sent this: anybody could mark a purchase as paid.
            _logger.LogError(
                "Pagadito announces {Ern} as paid and the notice cannot be verified: check it in the Pagadito panel",
                webhookRequest.Resource.Ern);
            return false;
        }

        existingTransaction.UpdatedAt = DateTime.UtcNow;
        await _transactionRepository.UpdateTransactionAsync(existingTransaction);
        _logger.LogInformation("Pagadito webhook processed for transaction {Ern}", webhookRequest.Resource.Ern);

        return true;
    }
}
