using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Text;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

public sealed class AffiliateSessionTests
{
    private static readonly IOptions<JwtSettings> Settings = Options.Create(new JwtSettings
    {
        Key = "unit-test-signing-key-with-at-least-32-bytes",
        Issuer = "Ecosystem.Tests",
        Audience = "Ecosystem.Tests",
        AdminTokenLifetimeMinutes = 720,
        AffiliateTokenLifetimeMinutes = 43200,
    });

    [Fact]
    public void AffiliateToken_IdentifiesTheAffiliateAndIsNotAnAdministrator()
    {
        var token = new JwtSecurityTokenHandler().ReadJwtToken(AffiliateToken("maria"));

        Assert.Equal("affiliate", token.Claims.Single(claim => claim.Type == "token_type").Value);
        Assert.Equal("9", token.Subject);
        Assert.Equal("7", token.Claims.Single(claim => claim.Type == "brand_id").Value);
        Assert.DoesNotContain(token.Claims, claim => claim.Type is "role" || claim.Type.EndsWith("/role"));
    }

    [Fact]
    public void Tokens_LastAWorkingDayForAdministratorsAndAMonthForAffiliates()
    {
        var handler = new JwtSecurityTokenHandler();
        var admin = handler.ReadJwtToken(AdminToken());
        var affiliate = handler.ReadJwtToken(AffiliateToken("maria"));

        Assert.Equal(TimeSpan.FromHours(12), admin.ValidTo - admin.ValidFrom);
        Assert.Equal(TimeSpan.FromDays(30), affiliate.ValidTo - affiliate.ValidFrom);
    }

    // The folders the webs use today: identity document, profile picture and ticket attachments.
    [Theory]
    [InlineData("affiliates/maria")]
    [InlineData("affiliates/profile/maria")]
    [InlineData("tickets/maria/9")]
    [InlineData("/tickets/maria/9/")]
    public async Task Affiliate_CanUploadToTheirOwnFolders(string folder)
        => Assert.True(await PolicyFor("maria").CanWriteAsync(AffiliateToken("maria"), folder));

    [Theory]
    [InlineData("affiliates/pedro")]
    [InlineData("affiliates/profile/pedro")]
    [InlineData("affiliates/profile")]
    [InlineData("affiliates/mariana")]
    [InlineData("affiliates/maria/../pedro")]
    [InlineData("affiliates\\pedro")]
    [InlineData("tickets/pedro/9")]
    [InlineData("tickets")]
    [InlineData("admins/profile/maria")]
    [InlineData("branding")]
    [InlineData("products")]
    [InlineData("terraform/prod")]
    [InlineData("")]
    public async Task Affiliate_CannotUploadAnywhereElse(string folder)
        => Assert.False(await PolicyFor("maria").CanWriteAsync(AffiliateToken("maria"), folder));

    [Fact]
    public async Task AffiliateNamedLikeASharedFolder_CannotUploadToTheFoldersOfOthers()
        => Assert.False(await PolicyFor("profile")
            .CanWriteAsync(AffiliateToken("profile"), "affiliates/profile/maria"));

    [Fact]
    public async Task Administrator_CanUploadForEveryone()
        => Assert.True(await PolicyFor("maria").CanWriteAsync(AdminToken(), "affiliates/pedro"));

    /// <summary>The administration can change a user name while its owner is logged in.</summary>
    [Fact]
    public async Task AffiliateWhoChangedTheirName_KeepsUploadingToTheirFolder()
    {
        var policy = PolicyFor("maria.nueva");

        Assert.True(await policy.CanWriteAsync(AffiliateToken("maria"), "affiliates/maria.nueva"));
        Assert.False(await policy.CanWriteAsync(AffiliateToken("maria"), "affiliates/maria"));
    }

    /// <summary>The gateway decides whether the session is still valid; here it only says who it is.</summary>
    [Fact]
    public async Task ExpiredAffiliateToken_StillKeepsTheAffiliateInTheirFolders()
    {
        var valid = new JwtSecurityTokenHandler().ReadJwtToken(AffiliateToken("maria"));
        var expired = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            Settings.Value.Issuer, Settings.Value.Audience,
            valid.Claims.Where(claim => claim.Type is not ("exp" or "nbf" or "iss" or "aud")),
            DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-1),
            new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Settings.Value.Key)),
                SecurityAlgorithms.HmacSha256)));

        Assert.True(await PolicyFor("maria").CanWriteAsync(expired, "affiliates/maria"));
        Assert.False(await PolicyFor("maria").CanWriteAsync(expired, "affiliates/pedro"));
    }

    [Fact]
    public async Task DeletedAffiliate_CannotUpload()
        => Assert.False(await PolicyFor(null).CanWriteAsync(AffiliateToken("maria"), "affiliates/maria"));

    private static UploadFolderPolicy PolicyFor(string? currentUserName)
    {
        var repository = DispatchProxy.Create<IUserAffiliateInfoRepository, AffiliateNine>();
        ((AffiliateNine)(object)repository).UserName = currentUserName;
        return new UploadFolderPolicy(new AccessTokenReader(Settings), repository);
    }

    /// <summary>A repository that only knows the affiliate 9 of the brand 7.</summary>
    public class AffiliateNine : DispatchProxy
    {
        public string? UserName { get; set; }

        protected override object Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(IUserAffiliateInfoRepository.GetAffiliateByIdAsync), method!.Name);
            Assert.Equal([9L, 7L], args!);
            return Task.FromResult(UserName is null ? null : new UsersAffiliate { Id = 9, Username = UserName });
        }
    }

    private static string AffiliateToken(string userName)
        => new AffiliateAccessTokenIssuer(Settings)
            .Issue(new UsersAffiliate { Id = 9, Username = userName, BrandId = 7 });

    private static string AdminToken()
        => new AdminAccessTokenIssuer(Settings)
            .Issue(new User { Id = 1, Username = "admin", BrandId = 7, Rol = new Role { Name = "Administrador" } });
}
