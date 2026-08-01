using System;
using System.IO;
using System.Linq;
	using System.Reflection;
using System.Text.Json;
using Xunit;

namespace DaFangYue.Tests;

public sealed class UnattendedLoginP0Tests
{
    [Fact]
    public void AutomationBlock_IsBoundedAndClearsAtCooldown()
    {
        var observed = new DateTime(2026, 7, 16, 10, 0, 0, DateTimeKind.Local);
        var account = new AccountInfo();

        account.MarkAutoLoginBlocked("automation_blocked:captcha", observed, TimeSpan.FromHours(2));

        Assert.Equal(observed, account.AutoLoginBlockedAt);
        Assert.Equal(observed.AddHours(2), account.AutoLoginCooldownUntil);
        Assert.True(account.ShouldSkipAutoLogin(observed.AddMinutes(119)));
        Assert.False(account.ShouldSkipAutoLogin(observed.AddHours(2)));
        Assert.True(account.ClearExpiredAutoLoginBlock(observed.AddHours(2)));
        Assert.False(account.IsAutoLoginBlocked);
        Assert.Equal("", account.AutoLoginBlockedReason);
        Assert.Null(account.AutoLoginBlockedAt);
        Assert.Null(account.AutoLoginCooldownUntil);
    }

    [Fact]
	public void AutomationBlock_DoesNotShareVideoQuotaDayBoundary()
    {
        var observed = new DateTime(2026, 7, 16, 23, 30, 0, DateTimeKind.Local);
        var account = new AccountInfo();

        account.MarkAutoLoginBlocked("automation_blocked:2fa", observed, TimeSpan.FromHours(6));

		Assert.Equal(observed.AddHours(6), account.AutoLoginCooldownUntil);
		Assert.True(account.ShouldSkipAutoLogin(observed.Date.AddDays(1)));
		Assert.False(account.ShouldSkipAutoLogin(observed.AddHours(6)));
    }

    [Fact]
    public void LegacyReasonOnlyBlock_IsMigratedToBoundedCooldown()
    {
        var now = new DateTime(2026, 7, 16, 14, 0, 0, DateTimeKind.Local);
        var account = new AccountInfo { AutoLoginBlockedReason = "google_challenge" };

        Assert.True(account.ClearExpiredAutoLoginBlock(now));
        Assert.Equal(now, account.AutoLoginBlockedAt);
        Assert.Equal(now.AddHours(2), account.AutoLoginCooldownUntil);
        Assert.True(account.ShouldSkipAutoLogin(now.AddMinutes(1)));
    }

    [Fact]
    public void AutomationBlockTiming_IsPersisted()
    {
        var observed = new DateTime(2026, 7, 16, 21, 0, 0, DateTimeKind.Local);
        var account = new AccountInfo();
        account.MarkAutoLoginBlocked("automation_blocked", observed);

        var json = JsonSerializer.Serialize(account);
        var restored = JsonSerializer.Deserialize<AccountInfo>(json)!;

        Assert.Equal(observed, restored.AutoLoginBlockedAt);
        Assert.Equal(observed.AddHours(2), restored.AutoLoginCooldownUntil);
        Assert.True(restored.ShouldSkipAutoLogin(observed.AddMinutes(30)));
    }

    [Fact]
    public void OneClickImport_DoesNotRunTheLegacyChallengeClicker()
    {
        var source = ReadSource("DaFangYue", "MainWindow.cs");
        var start = source.IndexOf("internal async Task<BatchLoginSummary> BatchLoginImportedAccountsAsync", StringComparison.Ordinal);
        var end = source.IndexOf("public async Task<bool> AttemptAutoLoginAsync", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var batch = source.Substring(start, end - start);
        Assert.DoesNotContain("ContinueAutoLoginChallengesAsync(core)", batch);
        Assert.Contains("AttemptAutoLoginAsync(core, account)", batch);
        Assert.Contains("VerifyFreshDolaSessionAsync(account)", batch);
    }

    [Fact]
    public void OneClickImport_ReusesStrictBatchResultAndRepaintsCards()
    {
        var source = ReadSource("DaFangYue", "MainWindow.cs");
        var start = source.IndexOf("var login = await BatchLoginImportedAccountsAsync", StringComparison.Ordinal);
        var end = source.IndexOf("finally", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var completion = source.Substring(start, end - start);
        Assert.Contains("var confirmedOnline = login.LoginSucceeded;", completion);
        Assert.Contains("RefreshAccountCards();", completion);
        Assert.DoesNotContain("RefreshSessionAsync(refreshBody)", completion);
    }

    [Fact]
    public void GoogleEntry_IsLocatedByDomAndActivatedOnceByCdp()
    {
        var source = ReadSource("DaFangYue", "DolaGoogleAutoLogin.cs");
        var start = source.IndexOf("private async Task<bool> ClickGoogleIconAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task LogDolaLoginCandidatesAsync", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var clicker = source.Substring(start, end - start);
        Assert.Contains("const locate =", clicker);
        Assert.DoesNotContain("el.dispatchEvent", clicker);
        Assert.DoesNotContain("el.click()", clicker);
        Assert.Equal(1, CountOccurrences(clicker, "DispatchDevToolsMouseClickAsync(cwv"));
        Assert.DoesNotContain("hit.click()", source);
		Assert.Contains("IsDolaHostUrl(cwv.Source", clicker);
		Assert.Contains("loginSurfaceOf", clicker);
		Assert.Contains("providerLinkAllowed", clicker);
		Assert.Contains("support\\.google", clicker);
    }

    [Fact]
    public void FilledGoogleIdentifierPage_RetriesNextWhileWaitingForPassword()
    {
        var source = ReadSource("DaFangYue", "DolaGoogleAutoLogin.cs");
        var start = source.IndexOf("private async Task<bool> FillPasswordInputWithCdpAsync", StringComparison.Ordinal);
        var end = source.IndexOf("public static bool IsGoogleOAuthContinuationUrl", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var passwordWait = source.Substring(start, end - start);
        Assert.Contains("const email = Array.from(document.querySelectorAll('input[type=email], input[name=identifier], input#identifierId')).find(vis);", passwordWait);
        Assert.Contains("#identifierNext button, #identifierNext [role=button]", passwordWait);
        Assert.Contains("if (attempt is 2 or 5 or 8)", passwordWait);
        Assert.Contains("await DispatchDevToolsMouseClickAsync(cwv, next.X, next.Y);", passwordWait);
        Assert.Contains("identifier_next_retry=", passwordWait);

        var passwordProbe = passwordWait.IndexOf("GetPointFromScriptAsync(cwv, script)", StringComparison.Ordinal);
        var retryGate = passwordWait.IndexOf("if (attempt is 2 or 5 or 8)", StringComparison.Ordinal);
        var retryClick = passwordWait.IndexOf("DispatchDevToolsMouseClickAsync(cwv, next.X, next.Y)", StringComparison.Ordinal);
        Assert.True(passwordProbe >= 0 && retryGate > passwordProbe && retryClick > retryGate);
    }

    [Fact]
    public void WorkspaceWelcome_HiddenCredentialDoesNotSuppressVisibleUnderstandAction()
    {
        var source = ReadSource("DaFangYue", "DolaGoogleAutoLogin.cs");
        var start = source.IndexOf("protected virtual async Task<bool> HandleGoogleContinueOrTermsAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private static bool IsDolaHostUrl", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var continuation = source.Substring(start, end - start);
        Assert.Contains("const visibleCredential = Array.from(document.querySelectorAll", continuation);
        Assert.Contains(".some(vis);", continuation);
        Assert.Contains("if (visibleCredential) return JSON.stringify({ clicked: false, reason: 'credential_page' });", continuation);
        Assert.Contains("const isUnderstand = t =>", continuation);
        Assert.Contains("I understand", continuation);
        Assert.Contains("我了解", continuation);

        var visibleCredential = continuation.IndexOf("const visibleCredential", StringComparison.Ordinal);
        var credentialGuard = continuation.IndexOf("if (visibleCredential)", visibleCredential, StringComparison.Ordinal);
        var understandAction = continuation.IndexOf("const isUnderstand = t =>", credentialGuard, StringComparison.Ordinal);
        Assert.True(visibleCredential >= 0 && credentialGuard > visibleCredential && understandAction > credentialGuard);
        Assert.DoesNotContain("document.querySelector('input[type=email], input[name=identifier], input#identifierId, input[type=password], input[name=Passwd]')", continuation);
    }

	[Theory]
	[InlineData("https://www.dola.com/chat/", true)]
	[InlineData("https://dola.com/auth/callback", true)]
	[InlineData("https://support.google.com/accounts/answer/181692?hl=zh-CN", false)]
	[InlineData("https://accounts.google.com/signin", false)]
	public void GoogleEntryHostGuard_OnlyAllowsDola(string url, bool expected)
	{
		var source = ReadSource("DaFangYue", "DolaGoogleAutoLogin.cs");
		Assert.Contains("private static bool IsDolaHostUrl", source);
		var uri = new Uri(url);
		var actual = uri.IdnHost.Equals("dola.com", StringComparison.OrdinalIgnoreCase)
			|| uri.IdnHost.EndsWith(".dola.com", StringComparison.OrdinalIgnoreCase);
		Assert.Equal(expected, actual);
	}

	[Theory]
	[InlineData("https://www.dola.com/chat/", "", true)]
	[InlineData("https://www.dola.com/chat/", "https://www.dola.com/auth/google", true)]
	[InlineData("https://www.dola.com/chat/", "https://accounts.google.com/o/oauth2/auth", true)]
	[InlineData("https://www.dola.com/chat/", "https://support.google.com/accounts/answer/181692?hl=zh-CN", false)]
	[InlineData("https://support.google.com/accounts/answer/181692", "", false)]
	public void GoogleEntryCandidate_DoubleGuardRejectsSupportLinks(string currentUrl, string href, bool expected)
	{
		var method = typeof(DolaGoogleAutoLogin).GetMethod(
			"IsAllowedGoogleEntryCandidate",
			BindingFlags.NonPublic | BindingFlags.Static);
		Assert.NotNull(method);
		Assert.Equal(expected, (bool)method!.Invoke(null, new object[] { currentUrl, href })!);
	}

	[Fact]
	public void CallbackAuditUrl_RemovesTokenBearingQueryAndFragment()
	{
		var method = typeof(DolaGoogleAutoLogin).GetMethod(
			"SanitizeAuditUrl",
			BindingFlags.NonPublic | BindingFlags.Static);
		Assert.NotNull(method);
		var value = (string)method!.Invoke(null, new object[]
		{
			"https://www.dola.com/auth/callback?code=secret#access_token=secret-token"
		})!;
		Assert.Equal("https://www.dola.com/auth/callback", value.TrimEnd('/'));
		Assert.DoesNotContain("secret", value, StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[InlineData("https://accounts.google.com/v3/signin/speedbump/workspacetermsofservice?state=secret#token=secret-token", "https://accounts.google.com/v3/signin/speedbump/workspacetermsofservice")]
	[InlineData("https://workspace.google.com/terms?continue=secret#token=secret-token", "https://workspace.google.com/terms")]
	public void GoogleAuditUrl_RemovesOAuthQueryAndFragment(string url, string expected)
	{
		var method = typeof(DolaGoogleAutoLogin).GetMethod(
			"SanitizeAuditUrl",
			BindingFlags.NonPublic | BindingFlags.Static);
		Assert.NotNull(method);
		var value = (string)method!.Invoke(null, new object[] { url })!;
		Assert.Equal(expected, value.TrimEnd('/'));
		Assert.DoesNotContain("secret", value, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void GoogleForwardConsent_AllowsOnlyTwoBoundedRetriesWhileUnderstandRemainsOneShot()
	{
		var source = ReadSource("DaFangYue", "DolaGoogleAutoLogin.cs");
		var start = source.IndexOf("var duplicateScript = $@\"(function()", StringComparison.Ordinal);
		var end = source.IndexOf("await DispatchDevToolsMouseClickAsync(cwv, x, y);", start, StringComparison.Ordinal);
		Assert.True(start >= 0 && end > start);

		var section = source.Substring(start, end - start);
		Assert.Contains("old.count >= 3", section);
		Assert.Contains("now - old.lastAt < 2000", section);
		Assert.Contains("if ({isUnderstandJson}", section);
		Assert.Contains("old.count += 1", section);
	}

    [Fact]
    public void ApiChecksFreshStrictSessionBeforeSkippingPersistedBlock()
    {
        var source = ReadSource("DaFangYue", "ApiServer.cs");
        var start = source.IndexOf("RunWithMaintenanceBrowserAsync<object>", StringComparison.Ordinal);
        var end = source.IndexOf("var autoLogin = new DolaGoogleAutoLogin", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var section = source.Substring(start, end - start);
        var strict = section.IndexOf("CheckRealDolaLoggedInAsync(core)", StringComparison.Ordinal);
		var alreadyLoggedIn = section.IndexOf("final_status = \"already_logged_in\"", StringComparison.Ordinal);
        var blocked = section.IndexOf("account.IsAutoLoginBlocked", StringComparison.Ordinal);
		Assert.True(strict >= 0 && alreadyLoggedIn > strict && blocked > alreadyLoggedIn);
    }

	[Fact]
	public void Api_DoesNotPersistLoggedInBeforeFreshProfileConfirmation()
	{
		var source = ReadSource("DaFangYue", "ApiServer.cs");
		var start = source.IndexOf("var realLoginStatus = await CheckRealDolaLoggedInAsync(core)", StringComparison.Ordinal);
		var fresh = source.IndexOf("if (((dynamic)inWindowResult).dola_logged_in_confirmed == true)", start, StringComparison.Ordinal);
		Assert.True(start >= 0 && fresh > start);

		var inWindow = source.Substring(start, fresh - start);
		Assert.DoesNotContain("account.LoginState = AccountLoginState.LoggedIn;", inWindow);

		var freshEnd = source.IndexOf("else\n                    {\n                        results.Add(inWindowResult);", fresh, StringComparison.Ordinal);
		Assert.True(freshEnd > fresh);
		var freshCommit = source.Substring(fresh, freshEnd - fresh);
		Assert.Contains("if (freshConfirmed)", freshCommit);
		Assert.Contains("account.MarkLoginVerified(DateTime.Now);", freshCommit);
	}

    private static int CountOccurrences(string value, string needle)
    {
        var count = 0;
        for (var index = 0; (index = value.IndexOf(needle, index, StringComparison.Ordinal)) >= 0; index += needle.Length)
            count++;
        return count;
    }

    private static string ReadSource(params string[] parts)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var sourceRoot = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(sourceRoot, "MainWindow.xaml")))
                return File.ReadAllText(Path.Combine(new[] { sourceRoot }.Concat(parts).ToArray()));
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate manager source root.");
    }
}
