using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace DaFangYue;

public sealed class MaterialLibraryItem : INotifyPropertyChanged
{
	private bool _needsRegeneration;
	private string _thumbnailPath = "";

	public string Key { get; set; } = "";
	public string Source { get; set; } = "";
	public string Type { get; set; } = "video";
	public string AssetKind { get; set; } = "";
	public string Status { get; set; } = "";
	public bool Success { get; set; }
	public string NovelName { get; set; } = "";
	public string Episode { get; set; } = "";
	public string ShotId { get; set; } = "";
	public double? TimelineStartSec { get; set; }
	public double? TimelineEndSec { get; set; }
	public int Attempt { get; set; } = 1;
	public string AttemptIdentity { get; set; } = "";
	public string PromptDigest { get; set; } = "";
	public string Platform { get; set; } = "";
	public string Model { get; set; } = "";
	public string Duration { get; set; } = "10";
	public string Ratio { get; set; } = "9:16";
	public string AccountId { get; set; } = "";
	public string AccountName { get; set; } = "";
	public string MediaUrl { get; set; } = "";
	public string FilePath { get; set; } = "";
	public string OutputPath { get; set; } = "";
	public string OutputDirectory { get; set; } = "";
	public string OutputFileName { get; set; } = "";
	public string TaskDir { get; set; } = "";
	public string PromptPath { get; set; } = "";
	public string Prompt { get; set; } = "";
	public string LastError { get; set; } = "";
	public DateTime CreatedTime { get; set; }
	public DateTime? StartTime { get; set; }
	public DateTime? CompletedTime { get; set; }
	public DateTime? FileModifiedTime { get; set; }
	public long FileSize { get; set; }
	public bool FileExists { get; set; }
	public bool LooksLikeMp4 { get; set; }
	public int DuplicateCount { get; set; }
	public List<string> ReferenceImagePaths { get; set; } = new();
	public int ReferenceImageCount { get; set; }
	public int MissingReferenceImageCount { get; set; }
	public List<string> MissingReferenceImages { get; set; } = new();

	public string ThumbnailPath
	{
		get => _thumbnailPath;
		set
		{
			if (_thumbnailPath == value) return;
			_thumbnailPath = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(HasThumbnail));
		}
	}

	public bool HasThumbnail => !string.IsNullOrWhiteSpace(ThumbnailPath);

	public bool NeedsRegeneration
	{
		get => _needsRegeneration;
		set
		{
			if (_needsRegeneration == value) return;
			_needsRegeneration = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(NeedsRegenerationText));
		}
	}

	public string DisplayTitle => string.IsNullOrWhiteSpace(NovelName)
		? Path.GetFileName(FilePath)
		: NovelName;

	public string EpisodeDisplay => string.IsNullOrWhiteSpace(Episode) ? "-" : Episode;

	public string TimeRange => TimelineStartSec.HasValue && TimelineEndSec.HasValue
		? $"{TimelineStartSec.Value:0.##}-{TimelineEndSec.Value:0.##}s"
		: "";

	public string ShotDisplay
	{
		get
		{
			var shot = string.IsNullOrWhiteSpace(ShotId) ? "-" : ShotId;
			return string.IsNullOrWhiteSpace(TimeRange) ? shot : $"{shot} · {TimeRange}";
		}
	}

	public string AttemptDisplay => Attempt > 0 ? Attempt.ToString() : "-";

	public string AccountDisplay => !string.IsNullOrWhiteSpace(AccountName) ? AccountName : AccountId;

	public string EpisodeLine => "集数：" + EpisodeDisplay;

	public string ShotLine => "镜头：" + ShotDisplay;

	public string AttemptLine => "尝试：" + AttemptDisplay;

	public string AccountLine => "账号：" + (string.IsNullOrWhiteSpace(AccountDisplay) ? "-" : AccountDisplay);

	public DateTime? ProductionTime => CompletedTime ?? (FileExists ? FileModifiedTime : null) ?? StartTime;

	public string ProductionTimeSource => CompletedTime.HasValue
		? "completed"
		: FileExists && FileModifiedTime.HasValue
			? "file"
			: StartTime.HasValue
				? "started"
				: "none";

	public string ProductionTimeLine
	{
		get
		{
			var time = ProductionTime;
			if (!time.HasValue) return "生产：-";
			var label = ProductionTimeSource switch
			{
				"completed" => "完成",
				"file" => "文件",
				"started" => "开始",
				_ => "生产"
			};
			return $"{label}：{time.Value:MM/dd HH:mm}";
		}
	}

	public string ReferenceStateText => ReferenceImageCount <= 0
		? "参考图：-"
		: MissingReferenceImageCount <= 0
			? $"参考图：{ReferenceImageCount}/{ReferenceImageCount}"
			: $"缺参考图：{MissingReferenceImageCount}/{ReferenceImageCount}";

	public string FileName => string.IsNullOrWhiteSpace(FilePath) ? "" : Path.GetFileName(FilePath);

	public string FileSizeText => FileSize > 0 ? FormatFileSize(FileSize) : "-";

	public string FileStateText => FileExists
		? Type == "image" ? "图片正常" : LooksLikeMp4 ? "文件正常" : "文件异常"
		: string.IsNullOrWhiteSpace(FilePath) ? "未下载" : "文件缺失";

	public string DuplicateStateText => DuplicateCount > 0 ? $"重复来源：{DuplicateCount + 1}" : "";

	public string NeedsRegenerationText => NeedsRegeneration ? "需要重生" : "";

	public bool CanOpen => FileExists;

	public bool CanRequeue => !string.IsNullOrWhiteSpace(ResolvePrompt());

	public string ResolvePrompt()
	{
		if (!string.IsNullOrWhiteSpace(Prompt)) return Prompt;
		if (!string.IsNullOrWhiteSpace(PromptPath) && File.Exists(PromptPath))
			return File.ReadAllText(PromptPath);
		var taskJson = !string.IsNullOrWhiteSpace(TaskDir) ? Path.Combine(TaskDir, "task.json") : "";
		if (File.Exists(taskJson))
			return MaterialLibraryScanner.TryReadPromptFromTaskJson(taskJson);
		return "";
	}

	private static string FormatFileSize(long bytes)
	{
		string[] units = { "B", "KB", "MB", "GB" };
		var value = (double)bytes;
		var unit = 0;
		while (value >= 1024 && unit < units.Length - 1)
		{
			value /= 1024;
			unit++;
		}
		return $"{value:0.##} {units[unit]}";
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
