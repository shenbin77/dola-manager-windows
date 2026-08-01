using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DaFangYue;

public static class RuntimeSessionSafety
{
	public static IReadOnlyList<TKey> SnapshotKeys<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> source)
		where TKey : notnull => source.Keys.ToArray();

	public static async Task AwaitNestedAsync(Task<Task> operation)
	{
		var inner = await operation.ConfigureAwait(false);
		await inner.ConfigureAwait(false);
	}

	public static bool CanAutomaticallySuspend(AccountInfo account) =>
		account.Type != AccountType.Dola && account.LoginState != AccountLoginState.LoggedIn;

	public static bool CanAutomaticallyRecycle(AccountInfo account) =>
		account.Type != AccountType.Dola && account.LoginState != AccountLoginState.LoggedIn;
}
