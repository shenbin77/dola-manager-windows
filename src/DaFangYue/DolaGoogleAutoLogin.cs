using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

public class DolaGoogleAutoLogin
{
	public sealed class LoginAuditResult
	{
		public string AccountId { get; set; } = "";
		public string AccountName { get; set; } = "";
		public bool EmailEntered { get; set; }
		public bool PasswordEntered { get; set; }
		public bool RecoveryEntered { get; set; }
		public bool AgeConfirmed { get; set; }
		public bool DolaLoggedInConfirmed { get; set; }
		public string FailStage { get; set; } = "";
		private string _lastUrl = "";
		public string LastUrl
		{
			get => _lastUrl;
			set => _lastUrl = DolaGoogleAutoLogin.SanitizeAuditUrl(value ?? "");
		}
		public string LastChallengeText { get; set; } = "";
		public string ScreenshotPath { get; set; } = "";
		public string FinalStatus { get; set; } = "unknown";
		public string Timestamp { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
	}

	public enum LoginStage
	{
		EmailPage, PasswordPage, RecoveryEmailChallenge, AgeDialog, DolaLoggedIn, UnknownChallenge
	}

	public enum DolaOAuthResumeStatus
	{
		Continue,
		StrictlyLoggedIn,
		BlockedByGoogleChallenge,
		TimedOut,
		SecondOAuthStarted
	}

	public async Task<LoginAuditResult> AttemptLoginAsync(AccountInfo account, CoreWebView2 cwv)
	{
		var r = new LoginAuditResult { AccountId = account.Id, AccountName = account.Name, LastUrl = cwv.Source ?? "" };
		try
		{
			// Segment 0: short-circuit on already-logged-in accounts.
			if (account.Type == AccountType.Dola && await VerifyDolaLoggedInAsync(cwv))
			{
				r.DolaLoggedInConfirmed = true;
				r.FinalStatus = "already_logged_in";
				r.LastUrl = cwv.Source ?? "";
				return r;
			}

			if (account.Type == AccountType.Dola)
				App.LogMessage("AutoLogin", $"[{account.Id}] 未确认 DOLA 登录，保留现有 Cookie/Profile，先尝试续接 Google OAuth");

			// Segment 1: navigate to login surface and resume a Google entry click.
			await EnsureOnLoginPageAsync(cwv, account.Type);
			await Task.Delay(2000);

			var startUrl = cwv.Source ?? "";
			if (account.Type == AccountType.Dola && IsDolaOAuthCallbackUrl(startUrl))
				return await CompleteDolaCallbackAsync(r, cwv, account.Id);

			if (account.Type == AccountType.Dola && !IsGoogleOAuthContinuationUrl(startUrl))
			{
				if (await VerifyDolaLoggedInAsync(cwv))
				{
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "logged_in";
					r.LastUrl = cwv.Source ?? "";
					return r;
				}
				var resumed = await ResumeDolaGoogleLoginAsync(cwv);
				startUrl = cwv.Source ?? "";
				if (await VerifyDolaLoggedInAsync(cwv))
				{
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "logged_in";
					r.LastUrl = startUrl;
					return r;
				}
				if (!resumed || !IsGoogleOAuthContinuationUrl(startUrl))
				{
					var blockingText = await CapturePageTextAsync(cwv);
					if (IsBlockingGoogleChallengeText(blockingText))
						return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
					App.LogMessage("AutoLogin.StorageProtected", $"[{account.Id}] OAuth 续接失败；保留全部 DOLA Cookie/Profile，不执行自动清理");
					r.LastUrl = startUrl;
					r.FailStage = "dola_dialog";
					r.FinalStatus = "unknown_challenge";
					r.ScreenshotPath = await CaptureScreenshotAsync(cwv, account.Id);
					r.LastChallengeText = await CapturePageTextAsync(cwv);
					return r;
				}
			}

			// Segment 2: first-leg Google OAuth (email → password → challenge → terms).
			r.EmailEntered = await FillEmailInputWithCdpAsync(cwv, account);
			if (!r.EmailEntered && account.Type == AccountType.Dola)
			{
				for (var i = 0; i < 6; i++)
				{
					var handled = await HandleGoogleContinueOrTermsAsync(cwv);
					if (!handled) break;
					await Task.Delay(2500);
					if (await VerifyDolaLoggedInAsync(cwv))
					{
						r.DolaLoggedInConfirmed = true;
						r.FinalStatus = "success";
						r.LastUrl = cwv.Source ?? "";
						return r;
					}
					r.EmailEntered = await FillEmailInputWithCdpAsync(cwv, account);
					if (r.EmailEntered) break;
				}
			}
			r.LastUrl = SanitizeAuditUrl(cwv.Source ?? "");
			if (!r.EmailEntered)
			{
				if (await IsBlockingGoogleChallengeVisibleAsync(cwv))
					return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
				r.FailStage = "email";
				r.FinalStatus = "failed";
				return r;
			}

			if (IsDolaOAuthCallbackUrl(cwv.Source ?? "")
				|| await VerifyDolaLoggedInAsync(cwv))
			{
				return await SettleAfterFirstLegAsync(r, cwv, account.Id);
			}

			for (var i = 0; i < 6 && IsGoogleOAuthContinuationUrl(cwv.Source ?? ""); i++)
			{
				if (await IsBlockingGoogleChallengeVisibleAsync(cwv))
					return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
				var handled = await HandleGoogleContinueOrTermsAsync(cwv);
				if (!handled) break;
				await Task.Delay(2500);
				if (await VerifyDolaLoggedInAsync(cwv))
				{
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "success";
					r.LastUrl = cwv.Source ?? "";
					return r;
				}
				if (IsDolaOAuthCallbackUrl(cwv.Source ?? ""))
					return await SettleAfterFirstLegAsync(r, cwv, account.Id);
			}

			if (await VerifyDolaLoggedInAsync(cwv))
			{
				r.DolaLoggedInConfirmed = true;
				r.FinalStatus = "success";
				r.LastUrl = cwv.Source ?? "";
				return r;
			}
			if (await IsBlockingGoogleChallengeVisibleAsync(cwv))
				return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
			if (IsDolaOAuthCallbackUrl(cwv.Source ?? ""))
				return await SettleAfterFirstLegAsync(r, cwv, account.Id);

			await ClickNextButtonAsync(cwv);
			await Task.Delay(2500);
			if (await IsBlockingGoogleChallengeVisibleAsync(cwv))
				return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
			if (IsDolaOAuthCallbackUrl(cwv.Source ?? ""))
				return await SettleAfterFirstLegAsync(r, cwv, account.Id);
			if (await VerifyDolaLoggedInAsync(cwv))
			{
				r.DolaLoggedInConfirmed = true;
				r.FinalStatus = "success";
				r.LastUrl = cwv.Source ?? "";
				return r;
			}

			var pwd = DecryptPassword(account.EncryptedPassword);
			if (string.IsNullOrWhiteSpace(pwd))
			{
				r.FailStage = "password_missing";
				r.FinalStatus = "failed";
				return r;
			}

			r.PasswordEntered = await FillPasswordInputWithCdpAsync(cwv, pwd);
			r.LastUrl = cwv.Source ?? "";
			if (!r.PasswordEntered)
			{
				r.FailStage = "password";
				r.FinalStatus = "failed";
				r.ScreenshotPath = await CaptureScreenshotAsync(cwv, account.Id + "_password");
				r.LastChallengeText = await CapturePageTextAsync(cwv);
				return r;
			}

			await ClickNextButtonAsync(cwv);
			await Task.Delay(2500);

			// Segment 2b: walk first-leg settlement up to DOLA /auth/callback.
			for (var i = 0; i < 8; i++)
			{
				var url = cwv.Source ?? "";
				if (IsDolaOAuthCallbackUrl(url))
					return await SettleAfterFirstLegAsync(r, cwv, account.Id);
				if (await VerifyDolaLoggedInAsync(cwv))
				{
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "success";
					r.LastUrl = url;
					return r;
				}
				if (IsGoogleOAuthContinuationUrl(url))
				{
					if (await IsBlockingGoogleChallengeVisibleAsync(cwv))
						return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
					var handled = await HandleGoogleContinueOrTermsAsync(cwv);
					if (url.Contains("workspacetermsofservice", StringComparison.OrdinalIgnoreCase))
					{
						await Task.Delay(2500);
						continue;
					}
					if (!handled)
					{
						await Task.Delay(2500);
						continue;
					}
					var pageText = await CapturePageTextAsync(cwv);
					if (IsBlockingGoogleChallengeText(pageText))
						return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
					await Task.Delay(2500);
					continue;
				}
				var stage = await DetectLoginStageAsync(cwv, url);
				if (stage == LoginStage.RecoveryEmailChallenge)
				{
					App.LogMessage("AutoLogin", $"[{account.Id}] 辅助邮箱挑战");
					var rec = await FillRecoveryEmailAsync(cwv, account.RecoveryEmail);
					r.RecoveryEntered = rec.Success;
					r.LastChallengeText = rec.ChallengeText;
					if (!rec.Success)
					{
						r.FailStage = "recovery";
						r.FinalStatus = rec.IsUnknownChallenge ? "unknown_challenge" : "failed";
						r.LastUrl = url; r.ScreenshotPath = rec.ScreenshotPath;
						return r;
					}
					await ClickNextButtonAsync(cwv);
					await Task.Delay(2500);
					continue;
				}
				if (stage == LoginStage.PasswordPage)
				{
					await FillPasswordInputWithCdpAsync(cwv, pwd);
					await ClickNextButtonAsync(cwv);
					await Task.Delay(2500);
					continue;
				}
				if (stage == LoginStage.EmailPage)
				{
					await FillEmailInputWithCdpAsync(cwv, account);
					await ClickNextButtonAsync(cwv);
					await Task.Delay(2500);
					continue;
				}
				if (await VerifyDolaLoggedInAsync(cwv))
				{
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "success";
					r.LastUrl = url;
					return r;
				}
				await Task.Delay(2000);
			}

			// Segment 3: hand off to the bounded second-OAuth settlement loop.
			// This replaces the previous 30-iteration manual loop and is the
			// ONLY place inside AttemptLoginAsync that may wait up to 75 s for
			// the second DOLA OAuth round-trip.
			var status = await CompleteSecondDolaOAuthAsync(cwv);
			r.LastUrl = SanitizeAuditUrl(cwv.Source ?? "");
			switch (status)
			{
				case DolaOAuthResumeStatus.StrictlyLoggedIn:
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "success";
					return r;
				case DolaOAuthResumeStatus.BlockedByGoogleChallenge:
					return await MarkBlockingGoogleChallengeAsync(r, cwv, account.Id);
				case DolaOAuthResumeStatus.TimedOut:
					r.FailStage = "second_oauth_timeout";
					r.FinalStatus = "second_oauth_timeout";
					r.LastChallengeText = await CapturePageTextAsync(cwv);
					r.ScreenshotPath = await CaptureScreenshotAsync(cwv, account.Id + "_second_oauth_timeout");
					return r;
				default:
					r.LastChallengeText = await CapturePageTextAsync(cwv);
					r.LastUrl = SanitizeAuditUrl(cwv.Source ?? "");
					r.FailStage = "second_oauth_inconclusive";
					r.FinalStatus = "second_oauth_inconclusive";
					return r;
			}
		}
		catch (Exception ex)
		{
			App.LogException("AutoLogin.Core", ex);
			r.FailStage = "exception";
			r.FinalStatus = "failed";
			r.LastChallengeText = ex.Message;
			return r;
		}
	}

	private async Task<LoginAuditResult> SettleAfterFirstLegAsync(LoginAuditResult r, CoreWebView2 cwv, string accountId)
	{
		var status = await CompleteSecondDolaOAuthAsync(cwv);
		r.LastUrl = SanitizeAuditUrl(cwv.Source ?? "");
		switch (status)
		{
			case DolaOAuthResumeStatus.StrictlyLoggedIn:
				if (await VerifyDolaLoggedInAsync(cwv))
				{
					r.DolaLoggedInConfirmed = true;
					r.FinalStatus = "success";
					return r;
				}
				r.DolaLoggedInConfirmed = false;
				r.FinalStatus = "partial";
				return r;
			case DolaOAuthResumeStatus.BlockedByGoogleChallenge:
				return await MarkBlockingGoogleChallengeAsync(r, cwv, accountId);
			case DolaOAuthResumeStatus.TimedOut:
				r.FailStage = "second_oauth_timeout";
				r.FinalStatus = "second_oauth_timeout";
				r.LastChallengeText = await CapturePageTextAsync(cwv);
				r.ScreenshotPath = await CaptureScreenshotAsync(cwv, accountId + "_second_oauth_timeout");
				return r;
			default:
				r.LastChallengeText = await CapturePageTextAsync(cwv);
				r.LastUrl = SanitizeAuditUrl(cwv.Source ?? "");
				r.FailStage = "second_oauth_inconclusive";
				r.FinalStatus = "second_oauth_inconclusive";
				return r;
		}
	}

	private static bool IsDolaLogoutUrl(string url) =>
		url.Contains("dola.com", StringComparison.OrdinalIgnoreCase) &&
		url.Contains("from_logout=1", StringComparison.OrdinalIgnoreCase);

	public static bool IsDolaOAuthCallbackUrl(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		return (uri.IdnHost.Equals("dola.com", StringComparison.OrdinalIgnoreCase)
				|| uri.IdnHost.EndsWith(".dola.com", StringComparison.OrdinalIgnoreCase))
			&& uri.AbsolutePath.Equals("/auth/callback", StringComparison.OrdinalIgnoreCase);
	}

	private async Task<LoginAuditResult> CompleteDolaCallbackAsync(LoginAuditResult result, CoreWebView2 cwv, string accountId)
	{
		for (var i = 0; i < 15; i++)
		{
			await Task.Delay(2000);
			if (await DismissDolaAgeDialogAsync(cwv))
			{
				result.AgeConfirmed = true;
				await Task.Delay(3000);
			}
			if (await VerifyDolaLoggedInAsync(cwv))
			{
				result.DolaLoggedInConfirmed = true;
				result.FinalStatus = "success";
				result.LastUrl = cwv.Source ?? "";
				return result;
			}
			if (!IsDolaOAuthCallbackUrl(cwv.Source ?? "")) break;
		}

		if (IsDolaOAuthCallbackUrl(cwv.Source ?? ""))
		{
			cwv.Navigate("https://www.dola.com/chat/?from_login=1");
			await Task.Delay(5000);
		}
		if (IsDolaLogoutUrl(cwv.Source ?? ""))
		{
			App.LogMessage("AutoLogin.StorageProtected", $"[{accountId}] callback 返回未登录页；保留全部 DOLA Cookie/Profile");
			result.LastUrl = cwv.Source ?? "";
			result.FailStage = "dola_logout_state_preserved";
			result.FinalStatus = "failed";
			return result;
		}
		for (var i = 0; i < 5; i++)
		{
			if (await VerifyDolaLoggedInAsync(cwv))
			{
				result.DolaLoggedInConfirmed = true;
				result.FinalStatus = "success";
				result.LastUrl = cwv.Source ?? "";
				return result;
			}
			await Task.Delay(2000);
		}
		result.LastUrl = cwv.Source ?? "";
		result.FailStage = "dola_callback";
		result.FinalStatus = "failed";
		result.ScreenshotPath = await CaptureScreenshotAsync(cwv, accountId);
		result.LastChallengeText = await CapturePageTextAsync(cwv);
		return result;
	}

	public static bool IsBlockingGoogleChallengeText(string? text)
	{
		if (string.IsNullOrWhiteSpace(text)) return false;
		return Regex.IsMatch(text,
			@"captcha|验证码|输入图片中的文字|verify it.?s you|suspicious|unusual traffic|两步验证|2-step|two-step|不符合.*两步验证政策|为了保护您的账号安全|无法登录|账号已被删除|deletedaccount|找不到您的 Google 账号|找不到您的 Google 帐号|couldn.?t find your google account",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	}

	public static bool ShouldWaitForOAuthSettlement(string? url, string? pageText)
	{
		var currentUrl = url ?? "";
		if (currentUrl.Contains("/accounts/SetSID", StringComparison.OrdinalIgnoreCase)
			|| currentUrl.Contains("/SetSID", StringComparison.OrdinalIgnoreCase)
			|| currentUrl.Contains("/CheckCookie", StringComparison.OrdinalIgnoreCase))
			return true;

		return string.IsNullOrWhiteSpace(pageText)
			&& (currentUrl.Contains("google.com", StringComparison.OrdinalIgnoreCase)
				|| currentUrl.Contains("dola.com", StringComparison.OrdinalIgnoreCase));
	}

	private async Task<bool> IsBlockingGoogleChallengeVisibleAsync(CoreWebView2 cwv)
	{
		if (!IsGoogleOAuthContinuationUrl(cwv.Source ?? "")) return false;
		return IsBlockingGoogleChallengeText(await CapturePageTextAsync(cwv));
	}

	private async Task<LoginAuditResult> MarkBlockingGoogleChallengeAsync(LoginAuditResult result, CoreWebView2 cwv, string accountId)
	{
		result.FailStage = "google_challenge";
		// Unattended contract: persist evidence, classify the account as blocked,
		// and let the batch continue.  This is diagnostic, not a prompt for a
		// person to intervene in the active run.
		result.FinalStatus = "automation_blocked";
		result.LastUrl = cwv.Source ?? "";
		result.LastChallengeText = await CapturePageTextAsync(cwv);
		result.ScreenshotPath = await CaptureScreenshotAsync(cwv, accountId);
		App.LogMessage("AutoLogin.GoogleChallenge", $"{accountId}: {result.LastChallengeText}");
		return result;
	}

	private async Task EnsureOnLoginPageAsync(CoreWebView2 cwv, AccountType type)
	{
		var url = cwv.Source ?? "";
		if (IsGoogleOAuthContinuationUrl(url) || IsDolaOAuthCallbackUrl(url)) return;

		var loginUrl = type == AccountType.Dola ? "https://www.dola.com/chat/" : "https://www.doubao.com";

		for (var attempt = 0; attempt < 3; attempt++)
		{
			App.LogMessage("AutoLogin.Nav", $"导航尝试 {attempt + 1}/3: {loginUrl}");
			cwv.Navigate(loginUrl);
			await Task.Delay(5000);

			url = cwv.Source ?? "";
			if (IsGoogleOAuthContinuationUrl(url) || IsDolaOAuthCallbackUrl(url)) return;

			if (type == AccountType.Dola)
			{
				if (await DismissDolaPageDialogAsync(cwv))
					await Task.Delay(1000);
				// 检查是否已登录
				var checkScript = @"(function() {
					const t = document.body?.innerText || '';
					const hasChatInput = document.querySelector('textarea, [contenteditable=""true""], .chat-input, [class*=""input""]') !== null;
					const hasLoginText = /登录|登陆|Login|Log in|Sign in/i.test(t);
					return hasChatInput && !hasLoginText;
				})()";
				try
				{
					var alreadyIn = bool.Parse((await cwv.ExecuteScriptAsync(checkScript))?.Trim('"') ?? "false");
					if (alreadyIn) { App.LogMessage("AutoLogin.Nav", "页面显示已登录状态"); return; }
				}
				catch { }

				var googleClicked = await ClickGoogleIconAsync(cwv);
				if (!googleClicked)
				{
					await ClickLoginButtonAsync(cwv);
					await Task.Delay(2000);
					googleClicked = await ClickGoogleIconAsync(cwv);
				}
				if (!googleClicked)
				{
					App.LogMessage("AutoLogin.Nav", "未能证明 Google 图标位置，跳过坐标兜底点击");
				}
				await Task.Delay(4000);

				url = cwv.Source ?? "";
				if (IsDolaOAuthCallbackUrl(url)) return;
				if (url.Contains("access.line.me", StringComparison.OrdinalIgnoreCase))
				{
					App.LogMessage("AutoLogin.Nav", "检测到误入 LINE OAuth，返回 DOLA 重新尝试");
					cwv.Navigate(loginUrl);
					await Task.Delay(4000);
					continue;
				}
				if (IsGoogleOAuthContinuationUrl(url)) return;

				url = cwv.Source ?? "";
				if (IsGoogleOAuthContinuationUrl(url) || IsDolaOAuthCallbackUrl(url)) return;
			}

			App.LogMessage("AutoLogin.Nav", $"尝试 {attempt + 1} 未到达 Google 登录页，当前: {cwv.Source}");
		}
	}

	private async Task<bool> FillEmailInputWithCdpAsync(CoreWebView2 cwv, AccountInfo account)
	{
		var identifier = ExtractAccountIdentifier(account);
		if (string.IsNullOrWhiteSpace(identifier)) { App.LogMessage("AutoLogin.Email", "账号标识为空"); return false; }

		var escapedIdentifier = JsonSerializer.Serialize(identifier);
		var script = @"
(function() {
    const identifier = __IDENTIFIER__;
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const norm = s => String(s || '').replace(/\s+/g, '').toLowerCase();
    const target = norm(identifier);
    const accountNodes = Array.from(document.querySelectorAll('[data-identifier], [data-email], [role=link], li, div')).filter(vis);
    const exactAccountHit = Array.from(document.querySelectorAll('[data-identifier], [data-email]')).filter(vis).find(el =>
        norm(el.getAttribute('data-identifier') || el.getAttribute('data-email') || '') === target
    );
    const accountHit = exactAccountHit || accountNodes.map(el => {
        const txt = norm((el.innerText || el.textContent || '') + ' ' + (el.getAttribute('data-identifier') || '') + ' ' + (el.getAttribute('data-email') || '') + ' ' + (el.getAttribute('aria-label') || ''));
        const r = el.getBoundingClientRect();
        return { el, hit: txt.includes(target), area: r.width * r.height };
    }).filter(x => x.hit).sort((a, b) => a.area - b.area)[0]?.el;
    if (accountHit) {
        const clickTarget = accountHit.closest?.('[role=link], li, button, a') || accountHit;
        clickTarget.scrollIntoView({ block: 'center', inline: 'center' });
        const r = clickTarget.getBoundingClientRect();
        return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), action: 'select_account' });
    }
    const other = accountNodes.find(el => /use another account|使用其他账号|使用其他帐号|添加账号|add account/i.test(el.innerText || el.textContent || el.getAttribute('aria-label') || ''));
    if (other) {
        const clickTarget = other.closest?.('[role=link], li, button, a') || other;
        clickTarget.scrollIntoView({ block: 'center', inline: 'center' });
        const r = clickTarget.getBoundingClientRect();
        return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), action: 'use_another_account' });
    }
    const inputs = Array.from(document.querySelectorAll('input[type=email], input[name=identifier], input#identifierId, input[autocomplete*=""username""], input[type=text]')).filter(vis).filter(el => el.type !== 'password' && !/Passwd|password/i.test(el.name || ''));
    const el = inputs[0];
    if (!el) return JSON.stringify({ found: false });
    el.scrollIntoView({ block: 'center', inline: 'center' });
    const r = el.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), action: 'input_email' });
})()".Replace("__IDENTIFIER__", escapedIdentifier);
		var pt = await GetPointFromScriptAsync(cwv, script);
		if (pt is not { Found: true }) { App.LogMessage("AutoLogin.Email", "未找到邮箱输入框"); return false; }
		if (pt.Action == "select_account")
		{
			await DispatchDevToolsMouseClickAsync(cwv, pt.X, pt.Y);
			App.LogMessage("AutoLogin.Email", "已选择 Google 账号列表中的目标邮箱");
			await Task.Delay(3000);
			return true;
		}
		if (pt.Action == "use_another_account")
		{
			await DispatchDevToolsMouseClickAsync(cwv, pt.X, pt.Y);
			App.LogMessage("AutoLogin.Email", "已点击使用其他账号");
			await Task.Delay(2000);
			return await FillEmailInputWithCdpAsync(cwv, account);
		}
		await CdpClickClearAndTypeAsync(cwv, pt.X, pt.Y, identifier);
		await PressEnterAsync(cwv);
		var masked = identifier.Length > 3 ? identifier.Substring(0, 3) + "***" : "***";
		App.LogMessage("AutoLogin.Email", $"邮箱已通过 CDP 输入: {masked}");
		return true;
	}

	private async Task<bool> FillPasswordInputWithCdpAsync(CoreWebView2 cwv, string password)
	{
		if (string.IsNullOrWhiteSpace(password)) return false;

		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const inputs = Array.from(document.querySelectorAll('input[type=password], input[name=Passwd], input[autocomplete*=""current-password""]')).filter(vis);
    const el = inputs[0];
    if (!el) return JSON.stringify({ found: false });
    el.scrollIntoView({ block: 'center', inline: 'center' });
    const r = el.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) });
})()";
		var advanceEmailScript = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const email = Array.from(document.querySelectorAll('input[type=email], input[name=identifier], input#identifierId')).find(vis);
    if (!email) return JSON.stringify({ found: false });
    const enabled = el => el && !el.disabled && (el.getAttribute('aria-disabled') || '').toLowerCase() !== 'true';
    const direct = document.querySelector('#identifierNext button, #identifierNext [role=button]');
    const candidates = Array.from(document.querySelectorAll('button, [role=button], input[type=submit]')).filter(vis).filter(enabled);
    const next = (vis(direct) && enabled(direct)) ? direct : candidates.find(el => /^(Next|Continue)$/i.test((el.innerText || el.textContent || el.value || el.getAttribute('aria-label') || '').trim()));
    if (!next) return JSON.stringify({ found: false });
    next.scrollIntoView({ block: 'center', inline: 'center' });
    const r = next.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) });
})()";
		for (var attempt = 0; attempt < 12; attempt++)
		{
			var pt = await GetPointFromScriptAsync(cwv, script);
			if (pt is { Found: true })
			{
				await CdpClickClearAndTypeAsync(cwv, pt.X, pt.Y, password);
				App.LogMessage("AutoLogin.Password", "密码已通过 CDP 输入");
				return true;
			}
			// Google occasionally keeps the visible identifier page in a loading
			// state and ignores the first Enter/Next. Retry the enabled identifier
			// action at bounded intervals while waiting for the password field.
			if (attempt is 2 or 5 or 8)
			{
				var next = await GetPointFromScriptAsync(cwv, advanceEmailScript);
				if (next is { Found: true })
				{
					await DispatchDevToolsMouseClickAsync(cwv, next.X, next.Y);
					App.LogMessage("AutoLogin.Email", $"identifier_next_retry={attempt / 3 + 1}");
					await Task.Delay(1500);
				}
			}
			await Task.Delay(1000);
		}
		App.LogMessage("AutoLogin.Password", "未找到密码输入框");
		return false;
	}

	public static bool IsGoogleOAuthContinuationUrl(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		var host = uri.IdnHost;
		if (host.StartsWith("accounts.google.", StringComparison.OrdinalIgnoreCase)) return true;
		if (host.Equals("workspace.google.com", StringComparison.OrdinalIgnoreCase)) return true;
		return host.Equals("google.com", StringComparison.OrdinalIgnoreCase)
			&& uri.AbsolutePath.Contains("/signin", StringComparison.OrdinalIgnoreCase);
	}

	private async Task<LoginStage> DetectLoginStageAsync(CoreWebView2 cwv, string url)
	{
		// dola.com/chat 不一定等于已登录，需要检查页面内容
		if (url.Contains("dola.com", StringComparison.OrdinalIgnoreCase) && !IsGoogleOAuthContinuationUrl(url))
		{
			var ageScript = @"(function() {
				const t = document.body?.innerText || '';
				return /确认你的年龄|已满\s*18\s*周岁|未能确认将会影响你继续体验/i.test(t);
			})()";
			try
			{
				var hasAgeDialog = bool.Parse((await cwv.ExecuteScriptAsync(ageScript))?.Trim('"') ?? "false");
				if (hasAgeDialog) return LoginStage.AgeDialog;
			}
			catch { }

			// 检查页面是否真的已登录（有聊天输入框且没有登录按钮文字）
			var dolaCheck = @"(function() {
				const t = document.body?.innerText || '';
				const hasChatInput = document.querySelector('textarea, [contenteditable=""true""], .chat-input') !== null;
				const hasLoginText = /登录|登陆|Login|Log in|Sign in/i.test(t);
				return hasChatInput && !hasLoginText;
			})()";
			try
			{
				var loggedIn = bool.Parse((await cwv.ExecuteScriptAsync(dolaCheck))?.Trim('"') ?? "false");
				if (loggedIn) return LoginStage.DolaLoggedIn;
				// 在 dola.com 但未登录，属于未知挑战
				return LoginStage.UnknownChallenge;
			}
			catch { return LoginStage.UnknownChallenge; }
		}
		if (!IsGoogleOAuthContinuationUrl(url)) return LoginStage.UnknownChallenge;

		var script = @"
(function() {
    const t = document.body ? (document.body.innerText || document.body.textContent || '') : '';
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    if (/确认辅助邮箱|recovery email|verify recovery|确认您的辅助邮箱/i.test(t)) return 'recovery';
    if (/确认你的年龄|已满\s*18\s*周岁|未能确认将会影响你继续体验/i.test(t)) return 'age';
    if (Array.from(document.querySelectorAll('input[type=password], input[name=Passwd]')).some(vis)) return 'password';
    if (Array.from(document.querySelectorAll('input[type=email], input[name=identifier], input#identifierId')).some(vis)) return 'email';
    return 'unknown';
})()";
		try
		{
			var raw = await cwv.ExecuteScriptAsync(script);
			var s = JsonSerializer.Deserialize<string>(raw ?? "\"unknown\"") ?? "unknown";
			return s switch { "email" => LoginStage.EmailPage, "password" => LoginStage.PasswordPage, "recovery" => LoginStage.RecoveryEmailChallenge, "age" => LoginStage.AgeDialog, _ => LoginStage.UnknownChallenge };
		}
		catch { return LoginStage.UnknownChallenge; }
	}

	private async Task<(bool Success, string ChallengeText, string ScreenshotPath, bool IsUnknownChallenge)> FillRecoveryEmailAsync(CoreWebView2 cwv, string recoveryEmail)
	{
		if (string.IsNullOrWhiteSpace(recoveryEmail))
		{
			App.LogMessage("AutoLogin.Recovery", "未保存辅助邮箱");
			var txt = await CapturePageTextAsync(cwv);
			var ss = await CaptureScreenshotAsync(cwv, "recovery_missing");
			return (false, "缺少 recovery email", ss, true);
		}

		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const inputs = Array.from(document.querySelectorAll('input[type=email], input[type=text]')).filter(vis).filter(el => el.type !== 'password' && !/identifierId|identifier/i.test(el.id || '') && !/identifier/i.test(el.name || ''));
    const el = inputs[0];
    if (!el) return JSON.stringify({ found: false });
    el.scrollIntoView({ block: 'center', inline: 'center' });
    const r = el.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) });
})()";
		var pt = await GetPointFromScriptAsync(cwv, script);
		if (pt is not { Found: true })
		{
			App.LogMessage("AutoLogin.Recovery", "未找到辅助邮箱输入框");
			var txt = await CapturePageTextAsync(cwv);
			var ss = await CaptureScreenshotAsync(cwv, "recovery_notfound");
			return (false, txt, ss, true);
		}
		await CdpClickClearAndTypeAsync(cwv, pt.X, pt.Y, recoveryEmail);
		App.LogMessage("AutoLogin.Recovery", "辅助邮箱已通过 CDP 输入");
		return (true, "", "", false);
	}

	protected virtual async Task<bool> DismissDolaAgeDialogAsync(CoreWebView2 cwv)
	{
		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const t = document.body?.innerText || '';
    if (!/确认你的年龄|已满\s*18\s*周岁|未能确认将会影响你继续体验/i.test(t)) return JSON.stringify({ found: false });
    const dialog = Array.from(document.querySelectorAll('[role=dialog], .modal, .semi-modal, div')).filter(vis).find(el => /确认你的年龄|已满\s*18\s*周岁|未能确认将会影响你继续体验/i.test(el.innerText || el.textContent || '')) || document.body;
    const btns = Array.from(dialog.querySelectorAll('button, [role=button], input[type=button], input[type=submit]')).filter(vis).filter(b => { const tx = (b.innerText || b.textContent || b.value || b.getAttribute('aria-label') || '').trim(); return /^确认$|^Confirm$|^Yes$/i.test(tx); });
    if (!btns[0]) return JSON.stringify({ found: false });
    btns[0].scrollIntoView({ block: 'center', inline: 'center' });
    const r = btns[0].getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) });
})();";
		var pt = await GetPointFromScriptAsync(cwv, script);
		if (pt is not { Found: true }) return false;
		await DispatchDevToolsMouseClickAsync(cwv, pt.X, pt.Y);
		await Task.Delay(800);
		App.LogMessage("AutoLogin.AgeDialog", "已确认年龄弹窗");
		return true;
	}

	private async Task<bool> DismissDolaPageDialogAsync(CoreWebView2 cwv)
	{
		// [consent] 登录流也先尝试消除通用 consent（合成点击），保留后续 Google 图标坐标逻辑
		await DolaConsentHelper.TryDismissConsentAsync(cwv);

		// 处理 DOLA 页面上的各种弹窗：Cookie 同意、登录提示、"我知道了"
		// 关键改进：如果检测到"登录以解锁更多功能"弹窗，直接点击里面的 Google 图标
		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    
    // 1) 首先检查是否有登录弹窗（登录以解锁更多功能），如果有，优先找里面的 Google 图标
    const rasterLooksGoogle = img => {
        const src = img ? (img.src || '') : '';
        if (/^data:image\/png;base64,/i.test(src) && src.includes('AAAdbSURBVHgB7Zp7cFTVHcd')) return true;
        if (!img || !/^data:image\//i.test(src) || !img.naturalWidth || !img.naturalHeight) return false;
        try {
            const canvas = document.createElement('canvas');
            canvas.width = img.naturalWidth; canvas.height = img.naturalHeight;
            const ctx = canvas.getContext('2d', { willReadFrequently: true });
            ctx.drawImage(img, 0, 0);
            const px = ctx.getImageData(0, 0, canvas.width, canvas.height).data;
            const brands = [[66,133,244],[52,168,83],[251,188,5],[234,67,53]];
            const seen = new Set();
            for (let i = 0; i < px.length; i += 4) {
                if (px[i + 3] < 80) continue;
                brands.forEach((c, n) => { if (Math.abs(px[i]-c[0]) + Math.abs(px[i+1]-c[1]) + Math.abs(px[i+2]-c[2]) <= 105) seen.add(n); });
                if (seen.size >= 3) return true;
            }
        } catch {}
        return false;
    };
    const allDivs = Array.from(document.querySelectorAll('div')).filter(vis);
    const loginDialog = allDivs.find(el => {
        const text = (el.innerText || el.textContent || '').trim();
        return /登录以解锁|解锁更多功能|sign in to unlock/i.test(text);
    });
    
    if (loginDialog) {
        // 在登录弹窗内查找社交图标（圆形按钮）
        const icons = Array.from(loginDialog.querySelectorAll('button, [role=button], a, div, span')).filter(vis).filter(el => {
            const r = el.getBoundingClientRect();
            // 社交图标通常是圆形 40-64px
            return r.width >= 36 && r.width <= 72 && r.height >= 36 && r.height <= 72 
                && Math.abs(r.width - r.height) < 15;
        });
        
        let googleIcon = null;
        
        // 方法1: 检查每个图标的内部 SVG 内容找 Google
        for (const icon of icons) {
            const svg = icon.querySelector('svg');
            if (svg) {
                const svgHtml = svg.innerHTML || '';
                const use = svg.querySelector('use');
                if (/google/i.test(svgHtml) || /google/i.test(use?.getAttribute('href') || '')) {
                    googleIcon = icon; break;
                }
            }
            const img = icon.querySelector('img');
            if (img && (/google/i.test(img.src || img.alt || '') || rasterLooksGoogle(img))) {
                googleIcon = icon; break;
            }
        }
        
        // 不做“第几个图标”的盲点兜底；社交图标顺序和嵌套结构会变，点错会进入 LINE CAPTCHA。
        
        if (googleIcon) {
            googleIcon.scrollIntoView({ block: 'center', inline: 'center' });
            const r = googleIcon.getBoundingClientRect();
            return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), action: 'click_google_in_dialog' });
        }
    }
    
    // 2) Cookie 弹窗或其他提示弹窗 → 找 我知道了/确定/Accept 按钮
    if (loginDialog) return JSON.stringify({ found: false, action: 'login_dialog_google_not_proven' });
    const dialogs = Array.from(document.querySelectorAll('[role=dialog], .modal, .semi-modal, .cookie-banner, [class*=dialog], [class*=modal], [class*=popup]')).filter(vis);
    
    for (const dialog of dialogs) {
        const buttons = Array.from(dialog.querySelectorAll('button, [role=button], a')).filter(vis);
        const closeBtn = buttons.find(b => {
            const tx = (b.innerText || b.textContent || b.value || b.getAttribute('aria-label') || '').trim();
            return /^我知道了$|^我知道$|^知道了$|^I understand$|^I know$|^Accept$|^Close$|^OK$|^确定$/i.test(tx);
        }) || buttons.find(b => {
            const tx = (b.innerText || b.textContent || '').trim();
            return /^下一步$|^Next$|^Continue$|继续/i.test(tx);
        });
        
        if (closeBtn) {
            closeBtn.scrollIntoView({ block: 'center', inline: 'center' });
            const r = closeBtn.getBoundingClientRect();
            return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), action: 'dismiss_dialog' });
        }
    }
    
    // 3) 全局备用
    const allBtns = Array.from(document.querySelectorAll('button, [role=button], a')).filter(vis);
    const globalBtn = allBtns.find(b => {
        const tx = (b.innerText || b.textContent || '').trim();
        return /^我知道了$|^我知道$|^知道了$/i.test(tx);
    }) || allBtns.find(b => {
        const tx = (b.innerText || b.textContent || '').trim();
        return /^下一步$|^Next$/i.test(tx);
    });
    
    if (globalBtn) {
        globalBtn.scrollIntoView({ block: 'center', inline: 'center' });
        const r = globalBtn.getBoundingClientRect();
        return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), action: 'dismiss_global' });
    }
    
    return JSON.stringify({ found: false });
})();";
		var pt = await GetPointFromScriptAsync(cwv, script);
		if (pt is not { Found: true })
		{
			App.LogMessage("AutoLogin.DolaDialog", "未找到 DOLA 弹窗按钮");
			return false;
		}
		if (string.Equals(pt.Action, "click_google_in_dialog", StringComparison.Ordinal)) return false;
		App.LogMessage("AutoLogin.DolaDialog", $"执行操作: {pt.Action ?? ""}, 坐标: ({pt.X}, {pt.Y})");
		await DispatchDevToolsMouseClickAsync(cwv, pt.X, pt.Y);
		await Task.Delay(1500); // 给 Google OAuth 跳转更多时间
		return true;
	}

	private async Task ClickNextButtonAsync(CoreWebView2 cwv)
	{
		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
    const direct = document.querySelector('#identifierNext button, #passwordNext button, button[jsname=""LgbsSe""]');
    const btns = Array.from(document.querySelectorAll('button, [role=button], input[type=submit]')).filter(vis).filter(b => { const t = (b.textContent || b.value || b.getAttribute('aria-label') || '').toLowerCase(); return t.includes('下一步') || t.includes('登录') || t.includes('sign in') || t.includes('next') || t.includes('login'); });
    const target = (direct && vis(direct)) ? direct : btns[0];
    if (!target) return JSON.stringify({ found: false });
    target.scrollIntoView({ block: 'center', inline: 'center' });
    const r = target.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) });
})();";
		var pt = await GetPointFromScriptAsync(cwv, script);
		if (pt is { Found: true }) { await DispatchDevToolsMouseClickAsync(cwv, pt.X, pt.Y); App.LogMessage("AutoLogin.Next", "已点击下一步"); }
	}

	protected virtual async Task<bool> HandleGoogleContinueOrTermsAsync(CoreWebView2 cwv)
	{
		var url = cwv.Source ?? "";
		if (!IsGoogleOAuthContinuationUrl(url)) return false;
		if (url.Contains("/accounts/SetSID", StringComparison.OrdinalIgnoreCase) ||
		    url.Contains("/SetSID", StringComparison.OrdinalIgnoreCase))
		{
			App.LogMessage("AutoLogin.GoogleContinue", "Google SetSID 跳转页，等待回跳 DOLA");
			await Task.Delay(5000);
			return true;
		}

		var script = @"
(function() {
    const vis = el => {
        if (!el) return false;
        const r = el.getBoundingClientRect();
        const s = window.getComputedStyle(el);
        return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none';
    };
    const bodyText = document.body ? (document.body.innerText || document.body.textContent || '') : '';
    if (/captcha|验证码|输入图片中的文字|verify it.?s you|suspicious|unusual traffic/i.test(bodyText)) return JSON.stringify({ clicked: false, reason: 'challenge' });
    const visibleCredential = Array.from(document.querySelectorAll('input[type=email], input[name=identifier], input#identifierId, input[type=password], input[name=Passwd]')).some(vis);
    if (visibleCredential) return JSON.stringify({ clicked: false, reason: 'credential_page' });
    const safePage = /terms of service|workspace|google workspace|contact sales|admin console|get started|服务条款|条款|consent|permission|access|授权|权限|允许|继续|了解|continue|agree|accept|understand|同意|接受|开始使用/i.test(bodyText) || /speedbump\/workspacetermsofservice|workspace\.google\.com\/terms/i.test(location.href);
    if (!safePage) return JSON.stringify({ clicked: false, reason: 'not_terms_or_consent' });

    const textOf = el => (el.innerText || el.textContent || el.value || el.getAttribute('aria-label') || el.getAttribute('title') || '').trim();
    const clickableOf = el => {
        const inner = Array.from(el.querySelectorAll?.('button, [role=button], input[type=submit], input[type=button], a') || []).filter(vis)[0];
        if (inner) return inner;
        const self = el.matches?.('button, [role=button], input[type=submit], input[type=button], a, [jsname]') ? el : null;
        return self || el.closest?.('button, [role=button], input[type=submit], input[type=button], a, [jsname]') || el;
    };
    window.scrollTo(0, document.body.scrollHeight);
    for (const el of Array.from(document.querySelectorAll('*'))) {
        try {
            if (el.scrollHeight > el.clientHeight + 20) el.scrollTop = el.scrollHeight;
        } catch {}
    }

    const checkboxes = Array.from(document.querySelectorAll('input[type=checkbox], [role=checkbox]')).filter(vis);
    for (const cb of checkboxes) {
        const checked = cb.checked === true || cb.getAttribute('aria-checked') === 'true';
        if (!checked) {
            cb.scrollIntoView({ block: 'center', inline: 'center' });
            try { cb.click(); } catch {}
        }
    }

    const allVisible = Array.from(document.querySelectorAll('button, [role=button], input[type=submit], input[type=button], a, [jsname], div, span')).filter(vis);
    const isWorkspaceTerms = /workspace\.google\.com\/terms|workspacetermsofservice/i.test(location.href);
    if (isWorkspaceTerms) {
        const bottomForward = allVisible
            .filter(el => {
                if (el.disabled || (el.getAttribute('aria-disabled') || '').toLowerCase() === 'true') return false;
                const r = el.getBoundingClientRect();
                const t = textOf(el);
                const href = el.getAttribute('href') || '';
                return r.top > window.innerHeight * 0.45 &&
                    /^(Continue|继续|Next|下一步)$/i.test(t) &&
                    !/trial|pricing|sales|contact|start|free|试用|价格|销售/i.test(t + ' ' + href);
            })
            .sort((a, b) => b.getBoundingClientRect().top - a.getBoundingClientRect().top)[0];
        if (bottomForward) {
            const target = clickableOf(bottomForward);
            target.scrollIntoView({ block: 'center', inline: 'center' });
            const r = target.getBoundingClientRect();
            const text = textOf(bottomForward) || 'workspace_continue';
            return JSON.stringify({ found: true, x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), text, understand: false });
        }
    }

    const understandAlready = sessionStorage.getItem('dolaAutoUnderstandClicked') === '1';
    const isUnderstand = t => /^(I understand|我了解|了解|知道了|Got it)$/i.test(t);
    const isForward = t => /^(Get started|开始使用|开始|Continue|继续|Next|下一步)$/i.test(t);
    const textHit = allVisible.find(el => {
        if (el.disabled || (el.getAttribute('aria-disabled') || '').toLowerCase() === 'true') return false;
        const t = textOf(el);
        return (isUnderstand(t) && !understandAlready) || isForward(t);
    }) || allVisible.find(el => {
        const t = textOf(el);
        return (!understandAlready && /I understand|我了解|了解|Got it/i.test(t)) || /Get started|开始使用|Continue|继续|Next|下一步/i.test(t);
    });
    if (textHit) {
        const target = clickableOf(textHit);
        target.scrollIntoView({ block: 'center', inline: 'center' });
        const r = target.getBoundingClientRect();
        const x = Math.round(r.left + r.width / 2);
        const y = Math.round(r.top + r.height / 2);
        const text = textOf(textHit) || 'text_hit';
        return JSON.stringify({ found: true, x, y, text, understand: isUnderstand(text) });
    }

    const buttons = Array.from(document.querySelectorAll('button, [role=button], input[type=submit], input[type=button], a, [jsname]')).filter(vis).filter(el => {
        if (el.disabled) return false;
        const ariaDisabled = (el.getAttribute('aria-disabled') || '').toLowerCase();
        return ariaDisabled !== 'true';
    });
    const preferred = buttons.find(el => {
        const t = textOf(el);
        return /^(继续|下一步|同意|我同意|接受|确认|开始使用|开始|了解|Continue|Next|I agree|Agree|Accept|Allow|Confirm|I understand|Get started|Got it)$/i.test(t)
            && (!isUnderstand(t) || !understandAlready);
    }) || buttons.find(el => {
        const t = textOf(el);
        return /继续|同意|接受|确认|开始|continue|agree|accept|allow|confirm|understand|get started|got it/i.test(t)
            && (!isUnderstand(t) || !understandAlready);
    });
    if (!preferred) return JSON.stringify({ found: false, reason: 'button_not_found' });

    preferred.scrollIntoView({ block: 'center', inline: 'center' });
    const r = preferred.getBoundingClientRect();
    const x = Math.round(r.left + r.width / 2);
    const y = Math.round(r.top + r.height / 2);
    const text = (preferred.innerText || preferred.textContent || preferred.value || preferred.getAttribute('aria-label') || '').trim();
    return JSON.stringify({ found: true, x, y, text, understand: isUnderstand(text) });
})()";
		try
		{
			var raw = await cwv.ExecuteScriptAsync(script);
			var json = JsonSerializer.Deserialize<string>(raw ?? "\"{}\"") ?? "{}";
			using var doc = JsonDocument.Parse(json);
			var found = doc.RootElement.TryGetProperty("found", out var f) && f.GetBoolean();
			var detail = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() : (doc.RootElement.TryGetProperty("reason", out var r) ? r.GetString() : "");
			if (!found)
			{
				App.LogMessage("AutoLogin.GoogleContinue", $"未处理 Google 中间页: {detail}");
				return false;
			}

			var x = doc.RootElement.TryGetProperty("x", out var xEl) ? xEl.GetDouble() : -1;
			var y = doc.RootElement.TryGetProperty("y", out var yEl) ? yEl.GetDouble() : -1;
			if (x < 0 || y < 0)
			{
				App.LogMessage("AutoLogin.GoogleContinue", $"未处理 Google 中间页: missing_point:{detail}");
				return false;
			}

            var actionTextJson = JsonSerializer.Serialize(detail ?? "");
			var isUnderstandAction = doc.RootElement.TryGetProperty("understand", out var understandElement) && understandElement.GetBoolean();
			var isUnderstandJson = isUnderstandAction ? "true" : "false";
			// "I understand" is deliberately one-shot. Forward actions such as
			// Continue/Next may be ignored while Google's page still says Loading,
			// so allow at most two bounded retries, separated by 2 seconds.
            var duplicateScript = $@"(function() {{
                const key = location.href + '|' + ((document.body && document.body.innerText) || '').length + '|' + {actionTextJson} + '|{x:0}|{y:0}';
                const now = Date.now();
                let old = null;
                try {{ old = JSON.parse(sessionStorage.getItem('dolaAutoLastGoogleAction') || 'null'); }} catch {{}}
                if (!old || old.key !== key) {{
                    sessionStorage.setItem('dolaAutoLastGoogleAction', JSON.stringify({{ key, count: 1, lastAt: now }}));
                    return false;
                }}
                if ({isUnderstandJson} || old.count >= 3 || now - old.lastAt < 2000) return true;
                old.count += 1;
                old.lastAt = now;
                sessionStorage.setItem('dolaAutoLastGoogleAction', JSON.stringify(old));
                return false;
            }})()";
            var duplicateRaw = await cwv.ExecuteScriptAsync(duplicateScript);
            var duplicate = string.Equals(duplicateRaw?.Trim().Trim('\"'), "true", StringComparison.OrdinalIgnoreCase);
            if (duplicate)
            {
                App.LogMessage("AutoLogin.GoogleContinue", $"Stopped unchanged repeated action: {detail} @ {x:0},{y:0}");
                return false;
            }

            await DispatchDevToolsMouseClickAsync(cwv, x, y);
			if (isUnderstandAction)
			{
				try { await cwv.ExecuteScriptAsync("sessionStorage.setItem('dolaAutoUnderstandClicked', '1')"); } catch { }
				await Task.Delay(5000);
			}
			App.LogMessage("AutoLogin.GoogleContinue", $"已CDP点击 Google 确认/继续: {detail} @ {x:0},{y:0}");
			return true;
		}
		catch (Exception ex)
		{
			App.LogMessage("AutoLogin.GoogleContinue", $"处理失败: {ex.Message}");
			return false;
		}
	}

	protected virtual async Task<bool> VerifyDolaLoggedInAsync(CoreWebView2 cwv)
	{
		var url = cwv.Source ?? "";
		if (!url.Contains("dola.com", StringComparison.OrdinalIgnoreCase)) return false;
		if (AccountNavigationPolicy.IsBlockedDolaRegionUrl(url))
		{
			App.LogMessage("AutoLogin.Verify", "DOLA 登录验证: False (region restricted)");
			return false;
		}

		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const t = document.body ? (document.body.innerText || '') : '';
    const buttons = Array.from(document.querySelectorAll('button, [role=button], a, div, span')).filter(vis);
    const topLoginButton = buttons.find(el => {
        const r = el.getBoundingClientRect();
        const text = (el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim();
        return r.top < 140 && /^(登录|登陆|Login|Log in|Sign in)$/i.test(text);
    });
    const hasGoogleLoginButton = buttons.some(el => /Google\s*登录|使用\s*Google\s*登录|Continue\s*with\s*Google/i.test((el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim()));
    const hasLogin = !!topLoginButton || hasGoogleLoginButton || /登录以解锁更多功能|登录即代表你已阅读|请输入手机号/i.test(t);
    const isDolaDomain = /dola\.com/i.test(location.href);
    const isRegionRestricted = /region-restricted|受区域限制|无法使用|无法访问/i.test(location.href + '\n' + t);
    const hasInput = document.querySelector('textarea, [contenteditable=""true""]') !== null;
    const hasHistory = /历史对话|主对话|新对话/i.test(t);
    return JSON.stringify({ ok: isDolaDomain && !isRegionRestricted && !hasLogin && (hasInput || hasHistory), hasLogin, hasInput, hasHistory, isRegionRestricted });
})()";
		try
		{
			var raw = await cwv.ExecuteScriptAsync(script);
			var json = JsonSerializer.Deserialize<string>(raw ?? "\"{}\"") ?? "{}";
			using var doc = JsonDocument.Parse(json);
			var uiOk = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
			var hasLogin = doc.RootElement.TryGetProperty("hasLogin", out var loginEl) && loginEl.GetBoolean();
			if (hasLogin)
			{
				App.LogMessage("AutoLogin.Verify", "DOLA 登录验证: False (login UI visible)");
				return false;
			}

			App.LogMessage("AutoLogin.Verify", $"DOLA 登录验证: {uiOk}");
            if (uiOk)
            {
                for (var confirmation = 1; confirmation < 3; confirmation++)
                {
                    await Task.Delay(2000);
                    var confirmRaw = await cwv.ExecuteScriptAsync(script);
                    var confirmJson = JsonSerializer.Deserialize<string>(confirmRaw ?? "\"{}\"") ?? "{}";
                    using var confirmDoc = JsonDocument.Parse(confirmJson);
                    var confirmOk = confirmDoc.RootElement.TryGetProperty("ok", out var confirmOkEl) && confirmOkEl.GetBoolean();
                    var confirmHasLogin = confirmDoc.RootElement.TryGetProperty("hasLogin", out var confirmLoginEl) && confirmLoginEl.GetBoolean();
                    if (!confirmOk || confirmHasLogin)
                    {
                        App.LogMessage("AutoLogin.Verify", "DOLA login verification: False (unstable or left DOLA domain)");
                        return false;
                    }
                }
            }
            return uiOk;
		}
		catch { return false; }
	}

	private async Task<string> CaptureScreenshotAsync(CoreWebView2 cwv, string ctx)
	{
		try
		{
			var dir = Path.Combine(App.AppDataDirectory, "screenshots");
			Directory.CreateDirectory(dir);
			var ts = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
			var path = Path.Combine(dir, $"login_{ctx}_{ts}.png");
			var base64 = await cwv.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")
				.WaitAsync(TimeSpan.FromSeconds(10));
			using var doc = JsonDocument.Parse(base64);
			if (doc.RootElement.TryGetProperty("data", out var dataEl))
			{
				var bytes = Convert.FromBase64String(dataEl.GetString() ?? "");
				await File.WriteAllBytesAsync(path, bytes);
				App.LogMessage("AutoLogin.Screenshot", $"已截图: {Path.GetFileName(path)}");
				return path;
			}
			return "";
		}
		catch (Exception ex) { App.LogException("AutoLogin.Screenshot", ex); return ""; }
	}

	protected virtual async Task<string> CapturePageTextAsync(CoreWebView2 cwv)
	{
		try
		{
			var script = @"(function() { return document.body ? (document.body.innerText || document.body.textContent || '') : ''; })()";
			return await cwv.ExecuteScriptAsync(script)
				.WaitAsync(TimeSpan.FromSeconds(10)) ?? "";
		}
		catch { return ""; }
	}

	private async Task<bool> ClickLoginButtonAsync(CoreWebView2 cwv)
	{
		var script = @"
(function() {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
    const nodes = Array.from(document.querySelectorAll('button, [role=button], a, div, span')).filter(vis);
    const hit = nodes.map(el => {
        const r = el.getBoundingClientRect();
        const t = (el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim();
        const target = el.closest('button, [role=button], a') || el;
        const tr = target.getBoundingClientRect();
        return { el: target, text: t, top: r.top, right: window.innerWidth - r.right, area: tr.width * tr.height, x: Math.round(tr.left + tr.width / 2), y: Math.round(tr.top + tr.height / 2) };
    }).filter(x => x.top < 140 && /^(登录|登陆|Login|Log in|Sign in)$/i.test(x.text))
      .sort((a, b) => a.right - b.right || a.area - b.area)[0];
    if (!hit) return JSON.stringify({ found: false });
    return JSON.stringify({ found: true, x: hit.x, y: hit.y, action: 'top_login_button', text: hit.text });
})();";
		try
		{
			var pt = await GetPointFromScriptAsync(cwv, script);
			if (pt is not { Found: true })
			{
				App.LogMessage("AutoLogin.LoginButton", "未找到右上角登录按钮");
				return false;
			}
			await DispatchDevToolsMouseClickAsync(cwv, pt.X, pt.Y);
			App.LogMessage("AutoLogin.LoginButton", $"已点击右上角登录按钮: {pt.Action ?? ""} @ {pt.X:0},{pt.Y:0}");
			await Task.Delay(1000);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private async Task<bool> ResumeDolaGoogleLoginAsync(CoreWebView2 cwv)
	{
		// IMPORTANT: This runs BEFORE the first-leg OAuth begins. We MUST NOT
		// call DismissDolaPageDialogAsync here. Dismissing the DOLA login
		// surface popup is allowed BEFORE this method returns; calling it
		// again while a Google OAuth window is open can clobber the in-flight
		// consent window and break the second OAuth settlement.
		for (var attempt = 0; attempt < 2; attempt++)
		{
			if (await VerifyDolaLoggedInAsync(cwv)) return true;

			var clickedGoogle = await ClickGoogleIconAsync(cwv);
			if (!clickedGoogle)
			{
				var clickedLogin = await ClickLoginButtonAsync(cwv);
				await Task.Delay(clickedLogin ? 2000 : 800);
				clickedGoogle = await ClickGoogleIconAsync(cwv);
			}
			if (!clickedGoogle)
			{
				// Wait briefly for Google entry to render; do NOT dismiss.
				await Task.Delay(2000);
				clickedGoogle = await ClickGoogleIconAsync(cwv);
			}

			if (!clickedGoogle)
				return false;

			await Task.Delay(5000);
			var url = cwv.Source ?? "";
			if (await VerifyDolaLoggedInAsync(cwv)) return true;
			if (IsGoogleOAuthContinuationUrl(url) || IsDolaOAuthCallbackUrl(url))
				return true;
		}

		return false;
	}

	private async Task<DolaOAuthResumeStatus> CompleteSecondDolaOAuthAsync(CoreWebView2 cwv)
	{
		App.LogMessage("AutoLogin.SecondOAuth", "second_oauth_timeout=75s enter bounded loop");
		var start = DateTime.UtcNow;
		var timeout = GetSecondOAuthTimeout();
		var secondGoogleClicked = false;
		var callbackChatNavigationAttempted = false;

		DolaSecondOAuthObservation DeriveObservation(string u)
		{
			if (IsGoogleOAuthUrl(u))
				return DolaSecondOAuthObservation.GoogleConsent;
			if (IsDolaOAuthCallbackUrlV(u))
				return DolaSecondOAuthObservation.DolaCallback;
			if (u.Contains("dola.com", StringComparison.OrdinalIgnoreCase))
				return DolaSecondOAuthObservation.DolaVerification;
			return DolaSecondOAuthObservation.WaitingForNavigation;
		}

		while (DateTime.UtcNow - start < timeout)
		{
			var url = GetSourceUrl(cwv);
			var observation = DeriveObservation(url);

			// A strict session is the only success condition.  This also handles
			// accounts whose first callback already completed the whole login and
			// therefore do not need a second click.
			if (await VerifyDolaLoggedInAsync(cwv))
				return DolaOAuthResumeStatus.StrictlyLoggedIn;

			if (IsBlockingChallengeText(await CapturePageTextAsync(cwv)))
			{
				return DolaOAuthResumeStatus.BlockedByGoogleChallenge;
			}

			// The second Google entry lives on the DOLA login modal (small icon,
			// LINE/no-LINE variant, or the large black Google button), never on
			// accounts.google.com.  Use a second-round-local gate so the first
			// OAuth click cannot falsely satisfy this action.
			if (url.Contains("dola.com", StringComparison.OrdinalIgnoreCase)
				&& !IsDolaOAuthCallbackUrlV(url)
				&& !secondGoogleClicked)
			{
				var didClick = await TryClickGoogleIconAsync(cwv);
				if (!didClick)
				{
					var opened = await TryOpenDolaLoginAsync(cwv);
					if (opened)
					{
						await DelayAsync(TimeSpan.FromMilliseconds(900));
						didClick = await TryClickGoogleIconAsync(cwv);
					}
				}
				if (didClick)
				{
					secondGoogleClicked = true;
					App.LogMessage("AutoLogin.SecondOAuth", "已在 DOLA 登录弹窗真实点击第二次 Google 入口");
					await DelayAsync(TimeSpan.FromMilliseconds(2500));
					continue;
				}
			}

			// Inside the second-OAuth settlement loop we MUST NOT call the
			// generic DolaPageDialog dismisser; doing so can close the OAuth
			// consent window and break the second settlement.
			if (IsGoogleOAuthUrl(url))
			{
				var handled = await HandleGoogleContinueOrTermsAsync(cwv);
				if (handled)
				{
					await DelayAsync(TimeSpan.FromMilliseconds(2500));
					continue;
				}
			}

			if (IsDolaOAuthCallbackUrlV(url))
			{
				if (await DismissDolaAgeDialogAsync(cwv))
					await DelayAsync(TimeSpan.FromMilliseconds(2500));
				if (await VerifyDolaLoggedInAsync(cwv))
					return DolaOAuthResumeStatus.StrictlyLoggedIn;

				// Some successful Google callbacks remain parked on /auth/callback
				// instead of advancing to chat. After callback processing has had a
				// chance to settle, navigate once to the canonical chat page and finish
				// age/session verification there. Never report callback alone as success.
				var afterCallback = GetSourceUrl(cwv);
				if (!IsDolaOAuthCallbackUrlV(afterCallback))
					continue;
				if (!callbackChatNavigationAttempted)
				{
					callbackChatNavigationAttempted = true;
					await NavigateToDolaChatAfterCallbackAsync(cwv);
					await DelayAsync(TimeSpan.FromMilliseconds(4000));
					if (await DismissDolaAgeDialogAsync(cwv))
						await DelayAsync(TimeSpan.FromMilliseconds(2500));
					if (await VerifyDolaLoggedInAsync(cwv))
						return DolaOAuthResumeStatus.StrictlyLoggedIn;
				}
				await DelayAsync(TimeSpan.FromMilliseconds(2000));
				continue;
			}

			if (observation == DolaSecondOAuthObservation.DolaVerification
				&& await VerifyDolaLoggedInAsync(cwv))
				return DolaOAuthResumeStatus.StrictlyLoggedIn;

			var decision = DolaSecondOAuthSettlementPolicy.Evaluate(
				observation, DateTime.UtcNow - start, timeout);
			switch (decision)
			{
				case DolaSecondOAuthDecision.Succeeded:
					// A callback observation alone is not proof.  Keep settling
					// until VerifyDolaLoggedInAsync confirms the live session.
					await DelayAsync(TimeSpan.FromMilliseconds(1000));
					break;
				case DolaSecondOAuthDecision.ManualInterventionRequired:
					return DolaOAuthResumeStatus.BlockedByGoogleChallenge;
				case DolaSecondOAuthDecision.TimedOut:
					return DolaOAuthResumeStatus.TimedOut;
				case DolaSecondOAuthDecision.Continue:
				default:
					await DelayAsync(TimeSpan.FromMilliseconds(1500));
					break;
			}
		}
		App.LogMessage("AutoLogin.SecondOAuth", "second_oauth_timeout reached without strict login");
		return DolaOAuthResumeStatus.TimedOut;
	}

	#region Test seams (virtual wrappers)

	// P0-1: virtual wrapper around the real Google icon click so the
	// second-OAuth settlement loop can be exercised deterministically in
	// tests without a live WebView2. Production delegates to the genuine
	// private ClickGoogleIconAsync implementation.
	protected virtual Task<bool> TryClickGoogleIconAsync(CoreWebView2 cwv)
		=> ClickGoogleIconAsync(cwv);

	protected virtual Task<bool> TryOpenDolaLoginAsync(CoreWebView2 cwv)
		=> ClickLoginButtonAsync(cwv);

	protected virtual bool IsGoogleOAuthUrl(string url)
		=> IsGoogleOAuthContinuationUrl(url);

	protected virtual bool IsDolaOAuthCallbackUrlV(string url)
		=> IsDolaOAuthCallbackUrl(url);

	protected virtual bool IsBlockingChallengeText(string? text)
		=> IsBlockingGoogleChallengeText(text);

	protected virtual string GetSourceUrl(CoreWebView2 cwv)
		=> cwv.Source ?? "";

	protected virtual Task DelayAsync(TimeSpan delay)
		=> Task.Delay(delay);

	protected virtual TimeSpan GetSecondOAuthTimeout()
		=> DolaSecondOAuthSettlementPolicy.DefaultTimeout;

	protected virtual Task NavigateToDolaChatAfterCallbackAsync(CoreWebView2 cwv)
	{
		cwv.Navigate("https://www.dola.com/chat/?from_login=1");
		return Task.CompletedTask;
	}

	#endregion

	private async Task<bool> ClickGoogleIconAsync(CoreWebView2 cwv)
	{
		// Google entry is only valid on a DOLA-owned login surface. Never scan or
		// dispatch a trusted click after a popup/new-window has left DOLA (for
		// example support.google.com help content).
		if (!IsDolaHostUrl(cwv.Source ?? ""))
		{
			App.LogMessage("AutoLogin.GoogleIcon", $"拒绝非 DOLA 页面上的 Google 点击: {cwv.Source}");
			return false;
		}

		// DOLA 登录弹窗有两种形态：黑色 Google 登录按钮，或社交小图标行。
		// 这里优先 DOM 直接点击，坐标点击只作为兜底，避免 WebView 坐标偏移导致未跳转。
		var script = @"
(function() {
	if (!/(^|\.)dola\.com$/i.test(location.hostname))
		return JSON.stringify({ clicked: false, action: 'non_dola_host' });
    const vis = el => {
        if (!el) return false;
        const r = el.getBoundingClientRect();
        const s = window.getComputedStyle(el);
        return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none';
    };
    const labelOf = el => (el.getAttribute('aria-label') || el.getAttribute('title') || el.innerText || el.textContent || '').trim();
	// DOLA 新 UI 把登录区直接嵌在聊天页（"Log In to Unlock More Features" + Continue with Google + 二维码），
	// 不再是弹窗。此时整个页面就是登录面，放宽 dialog 限制（页面级判定 + 按钮文本仍精确匹配，误点风险不变）。
	const bodyTextForSurface = (document.body && document.body.innerText) || '';
	const inlineLoginSurface = /Log In to Unlock More Features|登录以解锁更多功能|Scan QR code|扫码登录|Continue with Google|Sign in with Google/i.test(bodyTextForSurface);
	const loginSurfaceOf = el => el && (el.closest('[role=dialog], [class*=modal], [class*=dialog]') || inlineLoginSurface);
	const providerLinkAllowed = el => {
		const anchor = el && el.closest('a[href]');
		if (!anchor) return true;
		try {
			const target = new URL(anchor.getAttribute('href') || '', location.href);
			if (/^support\.google\./i.test(target.hostname) || /\/accounts\/answer\//i.test(target.pathname)) return false;
			if (target.origin === location.origin) return true;
			return /^accounts\.google\./i.test(target.hostname)
				&& /signin|oauth|ServiceLogin/i.test(target.pathname + target.search);
		} catch { return false; }
	};
    const rasterLooksGoogle = img => {
        const src = img ? (img.src || '') : '';
        if (/^data:image\/png;base64,/i.test(src) && src.includes('AAAdbSURBVHgB7Zp7cFTVHcd')) return true;
        if (!img || !/^data:image\//i.test(src) || !img.naturalWidth || !img.naturalHeight) return false;
        try {
            const canvas = document.createElement('canvas');
            canvas.width = img.naturalWidth; canvas.height = img.naturalHeight;
            const ctx = canvas.getContext('2d', { willReadFrequently: true });
            ctx.drawImage(img, 0, 0);
            const px = ctx.getImageData(0, 0, canvas.width, canvas.height).data;
            const brands = [[66,133,244],[52,168,83],[251,188,5],[234,67,53]];
            const seen = new Set();
            for (let i = 0; i < px.length; i += 4) {
                if (px[i + 3] < 80) continue;
                brands.forEach((c, n) => { if (Math.abs(px[i]-c[0]) + Math.abs(px[i+1]-c[1]) + Math.abs(px[i+2]-c[2]) <= 105) seen.add(n); });
                if (seen.size >= 3) return true;
            }
        } catch {}
        return false;
    };
    const rectOf = el => {
        const r = el.getBoundingClientRect();
        return { x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), w: r.width, h: r.height, top: r.top, left: r.left };
    };
    const locate = (el, action) => {
        if (!el) return JSON.stringify({ clicked: false, action: 'none' });
        el.scrollIntoView({ block: 'center', inline: 'center' });
        const p = rectOf(el);
        const x = p.x;
        const y = p.y;
		const href = el.closest('a[href]')?.href || '';
        // Identification and activation are intentionally separated.  The
        // host sends exactly one trusted CDP click after this script returns;
        // firing DOM events here as well used to start OAuth two or three times.
        return JSON.stringify({ clicked: true, x, y, action, href });
    };

    let google = Array.from(document.querySelectorAll('button, [role=button], a')).find(el => {
        if (!vis(el) || !loginSurfaceOf(el) || !providerLinkAllowed(el)) return false;
        const t = labelOf(el);
        return /^google$|^google\s*登录$|^continue with google$|^使用\s*google\s*登录$/i.test(t);
    });
    if (google) return locate(google, 'google_text_button');

    if (!google) {
        const allClickable = Array.from(document.querySelectorAll('button, [role=button], a, div[role=button], [class*=social], [class*=login]')).filter(vis);
        google = allClickable.find(el => {
			if (!loginSurfaceOf(el) || !providerLinkAllowed(el)) return false;
            if (/google/i.test(labelOf(el))) return true;
            const svg = el.querySelector('svg');
            const html = svg ? (svg.outerHTML || svg.innerHTML || '') : '';
            const ownHtml = (el.outerHTML || '').slice(0, 2000);
            const provider = el.closest('[data-provider]')?.getAttribute('data-provider') || el.getAttribute('data-provider') || '';
            const img = el.querySelector('img');
            const imgText = img ? (img.src || img.alt || '') : '';
            const googleColors = [/#4285f4/i, /#34a853/i, /#fbbc05/i, /#ea4335/i, /rgb\(\s*66\s*,\s*133\s*,\s*244\s*\)/i, /rgb\(\s*52\s*,\s*168\s*,\s*83\s*\)/i];
            const colorHits = googleColors.filter(rx => rx.test(html) || rx.test(ownHtml)).length;
            return /google|googlelogo|google-logo|g-logo|M22\.56/i.test(html + ownHtml) || colorHits >= 2 || /google/i.test(provider) || /google/i.test(imgText) || rasterLooksGoogle(img);
        });
    }
    if (google) return locate(google, 'google_icon_proved');

    const dialog = Array.from(document.querySelectorAll('[role=dialog], [class*=modal], [class*=dialog], div')).filter(vis).find(el => {
        const t = el.innerText || el.textContent || '';
        return /登录以解锁|解锁更多功能|登录即代表|隐私政策/i.test(t);
    });
    if (dialog) {
        const squares = Array.from(dialog.querySelectorAll('button, [role=button], a, div')).filter(el => {
            if (!vis(el)) return false;
            const p = rectOf(el);
            if (p.w < 36 || p.w > 72 || p.h < 36 || p.h > 72) return false;
            const html = (el.outerHTML || '').slice(0, 1600);
            return /clickable|button|btn|role=.button.|data-disabled=.false.|<svg|<img/i.test(html);
        }).map(el => {
            const p = rectOf(el);
            const html = (el.outerHTML || '').slice(0, 1800);
            return { el, x: p.x, y: p.y, top: p.top, left: p.left, hasImg: !!el.querySelector('img'), html };
        });
        const socialRow = squares.filter(a => squares.filter(b => Math.abs(a.y - b.y) <= 6).length >= 2);
        const provedGoogle = socialRow.find(c => providerLinkAllowed(c.el) && rasterLooksGoogle(c.el.querySelector('img')));
        if (provedGoogle) return locate(provedGoogle.el, 'google_raster_proved');
        // Ambiguous social icons are not proof of Google; stop instead of relying on provider order.
    }

    return JSON.stringify({ clicked: false, action: 'google_not_proven' });
})();";
		try
		{
			var raw = await cwv.ExecuteScriptAsync(script);
			var json = JsonSerializer.Deserialize<string>(raw ?? "\"{}\"") ?? "{}";
			using var doc = JsonDocument.Parse(json);
			var clicked = doc.RootElement.TryGetProperty("clicked", out var c) && c.GetBoolean();
			var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() : "";
			var candidateHref = doc.RootElement.TryGetProperty("href", out var href) ? href.GetString() ?? "" : "";
			if (clicked && !IsAllowedGoogleEntryCandidate(cwv.Source ?? "", candidateHref))
			{
				App.LogMessage("AutoLogin.GoogleIcon", $"拒绝不安全的 Google 候选链接: {candidateHref}");
				clicked = false;
				action = "unsafe_google_candidate";
			}
			if (clicked &&
			    doc.RootElement.TryGetProperty("x", out var x) &&
			    doc.RootElement.TryGetProperty("y", out var y))
			{
				await DispatchDevToolsMouseClickAsync(cwv, x.GetDouble(), y.GetDouble());
				// P0-1: durable gate — only set on a genuine, dispatched click.
			}
			App.LogMessage("AutoLogin.GoogleIcon", clicked ? $"已点击 Google 登录: {action}" : $"未找到可点击 Google: {action}");
			if (!clicked) await LogDolaLoginCandidatesAsync(cwv);
			await Task.Delay(1500);
			return clicked;
		}
		catch (Exception ex)
		{
			App.LogMessage("AutoLogin.GoogleIcon", $"点击失败: {ex.Message}");
			return false;
		}
	}

	private static bool IsDolaHostUrl(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		return uri.IdnHost.Equals("dola.com", StringComparison.OrdinalIgnoreCase)
			|| uri.IdnHost.EndsWith(".dola.com", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsAllowedGoogleEntryCandidate(string currentUrl, string candidateHref)
	{
		if (!IsDolaHostUrl(currentUrl)) return false;
		if (string.IsNullOrWhiteSpace(candidateHref)) return true;
		if (!Uri.TryCreate(new Uri(currentUrl), candidateHref, out var target)) return false;
		if (target.IdnHost.StartsWith("support.google.", StringComparison.OrdinalIgnoreCase)
			|| target.AbsolutePath.Contains("/accounts/answer/", StringComparison.OrdinalIgnoreCase))
			return false;
		if (IsDolaHostUrl(target.AbsoluteUri)) return true;
		return target.IdnHost.StartsWith("accounts.google.", StringComparison.OrdinalIgnoreCase)
			&& (target.AbsolutePath.Contains("signin", StringComparison.OrdinalIgnoreCase)
				|| target.AbsolutePath.Contains("oauth", StringComparison.OrdinalIgnoreCase)
				|| target.AbsolutePath.Contains("ServiceLogin", StringComparison.OrdinalIgnoreCase));
	}

	private static string SanitizeAuditUrl(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
		var isGoogleAuth = uri.IdnHost.StartsWith("accounts.google.", StringComparison.OrdinalIgnoreCase)
			|| uri.IdnHost.Equals("workspace.google.com", StringComparison.OrdinalIgnoreCase);
		if (!IsDolaOAuthCallbackUrl(url) && !isGoogleAuth) return url;
		var safe = new UriBuilder(uri) { Query = "", Fragment = "" };
		return safe.Uri.AbsoluteUri;
	}

	private async Task LogDolaLoginCandidatesAsync(CoreWebView2 cwv)
	{
		var script = @"
(function() {
    const vis = el => {
        if (!el) return false;
        const r = el.getBoundingClientRect();
        const s = window.getComputedStyle(el);
        return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none';
    };
    const dialog = Array.from(document.querySelectorAll('[role=dialog], [class*=modal], [class*=dialog], div')).filter(vis).find(el => {
        const t = el.innerText || el.textContent || '';
        return /登录以解锁|解锁更多功能|登录即代表|隐私政策/i.test(t);
    });
    if (!dialog) return JSON.stringify({ dialog: false, candidates: [] });
    const dr = dialog.getBoundingClientRect();
    const candidates = Array.from(dialog.querySelectorAll('button, [role=button], a, div, span, svg, img')).filter(vis).map((el, index) => {
        const r = el.getBoundingClientRect();
        const html = (el.outerHTML || '').replace(/\s+/g, ' ').slice(0, 220);
        return {
            index,
            tag: el.tagName,
            text: (el.innerText || el.textContent || '').trim().slice(0, 60),
            aria: (el.getAttribute('aria-label') || '').slice(0, 60),
            title: (el.getAttribute('title') || '').slice(0, 60),
            href: (el.href || el.getAttribute('href') || '').slice(0, 120),
            cls: (el.className || '').toString().slice(0, 80),
            x: Math.round(r.left + r.width / 2),
            y: Math.round(r.top + r.height / 2),
            w: Math.round(r.width),
            h: Math.round(r.height),
            relY: Math.round(r.top - dr.top),
            html
        };
    }).filter(c => c.w >= 20 && c.h >= 20);
    return JSON.stringify({ dialog: true, x: Math.round(dr.left), y: Math.round(dr.top), w: Math.round(dr.width), h: Math.round(dr.height), candidates });
})()";
		try
		{
			var raw = await cwv.ExecuteScriptAsync(script);
			var json = JsonSerializer.Deserialize<string>(raw ?? "\"{}\"") ?? "{}";
			App.LogMessage("AutoLogin.GoogleCandidates", json);
		}
		catch (Exception ex)
		{
			App.LogMessage("AutoLogin.GoogleCandidates", $"诊断失败: {ex.Message}");
		}
	}

	private static async Task DispatchDevToolsMouseClickAsync(CoreWebView2 cwv, double x, double y)
	{
		var move = JsonSerializer.Serialize(new { type = "mouseMoved", x, y, button = "none" });
		var press = JsonSerializer.Serialize(new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
		var release = JsonSerializer.Serialize(new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", move);
		await Task.Delay(50);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", press);
		await Task.Delay(100);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", release);
		await Task.Delay(50);
	}

	private static string ExtractAccountIdentifier(AccountInfo account)
	{
		var name = account.Name ?? "";
		var emailMatch = Regex.Match(name, @"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase);
		if (emailMatch.Success) return emailMatch.Value;
		var phoneMatch = Regex.Match(name, @"(?<!\d)1\d{10}(?!\d)");
		return phoneMatch.Success ? phoneMatch.Value : name;
	}

	private static string DecryptPassword(string encryptedPassword) => AccountSecretProtector.Unprotect(encryptedPassword);

	private sealed class LoginClickPoint { public bool Found { get; set; } public double X { get; set; } public double Y { get; set; } public string? Action { get; set; } }

	private static async Task<LoginClickPoint?> GetPointFromScriptAsync(CoreWebView2 cwv, string script)
	{
		var raw = await cwv.ExecuteScriptAsync(script) ?? "";
		try
		{
			var json = JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"');
			return JsonSerializer.Deserialize<LoginClickPoint>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
		}
		catch { return null; }
	}

	private static async Task CdpClickClearAndTypeAsync(CoreWebView2 cwv, double x, double y, string text)
	{
		await DispatchDevToolsMouseClickAsync(cwv, x, y);
		await Task.Delay(200);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "Control", code = "Control", windowsVirtualKeyCode = 17 }));
		await Task.Delay(50);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "a", code = "KeyA", windowsVirtualKeyCode = 65 }));
		await Task.Delay(50);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "a", code = "KeyA", windowsVirtualKeyCode = 65 }));
		await Task.Delay(50);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "Control", code = "Control", windowsVirtualKeyCode = 17 }));
		await Task.Delay(100);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "Backspace", code = "Backspace", windowsVirtualKeyCode = 8 }));
		await Task.Delay(50);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "Backspace", code = "Backspace", windowsVirtualKeyCode = 8 }));
		await Task.Delay(200);
		await cwv.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
	}

	private static async Task PressEnterAsync(CoreWebView2 cwv)
	{
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "Enter", code = "Enter", windowsVirtualKeyCode = 13 }));
		await Task.Delay(50);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "Enter", code = "Enter", windowsVirtualKeyCode = 13 }));
		await Task.Delay(1500);
	}
}
