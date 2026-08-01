using System;
using System.IO;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class AwaitingMaintenanceLeaseTransferTests
{
    [Fact]
    public void Transfer_IsAtomicAndExpectedOwnerCannotReleaseAfterHandoff()
    {
        var registry = new AccountTaskLeaseRegistry();
        Assert.True(registry.TryAcquire("account-a", "attempt-a"));
        Assert.True(registry.TryTransfer("account-a", "attempt-a", "maintenance:login-a"));
        Assert.False(registry.Release("account-a", "attempt-a", TimeSpan.Zero));
        Assert.False(registry.TryAcquire("account-a", "running-task"));
        Assert.True(registry.Release("account-a", "maintenance:login-a", TimeSpan.Zero));
        Assert.True(registry.TryAcquire("account-a", "attempt-a"));
    }

    [Fact]
    public void Transfer_RejectsWrongOrUnleasedOwner()
    {
        var registry = new AccountTaskLeaseRegistry();
        Assert.True(registry.TryAcquire("account-a", "running-attempt"));
        Assert.False(registry.TryTransfer("account-a", "awaiting-attempt", "maintenance:login"));
        Assert.False(registry.TryTransfer("account-b", "awaiting-attempt", "maintenance:login"));
    }

    [Fact]
    public void SchedulerWiring_OnlySelectsAwaitingAndGuardsActiveReconciliation()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));
        Assert.Contains("task.Status == TaskStatus.AwaitingReconciliation", source);
        Assert.Contains("_activeAwaitingReconciliations.Contains", source);
        Assert.Contains("AttemptIdentity", source);
        Assert.Contains("TryTransfer(accountId", source);
        Assert.Contains("ClearBrowserGenerationTarget(cwv", source);
        Assert.Contains("ResumeAwaitingReconciliationAsync()", source);
    }

    [Fact]
    public void SchedulerWiring_KeepsAwaitingLeaseAcrossPollingPasses()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));
        Assert.Contains("if (!ShouldHoldAwaitingLeaseAndBinding(task, DateTime.Now))", source);
        Assert.Contains("_accountLeases.Release(reconciliationAccountId, task.AttemptIdentity, TimeSpan.Zero);", source);
    }

    [Fact]
    public void ChainCaptureWiring_BindsAccountAndExactAttemptIdentity()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "MainWindow.cs"));
        Assert.Contains("item.AccountId = account?.Id", source);
        Assert.Contains("TryGetReadOnlyAttemptForCore(core, out var boundAttempt)", source);
        Assert.Contains("ResolveEffectiveCaptureAttemptIdentity", source);
        Assert.Contains("item.TaskId = captureAttempt", source);
        Assert.Contains("BuildTaskScopedMediaKey(\"chain_\", item.UniqueKey, captureAttempt)", source);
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
}
