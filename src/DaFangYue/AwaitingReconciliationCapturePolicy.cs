using System;

namespace DaFangYue;

/// <summary>
/// Bounded, low-frequency WebView refresh policy used only to make DOLA replay
/// its existing chain/media responses. It never submits a generation request.
/// State lives on VideoTask so the bound survives receipt persistence/restart.
/// </summary>
public static class AwaitingReconciliationCapturePolicy
{
	public const int MaxRefreshes = 3;
	public static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(2);

	public static bool ShouldRefresh(VideoTask task, DateTime now)
	{
		ArgumentNullException.ThrowIfNull(task);
		if (task.Status != TaskStatus.AwaitingReconciliation) return false;
		if (task.ReconciliationCaptureRefreshCount >= MaxRefreshes) return false;
		return task.LastReconciliationCaptureRefreshAt is not { } last
			|| now - last >= MinimumInterval;
	}

	public static void RecordRefresh(VideoTask task, DateTime now)
	{
		ArgumentNullException.ThrowIfNull(task);
		task.ReconciliationCaptureRefreshCount++;
		task.LastReconciliationCaptureRefreshAt = now;
	}
}