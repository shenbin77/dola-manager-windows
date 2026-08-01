using System;
using System.Collections.Generic;
using System.Linq;

namespace DaFangYue;

public static class ParallelExecutionSafetyPolicy
{
	public static bool CanUseAccountUnawareCdp(int effectiveConcurrency) =>
		effectiveConcurrency <= 1;

	/// <summary>
	/// 精确匹配：要求 Type=视频 + AccountId 精确相等 + TaskId(AttemptIdentity) 精确相等。
	/// 这是默认的严格匹配策略，E2E 执行期优先使用。
	/// </summary>
	public static bool IsMediaForTask(MediaItem item, VideoTask task)
	{
		ArgumentNullException.ThrowIfNull(item);
		ArgumentNullException.ThrowIfNull(task);
		if (!string.Equals(item.Type, "视频", StringComparison.OrdinalIgnoreCase)
			|| string.IsNullOrWhiteSpace(item.Url)
			|| string.IsNullOrWhiteSpace(task.AssignedAccountId)
			|| !string.Equals(item.AccountId, task.AssignedAccountId, StringComparison.OrdinalIgnoreCase))
			return false;

		return !string.IsNullOrWhiteSpace(item.TaskId)
			&& string.Equals(item.TaskId, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// 放宽匹配（reconciliation 兜底）：当精确匹配失败时使用。
	/// 匹配条件：
	///   1. Type = "视频"
	///   2. AccountId 与任务分配账号一致（同账号作用域安全边界）
	///   3. 媒资 AddedTime 落在任务的「开始时间前后 5 分钟」窗口内
	/// 安全保证：PerAccountConcurrency=1 保证同一账号同时只有一任务 → 不会误吞他人视频。
	/// </summary>
	public static MediaItem? SelectReconcilableMedia(
		IReadOnlyList<MediaItem> items,
		VideoTask task,
		bool allowRelaxed = false)
	{
		if (items == null || items.Count == 0) return null;

		// 优先精确匹配
		var exact = items.FirstOrDefault(i => IsMediaForTask(i, task));
		if (exact != null) return exact;

		// 不允许放宽匹配时返回空
		if (!allowRelaxed) return null;

		var now = DateTime.Now;
		var taskStart = task.CreatedTime;
		if (taskStart == default && task.StartTime.HasValue)
			taskStart = task.StartTime.Value;
		if (taskStart == default) taskStart = now.AddMinutes(-10); // 兜底：取 10 分钟前

		var windowMin = taskStart.AddMinutes(-5);
		var windowMax = now.AddMinutes(2); // 向后宽容 2 分钟（下载延迟）

		return items
			.Where(i => string.Equals(i.Type, "视频", StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(i.Url)
				&& string.Equals(i.AccountId, task.AssignedAccountId, StringComparison.OrdinalIgnoreCase)
				&& i.AddedTime >= windowMin
				&& i.AddedTime <= windowMax)
			.OrderByDescending(i => i.DownloadedTime ?? i.AddedTime)
			.FirstOrDefault();
	}

	/// <summary>
	/// 判断媒资是否可通过放宽匹配规则认领给指定任务（用于 E2E 执行期提前认领）。
	/// </summary>
	public static bool IsMediaForTaskRelaxed(MediaItem item, VideoTask task)
	{
		if (IsMediaForTask(item, task)) return true;

		var now = DateTime.Now;
		var taskStart = task.CreatedTime;
		if (taskStart == default && task.StartTime.HasValue)
			taskStart = task.StartTime.Value;
		if (taskStart == default) return false;

		var windowMin = taskStart.AddMinutes(-5);
		var windowMax = now.AddMinutes(2);

		return string.Equals(item.Type, "视频", StringComparison.OrdinalIgnoreCase)
			&& !string.IsNullOrWhiteSpace(item.Url)
			&& string.Equals(item.AccountId, task.AssignedAccountId, StringComparison.OrdinalIgnoreCase)
			&& item.AddedTime >= windowMin
			&& item.AddedTime <= windowMax;
	}
}
