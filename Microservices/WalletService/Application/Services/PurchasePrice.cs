using Ecosystem.WalletService.Domain.DTOs.ProductWalletDto;
using Ecosystem.WalletService.Domain.Requests.ConPaymentRequest;
using Ecosystem.WalletService.Domain.Requests.WalletRequest;
using Ecosystem.WalletService.Domain.Services;

namespace Ecosystem.WalletService.Application.Services;

/// <summary>
/// The amount of an external purchase is written by the page of the buyer. This is what tells whether it
/// pays for the products that come with it.
/// </summary>
public static class PurchasePrice
{
    private const int MembershipPaymentGroup = 1;

    /// <summary>What the webs charge for a membership, whatever the price of the product says.</summary>
    private const decimal MembershipPrice = 10;

    /// <summary>The webs round, and the provider may keep a few cents.</summary>
    private const decimal Tolerance = 0.01m;

    public static bool IsCoveredBy(
        decimal amount, IEnumerable<ProductWalletDto> products, ICollection<ProductsRequests> requested)
    {
        var price = products.Sum(product =>
            PriceOf(product) * (requested.FirstOrDefault(r => r.IdProduct == product.Id)?.Count ?? 0));

        return amount > 0 && amount >= Math.Floor(price) - price * Tolerance;
    }

    /// <summary>The same question before asking the provider for the payment, so nobody pays for nothing.</summary>
    public static async Task<bool> IsPaidBy(
        this IProductValidationService validator, decimal amount, ICollection<ProductRequest>? products, long brandId)
    {
        if (products is not { Count: > 0 }) return false;

        var requested = products
            .Select(p => new ProductsRequests { IdProduct = p.ProductId, Count = p.Quantity })
            .ToList();
        var validation = await validator.ValidateAndGetProducts(requested, brandId);

        return validation is { IsSuccess: true, Products: not null }
               && IsCoveredBy(amount, validation.Products, requested);
    }

    /// <summary>The carts charge the base amount; the lower of both, so no correct purchase is rejected.</summary>
    private static decimal PriceOf(ProductWalletDto product)
    {
        // A price that is missing is not a price of zero.
        var price = product.BaseAmount > 0 && product.SalePrice > 0
            ? Math.Min(product.BaseAmount, product.SalePrice)
            : Math.Max(product.BaseAmount, product.SalePrice);
        return product.PaymentGroup == MembershipPaymentGroup ? Math.Min(price, MembershipPrice) : price;
    }
}
