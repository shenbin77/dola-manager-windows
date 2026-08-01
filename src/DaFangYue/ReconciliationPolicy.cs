namespace DaFangYue;

public static class ReconciliationPolicy
{
	public static bool ShouldContinuePolling(TaskStatus status) =>
		status == TaskStatus.AwaitingReconciliation;

	public static bool ShouldNotifyTerminalCompletion(TaskStatus status) =>
		status is TaskStatus.Completed or TaskStatus.Failed;

	public static bool CanAdoptMedia(MediaItem item, VideoTask task) =>
		ParallelExecutionSafetyPolicy.IsMediaForTask(item, task);
}
