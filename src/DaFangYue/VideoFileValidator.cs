using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DaFangYue;

public static class VideoFileValidator
{
	public sealed record ProbeResult(bool Valid, string Reason, double DurationSeconds, int Width, int Height);

	public sealed record DetailedProbeResult(
		bool Valid,
		string Reason,
		bool FileExists,
		long FileSize,
		string Sha256,
		bool ProbeOk,
		double DurationSeconds,
		int Width,
		int Height,
		double Fps,
		bool HasAudio);

	public static bool LooksLikeMp4(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
			return false;

		var fileInfo = new FileInfo(path);
		if (fileInfo.Length < 12)
			return false;

		Span<byte> header = stackalloc byte[12];
		using var stream = File.OpenRead(path);
		if (stream.Read(header) != header.Length)
			return false;

		var boxSize = ((uint)header[0] << 24)
			| ((uint)header[1] << 16)
			| ((uint)header[2] << 8)
			| header[3];

		return boxSize >= 8
			&& header[4] == (byte)'f'
			&& header[5] == (byte)'t'
			&& header[6] == (byte)'y'
			&& header[7] == (byte)'p';
	}

	/// <summary>
	/// Production-grade validation: MP4 container, decodable video stream,
	/// non-zero dimensions, expected duration tolerance and expected aspect
	/// ratio tolerance. ffprobe ships beside the manager under tools/ffmpeg.
	/// </summary>
	public static ProbeResult ValidateForTask(
		string path,
		string? expectedDuration,
		string? expectedRatio,
		VideoValidationMode mode = VideoValidationMode.Loose)
	{
		var detailed = ProbeForTask(path, expectedDuration, expectedRatio, mode);
		return new ProbeResult(detailed.Valid, detailed.Reason, detailed.DurationSeconds, detailed.Width, detailed.Height);
	}

	public static DetailedProbeResult ProbeForTask(
		string path,
		string? expectedDuration,
		string? expectedRatio,
		VideoValidationMode mode = VideoValidationMode.Loose)
	{
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
			return new DetailedProbeResult(false, "file_missing", false, 0, "", false, 0, 0, 0, 0, false);

		var fileInfo = new FileInfo(path);
		var sha256 = ComputeSha256(path);
		if (!LooksLikeMp4(path))
			return new DetailedProbeResult(false, "not_mp4", true, fileInfo.Length, sha256, false, 0, 0, 0, 0, false);

		var ffprobe = FfmpegLocator.ResolveFfprobePath();
		if (string.IsNullOrWhiteSpace(ffprobe) || !File.Exists(ffprobe))
			return new DetailedProbeResult(false, "ffprobe_missing", true, fileInfo.Length, sha256, false, 0, 0, 0, 0, false);

		try
		{
			var psi = ProcessLaunchPolicy.CreateRedirected(
				ffprobe,
				"-v", "error",
				"-show_entries", "stream=codec_type,width,height,duration,avg_frame_rate:format=duration",
				"-of", "json",
				path);

			using var process = Process.Start(psi);
			if (process == null)
				return new DetailedProbeResult(false, "ffprobe_start_failed", true, fileInfo.Length, sha256, false, 0, 0, 0, 0, false);
			var stdout = process.StandardOutput.ReadToEndAsync();
			var stderr = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit(10_000))
			{
				try
				{
					process.Kill(entireProcessTree: true);
					process.WaitForExit(5_000);
				}
				catch (Exception ex) { App.LogException("VideoFileValidator.KillFfprobe", ex); }
				try { Task.WaitAll(new Task[] { stdout, stderr }, 5_000); } catch { }
				return new DetailedProbeResult(false, "ffprobe_timeout", true, fileInfo.Length, sha256, false, 0, 0, 0, 0, false);
			}
			var json = stdout.GetAwaiter().GetResult();
			_ = stderr.GetAwaiter().GetResult();
			if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
				return new DetailedProbeResult(false, "ffprobe_failed", true, fileInfo.Length, sha256, false, 0, 0, 0, 0, false);

			using var doc = JsonDocument.Parse(json);
			var streams = doc.RootElement.TryGetProperty("streams", out var streamsNode)
				&& streamsNode.ValueKind == JsonValueKind.Array
				? streamsNode.EnumerateArray().ToArray()
				: Array.Empty<JsonElement>();
			var stream = streams.FirstOrDefault(s => string.Equals(ReadString(s, "codec_type"), "video", StringComparison.OrdinalIgnoreCase));
			if (stream.ValueKind == JsonValueKind.Undefined)
				return new DetailedProbeResult(false, "video_stream_missing", true, fileInfo.Length, sha256, true, 0, 0, 0, 0, false);
			var hasAudio = streams.Any(s => string.Equals(ReadString(s, "codec_type"), "audio", StringComparison.OrdinalIgnoreCase));
			var width = ReadInt(stream, "width");
			var height = ReadInt(stream, "height");
			var fps = ReadFrameRate(stream, "avg_frame_rate");
			if (width <= 0 || height <= 0)
				return new DetailedProbeResult(false, "invalid_dimensions", true, fileInfo.Length, sha256, true, 0, width, height, fps, hasAudio);

			var duration = ReadDouble(stream, "duration");
			if (duration <= 0 && doc.RootElement.TryGetProperty("format", out var format))
				duration = ReadDouble(format, "duration");
			if (duration <= 0)
				return new DetailedProbeResult(false, "duration_missing", true, fileInfo.Length, sha256, true, 0, width, height, fps, hasAudio);

			if (TryParseNumber(expectedDuration, out var wantedSeconds) && wantedSeconds > 0)
			{
				var tolerance = mode == VideoValidationMode.StrictProduction
					? Math.Max(1.0, wantedSeconds * 0.10)
					: Math.Max(3.0, wantedSeconds * 0.40);
				if (Math.Abs(duration - wantedSeconds) > tolerance)
					return new DetailedProbeResult(false, "duration_mismatch", true, fileInfo.Length, sha256, true, duration, width, height, fps, hasAudio);
			}

			if (TryParseRatio(expectedRatio, out var wantedRatio))
			{
				var actualRatio = (double)width / height;
				var tolerance = mode == VideoValidationMode.StrictProduction ? 0.05 : 0.20;
				if (Math.Abs(actualRatio - wantedRatio) / wantedRatio > tolerance)
					return new DetailedProbeResult(false, "ratio_mismatch", true, fileInfo.Length, sha256, true, duration, width, height, fps, hasAudio);
			}

			return new DetailedProbeResult(true, "ok", true, fileInfo.Length, sha256, true, duration, width, height, fps, hasAudio);
		}
		catch (Exception ex)
		{
			App.LogException("VideoFileValidator.Ffprobe", ex);
			return new DetailedProbeResult(false, "probe_exception", true, fileInfo.Length, sha256, false, 0, 0, 0, 0, false);
		}
	}

	private static int ReadInt(JsonElement node, string name) =>
		node.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : 0;

	private static double ReadDouble(JsonElement node, string name)
	{
		if (!node.TryGetProperty(name, out var value)) return 0;
		if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
		return value.ValueKind == JsonValueKind.String
			&& double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
			? parsed : 0;
	}

	private static string ReadString(JsonElement node, string name) =>
		node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString() ?? ""
			: "";

	private static double ReadFrameRate(JsonElement node, string name)
	{
		var value = ReadString(node, name);
		if (string.IsNullOrWhiteSpace(value) || value == "0/0") return 0;
		var parts = value.Split('/');
		if (parts.Length == 2
			&& TryParseNumber(parts[0], out var numerator)
			&& TryParseNumber(parts[1], out var denominator)
			&& denominator > 0)
			return numerator / denominator;
		return TryParseNumber(value, out var parsed) ? parsed : 0;
	}

	private static string ComputeSha256(string path)
	{
		try
		{
			using var stream = File.OpenRead(path);
			return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
		}
		catch (Exception ex)
		{
			App.LogException("VideoFileValidator.Sha256", ex);
			return "";
		}
	}

	private static bool TryParseNumber(string? value, out double parsed) =>
		double.TryParse((value ?? "").Trim().TrimEnd('s', 'S'), NumberStyles.Float,
			CultureInfo.InvariantCulture, out parsed);

	private static bool TryParseRatio(string? value, out double ratio)
	{
		ratio = 0;
		var parts = (value ?? "").Split(':');
		if (parts.Length != 2 || !TryParseNumber(parts[0], out var width)
			|| !TryParseNumber(parts[1], out var height) || width <= 0 || height <= 0)
			return false;
		ratio = width / height;
		return true;
	}
}

public enum VideoValidationMode
{
	Loose,
	StrictProduction
}
