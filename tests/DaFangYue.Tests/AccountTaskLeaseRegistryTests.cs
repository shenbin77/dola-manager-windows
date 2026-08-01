using System;
using Xunit;

namespace DaFangYue.Tests;

public class AccountTaskLeaseRegistryTests
{
    [Fact]
    public void SameAccount_CannotBeLeasedByTwoTasks()
    {
        var registry = new AccountTaskLeaseRegistry();

        Assert.True(registry.TryAcquire("account-a", "task-1"));
        Assert.False(registry.TryAcquire("account-a", "task-2"));
        Assert.Equal(1, registry.LeasedCount);
    }

    [Fact]
    public void DifferentAccounts_CanBeLeasedAtTheSameTime()
    {
        var registry = new AccountTaskLeaseRegistry();

        Assert.True(registry.TryAcquire("account-a", "task-1"));
        Assert.True(registry.TryAcquire("account-b", "task-2"));
        Assert.Equal(2, registry.LeasedCount);
    }

    [Fact]
    public void MaintenanceAndVideoWork_CannotLeaseTheSameAccount()
    {
        var registry = new AccountTaskLeaseRegistry();

        Assert.True(registry.TryAcquire("account-a", "maintenance:login-1"));
        Assert.False(registry.TryAcquire("account-a", "task-video-1"));
        Assert.True(registry.TryAcquire("account-b", "task-video-2"));

        Assert.True(registry.Release("account-a", "maintenance:login-1", TimeSpan.Zero));
        Assert.True(registry.TryAcquire("account-a", "task-video-1"));
    }

    [Fact]
    public void WrongTask_CannotReleaseAnotherTasksLease()
    {
        var registry = new AccountTaskLeaseRegistry();
        registry.TryAcquire("account-a", "task-1");

        Assert.False(registry.Release("account-a", "task-2", TimeSpan.Zero));
        Assert.False(registry.IsAvailable("account-a"));
    }

    [Fact]
    public void ReleasedAccount_RespectsCooldown()
    {
        var now = new DateTimeOffset(2026, 7, 10, 10, 0, 0, TimeSpan.Zero);
        var registry = new AccountTaskLeaseRegistry(() => now);
        registry.TryAcquire("account-a", "task-1");

        Assert.True(registry.Release("account-a", "task-1", TimeSpan.FromMinutes(1)));
        Assert.False(registry.IsAvailable("account-a"));
        Assert.False(registry.TryAcquire("account-a", "task-2"));

        now = now.AddMinutes(1);

        Assert.True(registry.IsAvailable("account-a"));
        Assert.True(registry.TryAcquire("account-a", "task-2"));
    }

    [Fact]
    public void Snapshot_DoesNotExposeTaskSecretsAndShowsLeaseState()
    {
        var registry = new AccountTaskLeaseRegistry();
        registry.TryAcquire("account-a", "task-1");

        var snapshot = registry.GetSnapshot();

        Assert.Single(snapshot);
        Assert.Equal("account-a", snapshot[0].AccountId);
        Assert.True(snapshot[0].IsLeased);
        Assert.Null(snapshot[0].CooldownUntil);
    }
}
