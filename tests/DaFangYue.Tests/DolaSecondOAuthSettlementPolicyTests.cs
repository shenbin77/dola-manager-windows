using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public class DolaSecondOAuthSettlementPolicyTests
{
	[Fact]
	public void DelayedConsentCallbackAndAge_SucceedsOnlyOnStrictLogin()
	{
		var sequence = new[]
		{
			(DolaSecondOAuthObservation.WaitingForNavigation, TimeSpan.FromSeconds(2)),
			(DolaSecondOAuthObservation.GoogleConsent, TimeSpan.FromSeconds(12)),
			(DolaSecondOAuthObservation.DolaCallback, TimeSpan.FromSeconds(25)),
			(DolaSecondOAuthObservation.DolaAgeDialog, TimeSpan.FromSeconds(31)),
			(DolaSecondOAuthObservation.StrictlyLoggedIn, TimeSpan.FromSeconds(38))
		};

		for (var i = 0; i < sequence.Length - 1; i++)
			Assert.Equal(DolaSecondOAuthDecision.Continue,
				DolaSecondOAuthSettlementPolicy.Evaluate(sequence[i].Item1, sequence[i].Item2));

		Assert.Equal(DolaSecondOAuthDecision.Succeeded,
			DolaSecondOAuthSettlementPolicy.Evaluate(sequence[^1].Item1, sequence[^1].Item2));
	}

	[Fact]
	public void InFlightOAuthAtDeadline_TimesOutInsteadOfReportingSuccess()
	{
		Assert.Equal(DolaSecondOAuthDecision.TimedOut,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.GoogleConsent,
				DolaSecondOAuthSettlementPolicy.DefaultTimeout));
	}

	[Fact]
	public void BlockingChallenge_RequiresManualInterventionBeforeDeadline()
	{
		Assert.Equal(DolaSecondOAuthDecision.ManualInterventionRequired,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.BlockingGoogleChallenge,
				TimeSpan.FromSeconds(10)));
	}

	[Fact]
	public void CompletionLoop_DoesNotDismissOAuthAndUsesAccurateTimeoutStage()
	{
		var sourceRoot = FindSourceRoot();
		var source = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "DolaGoogleAutoLogin.cs"));
		var start = source.IndexOf("private async Task<DolaOAuthResumeStatus> CompleteSecondDolaOAuthAsync", StringComparison.Ordinal);
		var end = source.IndexOf("private async Task<bool> ClickGoogleIconAsync", start, StringComparison.Ordinal);
		Assert.True(start >= 0 && end > start);
		var loop = source.Substring(start, end - start);

		Assert.Contains("HandleGoogleContinueOrTermsAsync", loop);
		Assert.Contains("IsDolaOAuthCallbackUrl", loop);
		Assert.Contains("DismissDolaAgeDialogAsync", loop);
		Assert.Contains("VerifyDolaLoggedInAsync", loop);
		Assert.DoesNotContain("DismissDolaPageDialogAsync", loop);
		Assert.Contains("second_oauth_timeout", source);
	}

	private static string FindSourceRoot()
	{
		var current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current != null)
		{
			var sourceRoot = Path.Combine(current.FullName, "src");
			if (File.Exists(Path.Combine(sourceRoot, "MainWindow.xaml"))) return sourceRoot;
			current = current.Parent;
		}
		throw new DirectoryNotFoundException("Could not locate DOLA manager src directory.");
	}
}
