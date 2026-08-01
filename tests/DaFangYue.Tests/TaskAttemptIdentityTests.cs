using Xunit;

namespace DaFangYue.Tests;

public class TaskAttemptIdentityTests
{
    [Fact]
    public void VideoTask_AttemptIdentity_CombinesTaskShotAndAttempt()
    {
        var task = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 2 };

        Assert.Equal("episode-1:003:2", task.AttemptIdentity);
    }

    [Fact]
    public void VideoTask_Attempt_ClampsToOne()
    {
        var task = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 0 };

        Assert.Equal(1, task.Attempt);
        Assert.Equal("episode-1:003:1", task.AttemptIdentity);
    }

    [Fact]
    public void VideoTask_PromptDigest_IsStableAndDetectsChanges()
    {
        var first = new VideoTask { Prompt = "same prompt" };
        var second = new VideoTask { Prompt = "same prompt" };
        var changed = new VideoTask { Prompt = "different prompt" };

        Assert.Equal(first.PromptDigest, second.PromptDigest);
        Assert.NotEqual(first.PromptDigest, changed.PromptDigest);
    }

    [Fact]
    public void TaskAttemptContract_DetectsResumeAndConflict()
    {
        var existing = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 1, Prompt = "prompt-a" };
        var duplicate = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 1, Prompt = "prompt-a" };
        var conflict = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 1, Prompt = "prompt-b" };
        var nextAttempt = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 2, Prompt = "prompt-a" };

        Assert.Equal(TaskAttemptMatch.ResumeExisting, TaskAttemptContract.Compare(existing, duplicate));
        Assert.Equal(TaskAttemptMatch.IdentityConflict, TaskAttemptContract.Compare(existing, conflict));
        Assert.Equal(TaskAttemptMatch.DifferentAttempt, TaskAttemptContract.Compare(existing, nextAttempt));
    }

    [Fact]
    public void TaskAttemptContract_LegacyReceiptWithoutDigestStillBlocksSameAttempt()
    {
        var existing = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 1, PromptDigest = "" };
        var incoming = new VideoTask { Id = "episode-1", ShotId = "003", Attempt = 1, Prompt = "new prompt" };

        Assert.Equal(TaskAttemptMatch.ResumeExisting, TaskAttemptContract.Compare(existing, incoming));
    }

    [Fact]
    public void TaskAttemptContract_RejectsSameAttemptWithDifferentGenerationSpec()
    {
        var existing = new VideoTask
        {
            Id = "episode-1", ShotId = "003", Attempt = 1, Prompt = "same",
            Duration = "10", Ratio = "9:16"
        };
        var changed = new VideoTask
        {
            Id = "episode-1", ShotId = "003", Attempt = 1, Prompt = "same",
            Duration = "10", Ratio = "16:9"
        };

        Assert.Equal(TaskAttemptMatch.IdentityConflict, TaskAttemptContract.Compare(existing, changed));
    }
}
