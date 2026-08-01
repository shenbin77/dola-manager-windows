using System;
using System.Collections.Generic;
using System.IO;

namespace DaFangYue;

public static class FfmpegLocator
{
	public static string? ResolveFfmpegPath() => ResolveToolPath("ffmpeg.exe");

	public static string? ResolveFfprobePath() => ResolveToolPath("ffprobe.exe");

	public static string MissingFfmpegMessage =>
		"缺少 ffmpeg.exe，无法生成可播放预览；请放到程序目录的 tools\\ffmpeg\\ffmpeg.exe。";

	public static string MissingFfprobeMessage =>
		"缺少 ffprobe.exe，无法读取视频尺寸；请放到程序目录的 tools\\ffmpeg\\ffprobe.exe。";

	public static string? ResolveToolPath(string toolName, string? appBaseDirectory, string? currentDirectory, string? pathEnvironment)
	{
		foreach (var candidate in BuildLocalCandidates(toolName, appBaseDirectory, currentDirectory))
		{
			if (File.Exists(candidate))
				return candidate;
		}

		return FindOnPath(toolName, pathEnvironment);
	}

	private static string? ResolveToolPath(string toolName) =>
		ResolveToolPath(toolName, AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable("PATH"));

	private static IEnumerable<string> BuildLocalCandidates(string toolName, string? appBaseDirectory, string? currentDirectory)
	{
		foreach (var directory in UniqueDirectories(appBaseDirectory, currentDirectory))
		{
			yield return Path.Combine(directory, "tools", "ffmpeg", toolName);
			yield return Path.Combine(directory, toolName);
		}
	}

	private static IEnumerable<string> UniqueDirectories(params string?[] directories)
	{
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var directory in directories)
		{
			if (string.IsNullOrWhiteSpace(directory)) continue;
			var fullPath = Path.GetFullPath(directory);
			if (seen.Add(fullPath))
				yield return fullPath;
		}
	}

	private static string? FindOnPath(string toolName, string? pathEnvironment)
	{
		if (string.IsNullOrWhiteSpace(pathEnvironment))
			return null;

		foreach (var directory in pathEnvironment.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			try
			{
				var candidate = Path.Combine(directory.Trim('"'), toolName);
				if (File.Exists(candidate))
					return candidate;
			}
			catch (Exception ex)
			{
				App.LogException("FfmpegLocator.Path", ex);
			}
		}

		return null;
	}
}
