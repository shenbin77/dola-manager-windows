using System;
using System.Linq;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class TwelveWayMediaIsolationTests
{
    [Fact]
    public void TwelveConcurrentAccounts_OnlyAcceptTheirExactAttemptIdentity()
    {
        var tasks = Enumerable.Range(0, 12).Select(index => new VideoTask
        {
            Id = $"task-{index:00}",
            ShotId = $"shot-{index:00}",
            Attempt = 1,
            AssignedAccountId = $"dola-{index:00}"
        }).ToArray();
        var media = tasks.Select(task => new MediaItem
        {
            Type = "视频",
            Url = $"https://video/{task.Id}.mp4",
            AccountId = task.AssignedAccountId,
            TaskId = task.AttemptIdentity,
            AddedTime = DateTime.Now
        }).ToArray();

        foreach (var task in tasks)
        {
            var matches = media.Where(item => ParallelExecutionSafetyPolicy.IsMediaForTask(item, task)).ToArray();
            Assert.Single(matches);
            Assert.Equal(task.AttemptIdentity, matches[0].TaskId);
        }
    }

    [Fact]
    public void SameAccountMedia_FromPreviousAttempt_IsNeverAccepted()
    {
        var task = new VideoTask { Id = "task-a", ShotId = "shot-1", Attempt = 2, AssignedAccountId = "dola-a" };
        var stale = new MediaItem
        {
            Type = "视频",
            Url = "https://video/stale.mp4",
            AccountId = "dola-a",
            TaskId = "task-a:shot-1:1",
            AddedTime = DateTime.Now
        };

        Assert.False(ParallelExecutionSafetyPolicy.IsMediaForTask(stale, task));
    }
}