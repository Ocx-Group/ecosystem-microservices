using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Domain.Core.Events;
using Ecosystem.NotificationService.Application.Adapters;
using Ecosystem.NotificationService.Application.Consumers;
using Ecosystem.NotificationService.Domain.Interfaces;
using Ecosystem.NotificationService.Domain.Models;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// Whose the email of an account is. Anyone can sign up with the one of somebody else, so it only counts
/// once something that was mailed there has come back.
/// </summary>
public sealed partial class EmailOwnershipTests : IAsyncLifetime
{
    private const string Victim = "victima@example.com";
    private const string StrangerPassword = "Extrano#2026";
    private const string LinkInTheTemplate = "{clientUrl}/user_confirm/{userName}";

    private readonly AccountApi _api = new();

    public Task InitializeAsync() => _api.InitializeAsync();
    public Task DisposeAsync() => _api.DisposeAsync();

    // ---- Confirming the email ------------------------------------------------------------------

    [Fact]
    public async Task MailedLink_ConfirmsTheEmail()
    {
        await SignUpAsync("lucia", "lucia@example.com");
        Assert.Equal((false, "Confirmación_Pendiente"), StateOf("lucia"));

        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(await MailedLinkAsync()));

        Assert.Equal((true, "Identificación_Pendiente"), StateOf("lucia"));
    }

    /// <summary>The link is opened again, or by the filter of the mailbox before its owner does.</summary>
    [Fact]
    public async Task MailedLink_CanBeOpenedMoreThanOnce()
    {
        await SignUpAsync("lucia", "lucia@example.com");
        var link = await MailedLinkAsync();

        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(link));
        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(link));

        Assert.Equal((true, "Identificación_Pendiente"), StateOf("lucia"));
    }

    [Fact]
    public async Task WhatAnyoneKnowsOrGuesses_ConfirmsNothing()
    {
        await SignUpAsync("lucia", "lucia@example.com");
        var ofLucia = await MailedLinkAsync();
        await SignUpAsync("marta", "marta@example.com");
        var ofMarta = await MailedLinkAsync();
        var (lucia, marta) = (Row("lucia"), Row("marta"));
        var before = JsonConvert.SerializeObject(lucia);

        foreach (var guess in new[]
                 {
                     "lucia", "LUCIA", "lucia@example.com", $"{lucia.Id}", $"{lucia.Id}-", "-", $"{lucia.Id}-{lucia.Id}",
                     lucia.VerificationCode!, ofLucia.Split('-')[1], $"{ofLucia}0", ofLucia[..^2],
                     $"{lucia.Id}-{ofMarta.Split('-')[1]}", $"{lucia.Id}-{new string('0', 64)}",
                     $"{lucia.Id}-{new string('z', 64)}", $"999-{ofLucia.Split('-')[1]}",
                     $"99999999999999999999-{ofLucia.Split('-')[1]}",
                 })
            Assert.True(HttpStatusCode.NotFound == await ConfirmAsync(guess), guess);

        Assert.Equal(before, JsonConvert.SerializeObject(Row("lucia")));
        Assert.Equal((false, "Confirmación_Pendiente"), (marta.EmailVerification, marta.StatusActivation));
    }

    /// <summary>Those who already sent their document, or were approved, do not start again.</summary>
    [Fact]
    public async Task Confirming_DoesNotTakeAnAccountBack()
    {
        await _api.SendAsync("POST", "useraffiliateinfo/send_email_confirmation/9");

        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(await MailedLinkAsync()));

        Assert.Equal((true, "Aprobación_Pendiente"), StateOf("maria"));
    }

    [Theory]
    [InlineData("send_email_confirmation")]
    [InlineData("resendEmailConfirmation")]
    public async Task MailSentAgainFromThePanel_ConfirmsToo(string route)
    {
        await SignUpAsync("lucia", "lucia@example.com");
        _api.Emails.Clear();

        await _api.SendAsync("POST", $"useraffiliateinfo/{route}/{Row("lucia").Id}");

        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(await MailedLinkAsync()));
        Assert.True(Row("lucia").EmailVerification);
    }

    [Fact]
    public async Task LinkToTheOldEmail_DoesNotConfirmTheNewOne()
    {
        await _api.SendAsync("POST", "useraffiliateinfo/send_email_confirmation/9");
        var link = await MailedLinkAsync();
        await ChangeEmailAsync(Victim);

        Assert.Equal(HttpStatusCode.NotFound, await ConfirmAsync(link));

        Assert.False(_api.Maria.EmailVerification);
    }

    // ---- The mail, as it arrives ---------------------------------------------------------------

    /// <summary>The templates are written in the panel, and nobody has to touch them.</summary>
    [Theory]
    [InlineData("{clientUrl}/user_confirm/{userName}")]
    [InlineData("{clientUrl}/#/user_confirm/{userName}")]
    [InlineData("{clientUrl}/user_confirm/{verificationCode}")]
    [InlineData("{clientUrl}/user_confirm/{confirmationCode}")]
    [InlineData("https://www.example.com/user_confirm/{userName}")]
    public async Task TemplatesOfNow_CarryTheCodeInTheLink(string link)
    {
        await SignUpAsync("lucia", "lucia@example.com");

        var mail = await ArrivedAsync(_api.Emails.Last(), $"<p>Hola {{userName}}</p><a href=\"{link}\">Confirmar</a>");

        Assert.StartsWith("<p>Hola lucia</p>", mail);
        Assert.DoesNotContain("{", mail);
        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(LinkPattern().Match(mail).Groups[1].Value));
    }

    /// <summary>The services are not published at the same instant.</summary>
    [Fact]
    public async Task MailAskedForByThePreviousVersion_StillArrives()
    {
        var mail = await ArrivedAsync(
            new SendEmailEvent("email_validation", AccountApi.BrandId, "lucia@example.com", "lucia",
                new Dictionary<string, string> { ["userName"] = "lucia", ["verificationCode"] = "11-123456" }),
            LinkInTheTemplate);

        Assert.Equal("https://web.example.com/user_confirm/lucia", mail);
    }

    // ---- Signing in with Google ----------------------------------------------------------------

    /// <summary>
    /// Somebody signs up with the email of the victim and waits. If Google opened that account they would
    /// share it, and the stranger would keep the password.
    /// </summary>
    [Fact]
    public async Task AccountOpenedByAStranger_IsNotGivenToTheOwnerOfTheEmail()
    {
        await SignUpAsync("trampa", Victim, StrangerPassword);
        var session = (string)(await _api.LoginAsync("trampa", StrangerPassword))["data"]!["token"]!;
        var logins = _api.Logins.Count;

        var refused = await _api.GoogleLoginAsync(Victim);

        Assert.False((bool)refused["success"]!);
        Assert.Equal(JTokenType.Null, refused["data"]?.Type ?? JTokenType.Null);
        Assert.Contains("olvidé mi contraseña", (string)refused["message"]!);
        Assert.Null(Row("trampa").GoogleAuthCode);
        Assert.Equal(logins, _api.Logins.Count);

        // What the message says to do throws the stranger out, and from then on Google opens it.
        await RecoverPasswordAsync(Victim, "Victima#2026");
        Assert.True((bool)(await _api.GoogleLoginAsync(Victim))["success"]!);
        Assert.False((bool)(await _api.LoginAsync("trampa", StrangerPassword))["success"]!);
        Assert.NotEqual(StampIn(session), await OpenStampAsync(Row("trampa").Id));
        Assert.True((bool)(await _api.LoginAsync("trampa", "Victima#2026"))["success"]!);
    }

    [Fact]
    public async Task ConfirmedEmail_OpensTheAccountWithGoogleAndKeepsThePassword()
    {
        await SignUpAsync("lucia", "lucia@example.com");
        await ConfirmAsync(await MailedLinkAsync());

        Assert.True((bool)(await _api.GoogleLoginAsync("lucia@example.com"))["success"]!);

        Assert.True((bool)(await _api.LoginAsync("lucia", AccountApi.Password))["success"]!);
        Assert.Equal("subject-of-lucia@example.com", Row("lucia").GoogleAuthCode);
    }

    /// <summary>All of them were stored as confirmed, and they notice nothing.</summary>
    [Theory]
    [InlineData("Confirmación_Pendiente")]
    [InlineData("Aprobación_Pendiente")]
    [InlineData(null)]
    public async Task AccountsOfBefore_KeepOpeningWithGoogle(string? state)
    {
        (_api.Maria.GoogleAuthCode, _api.Maria.StatusActivation) = (null, state);

        Assert.True((bool)(await _api.GoogleLoginAsync("maria@example.com"))["success"]!);

        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password))["success"]!);
    }

    [Fact]
    public async Task SignUpWithGoogle_NeedsNoConfirmation()
    {
        var signedUp = await _api.GoogleLoginAsync("nora@example.com",
            new { referralUserName = "maria", country = 1, termsConditions = true });

        Assert.True((bool)signedUp["success"]!);
        Assert.True(Row("nora").EmailVerification);
        Assert.True((bool)(await _api.GoogleLoginAsync("nora@example.com"))["success"]!);
        Assert.Equal(HttpStatusCode.OK, await ConfirmAsync(await MailedLinkAsync()));
    }

    /// <summary>Unconfirmed or not, the password goes on opening the account it belongs to.</summary>
    [Fact]
    public async Task UnconfirmedEmail_DoesNotStopThePassword()
    {
        await SignUpAsync("lucia", "lucia@example.com");

        Assert.True((bool)(await _api.LoginAsync("lucia", AccountApi.Password))["success"]!);
    }

    [Fact]
    public async Task InactiveAccount_IsNotOpenedWithGoogle()
    {
        (_api.Maria.GoogleAuthCode, _api.Maria.Status) = (null, 0);
        Assert.Contains("no está activo", (string)(await _api.GoogleLoginAsync("maria@example.com"))["message"]!);

        _api.Maria.EmailVerification = false;
        Assert.Contains("no está activo", (string)(await _api.GoogleLoginAsync("maria@example.com"))["message"]!);
    }

    /// <summary>Otherwise signing up with their email would be enough to leave them out.</summary>
    [Fact]
    public async Task PanelUser_KeepsOpeningThePanelWithGoogle()
    {
        await SignUpAsync("trampa", "admin@example.com", StrangerPassword);

        var opened = await _api.GoogleLoginAsync("admin@example.com");

        Assert.True((bool)opened["success"]!);
        Assert.Equal("admin", (string?)opened["data"]!["user_name"]);
        Assert.False((bool?)opened["data"]!["is_affiliate"] ?? false);
    }

    // ---- Changing the email --------------------------------------------------------------------

    [Fact]
    public async Task NewEmail_IsNotConfirmedYet()
    {
        _api.Maria.GoogleAuthCode = null;
        await ChangeEmailAsync(Victim);

        Assert.False(_api.Maria.EmailVerification);
        Assert.False((bool)(await _api.GoogleLoginAsync(Victim))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password))["success"]!);
    }

    [Fact]
    public async Task NewEmail_DoesNotCloseTheGoogleAccountAlreadyLinked()
    {
        _api.Maria.GoogleAuthCode = "subject-of-maria@example.com";
        await ChangeEmailAsync("maria.nueva@example.com");

        Assert.True((bool)(await _api.GoogleLoginAsync("maria@example.com"))["success"]!);
    }

    /// <summary>The Google account of who had it before does not stay when the owner of the mailbox takes it.</summary>
    [Fact]
    public async Task RecoveringAnUnconfirmedAccount_UnlinksTheGoogleAccountOfBefore()
    {
        _api.Maria.GoogleAuthCode = "subject-of-extrano@example.com";
        await ChangeEmailAsync(Victim);
        Assert.True((bool)(await _api.GoogleLoginAsync("extrano@example.com"))["success"]!);

        await RecoverPasswordAsync(Victim, "Victima#2026");

        Assert.False((bool)(await _api.GoogleLoginAsync("extrano@example.com"))["success"]!);
        Assert.True((bool)(await _api.GoogleLoginAsync(Victim))["success"]!);
    }

    [Fact]
    public async Task RecoveringAConfirmedAccount_KeepsItsGoogleAccount()
    {
        _api.Maria.GoogleAuthCode = "subject-of-maria.otra@example.com";

        await RecoverPasswordAsync("maria@example.com", "Maria#2028");

        Assert.True((bool)(await _api.GoogleLoginAsync("maria.otra@example.com"))["success"]!);
    }

    [Theory]
    [InlineData("maria@example.com")]
    [InlineData(" Maria@Example.com ")]
    [InlineData("")]
    [InlineData(null)]
    public async Task SavingTheProfile_KeepsTheEmailConfirmed(string? email)
    {
        var code = _api.Maria.VerificationCode = "123456";

        await _api.SendAsync("PUT", "useraffiliateinfo/9",
            new { email, phone = "777", current_password = AccountApi.Password }, _api.SessionOf(_api.Maria));

        Assert.Equal(("777", true, code), (_api.Maria.Phone, _api.Maria.EmailVerification, _api.Maria.VerificationCode));
    }

    /// <summary>What was mailed to the old mailbox says nothing about who reads the new one.</summary>
    [Fact]
    public async Task RecoveryLinkToTheOldEmail_EndsWhenItChanges()
    {
        await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com");
        var code = _api.MailedCode("password_recovery");
        await ChangeEmailAsync(Victim);

        Assert.False((bool)(await ResetAsync(code, "Otra#2026"))["success"]!);

        Assert.False(_api.Maria.EmailVerification);
    }

    // ---------------------------------------------------------------------------------------------

    private async Task SignUpAsync(string userName, string email, string password = AccountApi.Password)
        => Assert.True((bool)(await _api.SendAsync("POST", "useraffiliateinfo", new
        {
            user_name = userName, email, password, name = "Nombre", last_name = "Apellido", country = 1,
            father = 9, status = 1, termsConditions = true,
        }))["success"]!);

    private async Task ChangeEmailAsync(string email)
    {
        await _api.SendAsync("PUT", "useraffiliateinfo/9",
            new { email, current_password = AccountApi.Password }, _api.SessionOf(_api.Maria));
        Assert.Equal(email, _api.Maria.Email);
    }

    private async Task RecoverPasswordAsync(string email, string password)
    {
        await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", email);
        Assert.Equal(email, _api.Emails.Last().ToEmail);
        Assert.True((bool)(await ResetAsync(_api.MailedCode("password_recovery"), password))["success"]!);
    }

    private Task<JObject> ResetAsync(string code, string password)
        => _api.SendAsync("POST", "useraffiliateinfo/resetPassword", new { verificationCode = code, password });

    private UsersAffiliate Row(string userName) => _api.Affiliates.Rows.Single(row => row.Username == userName);

    private (bool, string?) StateOf(string userName) => (Row(userName).EmailVerification, Row(userName).StatusActivation);

    /// <summary>As the confirmation screen of the webs does, with what comes at the end of the link.</summary>
    private async Task<HttpStatusCode> ConfirmAsync(string code)
    {
        using var response = await _api.Client.PutAsync(
            $"/api/v1/useraffiliateinfo/email_confirmation/{Uri.EscapeDataString(code)}", null);
        return response.StatusCode;
    }

    private async Task<string> MailedLinkAsync()
    {
        var mail = _api.Emails.Last();
        Assert.Equal("email_validation", mail.TemplateKey);
        return LinkPattern().Match(await ArrivedAsync(mail, LinkInTheTemplate)).Groups[1].Value;
    }

    private async Task<string> OpenStampAsync(long id)
    {
        using var response = await _api.Client.GetAsync($"/internal/sessions/affiliate/{id}?brandId={AccountApi.BrandId}");
        return (string)JObject.Parse(await response.Content.ReadAsStringAsync())["stamp"]!;
    }

    private static string StampIn(string session)
        => new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(session)
            .Claims.Single(claim => claim.Type == "pwd_stamp").Value;

    /// <summary>The body that the notification service sends for that request, with that template.</summary>
    private static async Task<string> ArrivedAsync(SendEmailEvent mail, string template)
    {
        string? body = null;
        var consumer = new SendEmailConsumer(
            Answer<IEmailTemplateRepository>((_, _) => Task.FromResult<EmailTemplate?>(
                new EmailTemplate { Subject = "Confirma tu correo", HtmlBody = template })),
            Answer<IBrandConfigurationReader>((_, _) => Task.FromResult<NotificationBrandConfiguration?>(
                new NotificationBrandConfiguration { Name = "Marca", ClientUrl = "https://web.example.com" })),
            Answer<IEmailService>((_, args) =>
            {
                body = (string)args[3]!;
                return Task.FromResult(true);
            }),
            NullLogger<SendEmailConsumer>.Instance);

        await consumer.Consume(Answer<ConsumeContext<SendEmailEvent>>((method, _) => method.Name switch
        {
            "get_Message" => mail,
            "get_CancellationToken" => CancellationToken.None,
            _ => throw new NotSupportedException(method.Name),
        }));
        return body ?? throw new InvalidOperationException("No mail was sent.");
    }

    private static T Answer<T>(Func<MethodInfo, object?[], object> answer) where T : class
    {
        var proxy = DispatchProxy.Create<T, AccountApi.Answering>();
        ((AccountApi.Answering)(object)proxy).Answer = answer;
        return proxy;
    }

    [GeneratedRegex("user_confirm/([^\"]*)")]
    private static partial Regex LinkPattern();
}
