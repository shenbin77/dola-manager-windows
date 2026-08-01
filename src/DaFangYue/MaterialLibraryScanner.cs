using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DaFangYue;

public sealed class MaterialLibraryScanner
{
	private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
	private const int MaxFactoryImageAssets = 1000;
	private readonly string _marksPath = Path.Combine(App.AppDataDirectory, "material-library-marks.json");
	private readonly string _hiddenPath = Path.Combine(App.AppDataDirectory, "material-library-hidden.json");
	private readonly Dictionary<string, bool> _marks;
	private readonly HashSet<string> _hiddenKeys;

	public MaterialLibraryScanner()
	{
		_marks = LoadMarks(_marksPath);
		_hiddenKeys = LoadHiddenKeys(_hiddenPath);
	}

	public IReadOnlyList<MaterialLibraryItem> Scan(MainWindow window)
	{
		var scheduler = window.GetTaskScheduler();
		var accounts = window.GetAccountsList()
			.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
		var items = new Dictionary<string, MaterialLibraryItem>(StringComparer.OrdinalIgnoreCase);

		foreach (var task in scheduler.Tasks)
			Merge(items, FromTask(task, scheduler.OutputDirectory, accounts, "任务队列"));

		ReadReceipts(scheduler.OutboxDirectory, items, accounts, "任务回执");
		ReadOutputReceipts(scheduler.OutputDirectory, items, accounts);
		ReadMp4Files(scheduler.OutputDirectory, items, "输出目录");
		ReadFactoryImageAssets(items, window.GetFactoryRootDirectory());

		foreach (var media in window.GetMediaItems())
			Merge(items, FromMedia(media, accounts));

		RecoverMissingFiles(items.Values, scheduler.OutputDirectory);

		foreach (var item in items.Values)
		{
			RefreshFileInfo(item);
			NormalizeSuccessfulMaterial(item);
			if (item.FileExists && item.Type == "video")
				item.ThumbnailPath = MaterialThumbnailService.GetCachedThumbnailPath(item.FilePath) ?? item.ThumbnailPath;
			item.NeedsRegeneration = _marks.TryGetValue(GetMarkKey(item), out var marked) && marked;
		}

		var visibleItems = items.Values
			.Where(ShouldShowInMaterialLibrary)
			.Where(item => !_hiddenKeys.Contains(GetMarkKey(item)))
			.ToList();
		var collapsed = CollapseDuplicates(visibleItems);
		return collapsed
			.OrderByDescending(i => i.ProductionTime ?? DateTime.MinValue)
			.ThenBy(i => i.NovelName)
			.ThenBy(i => i.Episode)
			.ThenBy(i => i.ShotId)
			.ThenByDescending(i => i.Attempt)
			.ToList();
	}

	private static bool ShouldShowInMaterialLibrary(MaterialLibraryItem item)
	{
		if (item.FileExists) return true;
		if (!string.Equals(item.Type, "video", StringComparison.OrdinalIgnoreCase)) return false;
		if (!HasPendingVideoIdentity(item)) return false;

		return string.Equals(item.Status, TaskStatus.Pending.ToString(), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(item.Status, TaskStatus.Running.ToString(), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(item.Status, TaskStatus.Retrying.ToString(), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(item.Status, TaskStatus.AwaitingReconciliation.ToString(), StringComparison.OrdinalIgnoreCase);
	}

	private static bool HasPendingVideoIdentity(MaterialLibraryItem item) =>
		!string.IsNullOrWhiteSpace(item.AttemptIdentity)
		|| !string.IsNullOrWhiteSpace(item.OutputFileName)
		|| !string.IsNullOrWhiteSpace(item.TaskDir)
		|| !string.IsNullOrWhiteSpace(item.MediaUrl)
		|| (!string.IsNullOrWhiteSpace(item.NovelName) && !string.IsNullOrWhiteSpace(item.ShotId));

	public void SetNeedsRegeneration(MaterialLibraryItem item, bool needsRegeneration)
	{
		var key = GetMarkKey(item);
		if (string.IsNullOrWhiteSpace(key)) return;
		if (needsRegeneration)
			_marks[key] = true;
		else
			_marks.Remove(key);
		item.NeedsRegeneration = needsRegeneration;
		SaveMarks();
	}

	public void Hide(MaterialLibraryItem item)
	{
		var key = GetMarkKey(item);
		if (string.IsNullOrWhiteSpace(key)) return;
		_hiddenKeys.Add(key);
		SaveHiddenKeys();
	}

	public void HideMany(IEnumerable<MaterialLibraryItem> items)
	{
		var changed = false;
		foreach (var item in items)
		{
			var key = GetMarkKey(item);
			if (string.IsNullOrWhiteSpace(key)) continue;
			changed |= _hiddenKeys.Add(key);
		}
		if (changed) SaveHiddenKeys();
	}

	public VideoTask CreateRetryTask(MaterialLibraryItem item)
	{
		var prompt = item.ResolvePrompt();
		if (string.IsNullOrWhiteSpace(prompt))
			throw new InvalidOperationException("这个素材缺少原始提示词，不能自动重生。");

		var nextAttempt = Math.Max(1, item.Attempt) + 1;
		var outputFileName = BuildRetryFileName(item, nextAttempt);
		return new VideoTask
		{
			Id = string.IsNullOrWhiteSpace(item.AttemptIdentity)
				? (string.IsNullOrWhiteSpace(item.NovelName + item.Episode + item.ShotId) ? Guid.NewGuid().ToString("N")[..12] : BuildTaskId(item))
				: ExtractTaskId(item.AttemptIdentity, item),
			NovelName = item.NovelName,
			Episode = item.Episode,
			ShotId = item.ShotId,
			TimelineStartSec = item.TimelineStartSec,
			TimelineEndSec = item.TimelineEndSec,
			Attempt = nextAttempt,
			Platform = string.IsNullOrWhiteSpace(item.Platform) ? "DOLA" : item.Platform,
			Prompt = prompt,
			PromptPath = string.IsNullOrWhiteSpace(item.PromptPath) ? null : item.PromptPath,
			TaskDir = string.IsNullOrWhiteSpace(item.TaskDir) ? null : item.TaskDir,
			ReferenceImagePaths = item.ReferenceImagePaths.ToList(),
			Model = string.IsNullOrWhiteSpace(item.Model) ? "Seedance 2.0 Fast" : item.Model,
			Duration = string.IsNullOrWhiteSpace(item.Duration) ? "10" : item.Duration,
			Ratio = string.IsNullOrWhiteSpace(item.Ratio) ? "9:16" : item.Ratio,
			OutputDirectory = item.OutputDirectory,
			OutputFileName = outputFileName
		};
	}

	public static string TryReadPromptFromTaskJson(string taskJsonPath)
	{
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(taskJsonPath));
			var root = document.RootElement;
			var direct = ReadString(root, "prompt", "Prompt");
			if (!string.IsNullOrWhiteSpace(direct)) return direct;
			var promptFile = ReadString(root, "prompt_file", "promptFile", "PromptPath");
			if (string.IsNullOrWhiteSpace(promptFile)) return "";
			var fullPath = Path.IsPathRooted(promptFile)
				? promptFile
				: Path.Combine(Path.GetDirectoryName(taskJsonPath) ?? "", promptFile);
			return File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.ReadPrompt", ex);
			return "";
		}
	}

	private static MaterialLibraryItem FromTask(VideoTask task, string defaultOutputDirectory, Dictionary<string, string> accounts, string source)
	{
		var filePath = FirstExisting(task.DownloadedPath, task.OutputPath, ResolveOutputPath(task, defaultOutputDirectory));
		var item = new MaterialLibraryItem
		{
			Key = KeyFor(task.AttemptIdentity, filePath, task.MediaUrl),
			Source = source,
			Type = "video",
			Status = task.Status.ToString(),
			Success = task.Status == TaskStatus.Completed,
			NovelName = task.NovelName,
			Episode = task.Episode,
			ShotId = task.ShotId,
			TimelineStartSec = task.TimelineStartSec,
			TimelineEndSec = task.TimelineEndSec,
			Attempt = task.Attempt,
			AttemptIdentity = task.AttemptIdentity,
			PromptDigest = task.PromptDigest,
			Platform = task.Platform,
			Model = task.Model ?? "",
			Duration = task.Duration,
			Ratio = task.Ratio,
			AccountId = task.AssignedAccountId ?? "",
			AccountName = ResolveAccountName(accounts, task.AssignedAccountId),
			MediaUrl = task.MediaUrl ?? "",
			FilePath = filePath,
			OutputPath = task.OutputPath ?? "",
			OutputDirectory = task.OutputDirectory,
			OutputFileName = task.OutputFileName,
			TaskDir = task.TaskDir ?? "",
			PromptPath = task.PromptPath ?? "",
			Prompt = task.Prompt,
			LastError = task.LastError ?? "",
			CreatedTime = task.CreatedTime,
			StartTime = task.StartTime,
			CompletedTime = task.CompletedTime,
			ReferenceImagePaths = task.ReferenceImagePaths.ToList()
		};
		RefreshReferenceInfo(item);
		RefreshFileInfo(item);
		return item;
	}

	private static MaterialLibraryItem FromMedia(MediaItem media, Dictionary<string, string> accounts)
	{
		var filePath = media.LocalPath ?? "";
		var item = new MaterialLibraryItem
		{
			Key = KeyFor(media.TaskId ?? media.UniqueKey, filePath, media.Url),
			Source = "媒体捕获",
			Type = media.Type == "图片" ? "image" : "video",
			Status = media.Status.ToString(),
			Success = media.Status is DownloadStatus.Completed or DownloadStatus.WatermarkRemoved,
			AttemptIdentity = media.TaskId ?? "",
			Platform = media.Platform ?? "",
			AccountId = media.AccountId ?? "",
			AccountName = ResolveAccountName(accounts, media.AccountId),
			MediaUrl = media.Url,
			FilePath = filePath,
			ThumbnailPath = media.Thumbnail ?? "",
			CreatedTime = media.AddedTime,
			CompletedTime = media.DownloadedTime,
			FileSize = media.FileSize ?? 0
		};
		RefreshFileInfo(item);
		return item;
	}

	private static void ReadReceipts(string directory, Dictionary<string, MaterialLibraryItem> items, Dictionary<string, string> accounts, string source)
	{
		if (!Directory.Exists(directory)) return;
		foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
		{
			var item = FromReceiptFile(file, accounts, source);
			if (item != null) Merge(items, item);
		}
	}

	private static void ReadOutputReceipts(string directory, Dictionary<string, MaterialLibraryItem> items, Dictionary<string, string> accounts)
	{
		if (!Directory.Exists(directory)) return;
		foreach (var file in Directory.EnumerateFiles(directory, "download_receipt_*.json", SearchOption.AllDirectories))
		{
			var item = FromReceiptFile(file, accounts, "下载回执");
			if (item != null) Merge(items, item);
		}
	}

	private static MaterialLibraryItem? FromReceiptFile(string file, Dictionary<string, string> accounts, string source)
	{
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(file));
			var root = document.RootElement;
			var downloadedPath = ReadString(root, "DownloadedPath", "downloadedPath");
			var outputPath = ReadString(root, "OutputPath", "outputPath");
			var proof = root.TryGetProperty("proof", out var proofElement) && proofElement.ValueKind == JsonValueKind.Object
				? proofElement
				: root;
			var proofDownloadedPath = ReadString(proof, "downloadedPath");
			var proofOutputPath = ReadString(proof, "outputPath");
			var filePath = FirstExisting(downloadedPath, outputPath, proofDownloadedPath, proofOutputPath);
			var referenceImages = ReadStringList(root, "ReferenceImagePaths", "referenceImagePaths", "reference_images", "referenceImages")
				.Concat(ReadStringList(proof, "ReferenceImagePaths", "referenceImagePaths", "reference_images", "referenceImages"))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			var accountId = ReadString(root, "AssignedAccountId", "assignedAccountId", "accountId");
			if (string.IsNullOrWhiteSpace(accountId)) accountId = ReadString(proof, "accountId");
			var attemptIdentity = ReadString(root, "AttemptIdentity", "attemptIdentity");
			if (string.IsNullOrWhiteSpace(attemptIdentity)) attemptIdentity = ReadString(proof, "attemptIdentity");

			var item = new MaterialLibraryItem
			{
				Key = KeyFor(attemptIdentity, filePath, ReadString(root, "MediaUrl", "mediaUrl")),
				Source = source,
				Type = "video",
				Status = ReadString(root, "Status", "status"),
				Success = ReadBool(root, "Success", "success"),
				NovelName = ReadString(root, "NovelName", "novelName", "novel"),
				Episode = ReadString(root, "Episode", "episode"),
				ShotId = ReadString(root, "ShotId", "shotId"),
				TimelineStartSec = ReadDouble(root, "TimelineStartSec", "timelineStartSec", "timeline_start_sec", "startSec", "start_sec"),
				TimelineEndSec = ReadDouble(root, "TimelineEndSec", "timelineEndSec", "timeline_end_sec", "endSec", "end_sec"),
				Attempt = ReadInt(root, "Attempt", "attempt"),
				AttemptIdentity = attemptIdentity,
				PromptDigest = ReadString(root, "PromptDigest", "promptDigest"),
				Platform = ReadString(root, "Platform", "provider", "platform"),
				Model = ReadString(root, "Model", "model"),
				Duration = ReadString(root, "Duration", "duration"),
				Ratio = ReadString(root, "Ratio", "ratio"),
				AccountId = accountId,
				AccountName = ResolveAccountName(accounts, accountId),
				MediaUrl = ReadString(root, "MediaUrl", "mediaUrl"),
				FilePath = filePath,
				OutputPath = outputPath,
				OutputDirectory = ReadString(root, "OutputDirectory", "outputDirectory"),
				OutputFileName = ReadString(root, "OutputFileName", "outputFileName"),
				TaskDir = ReadString(root, "TaskDir", "taskDir"),
				PromptPath = ReadString(root, "PromptPath", "promptPath"),
				LastError = ReadString(root, "LastError", "lastError"),
				CreatedTime = ReadDate(root, "CreatedTime", "createdTime") ?? File.GetCreationTime(file),
				StartTime = ReadDate(root, "StartTime", "startTime"),
				CompletedTime = ReadDate(root, "CompletedTime", "completedTime", "downloadTime"),
				ReferenceImagePaths = referenceImages
			};
			if (item.Attempt <= 0) item.Attempt = ReadInt(proof, "attempt");
			item.TimelineStartSec ??= ReadDouble(proof, "timelineStartSec", "timeline_start_sec", "startSec", "start_sec");
			item.TimelineEndSec ??= ReadDouble(proof, "timelineEndSec", "timeline_end_sec", "endSec", "end_sec");
			if ((!item.TimelineStartSec.HasValue || !item.TimelineEndSec.HasValue)
				&& TryParseTimeRange(ReadString(root, "TimeRange", "timeRange"), out var parsedStart, out var parsedEnd))
			{
				item.TimelineStartSec ??= parsedStart;
				item.TimelineEndSec ??= parsedEnd;
			}
			if (string.IsNullOrWhiteSpace(item.MediaUrl)) item.MediaUrl = ReadString(proof, "mediaUrl");
			if (string.IsNullOrWhiteSpace(item.TaskDir)) item.TaskDir = ReadString(proof, "taskDir");
			if (string.IsNullOrWhiteSpace(item.PromptPath)) item.PromptPath = ReadString(proof, "promptPath");
			RefreshReferenceInfo(item);
			RefreshFileInfo(item);
			item.Success = item.Success
				|| string.Equals(item.Status, "Completed", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(item.Status, "completed", StringComparison.OrdinalIgnoreCase)
				|| (item.Type == "video" && item.FileExists && item.LooksLikeMp4);
			NormalizeSuccessfulMaterial(item);
			return item;
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.ReadReceipt", ex);
			return null;
		}
	}

	private static void ReadMp4Files(string directory, Dictionary<string, MaterialLibraryItem> items, string source)
	{
		if (!Directory.Exists(directory)) return;
		foreach (var file in Directory.EnumerateFiles(directory, "*.mp4", SearchOption.AllDirectories))
		{
			var item = new MaterialLibraryItem
			{
				Key = KeyFor("", file, ""),
				Source = source,
				Type = "video",
				Status = "FileOnly",
				Success = true,
				FilePath = file,
				OutputDirectory = Path.GetDirectoryName(file) ?? "",
				OutputFileName = Path.GetFileName(file),
				FileModifiedTime = File.GetLastWriteTime(file)
			};
			InferIdentityFromFileName(item);
			RefreshFileInfo(item);
			Merge(items, item);
		}
	}

	private static void ReadFactoryImageAssets(Dictionary<string, MaterialLibraryItem> items, string? configuredFactoryRoot)
	{
		var projectsRoot = FactoryRootResolver.ResolveProjectsRoot(configuredFactoryRoot);
		if (string.IsNullOrWhiteSpace(projectsRoot) || !Directory.Exists(projectsRoot)) return;
		var count = 0;
		try
		{
			foreach (var projectDir in Directory.EnumerateDirectories(projectsRoot))
			{
				foreach (var file in Directory.EnumerateFiles(projectDir, "*.*", SearchOption.AllDirectories))
				{
					if (count >= MaxFactoryImageAssets) return;
					if (IsArchivedFactoryPath(file)) continue;
					if (IsReviewOrProofFramePath(file)) continue;
					if (!IsImageFile(file) || !IsFactoryAssetPath(file)) continue;
					var kind = ResolveFactoryAssetKind(file);
					var item = new MaterialLibraryItem
					{
						Key = KeyFor("", file, ""),
						Source = "工厂素材只读",
						Type = "image",
						AssetKind = kind,
						Status = "Asset",
						Success = true,
						NovelName = Path.GetFileName(projectDir),
						ShotId = kind,
						Attempt = 0,
						FilePath = file,
						OutputDirectory = Path.GetDirectoryName(file) ?? "",
						OutputFileName = Path.GetFileName(file),
						ThumbnailPath = file,
						FileModifiedTime = File.GetLastWriteTime(file)
					};
					RefreshFileInfo(item);
					Merge(items, item);
					count++;
				}
			}
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.FactoryImageAssets", ex);
		}
	}

	private static bool IsArchivedFactoryPath(string path)
	{
		var normalized = path.Replace('\\', '/');
		return normalized.Contains("/.cleanup-backup/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/backup/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/archive/", StringComparison.OrdinalIgnoreCase);
	}

	private static void Merge(Dictionary<string, MaterialLibraryItem> items, MaterialLibraryItem item)
	{
		if (string.IsNullOrWhiteSpace(item.Key)) return;
		if (!items.TryGetValue(item.Key, out var existing))
		{
			items[item.Key] = item;
			return;
		}

		existing.Source = MergeText(existing.Source, item.Source);
		existing.AssetKind = Prefer(existing.AssetKind, item.AssetKind);
		existing.Status = Prefer(existing.Status, item.Status);
		existing.Success = existing.Success || item.Success;
		existing.NovelName = Prefer(existing.NovelName, item.NovelName);
		existing.Episode = Prefer(existing.Episode, item.Episode);
		existing.ShotId = Prefer(existing.ShotId, item.ShotId);
		existing.TimelineStartSec ??= item.TimelineStartSec;
		existing.TimelineEndSec ??= item.TimelineEndSec;
		existing.Attempt = Math.Max(existing.Attempt, item.Attempt);
		existing.AttemptIdentity = Prefer(existing.AttemptIdentity, item.AttemptIdentity);
		existing.PromptDigest = Prefer(existing.PromptDigest, item.PromptDigest);
		existing.Platform = Prefer(existing.Platform, item.Platform);
		existing.Model = Prefer(existing.Model, item.Model);
		existing.Duration = Prefer(existing.Duration, item.Duration);
		existing.Ratio = Prefer(existing.Ratio, item.Ratio);
		existing.AccountId = Prefer(existing.AccountId, item.AccountId);
		existing.AccountName = Prefer(existing.AccountName, item.AccountName);
		existing.MediaUrl = Prefer(existing.MediaUrl, item.MediaUrl);
		existing.FilePath = PreferExistingPath(existing.FilePath, item.FilePath);
		existing.OutputPath = Prefer(existing.OutputPath, item.OutputPath);
		existing.OutputDirectory = PreferExistingDirectory(existing.OutputDirectory, item.OutputDirectory);
		existing.OutputFileName = Prefer(existing.OutputFileName, item.OutputFileName);
		existing.TaskDir = Prefer(existing.TaskDir, item.TaskDir);
		existing.PromptPath = Prefer(existing.PromptPath, item.PromptPath);
		existing.Prompt = Prefer(existing.Prompt, item.Prompt);
		existing.LastError = Prefer(existing.LastError, item.LastError);
		existing.ReferenceImagePaths = existing.ReferenceImagePaths
			.Concat(item.ReferenceImagePaths)
			.Where(path => !string.IsNullOrWhiteSpace(path))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		existing.CompletedTime ??= item.CompletedTime;
		existing.StartTime ??= item.StartTime;
		if (existing.CreatedTime == default) existing.CreatedTime = item.CreatedTime;
		existing.ThumbnailPath = Prefer(existing.ThumbnailPath, item.ThumbnailPath);
		RefreshReferenceInfo(existing);
		RefreshFileInfo(existing);
		NormalizeSuccessfulMaterial(existing);
	}

	private static IReadOnlyList<MaterialLibraryItem> CollapseDuplicates(IEnumerable<MaterialLibraryItem> source)
	{
		var collapsed = new Dictionary<string, MaterialLibraryItem>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in source)
		{
			var key = GetDuplicateKey(item);
			if (string.IsNullOrWhiteSpace(key) || !collapsed.TryGetValue(key, out var existing))
			{
				var storeKey = string.IsNullOrWhiteSpace(key)
					? string.IsNullOrWhiteSpace(item.Key) ? "anon:" + Guid.NewGuid().ToString("N") : item.Key
					: key;
				collapsed[storeKey] = item;
				continue;
			}

			MergeDuplicate(existing, item);
		}
		return collapsed.Values.ToList();
	}

	private static string GetDuplicateKey(MaterialLibraryItem item)
	{
		if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath))
			return "file:" + Path.GetFullPath(item.FilePath);
		if (!string.IsNullOrWhiteSpace(item.MediaUrl))
			return "url:" + item.MediaUrl;
		return "";
	}

	private static void MergeDuplicate(MaterialLibraryItem existing, MaterialLibraryItem item)
	{
		existing.DuplicateCount += item.DuplicateCount + 1;
		existing.Source = MergeText(existing.Source, item.Source);
		existing.AssetKind = Prefer(existing.AssetKind, item.AssetKind);
		existing.Status = Prefer(existing.Status, item.Status);
		existing.Success = existing.Success || item.Success;
		existing.NovelName = Prefer(existing.NovelName, item.NovelName);
		existing.Episode = Prefer(existing.Episode, item.Episode);
		existing.ShotId = Prefer(existing.ShotId, item.ShotId);
		existing.TimelineStartSec ??= item.TimelineStartSec;
		existing.TimelineEndSec ??= item.TimelineEndSec;
		existing.Attempt = Math.Max(existing.Attempt, item.Attempt);
		existing.AttemptIdentity = Prefer(existing.AttemptIdentity, item.AttemptIdentity);
		existing.PromptDigest = Prefer(existing.PromptDigest, item.PromptDigest);
		existing.Platform = Prefer(existing.Platform, item.Platform);
		existing.Model = Prefer(existing.Model, item.Model);
		existing.Duration = Prefer(existing.Duration, item.Duration);
		existing.Ratio = Prefer(existing.Ratio, item.Ratio);
		existing.AccountId = Prefer(existing.AccountId, item.AccountId);
		existing.AccountName = Prefer(existing.AccountName, item.AccountName);
		existing.MediaUrl = Prefer(existing.MediaUrl, item.MediaUrl);
		existing.FilePath = PreferExistingPath(existing.FilePath, item.FilePath);
		existing.OutputPath = Prefer(existing.OutputPath, item.OutputPath);
		existing.OutputDirectory = PreferExistingDirectory(existing.OutputDirectory, item.OutputDirectory);
		existing.OutputFileName = Prefer(existing.OutputFileName, item.OutputFileName);
		existing.TaskDir = Prefer(existing.TaskDir, item.TaskDir);
		existing.PromptPath = Prefer(existing.PromptPath, item.PromptPath);
		existing.Prompt = Prefer(existing.Prompt, item.Prompt);
		existing.LastError = Prefer(existing.LastError, item.LastError);
		existing.ReferenceImagePaths = existing.ReferenceImagePaths
			.Concat(item.ReferenceImagePaths)
			.Where(path => !string.IsNullOrWhiteSpace(path))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		existing.CompletedTime ??= item.CompletedTime;
		existing.StartTime ??= item.StartTime;
		if (existing.CreatedTime == default) existing.CreatedTime = item.CreatedTime;
		existing.ThumbnailPath = Prefer(existing.ThumbnailPath, item.ThumbnailPath);
		RefreshReferenceInfo(existing);
		RefreshFileInfo(existing);
		NormalizeSuccessfulMaterial(existing);
	}

	public static void NormalizeSuccessfulMaterial(MaterialLibraryItem item)
	{
		if (!string.Equals(item.Type, "video", StringComparison.OrdinalIgnoreCase)) return;
		if (!item.FileExists || !item.LooksLikeMp4) return;

		item.Success = true;
		if (string.IsNullOrWhiteSpace(item.Status)
			|| string.Equals(item.Status, TaskStatus.Failed.ToString(), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(item.Status, "FileOnly", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(item.Status, DownloadStatus.Pending.ToString(), StringComparison.OrdinalIgnoreCase))
		{
			item.Status = TaskStatus.Completed.ToString();
		}

		if (item.Success)
			item.LastError = "";
	}

	private static void RecoverMissingFiles(IEnumerable<MaterialLibraryItem> items, string defaultOutputDirectory)
	{
		var itemList = items.ToList();
		var directories = itemList
			.SelectMany(item => new[]
			{
				item.OutputDirectory,
				SafeDirectoryName(item.OutputPath),
				SafeDirectoryName(item.FilePath),
				defaultOutputDirectory
			})
			.Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
			.Select(Path.GetFullPath)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (directories.Count == 0) return;

		var filesByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var directory in directories)
		{
			try
			{
				foreach (var file in Directory.EnumerateFiles(directory, "*.mp4", SearchOption.AllDirectories))
					filesByName.TryAdd(Path.GetFileName(file), file);
			}
			catch (Exception ex)
			{
				App.LogException("MaterialLibrary.RecoverFiles", ex);
			}
		}

		foreach (var item in itemList)
		{
			if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath)) continue;
			var fileName = FirstNonBlank(
				SafeFileName(item.FilePath),
				SafeFileName(item.OutputPath),
				item.OutputFileName);
			if (string.IsNullOrWhiteSpace(fileName)) continue;
			if (!fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
				fileName += ".mp4";
			if (filesByName.TryGetValue(fileName, out var recovered))
			{
				item.FilePath = recovered;
				item.OutputDirectory = PreferExistingDirectory(item.OutputDirectory, Path.GetDirectoryName(recovered) ?? "");
				item.OutputFileName = Prefer(item.OutputFileName, Path.GetFileName(recovered));
			}
		}
	}

	private static string ResolveOutputPath(VideoTask task, string defaultOutputDirectory)
	{
		if (!string.IsNullOrWhiteSpace(task.OutputPath))
			return Path.GetFullPath(task.OutputPath);
		var directory = string.IsNullOrWhiteSpace(task.OutputDirectory)
			? defaultOutputDirectory
			: Path.GetFullPath(task.OutputDirectory);
		var fileName = string.IsNullOrWhiteSpace(task.OutputFileName)
			? BuildDefaultOutputFileName(task)
			: task.OutputFileName;
		if (!fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
			fileName += ".mp4";
		return Path.Combine(directory, SanitizeFileName(fileName));
	}

	private static string BuildRetryFileName(MaterialLibraryItem item, int attempt)
	{
		var novel = string.IsNullOrWhiteSpace(item.NovelName) ? "untitled" : item.NovelName;
		var episode = string.IsNullOrWhiteSpace(item.Episode) ? "EP000" : item.Episode;
		var shot = string.IsNullOrWhiteSpace(item.ShotId) ? "shot" : item.ShotId;
		return SanitizeFileName($"{novel}_{episode}_{shot}_try{attempt}.mp4");
	}

	private static string BuildDefaultOutputFileName(VideoTask task)
	{
		var novel = string.IsNullOrWhiteSpace(task.NovelName) ? "untitled" : task.NovelName;
		var episode = string.IsNullOrWhiteSpace(task.Episode) ? "EP000" : task.Episode;
		var shotId = string.IsNullOrWhiteSpace(task.ShotId) ? task.Id : task.ShotId;
		return $"{novel}_{episode}_{shotId}.mp4";
	}

	private static string BuildTaskId(MaterialLibraryItem item) =>
		string.Join("_", new[] { item.NovelName, item.Episode, item.ShotId }.Where(x => !string.IsNullOrWhiteSpace(x)));

	private static string ExtractTaskId(string attemptIdentity, MaterialLibraryItem item)
	{
		var parts = attemptIdentity.Split(':', StringSplitOptions.RemoveEmptyEntries);
		return parts.Length > 0 ? parts[0] : BuildTaskId(item);
	}

	private static string SanitizeFileName(string fileName)
	{
		foreach (var ch in Path.GetInvalidFileNameChars())
			fileName = fileName.Replace(ch, '_');
		return fileName;
	}

	private static void InferIdentityFromFileName(MaterialLibraryItem item)
	{
		var name = Path.GetFileNameWithoutExtension(item.FilePath);
		var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length >= 3)
		{
			item.NovelName = parts[0];
			item.Episode = parts[1];
			item.ShotId = parts[2];
		}
	}

	private static void RefreshFileInfo(MaterialLibraryItem item)
	{
		var path = item.FilePath;
		item.FileExists = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
		if (!item.FileExists) return;
		var info = new FileInfo(path);
		item.FileSize = info.Length;
		item.FileModifiedTime = info.LastWriteTime;
		item.LooksLikeMp4 = item.Type == "video" && VideoFileValidator.LooksLikeMp4(path);
	}

	private static void RefreshReferenceInfo(MaterialLibraryItem item)
	{
		item.ReferenceImagePaths = item.ReferenceImagePaths
			.Where(path => !string.IsNullOrWhiteSpace(path))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		item.ReferenceImageCount = item.ReferenceImagePaths.Count;
		item.MissingReferenceImages = item.ReferenceImagePaths
			.Where(path => !File.Exists(path))
			.ToList();
		item.MissingReferenceImageCount = item.MissingReferenceImages.Count;
	}

	private static string FirstExisting(params string?[] paths)
	{
		foreach (var path in paths)
		{
			if (string.IsNullOrWhiteSpace(path)) continue;
			var full = Path.GetFullPath(path);
			if (File.Exists(full)) return full;
		}
		return paths.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path)) ?? "";
	}

	private static string SafeDirectoryName(string? path)
	{
		try
		{
			return string.IsNullOrWhiteSpace(path) ? "" : Path.GetDirectoryName(path) ?? "";
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.SafeDirectoryName", ex);
			return "";
		}
	}

	private static string SafeFileName(string? path)
	{
		try
		{
			return string.IsNullOrWhiteSpace(path) ? "" : Path.GetFileName(path);
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.SafeFileName", ex);
			return "";
		}
	}

	private static string FirstNonBlank(params string?[] values) =>
		values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

	private static string KeyFor(string? identity, string? filePath, string? url)
	{
		if (!string.IsNullOrWhiteSpace(identity)) return "id:" + identity;
		if (!string.IsNullOrWhiteSpace(filePath)) return "file:" + Path.GetFullPath(filePath);
		if (!string.IsNullOrWhiteSpace(url)) return "url:" + url;
		return "";
	}

	private static bool IsImageFile(string path)
	{
		var ext = Path.GetExtension(path);
		return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
			|| ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
			|| ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
			|| ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsFactoryAssetPath(string path)
	{
		var normalized = path.Replace('\\', '/');
		return normalized.Contains("/角色", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/character", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/characters", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/场景", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/scene", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/scenes", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/参考", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/reference", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/assets", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/素材", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsReviewOrProofFramePath(string path)
	{
		var normalized = path.Replace('\\', '/');
		if (normalized.Contains("/review_frames/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/review-frames/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/proof_frames/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/proof-frames/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/contact_sheets/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/contact-sheets/", StringComparison.OrdinalIgnoreCase))
			return true;

		var name = Path.GetFileNameWithoutExtension(path);
		if (name.Equals("contact_sheet", StringComparison.OrdinalIgnoreCase)) return true;
		if (name.Equals("review_contact_sheet", StringComparison.OrdinalIgnoreCase)) return true;
		if (name.StartsWith("frame_", StringComparison.OrdinalIgnoreCase)) return true;
		if (name.StartsWith("review_", StringComparison.OrdinalIgnoreCase)) return true;
		if (name.StartsWith("proof_", StringComparison.OrdinalIgnoreCase)) return true;

		return name.Equals("001_start", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("001_end", StringComparison.OrdinalIgnoreCase)
			|| name.StartsWith("001_mid_", StringComparison.OrdinalIgnoreCase);
	}

	private static string ResolveFactoryAssetKind(string path)
	{
		var normalized = path.Replace('\\', '/');
		if (normalized.Contains("/角色", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/character", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/characters", StringComparison.OrdinalIgnoreCase))
			return "角色素材";
		if (normalized.Contains("/场景", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/scene", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/scenes", StringComparison.OrdinalIgnoreCase))
			return "场景素材";
		return "参考图素材";
	}

	private static string GetMarkKey(MaterialLibraryItem item) =>
		!string.IsNullOrWhiteSpace(item.AttemptIdentity)
			? "id:" + item.AttemptIdentity
			: !string.IsNullOrWhiteSpace(item.FilePath)
				? "file:" + Path.GetFullPath(item.FilePath)
				: item.Key;

	private static string ResolveAccountName(Dictionary<string, string> accounts, string? accountId) =>
		!string.IsNullOrWhiteSpace(accountId) && accounts.TryGetValue(accountId, out var name) ? name : "";

	private static string Prefer(string current, string incoming) =>
		string.IsNullOrWhiteSpace(current) ? incoming : current;

	private static string PreferExistingPath(string current, string incoming)
	{
		if (!string.IsNullOrWhiteSpace(current) && File.Exists(current)) return current;
		if (!string.IsNullOrWhiteSpace(incoming) && File.Exists(incoming)) return incoming;
		return Prefer(current, incoming);
	}

	private static string PreferExistingDirectory(string current, string incoming)
	{
		if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current)) return current;
		if (!string.IsNullOrWhiteSpace(incoming) && Directory.Exists(incoming)) return incoming;
		return Prefer(current, incoming);
	}

	private static string MergeText(string left, string right)
	{
		if (string.IsNullOrWhiteSpace(left)) return right;
		if (string.IsNullOrWhiteSpace(right) || left.Contains(right, StringComparison.OrdinalIgnoreCase)) return left;
		return left + " / " + right;
	}

	private static string ReadString(JsonElement root, params string[] names)
	{
		foreach (var name in names)
		{
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)) continue;
			return value.ValueKind switch
			{
				JsonValueKind.String => value.GetString() ?? "",
				JsonValueKind.Number => value.ToString(),
				JsonValueKind.True => "true",
				JsonValueKind.False => "false",
				_ => ""
			};
		}
		return "";
	}

	private static List<string> ReadStringList(JsonElement root, params string[] names)
	{
		foreach (var name in names)
		{
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)) continue;
			if (value.ValueKind == JsonValueKind.Array)
			{
				return value.EnumerateArray()
					.Where(item => item.ValueKind == JsonValueKind.String)
					.Select(item => item.GetString())
					.Where(item => !string.IsNullOrWhiteSpace(item))
					.Select(item => item!)
					.ToList();
			}
			if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
				return new List<string> { value.GetString()! };
		}
		return new List<string>();
	}

	private static int ReadInt(JsonElement root, params string[] names)
	{
		var text = ReadString(root, names);
		return int.TryParse(text, out var value) ? value : 0;
	}

	private static double? ReadDouble(JsonElement root, params string[] names)
	{
		foreach (var name in names)
		{
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)) continue;
			if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
			if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out number)) return number;
		}
		return null;
	}

	private static bool TryParseTimeRange(string? text, out double start, out double end)
	{
		start = 0;
		end = 0;
		if (string.IsNullOrWhiteSpace(text)) return false;
		var match = Regex.Match(text, @"(?<start>\d+(?:\.\d+)?)\s*(?:-|~|—|至|到)\s*(?<end>\d+(?:\.\d+)?)");
		if (!match.Success) return false;
		return double.TryParse(match.Groups["start"].Value, out start)
			&& double.TryParse(match.Groups["end"].Value, out end);
	}

	private static bool ReadBool(JsonElement root, params string[] names)
	{
		foreach (var name in names)
		{
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)) continue;
			return value.ValueKind switch
			{
				JsonValueKind.True => true,
				JsonValueKind.False => false,
				JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
				_ => false
			};
		}
		return false;
	}

	private static DateTime? ReadDate(JsonElement root, params string[] names)
	{
		var text = ReadString(root, names);
		return DateTime.TryParse(text, out var value) ? value : null;
	}

	private static Dictionary<string, bool> LoadMarks(string path)
	{
		try
		{
			if (!File.Exists(path)) return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			return JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(path))
				?? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.LoadMarks", ex);
			return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		}
	}

	private static HashSet<string> LoadHiddenKeys(string path)
	{
		try
		{
			if (!File.Exists(path)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var keys = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? new List<string>();
			return new HashSet<string>(keys.Where(key => !string.IsNullOrWhiteSpace(key)), StringComparer.OrdinalIgnoreCase);
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.LoadHidden", ex);
			return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}
	}

	private void SaveMarks()
	{
		Directory.CreateDirectory(Path.GetDirectoryName(_marksPath) ?? App.AppDataDirectory);
		File.WriteAllText(_marksPath, JsonSerializer.Serialize(_marks, JsonOptions));
	}

	private void SaveHiddenKeys()
	{
		Directory.CreateDirectory(Path.GetDirectoryName(_hiddenPath) ?? App.AppDataDirectory);
		File.WriteAllText(_hiddenPath, JsonSerializer.Serialize(_hiddenKeys.OrderBy(key => key).ToList(), JsonOptions));
	}
}
