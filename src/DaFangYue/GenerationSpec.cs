using System;

namespace DaFangYue;

public static class GenerationSpec
{
	public const string DefaultDuration = "10";
	public const string DefaultRatio = "16:9";

	public static bool TryNormalizeDuration(string? value, out string normalized)
	{
		normalized = (value ?? "").Trim();
		if (normalized.EndsWith("s", StringComparison.OrdinalIgnoreCase))
			normalized = normalized[..^1].Trim();
		return normalized is "5" or "10" or "15";
	}

	public static bool TryNormalizeRatio(string? value, out string normalized)
	{
		normalized = (value ?? "").Trim().Replace("：", ":", StringComparison.Ordinal);
		return normalized is "1:1" or "3:4" or "4:3" or "9:16" or "16:9" or "21:9";
	}

	public static string RequireDuration(string? value)
	{
		if (TryNormalizeDuration(value, out var normalized)) return normalized;
		throw new ArgumentException($"不支持的视频时长：{value}", nameof(value));
	}

	public static string RequireRatio(string? value)
	{
		if (TryNormalizeRatio(value, out var normalized)) return normalized;
		throw new ArgumentException($"不支持的视频比例：{value}", nameof(value));
	}
}
