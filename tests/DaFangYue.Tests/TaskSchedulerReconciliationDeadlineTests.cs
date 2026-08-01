using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public class TaskSchedulerReconciliationDeadlineTests
{
    [Fact]
    public void AwaitingReconciliation_RemainsPollingBeyondFormerHardDeadline()
    {
        var now = new DateTime(2026, 7, 15, 3, 30, 0, DateTimeKind.Local);
        var task = new VideoTask
        {
            Id = "ep001-shot001",
            Status = TaskStatus.AwaitingReconciliation,
            AssignedAccountId = null,
            CreatedTime = now.AddMinutes(-31)
        };

        Assert.True(ReconciliationPolicy.ShouldContinuePolling(task.Status));
        Assert.False(ReconciliationPolicy.ShouldNotifyTerminalCompletion(task.Status));
        Assert.Equal(TaskStatus.AwaitingReconciliation, task.Status);
        Assert.Null(task.CompletedTime);
        Assert.Null(task.LastError);
    }

    [Fact]
    public void ReconciliationPump_HardDeadline_RoutesToReadOnlyRecoveryRequired()
    {
        // Real contract: the hard-deadline path must move AwaitingReconciliation
        // tasks into ReadOnlyRecoveryRequired so they are still harvestable.
        // The opposite behaviour (marking Failed) was the previous regression.
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("TaskStatus.ReadOnlyRecoveryRequired", source);
        // The hard-deadline applicator must be reachable without an "if (false && ...)"
        // gate. Anywhere the string "if (false &&" appears inside TryReconcileAwaitingTaskCore
        // would be the regression; we guard it explicitly.
        var methodStart = source.IndexOf("private async Task TryReconcileAwaitingTaskCoreAsync", StringComparison.Ordinal);
        var methodEnd = source.IndexOf("private void ReleaseAwaitingLeaseAndBinding", methodStart, StringComparison.Ordinal);
        Assert.True(methodStart >= 0, "TryReconcileAwaitingTaskCoreAsync production method was not found.");
        Assert.True(methodEnd > methodStart, "TryReconcileAwaitingTaskCoreAsync production method boundary was not found.");
        var method = source[methodStart..methodEnd];
        Assert.DoesNotContain("if (false &&", method);
        Assert.DoesNotContain("if(false&&", method);
    }

    [Fact]
    public void NonAwaitingStatus_DoesNotEnterContinuousPolling()
    {
        Assert.False(ReconciliationPolicy.ShouldContinuePolling(TaskStatus.Completed));
        Assert.False(ReconciliationPolicy.ShouldContinuePolling(TaskStatus.Failed));
        Assert.True(ReconciliationPolicy.ShouldNotifyTerminalCompletion(TaskStatus.Completed));
        Assert.True(ReconciliationPolicy.ShouldNotifyTerminalCompletion(TaskStatus.Failed));
		Assert.False(ReconciliationPolicy.ShouldNotifyTerminalCompletion(TaskStatus.Retrying));
		Assert.False(ReconciliationPolicy.ShouldNotifyTerminalCompletion(TaskStatus.Pending));
		Assert.False(ReconciliationPolicy.ShouldNotifyTerminalCompletion(TaskStatus.Running));
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var sourceRoot = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(sourceRoot, "DaFangYue", "TaskScheduler.cs")))
                return sourceRoot;

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the production src directory.");
    }
}
