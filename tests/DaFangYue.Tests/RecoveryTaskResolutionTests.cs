using Xunit;

namespace DaFangYue.Tests;

public class RecoveryTaskResolutionTests
{
	[Fact]
	public void DuplicateTaskId_IsRejectedButExactAttemptIdentityIsSelected()
	{
		var first = new VideoTask { Id = "episode-1", ShotId = "001", Attempt = 1 };
		var second = new VideoTask { Id = "episode-1", ShotId = "002", Attempt = 1 };
		var tasks = new[] { first, second };

		var ambiguous = TaskScheduler.ResolveRecoveryTask(tasks, "episode-1");
		Assert.Null(ambiguous.Task);
		Assert.Equal("ambiguous_task_id", ambiguous.Error);

		var exact = TaskScheduler.ResolveRecoveryTask(tasks, second.AttemptIdentity);
		Assert.Same(second, exact.Task);
		Assert.Null(exact.Error);
	}

	[Fact]
	public void UniqueLegacyTaskId_RemainsCompatible()
	{
		var task = new VideoTask { Id = "unique", ShotId = "003", Attempt = 2 };

		var resolved = TaskScheduler.ResolveRecoveryTask(new[] { task }, "unique");

		Assert.Same(task, resolved.Task);
		Assert.Null(resolved.Error);
	}

	[Fact]
	public async Task RecoveryEngine_AmbiguousLegacyIdPerformsNoCaptureOrMutation()
	{
		var first = new VideoTask { Id = "duplicate", ShotId = "001", Attempt = 1, Status = DaFangYue.TaskStatus.ReadOnlyRecoveryRequired };
		var second = new VideoTask { Id = "duplicate", ShotId = "002", Attempt = 1, Status = DaFangYue.TaskStatus.ReadOnlyRecoveryRequired };
		var captures = 0;
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureTaskMedia = (_, _, _) =>
			{
				captures++;
				return System.Threading.Tasks.Task.FromResult(new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture());
			}
		};

		var report = await engine.RunAsync(new[] { first, second }, new[] { "duplicate" });

		Assert.Equal(0, captures);
		Assert.Single(report.Skipped);
		Assert.Equal("ambiguous_task_id", report.Skipped[0].Reason);
		Assert.Equal(DaFangYue.TaskStatus.ReadOnlyRecoveryRequired, first.Status);
		Assert.Equal(DaFangYue.TaskStatus.ReadOnlyRecoveryRequired, second.Status);
	}
}
