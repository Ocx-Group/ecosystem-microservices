using Ecosystem.Infra.IoC.Storage;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

public sealed class ObjectStorageKeyTests
{
    // Every upload the three webs do today must keep producing the same key.
    [Theory]
    [InlineData("affiliates/maria", "9", "cedula.jpg", "affiliates/maria/9.jpg", "image/jpeg")]
    [InlineData("affiliates/profile/maria", "9", "foto.PNG", "affiliates/profile/maria/9.PNG", "image/png")]
    [InlineData("admins/profile/root", "1", "foto.webp", "admins/profile/root/1.webp", "image/webp")]
    [InlineData("tickets/maria/9", "captura 1.jpeg", "captura 1.jpeg", "tickets/maria/9/captura 1.jpeg", "image/jpeg")]
    [InlineData("branding", "brand-1-170.svg", "logo.svg", "branding/brand-1-170.svg", "image/svg+xml")]
    [InlineData("products", "15.jpg", "producto.png", "products/15.jpg", "image/jpeg")]
    public void Build_KeepsTheKeysTheWebsUse(string folder, string name, string original, string key, string type)
        => Assert.Equal((key, type), ObjectStorageKey.Build(folder, name, original));

    [Theory]
    [InlineData("terraform/prod", "terraform.tfstate", "x.tfstate")]
    [InlineData("terraform/prod", "foto.png", "foto.png")]
    [InlineData("", "foto.png", "foto.png")]
    [InlineData("/", "foto.png", "foto.png")]
    [InlineData("../terraform/prod", "foto.png", "foto.png")]
    [InlineData("affiliates/../terraform", "foto.png", "foto.png")]
    [InlineData("affiliates//maria", "foto.png", "foto.png")]
    [InlineData("affiliatesx", "foto.png", "foto.png")]
    [InlineData("affiliates/maria", "index.html", "index.html")]
    [InlineData("affiliates/maria", "foto.png.html", "foto.png")]
    [InlineData("affiliates/maria", "logo.svg", "logo.svg")]
    [InlineData("affiliates/maria", "sinextension", "sinextension")]
    [InlineData("affiliates/maria", "", "")]
    public void Build_RejectsOtherFoldersAndFilesThatAreNotImages(string folder, string name, string original)
        => Assert.Throws<ArgumentException>(() => ObjectStorageKey.Build(folder, name, original));
}
