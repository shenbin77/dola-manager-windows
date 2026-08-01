using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DaFangYue;

public static class V3ExperimentExecutionPolicy
{
	private const string ExperimentPathToken = "review/volcengine_director_v3/";

	public static bool IsV3Experiment(VideoTask task)
	{
		if (task == null)
		{
			return false;
		}
		return HasExperimentPath(task.OutputDirectory)
			|| HasExperimentPath(task.OutputPath)
			|| HasExperimentPath(task.TaskDir)
			|| HasExperimentPath(task.PromptPath);
	}

	public static void Apply(VideoTask task)
	{
		if (!IsV3Experiment(task))
		{
			return;
		}
		task.AutoRetry = false;
		task.MaxAttempts = 1;
		task.MaxRetries = 1;
		task.ExperimentId = string.IsNullOrWhiteSpace(task.ExperimentId)
			? InferExperimentId(task)
			: task.ExperimentId.Trim();
		task.AttachmentsHash = ComputeAttachmentsHash(task.ReferenceImagePaths);
		task.SubmitIntentId = ComputeSubmitIntentId(task);
	}

	public static string ComputeAttachmentsHash(IEnumerable<string>? paths)
	{
		string payload = string.Join("\n", (paths ?? Array.Empty<string>())
			.Where(path => !string.IsNullOrWhiteSpace(path))
			.Select(path => Path.GetFullPath(path).Replace('\\', '/'))
			.Select(path =>
			{
				if (!File.Exists(path))
				{
					return path + "|missing";
				}
				using FileStream stream = File.OpenRead(path);
				return path + "|" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
			}));
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
	}

	public static string ComputeSubmitIntentId(VideoTask task)
	{
		string payload = string.Join("|", new[]
		{
			task.ExperimentId ?? "",
			task.ShotId ?? "",
			task.Attempt.ToString(),
			task.AttachmentsHash ?? ComputeAttachmentsHash(task.ReferenceImagePaths),
			task.PromptDigest
		});
		return "v3_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant()[..24];
	}

	private static bool HasExperimentPath(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return false;
		}
		string normalized = path.Replace('\\', '/');
		return normalized.Contains(ExperimentPathToken, StringComparison.OrdinalIgnoreCase);
	}

	private static string InferExperimentId(VideoTask task)
	{
		string output = (task.OutputDirectory ?? task.TaskDir ?? "").Replace('\\', '/').TrimEnd('/');
		string name = Path.GetFileName(output);
		return string.IsNullOrWhiteSpace(name)
			? "volcengine_director_v3"
			: name;
	}
}
