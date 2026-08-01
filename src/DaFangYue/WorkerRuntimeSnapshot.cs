using System;
using System.Collections.Generic;
using System.Linq;

namespace DaFangYue;

public sealed record WorkerSlotSnapshot(
	int Slot,
	string State,
	string TaskId,
	string Episode,
	string ShotId,
	string AccountId,
	int Attempt,
	DateTime? StartedAt);

public sealed record LoginWorkerLaneSnapshot(bool Active, int QueueLength);

public sealed record WorkerRuntimeSnapshot(
	int ConfiguredCapacity,
	int EffectiveCapacity,
	int RunningCount,
	int PendingCount,
	int AwaitingReconciliationCount,
	int CompletedCount,
	int FailedCount,
	int LeasedAccountCount,
	int EligibleAccountCount,
	string RiskMode,
	string DowngradeReason,
	IReadOnlyList<WorkerSlotSnapshot> VideoSlots,
	LoginWorkerLaneSnapshot LoginLane);

public static class WorkerRuntimeSnapshotBuilder
{
	public static WorkerRuntimeSnapshot Build(
		int configuredCapacity,
		int effectiveCapacity,
		IEnumerable<VideoTask> tasks,
		int leasedAccountCount,
		int eligibleAccountCount,
		bool loginActive,
		int loginQueueLength,
		string riskMode,
		string downgradeReason)
	{
		configuredCapacity = Math.Max(1, configuredCapacity);
		effectiveCapacity = Math.Clamp(effectiveCapacity, 1, configuredCapacity);
		var taskList = tasks.ToList();
		var running = taskList
			.Where(task => task.Status == TaskStatus.Running)
			.OrderBy(task => task.StartTime ?? DateTime.MaxValue)
			.ThenBy(task => task.Id, StringComparer.OrdinalIgnoreCase)
			.ToList();
		var visibleCapacity = Math.Max(configuredCapacity, running.Count);
		var slots = new List<WorkerSlotSnapshot>(visibleCapacity);

		for (var index = 0; index < visibleCapacity; index++)
		{
			if (index < running.Count)
			{
				var task = running[index];
				slots.Add(new WorkerSlotSnapshot(
					index + 1,
					"running",
					task.Id,
					task.Episode,
					task.ShotId,
					task.AssignedAccountId ?? "",
					task.Attempt,
					task.StartTime));
				continue;
			}

			var state = index < effectiveCapacity ? "idle" : "disabled";
			slots.Add(new WorkerSlotSnapshot(index + 1, state, "", "", "", "", 0, null));
		}

		return new WorkerRuntimeSnapshot(
			configuredCapacity,
			effectiveCapacity,
			running.Count,
			taskList.Count(task => task.Status is TaskStatus.Pending or TaskStatus.Retrying),
			taskList.Count(task => task.Status == TaskStatus.AwaitingReconciliation),
			taskList.Count(task => task.Status == TaskStatus.Completed),
			taskList.Count(task => task.Status == TaskStatus.Failed),
			Math.Max(0, leasedAccountCount),
			Math.Max(0, eligibleAccountCount),
			riskMode ?? "",
			downgradeReason ?? "",
			slots,
			new LoginWorkerLaneSnapshot(loginActive, Math.Max(0, loginQueueLength)));
	}
}
