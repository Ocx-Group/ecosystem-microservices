using Ecosystem.WalletService.Domain.Requests.CoinPayRequest;
using Ecosystem.WalletService.Domain.Responses;
using Ecosystem.WalletService.Domain.Responses.BaseResponses;

namespace Ecosystem.WalletService.Application.Adapters;

public interface ICoinPayAdapter
{
    Task<CreateTransactionResponse?> CreateTransaction(PaymentRequest request);
    Task<CreateChannelResponse?> CreateChannel(CreateChannelRequest request);
    Task<GetNetworkResponse?> GetNetworksByIdCurrency(int currencyId);
    Task<CreateAddressResponse?> CreateAddress(CreateAddresRequest request);
    Task<GetTransactionByIdResponse?> GetTransactionById(int transactionId);

    /// <summary>What CoinPay knows about a payment. Null when it cannot be read or CoinPay does not know it.</summary>
    Task<CoinPayPayment?> GetPayment(int transactionId);

    /// <summary>Null when it is not known whether the money left. A refusal is never null.</summary>
    Task<SendFundsResponse?> SendFunds(SendFundRequest request);
    Task<bool> VerifyTransactionSignature(SignatureParamsRequest request);
}
