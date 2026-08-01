using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

public class TaskScheduler : IDisposable
{
	private sealed class AccountCircuitState
	{
		public int Attempts;

		public DateTime CooldownUntil;
	}

	private sealed class AccountHealthState
	{
		public string AccountId { get; set; } = "";

		public string HealthStatus { get; set; } = "unknown";

		public DateTime CheckedAt { get; set; }

		public string FailureReason { get; set; } = "";

		public int ConsecutiveFailures { get; set; }

		public DateTime? CooldownUntil { get; set; }
	}

	private sealed record AccountHealthCheckResult(bool Healthy, string Status, string Reason, string Url = "", string ConfigTrace = "");

	private sealed class DolaAccountHealthPage
	{
		public string Url { get; set; } = "";

		public string Title { get; set; } = "";

		public string Body { get; set; } = "";

		public bool InputVisible { get; set; }

		public bool UploadVisible { get; set; }

		public bool VideoEntryVisible { get; set; }

		public bool RegionRestricted { get; set; }

		public bool LoginPage { get; set; }
	}

	public sealed class ReconciliationRecoveryPreview
	{
		public List<string> EligibleTaskIds { get; } = new List<string>();

		public List<string> EligibleAttemptIdentities { get; } = new List<string>();

		public List<string> IneligibleReasons { get; } = new List<string>();

		public int InspectedCount { get; set; }
	}

	public sealed class ReconciliationRecoveryApplyItem
	{
		public string TaskId { get; set; } = "";

		public string AttemptIdentity { get; set; } = "";

		public string Status { get; set; } = "";

		public string Reason { get; set; } = "";

		public string ChatUrl { get; set; } = "";

		public IReadOnlyList<string> DiscoveredMediaUrls { get; set; } = Array.Empty<string>();

		public string DownloadedPath { get; set; } = "";

		public string Sha256 { get; set; } = "";

		public IReadOnlyList<string> CandidatePaths { get; set; } = Array.Empty<string>();
	}

	public sealed record RecoveryTaskResolution(string RequestedKey, VideoTask? Task, string? Error);

	public sealed class ReconciliationRecoveryApplyReport
	{
		public List<ReconciliationRecoveryApplyItem> Applied { get; } = new List<ReconciliationRecoveryApplyItem>();

		public List<ReconciliationRecoveryApplyItem> Skipped { get; } = new List<ReconciliationRecoveryApplyItem>();

		public List<ReconciliationRecoveryApplyItem> Failed { get; } = new List<ReconciliationRecoveryApplyItem>();

		public int RequestedCount { get; set; }

		public int InspectedCount { get; set; }

		public int AppliedCount { get; set; }

		public int SkippedCount { get; set; }

		public int FailedCount { get; set; }

		public bool AnyApplied => AppliedCount > 0;

		public int ConservedApiMediaCount { get; set; }

		public int DiscoveredMediaUrlCount { get; set; }

		public int NewDownloadCount { get; set; }

		public int DuplicateCount { get; set; }
	}

	public const string PortraitReferenceRefusalPattern = "出于肖像保护考虑.{0,80}视频无法使用真实人物照片生成|视频无法使用真实人物照片生成|无法使用真实人物照片生成";

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		WriteIndented = true,
		PropertyNameCaseInsensitive = true
	};

	public static readonly TimeSpan NonTerminalReceiptRecoveryWindow = TimeSpan.FromMinutes(45.0);

	private static readonly string[] ForbiddenDurationTokens = new string[6] { "15秒", "15s", "10s", "seconds", "duration", "时长精准" };

	private readonly MainWindow _window;

	private readonly List<VideoTask> _taskQueue = new List<VideoTask>();

	private readonly Dictionary<string, HashSet<string>> _skippedAccountsByTask = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

	private readonly AccountTaskLeaseRegistry _accountLeases = new AccountTaskLeaseRegistry();

	private readonly TaskExecutionRiskController _executionRisk;

	private readonly object _executionGate = new object();

	private readonly Dictionary<string, CancellationTokenSource> _runningTaskCancellations = new Dictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _activeAwaitingReconciliations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly DispatcherTimer _inboxTimer;

	private readonly DispatcherTimer _awaitingReconciliationTimer;

	private int _currentAccountIndex = -1;

	private int _pumpRunning;

	private bool _disposed;

	private int _awaitingReconciliationPump;

	private const int WatchdogIntervalMinutes = 5;

	private static readonly TimeSpan AwaitingReconciliationPollInterval = TimeSpan.FromSeconds(15.0);

	private static readonly TimeSpan AwaitingReconciliationHardDeadline = TimeSpan.FromMinutes(30.0);

	private System.Timers.Timer? _watchdogTimer;

	private int _watchdogRunning;

	private static readonly TimeSpan FailedRetryScanInterval = TimeSpan.FromSeconds(60.0);

	private static readonly TimeSpan[] FailedRetryBackoff = new TimeSpan[3]
	{
		TimeSpan.FromSeconds(60.0),
		TimeSpan.FromSeconds(120.0),
		TimeSpan.FromSeconds(300.0)
	};

	private const int MaxBackgroundRetryResets = 3;

	private System.Timers.Timer? _failedRetryTimer;

	private int _failedRetryScanRunning;

	private readonly Dictionary<string, (int epoch, DateTime nextAllowedAt)> _backgroundRetryState = new Dictionary<string, (int, DateTime)>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, AccountCircuitState> _accountCb = new Dictionary<string, AccountCircuitState>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, (string accountId, int units)> _quotaReservationsByAttempt = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, int> _reservedQuotaUnitsByAccount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private readonly object _ratioReadbackGate = new object();
	private readonly Dictionary<string, RatioReadbackRecord> _ratioReadbackByAccount = new Dictionary<string, RatioReadbackRecord>(StringComparer.OrdinalIgnoreCase);

	private static readonly TimeSpan AccountCircuitCooldown = TimeSpan.FromMinutes(2.0);

	private readonly object _accountHealthGate = new object();
	private readonly Dictionary<string, AccountHealthState> _accountHealthByAccount = new Dictionary<string, AccountHealthState>(StringComparer.OrdinalIgnoreCase);
	private const int MaxAccountHealthChecksPerTask = 10;
	private static readonly TimeSpan AccountHealthStableObservation = TimeSpan.FromSeconds(3.0);
	private static readonly TimeSpan AccountHealthShortCooldown = TimeSpan.FromMinutes(3.0);
	private static readonly TimeSpan AccountHealthRegionCooldown = TimeSpan.FromMinutes(30.0);
	private static readonly TimeSpan AccountHealthLoginCooldown = TimeSpan.FromHours(12.0);

	public int MaxConcurrentTasks { get; set; } = 1;

	public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5.0);

	public int EffectiveMaxConcurrentTasks => _executionRisk.GetEffectiveConcurrency(_window.GetTaskExecutionConfig());

	public string ExecutionRiskMode
	{
		get
		{
			if (EffectiveMaxConcurrentTasks != 1)
			{
				return "qualified_parallel";
			}
			return "conservative";
		}
	}

	public string ExecutionDowngradeReason => _window.GetTaskExecutionRiskState().DowngradeReason;

	public int LeasedAccountCount => _accountLeases.LeasedCount;

	public int RunningExecutionCount
	{
		get
		{
			lock (_executionGate)
			{
				return _runningTaskCancellations.Count;
			}
		}
	}

	public string InboxDirectory { get; }

	public string OutboxDirectory { get; }

	public string ArchiveDirectory { get; }

	public string OutputDirectory { get; }

	public IReadOnlyList<VideoTask> Tasks => _taskQueue.AsReadOnly();

	public int PendingCount => _taskQueue.Count(delegate(VideoTask t)
	{
		TaskStatus status = t.Status;
		return (status == TaskStatus.Pending || status == TaskStatus.Retrying) ? true : false;
	});

	public int AwaitingReconciliationCount => _taskQueue.Count((VideoTask t) => t.Status == TaskStatus.AwaitingReconciliation);

	public int CompletedCount => _taskQueue.Count((VideoTask t) => t.Status == TaskStatus.Completed);

	public int FailedCount => _taskQueue.Count((VideoTask t) => t.Status == TaskStatus.Failed);

	public event Action<VideoTask>? TaskStarted;

	public event Action<VideoTask, bool>? TaskCompleted;

	public event Action<string>? QueueUpdated;

	public bool TryAcquireMaintenanceLease(string accountId, string operationId)
	{
		string text = "maintenance:" + operationId;
		if (_accountLeases.TryAcquire(accountId, text))
		{
			return true;
		}
		lock (_executionGate)
		{
			VideoTask videoTask = _taskQueue.FirstOrDefault((VideoTask task) => task.Status == TaskStatus.AwaitingReconciliation && string.Equals(task.AssignedAccountId, accountId, StringComparison.OrdinalIgnoreCase));
			if (videoTask == null || _activeAwaitingReconciliations.Contains(videoTask.AttemptIdentity))
			{
				return false;
			}
			if (!_accountLeases.TryTransfer(accountId, videoTask.AttemptIdentity, text))
			{
				return false;
			}
			if (_window.TryGetSessionCoreWebView2(accountId, out CoreWebView2 core))
			{
				_window.ClearBrowserGenerationTarget(core, videoTask.AttemptIdentity);
			}
			App.LogMessage("TaskScheduler.Lease", "paused read-only reconciliation for login | account=" + accountId + " | attempt=" + videoTask.AttemptIdentity);
			return true;
		}
	}

	public bool ReleaseMaintenanceLease(string accountId, string operationId)
	{
		bool num = _accountLeases.Release(accountId, "maintenance:" + operationId, TimeSpan.Zero);
		if (num && !_disposed)
		{
			_window.Dispatcher.BeginInvoke((Action)delegate
			{
				ResumeAwaitingReconciliationAsync();
			});
		}
		return num;
	}

	public WorkerRuntimeSnapshot GetWorkerRuntimeSnapshot(bool loginActive, int loginQueueLength)
	{
		return WorkerRuntimeSnapshotBuilder.Build(MaxConcurrentTasks, EffectiveMaxConcurrentTasks, _taskQueue.ToList(), LeasedAccountCount, GetEligibleDolaAccountCount(), loginActive, loginQueueLength, ExecutionRiskMode, ExecutionDowngradeReason);
	}

	private int GetEligibleDolaAccountCount()
	{
		return _window.GetAccountsList().Count((AccountInfo account) => IsAccountAvailableForTask(account, AccountType.Dola, _window.GetQuotaLedger(), 2) && !IsAccountCircuitOpen(account.Id) && !_executionRisk.IsAccountQuarantined(account.Id));
	}

	public int SetRequestedConcurrency(int requestedConcurrency)
	{
		TaskExecutionConfig taskExecutionConfig = _window.GetTaskExecutionConfig();
		taskExecutionConfig.MaxConcurrency = Math.Clamp(requestedConcurrency, 1, 12);
		MaxConcurrentTasks = taskExecutionConfig.EffectiveMaxConcurrency;
		_window.PersistTaskExecutionState();
		TryProcessNext();
		return EffectiveMaxConcurrentTasks;
	}

	public int GetPendingCount()
	{
		return PendingCount;
	}

	public int GetRunningCount()
	{
		return _taskQueue.Count((VideoTask t) => t.Status == TaskStatus.Running);
	}

	public TaskScheduler(MainWindow window)
	{
		_window = window;
		_executionRisk = new TaskExecutionRiskController(_window.GetTaskExecutionRiskState());
		MaxConcurrentTasks = _window.GetTaskExecutionConfig().EffectiveMaxConcurrency;
		InboxDirectory = Path.Combine(App.AppDataDirectory, "tasks", "inbox");
		OutboxDirectory = Path.Combine(App.AppDataDirectory, "tasks", "outbox");
		ArchiveDirectory = Path.Combine(App.AppDataDirectory, "tasks", "archive");
		OutputDirectory = Path.Combine(App.AppDataDirectory, "outputs");
		Directory.CreateDirectory(InboxDirectory);
		Directory.CreateDirectory(OutboxDirectory);
		Directory.CreateDirectory(ArchiveDirectory);
		Directory.CreateDirectory(OutputDirectory);
		LoadDurableTaskReceipts();
		_inboxTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(10.0)
		};
		_inboxTimer.Tick += delegate
		{
			ImportPendingInboxTasks();
		};
		_inboxTimer.Start();
		_awaitingReconciliationTimer = new DispatcherTimer
		{
			Interval = AwaitingReconciliationPollInterval
		};
		_awaitingReconciliationTimer.Tick += delegate
		{
			ResumeAwaitingReconciliationAsync();
		};
		_awaitingReconciliationTimer.Start();
		RecoverTimedOutRunningTasks();
		ResumeAwaitingReconciliationAsync();
		_watchdogTimer = new System.Timers.Timer();
		_watchdogTimer.Interval = 300000.0;
		_watchdogTimer.AutoReset = true;
		_watchdogTimer.Elapsed += delegate
		{
			try
			{
				if (_window != null)
				{
					_window.Dispatcher.InvokeAsync(() => RecoverTimedOutRunningTasks());
				}
				else
				{
					RecoverTimedOutRunningTasks();
				}
			}
			catch (Exception ex)
			{
				App.LogException("TaskScheduler.Watchdog", ex);
			}
		};
		_watchdogTimer.Start();
		_failedRetryTimer = new System.Timers.Timer();
		_failedRetryTimer.Interval = FailedRetryScanInterval.TotalMilliseconds;
		_failedRetryTimer.AutoReset = true;
		_failedRetryTimer.Elapsed += delegate
		{
			try
			{
				if (_window != null)
				{
					_window.Dispatcher.InvokeAsync((Func<int>)RetryFailedTasks);
				}
				else
				{
					RetryFailedTasks();
				}
			}
			catch (Exception ex)
			{
				App.LogException("TaskScheduler.FailedRetryScanner", ex);
			}
		};
		_failedRetryTimer.Start();
	}

	private void LoadDurableTaskReceipts()
	{
		try
		{
			int num = 0;
			foreach (string item in Directory.EnumerateFiles(OutboxDirectory, "*.json", SearchOption.TopDirectoryOnly))
			{
				try
				{
					using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(item, Encoding.UTF8));
					JsonElement rootElement = jsonDocument.RootElement;
					string text = ReadString(rootElement, "Id", "id", "taskId", "TaskId");
					string shotId = ReadString(rootElement, "ShotId", "shotId");
					if (string.IsNullOrWhiteSpace(text) || !Enum.TryParse<TaskStatus>(ReadString(rootElement, "Status", "status"), ignoreCase: true, out var result))
					{
						continue;
					}
					DateTime createdTime = ReadDateTime(rootElement, File.GetLastWriteTime(item), "CreatedTime", "createdTime", "createdAt");
					bool flag = false;
					if (((uint)result <= 1u || result == TaskStatus.Retrying) ? true : false)
					{
						if (!ShouldRecoverFreshNonTerminalReceipt(createdTime, File.GetLastWriteTime(item), DateTime.Now))
						{
							result = TaskStatus.Failed;
							flag = false;
						}
						else if (result == TaskStatus.Running)
						{
							result = TaskStatus.Retrying;
							flag = true;
						}
					}
					if ((result == TaskStatus.Pending || (uint)(result - 2) <= 4u) ? true : false)
					{
						VideoTask videoTask = new VideoTask
						{
							Id = text,
							ShotId = shotId,
							TimelineStartSec = ReadDouble(rootElement, "TimelineStartSec", "timelineStartSec", "timeline_start_sec", "startSec", "start_sec"),
							TimelineEndSec = ReadDouble(rootElement, "TimelineEndSec", "timelineEndSec", "timeline_end_sec", "endSec", "end_sec"),
							Attempt = ReadInt(rootElement, 1, "Attempt", "attempt"),
							PromptDigest = ReadString(rootElement, "PromptDigest", "promptDigest"),
							NovelName = ReadString(rootElement, "NovelName", "novelName"),
							Episode = ReadString(rootElement, "Episode", "episode")
						};
						string text2 = ReadString(rootElement, "Platform", "platform");
						videoTask.Platform = ((text2 != null && text2.Length > 0) ? text2 : "DOLA");
						string text3 = ReadString(rootElement, "Duration", "duration");
						videoTask.Duration = ((text3 != null && text3.Length > 0) ? text3 : "10");
						string text4 = ReadString(rootElement, "Ratio", "ratio");
						videoTask.Ratio = ((text4 != null && text4.Length > 0) ? text4 : "16:9");
						videoTask.ReferenceImagePaths = ReadStringList(rootElement, "ReferenceImagePaths", "referenceImagePaths", "referenceImages", "reference_images");
						videoTask.Status = result;
						videoTask.AssignedAccountId = ReadString(rootElement, "AssignedAccountId", "assignedAccountId", "accountId");
						videoTask.MediaUrl = ReadString(rootElement, "MediaUrl", "mediaUrl");
						videoTask.DownloadedPath = ReadString(rootElement, "DownloadedPath", "downloadedPath");
						videoTask.OutputPath = ReadString(rootElement, "OutputPath", "outputPath");
						videoTask.OutputDirectory = ReadString(rootElement, "OutputDirectory", "outputDirectory");
						videoTask.OutputFileName = ReadString(rootElement, "OutputFileName", "outputFileName");
						videoTask.TaskDir = ReadString(rootElement, "TaskDir", "taskDir");
						videoTask.PromptPath = ReadString(rootElement, "PromptPath", "promptPath");
						videoTask.LastError = ((result == TaskStatus.Failed) ? "stale_nonterminal_receipt_after_restart" : (flag ? "recovered_running_receipt_after_restart" : ReadString(rootElement, "LastError", "lastError")));
						videoTask.CreatedTime = createdTime;
						videoTask.StartTime = (flag ? ((DateTime?)null) : ReadNullableDateTime(rootElement, "StartTime", "startTime", "startedAt"));
						videoTask.CompletedTime = ReadNullableDateTime(rootElement, "CompletedTime", "completedTime", "completedAt");
						videoTask.ReconciliationCaptureRefreshCount = ReadInt(rootElement, 0, "ReconciliationCaptureRefreshCount", "reconciliationCaptureRefreshCount");
						videoTask.QuotaAlreadyChargedByReadOnlyRecovery = ReadBool(rootElement, false, "QuotaAlreadyChargedByReadOnlyRecovery", "quotaAlreadyChargedByReadOnlyRecovery");
						videoTask.ReceiptPath = item;
						VideoTask task = videoTask;
						if (!_taskQueue.Any((VideoTask existing) => string.Equals(existing.AttemptIdentity, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase)))
						{
							_taskQueue.Add(task);
							num++;
						}
					}
				}
				catch (Exception ex)
				{
					App.LogException("TaskScheduler.LoadReceipt", ex);
				}
			}
			if (_taskQueue.Any(delegate(VideoTask videoTask2)
			{
				TaskStatus status = videoTask2.Status;
				return (status == TaskStatus.Pending || status == TaskStatus.Retrying) ? true : false;
			}))
			{
				SchedulePumpAfterDelayAsync(TimeSpan.FromSeconds(2.0));
			}
			if (num > 0)
			{
				App.LogMessage("TaskScheduler", $"已恢复 {num} 个终态任务回执");
			}
		}
		catch (Exception ex2)
		{
			App.LogException("TaskScheduler.LoadReceipts", ex2);
		}
	}

	public static bool ShouldRecoverFreshNonTerminalReceipt(DateTime createdTime, DateTime lastWriteTime, DateTime now)
	{
		DateTime dateTime = ((createdTime > lastWriteTime) ? createdTime : lastWriteTime);
		if (dateTime > now.AddMinutes(5.0))
		{
			return true;
		}
		return now - dateTime <= NonTerminalReceiptRecoveryWindow;
	}

	public bool EnsureTaskReceiptCommitted(VideoTask task)
	{
		if (task == null)
		{
			return false;
		}
		if (string.IsNullOrWhiteSpace(task.ReceiptPath) || !File.Exists(task.ReceiptPath))
		{
			return WriteTaskReceipt(task, task.Status == TaskStatus.Completed);
		}
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(task.ReceiptPath, Encoding.UTF8));
			string a = ReadString(jsonDocument.RootElement, "Id", "id", "taskId", "TaskId");
			string a2 = ReadString(jsonDocument.RootElement, "AttemptIdentity", "attemptIdentity");
			if (!string.Equals(a, task.Id, StringComparison.OrdinalIgnoreCase) || !string.Equals(a2, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase))
			{
				return WriteTaskReceipt(task, task.Status == TaskStatus.Completed);
			}
			return true;
		}
		catch
		{
			return WriteTaskReceipt(task, task.Status == TaskStatus.Completed);
		}
	}

	private void ArchiveStaleNonTerminalReceipt(string file, TaskStatus status)
	{
		try
		{
			string text = Path.Combine(ArchiveDirectory, "stale-nonterminal-outbox");
			Directory.CreateDirectory(text);
			string destFileName = Path.Combine(text, $"{Path.GetFileNameWithoutExtension(file)}_{DateTime.Now:yyyyMMddHHmmssfff}.json");
			File.Move(file, destFileName, overwrite: true);
			App.LogMessage("TaskScheduler.LoadReceipts", $"已归档旧非终态回执: {Path.GetFileName(file)} | status={status}");
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.ArchiveStaleReceipt", ex);
		}
	}

	private static string ReadString(JsonElement root, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String)
			{
				return value.GetString() ?? "";
			}
		}
		return "";
	}

	private static List<string> ReadStringList(JsonElement root, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Array)
			{
				return (from item in value.EnumerateArray()
					where item.ValueKind == JsonValueKind.String
					select item.GetString() ?? "" into item
					where !string.IsNullOrWhiteSpace(item)
					select item).ToList();
			}
		}
		return new List<string>();
	}

	private static int ReadInt(JsonElement root, int fallback, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var value2))
			{
				return value2;
			}
		}
		return fallback;
	}

	private static bool ReadBool(JsonElement root, bool fallback, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (root.TryGetProperty(propertyName, out var value) && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
			{
				return value.GetBoolean();
			}
		}
		return fallback;
	}

	private static double? ReadDouble(JsonElement root, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (root.TryGetProperty(propertyName, out var value))
			{
				if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var value2))
				{
					return value2;
				}
				if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out value2))
				{
					return value2;
				}
			}
		}
		return null;
	}

	private static DateTime ReadDateTime(JsonElement root, DateTime fallback, params string[] names)
	{
		return ReadNullableDateTime(root, names) ?? fallback;
	}

	private static DateTime? ReadNullableDateTime(JsonElement root, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String && DateTime.TryParse(value.GetString(), out var result))
			{
				return result;
			}
		}
		return null;
	}

	public bool AddTask(VideoTask task)
	{
		if (_disposed)
		{
			task.Status = TaskStatus.Failed;
			task.LastError = "任务调度器已停止";
			return false;
		}
		NormalizeTask(task);
		task.Duration = (task.RespectRequestedDuration ? DurationForcer.ResolveEffectiveDuration(task.Duration, force15Seconds: false) : DurationForcer.ResolveEffectiveDuration(task.Duration, _window.IsForce15SecondsEnabled()));
		_window.SetGenerationForceTarget(task.Duration, task.Ratio);
		string text = ValidateTask(task);
		if (text != null)
		{
			task.Status = TaskStatus.Failed;
			task.LastError = text;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", "拒绝任务: " + task.Id + " | " + text);
			this.QueueUpdated?.Invoke("rejected");
			return false;
		}
		VideoTask videoTask = _taskQueue.FirstOrDefault((VideoTask t) => string.Equals(t.AttemptIdentity, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase));
		if (videoTask != null)
		{
			TaskAttemptMatch taskAttemptMatch = TaskAttemptContract.Compare(videoTask, task);
			task.Status = TaskStatus.Failed;
			task.LastError = ((taskAttemptMatch == TaskAttemptMatch.IdentityConflict) ? "同一尝试标识对应了不同提示词或生成规格，拒绝覆盖" : $"该尝试已存在：{videoTask.Status}");
			this.QueueUpdated?.Invoke("rejected");
			return false;
		}
		_taskQueue.Add(task);
		if (!WriteTaskReceipt(task, success: false))
		{
			_taskQueue.Remove(task);
			task.Status = TaskStatus.Failed;
			task.LastError = "accepted_task_receipt_commit_failed";
			App.LogMessage("TaskScheduler", "鎷掔粷浠诲姟: " + task.Id + " | " + task.LastError);
			this.QueueUpdated?.Invoke("rejected");
			return false;
		}
		App.LogMessage("TaskScheduler", "任务入队: " + task.AttemptIdentity + " | promptDigest=" + task.PromptDigest.Substring(0, 12));
		this.QueueUpdated?.Invoke("added");
		TryProcessNext();
		return true;
	}

	public int ImportTasksFromFile(string path)
	{
		List<VideoTask> list = ParseTasks(File.ReadAllText(path, Encoding.UTF8), path, _window.GetFactoryRootDirectory());
		foreach (VideoTask item in list)
		{
			AddTask(item);
		}
		App.LogMessage("TaskScheduler", $"从文件导入任务: {list.Count} | {path}");
		return list.Count;
	}

	public int ImportPendingInboxTasks()
	{
		int num = 0;
		foreach (string item in Directory.EnumerateFiles(InboxDirectory, "*.json"))
		{
			try
			{
				num += ImportTasksFromFile(item);
				string destFileName = Path.Combine(ArchiveDirectory, $"{Path.GetFileNameWithoutExtension(item)}_{DateTime.Now:yyyyMMddHHmmssfff}.json");
				File.Move(item, destFileName);
			}
			catch (Exception ex)
			{
				App.LogException("TaskScheduler.Inbox", ex);
			}
		}
		return num;
	}

	private static List<VideoTask> ParseTasks(string json, string? sourcePath = null, string? configuredFactoryRoot = null)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(json);
		JsonElement rootElement = jsonDocument.RootElement;
		if (rootElement.ValueKind == JsonValueKind.Array)
		{
			return JsonSerializer.Deserialize<List<VideoTask>>(json, JsonOptions) ?? new List<VideoTask>();
		}
		if (rootElement.ValueKind != JsonValueKind.Object)
		{
			return new List<VideoTask>();
		}
		if (TryGetProperty(rootElement, out var property, "tasks", "Tasks") && property.ValueKind == JsonValueKind.Array)
		{
			JsonElement[] source = property.EnumerateArray().ToArray();
			if (source.Any(IsFactoryManifestEntry))
			{
				return ParseFactoryManifest(property, sourcePath, configuredFactoryRoot);
			}
			if (source.Any(IsFactoryTask))
			{
				return (from entry in source
					where entry.ValueKind == JsonValueKind.Object
					select ConvertFactoryTask(entry, sourcePath, configuredFactoryRoot)).ToList();
			}
			return JsonSerializer.Deserialize<VideoTaskBatch>(json, JsonOptions)?.Tasks ?? new List<VideoTask>();
		}
		if (IsFactoryTask(rootElement))
		{
			return new List<VideoTask> { ConvertFactoryTask(rootElement, sourcePath, configuredFactoryRoot) };
		}
		VideoTaskBatch videoTaskBatch = JsonSerializer.Deserialize<VideoTaskBatch>(json, JsonOptions);
		if (videoTaskBatch != null && videoTaskBatch.Tasks?.Count > 0)
		{
			return videoTaskBatch.Tasks;
		}
		VideoTask videoTask = JsonSerializer.Deserialize<VideoTask>(json, JsonOptions);
		return (videoTask == null) ? new List<VideoTask>() : new List<VideoTask> { videoTask };
	}

	private static List<VideoTask> ParseFactoryManifest(JsonElement taskArray, string? sourcePath, string? configuredFactoryRoot)
	{
		List<VideoTask> list = new List<VideoTask>();
		foreach (JsonElement item in taskArray.EnumerateArray())
		{
			string text = GetString(item, "task_dir", "taskDir");
			if (!string.IsNullOrWhiteSpace(text))
			{
				string text2 = ResolveImportedPath(text, sourcePath);
				string text3 = (Directory.Exists(text2) ? Path.Combine(text2, "task.json") : text2);
				if (!File.Exists(text3))
				{
					list.Add(new VideoTask
					{
						Id = (GetString(item, "task_id", "taskId") ?? Guid.NewGuid().ToString("N").Substring(0, 12)),
						Prompt = "",
						TaskDir = text2,
						LastError = "短剧工厂任务文件不存在：" + text3
					});
				}
				else
				{
					list.AddRange(ParseTasks(File.ReadAllText(text3, Encoding.UTF8), text3, configuredFactoryRoot));
				}
			}
		}
		return list;
	}

	private static bool IsFactoryManifestEntry(JsonElement entry)
	{
		if (entry.ValueKind == JsonValueKind.Object)
		{
			if (!HasProperty(entry, "task_dir", "taskDir"))
			{
				return HasProperty(entry, "output_filename", "outputFilename");
			}
			return true;
		}
		return false;
	}

	private static bool IsFactoryTask(JsonElement root)
	{
		if (!HasProperty(root, "task_id", "taskId") && !HasProperty(root, "prompt_file", "promptFile") && !HasProperty(root, "attachments") && !HasProperty(root, "referenceImages", "reference_images"))
		{
			return HasProperty(root, "outputPath", "output_path");
		}
		return true;
	}

	private static VideoTask ConvertFactoryTask(JsonElement root, string? sourcePath, string? configuredFactoryRoot)
	{
		string text = (string.IsNullOrWhiteSpace(sourcePath) ? "" : (Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? ""));
		string text2 = GetString(root, "prompt_file", "promptFile");
		string text3 = (string.IsNullOrWhiteSpace(text2) ? "" : ResolveImportedPath(text2, sourcePath));
		string text4 = (File.Exists(text3) ? File.ReadAllText(text3, Encoding.UTF8) : (GetString(root, "prompt", "Prompt") ?? ""));
		string text5 = GetFirstProvider(root) ?? "DOLA";
		string text6 = GetString(root, "novel", "NovelName") ?? "";
		string text7 = GetString(root, "episode", "Episode") ?? "";
		string text8 = GetString(root, "shot_id", "shotId", "ClipId") ?? "";
		double? timelineStartSec = GetDouble(root, "timeline_start_sec", "timelineStartSec", "start_sec", "startSec");
		double? timelineEndSec = GetDouble(root, "timeline_end_sec", "timelineEndSec", "end_sec", "endSec");
		if ((!timelineStartSec.HasValue || !timelineEndSec.HasValue) && TryParseTimeRange(GetString(root, "time_range", "timeRange", "TimeRange"), out var start, out var end))
		{
			double valueOrDefault = timelineStartSec.GetValueOrDefault();
			if (!timelineStartSec.HasValue)
			{
				valueOrDefault = start;
				timelineStartSec = valueOrDefault;
			}
			valueOrDefault = timelineEndSec.GetValueOrDefault();
			if (!timelineEndSec.HasValue)
			{
				valueOrDefault = end;
				timelineEndSec = valueOrDefault;
			}
		}
		if (string.IsNullOrWhiteSpace(text4) && !string.IsNullOrWhiteSpace(text2))
		{
			string text9 = InferFactoryTaskDir(text6, text7, text8, configuredFactoryRoot);
			string text10 = (string.IsNullOrWhiteSpace(text9) ? "" : ResolveImportedPath(text2, Path.Combine(text9, "task.json")));
			if (File.Exists(text10))
			{
				text = text9;
				text3 = text10;
				text4 = File.ReadAllText(text3, Encoding.UTF8);
			}
		}
		string text11 = GetString(root, "task_id", "taskId", "Id");
		if (string.IsNullOrWhiteSpace(text11))
		{
			text11 = string.Join("_", new string[3] { text6, text7, text8 }.Where((string s) => !string.IsNullOrWhiteSpace(s)));
		}
		string text12 = GetString(root, "output_directory", "outputDirectory", "OutputDirectory") ?? "";
		if (string.IsNullOrWhiteSpace(text12) && !string.IsNullOrWhiteSpace(text))
		{
			text12 = ResolveFactoryClipDirectory(text);
		}
		VideoTask videoTask = new VideoTask();
		videoTask.Id = (string.IsNullOrWhiteSpace(text11) ? Guid.NewGuid().ToString("N").Substring(0, 12) : text11);
		videoTask.NovelName = text6;
		videoTask.Episode = text7;
		videoTask.ShotId = text8;
		videoTask.TimelineStartSec = timelineStartSec;
		videoTask.TimelineEndSec = timelineEndSec;
		videoTask.Platform = (text5.Equals("doubao", StringComparison.OrdinalIgnoreCase) ? "Doubao" : "DOLA");
		videoTask.Prompt = text4;
		videoTask.PromptPath = (string.IsNullOrWhiteSpace(text3) ? null : text3);
		videoTask.TaskDir = (string.IsNullOrWhiteSpace(text) ? null : text);
		videoTask.Model = GetString(root, "video_model", "videoModel", "Model") ?? "Seedance 2.0 Fast";
		videoTask.Duration = GetNumberOrString(root, "requested_clip_seconds", "durationSeconds", "Duration", "duration") ?? "10";
		videoTask.RespectRequestedDuration = HasProperty(root, "requested_clip_seconds", "durationSeconds", "Duration", "duration");
		videoTask.Ratio = GetString(root, "ratio", "Ratio") ?? "16:9";
		videoTask.OutputDirectory = text12;
		videoTask.OutputFileName = GetString(root, "output_filename", "outputFilename", "OutputFileName") ?? "";
		videoTask.OutputPath = ResolveOptionalImportedPath(GetString(root, "outputPath", "OutputPath", "output_path"), sourcePath);
		VideoTask videoTask2 = videoTask;
		if (TryGetProperty(root, out var property, "attachments", "ReferenceImagePaths", "referenceImages", "reference_images") && property.ValueKind == JsonValueKind.Array)
		{
			string sourcePath2 = (string.IsNullOrWhiteSpace(text) ? sourcePath : Path.Combine(text, "task.json"));
			foreach (JsonElement item in property.EnumerateArray())
			{
				string text13 = ((item.ValueKind == JsonValueKind.String) ? item.GetString() : GetString(item, "file", "path", "File", "Path"));
				if (!string.IsNullOrWhiteSpace(text13))
				{
					videoTask2.ReferenceImagePaths.Add(ResolveImportedPath(text13, sourcePath2));
				}
			}
		}
		return videoTask2;
	}

	private static string InferFactoryTaskDir(string novel, string episode, string shotId, string? configuredFactoryRoot)
	{
		if (string.IsNullOrWhiteSpace(novel) || string.IsNullOrWhiteSpace(episode) || string.IsNullOrWhiteSpace(shotId))
		{
			return "";
		}
		string text = FactoryRootResolver.ResolveFactoryRoot(configuredFactoryRoot);
		if (string.IsNullOrWhiteSpace(text))
		{
			return "";
		}
		string text2 = Path.Combine(text, "projects", novel, "episodes", episode, "browser_tasks", shotId);
		if (!Directory.Exists(text2))
		{
			return "";
		}
		return text2;
	}

	private static string ResolveFactoryClipDirectory(string taskDir)
	{
		DirectoryInfo directoryInfo = new DirectoryInfo(Path.GetFullPath(taskDir));
		DirectoryInfo? parent = directoryInfo.Parent;
		if (parent != null && parent.Name.Equals("browser_tasks", StringComparison.OrdinalIgnoreCase))
		{
			return Path.Combine(directoryInfo.Parent.Parent?.FullName ?? directoryInfo.Parent.FullName, "clips");
		}
		return Path.Combine(directoryInfo.FullName, "clips");
	}

	private static string ResolveImportedPath(string path, string? sourcePath)
	{
		if (Path.IsPathRooted(path))
		{
			return Path.GetFullPath(path);
		}
		return Path.GetFullPath(Path.Combine(string.IsNullOrWhiteSpace(sourcePath) ? Environment.CurrentDirectory : (Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? Environment.CurrentDirectory), path));
	}

	private static string? ResolveOptionalImportedPath(string? path, string? sourcePath)
	{
		if (!string.IsNullOrWhiteSpace(path))
		{
			return ResolveImportedPath(path, sourcePath);
		}
		return null;
	}

	private static string? GetFirstProvider(JsonElement root)
	{
		if (TryGetProperty(root, out var property, "provider_priority", "providerPriority") && property.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in property.EnumerateArray())
			{
				if (item.ValueKind == JsonValueKind.String)
				{
					return item.GetString();
				}
			}
		}
		return GetString(root, "provider", "platform", "Platform");
	}

	private static string? GetNumberOrString(JsonElement element, params string[] names)
	{
		if (!TryGetProperty(element, out var property, names))
		{
			return null;
		}
		return property.ValueKind switch
		{
			JsonValueKind.String => property.GetString(), 
			JsonValueKind.Number => property.GetRawText(), 
			_ => null, 
		};
	}

	private static double? GetDouble(JsonElement element, params string[] names)
	{
		if (!TryGetProperty(element, out var property, names))
		{
			return null;
		}
		if (property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var value))
		{
			return value;
		}
		if (property.ValueKind == JsonValueKind.String && double.TryParse(property.GetString(), out value))
		{
			return value;
		}
		return null;
	}

	private static string? GetString(JsonElement element, params string[] names)
	{
		if (!TryGetProperty(element, out var property, names))
		{
			return null;
		}
		if (property.ValueKind != JsonValueKind.String)
		{
			return null;
		}
		return property.GetString();
	}

	private static bool TryParseTimeRange(string? text, out double start, out double end)
	{
		start = 0.0;
		end = 0.0;
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		Match match = Regex.Match(text, "(?<start>\\d+(?:\\.\\d+)?)\\s*(?:-|~|—|至|到)\\s*(?<end>\\d+(?:\\.\\d+)?)");
		if (!match.Success)
		{
			return false;
		}
		if (double.TryParse(match.Groups["start"].Value, out start))
		{
			return double.TryParse(match.Groups["end"].Value, out end);
		}
		return false;
	}

	private static bool HasProperty(JsonElement element, params string[] names)
	{
		JsonElement property;
		return TryGetProperty(element, out property, names);
	}

	private static bool TryGetProperty(JsonElement element, out JsonElement property, params string[] names)
	{
		foreach (string propertyName in names)
		{
			if (element.TryGetProperty(propertyName, out property))
			{
				return true;
			}
		}
		property = default(JsonElement);
		return false;
	}

	public void AddBatchTasks(string basePrompt, int count, Dictionary<string, List<string>>? variables = null)
	{
		for (int i = 1; i <= count; i++)
		{
			string text = basePrompt.Replace("{序号}", i.ToString()).Replace("{index}", i.ToString()).Replace("{n}", i.ToString());
			if (variables != null)
			{
				foreach (KeyValuePair<string, List<string>> variable in variables)
				{
					int index = (i - 1) % variable.Value.Count;
					text = text.Replace("{" + variable.Key + "}", variable.Value[index]);
				}
			}
			AddTask(new VideoTask
			{
				Prompt = text
			});
		}
		App.LogMessage("TaskScheduler", $"批量添加: {count} 个任务 | 队列总数: {_taskQueue.Count}");
	}

	public void TryProcessNext()
	{
		ProcessQueueAsync();
	}

	private Task ProcessQueueAsync()
	{
		if (_disposed || Interlocked.CompareExchange(ref _pumpRunning, 1, 0) != 0)
		{
			return Task.CompletedTask;
		}
		try
		{
			while (!_disposed && TaskDispatchPolicy.AvailableSlots(EffectiveMaxConcurrentTasks, RunningExecutionCount) > 0)
			{
				VideoTask videoTask = _taskQueue.FirstOrDefault(delegate(VideoTask t)
				{
					TaskStatus status = t.Status;
					return (status == TaskStatus.Pending || status == TaskStatus.Retrying) ? true : false;
				});
				if (videoTask != null)
				{
					int runningExecutionCount = RunningExecutionCount;
					ProcessTaskAsync(videoTask);
					if (RunningExecutionCount <= runningExecutionCount)
					{
						break;
					}
					continue;
				}
				break;
			}
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.ProcessQueue", ex);
		}
		finally
		{
			Interlocked.Exchange(ref _pumpRunning, 0);
		}
		return Task.CompletedTask;
	}

	private async Task ProcessTaskAsync(VideoTask task)
	{
		string leasedAccountId = null;
		CancellationTokenSource executionCancellation = null;
		try
		{
			_window.SetGenerationForceTarget(task.Duration, task.Ratio);
			task.AssignedAccountId = await SelectHealthyAccountForTaskAsync(task, CancellationToken.None);
			WriteTaskReceipt(task, success: false);
			if (string.IsNullOrWhiteSpace(task.AssignedAccountId))
			{
				if (HasEligibleAccountIgnoringLease(task))
				{
					task.Status = TaskStatus.Retrying;
					task.StartTime = null;
					SchedulePumpAfterDelayAsync(TimeSpan.FromSeconds(5.0));
					return;
				}
				task.LastError = "ERROR:account_pool_temporarily_exhausted:本轮账号健康门禁未找到可用于视频生成的DOLA账号";
				task.Status = TaskStatus.Failed;
				task.CompletedTime = DateTime.Now;
				WriteTaskReceipt(task, success: false);
				this.TaskCompleted?.Invoke(task, arg2: false);
				this.QueueUpdated?.Invoke("completed");
				return;
			}
			task.Status = TaskStatus.Running;
			task.StartTime = DateTime.Now;
			task.CompletedTime = null;
			task.LastError = null;
			leasedAccountId = task.AssignedAccountId;
			if (!TryReserveQuotaForAttempt(task, leasedAccountId))
			{
				task.Status = TaskStatus.Retrying;
				task.StartTime = null;
				SchedulePumpAfterDelayAsync(TimeSpan.FromSeconds(5.0));
				return;
			}
			if (!_accountLeases.TryAcquire(leasedAccountId, task.AttemptIdentity))
			{
				ReleaseQuotaReservationForAttempt(task.AttemptIdentity);
				task.Status = TaskStatus.Retrying;
				task.StartTime = null;
				SchedulePumpAfterDelayAsync(TimeSpan.FromSeconds(5.0));
				return;
			}
			int runningExecutionCount = RunningExecutionCount;
			executionCancellation = new CancellationTokenSource();
			lock (_executionGate)
			{
				_runningTaskCancellations[task.AttemptIdentity] = executionCancellation;
			}
			CancellationToken cancellationToken = executionCancellation.Token;
			TaskExecutionConfig taskExecutionConfig = _window.GetTaskExecutionConfig();
			if (TaskDispatchPolicy.ShouldApplyStartJitter(runningExecutionCount))
			{
				int num = Random.Shared.Next(taskExecutionConfig.EffectiveJitterMinSeconds, taskExecutionConfig.EffectiveJitterMaxSeconds + 1);
				App.LogMessage("TaskScheduler.Lease", $"{task.Id} 账号租约已取得，错峰等待 {num}s | account={leasedAccountId}");
				await Task.Delay(TimeSpan.FromSeconds(num), cancellationToken);
			}
			this.TaskStarted?.Invoke(task);
			App.LogMessage("TaskScheduler", $"开始执行: {task.Id} → 账号[{task.AssignedAccountId}]");
			bool success = false;
			try
			{
				bool flag = (await TryExecuteViaDolaCdpApiAsync(task, cancellationToken)) ?? (await ExecuteOnBrowserAsync(task, cancellationToken));
				success = flag;
				if (success)
				{
					flag = IsDownloadedTaskReady(task);
					if (!flag)
					{
						flag = await FinalizeSuccessfulTaskAsync(task);
					}
					success = flag;
					if (success)
					{
						task.Status = TaskStatus.Completed;
						task.CompletedTime = DateTime.Now;
						_window.MarkTaskQuotaConsumed(task.AssignedAccountId, GetTaskPlatform(task));
						RefreshQuotaAfterCompletionAsync(task.AssignedAccountId);
						WriteTaskReceipt(task, success: true);
						RecordQuotaUsageForTask(task);
						App.LogMessage("TaskScheduler", $"✅ 任务完成: {task.Id} | 耗时:{(DateTime.Now - (task.StartTime ?? DateTime.Now)).TotalSeconds:F0}s");
					}
					else
					{
						task.Status = TaskStatus.Failed;
						task.CompletedTime = DateTime.Now;
						WriteTaskReceipt(task, success: false);
						App.LogMessage("TaskScheduler", "❌ 任务后处理失败: " + task.Id + " | 原因: " + task.LastError);
					}
				}
				else if (IsTaskCanceled(task))
				{
					task.CompletedTime = DateTime.Now;
					WriteTaskReceipt(task, success: false);
					App.LogMessage("TaskScheduler", "任务已取消: " + task.Id);
				}
				else
				{
					success = await HandleFailureAsync(task, cancellationToken);
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed)
			{
				task.LastError = "用户取消";
				task.Status = TaskStatus.Failed;
				task.CompletedTime = DateTime.Now;
				WriteTaskReceipt(task, success: false);
				App.LogMessage("TaskScheduler", "任务已取消: " + task.Id);
			}
			catch (Exception ex2)
			{
				if (IsTaskCanceled(task))
				{
					WriteTaskReceipt(task, success: false);
				}
				else
				{
					task.LastError = ex2.Message;
					success = await HandleFailureAsync(task, cancellationToken);
				}
			}
			if (ReconciliationPolicy.ShouldNotifyTerminalCompletion(task.Status))
			{
				this.TaskCompleted?.Invoke(task, success);
				this.QueueUpdated?.Invoke("completed");
			}
			else
			{
				this.QueueUpdated?.Invoke(task.Status switch
				{
					TaskStatus.Retrying => "retrying", 
					TaskStatus.AwaitingReconciliation => "awaiting_reconciliation", 
					TaskStatus.ReadOnlyRecoveryRequired => "read_only_recovery_required", 
					_ => "state_changed", 
				});
			}
			if (task.Status != TaskStatus.Retrying)
			{
				_skippedAccountsByTask.Remove(task.AttemptIdentity);
			}
		}
		finally
		{
			if (executionCancellation != null)
			{
				lock (_executionGate)
				{
					_runningTaskCancellations.Remove(task.AttemptIdentity);
				}
				executionCancellation.Dispose();
			}
			if (!string.IsNullOrWhiteSpace(leasedAccountId))
			{
				if (ShouldHoldAwaitingLeaseAndBinding(task, DateTime.Now))
				{
					App.LogMessage("TaskScheduler.Lease", task.Id + " 软超时后保留只读租约 | account=" + leasedAccountId);
				}
				else
				{
					TimeSpan cooldown = TimeSpan.FromSeconds(_window.GetTaskExecutionConfig().EffectivePerAccountCooldownSeconds);
					_accountLeases.Release(leasedAccountId, task.AttemptIdentity, cooldown);
					App.LogMessage("TaskScheduler.Lease", $"{task.Id} 账号租约已释放 | account={leasedAccountId} | cooldown={cooldown.TotalSeconds:F0}s");
				}
			}
			if (task.Status != TaskStatus.AwaitingReconciliation)
			{
				ReleaseQuotaReservationForAttempt(task.AttemptIdentity);
			}
			if (!_disposed)
			{
				_window.Dispatcher.BeginInvoke(new Action(TryProcessNext));
			}
		}
	}

	private async Task RefreshQuotaAfterCompletionAsync(string accountId)
	{
		_ = 1;
		try
		{
			await Task.Delay(2500);
			await _window.RefreshQuotaForAccountAsync(accountId);
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.RefreshQuota", ex);
		}
	}

	private async Task SchedulePumpAfterDelayAsync(TimeSpan delay)
	{
		_ = 1;
		try
		{
			await Task.Delay(delay);
			if (!_disposed)
			{
				await _window.Dispatcher.BeginInvoke(new Action(TryProcessNext));
			}
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.DelayedPump", ex);
		}
	}

	private async Task ResumeAwaitingReconciliationAsync()
	{
		if (_disposed || Interlocked.CompareExchange(ref _awaitingReconciliationPump, 1, 0) != 0)
		{
			return;
		}
		try
		{
			foreach (VideoTask item in (from t in _taskQueue
				where t.Status == TaskStatus.AwaitingReconciliation
				orderby ResolveReconciliationOrigin(t)
				select t).ToList())
			{
				await TryReconcileAwaitingTaskAsync(item);
			}
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.ResumeAwaiting", ex);
		}
		finally
		{
			Interlocked.Exchange(ref _awaitingReconciliationPump, 0);
		}
	}

	private async Task TryReconcileAwaitingTaskAsync(VideoTask task)
	{
		lock (_executionGate)
		{
			if (!_activeAwaitingReconciliations.Add(task.AttemptIdentity))
			{
				return;
			}
		}
		try
		{
			await TryReconcileAwaitingTaskCoreAsync(task);
		}
		finally
		{
			lock (_executionGate)
			{
				_activeAwaitingReconciliations.Remove(task.AttemptIdentity);
			}
		}
	}

	private async Task TryReconcileAwaitingTaskCoreAsync(VideoTask task)
	{
		if (task.Status != TaskStatus.AwaitingReconciliation && task.Status != TaskStatus.ReadOnlyRecoveryRequired)
		{
			return;
		}
		if (TryApplyReconciliationHardDeadline(task, DateTime.Now))
		{
			ReleaseAwaitingLeaseAndBinding(task, "hard_deadline");
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler.Reconcile", task.AttemptIdentity + " 待对账超过硬截止，转 Failed 以待重试（M3）");
		}
		else
		{
			if (string.IsNullOrWhiteSpace(task.AssignedAccountId))
			{
				return;
			}
			string reconciliationAccountId = task.AssignedAccountId;
			if (!_accountLeases.TryAcquire(reconciliationAccountId, task.AttemptIdentity))
			{
				return;
			}
			CoreWebView2 core = null;
			bool flag = _window.TryGetSessionCoreWebView2(task.AssignedAccountId, out core);
			try
			{
				if (!flag || core == null)
				{
					_accountLeases.Release(task.AssignedAccountId, task.AttemptIdentity, TimeSpan.Zero);
					return;
				}
				CoreWebView2 core2 = core;
				if (task.Status != TaskStatus.ReadOnlyRecoveryRequired)
				{
					_window.SetBrowserGenerationTarget(core2, task.Duration, task.Ratio, task.AttemptIdentity);
				}
				ReconciliationWiring.SetBrowserReadOnlyCaptureTarget(core2, task.AttemptIdentity);
				MediaItem mediaItem = ParallelExecutionSafetyPolicy.SelectReconcilableMedia(_window.GetMediaItems().ToList(), task, allowRelaxed: true);
				if (mediaItem != null)
				{
					bool num = !ParallelExecutionSafetyPolicy.IsMediaForTask(mediaItem, task);
					VideoTask videoTask = task;
					if (videoTask.MediaUrl == null)
					{
						videoTask.MediaUrl = mediaItem.Url;
					}
					if (!string.IsNullOrWhiteSpace(mediaItem.LocalPath))
					{
						videoTask = task;
						if (videoTask.DownloadedPath == null)
						{
							videoTask.DownloadedPath = mediaItem.LocalPath;
						}
					}
					if (num)
					{
						App.LogMessage("TaskScheduler.Reconcile", $"{task.AttemptIdentity} 放宽匹配命中 | mediaKey={mediaItem.UniqueKey} | added={mediaItem.AddedTime:HH:mm:ss}");
					}
				}
				if (string.IsNullOrWhiteSpace(task.MediaUrl))
				{
					string pageText = DecodeScriptString(await core2.ExecuteScriptAsync("(function(){try{return (document.body?(document.body.innerText||document.body.textContent||''):'')+' '+(document.title||'');}catch(e){return '';}})()"));
					ReconciliationWiring.DolaErrorPage dolaErrorPage = ReconciliationWiring.RecordDetectedErrorPage(core2.Source ?? "", pageText);
					if (string.Equals(dolaErrorPage?.Reason, "quota_exhausted", StringComparison.OrdinalIgnoreCase))
					{
						task.LastError = "ERROR:quota_exhausted:" + dolaErrorPage.MatchedToken;
						ReleaseAwaitingLeaseAndBinding(task, null, core2);
						await HandleQuotaExhaustionAsync(task, CancellationToken.None);
						if (task.Status == TaskStatus.Failed)
						{
							this.TaskCompleted?.Invoke(task, arg2: false);
						}
						this.QueueUpdated?.Invoke((task.Status == TaskStatus.Retrying) ? "quota_rotated" : "completed");
						App.LogMessage("TaskScheduler.Reconcile", $"{task.AttemptIdentity} detected quota exhaustion during read-only reconciliation; status={task.Status}");
						return;
					}
				}
				if (string.IsNullOrWhiteSpace(task.MediaUrl) || IsBlobUrl(task.MediaUrl))
				{
					if (await ReconciliationWiring.ActivateCompletedDolaVideoAsync(core2, CancellationToken.None) > 0)
					{
						await Task.Delay(2500);
					}
					HashSet<string> source = await ScanPageVideoUrlsAsync(core2);
					string text = source.FirstOrDefault((string url) => !IsBlobUrl(url) && MediaResponsePolicy.IsVideoCandidate(url, null)) ?? source.FirstOrDefault((string url) => MediaResponsePolicy.IsVideoCandidate(url, null));
					if (!string.IsNullOrWhiteSpace(text))
					{
						task.MediaUrl = text;
						await _window.RegisterMediaItemAsync(new MediaItem
						{
							Type = "视频",
							Url = text,
							Thumbnail = "",
							AddedTime = DateTime.Now,
							UniqueKey = "vid_reconcile_" + Guid.NewGuid().ToString("N").Substring(0, 8),
							Vid = "",
							TaskId = task.AttemptIdentity,
							AccountId = task.AssignedAccountId,
							Platform = GetTaskPlatform(task).ToString()
						});
					}
				}
				if (string.IsNullOrWhiteSpace(task.MediaUrl) && string.IsNullOrWhiteSpace(task.DownloadedPath))
				{
					await TryRecoverLocalCacheMediaAsync(task);
				}
				if (string.IsNullOrWhiteSpace(task.MediaUrl) && AwaitingReconciliationCapturePolicy.ShouldRefresh(task, DateTime.Now))
				{
					DateTime refreshAt = DateTime.Now;
					if (await _window.RefreshDolaCaptureForAwaitingTaskAsync(core2, task.AttemptIdentity))
					{
						AwaitingReconciliationCapturePolicy.RecordRefresh(task, refreshAt);
						WriteTaskReceipt(task, success: false);
						App.LogMessage("TaskScheduler.Reconcile", $"replayed account response stream | attempt={task.AttemptIdentity} | pass={task.ReconciliationCaptureRefreshCount}/{3}");
					}
				}
				if (string.IsNullOrWhiteSpace(task.MediaUrl))
				{
					return;
				}
				bool flag2 = IsDownloadedTaskReady(task);
				if (!flag2)
				{
					flag2 = await FinalizeSuccessfulTaskAsync(task, core2);
				}
				if (flag2)
				{
					bool num2 = task.Status == TaskStatus.ReadOnlyRecoveryRequired || task.QuotaAlreadyChargedByReadOnlyRecovery;
					task.Status = TaskStatus.Completed;
					task.CompletedTime = DateTime.Now;
					if (!num2)
					{
						_window.MarkTaskQuotaConsumed(task.AssignedAccountId, GetTaskPlatform(task));
						RefreshQuotaAfterCompletionAsync(task.AssignedAccountId);
						RecordQuotaUsageForTask(task);
					}
					WriteTaskReceipt(task, success: true);
					ReleaseAwaitingLeaseAndBinding(task, null, core2, completed: true);
					this.TaskCompleted?.Invoke(task, arg2: true);
					this.QueueUpdated?.Invoke("completed");
					App.LogMessage("TaskScheduler.Reconcile", "待对账任务已完成: " + task.AttemptIdentity);
				}
			}
			catch (Exception ex)
			{
				App.LogException("TaskScheduler.Reconcile", ex);
			}
			finally
			{
				if (!ShouldHoldAwaitingLeaseAndBinding(task, DateTime.Now))
				{
					_accountLeases.Release(reconciliationAccountId, task.AttemptIdentity, TimeSpan.Zero);
				}
			}
		}
	}

	private void ReleaseAwaitingLeaseAndBinding(VideoTask task, string? reason, CoreWebView2? cwv = null, bool completed = false)
	{
		if (!completed && !string.IsNullOrWhiteSpace(reason))
		{
			task.LastError = "ERROR:reconciliation_hard_deadline:" + reason;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler.Reconcile", task.AttemptIdentity + " " + reason + "（M3 后改判 Failed，可被 M4 重试）");
		}
		if (!string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			_accountLeases.Release(task.AssignedAccountId, task.AttemptIdentity, TimeSpan.Zero);
		}
		if (cwv == null && !string.IsNullOrWhiteSpace(task.AssignedAccountId) && _window.TryGetSessionCoreWebView2(task.AssignedAccountId, out CoreWebView2 core))
		{
			cwv = core;
		}
		if (cwv != null)
		{
			_window.ClearBrowserGenerationTarget(cwv, task.AttemptIdentity);
		}
		ReconciliationWiring.ReleaseReadOnlyCaptureTarget(task.AttemptIdentity, cwv, restoreSource: false);
		if (completed || task.Status is TaskStatus.Completed or TaskStatus.Failed)
		{
			ReleaseQuotaReservationForAttempt(task.AttemptIdentity);
		}
	}

	private static DateTime ResolveReconciliationOrigin(VideoTask task)
	{
		return task.StartTime ?? task.CreatedTime;
	}

	private static bool HasAwaitingHardExpired(VideoTask task, DateTime now)
	{
		return now - ResolveReconciliationOrigin(task) >= AwaitingReconciliationHardDeadline;
	}

	public static bool TryApplyReconciliationHardDeadline(VideoTask task, DateTime now)
	{
		if (task.Status != TaskStatus.AwaitingReconciliation || !HasAwaitingHardExpired(task, now))
		{
			return false;
		}
		task.Status = TaskStatus.Failed;
		task.CompletedTime = DateTime.Now;
		task.LastError = "ERROR:reconciliation_hard_deadline:超过硬截止，标记失败以待重试";
		return true;
	}

	private static bool ShouldHoldAwaitingLeaseAndBinding(VideoTask task, DateTime now)
	{
		return ReconciliationPolicy.ShouldContinuePolling(task.Status);
	}

	private async Task<bool?> TryExecuteViaDolaCdpApiAsync(VideoTask task, CancellationToken cancellationToken)
	{
		if (GetTaskPlatform(task) != AccountType.Dola)
		{
			return null;
		}
		if (!ParallelExecutionSafetyPolicy.CanUseAccountUnawareCdp(EffectiveMaxConcurrentTasks))
		{
			App.LogMessage("DolaCdpApi", $"{task.Id} bypassed | videoConcurrency={EffectiveMaxConcurrentTasks} | account binding unavailable");
			return null;
		}
		string baseUrl = DolaCdpApiClient.ResolveBaseUrl();
		if (string.IsNullOrWhiteSpace(baseUrl))
		{
			return null;
		}
		try
		{
			DolaCdpApiClient client = new DolaCdpApiClient(baseUrl);
			if (!(await client.IsHealthyAsync()))
			{
				App.LogMessage("DolaCdpApi", task.Id + " unavailable | base=" + baseUrl);
				return null;
			}
			string outputPath = ResolveOutputPath(task);
			App.LogMessage("DolaCdpApi", $"{task.Id} start | base={baseUrl} | output={outputPath}");
			DolaCdpApiResult dolaCdpApiResult = await client.GenerateAndDownloadAsync(task, outputPath, cancellationToken);
			if (!dolaCdpApiResult.Success)
			{
				if (dolaCdpApiResult.Error == "用户取消")
				{
					task.LastError = "用户取消";
					task.Status = TaskStatus.Failed;
					return false;
				}
				if (dolaCdpApiResult.IsPlatformTimeout)
				{
					task.LastError = "ERROR:platform_timeout:" + dolaCdpApiResult.Error;
				}
				else
				{
					task.LastError = "DOLA CDP API失败：" + dolaCdpApiResult.Error;
				}
				App.LogMessage("DolaCdpApi", $"{task.Id} failed | platformTimeout={dolaCdpApiResult.IsPlatformTimeout} | apiTask={dolaCdpApiResult.TaskId ?? "-"} | error={dolaCdpApiResult.Error}");
				return false;
			}
			task.MediaUrl = dolaCdpApiResult.FileUrl;
			task.DownloadedPath = outputPath;
			App.LogMessage("DolaCdpApi", $"{task.Id} completed | apiTask={dolaCdpApiResult.TaskId} | size={dolaCdpApiResult.FileSize} | remote={dolaCdpApiResult.RemoteVideoPath ?? "-"}");
			await _window.RegisterMediaItemAsync(new MediaItem
			{
				Type = "视频",
				Url = (dolaCdpApiResult.FileUrl ?? ""),
				Thumbnail = "",
				AddedTime = DateTime.Now,
				UniqueKey = "vid_cdp_" + (dolaCdpApiResult.TaskId ?? Guid.NewGuid().ToString("N").Substring(0, 8)),
				Vid = (dolaCdpApiResult.TaskId ?? ""),
				TaskId = task.AttemptIdentity,
				AccountId = task.AssignedAccountId,
				Platform = "DOLA"
			});
			return true;
		}
		catch (Exception ex)
		{
			App.LogException("DolaCdpApi", ex);
			return null;
		}
	}

	private async Task<bool> ExecuteOnBrowserAsync(VideoTask task, CancellationToken cancellationToken)
	{
		if (await _window.EnsureSessionForAccountAsync(task.AssignedAccountId) == null)
		{
			task.LastError = "账号 [" + task.AssignedAccountId + "] 不存在或未初始化";
			return false;
		}
		if (!_window.TryGetSessionCoreWebView2(task.AssignedAccountId, out CoreWebView2 cwv))
		{
			task.LastError = "浏览器未就绪";
			return false;
		}
		_window.SetBrowserGenerationTarget(cwv, task.Duration, task.Ratio, task.AttemptIdentity);
		try
		{
			HashSet<string> baselineKeys = (from m in _window.GetMediaItems()
				select m.UniqueKey into k
				where !string.IsNullOrWhiteSpace(k)
				select k).ToHashSet<string>(StringComparer.OrdinalIgnoreCase);
			HashSet<string> baselineUrls = (from m in _window.GetMediaItems()
				where m.Type == "视频" && !string.IsNullOrWhiteSpace(m.Url)
				select m.Url).ToHashSet<string>(StringComparer.Ordinal);
			AccountType taskPlatform = GetTaskPlatform(task);
			string text = cwv.Source ?? "";
			App.LogMessage("TaskScheduler.E2E", $"{task.Id} start | platform={taskPlatform} | account={task.AssignedAccountId} | url={text} | duration={task.Duration} | ratio={task.Ratio} | baselineMedia={baselineKeys.Count}");
			string homeUrlForPlatform = GetHomeUrlForPlatform(taskPlatform);
			if (!IsTaskStartUrl(text, taskPlatform))
			{
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} navigate | {text} -> {homeUrlForPlatform}");
				cwv.Navigate(homeUrlForPlatform);
				await WaitForPageReadyAsync(cwv, 8000);
			}
			bool? flag = await WaitForLoginStatusAsync(task.AssignedAccountId);
			App.LogMessage("TaskScheduler.E2E", $"{task.Id} loginStatus={flag?.ToString() ?? "unknown"} | url={cwv.Source}");
			if (flag != true)
			{
				task.LastError = ((flag == false) ? ("账号 [" + task.AssignedAccountId + "] 未登录，请先手动登录一次") : ("账号 [" + task.AssignedAccountId + "] 登录状态未确认，请打开该账号确认会话"));
				return false;
			}
			if (!(await WaitForTaskSurfaceReadyAsync(cwv)))
			{
				task.LastError = "DOLA页面尚未渲染出可操作区域，请稍后重试或检查网络/代理";
				return false;
			}
			string text2 = await CheckCurrentPageLoggedInAsync(cwv);
			App.LogMessage("TaskScheduler.E2E", task.Id + " realLoginState=" + text2);
			if (IsExplicitLoginFailureState(text2))
			{
				task.LastError = "账号 [" + task.AssignedAccountId + "] 页面显示未登录或登录弹窗，跳过该账号";
				return false;
			}
			string text3 = await StartFreshConversationAsync(cwv);
			App.LogMessage("TaskScheduler.E2E", task.Id + " freshConversation=" + text3);
			if (Clicked(text3))
			{
				await Task.Delay(1200, cancellationToken);
				if (!(await WaitForTaskSurfaceReadyAsync(cwv, 15000)))
				{
					task.LastError = "新对话页面尚未渲染出可操作区域";
					return false;
				}
				text2 = await CheckCurrentPageLoggedInAsync(cwv);
				App.LogMessage("TaskScheduler.E2E", task.Id + " realLoginStateAfterFresh=" + text2);
				if (IsExplicitLoginFailureState(text2))
				{
					task.LastError = "账号 [" + task.AssignedAccountId + "] 新对话后页面显示未登录或登录弹窗，跳过该账号";
					return false;
				}
			}
			if (!(await UploadReferenceImagesAsync(cwv, task, cancellationToken)))
			{
				return false;
			}
			if (task.UploadValidationOnly)
			{
				if (!V3ExperimentExecutionPolicy.IsV3Experiment(task))
				{
					task.LastError = "ERROR:upload_validation_only_requires_v3_experiment";
					return false;
				}
				task.FailurePhase = "pre_submit_validation_complete";
				task.LastError = "INFO:reference_upload_validation_passed_no_submit";
				App.LogMessage("TaskScheduler.Upload", task.Id + " reference upload validation passed; generation submit intentionally skipped");
				return false;
			}
			string text4 = await ConfigureGenerationOptionsAsync(cwv, task);
			App.LogMessage("TaskScheduler.E2E", task.Id + " config=" + text4);
			if (text4.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
			{
				task.LastError = BuildSpecReadbackFailureError(task, cwv.Source ?? "", text4);
				return false;
			}
			string text5 = await CheckCurrentPageLoggedInAsync(cwv);
			App.LogMessage("TaskScheduler.E2E", task.Id + " realLoginStateAfterConfig=" + text5);
			if (IsExplicitLoginFailureState(text5))
			{
				task.LastError = "账号 [" + task.AssignedAccountId + "] 配置视频生成后出现登录弹窗，跳过该账号";
				return false;
			}
			if (await DolaConsentHelper.TryDismissConsentAsync(cwv))
			{
				await Task.Delay(800, cancellationToken);
			}
			App.LogMessage("TaskScheduler.E2E", task.Id + " submitViewportPrep=" + await PrepareDolaResponsiveViewportAsync(cwv));
			await Task.Delay(500, cancellationToken);
			string text6 = await FillPromptViaDevToolsAsync(cwv, task.Prompt);
			App.LogMessage("TaskScheduler.E2E", task.Id + " fillPrompt=" + text6);
			await Task.Delay(2200, cancellationToken);
			foreach (string item in from m in _window.GetMediaItems()
				where m.Type == "视频" && !string.IsNullOrWhiteSpace(m.Url)
				select m.Url)
			{
				baselineUrls.Add(item);
			}
			foreach (string item2 in await ScanPageVideoUrlsAsync(cwv))
			{
				baselineUrls.Add(item2);
			}
			if (!PrepareSubmitIntent(task, out string submitIntentError))
			{
				task.LastError = submitIntentError;
				return false;
			}
			string javaScript = $"\n(function() {{\n    try {{\n        const prompt = {JsonSerializer.Serialize(task.Prompt)};\n        const wantedDuration = {JsonSerializer.Serialize(task.Duration)};\n        const wantedRatio = {JsonSerializer.Serialize(task.Ratio)};\n        const trace = [];\n        const visible = el => {{\n            if (!el) return false;\n            const rect = el.getBoundingClientRect();\n            const style = window.getComputedStyle(el);\n            return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';\n        }};\n        const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n        const norm = text => (text || '').replace(/\\s+/g, '').toLowerCase();\n        const buttonSnapshot = () => Array.from(document.querySelectorAll('button,[role=\"button\"]'))\n            .filter(visible)\n            .filter(el => !automationOverlay(el))\n            .slice(0, 40)\n            .map(el => (el.textContent || el.getAttribute('aria-label') || el.title || el.getAttribute('data-testid') || '').trim())\n            .filter(Boolean)\n            .slice(0, 20)\n            .join('|');\n        const done = payload => JSON.stringify(payload);\n        const clickByText = texts => {{\n            const wanted = texts.map(norm).filter(Boolean);\n            if (wanted.length === 0) return false;\n            const nodes = Array.from(document.querySelectorAll('button,[role=\"button\"],div,span'))\n                .filter(visible)\n                .filter(el => !automationOverlay(el))\n                .filter(el => {{\n                    const text = norm(el.textContent || el.getAttribute('aria-label') || el.title || '');\n                    return text && wanted.some(w => text === w || text.includes(w));\n                }});\n            const node = nodes.sort((a,b) => {{\n                const ar = a.getBoundingClientRect();\n                const br = b.getBoundingClientRect();\n                return (ar.width * ar.height) - (br.width * br.height);\n            }})[0];\n            if (!node) return false;\n            node.click();\n            trace.push('click:' + (node.textContent || node.getAttribute('aria-label') || node.title || '').trim().slice(0, 30));\n            return true;\n        }};\n\n        clickByText(['我知道了', '知道了', '同意', '确认']);\n\n        // 查找输入框（豆包/DOLA的文本输入区域）\n        var inputAreas = document.querySelectorAll('[contenteditable=\"true\"], textarea, input[type=\"text\"]');\n        var targetInput = null;\n        \n        targetInput = Array.from(inputAreas)\n            .filter(el => visible(el) && !el.disabled && !el.readOnly)\n            .sort((a, b) => {{\n                const ar = a.getBoundingClientRect();\n                const br = b.getBoundingClientRect();\n                const as = ar.width * ar.height + (ar.top > window.innerHeight * 0.45 ? 100000 : 0);\n                const bs = br.width * br.height + (br.top > window.innerHeight * 0.45 ? 100000 : 0);\n                return bs - as;\n            }})[0] || null;\n\n        if (!targetInput && inputAreas.length > 0) {{\n            targetInput = inputAreas[inputAreas.length - 1];\n        }}\n        \n        if (!targetInput) {{\n            return done({{ ok: false, error: '未找到输入框', inputs: inputAreas.length, buttons: buttonSnapshot(), trace }});\n        }}\n        \n        // 聚焦并输入prompt。优先使用前置的 DevTools 原生输入，避免直接改 DOM 后前端状态未更新。\n        targetInput.focus();\n\n        const promptReadback = el => (el && (el.innerText || el.value || el.textContent || '')) || '';\n        const promptLooksFilled = el => promptReadback(el).replace(/\\s+/g, '').includes(prompt.slice(0, Math.min(40, prompt.length)).replace(/\\s+/g, ''));\n\n        if (window.__codexPromptFilled !== true || !promptLooksFilled(targetInput)) {{\n            if (targetInput.tagName === 'TEXTAREA' || targetInput.tagName === 'INPUT') {{\n                const setter = Object.getOwnPropertyDescriptor(targetInput.__proto__, 'value')?.set;\n                if (setter) setter.call(targetInput, prompt);\n                else targetInput.value = prompt;\n                targetInput.dispatchEvent(new Event('input', {{ bubbles: true }}));\n                targetInput.dispatchEvent(new Event('change', {{ bubbles: true }}));\n            }} else {{\n                const selection = window.getSelection();\n                const range = document.createRange();\n                range.selectNodeContents(targetInput);\n                selection.removeAllRanges();\n                selection.addRange(range);\n                document.execCommand('insertText', false, prompt);\n                targetInput.dispatchEvent(new InputEvent('input', {{ bubbles: true, inputType: 'insertText', data: prompt }}));\n                targetInput.dispatchEvent(new Event('change', {{ bubbles: true }}));\n                targetInput.dispatchEvent(new KeyboardEvent('keyup', {{ bubbles: true, key: ' ', code: 'Space' }}));\n                if (!promptLooksFilled(targetInput)) {{\n                    targetInput.textContent = prompt;\n                    targetInput.dispatchEvent(new InputEvent('input', {{ bubbles: true, inputType: 'insertText', data: prompt }}));\n                    targetInput.dispatchEvent(new Event('change', {{ bubbles: true }}));\n                }}\n            }}\n        }}\n\n        if (!promptLooksFilled(targetInput)) {{\n            return done({{\n                ok: false,\n                error: 'prompt_not_inserted',\n                promptLen: prompt.length,\n                actualLen: promptReadback(targetInput).length,\n                inputTag: targetInput.tagName,\n                inputPreview: promptReadback(targetInput).slice(0, 80),\n                buttons: buttonSnapshot(),\n                trace\n            }});\n        }}\n        \n        // 查找真正的发送按钮。不能按“生成”泛匹配，否则会点到“视频生成”工具栏按钮。\n        const inputRect = targetInput.getBoundingClientRect();\n        const toolText = /^(快速|视频生成|图像生成|PPT生成|帮我写作|翻译|更多|参考图|上传图片|图片|添加图片|模型.*|Seedance.*|.*Seedance.*|比例.*|.*比例.*|\\d+s|\\d+|9:16|16:9|1:1)$/i;\n        const sendWords = /发送|提交|send|submit/i;\n        const candidates = Array.from(document.querySelectorAll('button, [role=\"button\"], [aria-label], [data-testid]'))\n            .filter(btn => visible(btn) && !btn.disabled && btn.getAttribute('aria-disabled') !== 'true')\n            .filter(btn => !automationOverlay(btn))\n            .map(btn => {{\n                const rect = btn.getBoundingClientRect();\n                const text = (btn.textContent || '').replace(/\\s+/g, '').trim();\n                const label = (btn.getAttribute('aria-label') || btn.title || btn.getAttribute('data-testid') || '').trim();\n                const cls = (btn.className || '').toString();\n                const html = (btn.innerHTML || '');\n                const blob = cls + ' ' + html;\n                const nearInput = rect.top >= inputRect.top - 12 && rect.bottom <= inputRect.bottom + 80;\n                const rightOfInput = rect.left >= inputRect.left + inputRect.width * 0.55 || rect.right >= inputRect.right - 160;\n                const primarySend = /g-send-msg-btn|send-msg-btn|!bg-g-send-msg-btn|bg-dbx-text-highlight|text-dbx-text-static-white-primary/i.test(blob);\n                const svgHint = blob.match(/svg|path|arrow|send|paper|plane/i);\n                const compact = text || label;\n                if (toolText.test(compact)) return null;\n                if (!sendWords.test(label) && !sendWords.test(text) && text) return null;\n                if (!sendWords.test(label) && !sendWords.test(text) && !(nearInput && rightOfInput && (svgHint || !text))) return null;\n\n                let score = 0;\n                if (primarySend) score += 1200;\n                if (sendWords.test(label)) score += 1000;\n                if (sendWords.test(text)) score += 900;\n                if (nearInput) score += 500;\n                if (rect.top > window.innerHeight * 0.55) score += 250;\n                if (rect.left > window.innerWidth * 0.55) score += 150;\n                if (!text && rect.width <= 90 && rect.height <= 90) score += 120;\n                if (rect.right >= inputRect.right - 140) score += 80;\n                if (rect.width >= 18 && rect.height >= 18 && rect.width <= 96 && rect.height <= 96) score += 50;\n\n                return {{ btn, score, text, label, rect }};\n            }})\n            .filter(Boolean)\n            .filter(x => x.score >= 500)\n            .sort((a, b) => (b.score - a.score) || (b.rect.left - a.rect.left));\n\n        var sendBtn = candidates[0]?.btn || null;\n        const candidateSnapshot = candidates.slice(0, 6).map(x => ({{\n            score: x.score,\n            text: x.text,\n            label: x.label,\n            tag: x.btn.tagName,\n            cls: (x.btn.className || '').toString().slice(0, 80),\n            rect: [Math.round(x.rect.left), Math.round(x.rect.top), Math.round(x.rect.width), Math.round(x.rect.height)]\n        }}));\n        \n        if (sendBtn) {{\n            const r = sendBtn.getBoundingClientRect();\n            return done({{\n                ok: true,\n                action: 'needsNativeClick',\n                inputTag: targetInput.tagName,\n                promptLen: prompt.length,\n                inputPreview: (targetInput.innerText || targetInput.value || '').slice(0, 60),\n                sendText: (sendBtn.textContent || sendBtn.getAttribute('aria-label') || sendBtn.title || sendBtn.getAttribute('data-testid') || '').trim(),\n                sendPoint: {{ x: r.left + r.width / 2, y: r.top + r.height / 2 }},\n                sendScore: candidates[0]?.score || 0,\n                sendCandidates: candidateSnapshot,\n                buttons: buttonSnapshot(),\n                trace\n            }});\n        }}\n\n        const fallbackButtons = Array.from(document.querySelectorAll('button, [role=\"button\"]'))\n            .filter(btn => visible(btn) && !btn.disabled && btn.getAttribute('aria-disabled') !== 'true')\n            .filter(btn => !automationOverlay(btn))\n            .map(btn => {{\n                const rect = btn.getBoundingClientRect();\n                const text = (btn.textContent || '').replace(/\\s+/g, '').trim();\n                const html = (btn.innerHTML || '');\n                const nearInput = rect.top >= inputRect.top - 18 && rect.bottom <= inputRect.bottom + 90;\n                const rightOfInput = rect.left >= inputRect.left + inputRect.width * 0.55 || rect.right >= inputRect.right - 80;\n                const looksSend = !text && /svg|path|send|arrow|g-send-msg-btn/i.test(html + ' ' + (btn.className || ''));\n                if (!nearInput || !rightOfInput || !looksSend) return null;\n                if (rect.width < 18 || rect.height < 18 || rect.width > 72 || rect.height > 72) return null;\n                return {{ btn, rect, text, html: html.slice(0, 160) }};\n            }})\n            .filter(Boolean)\n            .sort((a, b) => (b.rect.top + b.rect.left) - (a.rect.top + a.rect.left));\n        const fallback = fallbackButtons[0];\n        if (fallback) {{\n            const r = fallback.rect;\n            return done({{\n                ok: true,\n                action: 'needsNativeClick',\n                inputTag: targetInput.tagName,\n                promptLen: prompt.length,\n                inputPreview: (targetInput.innerText || targetInput.value || '').slice(0, 60),\n                sendPoint: {{ x: r.left + r.width / 2, y: r.top + r.height / 2 }},\n                sendCandidates: fallbackButtons.slice(0, 4).map(x => ({{\n                    text: x.text,\n                    rect: [Math.round(x.rect.left), Math.round(x.rect.top), Math.round(x.rect.width), Math.round(x.rect.height)],\n                    html: x.html\n                }})),\n                buttons: buttonSnapshot(),\n                trace\n            }});\n        }}\n        \n        return done({{\n            ok: true,\n            action: 'needsNativeEnter',\n            inputTag: targetInput.tagName,\n            promptLen: prompt.length,\n            inputPreview: (targetInput.innerText || targetInput.value || '').slice(0, 60),\n            sendCandidates: candidateSnapshot,\n            buttons: buttonSnapshot(),\n            trace\n        }});\n        \n    }} catch(e) {{\n        return JSON.stringify({{ ok: false, error: e.message, stack: e.stack || '' }});\n    }}\n}})()";
			string resultStr = DecodeScriptString(await cwv.ExecuteScriptAsync(javaScript));
			App.LogMessage("TaskScheduler.E2E", task.Id + " submitResult=" + resultStr);
			if (TryGetNativeClickPoint(resultStr, out var clickX, out var clickY))
			{
				await DispatchDevToolsMouseClickAsync(cwv, clickX, clickY, cancellationToken);
				MarkSubmitIntentClicked(task);
				await Task.Delay(800, cancellationToken);
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} nativeClickDispatched x={clickX:0.#} y={clickY:0.#}");
			}
			else
			{
				if (resultStr.Contains("\"needsNativeClick\"", StringComparison.OrdinalIgnoreCase))
				{
					task.LastError = "原生点击坐标解析失败";
					return false;
				}
				if (resultStr.Contains("\"needsNativeEnter\"", StringComparison.OrdinalIgnoreCase))
				{
					string text7 = await FindNativeSendButtonPointAsync(cwv, 6000, cancellationToken);
					App.LogMessage("TaskScheduler.E2E", task.Id + " lateSendButton=" + text7);
					if (!TryGetNativeClickPoint(text7, out clickX, out clickY))
					{
						task.LastError = "发送按钮不可用：" + text7;
						return false;
					}
					await DispatchDevToolsMouseClickAsync(cwv, clickX, clickY, cancellationToken);
					MarkSubmitIntentClicked(task);
					await Task.Delay(800, cancellationToken);
					App.LogMessage("TaskScheduler.E2E", $"{task.Id} nativeClickDispatchedLate x={clickX:0.#} y={clickY:0.#}");
				}
			}
			if (IsSubmitError(resultStr, out string error))
			{
				task.LastError = error;
				return false;
			}
			string text8 = await CheckCurrentPageLoggedInAsync(cwv);
			App.LogMessage("TaskScheduler.E2E", task.Id + " realLoginStateAfterSubmit=" + text8);
			if (IsExplicitLoginFailureState(text8))
			{
				task.LastError = "账号 [" + task.AssignedAccountId + "] 提交后出现登录弹窗，跳过该账号";
				return false;
			}
			if (!(await EnsureSubmissionAcceptedAsync(cwv, task, cancellationToken)))
			{
				return false;
			}
			await MarkSubmitIntentAcceptedAsync(cwv, task);
			RefreshQuotaAfterSubmitAsync(task.AssignedAccountId);
			bool flag2 = await WaitForGenerationResultAsync(cwv, task, baselineKeys, baselineUrls, cancellationToken);
			if (flag2 && IsBlobUrl(task.MediaUrl))
			{
				bool flag3 = IsDownloadedTaskReady(task);
				if (!flag3)
				{
					flag3 = await FinalizeSuccessfulTaskAsync(task, cwv);
				}
				return flag3;
			}
			return flag2;
		}
		catch (Exception ex)
		{
			task.LastError = ex.Message;
			App.LogException("TaskScheduler.Execute", ex);
			return false;
		}
		finally
		{
			if (!ShouldHoldAwaitingLeaseAndBinding(task, DateTime.Now))
			{
				_window.ClearBrowserGenerationTarget(cwv, task.AttemptIdentity);
			}
		}
	}

	private async Task<bool> EnsureSubmissionAcceptedAsync(CoreWebView2 cwv, VideoTask task, CancellationToken cancellationToken)
	{
		(int InputLength, string BodyText) snapshot = (InputLength: -1, BodyText: "");
		for (int clickAttempt = 0; clickAttempt < 2; clickAttempt++)
		{
			for (int check = 0; check < 10; check++)
			{
				await Task.Delay(1000, cancellationToken);
				snapshot = await ReadSubmissionSnapshotAsync(cwv);
				if (IsSubmissionAccepted(snapshot.InputLength, snapshot.BodyText))
				{
					App.LogMessage("TaskScheduler.E2E", $"{task.Id} submitAccepted | inputLen={snapshot.InputLength}");
					return true;
				}
			}
			if (clickAttempt == 0)
			{
				string text = await FindNativeSendButtonPointAsync(cwv, 6000, cancellationToken);
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} submitUnconfirmed | inputLen={snapshot.InputLength} | singleAttemptConfirmPoint={text}");
				if (!TryGetNativeClickPoint(text, out var clickX, out var clickY))
				{
					task.LastError = "ERROR:submit_unconfirmed_single_attempt:no_confirm_click";
					break;
				}
				await DispatchDevToolsMouseClickAsync(cwv, clickX, clickY, cancellationToken);
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} singleAttemptConfirmNativeClick x={clickX:0.#} y={clickY:0.#}");
			}
		}
		task.LastError = $"ERROR:submit_unconfirmed:inputLen={snapshot.InputLength}";
		return false;
	}

	private bool PrepareSubmitIntent(VideoTask task, out string error)
	{
		error = "";
		if (!V3ExperimentExecutionPolicy.IsV3Experiment(task))
		{
			return true;
		}
		V3ExperimentExecutionPolicy.Apply(task);
		string path = ResolveSubmitIntentPath(task);
		if (File.Exists(path))
		{
			try
			{
				using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
				string state = document.RootElement.TryGetProperty("state", out var stateElement) ? (stateElement.GetString() ?? "") : "";
				string platformTaskId = document.RootElement.TryGetProperty("platform_task_id", out var idElement) ? (idElement.GetString() ?? "") : "";
				if (state is "prepared" or "clicked" or "submitted" || !string.IsNullOrWhiteSpace(platformTaskId))
				{
					error = $"ERROR:submit_intent_already_recorded:{task.SubmitIntentId}:state={state}";
					return false;
				}
			}
			catch (Exception ex)
			{
				error = "ERROR:submit_intent_record_unreadable:" + ex.Message;
				return false;
			}
		}
		task.SubmitIntentPreparedAt = DateTime.Now;
		task.SubmitIntentState = "prepared";
		WriteSubmitIntentRecord(task);
		WriteTaskReceipt(task, success: false);
		App.LogMessage("TaskScheduler.SubmitIntent", $"prepared | experiment={task.ExperimentId} | shot={task.ShotId} | attempt={task.Attempt} | attachments={task.AttachmentsHash} | prompt={task.PromptDigest} | intent={task.SubmitIntentId}");
		return true;
	}

	private void MarkSubmitIntentClicked(VideoTask task)
	{
		if (!V3ExperimentExecutionPolicy.IsV3Experiment(task))
		{
			return;
		}
		task.SubmitClickedAt = DateTime.Now;
		task.SubmitIntentState = "clicked";
		WriteSubmitIntentRecord(task);
		WriteTaskReceipt(task, success: false);
	}

	private async Task MarkSubmitIntentAcceptedAsync(CoreWebView2 cwv, VideoTask task)
	{
		if (!V3ExperimentExecutionPolicy.IsV3Experiment(task))
		{
			return;
		}
		task.PlatformTaskId = await QueryPlatformTaskIdAsync(cwv, task);
		task.SubmissionAcceptedAt = DateTime.Now;
		task.SubmitIntentState = "submitted";
		WriteSubmitIntentRecord(task);
		WriteTaskReceipt(task, success: false);
		App.LogMessage("TaskScheduler.SubmitIntent", $"submitted | intent={task.SubmitIntentId} | platformTask={task.PlatformTaskId}");
	}

	private static async Task<string> QueryPlatformTaskIdAsync(CoreWebView2 cwv, VideoTask task)
	{
		const string script = """
(() => {
  const candidates = [];
  for (const element of document.querySelectorAll('[data-task-id],[data-taskid],[data-id]')) {
    for (const name of ['data-task-id','data-taskid','data-id']) {
      const value = element.getAttribute(name);
      if (value && /^[a-zA-Z0-9_-]{8,}$/.test(value)) candidates.push(value);
    }
  }
  const resources = performance.getEntriesByType('resource').map(entry => entry.name).reverse();
  for (const url of resources) {
    const match = String(url).match(/[?&](?:task_id|taskId)=([^&#]+)/i)
      || String(url).match(/\/(?:video\/(?:status|result)|task)\/([^/?#]+)/i);
    if (match) candidates.push(decodeURIComponent(match[1]));
  }
  const chat = location.pathname.match(/\/chat\/([^/?#]+)/i);
  return JSON.stringify({
    platformTaskId:candidates[0] || (chat ? 'chat:' + chat[1] : ''),
    source:candidates.length ? 'page_or_resource' : (chat ? 'chat_fallback' : 'manager_fallback')
  });
})()
""";
		string raw = await ExecuteJsonStringAsync(cwv, script);
		try
		{
			using JsonDocument document = JsonDocument.Parse(raw);
			string value = document.RootElement.TryGetProperty("platformTaskId", out var idElement) ? (idElement.GetString() ?? "") : "";
			return string.IsNullOrWhiteSpace(value) ? "manager:" + task.Id : value;
		}
		catch
		{
			return "manager:" + task.Id;
		}
	}

	private static string ResolveSubmitIntentPath(VideoTask task)
	{
		string directory = !string.IsNullOrWhiteSpace(task.OutputDirectory)
			? task.OutputDirectory
			: Path.Combine(App.AppDataDirectory, "tasks", "submit_intents");
		Directory.CreateDirectory(directory);
		return Path.Combine(directory, "submit_intent_" + SanitizeFileName(task.SubmitIntentId ?? task.AttemptIdentity) + ".json");
	}

	private static void WriteSubmitIntentRecord(VideoTask task)
	{
		string path = ResolveSubmitIntentPath(task);
		string contents = JsonSerializer.Serialize(new
		{
			experiment_id = task.ExperimentId,
			shot_id = task.ShotId,
			attempt = task.Attempt,
			attachments_hash = task.AttachmentsHash,
			prompt_hash = task.PromptDigest,
			submit_intent_id = task.SubmitIntentId,
			state = task.SubmitIntentState,
			platform_task_id = task.PlatformTaskId,
			prepared_at = task.SubmitIntentPreparedAt,
			clicked_at = task.SubmitClickedAt,
			submission_accepted_at = task.SubmissionAcceptedAt
		}, JsonOptions);
		string temp = path + ".tmp";
		File.WriteAllText(temp, contents, Encoding.UTF8);
		if (File.Exists(path))
		{
			File.Replace(temp, path, null);
		}
		else
		{
			File.Move(temp, path);
		}
	}

	private static Task<string> ClickCurrentSendButtonViaDomAsync(CoreWebView2 cwv)
	{
		return ExecuteJsonStringAsync(cwv, "\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.display !== 'none'\n            && style.visibility !== 'hidden' && style.pointerEvents !== 'none';\n    };\n    const inputs = Array.from(document.querySelectorAll('[contenteditable=\"true\"], textarea, input[type=\"text\"]'))\n        .filter(visible)\n        .sort((a, b) => b.getBoundingClientRect().top - a.getBoundingClientRect().top);\n    const input = inputs[0] || null;\n    if (!input) return JSON.stringify({ clicked:false, reason:'no_input' });\n    const inputRect = input.getBoundingClientRect();\n    const candidates = Array.from(document.querySelectorAll('button,[role=\"button\"]'))\n        .filter(visible)\n        .filter(btn => !btn.disabled && btn.getAttribute('aria-disabled') !== 'true')\n        .map(btn => ({\n            btn,\n            rect: btn.getBoundingClientRect(),\n            text: (btn.innerText || btn.textContent || '').trim(),\n            blob: String(btn.className || '') + (btn.innerHTML || '')\n        }))\n        .filter(x => x.rect.top >= inputRect.top - 40 && x.rect.right >= inputRect.right - 80)\n        .filter(x => !x.text && /g-send-msg-btn|send-msg-btn|bg-dbx-text-highlight/i.test(x.blob))\n        .sort((a, b) => b.rect.left - a.rect.left);\n    const candidate = candidates[0];\n    if (!candidate) return JSON.stringify({ clicked:false, reason:'no_send_button' });\n    candidate.btn.click();\n    return JSON.stringify({ clicked:true });\n})()");
	}

	private static async Task<(int InputLength, string BodyText)> ReadSubmissionSnapshotAsync(CoreWebView2 cwv)
	{
		string text = DecodeScriptString(await cwv.ExecuteScriptAsync("\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility !== 'hidden';\n    };\n    const inputs = Array.from(document.querySelectorAll('[contenteditable=\"true\"], textarea, input[type=\"text\"]'))\n        .filter(visible)\n        .sort((a, b) => b.getBoundingClientRect().top - a.getBoundingClientRect().top);\n    const input = inputs[0] || null;\n    const inputText = input ? (input.innerText || input.value || input.textContent || '') : '';\n    const bodyText = document.body && document.body.innerText ? document.body.innerText : '';\n    return JSON.stringify({ inputLength: input ? inputText.length : -1, bodyText: bodyText.slice(-8000) });\n})()"));
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(text);
			JsonElement rootElement = jsonDocument.RootElement;
			JsonElement value;
			int item = (rootElement.TryGetProperty("inputLength", out value) ? value.GetInt32() : (-1));
			JsonElement value2;
			string item2 = (rootElement.TryGetProperty("bodyText", out value2) ? (value2.GetString() ?? "") : "");
			return (InputLength: item, BodyText: item2);
		}
		catch
		{
			return (InputLength: -1, BodyText: text);
		}
	}

	public static bool IsSubmissionAccepted(int inputLength, string? bodyText)
	{
		if (inputLength >= 0 && inputLength < 20)
		{
			return true;
		}
		if (string.IsNullOrWhiteSpace(bodyText))
		{
			return false;
		}
		if (!bodyText.Contains("这就为您生成", StringComparison.OrdinalIgnoreCase) && !bodyText.Contains("正在为您生成视频", StringComparison.OrdinalIgnoreCase) && !bodyText.Contains("正在生成视频", StringComparison.OrdinalIgnoreCase) && !bodyText.Contains("预计等待", StringComparison.OrdinalIgnoreCase) && !bodyText.Contains("视频生成好了", StringComparison.OrdinalIgnoreCase) && !bodyText.Contains("本次使用", StringComparison.OrdinalIgnoreCase))
		{
			return bodyText.Contains("generating your video", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private async Task WaitForPageReadyAsync(CoreWebView2 cwv, int timeoutMs = 10000)
	{
		Stopwatch sw = Stopwatch.StartNew();
		while (sw.ElapsedMilliseconds < timeoutMs)
		{
			string text = DecodeScriptString(await cwv.ExecuteScriptAsync("(function() {\n\t\ttry {\n\t\t\t// 检查页面DOM是否就绪\n\t\t\tif (document.readyState !== 'complete') return 'loading';\n\t\t\t// 检查关键元素是否存在（输入框或主要内容区）\n\t\t\tvar hasInput = document.querySelector('[contenteditable=\"true\"]') !== null \n\t\t\t\t\t\t|| document.querySelector('textarea') !== null\n\t\t\t\t\t\t|| document.querySelector('.editor') !== null;\n\t\t\t// 检查是否有错误页面\n\t\t\tvar isError = document.body.innerText.includes('错误') || document.body.innerText.includes('Error');\n\t\t\treturn hasInput ? 'ready' : (isError ? 'error' : 'waiting');\n\t\t} catch(e) { return 'error'; }\n\t})()"));
			if (text == "ready")
			{
				App.LogMessage("TaskScheduler.PageReady", $"页面就绪 | 耗时={sw.ElapsedMilliseconds}ms");
				return;
			}
			if (text == "error")
			{
				App.LogMessage("TaskScheduler.PageReady", $"页面异常 | 耗时={sw.ElapsedMilliseconds}ms");
				return;
			}
			await Task.Delay(200);
		}
		App.LogMessage("TaskScheduler.PageReady", $"页面等待超时 | 耗时={sw.ElapsedMilliseconds}ms");
	}

	private async Task<bool> WaitForTaskSurfaceReadyAsync(CoreWebView2 cwv, int timeoutMs = 30000)
	{
		Stopwatch sw = Stopwatch.StartNew();
		string lastSignal = "";
		while (sw.ElapsedMilliseconds < timeoutMs)
		{
			string text = DecodeScriptString(await cwv.ExecuteScriptAsync("\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    };\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const inputs = Array.from(document.querySelectorAll('[contenteditable=\"true\"], textarea, input[type=\"text\"]')).filter(el => visible(el) && !automationOverlay(el)).length;\n    const buttons = Array.from(document.querySelectorAll('button,[role=\"button\"]')).filter(el => visible(el) && !automationOverlay(el)).length;\n    const bodyTextLength = (document.body && document.body.innerText ? document.body.innerText.trim().length : 0);\n    const body = document.body && document.body.innerText ? document.body.innerText : '';\n    const isError = /错误|Error|无法访问|region-restricted|受区域限制|无法使用/.test(body);\n    return JSON.stringify({\n        readyState: document.readyState,\n        inputs,\n        buttons,\n        bodyTextLength,\n        isError,\n        url: location.href,\n        title: document.title\n    });\n})()"));
			lastSignal = text;
			try
			{
				using JsonDocument jsonDocument = JsonDocument.Parse(text);
				JsonElement rootElement = jsonDocument.RootElement;
				JsonElement value;
				string readyState = (rootElement.TryGetProperty("readyState", out value) ? (value.GetString() ?? "") : "");
				JsonElement value2;
				int inputCount = (rootElement.TryGetProperty("inputs", out value2) ? value2.GetInt32() : 0);
				JsonElement value3;
				int buttonCount = (rootElement.TryGetProperty("buttons", out value3) ? value3.GetInt32() : 0);
				JsonElement value4;
				int bodyTextLength = (rootElement.TryGetProperty("bodyTextLength", out value4) ? value4.GetInt32() : 0);
				JsonElement value5;
				bool flag = rootElement.TryGetProperty("isError", out value5) && value5.GetBoolean();
				if (IsTaskSurfaceReady(readyState, inputCount, buttonCount, bodyTextLength, flag))
				{
					App.LogMessage("TaskScheduler.PageReady", $"任务页面可操作 | 耗时={sw.ElapsedMilliseconds}ms | {text}");
					return true;
				}
				if (flag)
				{
					App.LogMessage("TaskScheduler.PageReady", $"任务页面异常 | 耗时={sw.ElapsedMilliseconds}ms | {text}");
					return false;
				}
			}
			catch (Exception ex)
			{
				App.LogException("TaskScheduler.PageReady.Parse", ex);
			}
			await Task.Delay(500);
		}
		App.LogMessage("TaskScheduler.PageReady", $"任务页面等待超时 | 耗时={sw.ElapsedMilliseconds}ms | last={lastSignal}");
		return false;
	}

	public static bool IsTaskSurfaceReady(string? readyState, int inputCount, int buttonCount, int bodyTextLength, bool isError)
	{
		if (isError)
		{
			return false;
		}
		if (!string.Equals(readyState, "complete", StringComparison.OrdinalIgnoreCase) && !string.Equals(readyState, "interactive", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (inputCount <= 0 && buttonCount <= 0)
		{
			return bodyTextLength > 20;
		}
		return true;
	}

	private async Task<bool?> WaitForLoginStatusAsync(string accountId)
	{
		bool? lastStatus = null;
		int falseCount = 0;
		for (int attempt = 1; attempt <= 6; attempt++)
		{
			lastStatus = await _window.CheckLoginStatusForAccountAsync(accountId);
			App.LogMessage("TaskScheduler.LoginWait", $"{accountId}: {(lastStatus.HasValue ? lastStatus.Value.ToString() : "unknown")} attempt={attempt}");
			if (lastStatus == true)
			{
				return true;
			}
			if (lastStatus == false)
			{
				falseCount++;
				if (falseCount >= 2)
				{
					return false;
				}
			}
			else
			{
				falseCount = 0;
			}
			await Task.Delay(1500);
		}
		return lastStatus;
	}

	private static Task<string> CheckCurrentPageLoggedInAsync(CoreWebView2 cwv)
	{
		string script = "\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    };\n    const textOf = el => ((el.textContent || el.value || el.getAttribute('aria-label') || el.title || '') + '').replace(/\\s+/g, ' ').trim();\n    const buttons = Array.from(document.querySelectorAll('button,[role=\"button\"],a')).filter(visible);\n    const topLoginButton = buttons.find(el => {\n        const rect = el.getBoundingClientRect();\n        const text = textOf(el);\n        return rect.top < 140 && /^(登录|登陆|Login|Log in|Sign in)$/i.test(text);\n    });\n    const body = document.body && document.body.innerText ? document.body.innerText : '';\n    const isRegionRestricted = /region-restricted|受区域限制|无法使用|无法访问/i.test(location.href + '\\n' + body);\n    const hasGoogleLoginButton = buttons.some(el => /Google\\s*登录|使用\\s*Google\\s*登录|Continue\\s*with\\s*Google/i.test(textOf(el)));\n    const loginModal =\n        (/登录以解锁更多功能|登录即代表你已阅读|请输入手机号|打开 Dola App|Google 登录|使用 Google 登录|Continue with Google/i.test(body) || hasGoogleLoginButton)\n        && buttons.some(el => {\n            const text = textOf(el);\n            const rect = el.getBoundingClientRect();\n            return rect.width >= 24 && rect.height >= 24 && /^(登录|下一步|Google 登录|Continue with Google|确认|我知道了)?$/i.test(text);\n        });\n    const inputCount = Array.from(document.querySelectorAll('[contenteditable=\"true\"], textarea')).filter(visible).length;\n    const loggedOut = isRegionRestricted || !!topLoginButton || !!loginModal;\n    return JSON.stringify({\n        loggedIn: !loggedOut && inputCount > 0,\n        loggedOut,\n        isRegionRestricted,\n        topLoginButton: topLoginButton ? textOf(topLoginButton) : '',\n        hasGoogleLoginButton,\n        loginModal,\n        inputCount,\n        url: location.href\n    });\n})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> StartFreshConversationAsync(CoreWebView2 cwv)
	{
		string script = "\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    };\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const norm = text => (text || '').replace(/\\s+/g, '').trim().toLowerCase();\n    const wanted = new Set(['新对话', '新聊天', 'newchat', 'newconversation', 'new']);\n    const nodes = Array.from(document.querySelectorAll('button,[role=\"button\"],a,div,span'))\n        .filter(visible)\n        .filter(el => !automationOverlay(el))\n        .map(el => {\n            const text = norm(el.textContent || el.getAttribute('aria-label') || el.title || '');\n            const rect = el.getBoundingClientRect();\n            return { el, text, rect };\n        })\n        .filter(x => wanted.has(x.text) || x.text === '新对话' || x.text === 'new chat')\n        .sort((a, b) => {\n            const ai = a.el.tagName === 'BUTTON' || a.el.getAttribute('role') === 'button' || a.el.tagName === 'A' ? 0 : 1;\n            const bi = b.el.tagName === 'BUTTON' || b.el.getAttribute('role') === 'button' || b.el.tagName === 'A' ? 0 : 1;\n            if (ai !== bi) return ai - bi;\n            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);\n        });\n    const node = nodes[0];\n    if (!node) return JSON.stringify({ clicked:false, reason:'no-new-chat-button' });\n    node.el.click();\n    return JSON.stringify({\n        clicked:true,\n        text:(node.el.textContent || node.el.getAttribute('aria-label') || node.el.title || '').trim().slice(0, 50),\n        tag:node.el.tagName,\n        rect:[Math.round(node.rect.left), Math.round(node.rect.top), Math.round(node.rect.width), Math.round(node.rect.height)]\n    });\n})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private async Task<bool> UploadReferenceImagesAsync(CoreWebView2 cwv, VideoTask task, CancellationToken cancellationToken)
	{
		if (task.ReferenceImagePaths.Count == 0)
		{
			App.LogMessage("TaskScheduler.Upload", task.Id + " no reference images");
			return true;
		}
		List<string> list = task.ReferenceImagePaths.Where((string path) => !File.Exists(path)).ToList();
		if (list.Count > 0)
		{
			task.LastError = "参考图不存在：" + string.Join("；", list);
			return false;
		}
		string[] files = task.ReferenceImagePaths.Select(Path.GetFullPath).ToArray();
		try
		{
			if (await DolaConsentHelper.TryDismissConsentAsync(cwv))
			{
				await Task.Delay(250, cancellationToken);
			}
			string videoMode = await ClickVideoGenerationModeAsync(cwv);
			App.LogMessage("TaskScheduler.Upload", task.Id + " videoMode=" + videoMode);
			string referenceReady = await WaitForVisibleReferenceButtonAsync(cwv, TimeSpan.FromSeconds(12), cancellationToken);
			if (!referenceReady.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase))
			{
				task.FailurePhase = "pre_submit_failure";
				task.LastError = "ERROR:pre_submit_failure:reference_button_timeout:" + JsonSafeErrorText(referenceReady, 600);
				App.LogMessage("TaskScheduler.Upload", task.Id + " failed | reference button not ready");
				return false;
			}
			string referenceClick = await ClickVisibleReferenceButtonAsync(cwv);
			App.LogMessage("TaskScheduler.Upload", task.Id + " referenceClick=" + referenceClick);
			int nodeId = 0;
			DateTime inputDeadline = DateTime.UtcNow.AddSeconds(10);
			while (DateTime.UtcNow < inputDeadline && nodeId == 0)
			{
				cancellationToken.ThrowIfCancellationRequested();
				nodeId = await QueryFileInputNodeIdAsync(cwv);
				if (nodeId == 0)
				{
					await Task.Delay(250, cancellationToken);
				}
			}
			if (nodeId == 0)
			{
				task.FailurePhase = "pre_submit_failure";
				task.LastError = $"ERROR:pre_submit_failure:reference_file_input_timeout:无法上传 {files.Length} 张图片";
				App.LogMessage("TaskScheduler.Upload", task.Id + " failed | reference file input not found");
				return false;
			}
			string parametersAsJson = JsonSerializer.Serialize(new { nodeId, files });
			await cwv.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", parametersAsJson);
			DateTime verificationDeadline = DateTime.UtcNow.AddSeconds(Math.Max(120, 45 + files.Length * 15));
			(int FilesLength, int PreviewCount, int PendingUploadCount, string Raw) verification = (0, 0, -1, "");
			while (DateTime.UtcNow < verificationDeadline)
			{
				cancellationToken.ThrowIfCancellationRequested();
				verification = await QueryReferenceUploadVerificationAsync(cwv);
				bool inputFilesConfirmed = verification.FilesLength == files.Length;
				bool previewsConfirmed = verification.PreviewCount >= files.Length;
				if ((inputFilesConfirmed || previewsConfirmed)
					&& verification.PendingUploadCount == 0)
				{
					App.LogMessage("TaskScheduler.Upload", $"{task.Id} verified {files.Length} reference images | nodeId={nodeId} | filesLength={verification.FilesLength} | previews={verification.PreviewCount} | pendingUploads={verification.PendingUploadCount}");
					return true;
				}
				await Task.Delay(400, cancellationToken);
			}
			task.FailurePhase = "pre_submit_failure";
			task.LastError = $"ERROR:pre_submit_failure:reference_upload_verification_failed:expected={files.Length};filesLength={verification.FilesLength};previews={verification.PreviewCount};pendingUploads={verification.PendingUploadCount}";
			App.LogMessage("TaskScheduler.Upload", task.Id + " failed | " + task.LastError + " | state=" + JsonSafeErrorText(verification.Raw, 600));
			return false;
		}
		catch (Exception ex)
		{
			task.FailurePhase = "pre_submit_failure";
			task.LastError = "ERROR:pre_submit_failure:reference_upload_exception:" + ex.Message;
			App.LogException("TaskScheduler.Upload", ex);
			return false;
		}
	}

	private static async Task<string> WaitForVisibleReferenceButtonAsync(CoreWebView2 cwv, TimeSpan timeout, CancellationToken cancellationToken)
	{
		DateTime deadline = DateTime.UtcNow.Add(timeout);
		string previous = "";
		int stableMatches = 0;
		string last = "";
		while (DateTime.UtcNow < deadline)
		{
			cancellationToken.ThrowIfCancellationRequested();
			last = await InspectVisibleReferenceButtonAsync(cwv);
			if (last.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase)
				&& string.Equals(last, previous, StringComparison.Ordinal))
			{
				stableMatches++;
				if (stableMatches >= 1)
				{
					return last;
				}
			}
			else
			{
				stableMatches = 0;
			}
			previous = last;
			await Task.Delay(250, cancellationToken);
		}
		return last;
	}

	private static Task<string> InspectVisibleReferenceButtonAsync(CoreWebView2 cwv)
	{
		const string script = """
(() => {
  const norm = value => String(value || '').replace(/\s+/g, '').toLowerCase();
  const visible = element => {
    if (!element) return false;
    const rect = element.getBoundingClientRect();
    const style = getComputedStyle(element);
    return rect.width > 0 && rect.height > 0
      && rect.right > 0 && rect.bottom > 0
      && rect.left >= 0 && rect.top >= 0
      && rect.left < innerWidth && rect.top < innerHeight
      && style.display !== 'none' && style.visibility !== 'hidden'
      && style.pointerEvents !== 'none' && Number(style.opacity || 1) > 0;
  };
  const isReference = value => /^(\u53c2\u8003\u56fe|\u53c2\u8003\u56fe\u7247|referenceimages?)$/i.test(norm(value));
  const controls = Array.from(document.querySelectorAll('button,[role="button"],label'))
    .filter(visible)
    .filter(element => !element.closest('#dola-media-panel,.watermark-toggle'))
    .filter(element => isReference(element.textContent || element.getAttribute('aria-label') || element.title || ''))
    .map(element => {
      const rect = element.getBoundingClientRect();
      const container = element.parentElement;
      const input = container && container.querySelector('input[type="file"]');
      const busy = element.disabled
        || element.getAttribute('aria-disabled') === 'true'
        || element.getAttribute('aria-busy') === 'true'
        || !!element.closest('[aria-busy="true"],[data-loading="true"]');
      return { element, rect, input, busy };
    })
    .filter(item => !item.busy)
    .sort((a, b) => (b.rect.top - a.rect.top) || (a.rect.left - b.rect.left));
  const selected = controls[0];
  if (!selected) return JSON.stringify({ ok:false, reason:'visible_reference_button_not_found', url:location.origin + location.pathname });
  return JSON.stringify({
    ok:true,
    count:controls.length,
    rect:[selected.rect.left, selected.rect.top, selected.rect.width, selected.rect.height].map(Math.round),
    inputMounted:!!selected.input,
    url:location.origin + location.pathname
  });
})()
""";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickVisibleReferenceButtonAsync(CoreWebView2 cwv)
	{
		const string script = """
(() => {
  const norm = value => String(value || '').replace(/\s+/g, '').toLowerCase();
  const visible = element => {
    if (!element) return false;
    const rect = element.getBoundingClientRect();
    const style = getComputedStyle(element);
    return rect.width > 0 && rect.height > 0
      && rect.right > 0 && rect.bottom > 0
      && rect.left >= 0 && rect.top >= 0
      && rect.left < innerWidth && rect.top < innerHeight
      && style.display !== 'none' && style.visibility !== 'hidden'
      && style.pointerEvents !== 'none' && Number(style.opacity || 1) > 0;
  };
  const isReference = value => /^(\u53c2\u8003\u56fe|\u53c2\u8003\u56fe\u7247|referenceimages?)$/i.test(norm(value));
  const candidates = Array.from(document.querySelectorAll('button,[role="button"],label'))
    .filter(visible)
    .filter(element => !element.closest('#dola-media-panel,.watermark-toggle'))
    .filter(element => isReference(element.textContent || element.getAttribute('aria-label') || element.title || ''))
    .map(element => ({ element, rect:element.getBoundingClientRect() }))
    .sort((a, b) => (b.rect.top - a.rect.top) || (a.rect.left - b.rect.left));
  const selected = candidates[0];
  if (!selected) return JSON.stringify({ clicked:false, reason:'visible_reference_button_not_found' });
  selected.element.click();
  return JSON.stringify({
    clicked:true,
    rect:[selected.rect.left, selected.rect.top, selected.rect.width, selected.rect.height].map(Math.round)
  });
})()
""";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static async Task<(int FilesLength, int PreviewCount, int PendingUploadCount, string Raw)> QueryReferenceUploadVerificationAsync(CoreWebView2 cwv)
	{
		const string script = """
(() => {
  const norm = value => String(value || '').replace(/\s+/g, '').toLowerCase();
  const visible = element => {
    if (!element) return false;
    const rect = element.getBoundingClientRect();
    const style = getComputedStyle(element);
    return rect.width >= 1 && rect.height >= 1
      && rect.right > 0 && rect.bottom > 0
      && rect.left < innerWidth && rect.top < innerHeight
      && style.display !== 'none' && style.visibility !== 'hidden';
  };
  const isReference = value => /^(\u53c2\u8003\u56fe|\u53c2\u8003\u56fe\u7247|referenceimages?)$/i.test(norm(value));
  const button = Array.from(document.querySelectorAll('button,[role="button"],label'))
    .filter(visible)
    .filter(element => isReference(element.textContent || element.getAttribute('aria-label') || element.title || ''))
    .sort((a, b) => b.getBoundingClientRect().top - a.getBoundingClientRect().top)[0];
  const input = button && button.parentElement
    ? button.parentElement.querySelector('input[type="file"]')
    : null;
  const buttonRect = button ? button.getBoundingClientRect() : null;
  const nearReferenceButton = rect => !buttonRect
    || (rect.top >= buttonRect.top - 360 && rect.bottom <= buttonRect.bottom + 280);
  const mediaSrc = element => {
    const style = getComputedStyle(element);
    return [
      element.currentSrc,
      element.src,
      element.getAttribute('src'),
      element.getAttribute('data-src'),
      style.backgroundImage
    ].filter(Boolean).join('\n');
  };
  const looksLikeUploadedReference = element => {
    const src = mediaSrc(element);
    if (/blob:|data:image|\.png|\.jpe?g|\.webp|image\//i.test(src)) return true;
    const label = String(element.getAttribute('alt') || element.getAttribute('aria-label') || element.title || '');
    return /\u53c2\u8003\u56fe|\u56fe\u7247|image|reference|upload|attachment/i.test(label);
  };
  const previewRects = Array.from(document.querySelectorAll('img,[style*="background-image"]'))
    .filter(visible)
    .filter(looksLikeUploadedReference)
    .map(element => element.getBoundingClientRect())
    .filter(rect => rect.width >= 18 && rect.height >= 18 && rect.width <= 360 && rect.height <= 360)
    .filter(nearReferenceButton)
    .map(rect => [Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)])
    .filter((rect, index, all) => all.findIndex(other => other.join(',') === rect.join(',')) === index);
  const pendingUploadCount = Array.from(document.querySelectorAll('[role="progressbar"],[aria-label*="upload progress" i]'))
    .filter(visible)
    .filter(element => {
      const rect = element.getBoundingClientRect();
      return nearReferenceButton(rect);
    })
    .filter(element => {
      const ariaValue = Number(element.getAttribute('aria-valuenow'));
      if (Number.isFinite(ariaValue)) return ariaValue < 100;
      const match = String(element.textContent || element.getAttribute('aria-label') || '').match(/(\d+(?:\.\d+)?)\s*%/);
      return !match || Number(match[1]) < 100;
    }).length;
  return JSON.stringify({
    filesLength:input && input.files ? input.files.length : -1,
    previewCount:previewRects.length,
    pendingUploadCount,
    previewRects,
    referenceButtonFound:!!button,
    inputFound:!!input
  });
})()
""";
		string raw = await ExecuteJsonStringAsync(cwv, script);
		try
		{
			using JsonDocument document = JsonDocument.Parse(raw);
			JsonElement root = document.RootElement;
			int filesLength = root.TryGetProperty("filesLength", out var files) && files.TryGetInt32(out var fileCount) ? fileCount : -1;
			int previewCount = root.TryGetProperty("previewCount", out var previews) && previews.TryGetInt32(out var count) ? count : -1;
			int pendingUploadCount = root.TryGetProperty("pendingUploadCount", out var pending) && pending.TryGetInt32(out var pendingCount) ? pendingCount : -1;
			return (filesLength, previewCount, pendingUploadCount, raw);
		}
		catch
		{
			return (-1, -1, -1, raw);
		}
	}

	private async Task<string> ConfigureGenerationOptionsAsync(CoreWebView2 cwv, VideoTask task)
	{
		List<string> trace = new List<string>();
		try
		{
			List<string> list = trace;
			list.Add("viewportPrep=" + await PrepareDolaResponsiveViewportAsync(cwv));
			await Task.Delay(300);
			list.Add("cookie=" + await ClickControlByTextAsync(cwv, "我知道了", "知道了", "同意", "确认"));
			list = trace;
			list.Add("video=" + await ClickVideoGenerationModeAsync(cwv));
			await Task.Delay(900);
			string[] modelTexts = ((!task.Platform.Equals("Doubao", StringComparison.OrdinalIgnoreCase)) ? new string[5] { "Seedance2.0Fast", "Seedance 2.0 Fast", "模型 2.0 Fast", "2.0Fast", "2.0 Fast" } : new string[10] { "Seedance2.0Fast", "Seedance 2.0 Fast", "模型 2.0 Fast", "2.0Fast", "2.0 Fast", "Seedance2.0Mini", "Seedance 2.0 Mini", "模型 2.0 Mini", "2.0Mini", "2.0 Mini" });
			string text = await ClickControlByTextAsync(cwv, modelTexts);
			int attempt = 1;
			while (!Clicked(text) && attempt <= 3)
			{
				list = trace;
				string text2 = $"videoRetry{attempt}=";
				list.Add(text2 + await ClickVideoGenerationModeAsync(cwv));
				await Task.Delay(1200);
				text = await ClickControlByTextAsync(cwv, modelTexts);
				attempt++;
			}
			trace.Add("model=" + text);
			bool flag = Clicked(text);
			if (!flag && AcceptsDefaultDolaSeedanceModel(task.Platform, flag))
			{
				trace.Add("WARN:DOLA模型控件不可见，使用默认Seedance2.0Fast");
				flag = true;
			}
			if (!flag)
			{
				trace.Add(task.Platform.Equals("Doubao", StringComparison.OrdinalIgnoreCase) ? "ERROR:未选中Seedance/Doubao视频模型" : "ERROR:未选中Seedance模型");
			}
			list = trace;
			list.Add("prepareDuration=" + await PrepareGenerationToolbarForOptionAsync(cwv, scrollRight: false));
			await Task.Delay(250);
			string wantedDuration = (string.IsNullOrWhiteSpace(task.Duration) ? "10" : task.Duration.Trim());
			string text3 = await SelectDurationOptionAsync(cwv, wantedDuration);
			trace.Add("duration=" + text3);
			if (!DurationSelected(text3, wantedDuration))
			{
				list = trace;
				list.Add("videoRetryForDuration=" + await ClickVideoGenerationModeAsync(cwv));
				await Task.Delay(1200);
				text3 = await SelectDurationOptionAsync(cwv, wantedDuration);
				trace.Add("durationRetry=" + text3);
			}
			if (!DurationSelected(text3, wantedDuration))
			{
				trace.Add("ERROR:时长控件未读回 " + wantedDuration + "s，已阻止错误规格提交");
			}
			list = trace;
			list.Add("prepareRatio=" + await PrepareGenerationToolbarForOptionAsync(cwv, scrollRight: true));
			string wantedRatio = (string.IsNullOrWhiteSpace(task.Ratio) ? "16:9" : task.Ratio.Trim());
			string text4 = await SelectRatioOptionNearComposerAsync(cwv, wantedRatio);
			trace.Add("ratio=" + text4);
			if (!GenerationOptionSelectionPolicy.IsRatioConfirmed(text4, wantedRatio))
			{
				list = trace;
				list.Add("videoRetryForRatio=" + await ClickVideoGenerationModeAsync(cwv));
				await Task.Delay(1200);
				list = trace;
				list.Add("prepareRatioRetry=" + await PrepareGenerationToolbarForOptionAsync(cwv, scrollRight: true));
				text4 = await SelectRatioOptionNearComposerAsync(cwv, wantedRatio);
				trace.Add("ratioRetry=" + text4);
			}
			if (GenerationOptionSelectionPolicy.IsRatioConfirmed(text4, wantedRatio))
			{
				// [P1-1] 把 ratio 控件读回证明落库,后续 SubmitTask 响应可被工厂立刻读到真实 proof
				RecordRatioReadback(task.AssignedAccountId ?? "", task.AttemptIdentity, wantedRatio, "page_ratio_control_readback_confirmed");
			}
			else if (HasFreshRatioReadbackForAttempt(task, wantedRatio, TimeSpan.FromMinutes(5.0)))
			{
				trace.Add("ratioReadbackProof=fresh_same_attempt_preflight_ratio_readback");
			}
			else
			{
				trace.Add("ERROR:比例控件未读回 " + wantedRatio + "，已阻止错误规格提交");
			}
			list = trace;
			list.Add("snapshot=" + await ControlSnapshotAsync(cwv));
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.Config", ex);
			trace.Add("ERROR:" + ex.Message);
		}
		return string.Join(" | ", trace);
	}

	private static Task<string> PrepareDolaResponsiveViewportAsync(CoreWebView2 cwv)
	{
		string script = """
(function() {
    try {
        document.documentElement.style.zoom = '0.65';
        document.body.style.zoom = '0.65';
        window.dispatchEvent(new Event('resize'));
    } catch (_) {}
    return JSON.stringify({
        prepared:true,
        viewport:[window.innerWidth, window.innerHeight],
        htmlZoom:document.documentElement.style.zoom || '',
        bodyZoom:document.body ? (document.body.style.zoom || '') : ''
    });
})()
""";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private bool HasFreshRatioReadbackForAttempt(VideoTask task, string wantedRatio, TimeSpan maxAge)
	{
		if (task == null || string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			return false;
		}
		if (!TryGetLatestRatioReadback(task.AssignedAccountId, out RatioReadbackRecord record))
		{
			return false;
		}
		if (!string.Equals(record.TaskAttemptIdentity, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (!GenerationOptionSelectionPolicy.IsRatioConfirmed(record.Readback, wantedRatio))
		{
			return false;
		}
		return DateTime.Now - record.RecordedAt <= maxAge;
	}

	private static Task<string> PrepareGenerationToolbarForOptionAsync(CoreWebView2 cwv, bool scrollRight)
	{
		string text = (scrollRight ? "true" : "false");
		string script = "\n(function() {\n    const scrollRight = " + text + ";\n    try {\n        for (const type of ['keydown','keyup']) {\n            document.dispatchEvent(new KeyboardEvent(type, { key:'Escape', code:'Escape', bubbles:true, cancelable:true }));\n        }\n    } catch (_) {}\n    try { window.scrollTo({ top: document.body ? document.body.scrollHeight : 0, behavior:'instant' }); } catch (_) {}\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0\n            && rect.bottom > 0 && rect.top < window.innerHeight\n            && style.visibility !== 'hidden' && style.display !== 'none';\n    };\n    const textOf = el => (el.textContent || el.getAttribute('aria-label') || el.title || '').replace(/\\s+/g, '').trim();\n    const optionLike = el => {\n        const text = textOf(el);\n        return /Seedance|2\\.0Fast|2\\.0Mini|^[0-9]+s$|^(1:1|3:4|4:3|9:16|16:9|21:9)$|More|more|Video|video/.test(text)\n            || /模型|视频生成|参考图|更多|比例/.test(text);\n    };\n    const controls = Array.from(document.querySelectorAll('button,[role=\"button\"],[aria-haspopup],[tabindex],div,span'))\n        .filter(visible)\n        .filter(optionLike)\n        .map(el => el.closest('button,[role=\"button\"],[aria-haspopup],[tabindex]') || el)\n        .filter((el, index, arr) => arr.indexOf(el) === index);\n    const scrollers = [];\n    for (const el of controls) {\n        for (let n = el; n && n !== document.body; n = n.parentElement) {\n            try {\n                const style = window.getComputedStyle(n);\n                if ((n.scrollWidth > n.clientWidth + 8 || /(auto|scroll)/i.test(style.overflowX || ''))\n                    && scrollers.indexOf(n) < 0) scrollers.push(n);\n            } catch (_) {}\n        }\n    }\n    for (const scroller of scrollers.slice(0, 8)) {\n        try {\n            scroller.scrollLeft = scrollRight ? scroller.scrollWidth : 0;\n            scroller.dispatchEvent(new WheelEvent('wheel', { bubbles:true, cancelable:true, deltaX: scrollRight ? 420 : -420, deltaY:0 }));\n        } catch (_) {}\n    }\n    return JSON.stringify({\n        prepared:true,\n        scrollRight,\n        controls:controls.length,\n        scrollers:scrollers.length,\n        viewport:[window.innerWidth, window.innerHeight]\n    });\n})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static bool Clicked(string result)
	{
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(result);
			JsonElement value;
			return jsonDocument.RootElement.TryGetProperty("clicked", out value) && value.GetBoolean();
		}
		catch
		{
			return false;
		}
	}

	private static bool DurationSelected(string result, string wantedDuration)
	{
		return GenerationOptionSelectionPolicy.IsDurationConfirmed(result, wantedDuration);
	}

	private static bool RatioSelected(string result, string wantedRatio)
	{
		return GenerationOptionSelectionPolicy.IsRatioConfirmed(result, wantedRatio);
	}

	public static bool AcceptsDefaultDolaSeedanceModel(string? platform, bool modelClicked)
	{
		if (!modelClicked)
		{
			return string.Equals(platform, "Dola", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static async Task<string> ClickVideoGenerationModeAsync(CoreWebView2 cwv)
	{
		string result = await ClickControlByTextAsync(cwv, "\u89c6\u9891\u751f\u6210");
		if (Clicked(result))
		{
			return result;
		}
		if (!Clicked(await ClickControlByTextAsync(cwv, "\u66f4\u591a")))
		{
			return result;
		}
		await Task.Delay(500);
		string text = await ClickControlByTextAsync(cwv, "\u89c6\u9891\u751f\u6210");
		return Clicked(text) ? text : result;
	}

	private static Task<string> ClickControlByTextAsync(CoreWebView2 cwv, params string[] texts)
	{
		string text = JsonSerializer.Serialize(texts);
		string script = "\n(function() {\n    const texts = " + text + ";\n    const norm = text => (text || '').replace(/\\s+/g, '').toLowerCase();\n    const wanted = texts.map(norm).filter(Boolean);\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0\n\t\t\t&& rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight\n\t\t\t&& style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';\n    };\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const clickLikeMouse = el => {\n        const clickable = el.closest('button,[role=\"button\"],[role=\"menuitem\"],[role=\"option\"],li') || el;\n        const rect = clickable.getBoundingClientRect();\n        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));\n        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));\n        const hit = document.elementFromPoint(x, y);\n        const target = hit && clickable.contains(hit) ? hit : clickable;\n        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click']) {\n            target.dispatchEvent(new MouseEvent(type, { bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }));\n        }\n        return { node:clickable, target, x, y, rect:clickable.getBoundingClientRect() };\n    };\n    const interactiveSelector = 'button,[role=\"button\"],[role=\"menuitem\"],[role=\"option\"],li,[aria-haspopup],[tabindex]';\n    const candidates = Array.from(document.querySelectorAll(interactiveSelector + ',div,span'))\n        .filter(visible)\n        .filter(el => !automationOverlay(el))\n        .map(el => {\n            const text = norm(el.textContent || el.getAttribute('aria-label') || el.title || '');\n\t\t\tconst clickable = el.matches(interactiveSelector)\n\t\t\t\t? el\n\t\t\t\t: el.closest(interactiveSelector) || (window.getComputedStyle(el).cursor === 'pointer' ? el : null);\n            return {\n\t\t\t\tel:clickable,\n                text,\n                exact:wanted.some(w => text === w)\n            };\n        })\n\t\t.filter(x => x.el && visible(x.el))\n        .filter(x => x.text && wanted.some(w => x.text === w || (x.text.length <= Math.max(w.length + 12, 20) && x.text.includes(w))));\n    const node = candidates.sort((a,b) => {\n        if (a.exact !== b.exact) return a.exact ? -1 : 1;\n        a = a.el;\n        b = b.el;\n        const ar = a.getBoundingClientRect();\n        const br = b.getBoundingClientRect();\n        const ai = a.tagName === 'BUTTON' || a.getAttribute('role') === 'button' ? 0 : 1;\n        const bi = b.tagName === 'BUTTON' || b.getAttribute('role') === 'button' ? 0 : 1;\n        if (ai !== bi) return ai - bi;\n        const ab = ar.top > window.innerHeight * 0.55 ? 0 : 1;\n        const bb = br.top > window.innerHeight * 0.55 ? 0 : 1;\n        if (ab !== bb) return ab - bb;\n        return (br.width * br.height) - (ar.width * ar.height);\n    })[0]?.el;\n    if (!node) return JSON.stringify({ clicked:false, texts });\n    const clicked = clickLikeMouse(node);\n    const rect = clicked.rect;\n    return JSON.stringify({\n        clicked:true,\n        text:(clicked.node.textContent || clicked.node.getAttribute('aria-label') || clicked.node.title || '').trim().slice(0, 50),\n        tag:clicked.node.tagName,\n        targetTag:clicked.target.tagName,\n        cls:(clicked.node.className || '').toString().slice(0, 80),\n        rect:[Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)],\n        xy:[clicked.x, clicked.y]\n    });\n})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static async Task<string> SelectGenerationOptionFromComposerToolbarAsync(CoreWebView2 cwv, string kind, string wantedValue)
	{
		var normalizedKind = string.Equals(kind, "ratio", StringComparison.OrdinalIgnoreCase) ? "ratio" : "duration";
		var wanted = normalizedKind == "duration" ? wantedValue.Trim() + "s" : wantedValue.Trim();
		string kindJson = JsonSerializer.Serialize(normalizedKind);
		string wantedJson = JsonSerializer.Serialize(wanted);
		string script = """
(function() {
    const kind = __KIND__;
    const wanted = __WANTED__;
    const knownRatios = ['1:1','3:4','4:3','9:16','16:9','21:9'];
    const interactiveSelector = 'button,[role="button"],[role="option"],[role="menuitem"],li,[aria-haspopup],[tabindex]';
    const norm = text => (text || '').replace(/\s+/g, '').replace(/：/g, ':').toLowerCase();
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.bottom > 0 && rect.top < window.innerHeight
            && rect.right > 0 && rect.left < window.innerWidth
            && style.visibility !== 'hidden' && style.display !== 'none'
            && style.pointerEvents !== 'none';
    };
    const renderedNearComposer = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.bottom > 0 && rect.top < window.innerHeight
            && style.visibility !== 'hidden' && style.display !== 'none'
            && style.pointerEvents !== 'none';
    };
    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));
    const textOf = el => [
        el.textContent || '',
        el.getAttribute('aria-label') || '',
        el.title || '',
        el.getAttribute('data-testid') || '',
        el.getAttribute('aria-checked') || '',
        el.getAttribute('aria-pressed') || '',
        el.getAttribute('aria-selected') || ''
    ].join(' ').trim();
    const composerRect = () => Array.from(document.querySelectorAll('[contenteditable="true"],textarea,input[type="text"]'))
        .filter(visible)
        .map(el => el.getBoundingClientRect())
        .sort((a,b) => b.top - a.top)[0] || null;
    const input = composerRect();
    const toolbarFloor = input ? Math.max(0, input.top - 170) : window.innerHeight * 0.30;
    const toolbarCeil = input ? Math.min(window.innerHeight + 24, input.bottom + 130) : window.innerHeight + 24;
    const inToolbarBand = rect => rect.top >= toolbarFloor && rect.bottom <= toolbarCeil;
    const ratioOf = text => {
        const compact = norm(text);
        return knownRatios.find(value =>
            compact === value ||
            compact === '\u6bd4\u4f8b' + value ||
            compact.endsWith('\u6bd4\u4f8b' + value)) || '';
    };
    const optionValueOf = text => {
        const compact = norm(text);
        if (kind === 'duration') return /^[0-9]+\s*s$/i.test(compact) ? compact.replace(/\s+/g, '') : '';
        return ratioOf(text);
    };
    const clickableOf = el => el.matches(interactiveSelector)
        ? el
        : el.closest(interactiveSelector) || (window.getComputedStyle(el).cursor === 'pointer' ? el : null);
    const controls = () => Array.from(document.querySelectorAll(interactiveSelector + ',button,div,span'))
        .filter(visible)
        .filter(el => !automationOverlay(el))
        .map(el => {
            const clickable = clickableOf(el);
            const rect = (clickable || el).getBoundingClientRect();
            const text = textOf(el);
            const control = clickable || el;
            const stateText = [
                control.getAttribute('aria-selected') || '',
                control.getAttribute('aria-checked') || '',
                control.getAttribute('aria-pressed') || '',
                (control.className || '').toString()
            ].join(' ');
            const chosen = /(^|\s)(true|selected|active|checked)(\s|$)/i.test(stateText);
            return { el:control, rect, text, value:optionValueOf(text), chosen };
        })
        .filter(x => visible(x.el));
    const toolbarControls = () => controls().filter(x => inToolbarBand(x.rect));
    const findValue = () => toolbarControls()
        .filter(x => x.value)
        .sort((a,b) => {
            const exact = (b.value === wanted ? 1 : 0) - (a.value === wanted ? 1 : 0);
            if (exact) return exact;
            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);
        })[0] || null;
    const findConfirmedValue = () => toolbarControls()
        .filter(x => x.value && x.chosen)
        .sort((a,b) => {
            const exact = (b.value === wanted ? 1 : 0) - (a.value === wanted ? 1 : 0);
            if (exact) return exact;
            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);
        })[0] || null;
    const actionbarControlByKey = controlKey => Array.from(document.querySelectorAll('[data-input-engine-actionbar-control-key="' + controlKey + '"]'))
        .filter(renderedNearComposer)
        .map(el => {
            const rect = el.getBoundingClientRect();
            const text = textOf(el);
            return { el, rect, text, value:optionValueOf(text) };
        })
        .sort((a,b) => {
            const exact = (b.value === wanted ? 1 : 0) - (a.value === wanted ? 1 : 0);
            if (exact) return exact;
            return Math.abs(a.rect.top - toolbarFloor) - Math.abs(b.rect.top - toolbarFloor);
        })[0] || null;
    const clickLikeMouse = el => {
        const clickable = clickableOf(el) || el;
        clickable.scrollIntoView({ block:'nearest', inline:'center' });
        const rect = clickable.getBoundingClientRect();
        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));
        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));
        const hit = document.elementFromPoint(x, y);
        const target = hit && clickable.contains(hit) ? hit : clickable;
        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click'])
            target.dispatchEvent(new MouseEvent(type, { bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }));
        return { node:clickable, target, x, y, rect:clickable.getBoundingClientRect() };
    };
    const scrollableCandidates = () => {
        const anchors = toolbarControls().filter(x => {
            const compact = norm(x.text);
            return x.value || compact.includes('\u89c6\u9891\u751f\u6210') || compact.includes('\u53c2\u8003\u56fe') ||
                compact.includes('\u6a21\u578b') || compact.includes('\u6bd4\u4f8b') || compact.includes('\u66f4\u591a') ||
                compact.includes('seedance') || compact.includes('more') || compact.includes('settings');
        });
        const found = [];
        const add = el => {
            if (!el || found.includes(el)) return;
            try {
                const rect = el.getBoundingClientRect();
                const style = window.getComputedStyle(el);
                if (rect.width > 20 && rect.height > 8 && inToolbarBand(rect) &&
                    (el.scrollWidth > el.clientWidth + 8 || /(auto|scroll)/i.test(style.overflowX || '')))
                    found.push(el);
            } catch (_) {}
        };
        for (const item of anchors) {
            for (let n = item.el; n && n !== document.body; n = n.parentElement) add(n);
        }
        for (const el of Array.from(document.querySelectorAll('div,section,main,footer'))) add(el);
        return found.slice(0, 8);
    };
    const visibleButtons = () => toolbarControls()
        .map(x => ({ text:x.text, rect:[Math.round(x.rect.left), Math.round(x.rect.top), Math.round(x.rect.width), Math.round(x.rect.height)] }))
        .filter(x => x.text)
        .slice(0, 50);
    const toolbarTexts = () => toolbarControls().map(x => x.text).filter(Boolean).slice(0, 40);

    let value = findConfirmedValue();
    if (value && value.value === wanted)
        return JSON.stringify({ clicked:true, selected:wanted, already:true, composerToolbar:true, control:value.text, url:location.href, viewport:[window.innerWidth,window.innerHeight] });
    if (kind === 'ratio') {
        const selectedFromActionbarControl = actionbarControlByKey('video-ratio');
        if (selectedFromActionbarControl && selectedFromActionbarControl.value === wanted)
            return JSON.stringify({ clicked:true, selected:wanted, already:true, composerToolbar:true, actionbarControl:true, controlKey:'video-ratio', control:selectedFromActionbarControl.text, url:location.href, viewport:[window.innerWidth,window.innerHeight] });
    }

    const scrollers = scrollableCandidates();
    const scrollTrace = [];
    for (const scroller of scrollers) {
        const max = Math.max(0, scroller.scrollWidth - scroller.clientWidth);
        for (const pos of [0, Math.round(max / 2), max]) {
            try {
                scroller.scrollLeft = pos;
                scroller.dispatchEvent(new WheelEvent('wheel', { bubbles:true, cancelable:true, deltaX:pos > 0 ? 520 : -520, deltaY:0 }));
            } catch (_) {}
            scrollTrace.push({
                tag:scroller.tagName,
                pos,
                max,
                rect:(() => { const r = scroller.getBoundingClientRect(); return [Math.round(r.left),Math.round(r.top),Math.round(r.width),Math.round(r.height)]; })()
            });
            value = findConfirmedValue();
            if (value && value.value === wanted)
                return JSON.stringify({ clicked:true, selected:wanted, already:true, composerToolbar:true, scrolled:true, control:value.text, scrollTrace, url:location.href, viewport:[window.innerWidth,window.innerHeight] });
        }
    }

    value = findValue();
    if (!value) {
        if (kind === 'ratio') {
            const ratioControl = actionbarControlByKey('video-ratio');
            if (ratioControl) {
                const opened = clickLikeMouse(ratioControl.el);
                return JSON.stringify({
                    clicked:true,
                    wanted,
                    opened:true,
                    openedRatioControl:true,
                    actionbarControl:true,
                    controlKey:'video-ratio',
                    opener:textOf(opened.node),
                    current:ratioControl.value || '',
                    composerToolbar:true,
                    xy:[opened.x,opened.y],
                    rect:[Math.round(opened.rect.left),Math.round(opened.rect.top),Math.round(opened.rect.width),Math.round(opened.rect.height)],
                    url:location.href,
                    viewport:[window.innerWidth,window.innerHeight],
                    toolbarTexts:toolbarTexts(),
                    visibleButtons:visibleButtons(),
                    scrollers:scrollTrace
                });
            }
        }
        const opener = toolbarControls()
            .filter(x => {
                const compact = norm(x.text);
                return compact === '\u66f4\u591a' || compact === 'more' ||
                    compact === '\u8bbe\u7f6e' || compact === 'settings' ||
                    compact === '\u9009\u9879' || compact === 'options' ||
                    compact === '\u6bd4\u4f8b' || compact === '\u65f6\u957f' ||
                    compact.includes('\u66f4\u591a') || compact.includes('more') ||
                    compact.includes('settings') || compact.includes('options');
            })
            .sort((a,b) => (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height))[0] || null;
        if (opener) {
            const opened = clickLikeMouse(opener.el);
            return JSON.stringify({
                clicked:true,
                wanted,
                opened:true,
                openedOverflow:true,
                opener:textOf(opened.node),
                composerToolbar:true,
                xy:[opened.x,opened.y],
                rect:[Math.round(opened.rect.left),Math.round(opened.rect.top),Math.round(opened.rect.width),Math.round(opened.rect.height)],
                url:location.href,
                viewport:[window.innerWidth,window.innerHeight],
                toolbarTexts:toolbarTexts(),
                visibleButtons:visibleButtons(),
                scrollers:scrollTrace
            });
        }
        return JSON.stringify({
            clicked:false,
            reason:kind + '_composer_control_not_found',
            wanted,
            url:location.href,
            viewport:[window.innerWidth,window.innerHeight],
            composer:input ? [Math.round(input.left),Math.round(input.top),Math.round(input.width),Math.round(input.height)] : null,
            toolbarBand:[Math.round(toolbarFloor),Math.round(toolbarCeil)],
            toolbarTexts:toolbarTexts(),
            visibleButtons:visibleButtons(),
            scrollers:scrollTrace
        });
    }

    const opened = clickLikeMouse(value.el);
    return JSON.stringify({
        clicked:true,
        wanted,
        opened:true,
        current:value.value,
        opener:textOf(opened.node),
        composerToolbar:true,
        xy:[opened.x,opened.y],
        rect:[Math.round(opened.rect.left),Math.round(opened.rect.top),Math.round(opened.rect.width),Math.round(opened.rect.height)],
        url:location.href,
        viewport:[window.innerWidth,window.innerHeight],
        toolbarTexts:toolbarTexts(),
        scrollers:scrollTrace
    });
})()
""".Replace("__KIND__", kindJson).Replace("__WANTED__", wantedJson);

		string opened = await ExecuteJsonStringAsync(cwv, script);
		var selected = normalizedKind == "duration"
			? DurationSelected(opened, wantedValue.Trim())
			: RatioSelected(opened, wantedValue.Trim());
		if (selected || !Clicked(opened))
			return opened;

		await Task.Delay(450);
		string option = await ClickPopupOptionByTextNearComposerAsync(cwv, wanted);
		if (!Clicked(option))
		{
			string overflow = await ClickOverflowMoreNearComposerAsync(cwv);
			if (Clicked(overflow))
			{
				await Task.Delay(450);
				option = await ClickPopupOptionByTextNearComposerAsync(cwv, wanted);
				if (Clicked(option))
				{
					await Task.Delay(300);
					return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, overflow + " | " + option);
				}
				string overflowNested = await ClickNestedGenerationOptionOpenerAsync(cwv, normalizedKind);
				if (Clicked(overflowNested))
				{
					await Task.Delay(450);
					option = await ClickPopupOptionByTextNearComposerAsync(cwv, wanted);
					if (Clicked(option))
					{
						await Task.Delay(300);
						return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, overflow + " | " + overflowNested + " | " + option);
					}
					return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, overflow + " | " + overflowNested + " | " + option);
				}
			}
			string nested = await ClickNestedGenerationOptionOpenerAsync(cwv, normalizedKind);
			if (Clicked(nested))
			{
				await Task.Delay(450);
				option = await ClickPopupOptionByTextNearComposerAsync(cwv, wanted);
				if (Clicked(option))
				{
					await Task.Delay(300);
					return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, nested + " | " + option);
				}
				return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, nested + " | " + option);
			}
			return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, option + " | " + nested);
		}

		await Task.Delay(300);
		return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, option);
	}

	private static Task<string> SelectDurationOptionAsync(CoreWebView2 cwv, string duration) =>
		SelectGenerationOptionFromComposerToolbarAsync(cwv, "duration", duration.Trim());

	private static Task<string> SelectRatioOptionNearComposerAsync(CoreWebView2 cwv, string ratio) =>
		SelectGenerationOptionFromComposerToolbarAsync(cwv, "ratio", ratio.Trim());

	private static Task<string> ReadGenerationOptionAsync(CoreWebView2 cwv, string kind, string wantedValue, string opened, string option)
	{
		string kindJson = JsonSerializer.Serialize(kind);
		string wantedJson = JsonSerializer.Serialize(wantedValue);
		string openedJson = JsonSerializer.Serialize(opened);
		string optionJson = JsonSerializer.Serialize(option);
		string script = """
(function() {
    const kind = __KIND__;
    const wantedRaw = __WANTED__;
    const opened = __OPENED__;
    const option = __OPTION__;
    const wanted = kind === 'duration' ? wantedRaw.replace(/\s+/g, '').replace(/s$/i, '') + 's' : wantedRaw.replace(/\s+/g, '').replace(/：/g, ':');
    const knownRatios = ['1:1','3:4','4:3','9:16','16:9','21:9'];
    const interactiveSelector = 'button,[role="button"],[role="option"],[role="menuitem"],li,[aria-haspopup],[tabindex]';
    const norm = text => (text || '').replace(/\s+/g, '').replace(/：/g, ':').toLowerCase();
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.bottom > 0 && rect.top < window.innerHeight
            && rect.right > 0 && rect.left < window.innerWidth
            && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const renderedNearComposer = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.bottom > 0 && rect.top < window.innerHeight
            && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));
    const textOf = el => [
        el.textContent || '',
        el.getAttribute('aria-label') || '',
        el.title || '',
        el.getAttribute('data-testid') || '',
        el.getAttribute('aria-checked') || '',
        el.getAttribute('aria-pressed') || '',
        el.getAttribute('aria-selected') || ''
    ].join(' ').trim();
    const composerRect = () => Array.from(document.querySelectorAll('[contenteditable="true"],textarea,input[type="text"]'))
        .filter(visible)
        .map(el => el.getBoundingClientRect())
        .sort((a,b) => b.top - a.top)[0] || null;
    const input = composerRect();
    const toolbarFloor = input ? Math.max(0, input.top - 180) : window.innerHeight * 0.30;
    const toolbarCeil = input ? Math.min(window.innerHeight + 24, input.bottom + 140) : window.innerHeight + 24;
    const inToolbarBand = rect => rect.top >= toolbarFloor && rect.bottom <= toolbarCeil;
    const ratioOf = text => {
        const compact = norm(text);
        return knownRatios.find(value =>
            compact === value ||
            compact === '\u6bd4\u4f8b' + value ||
            compact.endsWith('\u6bd4\u4f8b' + value)) || '';
    };
    const selectedOf = text => {
        const compact = norm(text);
        if (kind === 'duration') return /^[0-9]+s$/i.test(compact) ? compact : '';
        return ratioOf(text);
    };
    const controls = Array.from(document.querySelectorAll(interactiveSelector + ',button,div,span'))
        .filter(visible)
        .filter(el => !automationOverlay(el))
        .map(el => {
            const clickable = el.matches(interactiveSelector)
                ? el
                : el.closest(interactiveSelector) || el;
            const rect = clickable.getBoundingClientRect();
            const text = textOf(el);
            const selected = selectedOf(text);
            const aria = {
                selected:clickable.getAttribute('aria-selected') || '',
                checked:clickable.getAttribute('aria-checked') || '',
                pressed:clickable.getAttribute('aria-pressed') || '',
                role:clickable.getAttribute('role') || '',
                cls:(clickable.className || '').toString().slice(0, 120)
            };
            const stateText = [aria.selected, aria.checked, aria.pressed, aria.cls].join(' ');
            const isChosen = /(^|\\s)(true|selected|active|checked)(\\s|$)/i.test(stateText);
            return { el:clickable, rect, text, selected, aria, isChosen };
        })
        .filter(x => visible(x.el) && inToolbarBand(x.rect));
    const actionbarControl = kind === 'ratio'
        ? Array.from(document.querySelectorAll('[data-input-engine-actionbar-control-key="video-ratio"]'))
            .filter(renderedNearComposer)
            .map(el => {
                const rect = el.getBoundingClientRect();
                const text = textOf(el);
                return { text, selected:selectedOf(text), rect };
            })
            .filter(x => x.selected)
            .sort((a,b) => {
                const exact = (b.selected === wanted ? 1 : 0) - (a.selected === wanted ? 1 : 0);
                if (exact) return exact;
                return Math.abs(a.rect.top - toolbarFloor) - Math.abs(b.rect.top - toolbarFloor);
            })[0] || null
        : null;
    if (actionbarControl && actionbarControl.selected === wanted) {
        return JSON.stringify({
            clicked:true,
            selected:wanted,
            wanted,
            opened,
            option,
            composerToolbar:true,
            actionbarControl:true,
            controlKey:'video-ratio',
            control:actionbarControl.text,
            url:location.href,
            viewport:[window.innerWidth,window.innerHeight],
            composer:input ? [Math.round(input.left),Math.round(input.top),Math.round(input.width),Math.round(input.height)] : null,
            toolbarBand:[Math.round(toolbarFloor),Math.round(toolbarCeil)]
        });
    }
    const selected = controls
        .filter(x => x.selected && x.isChosen)
        .sort((a,b) => {
            const exact = (b.selected === wanted ? 1 : 0) - (a.selected === wanted ? 1 : 0);
            if (exact) return exact;
            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);
        })[0] || null;
    const value = selected ? selected.selected : '';
    return JSON.stringify({
        clicked:value === wanted,
        selected:value,
        wanted,
        opened,
        option,
        composerToolbar:true,
        url:location.href,
        viewport:[window.innerWidth,window.innerHeight],
        composer:input ? [Math.round(input.left),Math.round(input.top),Math.round(input.width),Math.round(input.height)] : null,
        toolbarBand:[Math.round(toolbarFloor),Math.round(toolbarCeil)],
        toolbarTexts:controls.map(x => x.text).filter(Boolean).slice(0,40),
        visibleButtons:controls.map(x => ({
            text:x.text,
            selected:x.selected,
            aria:x.aria,
            rect:[Math.round(x.rect.left),Math.round(x.rect.top),Math.round(x.rect.width),Math.round(x.rect.height)]
        })).filter(x => x.text).slice(0,50)
    });
})()
""".Replace("__KIND__", kindJson)
	.Replace("__WANTED__", wantedJson)
	.Replace("__OPENED__", openedJson)
	.Replace("__OPTION__", optionJson);
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickPopupOptionByTextNearComposerAsync(CoreWebView2 cwv, params string[] texts)
	{
		string text = JsonSerializer.Serialize(texts);
		string script = """
(function() {
    const texts = __TEXTS__;
    const wanted = texts.map(x => (x || '').replace(/\s+/g, '').replace(/\uFF1A/g, ':').toLowerCase()).filter(Boolean);
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight
            && style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';
    };
    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));
    const textOf = el => (el.textContent || el.getAttribute('aria-label') || el.title || '').trim();
    const norm = el => textOf(el).replace(/\s+/g, '').replace(/\uFF1A/g, ':').toLowerCase();
    const composerRect = () => Array.from(document.querySelectorAll('[contenteditable="true"],textarea,input[type="text"]'))
        .filter(visible)
        .map(el => el.getBoundingClientRect())
        .sort((a,b) => b.top - a.top)[0] || null;
    const input = composerRect();
    const toolbarFloor = input ? Math.max(0, input.top - 180) : window.innerHeight * 0.30;
    const toolbarCeil = input ? Math.min(window.innerHeight + 24, input.bottom + 140) : window.innerHeight + 24;
    const inComposerInput = el => !!(el && el.closest('[contenteditable="true"],textarea,input[type="text"]'));
    const popupRoot = el => el.closest('[role="menu"],[role="listbox"],[role="dialog"],[role="presentation"],[data-radix-popper-content-wrapper],[data-floating-ui-portal],.popover,.dropdown,.menu,.select,.select-dropdown,.semi-select-dropdown,.arco-trigger-popup');
    const nearComposer = rect => {
        if (!input) return rect.top >= window.innerHeight * 0.35;
        const vertical = rect.bottom >= toolbarFloor - 360 && rect.top <= toolbarCeil + 100;
        const horizontal = rect.right >= Math.max(0, input.left - 180) && rect.left <= Math.min(window.innerWidth, input.right + 280);
        return vertical && horizontal;
    };
    const clickLikeMouse = el => {
        const clickable = el.closest('button,[role="button"],[role="menuitem"],[role="option"],li') || el;
        clickable.scrollIntoView({ block:'nearest', inline:'center' });
        const rect = clickable.getBoundingClientRect();
        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));
        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));
        const hit = document.elementFromPoint(x, y);
        const target = hit && clickable.contains(hit) ? hit : clickable;
        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click'])
            target.dispatchEvent(new MouseEvent(type, { bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }));
        return { node:clickable, target, x, y, rect:clickable.getBoundingClientRect() };
    };
    const nodes = Array.from(document.querySelectorAll('button,[role="button"],[role="option"],[role="menuitem"],li,div,span'))
        .filter(visible)
        .filter(el => !automationOverlay(el))
        .filter(el => !inComposerInput(el))
        .map(el => {
            const clickable = el.closest('button,[role="button"],[role="option"],[role="menuitem"],li') || el;
            const rect = clickable.getBoundingClientRect();
            const popup = popupRoot(clickable);
            return { el:clickable, rect, text:norm(el), raw:textOf(el), popup:!!popup };
        })
        .filter(x => wanted.some(w => x.text === w))
        .filter(x => x.popup || nearComposer(x.rect))
        .sort((a, b) => {
            if (a.popup !== b.popup) return a.popup ? -1 : 1;
            const ad = input ? Math.abs((a.rect.top + a.rect.bottom) / 2 - input.top) : a.rect.top;
            const bd = input ? Math.abs((b.rect.top + b.rect.bottom) / 2 - input.top) : b.rect.top;
            if (ad !== bd) return ad - bd;
            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);
        });
    const node = nodes[0]?.el;
    if (!node) {
        return JSON.stringify({
            clicked:false,
            reason:'popup_option_not_found',
            texts,
            url:location.href,
            viewport:[window.innerWidth,window.innerHeight],
            composer:input ? [Math.round(input.left),Math.round(input.top),Math.round(input.width),Math.round(input.height)] : null,
            toolbarBand:[Math.round(toolbarFloor),Math.round(toolbarCeil)],
            candidates:nodes.slice(0, 20).map(x => ({
                text:x.raw,
                popup:x.popup,
                rect:[Math.round(x.rect.left),Math.round(x.rect.top),Math.round(x.rect.width),Math.round(x.rect.height)]
            }))
        });
    }
    const clicked = clickLikeMouse(node);
    const rect = clicked.rect;
    return JSON.stringify({
        clicked:true,
        text:(clicked.node.textContent || clicked.node.getAttribute('aria-label') || clicked.node.title || '').trim().slice(0, 50),
        tag:clicked.node.tagName,
        targetTag:clicked.target.tagName,
        cls:(clicked.node.className || '').toString().slice(0, 80),
        scopedPopup:true,
        rect:[Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)],
        xy:[clicked.x, clicked.y]
    });
})()
""".Replace("__TEXTS__", text);
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickOverflowMoreNearComposerAsync(CoreWebView2 cwv)
	{
		string script = """
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight
            && style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';
    };
    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));
    const textOf = el => [
        el.textContent || '',
        el.getAttribute('aria-label') || '',
        el.title || '',
        el.getAttribute('data-testid') || '',
        el.getAttribute('aria-haspopup') || '',
        el.getAttribute('role') || ''
    ].join(' ').trim();
    const norm = value => (value || '').replace(/\s+/g, '').toLowerCase();
    const composerRect = () => Array.from(document.querySelectorAll('[contenteditable="true"],textarea,input[type="text"]'))
        .filter(visible)
        .map(el => el.getBoundingClientRect())
        .sort((a,b) => b.top - a.top)[0] || null;
    const input = composerRect();
    const toolbarFloor = input ? Math.max(0, input.top - 180) : window.innerHeight * 0.30;
    const toolbarCeil = input ? Math.min(window.innerHeight + 24, input.bottom + 140) : window.innerHeight + 24;
    const inToolbarBand = rect => rect.top >= toolbarFloor && rect.bottom <= toolbarCeil;
    const clickLikeMouse = el => {
        const clickable = el.closest('button,[role="button"],[role="menuitem"],[role="option"],li,[aria-haspopup],[tabindex]') || el;
        clickable.scrollIntoView({ block:'nearest', inline:'center' });
        const rect = clickable.getBoundingClientRect();
        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));
        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));
        const hit = document.elementFromPoint(x, y);
        const target = hit && clickable.contains(hit) ? hit : clickable;
        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click'])
            target.dispatchEvent(new MouseEvent(type, { bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }));
        return { node:clickable, target, x, y, rect:clickable.getBoundingClientRect() };
    };
    const nodes = Array.from(document.querySelectorAll('button,[role="button"],[aria-haspopup],[tabindex],div,span'))
        .filter(visible)
        .filter(el => !automationOverlay(el))
        .map(el => {
            const clickable = el.closest('button,[role="button"],[aria-haspopup],[tabindex]') || el;
            const rect = clickable.getBoundingClientRect();
            const raw = textOf(el);
            const compact = norm(raw);
            const area = rect.width * rect.height;
            const exactMore = compact === '\u66f4\u591a' || compact === 'more' || compact === 'options' || compact === '\u8bbe\u7f6e';
            const hasMore = compact.includes('\u66f4\u591a') || compact.includes('more') || compact.includes('options');
            return { el:clickable, rect, raw, compact, area, exactMore, hasMore };
        })
        .filter(x => inToolbarBand(x.rect))
        .filter(x => x.exactMore || (x.hasMore && x.area <= 24000))
        .sort((a,b) => {
            if (a.exactMore !== b.exactMore) return a.exactMore ? -1 : 1;
            return a.area - b.area;
        });
    const node = nodes[0]?.el || null;
    if (!node) {
        return JSON.stringify({
            clicked:false,
            reason:'overflow_more_not_found',
            url:location.href,
            viewport:[window.innerWidth,window.innerHeight],
            composer:input ? [Math.round(input.left),Math.round(input.top),Math.round(input.width),Math.round(input.height)] : null,
            toolbarBand:[Math.round(toolbarFloor),Math.round(toolbarCeil)],
            candidates:nodes.slice(0, 20).map(x => ({
                text:x.raw,
                rect:[Math.round(x.rect.left),Math.round(x.rect.top),Math.round(x.rect.width),Math.round(x.rect.height)],
                area:Math.round(x.area)
            }))
        });
    }
    const clicked = clickLikeMouse(node);
    const rect = clicked.rect;
    return JSON.stringify({
        clicked:true,
        overflowMore:true,
        text:(clicked.node.textContent || clicked.node.getAttribute('aria-label') || clicked.node.title || '').trim().slice(0, 80),
        tag:clicked.node.tagName,
        targetTag:clicked.target.tagName,
        rect:[Math.round(rect.left),Math.round(rect.top),Math.round(rect.width),Math.round(rect.height)],
        xy:[clicked.x,clicked.y],
        url:location.href,
        viewport:[window.innerWidth,window.innerHeight]
    });
})()
""";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickNestedGenerationOptionOpenerAsync(CoreWebView2 cwv, string kind)
	{
		string[] texts = string.Equals(kind, "ratio", StringComparison.OrdinalIgnoreCase)
			? new[] { "\u6bd4\u4f8b", "\u753b\u5e45", "\u753b\u9762\u6bd4\u4f8b", "\u5c3a\u5bf8", "ratio", "aspectratio" }
			: new[] { "\u65f6\u957f", "\u79d2\u6570", "\u89c6\u9891\u65f6\u957f", "duration", "length" };
		string text = JsonSerializer.Serialize(texts);
		string script = """
(function() {
    const texts = __TEXTS__;
    const wanted = texts.map(x => (x || '').replace(/\s+/g, '').replace(/\uFF1A/g, ':').toLowerCase()).filter(Boolean);
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight
            && style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';
    };
    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));
    const textOf = el => [
        el.textContent || '',
        el.getAttribute('aria-label') || '',
        el.title || '',
        el.getAttribute('data-testid') || '',
        el.getAttribute('aria-haspopup') || '',
        el.getAttribute('role') || ''
    ].join(' ').trim();
    const norm = value => (value || '').replace(/\s+/g, '').replace(/\uFF1A/g, ':').toLowerCase();
    const composerRect = () => Array.from(document.querySelectorAll('[contenteditable="true"],textarea,input[type="text"]'))
        .filter(visible)
        .map(el => el.getBoundingClientRect())
        .sort((a,b) => b.top - a.top)[0] || null;
    const input = composerRect();
    const toolbarFloor = input ? Math.max(0, input.top - 180) : window.innerHeight * 0.30;
    const toolbarCeil = input ? Math.min(window.innerHeight + 24, input.bottom + 140) : window.innerHeight + 24;
    const popupRoot = el => el.closest('[role="menu"],[role="listbox"],[role="dialog"],[role="presentation"],[data-radix-popper-content-wrapper],[data-floating-ui-portal],.popover,.dropdown,.menu,.select,.select-dropdown,.semi-select-dropdown,.arco-trigger-popup');
    const nearComposer = rect => {
        if (!input) return rect.top >= window.innerHeight * 0.35;
        const vertical = rect.bottom >= toolbarFloor - 380 && rect.top <= toolbarCeil + 140;
        const horizontal = rect.right >= Math.max(0, input.left - 240) && rect.left <= Math.min(window.innerWidth, input.right + 340);
        return vertical && horizontal;
    };
    const clickLikeMouse = el => {
        const clickable = el.closest('button,[role="button"],[role="menuitem"],[role="option"],li,[aria-haspopup]') || el;
        clickable.scrollIntoView({ block:'nearest', inline:'center' });
        const rect = clickable.getBoundingClientRect();
        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));
        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));
        const hit = document.elementFromPoint(x, y);
        const target = hit && clickable.contains(hit) ? hit : clickable;
        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click'])
            target.dispatchEvent(new MouseEvent(type, { bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }));
        return { node:clickable, target, x, y, rect:clickable.getBoundingClientRect() };
    };
    const nodes = Array.from(document.querySelectorAll('button,[role="button"],[role="option"],[role="menuitem"],li,[aria-haspopup],div,span'))
        .filter(visible)
        .filter(el => !automationOverlay(el))
        .map(el => {
            const clickable = el.closest('button,[role="button"],[role="option"],[role="menuitem"],li,[aria-haspopup]') || el;
            const rect = clickable.getBoundingClientRect();
            const raw = textOf(el);
            const compact = norm(raw);
            const popup = !!popupRoot(clickable);
            const looksNested = clickable.getAttribute('aria-haspopup') || clickable.getAttribute('aria-expanded') || /[>›»]/.test(raw);
            return { el:clickable, rect, text:compact, raw, popup, looksNested };
        })
        .filter(x => wanted.some(w => x.text === w || x.text.includes(w)))
        .filter(x => x.popup || nearComposer(x.rect))
        .sort((a, b) => {
            if (a.popup !== b.popup) return a.popup ? -1 : 1;
            if (!!a.looksNested !== !!b.looksNested) return a.looksNested ? -1 : 1;
            const ad = input ? Math.abs((a.rect.top + a.rect.bottom) / 2 - input.top) : a.rect.top;
            const bd = input ? Math.abs((b.rect.top + b.rect.bottom) / 2 - input.top) : b.rect.top;
            if (ad !== bd) return ad - bd;
            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);
        });
    const node = nodes[0]?.el;
    if (!node) {
        return JSON.stringify({
            clicked:false,
            reason:'nested_generation_option_opener_not_found',
            texts,
            url:location.href,
            viewport:[window.innerWidth,window.innerHeight],
            composer:input ? [Math.round(input.left),Math.round(input.top),Math.round(input.width),Math.round(input.height)] : null,
            toolbarBand:[Math.round(toolbarFloor),Math.round(toolbarCeil)]
        });
    }
    const clicked = clickLikeMouse(node);
    const rect = clicked.rect;
    return JSON.stringify({
        clicked:true,
        nestedOpener:true,
        text:(clicked.node.textContent || clicked.node.getAttribute('aria-label') || clicked.node.title || '').trim().slice(0, 80),
        tag:clicked.node.tagName,
        targetTag:clicked.target.tagName,
        rect:[Math.round(rect.left),Math.round(rect.top),Math.round(rect.width),Math.round(rect.height)],
        xy:[clicked.x,clicked.y]
    });
})()
""".Replace("__TEXTS__", text);
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickVisibleOptionByTextAsync(CoreWebView2 cwv, params string[] texts)
	{
		string text = JsonSerializer.Serialize(texts);
		string script = "\n(function() {\n    const texts = " + text + ";\n\tconst norm = text => (text || '').replace(/\\s+/g, '').replace(/：/g, ':').toLowerCase();\n    const wanted = texts.map(norm).filter(Boolean);\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0\n            && rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight\n            && style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';\n    };\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const clickLikeMouse = el => {\n        const clickable = el.closest('button,[role=\"button\"],[role=\"menuitem\"],[role=\"option\"],li') || el;\n        clickable.scrollIntoView({ block:'nearest', inline:'center' });\n        const rect = clickable.getBoundingClientRect();\n        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));\n        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));\n        const hit = document.elementFromPoint(x, y);\n        const target = hit && clickable.contains(hit) ? hit : clickable;\n        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click']) {\n            target.dispatchEvent(new MouseEvent(type, { bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }));\n        }\n        return { node:clickable, target, x, y, rect:clickable.getBoundingClientRect() };\n    };\n    const nodes = Array.from(document.querySelectorAll('button,[role=\"button\"],[role=\"option\"],[role=\"menuitem\"],li,div,span'))\n        .filter(visible)\n        .filter(el => !automationOverlay(el))\n        .map(el => {\n            const rect = el.getBoundingClientRect();\n            const text = norm(el.textContent || el.getAttribute('aria-label') || el.title || '');\n            return { el, rect, text };\n        })\n        .filter(x => wanted.some(w => x.text === w))\n        .sort((a, b) => {\n            const ai = a.el.tagName === 'BUTTON' || a.el.getAttribute('role') ? 0 : 1;\n            const bi = b.el.tagName === 'BUTTON' || b.el.getAttribute('role') ? 0 : 1;\n            if (ai !== bi) return ai - bi;\n            const aa = a.rect.width * a.rect.height;\n            const ba = b.rect.width * b.rect.height;\n            return aa - ba;\n    });\n    const node = nodes[0]?.el;\n    if (!node) return JSON.stringify({ clicked:false, texts });\n    const clicked = clickLikeMouse(node);\n    const rect = clicked.rect;\n    return JSON.stringify({\n        clicked:true,\n        text:(clicked.node.textContent || clicked.node.getAttribute('aria-label') || clicked.node.title || '').trim().slice(0, 50),\n        tag:clicked.node.tagName,\n        targetTag:clicked.target.tagName,\n        cls:(clicked.node.className || '').toString().slice(0, 80),\n        rect:[Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)],\n        xy:[clicked.x, clicked.y]\n    });\n})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickMenuCoordinateAsync(CoreWebView2 cwv, string openerTextOrRegex, int yOffset)
	{
		string value = JsonSerializer.Serialize(openerTextOrRegex);
		string script = $"\n(function() {{\n    const pattern = {value};\n    const yOffset = {yOffset};\n    const visible = el => {{\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    }};\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const clickLikeMouse = el => {{\n        const clickable = el.closest('button,[role=\"button\"],[role=\"menuitem\"],[role=\"option\"],li') || el;\n        clickable.scrollIntoView({{ block:'center', inline:'center' }});\n        const rect = clickable.getBoundingClientRect();\n        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));\n        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));\n        const hit = document.elementFromPoint(x, y);\n        const target = hit && clickable.contains(hit) ? hit : clickable;\n        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click']) {{\n            target.dispatchEvent(new MouseEvent(type, {{ bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }}));\n        }}\n        return {{ node:clickable, target, x, y, rect:clickable.getBoundingClientRect() }};\n    }};\n    const norm = text => (text || '').replace(/\\s+/g, '').toLowerCase();\n    const isRegex = pattern.startsWith('^') || pattern.includes('\\\\d') || pattern.includes('[');\n    const re = isRegex ? new RegExp(pattern, 'i') : null;\n    const nodes = Array.from(document.querySelectorAll('button,[role=\"button\"],div,span'))\n        .filter(visible)\n        .filter(el => !automationOverlay(el))\n        .map(el => {{\n            const rect = el.getBoundingClientRect();\n            const text = (el.textContent || el.getAttribute('aria-label') || el.title || '').trim();\n            return {{ el, rect, text }};\n        }})\n        .filter(x => isRegex ? re.test(x.text.replace(/\\s+/g, '')) : norm(x.text) === norm(pattern))\n        .sort((a, b) => {{\n            const ai = a.el.tagName === 'BUTTON' || a.el.getAttribute('role') === 'button' ? 0 : 1;\n            const bi = b.el.tagName === 'BUTTON' || b.el.getAttribute('role') === 'button' ? 0 : 1;\n            if (ai !== bi) return ai - bi;\n            return (a.rect.width * a.rect.height) - (b.rect.width * b.rect.height);\n        }});\n    const opener = nodes[0];\n    if (!opener) return JSON.stringify({{ clicked:false, reason:'opener_not_found', pattern }});\n    const rawX = Math.round(opener.rect.left + opener.rect.width / 2);\n    const rawY = Math.round(opener.rect.top + yOffset);\n    const x = Math.max(4, Math.min(window.innerWidth - 4, rawX));\n    const y = Math.max(4, Math.min(window.innerHeight - 4, rawY));\n    const target = document.elementFromPoint(x, y);\n    if (!target) return JSON.stringify({{ clicked:false, reason:'target_not_found', x, y, opener:opener.text }});\n    target.click();\n    return JSON.stringify({{\n        clicked:true,\n        opener:opener.text,\n        target:(target.textContent || target.getAttribute('aria-label') || target.title || '').trim().slice(0, 80),\n        tag:target.tagName,\n        x,\n        y\n    }});\n}})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ClickControlByRegexAsync(CoreWebView2 cwv, string regexPattern)
	{
		string value = JsonSerializer.Serialize(regexPattern);
		string script = $"\n(function() {{\n    const pattern = new RegExp({value}, 'i');\n    const visible = el => {{\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    }};\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const clickLikeMouse = el => {{\n        const clickable = el.closest('button,[role=\"button\"],[role=\"menuitem\"],[role=\"option\"],li') || el;\n        clickable.scrollIntoView({{ block:'center', inline:'center' }});\n        const rect = clickable.getBoundingClientRect();\n        const x = Math.max(4, Math.min(window.innerWidth - 4, Math.round(rect.left + rect.width / 2)));\n        const y = Math.max(4, Math.min(window.innerHeight - 4, Math.round(rect.top + rect.height / 2)));\n        const hit = document.elementFromPoint(x, y);\n        const target = hit && clickable.contains(hit) ? hit : clickable;\n        for (const type of ['pointerdown','mousedown','pointerup','mouseup','click']) {{\n            target.dispatchEvent(new MouseEvent(type, {{ bubbles:true, cancelable:true, view:window, clientX:x, clientY:y }}));\n        }}\n        return {{ node:clickable, target, x, y, rect:clickable.getBoundingClientRect() }};\n    }};\n    const nodes = Array.from(document.querySelectorAll('button,[role=\"button\"],div,span'))\n        .filter(visible)\n        .filter(el => !automationOverlay(el))\n        .filter(el => {{\n            const text = (el.textContent || el.getAttribute('aria-label') || el.title || '').replace(/\\s+/g, '').trim();\n            return text && text.length <= 20 && pattern.test(text);\n        }});\n    const node = nodes.sort((a,b) => {{\n        const ar = a.getBoundingClientRect();\n        const br = b.getBoundingClientRect();\n        const ai = a.tagName === 'BUTTON' || a.getAttribute('role') === 'button' ? 0 : 1;\n        const bi = b.tagName === 'BUTTON' || b.getAttribute('role') === 'button' ? 0 : 1;\n        if (ai !== bi) return ai - bi;\n        return (ar.width * ar.height) - (br.width * br.height);\n    }})[0];\n    if (!node) return JSON.stringify({{ clicked:false, pattern:{value} }});\n    const clicked = clickLikeMouse(node);\n    const rect = clicked.rect;\n    return JSON.stringify({{\n        clicked:true,\n        text:(clicked.node.textContent || clicked.node.getAttribute('aria-label') || clicked.node.title || '').trim().slice(0, 50),\n        tag:clicked.node.tagName,\n        targetTag:clicked.target.tagName,\n        cls:(clicked.node.className || '').toString().slice(0, 80),\n        rect:[Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)],\n        xy:[clicked.x, clicked.y]\n    }});\n}})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static Task<string> ControlSnapshotAsync(CoreWebView2 cwv)
	{
		string script = "\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    };\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const items = Array.from(document.querySelectorAll('button,[role=\"button\"]'))\n        .filter(visible)\n        .filter(el => !automationOverlay(el))\n        .map(el => {\n            const rect = el.getBoundingClientRect();\n            return {\n                text:(el.textContent || el.getAttribute('aria-label') || el.title || '').replace(/\\s+/g, ' ').trim().slice(0, 50),\n                pressed:el.getAttribute('aria-pressed') || '',\n                selected:el.getAttribute('aria-selected') || '',\n                cls:(el.className || '').toString().slice(0, 80),\n                rect:[Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)]\n            };\n        })\n        .filter(x => x.text)\n        .slice(0, 40);\n    return JSON.stringify(items);\n})()";
		return ExecuteJsonStringAsync(cwv, script);
	}

	private static async Task<string> ExecuteJsonStringAsync(CoreWebView2 cwv, string script)
	{
		return DecodeScriptString(await cwv.ExecuteScriptAsync(script));
	}

	private static async Task<string> FindNativeSendButtonPointAsync(CoreWebView2 cwv, int timeoutMs, CancellationToken cancellationToken)
	{
		DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		string lastResult = "";
		while (DateTime.UtcNow < deadline)
		{
			lastResult = DecodeScriptString(await cwv.ExecuteScriptAsync("\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none' && style.pointerEvents !== 'none';\n    };\n    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));\n    const inputAreas = Array.from(document.querySelectorAll('[contenteditable=\"true\"], textarea, input[type=\"text\"]'));\n    const targetInput = inputAreas\n        .filter(el => visible(el) && !el.disabled && !el.readOnly)\n        .sort((a, b) => {\n            const ar = a.getBoundingClientRect();\n            const br = b.getBoundingClientRect();\n            const as = ar.width * ar.height + (ar.top > window.innerHeight * 0.45 ? 100000 : 0);\n            const bs = br.width * br.height + (br.top > window.innerHeight * 0.45 ? 100000 : 0);\n            return bs - as;\n        })[0] || null;\n    if (!targetInput) return JSON.stringify({ ok:false, action:'none', reason:'no_input' });\n    const inputRect = targetInput.getBoundingClientRect();\n    const buttons = Array.from(document.querySelectorAll('button, [role=\"button\"]'))\n        .filter(btn => visible(btn) && !btn.disabled && btn.getAttribute('aria-disabled') !== 'true')\n        .filter(btn => !automationOverlay(btn))\n        .map(btn => {\n            const rect = btn.getBoundingClientRect();\n            const text = (btn.textContent || '').replace(/\\s+/g, '').trim();\n            const cls = (btn.className || '').toString();\n            const html = (btn.innerHTML || '');\n            const blob = cls + ' ' + html;\n            const nearInput = rect.top >= inputRect.top - 24 && rect.bottom <= inputRect.bottom + 120;\n            const rightOfInput = rect.left >= inputRect.left + inputRect.width * 0.55 || rect.right >= inputRect.right - 80;\n            const primarySend = /g-send-msg-btn|send-msg-btn|!bg-g-send-msg-btn/i.test(blob);\n            const iconSend = !text && /svg|path|send|arrow/i.test(blob) && rect.width >= 18 && rect.height >= 18 && rect.width <= 80 && rect.height <= 80;\n            let score = 0;\n            if (primarySend) score += 1000;\n            if (nearInput) score += 400;\n            if (rightOfInput) score += 300;\n            if (!text) score += 120;\n            if (iconSend) score += 80;\n            if (rect.left > window.innerWidth * 0.65 && rect.top > window.innerHeight * 0.65) score += 50;\n            return { btn, rect, text, cls: cls.slice(0, 120), score, primarySend, iconSend, rightOfInput };\n        })\n        .filter(x => x.score >= 900 && x.rightOfInput && (x.primarySend || x.iconSend))\n        .sort((a, b) => (b.score - a.score) || (b.rect.left - a.rect.left));\n    const best = buttons[0];\n    if (!best) {\n        return JSON.stringify({\n            ok:false,\n            action:'none',\n            reason:'send_button_not_ready',\n            inputRect:[Math.round(inputRect.left), Math.round(inputRect.top), Math.round(inputRect.width), Math.round(inputRect.height)],\n            candidates:buttons.length\n        });\n    }\n    const r = best.rect;\n    return JSON.stringify({\n        ok:true,\n        action:'needsNativeClick',\n        sendPoint:{ x:r.left + r.width / 2, y:r.top + r.height / 2 },\n        rect:[Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)],\n        score:best.score,\n        cls:best.cls\n    });\n})()"));
			if (TryGetNativeClickPoint(lastResult, out var _, out var _))
			{
				return lastResult;
			}
			await Task.Delay(400, cancellationToken);
		}
		return lastResult;
	}

	private static bool TryGetNativeClickPoint(string result, out double x, out double y)
	{
		x = 0.0;
		y = 0.0;
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(result);
			JsonElement rootElement = jsonDocument.RootElement;
			if (!rootElement.TryGetProperty("action", out var value) || !string.Equals(value.GetString(), "needsNativeClick", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			if (!rootElement.TryGetProperty("sendPoint", out var value2) || !value2.TryGetProperty("x", out var value3) || !value2.TryGetProperty("y", out var value4))
			{
				return false;
			}
			x = value3.GetDouble();
			y = value4.GetDouble();
			return x > 0.0 && y > 0.0;
		}
		catch
		{
			return false;
		}
	}

	private static async Task DispatchDevToolsMouseClickAsync(CoreWebView2 cwv, double x, double y, CancellationToken cancellationToken)
	{
		string parametersAsJson = JsonSerializer.Serialize(new
		{
			type = "mousePressed",
			x = x,
			y = y,
			button = "left",
			clickCount = 1
		});
		string mouseUp = JsonSerializer.Serialize(new
		{
			type = "mouseReleased",
			x = x,
			y = y,
			button = "left",
			clickCount = 1
		});
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", parametersAsJson);
		await Task.Delay(120, cancellationToken);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", mouseUp);
	}

	private async Task<string> FillPromptViaDevToolsAsync(CoreWebView2 cwv, string prompt)
	{
		_ = 3;
		try
		{
			string promptJson = JsonSerializer.Serialize(prompt);
			string javaScript = "\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';\n    };\n    const inputAreas = Array.from(document.querySelectorAll('[contenteditable=\"true\"], textarea, input[type=\"text\"]'));\n    const targetInput = inputAreas\n        .filter(el => visible(el) && !el.disabled && !el.readOnly)\n        .sort((a, b) => {\n            const ar = a.getBoundingClientRect();\n            const br = b.getBoundingClientRect();\n            const as = ar.width * ar.height + (ar.top > window.innerHeight * 0.45 ? 100000 : 0);\n            const bs = br.width * br.height + (br.top > window.innerHeight * 0.45 ? 100000 : 0);\n            return bs - as;\n        })[0] || null;\n    if (!targetInput) return JSON.stringify({ ok: false, error: 'no-input', count: inputAreas.length });\n    targetInput.focus();\n    targetInput.click();\n    if (targetInput.tagName === 'TEXTAREA' || targetInput.tagName === 'INPUT') {\n        targetInput.value = '';\n        targetInput.dispatchEvent(new Event('input', { bubbles: true }));\n    } else {\n        const selection = window.getSelection();\n        const range = document.createRange();\n        range.selectNodeContents(targetInput);\n        selection.removeAllRanges();\n        selection.addRange(range);\n        document.execCommand('delete', false, null);\n    }\n    const rect = targetInput.getBoundingClientRect();\n    window.__codexPromptInput = targetInput;\n    window.__codexPromptFilled = false;\n    return JSON.stringify({\n        ok: true,\n        tag: targetInput.tagName,\n        role: targetInput.getAttribute('role') || '',\n        cls: (targetInput.className || '').toString().slice(0, 80),\n        rect: [Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)]\n    });\n})()";
			string error = await cwv.ExecuteScriptAsync(javaScript);
			string focusResult = DecodeScriptString(error);
			if (IsSubmitError(focusResult, out error))
			{
				return focusResult;
			}
			await cwv.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new
			{
				text = prompt
			}));
			await Task.Delay(400);
			string javaScript2 = "\n(function() {\n    const prompt = __PROMPT_JSON__;\n    const el = window.__codexPromptInput;\n    const read = () => el ? (el.innerText || el.value || el.textContent || '') : '';\n    const norm = value => (value || '').replace(/\\s+/g, '');\n    const looksFilled = () => norm(read()).includes(norm(prompt.slice(0, Math.min(40, prompt.length))));\n    if (el) {\n        if (!looksFilled()) {\n            el.focus();\n            el.click();\n            if (el.tagName === 'TEXTAREA' || el.tagName === 'INPUT') {\n                const setter = Object.getOwnPropertyDescriptor(el.__proto__, 'value')?.set;\n                if (setter) setter.call(el, prompt);\n                else el.value = prompt;\n            } else {\n                const selection = window.getSelection();\n                const range = document.createRange();\n                range.selectNodeContents(el);\n                selection.removeAllRanges();\n                selection.addRange(range);\n                document.execCommand('insertText', false, prompt);\n                if (!looksFilled()) el.textContent = prompt;\n            }\n        }\n        const text = read();\n        el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));\n        el.dispatchEvent(new Event('change', { bubbles: true }));\n    }\n    const text = read();\n    window.__codexPromptFilled = looksFilled();\n    return JSON.stringify({ ok: window.__codexPromptFilled, len: text.length, preview: text.slice(0, 60) });\n})()".Replace("__PROMPT_JSON__", promptJson, StringComparison.Ordinal);
			string text = DecodeScriptString(await cwv.ExecuteScriptAsync(javaScript2));
			return focusResult + " | " + text;
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.FillPrompt", ex);
			return "ERROR:" + ex.Message;
		}
	}

	private static async Task<int> QueryFileInputNodeIdAsync(CoreWebView2 cwv)
	{
		const string expression = """
(() => {
  const norm = value => String(value || '').replace(/\s+/g, '').toLowerCase();
  const visible = element => {
    if (!element) return false;
    const rect = element.getBoundingClientRect();
    const style = getComputedStyle(element);
    return rect.width > 0 && rect.height > 0
      && rect.right > 0 && rect.bottom > 0
      && rect.left >= 0 && rect.top >= 0
      && rect.left < innerWidth && rect.top < innerHeight
      && style.display !== 'none' && style.visibility !== 'hidden'
      && style.pointerEvents !== 'none' && Number(style.opacity || 1) > 0;
  };
  const isReference = value => /^(\u53c2\u8003\u56fe|\u53c2\u8003\u56fe\u7247|referenceimages?)$/i.test(norm(value));
  const buttons = Array.from(document.querySelectorAll('button,[role="button"],label'))
    .filter(visible)
    .filter(element => !element.closest('#dola-media-panel,.watermark-toggle'))
    .filter(element => isReference(element.textContent || element.getAttribute('aria-label') || element.title || ''))
    .map(element => ({ element, rect:element.getBoundingClientRect() }))
    .sort((a, b) => (b.rect.top - a.rect.top) || (a.rect.left - b.rect.left));
  for (const candidate of buttons) {
    const container = candidate.element.parentElement;
    const input = container && container.querySelector('input[type="file"]');
    if (input && !input.disabled) return input;
  }
  return null;
})()
""";
		using JsonDocument evaluation = JsonDocument.Parse(await cwv.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
		{
			expression,
			returnByValue = false,
			awaitPromise = true
		})));
		if (!evaluation.RootElement.TryGetProperty("result", out var result)
			|| !result.TryGetProperty("objectId", out var objectIdElement))
		{
			return 0;
		}
		string objectId = objectIdElement.GetString() ?? "";
		if (string.IsNullOrWhiteSpace(objectId))
		{
			return 0;
		}
		await cwv.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{\"depth\":-1,\"pierce\":true}");
		using JsonDocument requested = JsonDocument.Parse(await cwv.CallDevToolsProtocolMethodAsync("DOM.requestNode", JsonSerializer.Serialize(new
		{
			objectId
		})));
		return requested.RootElement.TryGetProperty("nodeId", out var nodeIdElement)
			&& nodeIdElement.TryGetInt32(out int nodeId)
			? nodeId
			: 0;
	}

	private static bool TryReadNodeId(JsonElement root, string propertyName, out int nodeId)
	{
		nodeId = 0;
		if (!root.TryGetProperty(propertyName, out var value))
		{
			return false;
		}
		if (!value.TryGetProperty("nodeId", out var value2))
		{
			return false;
		}
		nodeId = value2.GetInt32();
		return nodeId > 0;
	}

	private async Task RefreshQuotaAfterSubmitAsync(string accountId)
	{
		_ = 1;
		try
		{
			await Task.Delay(1500);
			await _window.RefreshQuotaForAccountAsync(accountId);
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.RefreshQuotaAfterSubmit", ex);
		}
	}

	private async Task<bool> WaitForGenerationResultAsync(CoreWebView2 cwv, VideoTask task, HashSet<string> baselineKeys, HashSet<string> baselineUrls, CancellationToken cancellationToken)
	{
		int maxWaitSeconds = 600;
		string lastStatus = "未开始";
		int elapsed = 0;
		while (elapsed < maxWaitSeconds)
		{
			if (IsTaskCanceled(task))
			{
				return false;
			}
			try
			{
				if (await DolaConsentHelper.TryDismissConsentAsync(cwv))
				{
					App.LogMessage("Consent.Poll", "[" + task.Id + "] 周期消除 consent 覆盖层");
				}
			}
			catch
			{
			}
			int pollIntervalMs = ((elapsed < 30) ? 2000 : ((elapsed < 120) ? 5000 : 10000));
			await Task.Delay(pollIntervalMs, cancellationToken);
			elapsed += pollIntervalMs / 1000;
			string javaScript = "\n(function() {\n    // 检查是否有错误提示\n    var errors = document.querySelectorAll('[class*=\"error\"], [class*=\"fail\"], [class*=\"alert\"], [role=\"alert\"]');\n    for (var e of errors) {\n        var text = (e.textContent || '').trim();\n        var compact = text.replace(/\\s+/g, '');\n        if (/^(我知道了|知道了|同意|确认|关闭)$/i.test(compact)) continue;\n        if (text.length > 3 && text.length < 240\n            && /服务过载|稍后重试|失败|错误|异常|无法|未登录|请登录|登录已过期|拒绝|肖像|受限|违规内容|修改后重试|暂时无法生成|无法生成视频|无法生成你要求|尝试输入其他要求|不能生成|不支持生成|额度不足|已用完|not available|failed|error|login|required/i.test(text)) {\n            return 'ERROR:' + text;\n        }\n    }\n\n    var bodyText = (document.body && document.body.innerText ? document.body.innerText : '').trim();\n    var compactBody = bodyText.replace(/\\s+/g, '');\n    var hasCaptchaFrame = Array.from(document.querySelectorAll('iframe[src]'))\n        .some(frame => /verifycenter\\/captcha|captcha\\/v2|verify\\.zijieapi\\.com/i.test(frame.getAttribute('src') || ''));\n    if (hasCaptchaFrame || /安全验证|人机验证|验证码|完成验证|拖动滑块|verifycenter|captcha/.test(compactBody)) {\n        return 'ERROR:人机验证：当前账号触发验证码';\n    }\n    var portraitRefusalMatch = compactBody.match(new RegExp('__PORTRAIT_REFERENCE_REFUSAL__'));\n    if (portraitRefusalMatch || /(我暂时无法生成你要求的内容|抱歉.{0,20}无法生成对应的视频内容|暂时无法生成|无法生成视频|违规内容|修改后重试|无法生成你要求|请尝试输入其他要求|不能生成该内容|不支持生成该内容)/.test(compactBody)) {\n        var refusalMatch = portraitRefusalMatch || compactBody.match(/我暂时无法生成你要求的内容.{0,80}|抱歉.{0,20}无法生成对应的视频内容.{0,80}|暂时无法生成.{0,80}|无法生成视频.{0,100}|违规内容.{0,100}|修改后重试.{0,80}|无法生成你要求.{0,80}|请尝试输入其他要求.{0,80}|不能生成该内容.{0,80}|不支持生成该内容.{0,80}/);\n        return 'ERROR:content_refused:' + (refusalMatch ? refusalMatch[0] : compactBody.slice(0, 160));\n    }\n    // ── 额度耗尽检测（全面匹配中英文 DOLA 额度文案）──\n    var quotaNumbers = compactBody.match(/本次视频生成需要消耗(\\d+)个视频生成额度.*?今日剩余(\\d+)个视频生成额度/);\n    var notEnoughByNumber = quotaNumbers && Number(quotaNumbers[1]) > Number(quotaNumbers[2]);\n    // 匹配所有已知的 DOLA 额度耗尽文案（中文 + 英文）\n    var isQuotaExhausted = /(额度不足|已用完|无法生成该视频|(?:今天|今日).{0,12}(?:生成)?次数.{0,8}(?:已|已经)?(?:达|达到).{0,4}上限|生成次数已经达到上限|生成次数.*达到上限|今天[^的]*生成次数[^的]*达到上限|今日生成次数[^的]*达到上限|今日剩余\\d+个视频生成额度[^,，]*无法生成|明天再来免费生成|明天再来|quota\\s*exhausted|quota\\s*limit|limit\\s*reached|daily\\s*limit|no\\s*quota|insufficient\\s*quota|quota\\s*unavailable|generation\\s*limit)/i.test(compactBody)\n        || notEnoughByNumber;\n    if (isQuotaExhausted) {\n\t\tvar quotaMatch = compactBody.match(/本次视频生成需要消耗.{0,120}无法生成该视频|额度不足.{0,80}|已用完.{0,80}|今日剩余\\d+个视频生成额度.{0,80}|(?:今天|今日).{0,12}(?:生成)?次数.{0,8}(?:已|已经)?(?:达|达到).{0,4}上限.{0,80}|今天的生成次数已经达到上限.{0,80}|今日生成次数已经达到上限.{0,80}|今天[^的]{0,20}生成次数[^的]{0,20}达到上限.{0,80}|生成次数.{0,40}达到上限.{0,80}|明日?再来.{0,80}|quota.{0,60}(exhausted|limit|unavailable).{0,60}|limit.{0,40}reached.{0,60}/i);\n        return 'ERROR:quota_exhausted:' + (quotaMatch ? quotaMatch[0] : compactBody.slice(0, 160));\n    }\n    if (/登录以解锁更多功能|登录即代表你已阅读|请输入手机号|Google登录|使用Google登录|ContinuewithGoogle/.test(compactBody)) {\n        return 'ERROR:登录弹窗：' + compactBody.slice(0, 160);\n    }\n    \n    // 检查是否还在加载/排队\n    var loading = document.querySelector('[class*=\"loading\"]') || document.querySelector('[class*=\"spinner\"]');\n    if (loading) return 'WAITING:正在生成...';\n    \n    return 'UNKNOWN';\n})()".Replace("__PORTRAIT_REFERENCE_REFUSAL__", "出于肖像保护考虑.{0,80}视频无法使用真实人物照片生成|视频无法使用真实人物照片生成|无法使用真实人物照片生成", StringComparison.Ordinal);
			string statusStr = DecodeScriptString(await cwv.ExecuteScriptAsync(javaScript));
			lastStatus = statusStr;
			List<MediaItem> list = _window.GetMediaItems().ToList();
			MediaItem mediaItem = (from m in list
				where ParallelExecutionSafetyPolicy.IsMediaForTask(m, task) || ParallelExecutionSafetyPolicy.IsMediaForTaskRelaxed(m, task)
				where string.IsNullOrWhiteSpace(m.UniqueKey) || !baselineKeys.Contains(m.UniqueKey)
				where IsPageVideoAccepted(m.Url, baselineUrls)
				orderby m.AddedTime descending
				select m).FirstOrDefault();
			if (elapsed <= 30 || elapsed % 30 == 0)
			{
				MediaItem mediaItem2 = list.OrderByDescending((MediaItem m) => m.AddedTime).FirstOrDefault();
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} wait | elapsed={elapsed + pollIntervalMs / 1000}s | status={statusStr} | media={list.Count} | videos={list.Count((MediaItem m) => m.Type == "视频")} | newVideo={mediaItem != null} | latest={mediaItem2?.UniqueKey ?? "-"}");
			}
			if (mediaItem != null)
			{
				task.MediaUrl = mediaItem.Url;
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} mediaCaptured | key={mediaItem.UniqueKey} | url={mediaItem.Url}");
				return true;
			}
			if (await ReconciliationWiring.ActivateCompletedDolaVideoAsync(cwv, cancellationToken) > 0)
			{
				await Task.Delay(2500, cancellationToken);
			}
			HashSet<string> hashSet = await ScanPageVideoUrlsAsync(cwv);
			string text = SelectFirstNonBaselineVideoUrl(hashSet, baselineUrls);
			if (!string.IsNullOrWhiteSpace(text))
			{
				task.MediaUrl = text;
				App.LogMessage("TaskScheduler.E2E", task.Id + " pageVideoCaptured | url=" + text);
				await _window.RegisterMediaItemAsync(new MediaItem
				{
					Type = "视频",
					Url = text,
					Thumbnail = "",
					AddedTime = DateTime.Now,
					UniqueKey = "vid_scan_" + Guid.NewGuid().ToString("N").Substring(0, 8),
					Vid = "",
					TaskId = task.AttemptIdentity,
					AccountId = task.AssignedAccountId,
					Platform = GetTaskPlatform(task).ToString()
				});
				return true;
			}
			if (hashSet.Count > 0)
			{
				App.LogMessage("TaskScheduler.E2E", $"{task.Id} ignoredBaselinePageVideo | count={hashSet.Count} | first={hashSet.FirstOrDefault()}");
			}
			else if (statusStr.StartsWith("SUCCESS"))
			{
				App.LogMessage("TaskScheduler.E2E", task.Id + " pageSuccessWithoutNewMedia | waiting for new video");
			}
			else if (statusStr.StartsWith("ERROR"))
			{
				task.LastError = statusStr;
				return false;
			}
		}
		await WriteReconciliationSnapshotAsync(cwv, task, lastStatus);
		task.LastError = $"ERROR:ambiguous_submit_timeout:提交已接受但结果待对账；等待超过{maxWaitSeconds / 60}分钟；lastStatus={lastStatus}";
		return false;
	}

	private async Task WriteReconciliationSnapshotAsync(CoreWebView2 cwv, VideoTask task, string lastStatus)
	{
		try
		{
			string javaScript = "\n(function() {\n    const visible = el => {\n        if (!el) return false;\n        const rect = el.getBoundingClientRect();\n        const style = window.getComputedStyle(el);\n        return rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility !== 'hidden';\n    };\n    const buttons = Array.from(document.querySelectorAll('button,[role=\"button\"],a'))\n        .filter(visible)\n        .map(el => {\n            const rect = el.getBoundingClientRect();\n            return {\n                text: (el.innerText || el.textContent || el.getAttribute('aria-label') || el.title || '').replace(/\\s+/g, ' ').trim().slice(0, 120),\n                tag: el.tagName,\n                href: el.getAttribute('href') || '',\n                cls: String(el.className || '').slice(0, 120),\n                rect: [Math.round(rect.left), Math.round(rect.top), Math.round(rect.width), Math.round(rect.height)]\n            };\n        })\n        .filter(x => x.text || x.href)\n        .slice(-80);\n    const bodyText = document.body && document.body.innerText ? document.body.innerText : '';\n    const videos = Array.from(document.querySelectorAll('video,source[src],a[href],[data-url],[data-src],[data-video-url],[data-download-url]'))\n        .map(el => el.currentSrc || el.src || el.href || el.getAttribute('data-url') || el.getAttribute('data-src') || el.getAttribute('data-video-url') || el.getAttribute('data-download-url') || '')\n        .filter(Boolean)\n        .slice(-80);\n    return JSON.stringify({\n        url: location.href,\n        title: document.title,\n        bodyTail: bodyText.slice(-5000),\n        bodyLength: bodyText.length,\n        buttons,\n        videos\n    });\n})()";
			using JsonDocument jsonDocument = JsonDocument.Parse(DecodeScriptString(await cwv.ExecuteScriptAsync(javaScript)));
			var value = new
			{
				taskId = task.Id,
				shotId = task.ShotId,
				attempt = task.Attempt,
				attemptIdentity = task.AttemptIdentity,
				accountId = task.AssignedAccountId,
				episode = task.Episode,
				promptDigest = task.PromptDigest,
				duration = task.Duration,
				ratio = task.Ratio,
				lastStatus = lastStatus,
				capturedAt = DateTime.Now,
				page = jsonDocument.RootElement
			};
			string obj = ((!string.IsNullOrWhiteSpace(task.TaskDir)) ? Path.Combine(task.TaskDir, "proof") : Path.Combine(App.AppDataDirectory, "tasks", "diagnostics", task.Id));
			Directory.CreateDirectory(obj);
			string text = Path.Combine(obj, "reconciliation_snapshot.json");
			File.WriteAllText(text, JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8);
			App.LogMessage("TaskScheduler.Reconcile", "待对账页面快照已写入: " + text);
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.ReconcileSnapshot", ex);
		}
	}

	public static bool IsPageVideoAccepted(string? videoUrl, IReadOnlySet<string> baselineUrls)
	{
		if (string.IsNullOrWhiteSpace(videoUrl))
		{
			return false;
		}
		return !baselineUrls.Contains(videoUrl);
	}

	public static string? SelectFirstNonBaselineVideoUrl(IEnumerable<string?> videoUrls, IReadOnlySet<string> baselineUrls)
	{
		return videoUrls.FirstOrDefault((string url) => IsPageVideoAccepted(url, baselineUrls));
	}

	private static string DecodeScriptString(string scriptResult)
	{
		try
		{
			return JsonSerializer.Deserialize<string>(scriptResult) ?? "";
		}
		catch
		{
			return scriptResult.Trim('"');
		}
	}

	private static bool IsTaskCanceled(VideoTask task)
	{
		if (task.Status == TaskStatus.Failed)
		{
			return string.Equals(task.LastError, "用户取消", StringComparison.Ordinal);
		}
		return false;
	}

	private static bool IsSubmitError(string result, out string error)
	{
		error = "";
		if (string.IsNullOrWhiteSpace(result))
		{
			error = "提交脚本无返回";
			return true;
		}
		if (result.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
		{
			error = result;
			return true;
		}
		try
		{
			JsonElement jsonElement = JsonSerializer.Deserialize<JsonElement>(result);
			if (jsonElement.ValueKind == JsonValueKind.Object && jsonElement.TryGetProperty("ok", out var value) && value.ValueKind == JsonValueKind.False)
			{
				error = (jsonElement.TryGetProperty("error", out var value2) ? ("ERROR:" + value2.GetString()) : "ERROR:提交脚本失败");
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	private async Task<bool> HandleFailureAsync(VideoTask task, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (!task.AutoRetry || V3ExperimentExecutionPolicy.IsV3Experiment(task))
		{
			if (ShouldHoldForPostInteractionMediaReconciliation(task))
			{
				task.FailurePhase ??= "pre_submit_failure";
				task.Status = TaskStatus.AwaitingReconciliation;
				task.CompletedTime = null;
				WriteTaskReceipt(task, success: false);
				App.LogMessage("TaskScheduler.Reconcile", $"V3任务已发生页面/参考图交互，失败前转入媒体反向对账: {task.AttemptIdentity} | phase={task.FailurePhase ?? "unknown"} | reason={JsonSafeErrorText(task.LastError)}");
				return false;
			}
			if (!task.SubmitClickedAt.HasValue && !task.SubmissionAcceptedAt.HasValue)
			{
				task.FailurePhase ??= "pre_submit_failure";
			}
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler.Experiment", $"V3实验任务单次尝试已停止: {task.AttemptIdentity} | phase={task.FailurePhase ?? "post_submit_failure"} | reason={JsonSafeErrorText(task.LastError)}");
			return false;
		}
		if (IsContentRefusalError(task.LastError))
		{
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", "任务被平台按内容拒绝，不换号重提: " + task.AttemptIdentity);
			return false;
		}
		if (ShouldEnterAwaitingReconciliation(task.LastError))
		{
			task.Status = TaskStatus.AwaitingReconciliation;
			task.CompletedTime = null;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler.Reconcile", "任务提交已接受但媒体未关联，进入待对账且禁止自动重提: " + task.Id);
			return false;
		}
		if (IsExecutionRiskSignalError(task.LastError) && !string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			ReportExecutionRisk(task.AssignedAccountId, task.LastError ?? "risk signal", TimeSpan.FromHours(6.0));
		}
		if (IsPlatformTimeoutError(task.LastError) || IsLoginUnconfirmedError(task.LastError) || IsSubmitUnconfirmedError(task.LastError))
		{
			string assignedAccountId = task.AssignedAccountId;
			if (!string.IsNullOrWhiteSpace(assignedAccountId))
			{
				SkipAccountForTask(task, assignedAccountId);
				TripAccountCircuitBreaker(assignedAccountId);
			}
			bool num = IsPlatformTimeoutError(task.LastError);
			bool browserOk = false;
			if (num)
			{
				App.LogMessage("TaskScheduler", $"⚠\ufe0f 平台超时降级: {task.Id} | 账号[{assignedAccountId}] | 尝试浏览器E2E");
				try
				{
					browserOk = await ExecuteOnBrowserAsync(task, cancellationToken);
				}
				catch (Exception ex)
				{
					App.LogException("TaskScheduler.DegradeE2E", ex);
				}
			}
			if (browserOk)
			{
				bool flag = IsDownloadedTaskReady(task);
				if (!flag)
				{
					flag = await FinalizeSuccessfulTaskAsync(task);
				}
				if (flag)
				{
					task.Status = TaskStatus.Completed;
					task.CompletedTime = DateTime.Now;
					_window.MarkTaskQuotaConsumed(task.AssignedAccountId, GetTaskPlatform(task));
					RefreshQuotaAfterCompletionAsync(task.AssignedAccountId);
					WriteTaskReceipt(task, success: true);
					RecordQuotaUsageForTask(task);
					App.LogMessage("TaskScheduler", $"✅ 任务完成(浏览器E2E降级): {task.Id} | 耗时:{(DateTime.Now - (task.StartTime ?? DateTime.Now)).TotalSeconds:F0}s");
					return true;
				}
				App.LogMessage("TaskScheduler", "❌ 浏览器E2E后处理失败: " + task.Id + " | " + task.LastError);
			}
			if (!browserOk && IsQuotaInsufficientError(task.LastError))
			{
				return await HandleQuotaExhaustionAsync(task, cancellationToken);
			}
			string nextAccountId = GetNextAccountId(task, rotateFromCurrent: true);
			if (!string.IsNullOrWhiteSpace(nextAccountId))
			{
				task.Status = TaskStatus.Retrying;
				task.AssignedAccountId = nextAccountId;
				App.LogMessage("TaskScheduler", $"⚠\ufe0f 超时/未确认降级切换账号: {task.Id} → 账号[{task.AssignedAccountId}]");
				task.LastError = null;
				await Task.Delay(RetryDelay, cancellationToken);
				return false;
			}
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", "❌ 任务最终失败(超时/未确认已耗尽账号): " + task.Id + " | 原因: " + task.LastError);
			return false;
		}
		if (IsVerificationRequiredError(task.LastError) && !string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			SkipAccountForTask(task, task.AssignedAccountId);
			string nextAccountId2 = GetNextAccountId(task, rotateFromCurrent: true);
			if (!string.IsNullOrWhiteSpace(nextAccountId2))
			{
				task.Status = TaskStatus.Retrying;
				task.AssignedAccountId = nextAccountId2;
				App.LogMessage("TaskScheduler", $"⚠\ufe0f 账号触发人机验证，切换账号重试: {task.Id} → 账号[{task.AssignedAccountId}]");
				task.LastError = null;
				await Task.Delay(RetryDelay, cancellationToken);
				return false;
			}
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", "❌ 任务最终失败: " + task.Id + " | 无可绕过验证账号 | 原因: " + task.LastError);
			return false;
		}
		if (IsLoginRequiredError(task.LastError) && !string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			SkipAccountForTask(task, task.AssignedAccountId);
			_window.SetAccountLoginState(task.AssignedAccountId, AccountLoginState.LoggedOut);
			string nextAccountId3 = GetNextAccountId(task, rotateFromCurrent: true);
			if (!string.IsNullOrWhiteSpace(nextAccountId3))
			{
				task.Status = TaskStatus.Retrying;
				task.AssignedAccountId = nextAccountId3;
				App.LogMessage("TaskScheduler", $"⚠\ufe0f 账号未登录，切换账号重试: {task.Id} → 账号[{task.AssignedAccountId}]");
				task.LastError = null;
				await Task.Delay(RetryDelay, cancellationToken);
				return false;
			}
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", "❌ 任务最终失败: " + task.Id + " | 无已登录账号 | 原因: " + task.LastError);
			return false;
		}
		if (IsQuotaInsufficientError(task.LastError))
		{
			return await HandleQuotaExhaustionAsync(task, cancellationToken);
		}
		task.CurrentRetry++;
		if (task.CurrentRetry >= task.MaxRetries)
		{
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", $"❌ 任务最终失败: {task.Id} | 重试{task.MaxRetries}次 | 原因: {task.LastError}");
		}
		else
		{
			task.Status = TaskStatus.Retrying;
			task.AssignedAccountId = GetNextAccountId(task, rotateFromCurrent: true);
			App.LogMessage("TaskScheduler", $"⚠\ufe0f 任务重试 ({task.CurrentRetry}/{task.MaxRetries}): {task.Id} → 切换到账号[{task.AssignedAccountId}]");
			task.LastError = null;
			await Task.Delay(RetryDelay, cancellationToken);
		}
		return false;
	}

	private async Task<bool> HandleQuotaExhaustionAsync(VideoTask task, CancellationToken cancellationToken)
	{
		if (!string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			SkipAccountForTask(task, task.AssignedAccountId);
			string pageText = task.LastError?.Replace("ERROR:quota_exhausted:", "", StringComparison.OrdinalIgnoreCase).Replace("ERROR:额度不足：", "", StringComparison.OrdinalIgnoreCase).Trim();
			_window.MarkAccountQuotaUnavailable(task.AssignedAccountId, GetTaskPlatform(task), pageText);
			_window.RecordQuotaUnavailableEvent(task.AssignedAccountId, GetTaskPlatform(task), task.Id, task.LastError ?? "额度不足");
		}
		string nextAccountId = GetNextAccountId(task, rotateFromCurrent: true);
		switch (ResolveQuotaFailoverAction(nextAccountId, string.IsNullOrWhiteSpace(nextAccountId) && HasEligibleAccountIgnoringLease(task)))
		{
		case QuotaFailoverAction.RotateToAvailableAccount:
			task.Status = TaskStatus.Retrying;
			task.AssignedAccountId = nextAccountId;
			task.CompletedTime = null;
			App.LogMessage("TaskScheduler", $"⚠\ufe0f 账号额度不足，切换账号重试: {task.Id} → 账号[{task.AssignedAccountId}]");
			task.LastError = null;
			SchedulePumpAfterDelayAsync(RetryDelay);
			await Task.Delay(RetryDelay, cancellationToken);
			return false;
		case QuotaFailoverAction.WaitForTemporaryLease:
			task.Status = TaskStatus.Retrying;
			task.AssignedAccountId = null;
			task.StartTime = null;
			task.CompletedTime = null;
			task.LastError = null;
			SchedulePumpAfterDelayAsync(TimeSpan.FromSeconds(5.0));
			App.LogMessage("TaskScheduler", "账号额度不足，备选账号暂被租用，任务等待重新调度: " + task.Id);
			return false;
		default:
			task.Status = TaskStatus.Failed;
			task.CompletedTime = DateTime.Now;
			WriteTaskReceipt(task, success: false);
			App.LogMessage("TaskScheduler", "❌ 任务最终失败: " + task.Id + " | 所有账号今日额度均不可用 | 原因: " + task.LastError);
			return false;
		}
	}

	public static QuotaFailoverAction ResolveQuotaFailoverAction(string? nextAccountId, bool hasEligibleAccountIgnoringLease)
	{
		if (!string.IsNullOrWhiteSpace(nextAccountId))
		{
			return QuotaFailoverAction.RotateToAvailableAccount;
		}
		if (!hasEligibleAccountIgnoringLease)
		{
			return QuotaFailoverAction.FailAllAccountsExhausted;
		}
		return QuotaFailoverAction.WaitForTemporaryLease;
	}

	private async Task<string?> SelectHealthyAccountForTaskAsync(VideoTask task, CancellationToken cancellationToken)
	{
		if (GetTaskPlatform(task) != AccountType.Dola)
		{
			return GetNextAccountId(task);
		}
		int checkedCount = 0;
		while (checkedCount < MaxAccountHealthChecksPerTask)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string? accountId = GetNextAccountId(task, rotateFromCurrent: checkedCount > 0);
			if (string.IsNullOrWhiteSpace(accountId))
			{
				break;
			}
			AccountInfo? account = _window.GetAccountsList().FirstOrDefault((AccountInfo a) => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
			if (account == null)
			{
				SkipAccountForTask(task, accountId);
				RecordAccountHealth(accountId, "profile_unreachable", "manager_account_record_missing");
				checkedCount++;
				continue;
			}
			AccountHealthCheckResult result = await CheckDolaAccountHealthAsync(account, task, cancellationToken);
			RecordAccountHealth(accountId, result.Status, result.Reason);
			App.LogMessage("TaskScheduler.AccountHealth", $"{task.Id} account={accountId} status={result.Status} url={result.Url} reason={JsonSafeErrorText(result.Reason, 500)}");
			if (result.Healthy)
			{
				task.LastError = null;
				return accountId;
			}
			if (string.Equals(result.Status, "login_expired", StringComparison.OrdinalIgnoreCase))
			{
				_window.SetAccountLoginState(accountId, AccountLoginState.LoggedOut);
			}
			SkipAccountForTask(task, accountId);
			checkedCount++;
		}
		App.LogMessage("TaskScheduler.AccountHealth", $"{task.Id} account_pool_temporarily_exhausted after {checkedCount} checks");
		return null;
	}

	private async Task<AccountHealthCheckResult> CheckDolaAccountHealthAsync(AccountInfo account, VideoTask task, CancellationToken cancellationToken)
	{
		try
		{
			var switchTask = await _window.Dispatcher.InvokeAsync(async delegate
			{
				await _window.SwitchAccountAsync(account);
				return true;
			});
			await switchTask;
			cancellationToken.ThrowIfCancellationRequested();
			if (!_window.TryGetSessionCoreWebView2(account.Id, out CoreWebView2 cwv) || cwv == null)
			{
				return new AccountHealthCheckResult(false, "profile_unreachable", "CoreWebView2 session unavailable after SwitchAccountAsync");
			}
			await WaitForPageReadyAsync(cwv, 12000);
			DolaAccountHealthPage first = await QueryDolaAccountHealthPageAsync(cwv);
			AccountHealthCheckResult firstStatus = ClassifyDolaAccountHealthPage(first, requireUploadControl: false);
			if (!firstStatus.Healthy)
			{
				return firstStatus;
			}
			string? previousAssignedAccountId = task.AssignedAccountId;
			bool temporaryAssignedAccount = string.IsNullOrWhiteSpace(previousAssignedAccountId);
			if (temporaryAssignedAccount)
			{
				task.AssignedAccountId = account.Id;
			}
			string configTrace;
			try
			{
				configTrace = await ConfigureGenerationOptionsAsync(cwv, task);
			}
			finally
			{
				if (temporaryAssignedAccount)
				{
					task.AssignedAccountId = previousAssignedAccountId;
				}
			}
			bool settingsReadyDuringPreflight = !configTrace.Contains("ERROR:", StringComparison.OrdinalIgnoreCase);
			await Task.Delay(AccountHealthStableObservation, cancellationToken);
			if (!_window.TryGetSessionCoreWebView2(account.Id, out CoreWebView2 cwvAfter) || cwvAfter == null)
			{
				return new AccountHealthCheckResult(false, "unstable_session", "session disappeared during stability observation", first.Url, configTrace);
			}
			DolaAccountHealthPage second = await QueryDolaAccountHealthPageAsync(cwvAfter);
			AccountHealthCheckResult secondStatus = ClassifyDolaAccountHealthPage(second, requireUploadControl: true);
			if (!secondStatus.Healthy)
			{
				return new AccountHealthCheckResult(false, secondStatus.Status, "session became unhealthy after settings check: " + secondStatus.Reason, second.Url, configTrace);
			}
			if (!IsDolaChatUrl(second.Url) || !string.Equals(NormalizeUrlForHealth(first.Url), NormalizeUrlForHealth(second.Url), StringComparison.OrdinalIgnoreCase))
			{
				return new AccountHealthCheckResult(false, "unstable_session", $"page changed during stability observation: {first.Url} -> {second.Url}", second.Url, configTrace);
			}
			string reason = settingsReadyDuringPreflight
				? "chat/input/upload/video_settings/ratio_readback_ok"
				: "chat/input/upload_ok;video_settings_deferred_until_post_upload:" + JsonSafeErrorText(configTrace, 500);
			return new AccountHealthCheckResult(true, "healthy", reason, second.Url, configTrace);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new AccountHealthCheckResult(false, "profile_unreachable", ex.Message);
		}
	}

	private static AccountHealthCheckResult ClassifyDolaAccountHealthPage(DolaAccountHealthPage page, bool requireUploadControl)
	{
		string url = page.Url ?? "";
		string body = (page.Body ?? "") + " " + (page.Title ?? "");
		if (page.LoginPage || IsKnownLoginUrl(url) || Regex.IsMatch(body, "登录|登入|Sign\\s*in|Log\\s*in|Continue\\s+with\\s+Google|Google\\s+Account|账号登录|验证码|verify", RegexOptions.IgnoreCase))
		{
			return new AccountHealthCheckResult(false, "login_expired", "page is login or verification surface", url);
		}
		if (page.RegionRestricted || Regex.IsMatch(body, "region[-\\s]?restricted|not\\s+available\\s+in\\s+your\\s+region|区域限制|地区限制|所在地区|无法在当前地区", RegexOptions.IgnoreCase))
		{
			return new AccountHealthCheckResult(false, "region_restricted", "page shows region restriction", url);
		}
		if (!IsDolaChatUrl(url))
		{
			return new AccountHealthCheckResult(false, "unstable_session", "not on DOLA chat page: " + url, url);
		}
		if (!page.InputVisible)
		{
			return new AccountHealthCheckResult(false, "controls_missing", "chat input area not visible", url);
		}
		if (requireUploadControl && !page.UploadVisible)
		{
			return new AccountHealthCheckResult(false, "controls_missing", "reference upload control not visible", url);
		}
		if (requireUploadControl && !page.VideoEntryVisible)
		{
			return new AccountHealthCheckResult(false, "controls_missing", "video generation settings entry not visible", url);
		}
		return new AccountHealthCheckResult(true, "healthy", "page controls visible", url);
	}

	private static bool IsKnownLoginUrl(string? url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return false;
		}
		return url.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase)
			|| url.Contains("/login", StringComparison.OrdinalIgnoreCase)
			|| url.Contains("/signin", StringComparison.OrdinalIgnoreCase)
			|| url.Contains("oauth", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsDolaChatUrl(string? url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return false;
		}
		return Regex.IsMatch(url, "^https://www\\.dola\\.com/chat/?", RegexOptions.IgnoreCase)
			|| Regex.IsMatch(url, "^https://dola\\.com/chat/?", RegexOptions.IgnoreCase);
	}

	private static string NormalizeUrlForHealth(string? url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return "";
		}
		int hashIndex = url.IndexOf('#');
		if (hashIndex >= 0)
		{
			url = url.Substring(0, hashIndex);
		}
		return url.TrimEnd('/');
	}

	private static async Task<DolaAccountHealthPage> QueryDolaAccountHealthPageAsync(CoreWebView2 cwv)
	{
		string raw = await ExecuteJsonStringAsync(cwv, @"
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0
            && style.display !== 'none'
            && style.visibility !== 'hidden'
            && style.pointerEvents !== 'none';
    };
    const automationOverlay = el => !!(el && el.closest('#dola-media-panel,.watermark-toggle'));
    const textOf = el => ((el && (el.innerText || el.textContent || el.getAttribute('aria-label') || el.title || '')) || '').trim();
    const norm = text => (text || '').replace(/\s+/g, '').toLowerCase();
    const body = document.body ? (document.body.innerText || document.body.textContent || '') : '';
    const inputs = Array.from(document.querySelectorAll('[contenteditable=""true""], textarea, input[type=""text""]'))
        .filter(el => visible(el) && !automationOverlay(el) && !el.disabled && !el.readOnly);
    const uploadNodes = Array.from(document.querySelectorAll('input[type=""file""], button, [role=""button""], label, [aria-label], [data-testid], [data-input-engine-actionbar-control-key]'))
        .filter(el => visible(el) && !automationOverlay(el))
        .filter(el => {
            const text = norm(textOf(el));
            const key = norm(el.getAttribute('data-input-engine-actionbar-control-key') || '');
            const accept = norm(el.getAttribute('accept') || '');
            return el.matches('input[type=""file""]')
                || accept.includes('image')
                || key.includes('image')
                || key.includes('reference')
                || text.includes('参考图')
                || text.includes('上传')
                || text.includes('upload')
                || text.includes('referenceimage');
        });
    const videoNodes = Array.from(document.querySelectorAll('[data-input-engine-actionbar-control-key], button, [role=""button""], [aria-label], [data-testid]'))
        .filter(el => visible(el) && !automationOverlay(el))
        .filter(el => {
            const text = norm(textOf(el));
            const key = norm(el.getAttribute('data-input-engine-actionbar-control-key') || '');
            return key === 'video-ratio'
                || key === 'video-duration'
                || key.includes('video')
                || text.includes('视频生成')
                || text.includes('videogeneration')
                || text.includes('seedance')
                || text.includes('16:9')
                || text.includes('比例');
        });
    const loginPage = /accounts\.google\.com|\/login|\/signin|oauth/i.test(location.href)
        || /登录|登入|sign\s*in|log\s*in|continue\s+with\s+google|google\s+account|验证码|verify/i.test(body);
    const regionRestricted = /region[-\s]?restricted|not\s+available\s+in\s+your\s+region|区域限制|地区限制|所在地区|无法在当前地区/i.test(body);
    return JSON.stringify({
        url: location.href,
        title: document.title || '',
        body: body.slice(0, 4000),
        inputVisible: inputs.length > 0,
        uploadVisible: uploadNodes.length > 0,
        videoEntryVisible: videoNodes.length > 0,
        regionRestricted,
        loginPage
    });
})()");
		try
		{
			return JsonSerializer.Deserialize<DolaAccountHealthPage>(raw, JsonOptions) ?? new DolaAccountHealthPage { Url = cwv.Source ?? "", Body = raw };
		}
		catch
		{
			return new DolaAccountHealthPage { Url = cwv.Source ?? "", Body = raw };
		}
	}

	private bool IsAccountHealthCooldownOpen(string accountId)
	{
		lock (_accountHealthGate)
		{
			return _accountHealthByAccount.TryGetValue(accountId, out AccountHealthState state)
				&& state.CooldownUntil.HasValue
				&& state.CooldownUntil.Value > DateTime.Now;
		}
	}

	private void RecordAccountHealth(string accountId, string healthStatus, string failureReason)
	{
		if (string.IsNullOrWhiteSpace(accountId))
		{
			return;
		}
		DateTime now = DateTime.Now;
		AccountHealthState state;
		lock (_accountHealthGate)
		{
			_accountHealthByAccount.TryGetValue(accountId, out AccountHealthState? prior);
			int consecutiveFailures = string.Equals(healthStatus, "healthy", StringComparison.OrdinalIgnoreCase) ? 0 : ((prior?.ConsecutiveFailures ?? 0) + 1);
			state = new AccountHealthState
			{
				AccountId = accountId,
				HealthStatus = healthStatus,
				CheckedAt = now,
				FailureReason = JsonSafeErrorText(failureReason, 1200),
				ConsecutiveFailures = consecutiveFailures,
				CooldownUntil = ResolveAccountHealthCooldown(healthStatus, consecutiveFailures, now)
			};
			_accountHealthByAccount[accountId] = state;
		}
		PersistAccountHealthLedger();
	}

	private static DateTime? ResolveAccountHealthCooldown(string healthStatus, int consecutiveFailures, DateTime now)
	{
		if (string.Equals(healthStatus, "healthy", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		return healthStatus switch
		{
			"login_expired" => now + AccountHealthLoginCooldown, 
			"region_restricted" => now + AccountHealthRegionCooldown, 
			"profile_unreachable" => now + AccountHealthShortCooldown, 
			"controls_missing" => now + AccountHealthShortCooldown, 
			"unstable_session" => now + TimeSpan.FromMinutes(consecutiveFailures >= 3 ? 15.0 : 3.0), 
			_ => now + AccountHealthShortCooldown, 
		};
	}

	private void PersistAccountHealthLedger()
	{
		try
		{
			List<object> records;
			lock (_accountHealthGate)
			{
				records = _accountHealthByAccount.Values
					.OrderBy((AccountHealthState s) => s.AccountId, StringComparer.OrdinalIgnoreCase)
					.Select((AccountHealthState s) => new
					{
						account_id = s.AccountId,
						health_status = s.HealthStatus,
						checked_at = s.CheckedAt,
						failure_reason = s.FailureReason,
						consecutive_failures = s.ConsecutiveFailures,
						cooldown_until = s.CooldownUntil
					})
					.Cast<object>()
					.ToList();
			}
			string path = Path.Combine(App.AppDataDirectory, "account-health.json");
			File.WriteAllText(path, JsonSerializer.Serialize(records, JsonOptions), Encoding.UTF8);
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.AccountHealth.Persist", ex);
		}
	}

	private string? GetNextAccountId(VideoTask task, bool rotateFromCurrent = false)
	{
		HashSet<string> skippedAccountsForTask = GetSkippedAccountsForTask(task);
		List<AccountInfo> eligibleAccounts = GetEligibleAccounts(task, requireLeaseAvailable: true);
		if (eligibleAccounts.Count == 0)
		{
			LogNoAvailableAccountDiagnostics(task, GetTaskPlatform(task), skippedAccountsForTask);
			return null;
		}
		if (!rotateFromCurrent && !string.IsNullOrWhiteSpace(task.AssignedAccountId) && eligibleAccounts.Any((AccountInfo a) => a.Id == task.AssignedAccountId))
		{
			return task.AssignedAccountId;
		}
		if (rotateFromCurrent && !string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			int num = eligibleAccounts.FindIndex((AccountInfo a) => a.Id == task.AssignedAccountId);
			if (num >= 0)
			{
				_currentAccountIndex = num;
			}
			else
			{
				_currentAccountIndex = -1;
			}
		}
		_currentAccountIndex = (_currentAccountIndex + 1) % eligibleAccounts.Count;
		return eligibleAccounts[_currentAccountIndex].Id;
	}

	private bool HasEligibleAccountIgnoringLease(VideoTask task)
	{
		return GetEligibleAccounts(task, requireLeaseAvailable: false).Count > 0;
	}

	private List<AccountInfo> GetEligibleAccounts(VideoTask task, bool requireLeaseAvailable)
	{
		AccountType platform = GetTaskPlatform(task);
		HashSet<string> skippedAccounts = GetSkippedAccountsForTask(task);
		int requiredQuotaUnits = RequiredQuotaUnitsForDuration(task.Duration);
		return (from a in _window.GetAccountsList()
			where IsAccountAvailableForTask(a, platform, _window.GetQuotaLedger(), requiredQuotaUnits)
			where HasUnreservedQuota(a, platform, requiredQuotaUnits)
			where !skippedAccounts.Contains(a.Id)
			where !IsAccountCircuitOpen(a.Id)
			where !IsAccountHealthCooldownOpen(a.Id)
			where !_executionRisk.IsAccountQuarantined(a.Id)
			where !requireLeaseAvailable || _accountLeases.IsAvailable(a.Id)
			select a).ToList();
	}

	private void ReportExecutionRisk(string accountId, string reason, TimeSpan cooldown)
	{
		_executionRisk.ReportAccountFailure(accountId, reason, cooldown);
		_window.PersistTaskExecutionState();
		App.LogMessage("TaskScheduler.Risk", $"执行风险触发，已降为并发1并隔离账号 | account={accountId} | cooldown={cooldown.TotalMinutes:F0}m");
	}

	public bool QualifyConcurrency(int concurrency, string evidence)
	{
		if (!_executionRisk.QualifyConcurrency(concurrency, evidence))
		{
			return false;
		}
		_window.GetTaskExecutionConfig().MaxConcurrency = Math.Clamp(concurrency, 1, 12);
		MaxConcurrentTasks = _window.GetTaskExecutionConfig().EffectiveMaxConcurrency;
		_window.PersistTaskExecutionState();
		return true;
	}

	private HashSet<string> GetSkippedAccountsForTask(VideoTask task)
	{
		if (!_skippedAccountsByTask.TryGetValue(task.AttemptIdentity, out HashSet<string> value))
		{
			return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}
		return value;
	}

	private void SkipAccountForTask(VideoTask task, string accountId)
	{
		if (!_skippedAccountsByTask.TryGetValue(task.AttemptIdentity, out HashSet<string> value))
		{
			value = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			_skippedAccountsByTask[task.AttemptIdentity] = value;
		}
		value.Add(accountId);
	}

	private void LogNoAvailableAccountDiagnostics(VideoTask task, AccountType platform, HashSet<string> skippedAccounts)
	{
		List<string> values = (from a in _window.GetAccountsList()
			select $"{a.Id}|type={a.Type}|online={a.IsOnline}|quota={a.PlatformRemainingQuota}|skipped={skippedAccounts.Contains(a.Id)}").ToList();
		App.LogMessage("TaskScheduler.Accounts", $"{task.Id} 没有可用账号 | platform={platform} | skipped={skippedAccounts.Count} | accounts={string.Join("; ", values)}");
	}

	public static bool IsAccountAvailableForTask(AccountInfo account, AccountType platform, QuotaLedger? ledger = null, int requiredQuotaUnits = 1)
	{
		if (account.Type != platform || account.LoginState != AccountLoginState.LoggedIn)
		{
			return false;
		}
		requiredQuotaUnits = Math.Max(1, requiredQuotaUnits);
		if (platform != AccountType.Dola || ledger == null)
		{
			if (account.PlatformRemainingQuota >= 0)
			{
				return account.PlatformRemainingQuota >= requiredQuotaUnits;
			}
			return true;
		}
		int num = ledger.ResolveEffectiveRemaining(account.Id, account.PlatformRemainingQuota);
		if (num >= 0)
		{
			return num >= requiredQuotaUnits;
		}
		return true;
	}

	private static int RequiredQuotaUnitsForDuration(string? duration)
	{
		if (!double.TryParse((duration ?? "10").Trim().TrimEnd('s', 'S'), out var result) || result <= 0.0)
		{
			result = 10.0;
		}
		return Math.Max(1, (int)Math.Ceiling(result / 5.0));
	}

	private bool HasUnreservedQuota(AccountInfo account, AccountType platform, int requiredQuotaUnits)
	{
		if (platform != AccountType.Dola)
		{
			return true;
		}
		int remaining = _window.GetQuotaLedger().ResolveEffectiveRemaining(account.Id, account.PlatformRemainingQuota);
		if (remaining < 0)
		{
			return true;
		}
		lock (_executionGate)
		{
			_reservedQuotaUnitsByAccount.TryGetValue(account.Id, out int reserved);
			return remaining - reserved >= requiredQuotaUnits;
		}
	}

	private bool TryReserveQuotaForAttempt(VideoTask task, string accountId)
	{
		if (GetTaskPlatform(task) != AccountType.Dola || string.IsNullOrWhiteSpace(accountId))
		{
			return true;
		}
		int requiredQuotaUnits = RequiredQuotaUnitsForDuration(task.Duration);
		AccountInfo? account = _window.GetAccountsList().FirstOrDefault((a) => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
		if (account == null || !HasUnreservedQuota(account, AccountType.Dola, requiredQuotaUnits))
		{
			return false;
		}
		lock (_executionGate)
		{
			if (_quotaReservationsByAttempt.ContainsKey(task.AttemptIdentity))
			{
				return true;
			}
			_reservedQuotaUnitsByAccount.TryGetValue(accountId, out int reserved);
			int remaining = _window.GetQuotaLedger().ResolveEffectiveRemaining(account.Id, account.PlatformRemainingQuota);
			if (remaining >= 0 && remaining - reserved < requiredQuotaUnits)
			{
				return false;
			}
			_quotaReservationsByAttempt[task.AttemptIdentity] = (accountId, requiredQuotaUnits);
			_reservedQuotaUnitsByAccount[accountId] = reserved + requiredQuotaUnits;
		}
		App.LogMessage("TaskScheduler.QuotaReserve", $"reserved {requiredQuotaUnits} units | account={accountId} | attempt={task.AttemptIdentity}");
		return true;
	}

	private void ReleaseQuotaReservationForAttempt(string attemptIdentity)
	{
		if (string.IsNullOrWhiteSpace(attemptIdentity))
		{
			return;
		}
		lock (_executionGate)
		{
			if (!_quotaReservationsByAttempt.TryGetValue(attemptIdentity, out var reservation))
			{
				return;
			}
			_quotaReservationsByAttempt.Remove(attemptIdentity);
			_reservedQuotaUnitsByAccount.TryGetValue(reservation.accountId, out int reserved);
			int remainingReserved = Math.Max(0, reserved - reservation.units);
			if (remainingReserved == 0)
			{
				_reservedQuotaUnitsByAccount.Remove(reservation.accountId);
			}
			else
			{
				_reservedQuotaUnitsByAccount[reservation.accountId] = remainingReserved;
			}
		}
		App.LogMessage("TaskScheduler.QuotaReserve", "released reservation | attempt=" + attemptIdentity);
	}

	public int GetReservedQuotaUnitsForAttempt(string attemptIdentity)
	{
		if (string.IsNullOrWhiteSpace(attemptIdentity)) return 0;
		lock (_executionGate)
		{
			if (_quotaReservationsByAttempt.TryGetValue(attemptIdentity, out var reservation))
				return reservation.units;
			return 0;
		}
	}

	/// <summary>
	/// [P0-5] 在任务刚入队时(SubmitTaskAsync dispatcher 上下文)预占额度,使得 SubmitTask
	/// 响应能立刻给出真实的 quotaReserved/quotaRemainingAfter,而不是等 dispatcher pump 后才
	/// 看到 reservation。如果预占失败(Pending 任务无账户、quota 用尽等),静默返回 false,
	/// 让 ExecuteInternalAsync 自行处理 retry。
	/// </summary>
	public bool TryReserveQuotaForPendingTask(VideoTask task)
	{
		if (task == null) return false;
		if (string.IsNullOrWhiteSpace(task.AssignedAccountId)) return false;
		if (GetTaskPlatform(task) != AccountType.Dola) return false;
		// 已预占则幂等返回 true
		lock (_executionGate)
		{
			if (_quotaReservationsByAttempt.ContainsKey(task.AttemptIdentity)) return true;
		}
		return TryReserveQuotaForAttempt(task, task.AssignedAccountId);
	}

	public bool TryGetLatestRatioReadback(string accountId, out RatioReadbackRecord record)
	{
		record = default;
		if (string.IsNullOrWhiteSpace(accountId)) return false;
		lock (_ratioReadbackGate)
		{
			if (_ratioReadbackByAccount.TryGetValue(accountId, out var stored))
			{
				record = stored;
				return true;
			}
		}
		return false;
	}

	public void RecordRatioReadback(string accountId, string attemptIdentity, string readback, string proofStep)
	{
		if (string.IsNullOrWhiteSpace(accountId)) return;
		var record = new RatioReadbackRecord
		{
			TaskAttemptIdentity = attemptIdentity ?? "",
			Readback = readback ?? "",
			ProofStep = proofStep ?? "",
			RecordedAt = DateTime.Now
		};
		lock (_ratioReadbackGate)
		{
			_ratioReadbackByAccount[accountId] = record;
		}
	}

	public sealed class RatioReadbackRecord
	{
		public string TaskAttemptIdentity { get; init; } = "";
		public string Readback { get; init; } = "";
		public string ProofStep { get; init; } = "";
		public DateTime RecordedAt { get; init; }
	}

	private bool IsAccountCircuitOpen(string? accountId)
	{
		if (string.IsNullOrWhiteSpace(accountId))
		{
			return false;
		}
		if (!_accountCb.TryGetValue(accountId, out AccountCircuitState value))
		{
			return false;
		}
		return DateTime.Now < value.CooldownUntil;
	}

	private void TripAccountCircuitBreaker(string accountId)
	{
		if (!string.IsNullOrWhiteSpace(accountId))
		{
			if (!_accountCb.TryGetValue(accountId, out AccountCircuitState value))
			{
				value = new AccountCircuitState();
				_accountCb[accountId] = value;
			}
			value.Attempts++;
			value.CooldownUntil = DateTime.Now + AccountCircuitCooldown;
			App.LogMessage("TaskScheduler.CircuitBreaker", $"账号熔断: {accountId} | attempts={value.Attempts} | cooldownUntil={value.CooldownUntil:HH:mm:ss}");
		}
	}

	private void RecordQuotaUsageForTask(VideoTask task)
	{
		try
		{
			AccountInfo accountInfo = _window.GetAccountsList().FirstOrDefault((AccountInfo a) => a.Id == task.AssignedAccountId);
			if (accountInfo != null)
			{
				accountInfo.LastSuccessfulTaskAt = DateTime.Now;
				_window.GetQuotaUsageManager().RecordUsage(task.AssignedAccountId, accountInfo.Name, task.Platform, task.Id, "生成视频: " + task.Prompt?.Substring(0, Math.Min(30, task.Prompt?.Length ?? 0)) + "...");
				if (accountInfo.Type == AccountType.Dola)
				{
					_window.GetQuotaLedger().RecordGeneration(task.AssignedAccountId, task.AttemptIdentity);
				}
			}
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.QuotaUsage", ex);
		}
	}

	public static bool IsQuotaInsufficientError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("quota_exhausted", StringComparison.OrdinalIgnoreCase) && !error.Contains("ERROR:quota_exhausted:", StringComparison.OrdinalIgnoreCase) && !error.Contains("额度不足", StringComparison.OrdinalIgnoreCase) && !error.Contains("已用完", StringComparison.OrdinalIgnoreCase) && !error.Contains("无法生成该视频", StringComparison.OrdinalIgnoreCase) && !error.Contains("次数已达上限", StringComparison.OrdinalIgnoreCase) && !error.Contains("次数达到上限", StringComparison.OrdinalIgnoreCase) && !error.Contains("次数已经达到上限", StringComparison.OrdinalIgnoreCase) && !error.Contains("额度达到上限", StringComparison.OrdinalIgnoreCase) && !error.Contains("配额达到上限", StringComparison.OrdinalIgnoreCase) && !error.Contains("明天再来", StringComparison.OrdinalIgnoreCase) && !error.Contains("insufficient quota", StringComparison.OrdinalIgnoreCase) && !error.Contains("quota exceeded", StringComparison.OrdinalIgnoreCase) && !error.Contains("quota limit", StringComparison.OrdinalIgnoreCase) && !error.Contains("limit reached", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("generation limit", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsLoginRequiredError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("未登录", StringComparison.OrdinalIgnoreCase) && !error.Contains("登录弹窗", StringComparison.OrdinalIgnoreCase) && !error.Contains("请登录", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("login", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsExplicitLoginFailureState(string? stateJson)
	{
		if (string.IsNullOrWhiteSpace(stateJson))
		{
			return false;
		}
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(stateJson);
			JsonElement rootElement = jsonDocument.RootElement;
			return ReadBoolean(rootElement, "loggedOut") || ReadBoolean(rootElement, "loginModal") || ReadBoolean(rootElement, "hasGoogleLoginButton");
		}
		catch (JsonException)
		{
			return false;
		}
	}

	private static bool ReadBoolean(JsonElement root, string propertyName)
	{
		if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(propertyName, out var value))
		{
			return value.ValueKind == JsonValueKind.True;
		}
		return false;
	}

	public static bool IsContentRefusalError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("ERROR:content_refused:", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("ERROR:内容被拒绝：", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsPlatformTimeoutError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("ERROR:platform_timeout:", StringComparison.OrdinalIgnoreCase) && !error.Contains("平台超时", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("platform timeout", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsLoginUnconfirmedError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("登录状态未确认", StringComparison.OrdinalIgnoreCase) && !error.Contains("确认会话", StringComparison.OrdinalIgnoreCase) && !error.Contains("登录未确认", StringComparison.OrdinalIgnoreCase) && !error.Contains("会话未确认", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("未确认会话", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsSubmitUnconfirmedError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("ERROR:submit_unconfirmed:", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("提交未确认", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsAmbiguousSubmitTimeoutError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("ERROR:ambiguous_submit_timeout:", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("提交已接受但结果待对账", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool ShouldEnterAwaitingReconciliation(string? error)
	{
		if (IsAmbiguousSubmitTimeoutError(error))
		{
			return !IsQuotaInsufficientError(error);
		}
		return false;
	}

	private static bool ShouldHoldForPostInteractionMediaReconciliation(VideoTask task)
	{
		if (GetTaskPlatform(task) != AccountType.Dola)
		{
			return false;
		}
		if (string.IsNullOrWhiteSpace(task.AssignedAccountId))
		{
			return false;
		}
		if (task.Status == TaskStatus.AwaitingReconciliation || task.Status == TaskStatus.Completed)
		{
			return false;
		}
		if (task.UploadValidationOnly)
		{
			return false;
		}
		bool interacted = task.SubmitClickedAt.HasValue
			|| task.SubmissionAcceptedAt.HasValue
			|| task.ReferenceImagePaths.Count > 0
			|| !string.IsNullOrWhiteSpace(task.PromptPath)
			|| !string.IsNullOrWhiteSpace(task.Prompt);
		if (!interacted)
		{
			return false;
		}
		string error = task.LastError ?? "";
		return task.SubmitClickedAt.HasValue
			|| task.SubmissionAcceptedAt.HasValue
			|| error.Contains("manager_dola_spec_control_readback_failed", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("pre_submit_failure", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("reference_upload", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("prompt", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("提交", StringComparison.OrdinalIgnoreCase)
			|| error.Contains("submit", StringComparison.OrdinalIgnoreCase);
	}

	public static bool IsVerificationRequiredError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!error.Contains("人机验证", StringComparison.OrdinalIgnoreCase) && !error.Contains("验证码", StringComparison.OrdinalIgnoreCase) && !error.Contains("安全验证", StringComparison.OrdinalIgnoreCase) && !error.Contains("verifycenter", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("captcha", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static bool IsExecutionRiskSignalError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error))
		{
			return false;
		}
		if (!IsVerificationRequiredError(error) && !IsLoginRequiredError(error) && !error.Contains("too many requests", StringComparison.OrdinalIgnoreCase) && !error.Contains("rate limit", StringComparison.OrdinalIgnoreCase) && !error.Contains("duplicate submit", StringComparison.OrdinalIgnoreCase) && !error.Contains("提交重复", StringComparison.OrdinalIgnoreCase))
		{
			return error.Contains("重复提交", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static AccountType GetTaskPlatform(VideoTask task)
	{
		if (!task.Platform.Equals("DOLA", StringComparison.OrdinalIgnoreCase))
		{
			return AccountType.Doubao;
		}
		return AccountType.Dola;
	}

	private static string GetHomeUrlForPlatform(AccountType platform)
	{
		if (platform != AccountType.Dola)
		{
			return "https://www.doubao.com/chat/";
		}
		return "https://www.dola.com/chat/";
	}

	private static bool IsUrlForPlatform(string? url, AccountType platform)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return false;
		}
		if (platform != AccountType.Dola)
		{
			return url.Contains("doubao.com", StringComparison.OrdinalIgnoreCase);
		}
		return url.Contains("dola.com", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsTaskStartUrl(string? url, AccountType platform)
	{
		if (!IsUrlForPlatform(url, platform))
		{
			return false;
		}
		if (string.IsNullOrWhiteSpace(url))
		{
			return false;
		}
		string text = url.TrimEnd('/');
		if (platform != AccountType.Dola)
		{
			return text.Equals("https://www.doubao.com/chat", StringComparison.OrdinalIgnoreCase);
		}
		return text.Equals("https://www.dola.com/chat", StringComparison.OrdinalIgnoreCase);
	}

	private static async Task<string?> ScanPageVideoUrlAsync(CoreWebView2 cwv)
	{
		return (await ScanPageVideoUrlsAsync(cwv)).FirstOrDefault();
	}

	private static async Task<HashSet<string>> ScanPageVideoUrlsAsync(CoreWebView2 cwv)
	{
		string javaScript = "\n(function() {\n    const found = [];\n    const add = (raw, source) => {\n        if (!raw) return;\n        let url = String(raw).trim();\n        if (!url) return;\n        if (/^blob:/i.test(url)) {\n            if (/^(video|video-source)$/i.test(String(source || '')))\n                found.push({ url, source });\n            return;\n        }\n        let parsed;\n        try { parsed = new URL(url, location.href); url = parsed.href; } catch (_) { return; }\n        if (!/^https?:\\/\\//i.test(url)) return;\n        const path = parsed.pathname.toLowerCase();\n        const host = parsed.hostname.toLowerCase();\n        if ((host.endsWith('dola.com') || host.endsWith('doubao.com')) && path.startsWith('/chat')) return;\n        if (/config|\\.js([?#]|$)|\\.css([?#]|$)|\\.json([?#]|$)|\\.webp([?#]|$)|\\.png([?#]|$)|\\.jpe?g([?#]|$)/i.test(url)) return;\n        const directVideo = /\\.(mp4|mov|m4v)([?#]|$)/i.test(url)\n            || /\\/video\\/|mime_type=video|video_mp4|type=video|format=mp4|video_gen/i.test(url);\n        const fromDom = source !== 'performance';\n        const likelyVideoHost = /videoweb|volcvideo|vod/i.test(host);\n        if (!directVideo && !(fromDom && likelyVideoHost)) return;\n        found.push({ url, source });\n    };\n    const roots = [document];\n    for (let i = 0; i < roots.length; i++) {\n        roots[i].querySelectorAll('*').forEach(el => {\n            if (el.shadowRoot && !roots.includes(el.shadowRoot)) roots.push(el.shadowRoot);\n        });\n    }\n    roots.forEach(root => {\n        root.querySelectorAll('video').forEach(v => {\n            add(v.currentSrc || v.src, 'video');\n            v.querySelectorAll('source[src]').forEach(s => add(s.src, 'video-source'));\n        });\n        root.querySelectorAll('source[src],a[href],[data-url],[data-src],[data-video-url],[data-download-url]').forEach(el => {\n            add(\n                el.getAttribute('src')\n                || el.getAttribute('href')\n                || el.getAttribute('data-url')\n                || el.getAttribute('data-src')\n                || el.getAttribute('data-video-url')\n                || el.getAttribute('data-download-url'),\n                el.tagName\n            );\n        });\n    });\n    if (window.performance && typeof performance.getEntriesByType === 'function') {\n        performance.getEntriesByType('resource').forEach(entry => add(entry.name, 'performance'));\n    }\n    const unique = [];\n    const seen = new Set();\n    for (const item of found) {\n        if (seen.has(item.url)) continue;\n        seen.add(item.url);\n        unique.push(item);\n    }\n    return JSON.stringify({ url: unique[0]?.url || '', urls: unique.map(item => item.url), count: unique.length, sample: unique.slice(0, 5) });\n})()";
		HashSet<string> urls = new HashSet<string>(StringComparer.Ordinal);
		try
		{
			string text = DecodeScriptString(await cwv.ExecuteScriptAsync(javaScript));
			if (string.IsNullOrWhiteSpace(text))
			{
				return urls;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(text);
			JsonElement rootElement = jsonDocument.RootElement;
			JsonElement value2;
			if (rootElement.TryGetProperty("urls", out var value) && value.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item in value.EnumerateArray())
				{
					if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
					{
						urls.Add(item.GetString());
					}
				}
			}
			else if (rootElement.TryGetProperty("url", out value2) && value2.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value2.GetString()))
			{
				urls.Add(value2.GetString());
			}
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.ScanPageVideo", ex);
		}
		return urls;
	}

	private async Task<bool> FinalizeSuccessfulTaskAsync(VideoTask task, CoreWebView2? cwv = null)
	{
		if (string.IsNullOrWhiteSpace(task.MediaUrl))
		{
			task.LastError = "生成完成但未捕获视频URL";
			return false;
		}
		try
		{
			string outputPath = ResolveOutputPath(task);
			DownloadResult downloadResult = ((!IsBlobUrl(task.MediaUrl)) ? (await DownloadHelper.DownloadVideoToFileAsync(task.MediaUrl, outputPath, _window.IsWatermarkRemovalEnabled())) : (await DownloadBlobVideoToFileAsync(cwv, task.MediaUrl, outputPath, _window.IsWatermarkRemovalEnabled(), GetTaskPlatform(task).ToString())));
			DownloadResult downloadResult2 = downloadResult;
			if (!downloadResult2.Success)
			{
				task.LastError = downloadResult2.ErrorMessage ?? "视频下载失败";
				return false;
			}
			VideoFileValidator.ProbeResult probeResult = VideoFileValidator.ValidateForTask(outputPath, task.Duration, task.Ratio, VideoValidationMode.StrictProduction);
			if (!probeResult.Valid)
			{
				task.LastError = "strict_video_validation_failed:" + probeResult.Reason;
				try
				{
					File.Delete(outputPath);
				}
				catch (Exception ex)
				{
					App.LogException("TaskScheduler.DeleteInvalidMp4", ex);
				}
				task.LastError = "下载结果不是有效 MP4：" + task.MediaUrl;
				task.LastError = "strict_video_validation_failed:" + probeResult.Reason;
				return false;
			}
			task.DownloadedPath = outputPath;
			await _window.RegisterMediaItemAsync(new MediaItem
			{
				Type = "视频",
				Url = task.MediaUrl,
				Thumbnail = "",
				AddedTime = DateTime.Now,
				DownloadedTime = DateTime.Now,
				LocalPath = outputPath,
				FileSize = downloadResult2.FileSize,
				Status = (downloadResult2.IsWatermarkRemoved ? DownloadStatus.WatermarkRemoved : DownloadStatus.Completed),
				IsWatermarkRemoved = downloadResult2.IsWatermarkRemoved,
				CleanPath = (downloadResult2.IsWatermarkRemoved ? outputPath : null),
				UniqueKey = "vid_dl_" + task.AttemptIdentity,
				Vid = (task.Id ?? ""),
				TaskId = task.AttemptIdentity,
				AccountId = task.AssignedAccountId,
				Platform = GetTaskPlatform(task).ToString()
			});
			return true;
		}
		catch (Exception ex2)
		{
			task.LastError = "下载失败：" + ex2.Message;
			App.LogException("TaskScheduler.Download", ex2);
			return false;
		}
	}

	private static bool IsBlobUrl(string? url)
	{
		if (!string.IsNullOrWhiteSpace(url))
		{
			return url.TrimStart().StartsWith("blob:", StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	private static async Task<DownloadResult> DownloadBlobVideoToFileAsync(CoreWebView2? cwv, string blobUrl, string outputPath, bool removeWatermark, string? sourcePlatform = null)
	{
		if (cwv == null)
		{
			return new DownloadResult
			{
				Success = false,
				ErrorMessage = "blob 视频需要当前 WebView 页面上下文"
			};
		}
		DownloadResult downloadResult = await BlobVideoExtractor.SaveBlobVideoToFileAsync(cwv, blobUrl, outputPath);
		if (!downloadResult.Success || !File.Exists(outputPath))
		{
			return downloadResult.Success ? new DownloadResult
			{
				Success = false,
				ErrorMessage = "blob 视频未落盘"
			} : downloadResult;
		}
		if (!removeWatermark)
		{
			return downloadResult;
		}
		string cleanPath = Path.Combine(Path.GetDirectoryName(outputPath) ?? "", Path.GetFileNameWithoutExtension(outputPath) + "_clean" + Path.GetExtension(outputPath));
		DownloadResult downloadResult2 = await new WatermarkRemover().ProcessWithFFmpegAsync(outputPath, cleanPath, blobUrl, sourcePlatform);
		if (downloadResult2.Success && VideoFileValidator.LooksLikeMp4(cleanPath))
		{
			File.Delete(outputPath);
			File.Move(cleanPath, outputPath);
			FileInfo fileInfo = new FileInfo(outputPath);
			return new DownloadResult
			{
				Success = true,
				FilePath = outputPath,
				FileSize = (fileInfo.Exists ? fileInfo.Length : 0),
				IsWatermarkRemoved = true
			};
		}
		try
		{
			if (File.Exists(cleanPath))
			{
				File.Delete(cleanPath);
			}
		}
		catch (Exception ex)
		{
			App.LogException("TaskScheduler.DeleteBlobCleanPath", ex);
		}
		try
		{
			if (File.Exists(outputPath))
			{
				File.Delete(outputPath);
			}
		}
		catch (Exception ex2)
		{
			App.LogException("TaskScheduler.DeleteBlobWatermarkedOutput", ex2);
		}
		string text = downloadResult2.ErrorMessage ?? "FFmpeg未生成有效的去水印视频";
		App.LogMessage("TaskScheduler.Download", "blob去水印失败，已删除原始水印文件 | reason=" + text);
		return new DownloadResult
		{
			Success = false,
			ErrorMessage = "去水印失败：" + text,
			IsWatermarkRemoved = false
		};
	}

	private static bool IsDownloadedTaskReady(VideoTask task)
	{
		if (!string.IsNullOrWhiteSpace(task.DownloadedPath) && File.Exists(task.DownloadedPath))
		{
			return VideoFileValidator.ValidateForTask(task.DownloadedPath, task.Duration, task.Ratio, VideoValidationMode.StrictProduction).Valid;
		}
		return false;
	}

	private async Task<bool> TryRecoverLocalCacheMediaAsync(VideoTask task)
	{
		DateTime origin = task.StartTime ?? task.CreatedTime;
		if (origin == default)
		{
			origin = DateTime.Now;
		}
		DateTime windowStart = origin.AddSeconds(-30);
		DateTime windowEnd = DateTime.Now.AddSeconds(5);
		string[] roots = new[]
		{
			Path.Combine(App.AppDataDirectory, "preview-cache"),
			Path.Combine(App.AppDataDirectory, "download-cache"),
			Path.Combine(App.AppDataDirectory, "downloads"),
			Path.Combine(App.AppDataDirectory, "media-cache"),
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
		};
		string[] extensions = new[] { ".mp4", ".mov", ".webm", ".m4v" };
		List<FileInfo> candidates = new List<FileInfo>();
		foreach (string root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
		{
			try
			{
				candidates.AddRange(Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
					.Select(path => new FileInfo(path))
					.Where(file => extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
					.Where(file => file.LastWriteTime >= windowStart && file.LastWriteTime <= windowEnd)
					.Where(file => file.Length > 0));
			}
			catch (Exception ex)
			{
				App.LogException("TaskScheduler.LocalCacheReconcile.Scan", ex);
			}
		}
		HashSet<string> knownPaths = _window.GetMediaItems()
			.SelectMany(item => new[] { item.LocalPath, item.CleanPath })
			.Where(path => !string.IsNullOrWhiteSpace(path))
			.Select(path => Path.GetFullPath(path!))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (FileInfo candidate in candidates
			.OrderBy(file => file.LastWriteTime)
			.ThenByDescending(file => file.Length))
		{
			string candidatePath = candidate.FullName;
			if (knownPaths.Contains(Path.GetFullPath(candidatePath)))
			{
				continue;
			}
			VideoFileValidator.ProbeResult validation = VideoFileValidator.ValidateForTask(candidatePath, task.Duration, task.Ratio, VideoValidationMode.StrictProduction);
			if (!validation.Valid)
			{
				App.LogMessage("TaskScheduler.LocalCacheReconcile", $"{task.AttemptIdentity} skip cache media | path={candidatePath} | reason={validation.Reason}");
				continue;
			}
			string outputPath = ResolveOutputPath(task);
			Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
			if (!string.Equals(Path.GetFullPath(candidatePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
			{
				File.Copy(candidatePath, outputPath, overwrite: true);
			}
			task.DownloadedPath = outputPath;
			task.MediaUrl = "local-cache://" + candidatePath;
			await _window.RegisterMediaItemAsync(new MediaItem
			{
				Type = "视频",
				Url = task.MediaUrl,
				Thumbnail = "",
				AddedTime = candidate.CreationTime,
				DownloadedTime = DateTime.Now,
				LocalPath = outputPath,
				FileSize = candidate.Length,
				Status = DownloadStatus.Completed,
				IsWatermarkRemoved = false,
				CleanPath = null,
				UniqueKey = "vid_local_cache_" + task.AttemptIdentity,
				Vid = task.Id ?? "",
				TaskId = task.AttemptIdentity,
				AccountId = task.AssignedAccountId,
				Platform = GetTaskPlatform(task).ToString(),
				ErrorMessage = "Recovered from local media cache after post-interaction failure"
			});
			App.LogMessage("TaskScheduler.LocalCacheReconcile", $"{task.AttemptIdentity} recovered cache media | source={candidatePath} | output={outputPath}");
			return true;
		}
		App.LogMessage("TaskScheduler.LocalCacheReconcile", $"{task.AttemptIdentity} no local cache media matched | window={windowStart:HH:mm:ss}-{windowEnd:HH:mm:ss}");
		return false;
	}

	private string ResolveOutputPath(VideoTask task)
	{
		if (!string.IsNullOrWhiteSpace(task.OutputPath))
		{
			return Path.GetFullPath(task.OutputPath);
		}
		string path = (string.IsNullOrWhiteSpace(task.OutputDirectory) ? OutputDirectory : Path.GetFullPath(task.OutputDirectory));
		string text = (string.IsNullOrWhiteSpace(task.OutputFileName) ? BuildDefaultOutputFileName(task) : task.OutputFileName);
		if (!text.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
		{
			text += ".mp4";
		}
		return Path.Combine(path, SanitizeFileName(text));
	}

	private static bool LooksLikeMp4(string path)
	{
		try
		{
			using FileStream fileStream = File.OpenRead(path);
			if (fileStream.Length < 12)
			{
				return false;
			}
			byte[] array = new byte[12];
			if (fileStream.Read(array, 0, array.Length) < 12)
			{
				return false;
			}
			return array[4] == 102 && array[5] == 116 && array[6] == 121 && array[7] == 112;
		}
		catch
		{
			return false;
		}
	}

	private static string BuildDefaultOutputFileName(VideoTask task)
	{
		string value = (string.IsNullOrWhiteSpace(task.NovelName) ? "untitled" : task.NovelName);
		string value2 = (string.IsNullOrWhiteSpace(task.Episode) ? "EP000" : task.Episode);
		string value3 = (string.IsNullOrWhiteSpace(task.ShotId) ? task.Id : task.ShotId);
		return $"{value}_{value2}_{value3}.mp4";
	}

	private static string SanitizeFileName(string fileName)
	{
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		foreach (char oldChar in invalidFileNameChars)
		{
			fileName = fileName.Replace(oldChar, '_');
		}
		return fileName;
	}

	private static void NormalizeTask(VideoTask task)
	{
		if (string.IsNullOrWhiteSpace(task.Id))
		{
			task.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
		}
		if (!string.IsNullOrWhiteSpace(task.PromptPath) && File.Exists(task.PromptPath))
		{
			task.Prompt = File.ReadAllText(task.PromptPath, Encoding.UTF8);
		}
		else if (!string.IsNullOrWhiteSpace(task.Prompt) && File.Exists(task.Prompt))
		{
			task.PromptPath = Path.GetFullPath(task.Prompt);
			task.Prompt = File.ReadAllText(task.PromptPath, Encoding.UTF8);
		}
		if (string.IsNullOrWhiteSpace(task.Model))
		{
			task.Model = "seedance_v2.0";
		}
		string normalized;
		if (string.IsNullOrWhiteSpace(task.Duration))
		{
			task.Duration = "10";
		}
		else if (GenerationSpec.TryNormalizeDuration(task.Duration, out normalized))
		{
			task.Duration = normalized;
		}
		string normalized2;
		if (string.IsNullOrWhiteSpace(task.Ratio))
		{
			task.Ratio = "16:9";
		}
		else if (GenerationSpec.TryNormalizeRatio(task.Ratio, out normalized2))
		{
			task.Ratio = normalized2;
		}
		if (task.ReferenceImagePaths == null)
		{
			task.ReferenceImagePaths = new List<string>();
		}
		task.ReferenceImagePaths = task.ReferenceImagePaths.Where((string p) => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath).Distinct<string>(StringComparer.OrdinalIgnoreCase)
			.ToList();
		V3ExperimentExecutionPolicy.Apply(task);
	}

	private static string? ValidateTask(VideoTask task)
	{
		if (string.IsNullOrWhiteSpace(task.Prompt))
		{
			return "提示词不能为空";
		}
		if (!GenerationSpec.TryNormalizeDuration(task.Duration, out string normalized))
		{
			return "不支持的视频时长：" + task.Duration;
		}
		if (!GenerationSpec.TryNormalizeRatio(task.Ratio, out normalized))
		{
			return "不支持的视频比例：" + task.Ratio;
		}
		string text = task.ReferenceImagePaths.FirstOrDefault((string path) => !File.Exists(path));
		if (!string.IsNullOrWhiteSpace(text))
		{
			return "参考图不存在：" + text;
		}
		string text2 = StripAllowedDurationText(task.Prompt, task.Duration);
		string[] forbiddenDurationTokens = ForbiddenDurationTokens;
		foreach (string text3 in forbiddenDurationTokens)
		{
			if (text2.Contains(text3, StringComparison.OrdinalIgnoreCase))
			{
				return "提示词包含禁止时长词：" + text3;
			}
		}
		return null;
	}

	public static string StripAllowedDurationText(string prompt, string duration)
	{
		string input = prompt ?? "";
		string str = (string.IsNullOrWhiteSpace(duration) ? "10" : duration.Trim());
		return Regex.Replace(Regex.Replace(Regex.Replace(input, "^\\s*Duration\\s*:\\s*exactly\\s*" + Regex.Escape(str) + "\\s*seconds\\s*,\\s*aspect\\s+ratio\\s*(?:9:16|16:9)\\s*$", "", RegexOptions.IgnoreCase | RegexOptions.Multiline), "时长[：:]\\s*精准\\s*" + Regex.Escape(str) + "\\s*秒[，,]\\s*比例\\s*(?:9:16|16:9)(?:[，,]\\s*原比例)?", "", RegexOptions.IgnoreCase), "^\\s*\\d+(?:\\.\\d+)?\\s*-\\s*\\d+(?:\\.\\d+)?\\s*秒：.*$", "", RegexOptions.Multiline);
	}

	public static string JsonSafeErrorText(string? text, int maxLength = 1800)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return "";
		}
		StringBuilder stringBuilder = new StringBuilder(text.Length);
		foreach (char c in text)
		{
			if (char.IsControl(c))
			{
				stringBuilder.Append(' ');
				continue;
			}
			stringBuilder.Append(c switch
			{
				'"' => '\'',
				'\\' => '/',
				'{' => '(',
				'}' => ')',
				'[' => '(',
				']' => ')',
				_ => c
			});
		}
		string value = Regex.Replace(stringBuilder.ToString(), "\\s+", " ").Trim();
		if (value.Length > maxLength)
		{
			value = value.Substring(0, maxLength) + "...";
		}
		return value;
	}

	public static string BuildSpecReadbackFailureError(VideoTask task, string pageUrl, string rawDiagnostics)
	{
		string summary = SummarizeSpecReadbackDiagnostics(rawDiagnostics);
		return JsonSafeErrorText("manager_dola_spec_control_readback_failed; account=" + (task.AssignedAccountId ?? "") + "; url=" + pageUrl + "; duration=" + (task.Duration ?? "") + "; ratio=" + (task.Ratio ?? "") + "; " + summary);
	}

	private static string SummarizeSpecReadbackDiagnostics(string rawDiagnostics)
	{
		if (string.IsNullOrWhiteSpace(rawDiagnostics))
		{
			return "diagnostics=empty";
		}
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(rawDiagnostics);
			JsonElement root = jsonDocument.RootElement;
			List<string> parts = new List<string>();
			AddJsonString(parts, root, "reason");
			AddJsonString(parts, root, "wanted");
			AddJsonString(parts, root, "selected");
			AddJsonString(parts, root, "current");
			AddJsonString(parts, root, "url");
			if (root.TryGetProperty("viewport", out JsonElement viewport) && viewport.ValueKind == JsonValueKind.Array)
			{
				parts.Add("viewport=" + string.Join("x", viewport.EnumerateArray().Select(v => v.ToString())));
			}
			AddJsonArrayPreview(parts, root, "toolbarTexts", 8);
			AddJsonArrayPreview(parts, root, "visibleButtons", 8);
			AddJsonArrayPreview(parts, root, "scrollers", 4);
			return parts.Count == 0 ? "diagnostics=" + rawDiagnostics : string.Join("; ", parts);
		}
		catch
		{
			return "diagnostics=" + rawDiagnostics;
		}
	}

	private static void AddJsonString(List<string> parts, JsonElement root, string name)
	{
		if (root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
		{
			parts.Add(name + "=" + (value.GetString() ?? ""));
		}
	}

	private static void AddJsonArrayPreview(List<string> parts, JsonElement root, string name, int maxItems)
	{
		if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
		{
			return;
		}
		List<string> list = new List<string>();
		foreach (JsonElement item in value.EnumerateArray().Take(maxItems))
		{
			if (item.ValueKind == JsonValueKind.String)
			{
				list.Add(item.GetString() ?? "");
			}
			else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("text", out JsonElement text))
			{
				list.Add(text.GetString() ?? text.ToString());
			}
			else
			{
				list.Add(item.ToString());
			}
		}
		parts.Add(name + "=" + string.Join("|", list));
	}

	private bool WriteTaskReceipt(VideoTask task, bool success)
	{
		try
		{
			Directory.CreateDirectory(OutboxDirectory);
			task.ReceiptPath = Path.Combine(OutboxDirectory, SanitizeFileName(task.AttemptIdentity) + ".json");
			string text = ResolveOutputPath(task);
			string text2 = ((!string.IsNullOrWhiteSpace(task.DownloadedPath)) ? task.DownloadedPath : text);
			bool flag = !string.IsNullOrWhiteSpace(text2) && File.Exists(text2);
			long fileSize = (flag ? new FileInfo(text2).Length : 0);
			VideoFileValidator.ProbeResult probeResult = (flag ? VideoFileValidator.ValidateForTask(text2, task.Duration, task.Ratio, VideoValidationMode.StrictProduction) : new VideoFileValidator.ProbeResult(Valid: false, "file_missing", 0.0, 0, 0));
			bool valid = probeResult.Valid;
			bool proofComplete = success && !string.IsNullOrWhiteSpace(task.AssignedAccountId) && !string.IsNullOrWhiteSpace(task.MediaUrl) && valid;
			string contents = JsonSerializer.Serialize(new
			{
				Id = task.Id,
				NovelName = task.NovelName,
				Episode = task.Episode,
				ShotId = task.ShotId,
				TimelineStartSec = task.TimelineStartSec,
				TimelineEndSec = task.TimelineEndSec,
				TimeRange = task.TimeRange,
				Attempt = task.Attempt,
				AttemptIdentity = task.AttemptIdentity,
				PromptDigest = task.PromptDigest,
				Platform = task.Platform,
				Model = task.Model,
				Duration = task.Duration,
				Ratio = task.Ratio,
				ReferenceImagePaths = task.ReferenceImagePaths.ToList(),
				MaxAttempts = task.MaxAttempts,
				AutoRetry = task.AutoRetry,
				UploadValidationOnly = task.UploadValidationOnly,
				ExperimentId = task.ExperimentId,
				AttachmentsHash = task.AttachmentsHash,
				SubmitIntentId = task.SubmitIntentId,
				SubmitIntentState = task.SubmitIntentState,
				PlatformTaskId = task.PlatformTaskId,
				SubmitIntentPreparedAt = task.SubmitIntentPreparedAt,
				SubmitClickedAt = task.SubmitClickedAt,
				SubmissionAcceptedAt = task.SubmissionAcceptedAt,
				FailurePhase = task.FailurePhase,
				Status = task.Status.ToString(),
				Success = success,
				AssignedAccountId = task.AssignedAccountId,
				MediaUrl = task.MediaUrl,
				DownloadedPath = task.DownloadedPath,
				OutputPath = task.OutputPath,
				OutputDirectory = task.OutputDirectory,
				OutputFileName = task.OutputFileName,
				TaskDir = task.TaskDir,
				PromptPath = task.PromptPath,
				LastError = JsonSafeErrorText(task.LastError),
				CreatedTime = task.CreatedTime,
				StartTime = task.StartTime,
				CompletedTime = task.CompletedTime,
				ReconciliationCaptureRefreshCount = task.ReconciliationCaptureRefreshCount,
				QuotaAlreadyChargedByReadOnlyRecovery = task.QuotaAlreadyChargedByReadOnlyRecovery,
				proof = (success ? new
				{
					taskId = task.Id,
					attempt = task.Attempt,
					attemptIdentity = task.AttemptIdentity,
					promptDigest = task.PromptDigest,
					shotId = task.ShotId,
					timelineStartSec = task.TimelineStartSec,
					timelineEndSec = task.TimelineEndSec,
					timeRange = task.TimeRange,
					accountId = (task.AssignedAccountId ?? ""),
					provider = (task.Platform?.ToLowerInvariant() ?? "dola"),
					mediaUrl = (task.MediaUrl ?? ""),
					downloadedPath = (task.DownloadedPath ?? ""),
					outputPath = text,
					taskDir = (task.TaskDir ?? ""),
					promptPath = (task.PromptPath ?? ""),
					referenceImagePaths = task.ReferenceImagePaths.ToList(),
					status = "completed",
					submitTime = (task.CompletedTime ?? DateTime.Now),
					proofComplete = proofComplete,
					verification = new
					{
						fileExists = flag,
						looksLikeMp4 = valid,
						strictVideo = probeResult.Valid,
						reason = probeResult.Reason,
						durationSeconds = probeResult.DurationSeconds,
						width = probeResult.Width,
						height = probeResult.Height,
						fileSize = fileSize
					}
				} : null)
			}, JsonOptions);
			string text3 = task.ReceiptPath + ".tmp";
			File.WriteAllText(text3, contents, Encoding.UTF8);
			if (File.Exists(task.ReceiptPath))
			{
				File.Replace(text3, task.ReceiptPath, null);
			}
			else
			{
				File.Move(text3, task.ReceiptPath);
			}
			if (success && !string.IsNullOrWhiteSpace(task.OutputDirectory))
			{
				try
				{
					Directory.CreateDirectory(task.OutputDirectory);
					string text4 = Path.Combine(task.OutputDirectory, "download_receipt_" + SanitizeFileName(task.AttemptIdentity) + ".json");
					var value = new
					{
						taskId = task.Id,
						attempt = task.Attempt,
						attemptIdentity = task.AttemptIdentity,
						promptDigest = task.PromptDigest,
						shotId = task.ShotId,
						timelineStartSec = task.TimelineStartSec,
						timelineEndSec = task.TimelineEndSec,
						timeRange = task.TimeRange,
						accountId = (task.AssignedAccountId ?? ""),
						provider = (task.Platform?.ToLowerInvariant() ?? "dola"),
						mediaUrl = (task.MediaUrl ?? ""),
						downloadedPath = (task.DownloadedPath ?? ""),
						outputPath = text,
						taskDir = (task.TaskDir ?? ""),
						promptPath = (task.PromptPath ?? ""),
						referenceImagePaths = task.ReferenceImagePaths.ToList(),
						fileExists = (!string.IsNullOrWhiteSpace(task.DownloadedPath) && File.Exists(task.DownloadedPath)),
						looksLikeMp4 = valid,
						fileSize = fileSize,
						proofComplete = proofComplete,
						status = "completed",
						downloadTime = (task.CompletedTime ?? DateTime.Now)
					};
					File.WriteAllText(text4, JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8);
					App.LogMessage("TaskScheduler.Receipt", "已写入 download_receipt: " + text4);
				}
				catch (Exception ex)
				{
					App.LogException("TaskScheduler.ReceiptWrite", ex);
				}
			}
			return File.Exists(task.ReceiptPath);
		}
		catch (Exception ex2)
		{
			App.LogException("TaskScheduler.Receipt", ex2);
			return false;
		}
	}

	public void ClearCompletedTasks()
	{
		_taskQueue.RemoveAll(delegate(VideoTask t)
		{
			TaskStatus status = t.Status;
			return (uint)(status - 2) <= 1u;
		});
		this.QueueUpdated?.Invoke("cleared");
	}

	public bool RemoveTask(string taskId)
	{
		VideoTask videoTask = _taskQueue.FirstOrDefault((VideoTask t) => string.Equals(t.AttemptIdentity, taskId, StringComparison.OrdinalIgnoreCase))
			?? _taskQueue.FirstOrDefault((VideoTask t) => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase));
		bool flag = videoTask != null;
		if (flag)
		{
			TaskStatus status = videoTask.Status;
			bool flag2 = ((status == TaskStatus.Pending || status == TaskStatus.Retrying) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			_taskQueue.Remove(videoTask);
			this.QueueUpdated?.Invoke("removed");
			return true;
		}
		return false;
	}

	public bool CancelTask(string taskId)
	{
		VideoTask videoTask = _taskQueue.FirstOrDefault(delegate(VideoTask t)
		{
			bool flag3 = t.Id == taskId;
			if (flag3)
			{
				TaskStatus status2 = t.Status;
				bool flag4 = (((uint)status2 <= 1u || (uint)(status2 - 4) <= 1u) ? true : false);
				flag3 = flag4;
			}
			return flag3;
		}) ?? _taskQueue.FirstOrDefault((VideoTask t) => t.Id == taskId);
		bool flag = videoTask == null;
		if (!flag)
		{
			TaskStatus status = videoTask.Status;
			bool flag2 = (uint)(status - 2) <= 1u;
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		videoTask.Status = TaskStatus.Failed;
		videoTask.LastError = "用户取消";
		videoTask.CompletedTime = DateTime.Now;
		lock (_executionGate)
		{
			if (_runningTaskCancellations.TryGetValue(videoTask.AttemptIdentity, out CancellationTokenSource value))
			{
				value.Cancel();
			}
		}
		// [P0-5] 取消时显式释放额度预占,避免 CancelTask 路径绕过 ExecuteInternalAsync.finally 造成 reservation 泄漏
		ReleaseQuotaReservationForAttempt(videoTask.AttemptIdentity);
		ReleaseAwaitingLeaseAndBinding(videoTask, null, null, completed: true);
		WriteTaskReceipt(videoTask, success: false);
		this.QueueUpdated?.Invoke("canceled");
		return true;
	}

	public bool RetryTask(string taskId, out string error)
	{
		error = "";
		VideoTask videoTask = _taskQueue.FirstOrDefault((VideoTask t) => t.Id == taskId);
		if (videoTask == null)
		{
			error = "任务不存在";
			return false;
		}
		if (videoTask.Status != TaskStatus.Failed)
		{
			error = "只有失败的任务可以重试";
			return false;
		}
		if (!videoTask.AutoRetry || V3ExperimentExecutionPolicy.IsV3Experiment(videoTask) || videoTask.MaxAttempts <= 1)
		{
			error = "experiment_single_attempt_requires_new_attempt";
			return false;
		}
		NormalizeTask(videoTask);
		string text = ValidateTask(videoTask);
		if (text != null)
		{
			error = text;
			videoTask.LastError = text;
			WriteTaskReceipt(videoTask, success: false);
			return false;
		}
		videoTask.Status = TaskStatus.Pending;
		videoTask.CurrentRetry = 0;
		videoTask.StartTime = null;
		videoTask.CompletedTime = null;
		videoTask.LastError = null;
		videoTask.MediaUrl = null;
		videoTask.DownloadedPath = null;
		if (!WriteTaskReceipt(videoTask, success: false))
		{
			videoTask.Status = TaskStatus.Failed;
			videoTask.LastError = "retry_task_receipt_commit_failed";
			error = videoTask.LastError;
			return false;
		}
		this.QueueUpdated?.Invoke("retry");
		TryProcessNext();
		return true;
	}

	public void CancelCurrentTask()
	{
		List<KeyValuePair<string, CancellationTokenSource>> list;
		lock (_executionGate)
		{
			list = _runningTaskCancellations.ToList();
		}
		foreach (KeyValuePair<string, CancellationTokenSource> pair in list)
		{
			VideoTask videoTask = _taskQueue.FirstOrDefault((VideoTask item) => string.Equals(item.AttemptIdentity, pair.Key, StringComparison.OrdinalIgnoreCase));
			if (videoTask != null && videoTask.Status == TaskStatus.Running)
			{
				videoTask.LastError = "用户取消";
				videoTask.Status = TaskStatus.Failed;
			}
			pair.Value.Cancel();
		}
		if (list.Count > 0)
		{
			App.LogMessage("TaskScheduler", $"已取消运行中任务: {list.Count}");
		}
	}

	public int RecoverTimedOutRunningTasks()
	{
		if (Interlocked.CompareExchange(ref _watchdogRunning, 1, 0) != 0)
		{
			return 0;
		}
		try
		{
			int num = 0;
			foreach (VideoTask item in _taskQueue.Where((VideoTask t) => t.Status == TaskStatus.Running && (t.CompletedTime.HasValue || (!string.IsNullOrWhiteSpace(t.LastError) && t.LastError.Contains("超时", StringComparison.OrdinalIgnoreCase)))).ToList())
			{
				item.Status = TaskStatus.Failed;
				VideoTask videoTask = item;
				DateTime? completedTime = videoTask.CompletedTime;
				DateTime valueOrDefault = completedTime.GetValueOrDefault();
				if (!completedTime.HasValue)
				{
					valueOrDefault = DateTime.Now;
					DateTime? dateTime = (videoTask.CompletedTime = valueOrDefault);
				}
				WriteTaskReceipt(item, success: false);
				num++;
				lock (_executionGate)
				{
					if (_runningTaskCancellations.TryGetValue(item.AttemptIdentity, out CancellationTokenSource value))
					{
						value.Cancel();
					}
				}
				App.LogMessage("TaskScheduler.Watchdog", "已恢复超时卡住任务: " + item.Id + " | " + item.LastError);
			}
			foreach (VideoTask item2 in _taskQueue.Where(delegate(VideoTask t)
			{
				bool flag = t.CompletedTime.HasValue;
				if (flag)
				{
					TaskStatus status = t.Status;
					bool flag2 = ((status == TaskStatus.Pending || (uint)(status - 4) <= 1u) ? true : false);
					flag = flag2;
				}
				return flag;
			}).ToList())
			{
				item2.CompletedTime = null;
				WriteTaskReceipt(item2, success: false);
				num++;
				App.LogMessage("TaskScheduler.Watchdog", $"已修正非终态任务完成时间: {item2.Id} | status={item2.Status}");
			}
			if (num > 0)
			{
				this.QueueUpdated?.Invoke("recovered");
				TryProcessNext();
			}
			return num;
		}
		finally
		{
			Interlocked.Exchange(ref _watchdogRunning, 0);
		}
	}

	public int RetryFailedTasks()
	{
		if (Interlocked.CompareExchange(ref _failedRetryScanRunning, 1, 0) != 0)
		{
			return 0;
		}
		try
		{
			DateTime now = DateTime.Now;
			int num = 0;
			foreach (VideoTask item in _taskQueue.Where((VideoTask t) => t.Status == TaskStatus.Failed
				&& t.CurrentRetry >= t.MaxRetries
				&& t.AutoRetry
				&& !V3ExperimentExecutionPolicy.IsV3Experiment(t)).ToList())
			{
				if (!_backgroundRetryState.TryGetValue(item.Id, out (int, DateTime) value))
				{
					value = (0, now);
				}
				if (value.Item1 < 3 && !(now < value.Item2))
				{
					int num2 = value.Item1 + 1;
					TimeSpan timeSpan = ((num2 < FailedRetryBackoff.Length) ? FailedRetryBackoff[num2 - 1] : FailedRetryBackoff[^1]);
					item.Status = TaskStatus.Pending;
					item.CurrentRetry = 0;
					item.CompletedTime = null;
					item.StartTime = null;
					item.LastError = $"ERROR:background_retry_scheduled:epoch={num2}/{3}";
					WriteTaskReceipt(item, success: false);
					_backgroundRetryState[item.Id] = (num2, now + timeSpan);
					num++;
					App.LogMessage("TaskScheduler.FailedRetry", $"[M4] 后台重置失败任务: {item.AttemptIdentity} | epoch={num2}/{3} | 下次退避 {timeSpan.TotalSeconds:F0}s");
				}
			}
			if (num > 0)
			{
				this.QueueUpdated?.Invoke("background_retry");
				TryProcessNext();
			}
			return num;
		}
		finally
		{
			Interlocked.Exchange(ref _failedRetryScanRunning, 0);
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_inboxTimer.Stop();
		_awaitingReconciliationTimer.Stop();
		_watchdogTimer?.Stop();
		_watchdogTimer?.Dispose();
		_watchdogTimer = null;
		_failedRetryTimer?.Stop();
		_failedRetryTimer?.Dispose();
		_failedRetryTimer = null;
		List<CancellationTokenSource> list;
		lock (_executionGate)
		{
			list = _runningTaskCancellations.Values.ToList();
			_runningTaskCancellations.Clear();
		}
		foreach (CancellationTokenSource item in list)
		{
			item.Cancel();
			item.Dispose();
		}
	}

	public string GetQueueSummary()
	{
		return FormatTaskCenterSummary(PendingCount, CompletedCount, FailedCount, _taskQueue.Count);
	}

	public static string FormatTaskCenterSummary(int pendingCount, int completedCount, int failedCount, int totalCount)
	{
		return $"任务中心: {pendingCount}待执行 | {completedCount}完成 | {failedCount}失败 | 总计{totalCount}";
	}

	public static RecoveryTaskResolution ResolveRecoveryTask(IEnumerable<VideoTask> allTasks, string? requestedKey)
	{
		string key = (requestedKey ?? "").Trim();
		if (key.Length == 0)
		{
			return new RecoveryTaskResolution(key, null, "explicit_task_ids_required");
		}
		List<VideoTask> source = (allTasks ?? Enumerable.Empty<VideoTask>()).ToList();
		List<VideoTask> list = source.Where((VideoTask task) => string.Equals(task.AttemptIdentity, key, StringComparison.OrdinalIgnoreCase)).ToList();
		if (list.Count == 1)
		{
			return new RecoveryTaskResolution(key, list[0], null);
		}
		if (list.Count > 1)
		{
			return new RecoveryTaskResolution(key, null, "ambiguous_attempt_identity");
		}
		List<VideoTask> list2 = source.Where((VideoTask task) => string.Equals(task.Id, key, StringComparison.OrdinalIgnoreCase)).ToList();
		return list2.Count switch
		{
			0 => new RecoveryTaskResolution(key, null, "task_not_found"), 
			1 => new RecoveryTaskResolution(key, list2[0], null), 
			_ => new RecoveryTaskResolution(key, null, "ambiguous_task_id"), 
		};
	}

	public ReconciliationRecoveryPreview PreviewHistoricalReconciliationRecovery(IEnumerable<string> explicitTaskIds)
	{
		ReconciliationRecoveryPreview reconciliationRecoveryPreview = new ReconciliationRecoveryPreview();
		HashSet<string> hashSet = (from id in explicitTaskIds ?? Array.Empty<string>()
			where !string.IsNullOrWhiteSpace(id)
			select id.Trim()).ToHashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (hashSet.Count == 0)
		{
			reconciliationRecoveryPreview.IneligibleReasons.Add("explicit_task_ids_required");
			return reconciliationRecoveryPreview;
		}
		List<VideoTask> allTasks = _taskQueue.ToList();
		foreach (string item in hashSet)
		{
			RecoveryTaskResolution recoveryTaskResolution = ResolveRecoveryTask(allTasks, item);
			if (recoveryTaskResolution.Task == null)
			{
				reconciliationRecoveryPreview.IneligibleReasons.Add(item + ":" + recoveryTaskResolution.Error);
				continue;
			}
			VideoTask task = recoveryTaskResolution.Task;
			reconciliationRecoveryPreview.InspectedCount++;
			ReconciliationEvidence evidence;
			string reason;
			if (!IsEligibleForReadOnlyRecoveryPredicate(task))
			{
				reconciliationRecoveryPreview.IneligibleReasons.Add(task.Id + ":not_eligible_for_read_only_recovery");
			}
			else if (HistoricalReconciliationRecovery.TryLoadExactCompletedEvidence(task, out evidence, out reason))
			{
				reconciliationRecoveryPreview.EligibleTaskIds.Add(task.Id);
				reconciliationRecoveryPreview.EligibleAttemptIdentities.Add(task.AttemptIdentity);
			}
			else
			{
				reconciliationRecoveryPreview.IneligibleReasons.Add(task.Id + ":" + reason);
			}
		}
		return reconciliationRecoveryPreview;
	}

	public static bool IsEligibleForReadOnlyRecoveryPredicate(VideoTask task)
	{
		if (task.Status != TaskStatus.AwaitingReconciliation && task.Status != TaskStatus.ReadOnlyRecoveryRequired)
		{
			return IsExplicitFailedHardDeadline(task);
		}
		return true;
	}

	public static bool IsExplicitFailedHardDeadline(VideoTask task)
	{
		if (task == null || task.Status != TaskStatus.Failed)
		{
			return false;
		}
		string text = task.LastError ?? "";
		if (string.IsNullOrWhiteSpace(text) || HistoricalReconciliationRecovery.IsUserCanceled(task) || IsContentRefusalError(text))
		{
			return false;
		}
		if (!text.Contains("reconciliation_hard_deadline", StringComparison.OrdinalIgnoreCase))
		{
			return Regex.IsMatch(text, "(?:^|[^a-z0-9_])hard_deadline(?:[^a-z0-9_]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}
		return true;
	}

	public async Task<ReconciliationRecoveryApplyReport> ApplyHistoricalReconciliationRecovery(IEnumerable<string> explicitTaskIds, CancellationToken cancellationToken = default(CancellationToken))
	{
		ReconciliationRecoveryApplyReport result = await BuildRecoveryEngine().RunAsync(_taskQueue, explicitTaskIds, cancellationToken);
		this.QueueUpdated?.Invoke("historical_reconciliation_apply");
		return result;
	}

	public TaskScheduler(MainWindow window, bool allowExternalWiring)
		: this(window)
	{
	}

	private HistoricalReconciliationRecoverEngine BuildRecoveryEngine()
	{
		return new HistoricalReconciliationRecoverEngine
		{
			MinimumValidVideoBytes = 1024,
			CaptureTaskMedia = async delegate(VideoTask task, string chatUrl, CancellationToken ct)
			{
				string accountId = task.AssignedAccountId ?? "";
				CoreWebView2 coreWebView = await _window.EnsureAccountSessionCoreWebView2Async(accountId);
				if (coreWebView != null)
				{
					if (!ReconciliationWiring.SetBrowserReadOnlyCaptureTarget(coreWebView, task.AttemptIdentity))
					{
						return new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
						{
							Success = false
						};
					}
					IReadOnlyList<string> readOnlyList = ReconciliationWiring.MergeExactTaskMediaUrls(task, await ReconciliationWiring.ScanExactBoundDolaMediaUrlsAsync(coreWebView, chatUrl, (string expected) => string.Equals(expected, chatUrl, StringComparison.OrdinalIgnoreCase), ct), _window.GetMediaItems());
					return new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
					{
						DiscoveredMediaUrls = readOnlyList,
						ReportedApiMediaCount = readOnlyList.Count,
						Success = (readOnlyList.Count > 0)
					};
				}
				return new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					Success = false
				};
			},
			DownloadCandidate = async delegate(string accountId, string mediaUrl, CancellationToken ct)
			{
				CoreWebView2 coreWebView = await _window.EnsureAccountSessionCoreWebView2Async(accountId);
				return (coreWebView != null) ? (await _window.DownloadVideoCandidateAsync(accountId, mediaUrl, coreWebView, ct)) : null;
			},
			FindExistingBySha = (VideoTask task, string sha) => Task.FromResult(FindExistingRecoveryCandidateBySha(task, sha)),
			ReleaseCapture = delegate(VideoTask task)
			{
				if (_window.TryGetSessionCoreWebView2(task.AssignedAccountId ?? "", out CoreWebView2 core) && core != null)
				{
					ReconciliationWiring.ReleaseReadOnlyCaptureTarget(task.AttemptIdentity, core);
				}
				else
				{
					ReconciliationWiring.ReleaseReadOnlyCaptureTarget(task.AttemptIdentity);
				}
				return Task.CompletedTask;
			},
			ValidateTaskCandidate = (VideoTask task, string path) => VideoFileValidator.ValidateForTask(path, task.Duration, task.Ratio, VideoValidationMode.StrictProduction).Valid,
			BuildTaskCandidatePath = (VideoTask task, string sha, int ordinal) => ReconciliationWiring.BuildCandidatePath(task, sha, ordinal),
			GetPlatform = GetTaskPlatform,
			WriteReceipt = delegate(VideoTask task, bool success)
			{
				WriteTaskReceipt(task, success);
			},
			OnCompleted = delegate(VideoTask task)
			{
				this.TaskCompleted?.Invoke(task, arg2: true);
			},
			OnQueueUpdated = delegate(string msg)
			{
				this.QueueUpdated?.Invoke(msg);
			}
		};
	}

	private string? FindExistingRecoveryCandidateBySha(VideoTask task, string sha)
	{
		List<string> list = new List<string>();
		if (!string.IsNullOrWhiteSpace(task.OutputDirectory))
		{
			list.Add(Path.Combine(Path.GetFullPath(task.OutputDirectory), "reconciliation-candidates"));
		}
		list.Add(Path.Combine(OutputDirectory, "reconciliation-candidates"));
		foreach (string item in list.Distinct<string>(StringComparer.OrdinalIgnoreCase))
		{
			if (!Directory.Exists(item))
			{
				continue;
			}
			IEnumerable<string> source;
			try
			{
				source = Directory.EnumerateFiles(item, "*.mp4", SearchOption.AllDirectories).ToArray();
			}
			catch
			{
				continue;
			}
			foreach (string item2 in source.Where((string f) => Path.GetFileName(f).Contains(sha, StringComparison.OrdinalIgnoreCase)))
			{
				try
				{
					using FileStream inputStream = File.OpenRead(item2);
					using SHA256 sHA = SHA256.Create();
					if (string.Equals(Convert.ToHexString(sHA.ComputeHash(inputStream)).ToLowerInvariant(), sha, StringComparison.OrdinalIgnoreCase))
					{
						return item2;
					}
				}
				catch
				{
				}
			}
		}
		return null;
	}
}

