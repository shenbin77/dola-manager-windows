using System;

namespace DaFangYue;

public enum DolaSecondOAuthObservation
{
	WaitingForNavigation,
	GoogleConsent,
	DolaCallback,
	DolaAgeDialog,
	DolaVerification,
	StrictlyLoggedIn,
	BlockingGoogleChallenge
}

public enum DolaSecondOAuthDecision
{
	Continue,
	Succeeded,
	ManualInterventionRequired,
	TimedOut
}

/// <summary>
/// Pure clock/terminal policy for the bounded second DOLA OAuth settlement loop.
/// A Google or DOLA transition is never treated as success without strict DOLA proof.
/// </summary>
public static class DolaSecondOAuthSettlementPolicy
{
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(75);

	public static DolaSecondOAuthDecision Evaluate(
		DolaSecondOAuthObservation observation,
		TimeSpan elapsed,
		TimeSpan? timeout = null)
	{
		if (observation == DolaSecondOAuthObservation.StrictlyLoggedIn)
			return DolaSecondOAuthDecision.Succeeded;
		if (observation == DolaSecondOAuthObservation.BlockingGoogleChallenge)
			return DolaSecondOAuthDecision.ManualInterventionRequired;
		if (elapsed >= (timeout ?? DefaultTimeout))
			return DolaSecondOAuthDecision.TimedOut;
		return DolaSecondOAuthDecision.Continue;
	}
}
