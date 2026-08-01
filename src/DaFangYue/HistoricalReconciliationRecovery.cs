using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DaFangYue;

public sealed record ReconciliationEvidence(
	string Path,
	string ChatUrl,
	bool GenerationComplete,
	string TaskId,
	string ShotId,
	int Attempt,
	string AttemptIdentity,
	string AccountId,
	string Episode,
	string PromptDigest,
	string Duration,
	string Ratio,
	string DerivedShotId);

public static class HistoricalReconciliationRecovery
{
	public const string HardDeadlinePrefix = "ERROR:reconciliation_hard_deadline";
	private static readonly Regex CompletedText = new(
		@"你的视频生成好了|your video (?:is|has been) ready|video generation (?:is )?complete",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

	public static bool IsHardDeadline(VideoTask task) =>
		(task.Status == TaskStatus.Failed || task.Status == TaskStatus.ReadOnlyRecoveryRequired)
		&& (task.LastError ?? "").StartsWith(HardDeadlinePrefix, StringComparison.OrdinalIgnoreCase);

	public static bool IsEligibleForReadOnlyRecovery(VideoTask task) =>
		task.Status == TaskStatus.AwaitingReconciliation
		|| task.Status == TaskStatus.ReadOnlyRecoveryRequired;

	public static bool IsUserCanceled(VideoTask task) =>
		task.Status == TaskStatus.Failed
		&& ((task.LastError ?? "").Contains("用户取消", StringComparison.Ordinal)
			|| (task.LastError ?? "").Contains("cancel", StringComparison.OrdinalIgnoreCase));

	public static IEnumerable<string> GetEvidenceCandidates(VideoTask task)
	{
		if (!string.IsNullOrWhiteSpace(task.TaskDir))
			yield return Path.Combine(task.TaskDir, "proof", "reconciliation_snapshot.json");
		yield return Path.Combine(App.AppDataDirectory,
			"tasks", "diagnostics", task.Id, "reconciliation_snapshot.json");
	}

	public static bool TryLoadExactCompletedEvidence(VideoTask task, out ReconciliationEvidence? evidence, out string reason)
	{
		evidence = null;
		reason = "snapshot_missing";
		foreach (var path in GetEvidenceCandidates(task).Distinct(StringComparer.OrdinalIgnoreCase))
		{
			if (!File.Exists(path)) continue;
			try
			{
				using var doc = JsonDocument.Parse(File.ReadAllText(path));
				var root = doc.RootElement;
				var page = root.TryGetProperty("page", out var pageValue) ? pageValue : default;
				var taskId = GetString(root, "taskId");
				var shotId = GetString(root, "shotId");
				var attempt = GetInt(root, "attempt");
				var attemptIdentity = GetString(root, "attemptIdentity");
				var accountId = GetString(root, "accountId");
				var episode = GetString(root, "episode");
				var promptDigest = GetString(root, "promptDigest");
				var duration = GetString(root, "duration");
				var ratio = GetString(root, "ratio");
				var url = page.ValueKind == JsonValueKind.Object ? GetString(page, "url") : "";
				var body = page.ValueKind == JsonValueKind.Object ? GetString(page, "bodyTail") : "";

				var standardIdentityMatches = !string.IsNullOrWhiteSpace(task.ShotId)
					&& !string.IsNullOrWhiteSpace(shotId)
					&& string.Equals(taskId, task.Id, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(shotId, task.ShotId, StringComparison.OrdinalIgnoreCase)
					&& attempt == task.Attempt
					&& string.Equals(attemptIdentity, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(accountId, task.AssignedAccountId, StringComparison.OrdinalIgnoreCase);
				var derivedShotId = "";
				if (!standardIdentityMatches
					&& !TryDeriveLegacyMissingShotId(task, taskId, shotId, attempt,
						attemptIdentity, accountId, promptDigest, out derivedShotId))
				{
					reason = "snapshot_identity_mismatch";
					continue;
				}
				// New snapshots carry the full content/spec identity. Old snapshots
				// remain recoverable, but any present field must match exactly.
				if ((!string.IsNullOrWhiteSpace(episode) && !string.Equals(episode, task.Episode, StringComparison.OrdinalIgnoreCase))
					|| (!string.IsNullOrWhiteSpace(promptDigest) && !string.Equals(promptDigest, task.PromptDigest, StringComparison.OrdinalIgnoreCase))
					|| (!string.IsNullOrWhiteSpace(duration) && !string.Equals(duration, task.Duration, StringComparison.OrdinalIgnoreCase))
					|| (!string.IsNullOrWhiteSpace(ratio) && !string.Equals(ratio, task.Ratio, StringComparison.OrdinalIgnoreCase)))
				{
					reason = "snapshot_spec_mismatch";
					continue;
				}

				if (!IsExactDolaChatUrl(url))
				{
					reason = "snapshot_chat_url_invalid";
					continue;
				}

				var complete = CompletedText.IsMatch(body);
				if (!complete)
				{
					reason = "snapshot_generation_not_complete";
					continue;
				}

				evidence = new(path, url, true, taskId, shotId, attempt, attemptIdentity, accountId,
					episode, promptDigest, duration, ratio, derivedShotId);
				reason = "eligible";
				return true;
			}
			catch (Exception ex)
			{
				reason = "snapshot_invalid:" + ex.GetType().Name;
			}
		}
		return false;
	}

	private static bool TryDeriveLegacyMissingShotId(
		VideoTask task,
		string snapshotTaskId,
		string snapshotShotId,
		int snapshotAttempt,
		string snapshotAttemptIdentity,
		string snapshotAccountId,
		string snapshotPromptDigest,
		out string derivedShotId)
	{
		derivedShotId = "";
		if (!TaskScheduler.IsExplicitFailedHardDeadline(task)
			|| !string.IsNullOrEmpty(task.ShotId)
			|| !string.IsNullOrEmpty(snapshotShotId)
			|| string.IsNullOrWhiteSpace(task.AssignedAccountId)
			|| string.IsNullOrWhiteSpace(task.PromptDigest)
			|| !string.Equals(snapshotTaskId, task.Id, StringComparison.Ordinal)
			|| snapshotAttempt != task.Attempt
			|| !string.Equals(snapshotAttemptIdentity, $"{task.Id}::{task.Attempt}", StringComparison.Ordinal)
			|| !string.Equals(snapshotAccountId, task.AssignedAccountId, StringComparison.Ordinal)
			|| !LegacyPromptDigestMatches(task.Id, task.PromptDigest, snapshotPromptDigest))
			return false;

		var structural = Regex.Match(task.Id, @"^.+_EP\d{3}_(?<shot>\d{3})_p.+$",
			RegexOptions.CultureInvariant);
		var occurrences = Regex.Matches(task.Id, @"_EP\d{3}_(?<shot>\d{3})_p",
			RegexOptions.CultureInvariant);
		if (!structural.Success || occurrences.Count != 1) return false;
		derivedShotId = structural.Groups["shot"].Value;
		return derivedShotId.Length == 3 && derivedShotId.All(char.IsDigit);
	}

	private static bool LegacyPromptDigestMatches(
		string taskId,
		string taskPromptDigest,
		string snapshotPromptDigest)
	{
		// Newer snapshots carry the complete digest and must match byte-for-byte.
		if (!string.IsNullOrWhiteSpace(snapshotPromptDigest))
			return string.Equals(snapshotPromptDigest, taskPromptDigest, StringComparison.Ordinal);

		// The single old format omitted the snapshot field. In that case require
		// a full digest in the outbox plus its exact 8-hex prefix embedded in the
		// structured task id; this prevents combining evidence from another task.
		if (!Regex.IsMatch(taskPromptDigest, @"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant))
			return false;
		var anchors = Regex.Matches(taskId, @"_p(?<digest>[0-9a-fA-F]{8})_",
			RegexOptions.CultureInvariant);
		return anchors.Count == 1
			&& string.Equals(anchors[0].Groups["digest"].Value,
				taskPromptDigest[..8], StringComparison.Ordinal);
	}

	public static bool IsExactDolaChatUrl(string? url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		return uri.Scheme == Uri.UriSchemeHttps
			&& (uri.IdnHost.Equals("www.dola.com", StringComparison.OrdinalIgnoreCase)
				|| uri.IdnHost.Equals("dola.com", StringComparison.OrdinalIgnoreCase))
			&& Regex.IsMatch(uri.AbsolutePath, @"^/chat/\d+/?$", RegexOptions.CultureInvariant);
	}

	public static string BuildUniqueCandidateOutputPath(VideoTask task, DateTime now)
	{
		var directory = !string.IsNullOrWhiteSpace(task.OutputDirectory)
			? Path.GetFullPath(task.OutputDirectory)
			: !string.IsNullOrWhiteSpace(task.OutputPath)
				? Path.GetDirectoryName(Path.GetFullPath(task.OutputPath))!
				: Path.Combine(App.AppDataDirectory, "outputs");
		var sourceName = !string.IsNullOrWhiteSpace(task.OutputFileName)
			? task.OutputFileName
			: !string.IsNullOrWhiteSpace(task.OutputPath) ? Path.GetFileName(task.OutputPath) : $"{task.Id}_{task.ShotId}.mp4";
		var stem = Path.GetFileNameWithoutExtension(sourceName);
		var suffix = $"_candidate_{Sanitize(task.Id)}_a{task.Attempt}_{now:yyyyMMddHHmmssfff}";
		var candidate = Path.Combine(directory, Sanitize(stem + suffix) + ".mp4");
		var index = 1;
		while (File.Exists(candidate))
			candidate = Path.Combine(directory, Sanitize(stem + suffix + "_" + index++) + ".mp4");
		return candidate;
	}

	private static string GetString(JsonElement root, string name) =>
		root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
	private static int GetInt(JsonElement root, string name) =>
		root.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : 0;
	private static string Sanitize(string value)
	{
		foreach (var ch in Path.GetInvalidFileNameChars()) value = value.Replace(ch, '_');
		return value;
	}
}
