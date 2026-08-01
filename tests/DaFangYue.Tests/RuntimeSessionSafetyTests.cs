using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DaFangYue.Tests;

public class RuntimeSessionSafetyTests
{
    [Fact]
    public void SnapshotKeys_RemainsStableWhenLiveDictionaryChanges()
    {
        var live = new Dictionary<string, int>
        {
            ["account-a"] = 1,
            ["account-b"] = 2
        };

        var snapshot = RuntimeSessionSafety.SnapshotKeys(live);
        live.Remove("account-a");
        live["account-c"] = 3;

        Assert.Equal(new[] { "account-a", "account-b" }, snapshot.OrderBy(x => x));
    }

    [Fact]
    public async Task AwaitNestedAsync_DoesNotFinishBeforeInnerOperation()
    {
        var inner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = RuntimeSessionSafety.AwaitNestedAsync(Task.FromResult(inner.Task));

        Assert.False(pending.IsCompleted);
        inner.SetResult();
        await pending;
    }

    [Fact]
    public void DolaAccount_IsNeverAutomaticallySuspendedOrRecycled()
    {
        var account = new AccountInfo
        {
            Id = "dola-session",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn
        };

        Assert.False(RuntimeSessionSafety.CanAutomaticallySuspend(account));
        Assert.False(RuntimeSessionSafety.CanAutomaticallyRecycle(account));
    }

    [Fact]
    public void DefaultAutomationPolicy_PreservesSessionsAndAvoidsBlindStartupRelogin()
    {
        var settings = new AppSettings();

        Assert.True(settings.PreserveDolaSessions);
        Assert.True(settings.AutoLoginImportedAccounts);
		Assert.True(settings.AutoLoginOnStartup);
    }
}
