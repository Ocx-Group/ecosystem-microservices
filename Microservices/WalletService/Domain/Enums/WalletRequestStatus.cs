namespace Ecosystem.WalletService.Domain.Enums;
public enum WalletRequestStatus
{
    pending = 0,
    approved = 1,
    cancel = 2,

    /// <summary>
    /// Handed over to a provider. It only stays like this if nobody knows whether the money left: it is not
    /// sent again, its amount is still held, and the panel can close it by hand or cancel it.
    /// </summary>
    paying = 3
}