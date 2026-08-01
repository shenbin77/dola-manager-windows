namespace DaFangYue;

public enum QuotaFailoverAction
{
	RotateToAvailableAccount,
	WaitForTemporaryLease,
	FailAllAccountsExhausted
}
