using System;
using System.Text.RegularExpressions;

namespace DaFangYue;

public static class DeletedAccountCleanupPolicy
{
	private static readonly Regex DeletedEvidence = new(
		@"deletedaccount|账[号號]已被删除|帐[号號]已被删除|account (?:has been |was )?deleted|couldn['’]?t find your google account|google account.*not found",
		RegexOptions.IgnoreCase | RegexOptions.Compiled);
	private static readonly Regex PolicyBlockedEvidence = new(
		@"两步验证政策|2[- ]step verification policy|organization(?:'s)? 2[- ]step verification",
		RegexOptions.IgnoreCase | RegexOptions.Compiled);
	private static readonly TimeSpan StrictCheckFreshness = TimeSpan.FromMinutes(10);

	public static bool CanPurge(AccountInfo account, bool allowPolicyBlocked = false)
	{
		if (account.Type != AccountType.Dola) return false;
		if (account.LoginState != AccountLoginState.LoggedOut) return false;
		if (AccountStorageProtection.IsSessionOnly(account)) return false;
		var evidence = account.AutoLoginBlockedReason ?? "";
		if (DeletedEvidence.IsMatch(evidence)) return true;
		return allowPolicyBlocked
			&& PolicyBlockedEvidence.IsMatch(evidence)
			&& account.LastCheckedAt is { } checkedAt
			&& DateTime.Now - checkedAt <= StrictCheckFreshness;
	}
}
