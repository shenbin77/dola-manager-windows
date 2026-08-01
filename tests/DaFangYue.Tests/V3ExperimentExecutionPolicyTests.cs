using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public sealed class V3ExperimentExecutionPolicyTests
{
	[Fact]
	public void Apply_LimitsOnlyVolcengineDirectorV3TasksToOneAttempt()
	{
		var task = new VideoTask
		{
			OutputDirectory = @"D:\factory\review\volcengine_director_v3\001",
			ShotId = "001",
			Prompt = "prompt",
			MaxRetries = 3,
			MaxAttempts = 3,
			AutoRetry = true
		};

		V3ExperimentExecutionPolicy.Apply(task);

		Assert.False(task.AutoRetry);
		Assert.Equal(1, task.MaxAttempts);
		Assert.Equal(1, task.MaxRetries);
		Assert.NotEmpty(task.ExperimentId);
		Assert.NotEmpty(task.AttachmentsHash);
		Assert.StartsWith("v3_", task.SubmitIntentId);
	}

	[Fact]
	public void Apply_DoesNotChangeFormalProductionTaskRetryPolicy()
	{
		var task = new VideoTask
		{
			OutputDirectory = @"D:\factory\episodes\EP001\output",
			ShotId = "001",
			Prompt = "prompt",
			MaxRetries = 3,
			MaxAttempts = 3,
			AutoRetry = true
		};

		V3ExperimentExecutionPolicy.Apply(task);

		Assert.True(task.AutoRetry);
		Assert.Equal(3, task.MaxAttempts);
		Assert.Equal(3, task.MaxRetries);
		Assert.Null(task.SubmitIntentId);
	}

	[Fact]
	public void SubmitIntent_ChangesWhenPromptChanges()
	{
		var first = BuildExperimentTask("prompt-a");
		var second = BuildExperimentTask("prompt-b");

		V3ExperimentExecutionPolicy.Apply(first);
		V3ExperimentExecutionPolicy.Apply(second);

		Assert.NotEqual(first.SubmitIntentId, second.SubmitIntentId);
	}

	[Fact]
	public void FormalUploader_UsesReferenceScopedInputAndPreviewGate()
	{
		string source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

		Assert.Contains("WaitForVisibleReferenceButtonAsync", source);
		Assert.Contains("reference_file_input_timeout", source);
		Assert.Contains("candidate.element.parentElement", source);
		Assert.Contains("input[type=\"file\"]", source);
		Assert.Contains("verification.FilesLength == files.Length", source);
		Assert.Contains("verification.PreviewCount == files.Length", source);
		Assert.Contains("verification.PendingUploadCount == 0", source);
		Assert.Contains("rect.left >= 0 && rect.top >= 0", source);
		Assert.DoesNotContain("selector = \"input[type=file]\"", source);
	}

	[Fact]
	public void V3FailedTasks_AreExcludedFromAutomaticRetryAndDuplicateResume()
	{
		string scheduler = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));
		string api = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

		Assert.Contains("&& t.AutoRetry", scheduler);
		Assert.Contains("!V3ExperimentExecutionPolicy.IsV3Experiment(t)", scheduler);
		Assert.Contains("experiment_single_attempt_requires_new_attempt", scheduler);
		Assert.Contains("if (!existing.AutoRetry || !incoming.AutoRetry", api);
	}

	[Fact]
	public void V3SubmitIntent_IsPersistedBeforeAndAfterNativeClick()
	{
		string source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

		int prepare = source.IndexOf("PrepareSubmitIntent(task", StringComparison.Ordinal);
		int click = source.IndexOf("DispatchDevToolsMouseClickAsync(cwv, clickX", prepare, StringComparison.Ordinal);
		int clicked = source.IndexOf("MarkSubmitIntentClicked(task)", click, StringComparison.Ordinal);

		Assert.True(prepare >= 0 && click > prepare && clicked > click);
		Assert.Contains("platform_task_id", source);
		Assert.Contains("submit_intent_already_recorded", source);
	}

	[Fact]
	public void UploadValidationOnly_StopsBeforePromptAndSubmit()
	{
		string source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

		int upload = source.IndexOf("UploadReferenceImagesAsync(cwv, task", StringComparison.Ordinal);
		int validationStop = source.IndexOf("if (task.UploadValidationOnly)", upload, StringComparison.Ordinal);
		int prompt = source.IndexOf("FillPromptViaDevToolsAsync(cwv, task.Prompt)", validationStop, StringComparison.Ordinal);
		int submit = source.IndexOf("PrepareSubmitIntent(task", validationStop, StringComparison.Ordinal);

		Assert.True(upload >= 0 && validationStop > upload);
		Assert.True(prompt > validationStop && submit > prompt);
		Assert.Contains("reference_upload_validation_passed_no_submit", source);
		Assert.Contains("upload_validation_only_requires_v3_experiment", source);
	}

	private static VideoTask BuildExperimentTask(string prompt) => new()
	{
		OutputDirectory = @"D:\factory\review\volcengine_director_v3\001",
		ExperimentId = "ep001-001",
		ShotId = "001",
		Attempt = 1,
		Prompt = prompt
	};

	private static string FindSourceRoot()
	{
		string dir = AppContext.BaseDirectory;
		while (!string.IsNullOrWhiteSpace(dir))
		{
			string candidate = Path.Combine(dir, "src", "DaFangYue");
			if (Directory.Exists(candidate))
			{
				return Path.Combine(dir, "src");
			}
			dir = Directory.GetParent(dir)?.FullName ?? "";
		}
		return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src"));
	}
}
