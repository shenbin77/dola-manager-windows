using System;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>Behaviour tests for the real second DOLA OAuth settlement loop.</summary>
public sealed class P0_1_GoogleOAuthRealTests
{
	private sealed class ProbeLogin : DolaGoogleAutoLogin
	{
		public string SourceUrl { get; set; } = "https://www.dola.com/auth/callback?code=first";
		public bool GoogleClickSucceeds { get; set; } = true;
		public bool ContinueSucceeds { get; set; } = true;
		public bool BlockingChallenge { get; set; }
		public bool StrictSession { get; set; }
		public int GoogleClickCount { get; private set; }
		public int OpenLoginCount { get; private set; }
		public int AgeDismissCount { get; private set; }
		public bool CallbackStaysParked { get; set; }
		public int CallbackChatNavigationCount { get; private set; }

		protected override Task<bool> TryClickGoogleIconAsync(CoreWebView2 cwv)
		{
			GoogleClickCount++;
			if (!SourceUrl.Contains("dola.com", StringComparison.OrdinalIgnoreCase)
				|| SourceUrl.Contains("/auth/callback", StringComparison.OrdinalIgnoreCase)
				|| !GoogleClickSucceeds)
				return Task.FromResult(false);
			SourceUrl = "https://accounts.google.com/o/oauth2/v2/auth/consent";
			return Task.FromResult(true);
		}

		protected override Task<bool> TryOpenDolaLoginAsync(CoreWebView2 cwv)
		{
			OpenLoginCount++;
			SourceUrl = "https://www.dola.com/chat/";
			return Task.FromResult(true);
		}

		protected override Task<bool> HandleGoogleContinueOrTermsAsync(CoreWebView2 cwv)
		{
			if (!ContinueSucceeds) return Task.FromResult(false);
			SourceUrl = "https://www.dola.com/auth/callback?code=second";
			return Task.FromResult(true);
		}

		protected override Task<bool> DismissDolaAgeDialogAsync(CoreWebView2 cwv)
		{
			AgeDismissCount++;
			if (CallbackStaysParked)
				return Task.FromResult(false);
			if (AgeDismissCount == 1)
			{
				// First callback finishes the age screen and reveals the second
				// DOLA login modal.
				SourceUrl = "https://www.dola.com/chat/";
				StrictSession = false;
			}
			else
			{
				// Second callback settles the strict DOLA session.
				SourceUrl = "https://www.dola.com/chat/";
				StrictSession = true;
			}
			return Task.FromResult(true);
		}

		protected override Task NavigateToDolaChatAfterCallbackAsync(CoreWebView2 cwv)
		{
			CallbackChatNavigationCount++;
			SourceUrl = "https://www.dola.com/chat/?from_login=1";
			StrictSession = true;
			return Task.CompletedTask;
		}

		protected override Task<bool> VerifyDolaLoggedInAsync(CoreWebView2 cwv)
			=> Task.FromResult(StrictSession);
		protected override Task<string> CapturePageTextAsync(CoreWebView2 cwv)
			=> Task.FromResult(BlockingChallenge ? "Verify it is you CAPTCHA" : "");
		protected override bool IsGoogleOAuthUrl(string url)
			=> url.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase);
		protected override bool IsDolaOAuthCallbackUrlV(string url)
			=> url.Contains("dola.com/auth/callback", StringComparison.OrdinalIgnoreCase);
		protected override bool IsBlockingChallengeText(string? text) => BlockingChallenge;
		protected override string GetSourceUrl(CoreWebView2 cwv) => SourceUrl;
		protected override Task DelayAsync(TimeSpan delay) => Task.CompletedTask;
		protected override TimeSpan GetSecondOAuthTimeout() => TimeSpan.FromMilliseconds(80);
	}

	private static async Task<DolaGoogleAutoLogin.DolaOAuthResumeStatus> Run(ProbeLogin target)
	{
		var method = typeof(DolaGoogleAutoLogin).GetMethod(
			"CompleteSecondDolaOAuthAsync", BindingFlags.NonPublic | BindingFlags.Instance);
		Assert.NotNull(method);
		return await (Task<DolaGoogleAutoLogin.DolaOAuthResumeStatus>)method!.Invoke(target, new object?[] { null })!;
	}

	[Fact]
	public async Task Callback_Age_DolaModal_SecondGoogle_Callback_StrictSuccess()
	{
		var probe = new ProbeLogin();
		var status = await Run(probe);
		Assert.Equal(DolaGoogleAutoLogin.DolaOAuthResumeStatus.StrictlyLoggedIn, status);
		Assert.Equal(1, probe.GoogleClickCount);
		Assert.Equal(2, probe.AgeDismissCount);
	}

	[Fact]
	public async Task AlreadyStrict_DoesNotRequireAnotherGoogleClick()
	{
		var probe = new ProbeLogin
		{
			SourceUrl = "https://www.dola.com/chat/",
			StrictSession = true
		};
		var status = await Run(probe);
		Assert.Equal(DolaGoogleAutoLogin.DolaOAuthResumeStatus.StrictlyLoggedIn, status);
		Assert.Equal(0, probe.GoogleClickCount);
	}

	[Fact]
	public async Task DolaModal_ClickFailure_RetriesWithoutFakeSuccess()
	{
		var probe = new ProbeLogin
		{
			SourceUrl = "https://www.dola.com/chat/",
			GoogleClickSucceeds = false,
			StrictSession = false
		};
		var status = await Run(probe);
		Assert.Equal(DolaGoogleAutoLogin.DolaOAuthResumeStatus.TimedOut, status);
		Assert.True(probe.GoogleClickCount > 1);
	}

	[Fact]
	public async Task GoogleChallenge_ClassifiesBlockedWithoutWaitingForHuman()
	{
		var probe = new ProbeLogin
		{
			SourceUrl = "https://accounts.google.com/challenge/selection",
			BlockingChallenge = true,
			StrictSession = false
		};
		var status = await Run(probe);
		Assert.Equal(DolaGoogleAutoLogin.DolaOAuthResumeStatus.BlockedByGoogleChallenge, status);
	}

	[Fact]
	public async Task ParkedCallback_NavigatesToChatOnce_ThenRequiresStrictSuccess()
	{
		var probe = new ProbeLogin
		{
			SourceUrl = "https://www.dola.com/auth/callback#access_token=secret",
			CallbackStaysParked = true,
			StrictSession = false
		};
		var status = await Run(probe);
		Assert.Equal(DolaGoogleAutoLogin.DolaOAuthResumeStatus.StrictlyLoggedIn, status);
		Assert.Equal(1, probe.CallbackChatNavigationCount);
	}
}
