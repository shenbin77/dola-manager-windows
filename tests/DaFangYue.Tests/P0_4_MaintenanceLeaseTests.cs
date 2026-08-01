using System;
using System.Collections.Generic;
using System.Linq;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// P0-4 real-behavior tests for the reconciliation-recovery apply endpoint's
/// maintenance-lease discipline.
///
/// The endpoint (ApiServer.ApplyHistoricalReconciliationRecovery) now:
///   1. resolves the distinct accounts the requested tasks touch,
///   2. acquires a per-account maintenance lease through
///      TryAcquireAffectedAccountLeases (mirroring the login endpoint's
///      per-account lease), reporting every acquisition to the observable
///      MaintenanceLeaseProbe,
///   3. runs the scheduler work on the UI thread via the Dispatcher, and
///   4. releases every lease in a finally block via ReleaseAffectedAccountLeases.
///
/// These tests exercise the EXACT shared lease-orchestration code the endpoint
/// delegates to, against a real AccountTaskLeaseRegistry, and assert the
/// observable probe signal — no source-string assertions are used. A full
/// end-to-end HTTP invocation additionally needs the WPF/WebView2 runtime, so
/// the lease-acquisition behavior itself is proven here directly.
/// </summary>
public sealed class P0_4_MaintenanceLeaseTests : IDisposable
{
    public P0_4_MaintenanceLeaseTests()
    {
        ApiServer.MaintenanceLeaseProbe.Reset();
    }

    public void Dispose()
    {
        ApiServer.MaintenanceLeaseProbe.Reset();
    }

    /// <summary>
    /// Binds the endpoint's lease delegates to a real registry, using the same
    /// "maintenance:{operationId}" owner the scheduler's TryAcquireMaintenanceLease
    /// uses. This is a faithful stand-in for the live scheduler lease lane.
    /// </summary>
    private static (Func<string, string, bool> Acquire, Func<string, string, bool> Release) Bind(AccountTaskLeaseRegistry registry)
    {
        return (
            (acc, op) => registry.TryAcquire(acc, "maintenance:" + op),
            (acc, op) => registry.Release(acc, "maintenance:" + op, TimeSpan.Zero));
    }

    [Fact]
    public void ApplyEndpoint_AcquiresOneObservableLeasePerAffectedAccount()
    {
        var registry = new AccountTaskLeaseRegistry();
        var (acquire, release) = Bind(registry);
        var op = "reconcile-recovery-test-1";

        var result = ApiServer.TryAcquireAffectedAccountLeases(
            new List<string> { "acc-1", "acc-2", "acc-1" }, op, acquire, release);

        // Real behavior: every DISTINCT account got a lease.
        Assert.True(result.AllAcquired);
        Assert.Equal(2, result.AcquiredAccounts.Count);
        Assert.Equal(2, registry.LeasedCount);
        Assert.False(registry.IsAvailable("acc-1"));
        Assert.False(registry.IsAvailable("acc-2"));

        // Real behavior: the observable probe recorded the acquisitions.
        Assert.Equal(2, ApiServer.MaintenanceLeaseProbe.AcquiredCount);
        Assert.Equal(0, ApiServer.MaintenanceLeaseProbe.ReleasedCount);
        Assert.All(ApiServer.MaintenanceLeaseProbe.Events, e =>
        {
            Assert.Equal("acquired", e.Kind);
            Assert.Equal(op, e.OperationId);
        });
    }

    [Fact]
    public void ApplyEndpoint_ReleasesLeaseInFinally_AndProbeRecordsIt()
    {
        var registry = new AccountTaskLeaseRegistry();
        var (acquire, release) = Bind(registry);
        var op = "reconcile-recovery-test-2";

        var result = ApiServer.TryAcquireAffectedAccountLeases(
            new List<string> { "acc-1", "acc-2" }, op, acquire, release);
        Assert.True(result.AllAcquired);

        // Simulate the endpoint's finally block.
        ApiServer.ReleaseAffectedAccountLeases(result.AcquiredAccounts, op, release);

        // Real behavior: leases are gone and the probe recorded the releases.
        Assert.Equal(0, registry.LeasedCount);
        Assert.True(registry.IsAvailable("acc-1"));
        Assert.True(registry.IsAvailable("acc-2"));
        Assert.Equal(2, ApiServer.MaintenanceLeaseProbe.AcquiredCount);
        Assert.Equal(2, ApiServer.MaintenanceLeaseProbe.ReleasedCount);

        // Order: both acquired first, then both released.
        var kinds = ApiServer.MaintenanceLeaseProbe.Events.Select(e => e.Kind).ToList();
        Assert.Equal(new[] { "acquired", "acquired", "released", "released" }, kinds);
    }

    [Fact]
    public void ApplyEndpoint_AbortsAndRollsBack_WhenAnyLeaseIsBusy()
    {
        var registry = new AccountTaskLeaseRegistry();
        // A real external maintenance op already holds acc-2.
        Assert.True(registry.TryAcquire("acc-2", "maintenance:other-op"));
        var (acquire, release) = Bind(registry);
        var op = "reconcile-recovery-test-3";

        var result = ApiServer.TryAcquireAffectedAccountLeases(
            new List<string> { "acc-1", "acc-2" }, op, acquire, release);

        // Real behavior: not all accounts could be leased -> caller must NOT proceed.
        Assert.False(result.AllAcquired);
        Assert.Empty(result.AcquiredAccounts);

        // Real behavior: the partial lease on acc-1 was rolled back; only the
        // pre-existing external holder remains on acc-2.
        Assert.Equal(1, registry.LeasedCount);
        Assert.True(registry.IsAvailable("acc-1"));
        Assert.False(registry.IsAvailable("acc-2"));

        // Real behavior: the probe shows acc-1 acquired then released (rollback);
        // acc-2 was never touched by this operation.
        Assert.Equal(1, ApiServer.MaintenanceLeaseProbe.AcquiredCount);
        Assert.Equal(1, ApiServer.MaintenanceLeaseProbe.ReleasedCount);
        Assert.Equal("acquired", ApiServer.MaintenanceLeaseProbe.Events[0].Kind);
        Assert.Equal("acc-1", ApiServer.MaintenanceLeaseProbe.Events[0].AccountId);
        Assert.Equal("released", ApiServer.MaintenanceLeaseProbe.Events[1].Kind);
        Assert.Equal("acc-1", ApiServer.MaintenanceLeaseProbe.Events[1].AccountId);
    }

    [Fact]
    public void ApplyEndpoint_WithNoAccountBoundTasks_TakesNoLease()
    {
        var registry = new AccountTaskLeaseRegistry();
        var (acquire, release) = Bind(registry);
        var op = "reconcile-recovery-test-4";

        // No account-bound tasks -> nothing to lock; the endpoint proceeds
        // without a lease (and must NOT report a false "maintenance_lease_busy").
        var result = ApiServer.TryAcquireAffectedAccountLeases(
            new List<string>(), op, acquire, release);

        Assert.True(result.AllAcquired);
        Assert.Empty(result.AcquiredAccounts);
        Assert.Equal(0, registry.LeasedCount);
        Assert.Equal(0, ApiServer.MaintenanceLeaseProbe.AcquiredCount);
    }
}
