using System.Net;

namespace Ecosystem.WalletService.Application.Adapters;

/// <summary>
/// Tells the orders that surely were not carried out from the ones that may have been. With money, only the
/// first ones can be repeated.
/// </summary>
internal static class ProviderAnswers
{
    public static bool IsRefusal(HttpStatusCode status)
        => status is HttpStatusCode.ServiceUnavailable
           || ((int)status is >= 400 and < 500 && status is not HttpStatusCode.RequestTimeout);

    /// <summary>The connection was never made, so the order did not leave.</summary>
    public static bool NeverLeft(HttpRequestException exception)
        => exception.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError;
}
