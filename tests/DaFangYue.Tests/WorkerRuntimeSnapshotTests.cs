using System;
using System.Collections.Generic;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class WorkerRuntimeSnapshotTests
{
    [Fact]
    public void Build_FillsStableVideoSlotsAndKeepsLoginLaneSeparate()
    {
        var tasks = new List<VideoTask>
        {
            new()
            {
                Id = "task-b",
                Episode = "EP001",
                ShotId = "004",
                AssignedAccountId = "dola-b",
                Status = TaskStatus.Running,
                StartTime = new DateTime(2026, 7, 14, 10, 2, 0)
            },
            new()
            {
                Id = "task-a",
                Episode = "EP001",
                ShotId = "003",
                AssignedAccountId = "dola-a",
                Status = TaskStatus.Running,
                StartTime = new DateTime(2026, 7, 14, 10, 1, 0)
            },
            new() { Id = "task-pending", Status = TaskStatus.Pending },
            new() { Id = "task-recon", Status = TaskStatus.AwaitingReconciliation }
        };

        var snapshot = WorkerRuntimeSnapshotBuilder.Build(
            configuredCapacity: 3,
            effectiveCapacity: 3,
            tasks,
            leasedAccountCount: 3,
            eligibleAccountCount: 49,
            loginActive: true,
            loginQueueLength: 2,
            riskMode: "qualified_parallel",
            downgradeReason: "");

        Assert.Equal(3, snapshot.VideoSlots.Count);
        Assert.Equal("task-a", snapshot.VideoSlots[0].TaskId);
        Assert.Equal("task-b", snapshot.VideoSlots[1].TaskId);
        Assert.Equal("idle", snapshot.VideoSlots[2].State);
        Assert.Equal(2, snapshot.RunningCount);
        Assert.Equal(1, snapshot.PendingCount);
        Assert.Equal(1, snapshot.AwaitingReconciliationCount);
        Assert.True(snapshot.LoginLane.Active);
        Assert.Equal(2, snapshot.LoginLane.QueueLength);
        Assert.Equal(3, snapshot.LeasedAccountCount);
        Assert.Equal(49, snapshot.EligibleAccountCount);
    }

    [Fact]
    public void Build_ShowsDisabledSlotsWhenRiskControllerReducesConcurrency()
    {
        var snapshot = WorkerRuntimeSnapshotBuilder.Build(
            configuredCapacity: 3,
            effectiveCapacity: 1,
            Array.Empty<VideoTask>(),
            leasedAccountCount: 0,
            eligibleAccountCount: 0,
            loginActive: false,
            loginQueueLength: 0,
            riskMode: "conservative",
            downgradeReason: "session instability");

        Assert.Equal("idle", snapshot.VideoSlots[0].State);
        Assert.Equal("disabled", snapshot.VideoSlots[1].State);
        Assert.Equal("disabled", snapshot.VideoSlots[2].State);
        Assert.Equal("session instability", snapshot.DowngradeReason);
    }

    [Fact]
    public void Build_DoesNotHideRunningTasksWhenConfiguredCapacityWasReduced()
    {
        var tasks = new[]
        {
            new VideoTask { Id = "task-a", Status = TaskStatus.Running, StartTime = new DateTime(2026, 7, 14, 10, 0, 0) },
            new VideoTask { Id = "task-b", Status = TaskStatus.Running, StartTime = new DateTime(2026, 7, 14, 10, 1, 0) },
            new VideoTask { Id = "task-c", Status = TaskStatus.Running, StartTime = new DateTime(2026, 7, 14, 10, 2, 0) }
        };

        var snapshot = WorkerRuntimeSnapshotBuilder.Build(
            configuredCapacity: 1,
            effectiveCapacity: 1,
            tasks,
            leasedAccountCount: 3,
            eligibleAccountCount: 9,
            loginActive: false,
            loginQueueLength: 0,
            riskMode: "conservative",
            downgradeReason: "");

        Assert.Equal(3, snapshot.VideoSlots.Count);
        Assert.Equal(new[] { "task-a", "task-b", "task-c" }, snapshot.VideoSlots.Select(slot => slot.TaskId).ToArray());
        Assert.All(snapshot.VideoSlots, slot => Assert.Equal("running", slot.State));
    }
}
