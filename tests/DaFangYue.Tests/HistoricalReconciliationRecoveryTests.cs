using System;
using System.IO;
using System.Text.Json;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public sealed class HistoricalReconciliationRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dola-recovery-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExactCompletedEvidence_AcceptsDeadlineAndExplicitCanceled()
    {
        var deadline = NewTask("deadline", "account-a", "001", HistoricalReconciliationRecovery.HardDeadlinePrefix + ":expired");
        WriteSnapshot(deadline, "https://www.dola.com/chat/123456", "你的视频生成好了");
        Assert.True(HistoricalReconciliationRecovery.IsHardDeadline(deadline));
        Assert.True(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(deadline, out var first, out _));
        Assert.Equal(deadline.AttemptIdentity, first!.AttemptIdentity);

        var canceled = NewTask("cancel", "account-b", "002", "用户取消");
        WriteSnapshot(canceled, "https://www.dola.com/chat/998877", "你的视频生成好了");
        Assert.True(HistoricalReconciliationRecovery.IsUserCanceled(canceled));
        Assert.True(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(canceled, out _, out _));
    }

    [Fact]
    public void Evidence_RejectsCrossAccountNonDolaAndCanceledWithoutProof()
    {
        var cross = NewTask("cross", "account-a", "003", HistoricalReconciliationRecovery.HardDeadlinePrefix);
        WriteSnapshot(cross, "https://www.dola.com/chat/111", "你的视频生成好了", accountId: "account-b");
        Assert.False(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(cross, out _, out var mismatch));
        Assert.Equal("snapshot_identity_mismatch", mismatch);

        var wrongHost = NewTask("host", "account-a", "004", HistoricalReconciliationRecovery.HardDeadlinePrefix);
        WriteSnapshot(wrongHost, "https://example.com/chat/222", "你的视频生成好了");
        Assert.False(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(wrongHost, out _, out var badUrl));
        Assert.Equal("snapshot_chat_url_invalid", badUrl);

        var canceled = NewTask("no-proof", "account-a", "005", "用户取消");
        Assert.True(HistoricalReconciliationRecovery.IsUserCanceled(canceled));
        Assert.False(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(canceled, out _, out var missing));
        Assert.Equal("snapshot_missing", missing);
    }

    [Fact]
    public void ElevenHistoricalDeadlines_AreEligibleOnlyWithExactCompletionEvidence()
    {
        var tasks = Enumerable.Range(1, 11)
            .Select(i => NewTask("history-" + i, "account-" + i, i.ToString("000"), HistoricalReconciliationRecovery.HardDeadlinePrefix + ":expired"))
            .ToList();
        foreach (var task in tasks)
            WriteSnapshot(task, "https://www.dola.com/chat/" + (5000 + task.Attempt), "你的视频生成好了");

        var eligible = tasks.Count(task =>
            HistoricalReconciliationRecovery.IsHardDeadline(task)
            && HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(task, out _, out _));
        Assert.Equal(11, eligible);
    }

    [Fact]
    public void CandidateOutput_IsUniqueAndNeverOverwritesPrimary()
    {
        var task = NewTask("output", "account-a", "006", HistoricalReconciliationRecovery.HardDeadlinePrefix);
        task.OutputDirectory = Path.Combine(root, "clips");
        task.OutputFileName = "EP001_006.mp4";
        Directory.CreateDirectory(task.OutputDirectory);
        var primary = Path.Combine(task.OutputDirectory, task.OutputFileName);
        File.WriteAllText(primary, "primary");

        var first = HistoricalReconciliationRecovery.BuildUniqueCandidateOutputPath(task, new DateTime(2026, 7, 16, 1, 2, 3));
        File.WriteAllText(first, "candidate");
        var second = HistoricalReconciliationRecovery.BuildUniqueCandidateOutputPath(task, new DateTime(2026, 7, 16, 1, 2, 3));

        Assert.NotEqual(primary, first);
        Assert.NotEqual(first, second);
        Assert.Contains("_candidate_", first);
        Assert.Equal("primary", File.ReadAllText(primary));
    }

    [Fact]
    public void Wiring_IsReadOnlyExplicitAndRestartDurable()
    {
        var sourceRoot = FindSourceRoot();
        var scheduler = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "TaskScheduler.cs"));
        var main = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "MainWindow.cs"));
        var api = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "ApiServer.cs"));

        Assert.Contains("TryLoadExactCompletedEvidence(task, out evidence", scheduler);
        Assert.Contains("ApplyHistoricalReconciliationRecovery", scheduler);
        Assert.Contains("ApplyHistoricalReconciliationRecovery(IEnumerable<string> explicitTaskIds", scheduler);
        Assert.Contains("ReconciliationCaptureRefreshCount = ReadInt(", scheduler);
        Assert.Contains("\"ReconciliationCaptureRefreshCount\", \"reconciliationCaptureRefreshCount\"", scheduler);
        Assert.Contains("task.ReconciliationCaptureRefreshCount,", scheduler);
        var applyStart = scheduler.IndexOf("ApplyHistoricalReconciliationRecovery", StringComparison.Ordinal);
        var recoveryEngineStart = scheduler.IndexOf("BuildRecoveryEngine", StringComparison.Ordinal);
        Assert.True(applyStart >= 0, "ApplyHistoricalReconciliationRecovery must exist in TaskScheduler");
        Assert.True(recoveryEngineStart >= 0, "BuildRecoveryEngine must exist in TaskScheduler");
        Assert.Contains("BuildRecoveryEngine().RunAsync", scheduler);
        var recoveryBlock = scheduler.Substring(Math.Min(applyStart, recoveryEngineStart));
        Assert.DoesNotContain("EnqueueTask(task)", recoveryBlock);
        // The recovery Apply must NEVER mark a task Completed by simply
        // inheriting evidence.ChatUrl as MediaUrl – this catches the previous
        // "MediaUrl = ChatUrl" regression without spawning a webview.
        Assert.DoesNotContain("task.MediaUrl = evidence!.ChatUrl", recoveryBlock);
        Assert.DoesNotContain("task.MediaUrl = evidence.ChatUrl", recoveryBlock);

        Assert.Contains("RunLoginOperationAsync(async () =>", main);
        Assert.Contains("SetBrowserReadOnlyCaptureTarget", main);
        Assert.Contains("maintenanceCoreAccountIds[core] = accountId", main);
        Assert.Contains("ScanExactBoundDolaMediaUrlsAsync", main);
        Assert.Contains("ReadOnlyCapture suppresses request patching", main);

        Assert.Contains("/api/v1/tasks/reconciliation-recovery", api);
        Assert.Contains("explicit_task_ids_required", api);
        Assert.Contains("PreviewHistoricalReconciliationRecovery", api);

        // Hard-deadline re-route must move tasks to ReadOnlyRecoveryRequired,
        // never to Failed. Otherwise the reconciliation Apply cannot pick them
        // up later, which is what produced the original audit regression.
        Assert.Contains("TaskStatus.ReadOnlyRecoveryRequired", scheduler);
    }

    [Fact]
    public void Wiring_PreviewAndApply_ShareEligibilityPredicate()
    {
        // Real contract: the Preview endpoint and the Apply path must use the
        // SAME eligibility rule. The trap this catches is the historical
        // "Preview only Failed / Apply only AwaitingReconciliation" mismatch.
        var awaiting = new VideoTask
        {
            Id = "diag-2",
            ShotId = "001",
            Attempt = 1,
            Status = TaskStatus.AwaitingReconciliation,
            AssignedAccountId = "diag-acc"
        };
        var recoveryRequired = new VideoTask
        {
            Id = "diag-3",
            ShotId = "001",
            Attempt = 1,
            Status = TaskStatus.ReadOnlyRecoveryRequired,
            AssignedAccountId = "diag-acc",
            LastError = "ERROR:reconciliation_hard_deadline:超过硬截止，进入只读恢复态"
        };
        var pending = new VideoTask
        {
            Id = "diag-4",
            ShotId = "001",
            Attempt = 1,
            Status = TaskStatus.Pending,
            AssignedAccountId = "diag-acc"
        };
		var legacyFailedHardDeadline = new VideoTask
		{
			Id = "diag-legacy-hard-deadline",
			ShotId = "001",
			Attempt = 1,
			Status = TaskStatus.Failed,
			AssignedAccountId = "diag-acc",
			LastError = "ERROR:reconciliation_hard_deadline:legacy receipt"
		};
        Assert.True(DaFangYue.TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(awaiting));
        Assert.True(DaFangYue.TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(recoveryRequired));
		Assert.True(DaFangYue.TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(legacyFailedHardDeadline));
        Assert.False(DaFangYue.TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(pending));
    }

	[Theory]
	[InlineData("ERROR:reconciliation_hard_deadline:expired")]
	[InlineData("ERROR:hard_deadline:expired")]
	[InlineData("historical recovery hard_deadline after restart")]
	public void FailedExplicitHardDeadline_IsEligibleForExactEvidenceRecovery(string error)
	{
		var task = NewTask("legacy-hard-deadline", "diag-acc", "001", error);
		Assert.True(DaFangYue.TaskScheduler.IsExplicitFailedHardDeadline(task));
		Assert.True(DaFangYue.TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(task));

		// Eligibility never bypasses the existing six-field evidence gate.
		Assert.False(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(
			task, out _, out var reason));
		Assert.Equal("snapshot_missing", reason);
	}

	[Theory]
	[InlineData("ERROR:content_refused:hard_deadline diagnostic text")]
	[InlineData("用户取消 hard_deadline")]
	[InlineData("user canceled after hard_deadline")]
	[InlineData("ERROR:platform_timeout:polling exhausted")]
	[InlineData("ordinary failure")]
	[InlineData("")]
	public void FailedNonHardDeadlineClasses_AreRejected(string error)
	{
		var task = NewTask("failed-not-recoverable", "diag-acc", "001", error);
		Assert.False(DaFangYue.TaskScheduler.IsExplicitFailedHardDeadline(task));
		Assert.False(DaFangYue.TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(task));
	}

	[Fact]
	public void LegacyMissingShot_StrictEvidence_DerivesWithoutMutatingPreviewState()
	{
		var task = NewTask("凡人修蛊传_EP001_008_p33a55081_a47f56772", "account-008", "",
			"ERROR:reconciliation_hard_deadline:legacy");
		task.Prompt = "exact legacy prompt";
		WriteSnapshot(task, "https://www.dola.com/chat/8008", "你的视频生成好了",
			promptDigest: task.PromptDigest);

		Assert.True(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(
			task, out var evidence, out var reason));
		Assert.Equal("eligible", reason);
		Assert.Equal("008", evidence!.DerivedShotId);
		Assert.Equal("", task.ShotId); // Preview/evidence read is mutation-free.
	}

	[Fact]
	public void LegacyMissingShot_MissingSnapshotDigest_AcceptsExactOutboxDigestPrefix()
	{
		const string digest = "655060ebff1508e0ea0cd4efc2525bb56fa6870e7c1639c85c2f735b80fec12a";
		var task = NewTask("The_Cursed_Brew_EP001_008_p655060eb_a009f62ae", "account-008", "",
			"ERROR:reconciliation_hard_deadline:legacy");
		task.PromptDigest = digest;
		// null serializes as a missing/empty value to the production GetString path.
		WriteSnapshot(task, "https://www.dola.com/chat/38416012196586513", "你的视频生成好了",
			promptDigest: null);

		Assert.True(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(
			task, out var evidence, out var reason));
		Assert.Equal("eligible", reason);
		Assert.Equal("008", evidence!.DerivedShotId);
		Assert.Equal("", task.ShotId);
	}

	[Theory]
	[InlineData("The_Cursed_Brew_EP001_008_pdeadbeef_a009f62ae", "655060ebff1508e0ea0cd4efc2525bb56fa6870e7c1639c85c2f735b80fec12a", null)]
	[InlineData("The_Cursed_Brew_EP001_008_p655060eb_a009f62ae", "655060eb", null)]
	[InlineData("The_Cursed_Brew_EP001_008_p655060eb_a009f62ae", "655060ebff1508e0ea0cd4efc2525bb56fa6870e7c1639c85c2f735b80fec12a", "655060ebff1508e0ea0cd4efc2525bb56fa6870e7c1639c85c2f735b80fec12b")]
	public void LegacyMissingShot_DigestFallbackRejectsMismatch(
		string taskId, string taskDigest, string? snapshotDigest)
	{
		var task = NewTask(taskId, "account-008", "", "ERROR:reconciliation_hard_deadline:legacy");
		task.PromptDigest = taskDigest;
		WriteSnapshot(task, "https://www.dola.com/chat/38416012196586513", "你的视频生成好了",
			promptDigest: snapshotDigest);
		Assert.False(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(task, out _, out _));
	}

	[Fact]
	public void LegacyMissingShot_RejectsNewOldTaskStitchingAndAmbiguousIdentity()
	{
		var cases = new[]
		{
			(id: "bad-id", snapshotTaskId: "bad-id", snapshotShot: "", snapshotAttemptIdentity: "bad-id::1", account: "account-008", digest: "exact"),
			(id: "show_EP001_008_pone_EP002_009_ptwo", snapshotTaskId: "show_EP001_008_pone_EP002_009_ptwo", snapshotShot: "", snapshotAttemptIdentity: "show_EP001_008_pone_EP002_009_ptwo::1", account: "account-008", digest: "exact"),
			(id: "show_EP001_008_pone", snapshotTaskId: "other_EP001_008_pone", snapshotShot: "", snapshotAttemptIdentity: "show_EP001_008_pone::1", account: "account-008", digest: "exact"),
			(id: "show_EP001_008_pone", snapshotTaskId: "show_EP001_008_pone", snapshotShot: "008", snapshotAttemptIdentity: "show_EP001_008_pone::1", account: "account-008", digest: "exact"),
			(id: "show_EP001_008_pone", snapshotTaskId: "show_EP001_008_pone", snapshotShot: "", snapshotAttemptIdentity: "show_EP001_008_pone:008:1", account: "account-008", digest: "exact"),
			(id: "show_EP001_008_pone", snapshotTaskId: "show_EP001_008_pone", snapshotShot: "", snapshotAttemptIdentity: "show_EP001_008_pone::1", account: "other-account", digest: "exact"),
			(id: "show_EP001_008_pone", snapshotTaskId: "show_EP001_008_pone", snapshotShot: "", snapshotAttemptIdentity: "show_EP001_008_pone::1", account: "account-008", digest: "different")
		};

		for (var i = 0; i < cases.Length; i++)
		{
			var c = cases[i];
			var task = NewTask(c.id, "account-008", "", "ERROR:reconciliation_hard_deadline:legacy");
			task.TaskDir = Path.Combine(root, "strict-negative-" + i);
			task.PromptDigest = "exact";
			WriteSnapshot(task, "https://www.dola.com/chat/8008", "你的视频生成好了",
				accountId: c.account, taskId: c.snapshotTaskId, shotId: c.snapshotShot,
				attemptIdentity: c.snapshotAttemptIdentity, promptDigest: c.digest);
			Assert.False(HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(
				task, out _, out _), $"case {i} must not stitch legacy/new identity");
		}
	}

    private VideoTask NewTask(string id, string accountId, string shotId, string error) => new()
    {
        Id = id,
        ShotId = shotId,
        Attempt = 1,
        AssignedAccountId = accountId,
        Status = TaskStatus.Failed,
        LastError = error,
        TaskDir = Path.Combine(root, id),
        OutputDirectory = Path.Combine(root, "clips")
    };

	private static void WriteSnapshot(VideoTask task, string url, string body, string? accountId = null,
		string? taskId = null, string? shotId = null, string? attemptIdentity = null,
		string? promptDigest = null)
    {
        var proof = Path.Combine(task.TaskDir!, "proof");
        Directory.CreateDirectory(proof);
        var payload = new
        {
			taskId = taskId ?? task.Id,
			shotId = shotId ?? task.ShotId,
			attempt = task.Attempt,
			attemptIdentity = attemptIdentity ?? task.AttemptIdentity,
			accountId = accountId ?? task.AssignedAccountId,
			promptDigest,
            page = new { url, bodyTail = body }
        };
        File.WriteAllText(Path.Combine(proof, "reconciliation_snapshot.json"), JsonSerializer.Serialize(payload));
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
        throw new DirectoryNotFoundException();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
    }
}
