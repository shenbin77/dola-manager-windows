using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DaFangYue;

public static class MaterialThumbnailService
{
	private static readonly string ThumbnailDirectory = Path.Combine(App.AppDataDirectory, "material-thumbnails");

	public static string? GetCachedThumbnailPath(string videoPath)
	{
		if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath)) return null;
		var path = BuildThumbnailPath(videoPath);
		return File.Exists(path) ? path : null;
	}

	public static string? EnsureThumbnail(string videoPath)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath)) return null;
			var outputPath = BuildThumbnailPath(videoPath);
			if (File.Exists(outputPath)) return outputPath;

			var ffmpeg = FfmpegLocator.ResolveFfmpegPath();
			if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg)) return null;

			Directory.CreateDirectory(ThumbnailDirectory);
			var tempPath = outputPath + ".tmp.jpg";
			if (File.Exists(tempPath)) File.Delete(tempPath);
			var startInfo = ProcessLaunchPolicy.CreateRedirected(
				ffmpeg,
				"-y", "-ss", "00:00:01",
				"-i", videoPath,
				"-frames:v", "1",
				"-vf", "scale=240:-2",
				"-q:v", "3",
				tempPath);
			using var process = new Process
			{
				StartInfo = startInfo
			};
			process.Start();
			if (!process.WaitForExit(10000))
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch (Exception ex)
				{
					App.LogException("MaterialThumbnail.Kill", ex);
				}
				return null;
			}
			if (process.ExitCode != 0 || !File.Exists(tempPath)) return null;
			File.Move(tempPath, outputPath, overwrite: true);
			return outputPath;
		}
		catch (Exception ex)
		{
			App.LogException("MaterialThumbnail.Generate", ex);
			return null;
		}
	}

	private static string BuildThumbnailPath(string videoPath)
	{
		var fullPath = Path.GetFullPath(videoPath);
		var stamp = File.Exists(fullPath) ? File.GetLastWriteTimeUtc(fullPath).Ticks.ToString() : "";
		var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath + "|" + stamp))).ToLowerInvariant();
		return Path.Combine(ThumbnailDirectory, hash[..24] + ".jpg");
	}

}
