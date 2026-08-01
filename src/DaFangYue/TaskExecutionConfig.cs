using System;

namespace DaFangYue;

public sealed class TaskExecutionConfig
{
	public const int MaxSupportedConcurrency = 12;

	public int MaxConcurrency { get; set; } = 1;
	public int PerAccountConcurrency => 1;
	public int JitterMinSeconds { get; set; } = 30;
	public int JitterMaxSeconds { get; set; } = 90;
	public int PerAccountCooldownSeconds { get; set; } = 60;

	public int EffectiveMaxConcurrency => Math.Clamp(MaxConcurrency, 1, MaxSupportedConcurrency);
	public int EffectiveJitterMinSeconds => Math.Max(0, JitterMinSeconds);
	public int EffectiveJitterMaxSeconds => Math.Max(EffectiveJitterMinSeconds, JitterMaxSeconds);
	public int EffectivePerAccountCooldownSeconds => Math.Max(0, PerAccountCooldownSeconds);
}
