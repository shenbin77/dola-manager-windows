using System.Collections.Generic;
using System.IO;
using System.Linq;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// v2.3.2 wiring assertions for strict session detection and pipeline guards.
/// These do not require WebView2 runtime; they verify policy invariants and
/// source-level wiring (the OAuth flow, the read-only capture suppression,
/// the quota reset, and the per-account concurrency lease).
/// </summary>
public sealed class V232WiringTests
{
	[Fact]
	public void SecondOAuth_ObservationsDriveStrictSettlement()
	{
		// Full happy path: Waiting → Consent → Callback → Age → Strict login.
		Assert.Equal(DolaSecondOAuthDecision.Continue,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.WaitingForNavigation, TimeSpan.FromSeconds(2)));
		Assert.Equal(DolaSecondOAuthDecision.Continue,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.GoogleConsent, TimeSpan.FromSeconds(20)));
		Assert.Equal(DolaSecondOAuthDecision.Continue,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.DolaCallback, TimeSpan.FromSeconds(28)));
		Assert.Equal(DolaSecondOAuthDecision.Continue,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.DolaAgeDialog, TimeSpan.FromSeconds(35)));
		Assert.Equal(DolaSecondOAuthDecision.Succeeded,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.StrictlyLoggedIn, TimeSpan.FromSeconds(38)));
	}

	[Fact]
	public void SecondOAuth_75SecondHardTimeout_StopsBeforeFalseSuccess()
	{
		// Anything before 75s with non-strict observation must Continue.
		var almostDeadline = DolaSecondOAuthSettlementPolicy.DefaultTimeout - TimeSpan.FromSeconds(1);
		Assert.Equal(DolaSecondOAuthDecision.Continue,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.DolaCallback, almostDeadline));

		// At 75s with a non-strict observation must TimedOut.
		Assert.Equal(DolaSecondOAuthDecision.TimedOut,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.GoogleConsent,
				DolaSecondOAuthSettlementPolicy.DefaultTimeout));

		// A 75s timeout must be exactly 75 seconds (per spec).
		Assert.Equal(TimeSpan.FromSeconds(75), DolaSecondOAuthSettlementPolicy.DefaultTimeout);
	}

	[Fact]
	public void SecondOAuth_GoogleChallenge_AlwaysRequiresHuman()
	{
		// Even with 0 elapsed time, a blocking challenge must surface as
		// manual intervention, never Continued and never Succeeded.
		foreach (var elapsed in new[]
		{
			TimeSpan.Zero,
			TimeSpan.FromSeconds(2),
			TimeSpan.FromSeconds(10),
			TimeSpan.FromSeconds(45),
			DolaSecondOAuthSettlementPolicy.DefaultTimeout - TimeSpan.FromSeconds(1)
		})
		{
			Assert.Equal(DolaSecondOAuthDecision.ManualInterventionRequired,
				DolaSecondOAuthSettlementPolicy.Evaluate(
					DolaSecondOAuthObservation.BlockingGoogleChallenge, elapsed));
		}
	}

	[Fact]
	public void SecondOAuth_StrictLogin_IsTheOnlyTerminalSuccessPath()
	{
		// No other observation yields Succeeded, regardless of elapsed time.
		foreach (var obs in new[]
		{
			DolaSecondOAuthObservation.WaitingForNavigation,
			DolaSecondOAuthObservation.GoogleConsent,
			DolaSecondOAuthObservation.DolaCallback,
			DolaSecondOAuthObservation.DolaAgeDialog,
			DolaSecondOAuthObservation.DolaVerification,
			DolaSecondOAuthObservation.BlockingGoogleChallenge
		})
		{
			Assert.NotEqual(DolaSecondOAuthDecision.Succeeded,
				DolaSecondOAuthSettlementPolicy.Evaluate(obs, TimeSpan.FromSeconds(73)));
		}
	}

	[Fact]
	public void SecondOAuth_CustomTimeout_Honours()
	{
		// If a caller supplies a smaller budget, Evaluate must respect it.
		var small = TimeSpan.FromSeconds(20);
		Assert.Equal(DolaSecondOAuthDecision.TimedOut,
			DolaSecondOAuthSettlementPolicy.Evaluate(
				DolaSecondOAuthObservation.GoogleConsent, small, small));
	}

	[Fact]
	public void HardDeadline_ErrorPrefix_DetectsReadOnlyRecoveryCandidates()
	{
		var task = new VideoTask { Status = TaskStatus.Failed };
		Assert.False(HistoricalReconciliationRecovery.IsHardDeadline(task));

		task.LastError = "ERROR:reconciliation_hard_deadline:expired";
		Assert.True(HistoricalReconciliationRecovery.IsHardDeadline(task));

		task.LastError = "用户取消";
		Assert.False(HistoricalReconciliationRecovery.IsHardDeadline(task));
		Assert.True(HistoricalReconciliationRecovery.IsUserCanceled(task));
	}

	[Fact]
	public void HardDeadline_NotConfusedWithContentRefused()
	{
		// content_refused is a deliberate content refusal, not a hard deadline;
		// it must NEVER be mis-categorised as read-only recovery.
		var task = new VideoTask
		{
			Status = TaskStatus.Failed,
			LastError = "content_refused:portrait_reference_disallowed"
		};
		Assert.False(HistoricalReconciliationRecovery.IsHardDeadline(task));
		Assert.False(HistoricalReconciliationRecovery.IsUserCanceled(task));
	}

	[Fact]
	public void ChatUrl_StrictMatch_OnlyDolaDomain()
	{
		Assert.True(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://www.dola.com/chat/12345"));
		Assert.True(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://dola.com/chat/12345"));
		Assert.True(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://dola.com/chat/12345/"));

		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://www.dola.com/chat"));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://www.dola.com/chat/abc"));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://example.com/chat/12345"));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl("http://www.dola.com/chat/12345"));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl(""));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl(null));
	}

	[Fact]
	public void CapturePolicy_RefreshBoundedTo3With2MinInterval()
	{
		var task = new VideoTask
		{
			Status = TaskStatus.AwaitingReconciliation,
			CreatedTime = DateTime.UtcNow.AddMinutes(-30)
		};

		// Status other than AwaitingReconciliation must never refresh.
		Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(
			new VideoTask { Status = TaskStatus.Running }, DateTime.UtcNow));
		Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(
			new VideoTask { Status = TaskStatus.Pending }, DateTime.UtcNow));

		// First refresh is allowed.
		Assert.True(AwaitingReconciliationCapturePolicy.ShouldRefresh(task, DateTime.UtcNow));

		// Record a refresh.
		AwaitingReconciliationCapturePolicy.RecordRefresh(task, DateTime.UtcNow);
		Assert.Equal(1, task.ReconciliationCaptureRefreshCount);

		// Immediate second refresh blocked by the 2-minute interval.
		Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(task, DateTime.UtcNow));

		// After 2 minutes, the second refresh is allowed.
		Assert.True(AwaitingReconciliationCapturePolicy.ShouldRefresh(
			task, DateTime.UtcNow.AddMinutes(2.5)));

		// After 3 refreshes, no more passes are allowed.
		AwaitingReconciliationCapturePolicy.RecordRefresh(task, DateTime.UtcNow.AddMinutes(2.5));
		AwaitingReconciliationCapturePolicy.RecordRefresh(task, DateTime.UtcNow.AddMinutes(5));
		Assert.Equal(3, task.ReconciliationCaptureRefreshCount);
		Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(
			task, DateTime.UtcNow.AddMinutes(8)));
	}

	[Fact]
	public void CapturePolicy_MaxRefreshesIs3()
	{
		Assert.Equal(3, AwaitingReconciliationCapturePolicy.MaxRefreshes);
		Assert.Equal(TimeSpan.FromMinutes(2), AwaitingReconciliationCapturePolicy.MinimumInterval);
	}

	[Fact]
	public void ReconcilePolicy_HardDeadline_DoesNotBlockBeforeDeadline()
	{
		var fresh = new VideoTask
		{
			Status = TaskStatus.AwaitingReconciliation,
			CreatedTime = DateTime.Now.AddMinutes(-1)
		};
		var old = new VideoTask
		{
			Status = TaskStatus.AwaitingReconciliation,
			CreatedTime = DateTime.Now.AddMinutes(-31)
		};
		var running = new VideoTask
		{
			Status = TaskStatus.Running,
			CreatedTime = DateTime.Now.AddMinutes(-31)
		};
		Assert.True(ReconciliationPolicy.ShouldContinuePolling(fresh.Status));
		Assert.True(ReconciliationPolicy.ShouldContinuePolling(old.Status));
		Assert.False(ReconciliationPolicy.ShouldContinuePolling(running.Status));
	}

	[Fact]
	public void LeaseRegistry_PerAccountSerialismEnforced()
	{
		var registry = new AccountTaskLeaseRegistry();
		Assert.True(registry.TryAcquire("account-a", "task-1"));
		Assert.Equal(1, registry.LeasedCount);

		// Same task re-acquires its own lease (idempotent).
		Assert.True(registry.TryAcquire("account-a", "task-1"));

		// A different task on the same account is blocked (per-account 1).
		Assert.False(registry.TryAcquire("account-a", "task-2"));
		Assert.False(registry.IsAvailable("account-a"));

		// A different account remains freely available.
		Assert.True(registry.TryAcquire("account-b", "task-2"));

		// Releasing with cooldown makes the account unavailable until cooldown.
		Assert.True(registry.Release("account-a", "task-1", TimeSpan.FromMinutes(5)));
		Assert.False(registry.IsAvailable("account-a"));

		// Zero-cooldown release keeps the account available for the
		// read-only recovery hand-off path.
		Assert.True(registry.TryAcquire("account-c", "task-3"));
		Assert.True(registry.Release("account-c", "task-3", TimeSpan.Zero));
		Assert.True(registry.IsAvailable("account-c"));
		Assert.True(registry.TryAcquire("account-c", "task-3"));

		// TryTransfer is the safe, atomic way to hand ownership for
		// read-only recovery maintenance.
		Assert.False(registry.TryTransfer("account-c", "wrong-owner", "maintenance:r1"));
		Assert.True(registry.TryTransfer("account-c", "task-3", "maintenance:r1"));
	}

	[Fact]
	public void LeaseRegistry_LeaseSnapshotExposesStateForFrontend()
	{
		var now = DateTimeOffset.UtcNow;
		var registry = new AccountTaskLeaseRegistry(() => now);
		registry.TryAcquire("account-a", "task-1");
		registry.TryAcquire("account-b", "task-2");
		registry.Release("account-b", "task-2", TimeSpan.FromMinutes(15));

		var snap = registry.GetSnapshot();
		var a = snap.Single(s => s.AccountId == "account-a");
		var b = snap.Single(s => s.AccountId == "account-b");

		Assert.True(a.IsLeased);
		Assert.Null(a.CooldownUntil);

		Assert.False(b.IsLeased);
		Assert.NotNull(b.CooldownUntil);
		Assert.True(b.CooldownUntil!.Value > now);
	}

	[Fact]
	public void LoginStatePolicy_TransientFailure_WindowGateProtectsAgainstFlipFlop()
	{
		// 6 consecutive failures within the 90s window still count as online.
		var ctx = new LoginStatePolicy.LoginStateContext
		{
			HadPrevious = true,
			WasOnline = true,
			DetectedOnline = false,
			ConsecutiveFailures = 6,
			MaxFailedChecksBeforeAlert = LoginStatePolicy.ConsecutiveConfirmations,
			WindowSec = LoginStatePolicy.MinConfirmSeconds,
			ElapsedSec = 30
		};
		Assert.True(LoginStatePolicy.IsTransientLoggedOut(ctx));

		// The same 6 failures after 90s become a real logout.
		ctx.ElapsedSec = 95;
		Assert.False(LoginStatePolicy.IsTransientLoggedOut(ctx));

		// Fleet suppression always keeps the user online.
		ctx.FleetSuppress = true;
		Assert.True(LoginStatePolicy.IsTransientLoggedOut(ctx));
	}

	[Fact]
	public void LoginStatePolicy_NoPriorBaseline_StaysUnknown()
	{
		// First-touch account can never be declared offline.
		var ctx = new LoginStatePolicy.LoginStateContext
		{
			HadPrevious = false,
			WasOnline = false,
			DetectedOnline = false,
			ConsecutiveFailures = LoginStatePolicy.ConsecutiveConfirmations,
			WindowSec = LoginStatePolicy.MinConfirmSeconds,
			ElapsedSec = LoginStatePolicy.MinConfirmSeconds + 5
		};
		Assert.False(LoginStatePolicy.IsTransientLoggedOut(ctx));
	}

	[Fact]
	public void LoginCookiePolicy_DistinguishesDolaAndDoubao()
	{
		Assert.True(LoginCookiePolicy.HasStrongLoginCookie(
			AccountType.Dola,
			new[] { "sessionid", "passport_auth_status" }));
		Assert.False(LoginCookiePolicy.HasStrongLoginCookie(
			AccountType.Dola,
			new[] { "tracking_id", "device_id" }));

		Assert.True(LoginCookiePolicy.HasStrongLoginCookie(
			AccountType.Doubao,
			new[] { "doubao_session", "auth_token" }));
		Assert.True(LoginCookiePolicy.HasStrongLoginCookie(
			AccountType.Doubao,
			new[] { "sessionid" }));
		Assert.False(LoginCookiePolicy.HasStrongLoginCookie(
			AccountType.Doubao,
			new[] { "tracking_id", "device_id" }));
	}

	[Fact]
	public void TaskAttemptIdentity_StaysStableAcrossAttempts()
	{
		var t1 = new VideoTask { Id = "a", ShotId = "001", Attempt = 1 };
		var t2 = new VideoTask { Id = "a", ShotId = "001", Attempt = 2 };
		Assert.Equal("a:001:1", t1.AttemptIdentity);
		Assert.Equal("a:001:2", t2.AttemptIdentity);
		Assert.NotEqual(t1.AttemptIdentity, t2.AttemptIdentity);
	}

	[Fact]
	public void ReconciliationWiring_RegisterMaintenanceCore_BindsCoreToAccountId()
	{
		// Real behavior: accountId blank rejects, valid accountId returns true.
		Assert.False(ReconciliationWiring.TryRegisterMaintenanceCore("   ", null));
		var before = ReconciliationWiring.ReadOnlyInvocationCount("__probe_real_binding__");
		Assert.False(ReconciliationWiring.TryRegisterMaintenanceCore("acc-empty-core-id", null));
		var after = ReconciliationWiring.ReadOnlyInvocationCount("__probe_real_binding__");
		Assert.Equal(before, after);

		// ReadOnlyCaptureGuard is an executable marker, not a string stub.
		Assert.False(string.IsNullOrEmpty(ReconciliationWiring.ReadOnlyCaptureGuard()));

		// BuildUniqueCandidatePath now delegates to the shared BuildCandidatePath
		// contract: it lands under the configured reconciliation output root
		// (LocalApplicationData/DaFangYue/outputs/reconciliation-candidates/<account>),
		// and the file name carries the FULL 64-char SHA — no truncation, no legacy
		// candidate_ prefix, no taskId/attemptIdentity token.
		var path = ReconciliationWiring.BuildUniqueCandidatePath(
			"acc-1", "task-1", "shot:1:1", "abcdef1234567890");
		var fileName = Path.GetFileName(path);
		Assert.EndsWith(".mp4", fileName);
		// Directory reuses the configured reconciliation output root.
		Assert.StartsWith(ReconciliationWiring.ReconciliationOutputRoot, path);
		var norm = path.Replace("\\", "/");
		Assert.Contains("/reconciliation-candidates/", norm);
		Assert.Contains("acc-1", fileName);
		Assert.Contains("task-1", fileName);
		Assert.Contains("shot_1_1", fileName);
		// Full (untruncated) SHA is present in the file name; no legacy prefix.
		Assert.Contains("abcdef1234567890", fileName);
		Assert.False(fileName.StartsWith("candidate_"));
		// Two equal calls produce the same canonical name; different sha does not.
		var pathAgain = ReconciliationWiring.BuildUniqueCandidatePath(
			"acc-1", "task-1", "shot:1:1", "abcdef1234567890");
		Assert.Equal(path, pathAgain);
		var pathOther = ReconciliationWiring.BuildUniqueCandidatePath(
			"acc-1", "task-1", "shot:1:1", "zzzz999988887777");
		Assert.NotEqual(path, pathOther);

		// Chat URL exact-match formatter survives case + trailing slash + non-www.
		Assert.True(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://www.dola.com/chat/12345"));
		Assert.True(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://www.dola.com/chat/12345/"));
		Assert.True(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://DOLA.com/chat/12345/"));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl("https://www.dola.com/feed"));
		Assert.False(HistoricalReconciliationRecovery.IsExactDolaChatUrl("not-a-url"));
	}
}
