using DaFangYue;
using System.Linq;
using Xunit;

namespace DaFangYue.Tests;

public class ParallelExecutionSafetyPolicyTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(9, false)]
    public void AccountUnawareCdp_IsDisabledWhenVideoConcurrencyExceedsOne(int concurrency, bool expected)
    {
        Assert.Equal(expected, ParallelExecutionSafetyPolicy.CanUseAccountUnawareCdp(concurrency));
    }

    [Fact]
    public void MediaMatch_RequiresTheLeasedAccountAndRejectsAnotherAttempt()
    {
        var task = new VideoTask
        {
            Id = "task-001",
            ShotId = "003",
            Attempt = 2,
            AssignedAccountId = "dola-a"
        };

        Assert.True(ParallelExecutionSafetyPolicy.IsMediaForTask(
            new MediaItem { Type = "视频", Url = "https://video/ok.mp4", AccountId = "dola-a", TaskId = task.AttemptIdentity },
            task));
        Assert.False(ParallelExecutionSafetyPolicy.IsMediaForTask(
            new MediaItem { Type = "视频", Url = "https://video/wrong-account.mp4", AccountId = "dola-b", TaskId = task.AttemptIdentity },
            task));
        Assert.False(ParallelExecutionSafetyPolicy.IsMediaForTask(
            new MediaItem { Type = "视频", Url = "https://video/wrong-attempt.mp4", AccountId = "dola-a", TaskId = "task-001:003:1" },
            task));
        Assert.False(ParallelExecutionSafetyPolicy.IsMediaForTask(
            new MediaItem { Type = "视频", Url = "https://video/unbound.mp4" },
            task));
    }

	[Fact]
	public void ReadOnlyAttempt_OverridesStaleGenerationAttempt_AndFallsBackAfterRelease()
	{
		Assert.Equal("recovery-attempt", ReconciliationWiring.ResolveEffectiveCaptureAttemptIdentity(
			" recovery-attempt ", "stale-generation-attempt"));
		Assert.Equal("generation-attempt", ReconciliationWiring.ResolveEffectiveCaptureAttemptIdentity(
			null, " generation-attempt "));
		Assert.Null(ReconciliationWiring.ResolveEffectiveCaptureAttemptIdentity("", " "));
	}

	[Fact]
	public void RecoveryMerge_UsesExactAccountAndAttempt_WithStableDeduplication()
	{
		var task = new VideoTask
		{
			Id = "task-recovery",
			ShotId = "007",
			Attempt = 2,
			AssignedAccountId = "account-a"
		};
		var local = new[]
		{
			"https://cdn.example/local.mp4",
			"https://cdn.example/duplicate.mp4"
		};
		var registered = new[]
		{
			new MediaItem { Type = "视频", Url = "https://cdn.example/duplicate.mp4", AccountId = "account-a", TaskId = task.AttemptIdentity },
			new MediaItem { Type = "视频", Url = "https://cdn.example/direct-video_mp4", AccountId = "account-a", TaskId = task.AttemptIdentity },
			new MediaItem { Type = "视频", Url = "https://cdn.example/wrong-account.mp4", AccountId = "account-b", TaskId = task.AttemptIdentity },
			new MediaItem { Type = "视频", Url = "https://cdn.example/wrong-attempt.mp4", AccountId = "account-a", TaskId = "task-recovery:007:1" },
			new MediaItem { Type = "视频", Url = "https://cdn.example/unbound.mp4", AccountId = "account-a", TaskId = "" }
		};

		var merged = ReconciliationWiring.MergeExactTaskMediaUrls(task, local, registered);

		Assert.Equal(new[]
		{
			"https://cdn.example/local.mp4",
			"https://cdn.example/duplicate.mp4",
			"https://cdn.example/direct-video_mp4"
		}, merged.ToArray());
	}
}
