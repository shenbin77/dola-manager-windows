namespace DaFangYue;

public enum TaskStatus
{
	Pending,
	Running,
	Completed,
	Failed,
	Retrying,
	AwaitingReconciliation,
	ReadOnlyRecoveryRequired
}
