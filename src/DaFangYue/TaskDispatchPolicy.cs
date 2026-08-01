using System;

namespace DaFangYue;

public static class TaskDispatchPolicy
{
	public static int AvailableSlots(TaskExecutionConfig config, int runningCount)
	{
		ArgumentNullException.ThrowIfNull(config);
		return AvailableSlots(config.EffectiveMaxConcurrency, runningCount);
	}

	public static int AvailableSlots(int effectiveMaxConcurrency, int runningCount) =>
		Math.Max(0, Math.Clamp(effectiveMaxConcurrency, 1, TaskExecutionConfig.MaxSupportedConcurrency) - Math.Max(0, runningCount));

	public static bool ShouldApplyStartJitter(int runningBeforeStart) => runningBeforeStart > 0;
}
