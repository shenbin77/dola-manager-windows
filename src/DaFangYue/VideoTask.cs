using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace DaFangYue;

public class VideoTask
{
	private int _attempt = 1;

	private string? _promptDigestOverride;

	public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 12);

	public string NovelName { get; set; } = "";

	public string Episode { get; set; } = "";

	public string ShotId { get; set; } = "";

	public double? TimelineStartSec { get; set; }

	public double? TimelineEndSec { get; set; }

	public int Attempt
	{
		get
		{
			return _attempt;
		}
		set
		{
			_attempt = Math.Max(1, value);
		}
	}

	public string TimeRange
	{
		get
		{
			if (!TimelineStartSec.HasValue || !TimelineEndSec.HasValue)
			{
				return "";
			}
			return $"{TimelineStartSec.Value:0.##}-{TimelineEndSec.Value:0.##}s";
		}
	}

	public string AttemptIdentity => $"{Id}:{ShotId}:{Attempt}";

	public string Platform { get; set; } = "DOLA";

	public string Prompt { get; set; } = "";

	public string PromptDigest
	{
		get
		{
			if (_promptDigestOverride != null)
			{
				return _promptDigestOverride;
			}
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Prompt ?? ""))).ToLowerInvariant();
		}
		set
		{
			_promptDigestOverride = value;
		}
	}

	public string? Model { get; set; } = "seedance_v2.0";

	public string Duration { get; set; } = "10";

	public string Ratio { get; set; } = "16:9";

	public bool RespectRequestedDuration { get; set; }

	public string OutputDirectory { get; set; } = "";

	public string OutputFileName { get; set; } = "";

	public string? OutputPath { get; set; }

	public string? ReceiptPath { get; set; }

	public string? MediaUrl { get; set; }

	public string? DownloadedPath { get; set; }

	public string? TaskDir { get; set; }

	public string? PromptPath { get; set; }

	public List<string> ReferenceImagePaths { get; set; } = new List<string>();

	public TaskStatus Status { get; set; }

	public int MaxRetries { get; set; } = 3;

	public int MaxAttempts { get; set; } = 3;

	public bool AutoRetry { get; set; } = true;

	public bool UploadValidationOnly { get; set; }

	public int CurrentRetry { get; set; }

	public string? ExperimentId { get; set; }

	public string? AttachmentsHash { get; set; }

	public string? SubmitIntentId { get; set; }

	public string? SubmitIntentState { get; set; }

	public string? PlatformTaskId { get; set; }

	public DateTime? SubmitIntentPreparedAt { get; set; }

	public DateTime? SubmitClickedAt { get; set; }

	public DateTime? SubmissionAcceptedAt { get; set; }

	public string? FailurePhase { get; set; }

	public string? AssignedAccountId { get; set; }

	public string? LastError { get; set; }

	public DateTime CreatedTime { get; set; } = DateTime.Now;

	public DateTime? StartTime { get; set; }

	public DateTime? CompletedTime { get; set; }

	public int ReconciliationCaptureRefreshCount { get; set; }

	public DateTime? LastReconciliationCaptureRefreshAt { get; set; }

	public bool QuotaAlreadyChargedByReadOnlyRecovery { get; set; }
}
