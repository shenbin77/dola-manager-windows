using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace DaFangYue;

public sealed class HistoricalReconciliationRecoverEngine
{
	public sealed class ReconciliationMediaCapture
	{
		public IReadOnlyList<string> DiscoveredMediaUrls { get; set; } = Array.Empty<string>();

		public long ReportedApiMediaCount { get; set; }

		public bool Success { get; set; } = true;
	}

	private sealed class ReconciliationGroup
	{
		public string Key { get; set; } = "";

		public string AccountEmail { get; set; } = "";

		public string ChatUrl { get; set; } = "";

		public int AttemptKey { get; set; }

		public List<VideoTask> Tasks { get; } = new List<VideoTask>();
	}

	public Func<string, string, string, CancellationToken, Task<ReconciliationMediaCapture>>? CaptureMedia { get; set; }

	public Func<VideoTask, string, CancellationToken, Task<ReconciliationMediaCapture>>? CaptureTaskMedia { get; set; }

	public Func<string, string, CancellationToken, Task<MainWindow.VideoCandidateDownload?>>? DownloadCandidate { get; set; }

	public Func<string, string, Task<bool>>? IsShaUsed { get; set; }

	public Func<VideoTask, string, Task<string?>>? FindExistingBySha { get; set; }

	public Func<VideoTask, string, bool>? ValidateTaskCandidate { get; set; }

	public Func<VideoTask, string, int, string>? BuildTaskCandidatePath { get; set; }

	public Func<VideoTask, Task>? ReleaseCapture { get; set; }

	public Func<string, AccountType, int, bool>? HasQuota { get; set; }

	public Action<string, AccountType>? ConsumeQuota { get; set; }

	public Func<string, bool>? IsValidVideo { get; set; }

	public Func<string, string, string, string>? BuildCandidatePath { get; set; }

	public Func<VideoTask, AccountType>? GetPlatform { get; set; }

	public Action<VideoTask, bool>? WriteReceipt { get; set; }

	public Action<VideoTask>? OnCompleted { get; set; }

	public Action<string>? OnQueueUpdated { get; set; }

	public int MinimumValidVideoBytes { get; set; } = 1024;

	public async Task<TaskScheduler.ReconciliationRecoveryApplyReport> RunAsync(IEnumerable<VideoTask> allTasks, IEnumerable<string> explicitTaskIds, CancellationToken cancellationToken = default(CancellationToken))
	{
		TaskScheduler.ReconciliationRecoveryApplyReport report = new TaskScheduler.ReconciliationRecoveryApplyReport();
		List<string> list = (from id in explicitTaskIds ?? Array.Empty<string>()
			where !string.IsNullOrWhiteSpace(id)
			select id.Trim()).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToList();
		report.RequestedCount = list.Count;
		if (list.Count == 0)
		{
			report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
			{
				Status = "skipped",
				Reason = "explicit_task_ids_required"
			});
			FinalizeCounts(report);
			return report;
		}
		List<VideoTask> tasks = (allTasks ?? Enumerable.Empty<VideoTask>()).ToList();
		Dictionary<string, string> persistedThisRun = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (string item in list)
		{
			cancellationToken.ThrowIfCancellationRequested();
			TaskScheduler.RecoveryTaskResolution recoveryTaskResolution = TaskScheduler.ResolveRecoveryTask(tasks, item);
			if (recoveryTaskResolution.Task == null)
			{
				AddSkipped(report, item, recoveryTaskResolution.Error ?? "task_not_found");
				continue;
			}
			VideoTask task = recoveryTaskResolution.Task;
			report.InspectedCount++;
			if (!TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(task))
			{
				AddSkipped(report, task.Id, "not_eligible", "", null, task.AttemptIdentity);
				continue;
			}
			if (!HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(task, out ReconciliationEvidence evidence, out string reason) || evidence == null)
			{
				AddSkipped(report, task.Id, "no_exact_chat_evidence:" + reason, "", null, task.AttemptIdentity);
				continue;
			}
			if (string.IsNullOrWhiteSpace(task.AssignedAccountId))
			{
				AddSkipped(report, task.Id, "account_unbound", evidence.ChatUrl, null, task.AttemptIdentity);
				continue;
			}
			List<string> candidatePaths = new List<string>();
			List<string> candidateUrls = new List<string>();
			List<string> candidateShas = new List<string>();
			string originalShotId = task.ShotId;
			bool derivedShotPersisted = false;
			if (!string.IsNullOrWhiteSpace(evidence.DerivedShotId))
			{
				task.ShotId = evidence.DerivedShotId;
			}
			try
			{
				ReconciliationMediaCapture reconciliationMediaCapture3;
				try
				{
					ReconciliationMediaCapture reconciliationMediaCapture;
					if (CaptureTaskMedia != null)
					{
						reconciliationMediaCapture = await CaptureTaskMedia(task, evidence.ChatUrl, cancellationToken);
					}
					else
					{
						ReconciliationMediaCapture reconciliationMediaCapture2 = ((CaptureMedia == null) ? new ReconciliationMediaCapture
						{
							Success = false
						} : (await CaptureMedia(task.AssignedAccountId, evidence.ChatUrl, task.AttemptIdentity, cancellationToken)));
						reconciliationMediaCapture = reconciliationMediaCapture2;
					}
					reconciliationMediaCapture3 = reconciliationMediaCapture;
				}
				catch (Exception ex)
				{
					AddFailed(report, task.Id, "capture_exception:" + ex.GetType().Name, evidence.ChatUrl, null, task.AttemptIdentity);
					continue;
				}
				report.ConservedApiMediaCount += (int)Math.Max(0L, reconciliationMediaCapture3?.ReportedApiMediaCount ?? 0);
				IReadOnlyList<string> discovered = reconciliationMediaCapture3?.DiscoveredMediaUrls ?? Array.Empty<string>();
				report.DiscoveredMediaUrlCount += discovered.Count;
				if (reconciliationMediaCapture3 == null || !reconciliationMediaCapture3.Success || discovered.Count == 0)
				{
					AddSkipped(report, task.Id, "no_video_response", evidence.ChatUrl, discovered, task.AttemptIdentity);
					continue;
				}
				int ordinal = 0;
				foreach (string mediaUrl in OrderCandidates(discovered))
				{
					cancellationToken.ThrowIfCancellationRequested();
					MainWindow.VideoCandidateDownload download;
					try
					{
						MainWindow.VideoCandidateDownload videoCandidateDownload = ((DownloadCandidate != null) ? (await DownloadCandidate(task.AssignedAccountId, mediaUrl, cancellationToken)) : null);
						download = videoCandidateDownload;
					}
					catch
					{
						download = null;
					}
					if (download == null || string.IsNullOrWhiteSpace(download.LocalPath) || !File.Exists(download.LocalPath) || download.Bytes < MinimumValidVideoBytes)
					{
						continue;
					}
					string actualSha = ComputeFileSha256(download.LocalPath);
					if (string.IsNullOrWhiteSpace(download.Sha256) || !string.Equals(actualSha, download.Sha256, StringComparison.OrdinalIgnoreCase))
					{
						DeleteIfExists(download.LocalPath);
						continue;
					}
					if (!((ValidateTaskCandidate != null) ? ValidateTaskCandidate(task, download.LocalPath) : ((IsValidVideo != null) ? IsValidVideo(download.LocalPath) : VideoFileValidator.LooksLikeMp4(download.LocalPath))))
					{
						DeleteIfExists(download.LocalPath);
						continue;
					}
					if (persistedThisRun.TryGetValue(actualSha, out string value) && File.Exists(value))
					{
						DeleteIfExists(download.LocalPath);
						candidatePaths.Add(value);
						candidateUrls.Add(mediaUrl);
						candidateShas.Add(actualSha);
						report.DuplicateCount++;
						continue;
					}
					string text = ((FindExistingBySha != null) ? (await FindExistingBySha(task, actualSha)) : null);
					string text2 = text;
					if (!string.IsNullOrWhiteSpace(text2) && File.Exists(text2) && string.Equals(ComputeFileSha256(text2), actualSha, StringComparison.OrdinalIgnoreCase))
					{
						DeleteIfExists(download.LocalPath);
						persistedThisRun[actualSha] = text2;
						candidatePaths.Add(text2);
						candidateUrls.Add(mediaUrl);
						candidateShas.Add(actualSha);
						report.DuplicateCount++;
						continue;
					}
					ordinal++;
					string desired = ((BuildTaskCandidatePath != null) ? BuildTaskCandidatePath(task, actualSha, ordinal) : ((BuildCandidatePath != null) ? BuildCandidatePath(task.AssignedAccountId, task.ShotId, actualSha) : ReconciliationWiring.BuildCandidatePath(task, actualSha, ordinal)));
					string text3 = PersistWithoutOverwrite(download.LocalPath, desired, actualSha);
					if (text3 != null)
					{
						persistedThisRun[actualSha] = text3;
						candidatePaths.Add(text3);
						candidateUrls.Add(mediaUrl);
						candidateShas.Add(actualSha);
						report.NewDownloadCount++;
					}
				}
				if (candidatePaths.Count == 0)
				{
					AddFailed(report, task.Id, "download_failed", evidence.ChatUrl, discovered, task.AttemptIdentity);
					continue;
				}
				TaskStatus status = task.Status;
				string mediaUrl2 = task.MediaUrl;
				string downloadedPath = task.DownloadedPath;
				DateTime? completedTime = task.CompletedTime;
				string lastError = task.LastError;
				bool quotaAlreadyChargedByReadOnlyRecovery = task.QuotaAlreadyChargedByReadOnlyRecovery;
				try
				{
					task.Status = TaskStatus.Completed;
					task.MediaUrl = candidateUrls[0];
					task.DownloadedPath = candidatePaths[0];
					task.CompletedTime = DateTime.Now;
					task.LastError = null;
					task.QuotaAlreadyChargedByReadOnlyRecovery = true;
					WriteReceipt?.Invoke(task, arg2: true);
					OnCompleted?.Invoke(task);
					report.Applied.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task.Id,
						AttemptIdentity = task.AttemptIdentity,
						Status = "applied",
						Reason = ((candidatePaths.Count > 1) ? "applied_all_candidates" : "applied_primary"),
						ChatUrl = evidence.ChatUrl,
						DiscoveredMediaUrls = discovered,
						DownloadedPath = candidatePaths[0],
						Sha256 = candidateShas[0],
						CandidatePaths = candidatePaths.ToArray()
					});
					derivedShotPersisted = !string.IsNullOrWhiteSpace(evidence.DerivedShotId);
				}
				catch (Exception ex2)
				{
					task.Status = status;
					task.MediaUrl = mediaUrl2;
					task.DownloadedPath = downloadedPath;
					task.CompletedTime = completedTime;
					task.LastError = lastError;
					task.QuotaAlreadyChargedByReadOnlyRecovery = quotaAlreadyChargedByReadOnlyRecovery;
					AddFailed(report, task.Id, "finalize_exception:" + ex2.GetType().Name, evidence.ChatUrl, discovered, task.AttemptIdentity);
				}
			}
			finally
			{
				if (ReleaseCapture != null)
				{
					try
					{
						await ReleaseCapture(task);
					}
					catch
					{
					}
				}
				if (!derivedShotPersisted)
				{
					task.ShotId = originalShotId;
				}
			}
			evidence = null;
		}
		FinalizeCounts(report);
		OnQueueUpdated?.Invoke("historical_reconciliation_apply");
		return report;
	}

	private static void AddSkipped(TaskScheduler.ReconciliationRecoveryApplyReport report, string taskId, string reason, string chatUrl = "", IReadOnlyList<string>? urls = null, string attemptIdentity = "")
	{
		report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
		{
			TaskId = taskId,
			AttemptIdentity = attemptIdentity,
			Status = "skipped",
			Reason = reason,
			ChatUrl = chatUrl,
			DiscoveredMediaUrls = (urls ?? Array.Empty<string>())
		});
	}

	private static void AddFailed(TaskScheduler.ReconciliationRecoveryApplyReport report, string taskId, string reason, string chatUrl = "", IReadOnlyList<string>? urls = null, string attemptIdentity = "")
	{
		report.Failed.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
		{
			TaskId = taskId,
			AttemptIdentity = attemptIdentity,
			Status = "failed",
			Reason = reason,
			ChatUrl = chatUrl,
			DiscoveredMediaUrls = (urls ?? Array.Empty<string>())
		});
	}

	private static void FinalizeCounts(TaskScheduler.ReconciliationRecoveryApplyReport report)
	{
		report.AppliedCount = report.Applied.Count;
		report.SkippedCount = report.Skipped.Count;
		report.FailedCount = report.Failed.Count;
	}

	private static string? PersistWithoutOverwrite(string source, string desired, string sha)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(desired));
			string text = desired;
			if (File.Exists(text))
			{
				if (string.Equals(ComputeFileSha256(text), sha, StringComparison.OrdinalIgnoreCase))
				{
					DeleteIfExists(source);
					return text;
				}
				string directoryName = Path.GetDirectoryName(desired);
				string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(desired);
				string extension = Path.GetExtension(desired);
				int num = 1;
				do
				{
					text = Path.Combine(directoryName, $"{fileNameWithoutExtension}_conflict_{num++}{extension}");
				}
				while (File.Exists(text));
			}
			File.Move(source, text);
			if (!File.Exists(text) || !string.Equals(ComputeFileSha256(text), sha, StringComparison.OrdinalIgnoreCase))
			{
				DeleteIfExists(text);
				return null;
			}
			return text;
		}
		catch
		{
			DeleteIfExists(source);
			return null;
		}
	}

	private static void DeleteIfExists(string? path)
	{
		try
		{
			if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch
		{
		}
	}

	private async Task<TaskScheduler.ReconciliationRecoveryApplyReport> RunLegacyAsync(IEnumerable<VideoTask> allTasks, IEnumerable<string> explicitTaskIds, CancellationToken cancellationToken = default(CancellationToken))
	{
		TaskScheduler.ReconciliationRecoveryApplyReport report = new TaskScheduler.ReconciliationRecoveryApplyReport();
		HashSet<string> requested = (from id in explicitTaskIds ?? Array.Empty<string>()
			where !string.IsNullOrWhiteSpace(id)
			select id.Trim()).ToHashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (requested.Count == 0)
		{
			report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
			{
				TaskId = "",
				Status = "skipped",
				Reason = "explicit_task_ids_required"
			});
			return report;
		}
		Dictionary<string, VideoTask> tasksById = (from id in requested
			select (allTasks ?? Enumerable.Empty<VideoTask>()).FirstOrDefault((VideoTask t) => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) into t
			where t != null
			select t).ToDictionary<VideoTask, string, VideoTask>((VideoTask t) => t.Id, (VideoTask t) => t, StringComparer.OrdinalIgnoreCase);
		foreach (string item in requested)
		{
			if (!tasksById.ContainsKey(item))
			{
				report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
				{
					TaskId = item,
					Status = "skipped",
					Reason = "task_not_found"
				});
			}
		}
		List<ReconciliationGroup> list = new List<ReconciliationGroup>();
		foreach (VideoTask value in tasksById.Values)
		{
			if (!TaskScheduler.IsEligibleForReadOnlyRecoveryPredicate(value))
			{
				report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
				{
					TaskId = value.Id,
					Status = "skipped",
					Reason = "not_eligible"
				});
				continue;
			}
			if (!HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(value, out ReconciliationEvidence evidence, out string reason) || evidence == null)
			{
				report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
				{
					TaskId = value.Id,
					Status = "skipped",
					Reason = "no_exact_chat_evidence:" + reason,
					ChatUrl = ""
				});
				continue;
			}
			string text = value.AssignedAccountId ?? "";
			string text2 = evidence.ChatUrl ?? "";
			int num = Math.Max(0, value.Attempt - 1);
			string key = $"{text}|{text2}|{num}";
			ReconciliationGroup reconciliationGroup = list.FirstOrDefault((ReconciliationGroup g) => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
			if (reconciliationGroup == null)
			{
				reconciliationGroup = new ReconciliationGroup
				{
					Key = key,
					AccountEmail = text,
					ChatUrl = text2,
					AttemptKey = num
				};
				list.Add(reconciliationGroup);
			}
			reconciliationGroup.Tasks.Add(value);
		}
		HashSet<string> downloadedShas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (ReconciliationGroup grp in list)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (string.IsNullOrEmpty(grp.ChatUrl))
			{
				foreach (VideoTask task in grp.Tasks)
				{
					report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task.Id,
						Status = "skipped",
						Reason = "no_exact_chat_evidence",
						ChatUrl = ""
					});
				}
				continue;
			}
			if (string.IsNullOrWhiteSpace(grp.AccountEmail))
			{
				foreach (VideoTask task2 in grp.Tasks)
				{
					report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task2.Id,
						Status = "skipped",
						Reason = "account_unbound",
						ChatUrl = grp.ChatUrl
					});
				}
				continue;
			}
			AccountType platform = ((GetPlatform == null) ? AccountType.Dola : GetPlatform(grp.Tasks[0]));
			if (HasQuota != null && !HasQuota(grp.AccountEmail, platform, 1))
			{
				foreach (VideoTask task3 in grp.Tasks)
				{
					report.Failed.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task3.Id,
						Status = "failed",
						Reason = "quota_exhausted",
						ChatUrl = grp.ChatUrl
					});
				}
				continue;
			}
			ReconciliationMediaCapture captured;
			try
			{
				ReconciliationMediaCapture reconciliationMediaCapture = ((CaptureMedia == null) ? new ReconciliationMediaCapture
				{
					Success = false
				} : (await CaptureMedia(grp.AccountEmail, grp.ChatUrl, grp.Tasks[0].AttemptIdentity, cancellationToken)));
				captured = reconciliationMediaCapture;
			}
			catch (Exception ex)
			{
				foreach (VideoTask task4 in grp.Tasks)
				{
					report.Failed.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task4.Id,
						Status = "failed",
						Reason = "capture_exception:" + ex.GetType().Name,
						ChatUrl = grp.ChatUrl
					});
				}
				continue;
			}
			if (captured == null || captured.DiscoveredMediaUrls == null || captured.DiscoveredMediaUrls.Count == 0 || !captured.Success)
			{
				foreach (VideoTask task5 in grp.Tasks)
				{
					report.Skipped.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task5.Id,
						Status = "skipped",
						Reason = "no_video_response",
						ChatUrl = grp.ChatUrl,
						DiscoveredMediaUrls = (captured?.DiscoveredMediaUrls ?? Array.Empty<string>())
					});
				}
				continue;
			}
			report.ConservedApiMediaCount += (int)Math.Max(0L, captured.ReportedApiMediaCount);
			report.DiscoveredMediaUrlCount += captured.DiscoveredMediaUrls.Count;
			IReadOnlyList<string> readOnlyList = OrderCandidates(captured.DiscoveredMediaUrls);
			string downloadedLocalPath = null;
			string finalSha = null;
			string usedRemoteUrl = null;
			bool reusedExisting = false;
			bool flag2;
			foreach (string mediaUrl in readOnlyList)
			{
				MainWindow.VideoCandidateDownload dl;
				try
				{
					MainWindow.VideoCandidateDownload videoCandidateDownload = ((DownloadCandidate == null) ? null : (await DownloadCandidate(grp.AccountEmail, mediaUrl, cancellationToken)));
					dl = videoCandidateDownload;
				}
				catch
				{
					dl = null;
				}
				if (dl == null || string.IsNullOrWhiteSpace(dl.LocalPath) || string.IsNullOrWhiteSpace(dl.Sha256))
				{
					continue;
				}
				bool flag = ((ValidateTaskCandidate != null) ? ValidateTaskCandidate(grp.Tasks[0], dl.LocalPath) : ((IsValidVideo != null) ? IsValidVideo(dl.LocalPath) : VideoFileValidator.LooksLikeMp4(dl.LocalPath)));
				if (dl.Bytes < MinimumValidVideoBytes)
				{
					flag = false;
				}
				if (!flag)
				{
					try
					{
						if (File.Exists(dl.LocalPath))
						{
							File.Delete(dl.LocalPath);
						}
					}
					catch
					{
					}
					continue;
				}
				finalSha = dl.Sha256;
				string namedCandidatePath = ((BuildCandidatePath != null) ? BuildCandidatePath(grp.AccountEmail, grp.Tasks[0].ShotId, finalSha) : dl.LocalPath);
				flag2 = downloadedShas.Contains(finalSha);
				if (!flag2)
				{
					bool flag3 = IsShaUsed != null;
					if (flag3)
					{
						flag3 = await IsShaUsed(finalSha, grp.AccountEmail);
					}
					flag2 = flag3;
				}
				if (flag2)
				{
					try
					{
						if (File.Exists(dl.LocalPath))
						{
							File.Delete(dl.LocalPath);
						}
					}
					catch
					{
					}
					string text3 = (File.Exists(namedCandidatePath) ? namedCandidatePath : FindExistingForSha(finalSha));
					if (text3 != null)
					{
						downloadedLocalPath = text3;
						usedRemoteUrl = mediaUrl;
						reusedExisting = true;
						downloadedShas.Add(finalSha);
						break;
					}
				}
				bool flag4 = false;
				try
				{
					Directory.CreateDirectory(Path.GetDirectoryName(namedCandidatePath));
					if (!string.Equals(dl.LocalPath, namedCandidatePath, StringComparison.OrdinalIgnoreCase))
					{
						if (File.Exists(namedCandidatePath))
						{
							File.Delete(namedCandidatePath);
						}
						File.Move(dl.LocalPath, namedCandidatePath, overwrite: true);
					}
					if (File.Exists(namedCandidatePath))
					{
						flag4 = string.Equals(ComputeFileSha256(namedCandidatePath), finalSha, StringComparison.OrdinalIgnoreCase);
					}
				}
				catch (Exception)
				{
					flag4 = false;
				}
				if (!flag4)
				{
					try
					{
						if (File.Exists(dl.LocalPath))
						{
							File.Delete(dl.LocalPath);
						}
					}
					catch
					{
					}
					try
					{
						if (namedCandidatePath != null && File.Exists(namedCandidatePath))
						{
							File.Delete(namedCandidatePath);
						}
					}
					catch
					{
					}
					downloadedLocalPath = null;
					finalSha = null;
					continue;
				}
				downloadedLocalPath = namedCandidatePath;
				downloadedShas.Add(finalSha);
				usedRemoteUrl = mediaUrl;
				break;
			}
			if (downloadedLocalPath == null || finalSha == null)
			{
				foreach (VideoTask task6 in grp.Tasks)
				{
					report.Failed.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = task6.Id,
						Status = "failed",
						Reason = "download_failed",
						ChatUrl = grp.ChatUrl,
						DiscoveredMediaUrls = captured.DiscoveredMediaUrls
					});
				}
				continue;
			}
			flag2 = reusedExisting;
			if (!flag2)
			{
				bool flag3 = IsShaUsed != null;
				if (flag3)
				{
					flag3 = await IsShaUsed(finalSha, grp.AccountEmail);
				}
				flag2 = flag3;
			}
			bool flag5 = flag2;
			List<VideoTask> list2 = grp.Tasks.OrderBy<VideoTask, string>((VideoTask t) => t.AttemptIdentity, StringComparer.OrdinalIgnoreCase).ToList();
			VideoTask videoTask = list2[0];
			foreach (VideoTask item2 in list2)
			{
				try
				{
					item2.Status = TaskStatus.Completed;
					item2.MediaUrl = usedRemoteUrl;
					item2.DownloadedPath = downloadedLocalPath;
					item2.CompletedTime = DateTime.Now;
					item2.LastError = null;
					item2.QuotaAlreadyChargedByReadOnlyRecovery = true;
					WriteReceipt?.Invoke(item2, arg2: true);
					bool flag6 = item2 == videoTask && !flag5;
					report.Applied.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = item2.Id,
						Status = "applied",
						Reason = (flag6 ? "applied_primary" : "applied_duplicate_candidate"),
						ChatUrl = grp.ChatUrl,
						DiscoveredMediaUrls = captured.DiscoveredMediaUrls,
						DownloadedPath = downloadedLocalPath,
						Sha256 = finalSha
					});
					if (!flag6)
					{
						report.DuplicateCount++;
						continue;
					}
					ConsumeQuota?.Invoke(grp.AccountEmail, platform);
					OnCompleted?.Invoke(item2);
					report.NewDownloadCount++;
				}
				catch (Exception ex3)
				{
					report.Failed.Add(new TaskScheduler.ReconciliationRecoveryApplyItem
					{
						TaskId = item2.Id,
						Status = "failed",
						Reason = "finalize_exception:" + ex3.GetType().Name,
						ChatUrl = grp.ChatUrl
					});
				}
			}
		}
		report.RequestedCount = requested.Count;
		report.InspectedCount = tasksById.Count;
		report.AppliedCount = report.Applied.Count;
		report.SkippedCount = report.Skipped.Count;
		report.FailedCount = report.Failed.Count;
		return report;
	}

	private static IReadOnlyList<string> OrderCandidates(IReadOnlyList<string> urls)
	{
		if (urls == null)
		{
			return Array.Empty<string>();
		}
		List<string> list = new List<string>();
		List<string> list2 = new List<string>();
		foreach (string url in urls)
		{
			if (MediaResponsePolicy.IsVideoCandidate(url, "video/mp4"))
			{
				list.Add(url);
			}
			else
			{
				list2.Add(url);
			}
		}
		list.AddRange(list2);
		return list;
	}

	private static string? FindExistingForSha(string sha)
	{
		return null;
	}

	private static string ComputeFileSha256(string path)
	{
		using FileStream inputStream = File.OpenRead(path);
		using SHA256 sHA = SHA256.Create();
		return Convert.ToHexString(sHA.ComputeHash(inputStream)).ToLowerInvariant();
	}
}
