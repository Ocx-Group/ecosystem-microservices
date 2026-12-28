using System.Net;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.Infra.IoC.MultiTenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>The session of one brand must not act on the data of another one.</summary>
public sealed class SessionBrandTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("7", true)]
    [InlineData("8", false)]
    [InlineData("77", false)]
    [InlineData("x", false)]
    public async Task Request_IsAcceptedOnlyForTheBrandOfTheSession(string? sessionBrand, bool accepted)
    {
        var reached = false;
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/wallet/createCreditAdmin";
        context.Request.Headers.Authorization = "service-key";
        context.Request.Headers["X-Client-ID"] = "brand-seven";
        if (sessionBrand is not null) context.Request.Headers["X-Session-Brand"] = sessionBrand;

        await new TenantResolutionMiddleware(_ => { reached = true; return Task.CompletedTask; })
            .InvokeAsync(context, new BrandSeven(), new AnyServiceKey(),
                NullLogger<TenantResolutionMiddleware>.Instance);

        Assert.Equal(accepted, reached);
        Assert.Equal((int)(accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized), context.Response.StatusCode);
    }
}

file sealed class BrandSeven : ITenantStore
{
    public Task<TenantInfo?> ResolveTenantAsync(string secretKey)
        => Task.FromResult<TenantInfo?>(new TenantInfo(7, "Seven"));
}

file sealed class AnyServiceKey : IApiTokenValidator
{
    public Task<bool> ValidateAsync(string token) => Task.FromResult(true);
}
