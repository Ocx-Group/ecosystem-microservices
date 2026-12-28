using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Infra.Cache;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>Ways of getting into an account that belongs to someone else, and the owner's own way in.</summary>
public sealed class AccountTakeoverTests : IAsyncLifetime
{
    private readonly AccountApi _api = new();

    public Task InitializeAsync() => _api.InitializeAsync();
    public Task DisposeAsync() => _api.DisposeAsync();

    // ---- Forgotten password -------------------------------------------------------------------

    [Fact]
    public async Task ForgottenPassword_IsRecoveredWithTheMailedLink()
    {
        var code = await RequestRecoveryAsync();

        var link = await _api.SendAsync("GET", $"useraffiliateinfo/getAffiliateByVerificationCode/{code}");
        var reset = await ResetAsync(code);

        Assert.True((bool)link["success"]!);
        // The reset screen counts its ten minutes from here.
        Assert.Equal(_api.Clock.GetUtcNow().DateTime, (DateTime)link["data"]!["updated_at"]!);
        Assert.True((bool)reset["success"]!);
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.NewPassword))["success"]!);
        Assert.False((bool)(await _api.LoginAsync("maria", AccountApi.Password))["success"]!);
        Assert.Contains(_api.Emails, email => email.TemplateKey == "password_change_confirmation");
    }

    /// <summary>With the code in an answer, whoever asks for the recovery does not need the mailbox.</summary>
    [Theory]
    [InlineData("password_recovery")]
    [InlineData("verification_code")]
    public async Task MailedCode_IsNeverInAnAnswer(string template)
    {
        var code = template == "password_recovery" ? await RequestRecoveryAsync() : await RequestShortCodeAsync();

        foreach (var path in new[]
                 {
                     "useraffiliateinfo/get_user_id/9", "useraffiliateinfo/get_user_username/maria",
                     "useraffiliateinfo/getUserByEmail/maria@example.com", "useraffiliateinfo/get_all",
                 })
        {
            var answer = (await _api.SendAsync("GET", path)).ToString();

            Assert.Contains("maria", answer);
            foreach (var secret in new[] { code, _api.Maria.VerificationCode!, "pin-4321", "secret-question", "secret-answer", "google-9" })
                Assert.DoesNotContain(secret, answer);
        }

        var login = (await _api.LoginAsync("maria", AccountApi.Password)).ToString();
        Assert.DoesNotContain(code, login);
        Assert.DoesNotContain("secret-answer", login);
    }

    /// <summary>Six digits can be guessed. They are meant to go with the password, not to replace it.</summary>
    [Fact]
    public async Task ShortCodeForWithdrawals_DoesNotChangeThePassword()
    {
        var code = await RequestShortCodeAsync();

        await AssertDoesNotResetAsync(code);
        Assert.False((bool)(await _api.SendAsync(
            "GET", $"useraffiliateinfo/getAffiliateByVerificationCode/{code}"))["success"]!);
    }

    [Fact]
    public async Task CodeKeptInTheDatabase_IsNotTheOneThatOpensTheLink()
    {
        var code = await RequestRecoveryAsync();

        Assert.NotEqual(code, _api.Maria.VerificationCode);
        // The size of the codes stored until now: the width of the column is not known.
        Assert.InRange(_api.Maria.VerificationCode!.Length, 1, 36);
        await AssertDoesNotResetAsync(_api.Maria.VerificationCode!);
    }

    [Fact]
    public async Task RecoveryLink_WorksOnlyOnce()
    {
        var code = await RequestRecoveryAsync();
        await ResetAsync(code);

        Assert.False((bool)(await ResetAsync(code, "Otra#2028-clave"))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.NewPassword))["success"]!);
    }

    [Fact]
    public async Task UsedLink_DoesNotComeBackWhenAnotherOneIsAskedFor()
    {
        var used = await RequestRecoveryAsync();
        await ResetAsync(used);
        _api.Clock.Advance(TimeSpan.FromMinutes(6));
        await RequestRecoveryAsync();

        Assert.False((bool)(await OpenAsync(used))["success"]!);
        await AssertDoesNotResetAsync(used);
    }

    /// <summary>Whoever changes the password from inside leaves nothing pending in the mailbox.</summary>
    [Fact]
    public async Task ChangingThePassword_EndsTheLinksAlreadySent()
    {
        var link = await RequestRecoveryAsync();
        Assert.True((bool)(await ChangePasswordAsync(AccountApi.Password))["success"]!);

        await AssertDoesNotResetAsync(link);
    }

    /// <summary>The screen gives ten minutes to open the link and another ten to write the password.</summary>
    [Fact]
    public async Task RecoveryLink_LastsWhatTheScreenAllows()
    {
        var code = await RequestRecoveryAsync();
        _api.Clock.Advance(TimeSpan.FromMinutes(19));

        Assert.True((bool)(await ResetAsync(code))["success"]!);
    }

    [Fact]
    public async Task RecoveryLink_Expires()
    {
        var code = await RequestRecoveryAsync();
        _api.Clock.Advance(TimeSpan.FromMinutes(21));

        await AssertDoesNotResetAsync(code);
        await AssertDoesNotResetAsync("9" + code);
        // Its date changed to tomorrow.
        var parts = code.Split('-');
        parts[^2] = _api.Clock.GetUtcNow().AddDays(1).ToUnixTimeSeconds().ToString();
        await AssertDoesNotResetAsync(string.Join('-', parts));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("--")]
    [InlineData("9-99999999999-")]
    [InlineData("99999999999999999999-99999999999999999999-ab")]
    [InlineData("9-99999999999-zz")]
    public async Task SomethingElse_IsNotARecoveryLink(string code)
    {
        await RequestRecoveryAsync();

        await AssertDoesNotResetAsync(code);
    }

    [Fact]
    public async Task RecoveryLink_IsOnlyForTheAccountItWasSentTo()
    {
        var code = await RequestRecoveryAsync();
        _api.Affiliates.Rows.Single(row => row.Id == 10).VerificationCode = _api.Maria.VerificationCode;

        Assert.False((bool)(await ResetAsync("10" + code[code.IndexOf('-')..]))["success"]!);
        Assert.False((bool)(await _api.LoginAsync("pedro", AccountApi.NewPassword))["success"]!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    public async Task RecoveryLink_DoesNotSetAPasswordAnyoneCouldGuess(string password)
    {
        var code = await RequestRecoveryAsync();

        Assert.False((bool)(await ResetAsync(code, password))["success"]!);
        Assert.True((bool)(await ResetAsync(code))["success"]!);
    }

    [Fact]
    public async Task RecoveryRequests_DoNotFloodTheMailboxNorCancelTheLinkJustSent()
    {
        var code = await RequestRecoveryAsync();
        for (var i = 0; i < 5; i++)
            Assert.True((bool)(await _api.SendAsync(
                "POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com"))["success"]!);

        Assert.Single(_api.Emails);
        Assert.True((bool)(await ResetAsync(code))["success"]!);
    }

    /// <summary>Anyone can ask for it in someone else's name, so asking again must not undo anything.</summary>
    [Fact]
    public async Task RecoveryRequest_LeavesTheLinksAlreadySentWorking()
    {
        var first = await RequestRecoveryAsync();
        _api.Clock.Advance(TimeSpan.FromMinutes(6));
        var second = await RequestRecoveryAsync();

        Assert.NotEqual(first, second);
        // The reset screen counts its ten minutes from when each one was sent.
        Assert.Equal(_api.Clock.GetUtcNow().DateTime.AddMinutes(-6), (DateTime)(await OpenAsync(first))["data"]!["updated_at"]!);
        Assert.Equal(_api.Clock.GetUtcNow().DateTime, (DateTime)(await OpenAsync(second))["data"]!["updated_at"]!);
        Assert.True((bool)(await ResetAsync(first))["success"]!);
        // Once the password changes, none of them is good any more.
        Assert.False((bool)(await OpenAsync(second))["success"]!);
        Assert.False((bool)(await ResetAsync(second, "Otra#2028-clave"))["success"]!);
    }

    [Fact]
    public async Task RecoveryRequest_LeavesTheWithdrawalCodeWorking()
    {
        var code = await RequestShortCodeAsync();

        var link = await RequestRecoveryAsync();

        Assert.True(await ValidateAsync(code, AccountApi.Password));
        Assert.True((bool)(await ResetAsync(link))["success"]!);
    }

    [Fact]
    public async Task RecoveryRequests_AllDayLong_SendFewMailsAndTheLastOneCanAlwaysBeOpened()
    {
        for (var i = 0; i < 60; i++)
        {
            await RequestRecoveryAsync();
            // Whoever owns the account may be asking now: the screen gives ten minutes to open it.
            var sent = (DateTime)(await OpenAsync(_api.MailedCode("password_recovery")))["data"]!["updated_at"]!;
            Assert.InRange(_api.Clock.GetUtcNow().DateTime - sent, TimeSpan.Zero, TimeSpan.FromMinutes(5));
            _api.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.InRange(_api.Emails.Count, 1, 12);
    }

    [Fact]
    public async Task RecoveryMailThatCouldNotBeSent_CanBeAskedForAgain()
    {
        _api.MailFails = true;
        await Assert.ThrowsAnyAsync<Exception>(RequestRecoveryAsync);
        _api.MailFails = false;

        Assert.True((bool)(await ResetAsync(await RequestRecoveryAsync()))["success"]!);
    }

    [Fact]
    public async Task RecoveryRequest_DoesNotTellWhoIsRegistered()
    {
        var registered = await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com");
        var unknown = await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "nadie@example.com");

        Assert.Equal(registered.ToString(), unknown.ToString());
        Assert.Single(_api.Emails);
    }

    // ---- Codes for withdrawals ----------------------------------------------------------------

    [Fact]
    public async Task WithdrawalCode_WorksWithThePassword()
    {
        var code = await RequestShortCodeAsync();

        Assert.True(await ValidateAsync(code, AccountApi.Password));
        Assert.False(await ValidateAsync(code, "otra"));
    }

    /// <summary>An account without a pending code has nothing to compare with.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task EmptyCode_IsNotACode(string? pending)
    {
        _api.Maria.VerificationCode = pending;

        Assert.False(await ValidateAsync("", AccountApi.Password));
    }

    [Fact]
    public async Task GuessingTheCode_EndsAfterFiveAttempts()
    {
        var code = await RequestShortCodeAsync();
        for (var i = 0; i < 5; i++) Assert.False(await ValidateAsync("000000", AccountApi.Password));

        Assert.False(await ValidateAsync(code, AccountApi.Password));

        var next = await RequestShortCodeAsync();
        for (var i = 0; i < 4; i++) Assert.False(await ValidateAsync("000000", AccountApi.Password));
        Assert.True(await ValidateAsync(next, AccountApi.Password));
    }

    /// <summary>A new code gives five more attempts, so what counts is how many fail in a day.</summary>
    [Fact]
    public async Task GuessingTheCode_WithNewCodesEndsToo()
    {
        for (var i = 0; i < 5; i++)
        {
            await RequestShortCodeAsync();
            for (var j = 0; j < 4; j++) Assert.False(await ValidateAsync("000000", AccountApi.Password));
        }

        Assert.False(await ValidateAsync(await RequestShortCodeAsync(), AccountApi.Password));

        _api.Clock.Advance(TimeSpan.FromHours(25));
        Assert.True(await ValidateAsync(await RequestShortCodeAsync(), AccountApi.Password));
    }

    [Fact]
    public async Task CodeRequests_DoNotFloodTheMailboxAndTheLastOneWorks()
    {
        for (var i = 0; i < 50; i++) await RequestShortCodeAsync();

        Assert.InRange(_api.Emails.Count, 1, 10);
        Assert.True(await ValidateAsync(await RequestShortCodeAsync(), AccountApi.Password));
    }

    /// <summary>With their own code anyone could ask whether a password is the one that opens every account.</summary>
    [Fact]
    public async Task GuessingTheMasterPassword_ThroughTheCodeIsStopped()
    {
        _api.MasterPassword = "Maestra#2026";
        var code = await RequestShortCodeAsync();
        Assert.True(await ValidateAsync(code, "Maestra#2026"));

        for (var i = 0; i < 100; i++) await ValidateAsync(code, $"mala-{i}");

        Assert.False(await ValidateAsync(code, "Maestra#2026"));
        Assert.True(await ValidateAsync(code, AccountApi.Password));
    }

    /// <summary>Otherwise an outsider could keep the owner from ever withdrawing.</summary>
    [Fact]
    public async Task AttemptsWithoutThePassword_DoNotCancelTheOwnersCode()
    {
        var code = await RequestShortCodeAsync();
        for (var i = 0; i < 20; i++) await ValidateAsync("000000", "otra");

        Assert.True(await ValidateAsync(code, AccountApi.Password));
    }

    [Fact]
    public async Task WithdrawalAddress_CannotBeChangedByGuessingTheCode()
    {
        var code = await RequestShortCodeAsync();
        for (var i = 0; i < 5; i++) await SaveAddressAsync("000000");
        await SaveAddressAsync(code);
        await SaveAddressAsync("");
        Assert.Empty(_api.WithdrawalAddresses);

        await SaveAddressAsync(await RequestShortCodeAsync());
        Assert.Single(_api.WithdrawalAddresses);
    }

    // ---- Logging in ---------------------------------------------------------------------------

    [Fact]
    public async Task GuessingThePassword_IsStoppedForThatAddressOnly()
    {
        for (var i = 0; i < 10; i++) await _api.LoginAsync("maria", $"mala-{i}", "203.0.113.5");

        var attacker = await _api.LoginAsync("maria", AccountApi.Password, "203.0.113.5");
        var owner = await _api.LoginAsync("maria", AccountApi.Password, "198.51.100.20");
        var neighbour = await _api.LoginAsync("pedro", "Pedro#2026", "203.0.113.5");

        Assert.False((bool)attacker["success"]!);
        Assert.Contains("15 minutos", (string)attacker["message"]!);
        Assert.True((bool)owner["success"]!);
        Assert.True((bool)neighbour["success"]!);
    }

    [Fact]
    public async Task GuessingThePassword_FromManyAddressesIsStoppedToo()
    {
        for (var i = 0; i < 100; i++) await _api.LoginAsync("maria", $"mala-{i}", $"203.0.113.{i}");

        Assert.False((bool)(await _api.LoginAsync("maria", AccountApi.Password, "198.51.100.20"))["success"]!);

        _api.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password, "198.51.100.20"))["success"]!);
    }

    /// <summary>Without the address of the caller everyone looks the same, so only the high limit applies.</summary>
    [Fact]
    public async Task UnknownAddress_DoesNotLockTheOwnerOutAfterAFewMistakes()
    {
        for (var i = 0; i < 20; i++) await _api.LoginAsync("maria", $"mala-{i}");

        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password))["success"]!);
    }

    [Fact]
    public async Task GuessingTheAdministratorPassword_IsStopped()
    {
        for (var i = 0; i < 10; i++) await _api.LoginAsync("admin", $"mala-{i}", "203.0.113.5");

        Assert.False((bool)(await _api.LoginAsync("admin", "Admin#2026", "203.0.113.5"))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("admin", "Admin#2026", "198.51.100.20"))["success"]!);
    }

    /// <summary>Those who sign in with Google may not have one.</summary>
    [Fact]
    public async Task AccountWithoutPassword_IsNotOpenedWithAny()
    {
        _api.MasterPassword = "Maestra#2026";
        _api.Maria.Password = null;

        Assert.False((bool)(await _api.LoginAsync("maria", "Maestra#2026"))["success"]!);
        Assert.False((bool)(await _api.LoginAsync("maria", ""))["success"]!);
    }

    [Fact]
    public async Task CopiesOfTheService_CountTogether()
    {
        var counter = new MemoryAttemptCounter(new Clock());
        AccountApi[] copies = [new() { Counter = counter }, new() { Counter = counter }];
        await Task.WhenAll(copies.Select(copy => copy.InitializeAsync()));
        try
        {
            var evaluated = 0;
            for (var i = 0; i < 150; i++)
                if (!IsBlocked(await copies[i % 2].LoginAsync("maria", $"mala-{i}"))) evaluated++;

            Assert.Equal(100, evaluated);
        }
        finally
        {
            await Task.WhenAll(copies.Select(copy => copy.DisposeAsync()));
        }
    }

    [Fact]
    public async Task AttemptsAtTheSameTime_CountOneByOne()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 300).Select(i => _api.LoginAsync("maria", $"mala-{i}")));

        Assert.Equal(100, answers.Count(answer => !IsBlocked(answer)));
    }

    /// <summary>Nobody should be able to keep the owner out by failing on purpose.</summary>
    [Fact]
    public async Task OwnerInAUsualPlace_GetsInWhileSomeoneElseIsGuessing()
    {
        await _api.LoginAsync("maria", AccountApi.Password, ipAddress: "198.51.100.20");
        for (var i = 0; i < 100; i++) await _api.LoginAsync("maria", $"mala-{i}", ipAddress: "203.0.113.5");

        Assert.True(IsBlocked(await _api.LoginAsync("maria", AccountApi.Password, ipAddress: "203.0.113.5")));
        Assert.True(IsBlocked(await _api.LoginAsync("maria", AccountApi.Password)));
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password, ipAddress: "198.51.100.20"))["success"]!);
    }

    [Fact]
    public async Task UsualPlace_IsNotAnUnlimitedOne()
    {
        await _api.LoginAsync("maria", AccountApi.Password, ipAddress: "198.51.100.20");
        for (var i = 0; i < 110; i++) await _api.LoginAsync("maria", $"mala-{i}", ipAddress: "198.51.100.20");

        Assert.True(IsBlocked(await _api.LoginAsync("maria", AccountApi.Password, ipAddress: "198.51.100.20")));
    }

    /// <summary>The place counts for the account that used it, not for any other.</summary>
    [Fact]
    public async Task UsualPlaceOfSomeoneElse_DoesNotHelp()
    {
        await _api.LoginAsync("pedro", "Pedro#2026", ipAddress: "203.0.113.5");
        for (var i = 0; i < 100; i++) await _api.LoginAsync("maria", $"mala-{i}", ipAddress: "203.0.113.5");

        Assert.True(IsBlocked(await _api.LoginAsync("maria", AccountApi.Password, ipAddress: "203.0.113.5")));
    }

    /// <summary>One common password against many accounts never fails twice on the same one.</summary>
    [Fact]
    public async Task SamePasswordOnManyAccounts_IsStopped()
    {
        for (var i = 0; i < 30; i++) _api.Affiliates.Rows.Add(AccountApi.NewAffiliate(100 + i, $"u{i}", $"Clave#{i}"));
        _api.Affiliates.Rows.Add(AccountApi.NewAffiliate(200, "lucia", "Comun#2026"));
        await _api.LoginAsync("lucia", "Comun#2026", ipAddress: "198.51.100.20");

        for (var i = 0; i < 30; i++) await _api.LoginAsync($"u{i}", "Comun#2026", $"203.0.113.{i}");

        Assert.True(IsBlocked(await _api.LoginAsync("lucia", "Comun#2026", "203.0.113.99", "203.0.113.99")));
        // Whoever really has that password gets in from where they always do, and the rest notice nothing.
        Assert.True((bool)(await _api.LoginAsync("lucia", "Comun#2026", ipAddress: "198.51.100.20"))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("u3", "Clave#3"))["success"]!);

        _api.Clock.Advance(TimeSpan.FromHours(25));
        Assert.True((bool)(await _api.LoginAsync("lucia", "Comun#2026"))["success"]!);
    }

    [Fact]
    public async Task SamePassword_CountsOncePerAccountAndOnlyWhenItFails()
    {
        for (var i = 0; i < 30; i++) _api.Affiliates.Rows.Add(AccountApi.NewAffiliate(100 + i, $"u{i}", "Comun#2026"));
        for (var i = 0; i < 30; i++) await _api.LoginAsync("maria", "Comun#2026");

        for (var i = 0; i < 30; i++) Assert.True((bool)(await _api.LoginAsync($"u{i}", "Comun#2026"))["success"]!);
    }

    [Fact]
    public async Task MasterPassword_StillOpensTheAccounts()
    {
        _api.MasterPassword = "Maestra#2026";

        for (var i = 0; i < 150; i++) Assert.True((bool)(await _api.LoginAsync("maria", "Maestra#2026"))["success"]!);
    }

    /// <summary>It is the same for all of them, so spreading the attempts must not give any more.</summary>
    [Fact]
    public async Task GuessingTheMasterPassword_OverManyAccountsIsStopped()
    {
        _api.MasterPassword = "Maestra#2026";
        for (var i = 0; i < 25; i++) _api.Affiliates.Rows.Add(AccountApi.NewAffiliate(100 + i, $"u{i}", $"Clave#{i}"));

        for (var i = 0; i < 100; i++) await _api.LoginAsync($"u{i % 25}", $"mala-{i}");

        Assert.False((bool)(await _api.LoginAsync("maria", "Maestra#2026"))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("u3", "Clave#3"))["success"]!);

        _api.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.True((bool)(await _api.LoginAsync("maria", "Maestra#2026"))["success"]!);
    }

    [Fact]
    public async Task RecoveringThePassword_EndsTheBlock()
    {
        for (var i = 0; i < 100; i++) await _api.LoginAsync("maria", $"mala-{i}");
        await ResetAsync(await RequestRecoveryAsync());

        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.NewPassword))["success"]!);
    }

    [Fact]
    public async Task StolenPanelSession_CannotGuessTheCurrentPassword()
    {
        for (var i = 0; i < 10; i++) await ChangePanelPasswordAsync($"mala-{i}");

        Assert.False((bool)(await ChangePanelPasswordAsync("Admin#2026"))["success"]!);

        _api.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.True((bool)(await ChangePanelPasswordAsync("Admin#2026"))["success"]!);
    }

    /// <summary>Anyone can fill that header in unless the network in front of the service does it.</summary>
    [Fact]
    public async Task AddressNobodyVouchesFor_IsNotUsed()
    {
        var api = new AccountApi { CallerAddressHeader = null };
        await api.InitializeAsync();
        try
        {
            for (var i = 0; i < 20; i++) await api.LoginAsync("maria", $"mala-{i}", "203.0.113.5");

            Assert.True((bool)(await api.LoginAsync("maria", AccountApi.Password, "203.0.113.5"))["success"]!);
        }
        finally
        {
            await api.DisposeAsync();
        }
    }

    /// <summary>Anyone can sign up with a free name, and only the affiliates are checked for that.</summary>
    [Fact]
    public async Task AffiliateNamedLikeAnAdministrator_DoesNotKeepThemOut()
    {
        _api.Affiliates.Rows.Add(AccountApi.NewAffiliate(11, "admin", "Intruso#2026"));

        var login = await _api.LoginAsync("admin", "Admin#2026");

        Assert.True((bool)login["success"]!);
        Assert.Equal("Administrador", (string?)login["data"]!["rol_name"]);
    }

    // ---- The profile, once inside --------------------------------------------------------------

    /// <summary>Whoever controls the address controls the account: the recovery link goes there.</summary>
    /// <summary>
    /// The webs send back the whole affiliate they keep in the browser, for example to accept the terms.
    /// If the email changed in the meantime that copy brings the old one, and the rest must still be saved.
    /// </summary>
    [Fact]
    public async Task EmailWithoutPassword_IsKeptAndTheRestIsSaved()
    {
        var session = _api.SessionOf(_api.Maria);

        for (var i = 0; i < 12; i++)
            Assert.True((bool)(await UpdateAsync(
                new { email = "maria.antes@example.com", termsConditions = true, phone = $"{i}" }, session))["success"]!);

        Assert.Equal(("maria@example.com", true, "11"), (_api.Maria.Email, _api.Maria.TermsConditions, _api.Maria.Phone));

        // Sending no password is not a failed attempt: the owner can still change it.
        await UpdateAsync(new { email = "maria.nueva@example.com", current_password = AccountApi.Password }, session);
        Assert.Equal("maria.nueva@example.com", _api.Maria.Email);
    }

    [Fact]
    public async Task Affiliate_NeedsTheirPasswordToChangeTheirEmail()
    {
        var session = _api.SessionOf(_api.Maria);

        var wrong = await UpdateAsync(
            new { email = "ladron@example.com", name = "Otro", current_password = "mala" }, session);
        Assert.False((bool)wrong["success"]!);
        Assert.Equal("maria@example.com", _api.Maria.Email);
        Assert.Equal("Nombre", _api.Maria.Name);

        var right = await UpdateAsync(
            new { email = "maria.nueva@example.com", current_password = AccountApi.Password }, session);
        Assert.True((bool)right["success"]!);
        Assert.Equal("maria.nueva@example.com", _api.Maria.Email);
    }

    /// <summary>"Mi perfil" and the terms and conditions send the address along even when it did not change.</summary>
    [Fact]
    public async Task Affiliate_SavesTheRestOfTheProfileWithoutThePassword()
    {
        var saved = await UpdateAsync(
            new { email = "Maria@example.com", user_name = "maria", phone = "777", status = 1, termsConditions = true },
            _api.SessionOf(_api.Maria));

        Assert.True((bool)saved["success"]!);
        Assert.Equal("777", _api.Maria.Phone);
        Assert.True(_api.Maria.TermsConditions);
    }

    [Fact]
    public async Task Affiliate_CannotGiveThemselvesWhatTheAdministrationDecides()
    {
        var suspended = _api.Maria;
        suspended.Status = 0;

        await UpdateAsync(new { status = 1, sponsor = 99, user_name = "otra" }, _api.SessionOf(suspended));

        Assert.Equal((0, 3, "maria"), (_api.Maria.Status, _api.Maria.Sponsor, _api.Maria.Username));
    }

    [Fact]
    public async Task Administrator_KeepsEditingEverythingWithoutThePasswordOfTheAffiliate()
    {
        var saved = await UpdateAsync(
            new { email = "nueva@example.com", user_name = "maria2", status = 0, sponsor = 5 }, _api.AdminSession());

        Assert.True((bool)saved["success"]!);
        Assert.Equal(("nueva@example.com", "maria2", (short)0, 5),
            (_api.Maria.Email, _api.Maria.Username, _api.Maria.Status, _api.Maria.Sponsor));
    }

    /// <summary>Transfers and logins look people up by these, so two accounts cannot share them.</summary>
    [Theory]
    [InlineData("email", "PEDRO@example.com")]
    [InlineData("user_name", "Pedro")]
    public async Task NobodyCanTakeTheNameOrTheEmailOfAnotherAccount(string field, string value)
    {
        var body = new JObject { [field] = value, ["current_password"] = AccountApi.Password };

        Assert.False((bool)(await UpdateAsync(body, _api.AdminSession()))["success"]!);
        await UpdateAsync(body, _api.SessionOf(_api.Maria));

        Assert.Equal(("maria", "maria@example.com"), (_api.Maria.Username, _api.Maria.Email));
    }

    [Fact]
    public async Task ChangingThePassword_TellsTheOwner()
    {
        var changed = await ChangePasswordAsync(AccountApi.Password);

        Assert.True((bool)changed["success"]!);
        var email = Assert.Single(_api.Emails);
        Assert.Equal(("password_change_confirmation", "maria@example.com"), (email.TemplateKey, email.ToEmail));
    }

    [Fact]
    public async Task StolenSession_CannotGuessTheCurrentPassword()
    {
        for (var i = 0; i < 10; i++) await ChangePasswordAsync($"mala-{i}");

        Assert.False((bool)(await ChangePasswordAsync(AccountApi.Password))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("maria", AccountApi.Password))["success"]!);
    }

    /// <summary>Open to anyone: the sign-up page shows who invites. Only what the pages display.</summary>
    [Fact]
    public async Task ProfileByUserName_ShowsOnlyWhatThePagesDisplay()
    {
        var profile = (JObject)(await _api.SendAsync("GET", "useraffiliateinfo/get_user_username/maria"))["data"]!;

        Assert.Equal(
            [
                "activation_date", "external_grading_before_id", "id", "image_profile_url", "last_name",
                "name", "phone", "side", "status", "user_name",
            ],
            profile.Properties().Select(property => property.Name).Order());
        Assert.Equal((9, "maria", "Nombre", "Apellido", "555"), ((int)profile["id"]!, (string)profile["user_name"]!,
            (string)profile["name"]!, (string)profile["last_name"]!, (string)profile["phone"]!));
    }

    // --------------------------------------------------------------------------------------------

    private async Task<string> RequestRecoveryAsync()
    {
        await _api.SendAsync("POST", "useraffiliateinfo/sendEmailToChangePassword", "maria@example.com");
        return _api.MailedCode("password_recovery");
    }

    private async Task<string> RequestShortCodeAsync()
    {
        await _api.SendAsync("POST", "useraffiliateinfo/generateVerificationCode/9?checkDate=false");
        return _api.MailedCode("verification_code");
    }

    private Task<JObject> OpenAsync(string code)
        => _api.SendAsync("GET", $"useraffiliateinfo/getAffiliateByVerificationCode/{code}");

    private static bool IsBlocked(JObject login)
        => !(bool)login["success"]! && ((string)login["message"]!).Contains("15 minutos");

    private Task<JObject> ChangePanelPasswordAsync(string password)
        => _api.SendAsync("PUT", "user/update_password_user/1", new { password, new_password = "Admin#2027-nueva" });

    private Task<JObject> ResetAsync(string code, string password = AccountApi.NewPassword)
        => _api.SendAsync("POST", "useraffiliateinfo/resetPassword", new { verificationCode = code, password });

    private async Task AssertDoesNotResetAsync(string code)
    {
        var before = _api.Maria.Password;
        Assert.False((bool)(await ResetAsync(code))["success"]!);
        Assert.Equal(before, _api.Maria.Password);
    }

    private async Task<bool> ValidateAsync(string code, string password)
        => (bool)(await _api.SendAsync(
            "POST", "useraffiliateinfo/validationCode", new { userId = 9, code, password }))["success"]!;

    private Task<JObject> SaveAddressAsync(string code)
        => _api.SendAsync("POST", "affiliateBtc", new
        {
            affiliateId = 9, password = AccountApi.Password, verificationCode = code, bscAddress = "0xabc",
        });

    private Task<JObject> UpdateAsync(object body, string session)
        => _api.SendAsync("PUT", "useraffiliateinfo/9", body, session);

    private Task<JObject> ChangePasswordAsync(string current)
        => _api.SendAsync("PUT", "useraffiliateinfo/update_password_user/9",
            new { password = current, new_password = AccountApi.NewPassword }, _api.SessionOf(_api.Maria));
}
