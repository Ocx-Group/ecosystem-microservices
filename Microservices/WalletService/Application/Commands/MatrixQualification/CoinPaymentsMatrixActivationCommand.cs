using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using MediatR;

namespace Ecosystem.WalletService.Application.Commands.MatrixQualification;

/// <param name="RawBody">The body as it arrived: the signature is taken over those bytes.</param>
public record CoinPaymentsMatrixActivationCommand(
    IpnRequest Request, Dictionary<string, string> Headers, string RawBody) : IRequest<bool>;
