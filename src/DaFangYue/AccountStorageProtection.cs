namespace DaFangYue;

public static class AccountStorageProtection
{
	public static bool IsSessionOnly(AccountInfo account) =>
		account.LoginState == AccountLoginState.LoggedIn && !account.HasPassword;

	public static bool CanClearBrowserData(AccountInfo account, bool explicitUserConsent) =>
		explicitUserConsent && !IsSessionOnly(account);

	public static bool CanRemoveMetadata(AccountInfo account) => !IsSessionOnly(account);
}
