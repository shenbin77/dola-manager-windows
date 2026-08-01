using System;
using System.IO;
using System.Text;
using Xunit;

namespace DaFangYue.Tests;

public sealed class ProductionHotfixPolicyTests
{
    [Fact]
    public void RatioConfirmation_AcceptsSuccessfulReadback()
    {
        const string result = "{\"clicked\":true,\"selected\":\"16:9\"}";

        Assert.True(GenerationOptionSelectionPolicy.IsRatioConfirmed(result, "16:9"));
    }

    [Fact]
    public void RatioConfirmation_AcceptsExactClickedOptionDuringRerenderRace()
    {
        const string result = "{\"clicked\":false,\"selected\":\"\",\"wanted\":\"16:9\",\"option\":\"{\\\"clicked\\\":true,\\\"text\\\":\\\"16:9\\\"}\"}";

        Assert.True(GenerationOptionSelectionPolicy.IsRatioConfirmed(result, "16:9"));
    }

    [Fact]
    public void RatioConfirmation_AcceptsFullWidthColonClickedOption()
    {
        const string result = "{\"clicked\":false,\"selected\":\"\",\"wanted\":\"16:9\",\"option\":\"{\\\"clicked\\\":true,\\\"text\\\":\\\"16：9\\\"}\"}";

        Assert.True(GenerationOptionSelectionPolicy.IsRatioConfirmed(result, "16:9"));
    }

    [Fact]
    public void RatioConfirmation_AcceptsCurrentReadbackFromActionbarControl()
    {
        const string result = "{\"clicked\":true,\"selected\":\"\",\"wanted\":\"16:9\",\"current\":\"16:9\",\"openedRatioControl\":true,\"actionbarControl\":true}";

        Assert.True(GenerationOptionSelectionPolicy.IsRatioConfirmed(result, "16:9"));
    }

    [Fact]
    public void RatioConfirmation_AcceptsCurrentReadbackNestedInOpenedState()
    {
        const string result = "{\"clicked\":false,\"selected\":\"\",\"wanted\":\"16:9\",\"opened\":\"{\\\"clicked\\\":true,\\\"current\\\":\\\"16:9\\\",\\\"openedRatioControl\\\":true,\\\"actionbarControl\\\":true}\",\"option\":\"{\\\"clicked\\\":false}\"}";

        Assert.True(GenerationOptionSelectionPolicy.IsRatioConfirmed(result, "16:9"));
    }

    [Fact]
    public void RatioConfirmation_RejectsDifferentClickedOption()
    {
        const string result = "{\"clicked\":false,\"selected\":\"\",\"wanted\":\"16:9\",\"option\":\"{\\\"clicked\\\":true,\\\"text\\\":\\\"1:1\\\"}\"}";

        Assert.False(GenerationOptionSelectionPolicy.IsRatioConfirmed(result, "16:9"));
    }

    [Fact]
    public void DurationConfirmation_AcceptsExactClickedOptionDuringRerenderRace()
    {
        const string result = "{\"clicked\":false,\"selected\":\"\",\"wanted\":\"10\",\"option\":\"{\\\"clicked\\\":true,\\\"text\\\":\\\"10s\\\"}\"}";

        Assert.True(GenerationOptionSelectionPolicy.IsDurationConfirmed(result, "10"));
    }

    [Fact]
    public void RatioSelector_UsesComposerToolbarPathBeforeLegacyBottomScanning()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("string text4 = await SelectRatioOptionNearComposerAsync(cwv, wantedRatio);", source);
        Assert.Contains("text4 = await SelectRatioOptionNearComposerAsync(cwv, wantedRatio);", source);
        Assert.DoesNotContain("string text4 = await SelectRatioOptionAsync(cwv, wantedRatio);", source);
        Assert.DoesNotContain("text4 = await SelectRatioOptionAsync(cwv, wantedRatio);", source);
    }

    [Fact]
    public void RatioSelector_TriesHorizontalComposerToolbarScrollWhenRatioIsClipped()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("scrollableCandidates", source);
        Assert.Contains("scrollTrace", source);
        Assert.Contains("scroller.scrollLeft = pos", source);
        Assert.Contains("composerToolbar:true", source);
    }

    [Fact]
    public void GenerationOptionConfig_RetriesVideoModeWhenDurationOrRatioControlsAreMissing()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("videoRetryForDuration", source);
        Assert.Contains("durationRetry", source);
        Assert.Contains("videoRetryForRatio", source);
        Assert.Contains("ratioRetry", source);
    }

    [Fact]
    public void GenerationOptionConfig_HasComposerAnchoredFallbackForCompressedDolaToolbar()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("SelectGenerationOptionFromComposerToolbarAsync", source);
        Assert.Contains("SelectRatioOptionNearComposerAsync", source);
        Assert.Contains("trace.Add(\"ratio=\" + text4);", source);
        Assert.DoesNotContain("ratioComposerFallback", source);
        Assert.Contains("reason:kind + '_composer_control_not_found'", source);
        Assert.Contains("toolbarBand", source);
        Assert.Contains("toolbarTexts", source);
        Assert.Contains("visibleButtons", source);
        Assert.Contains("scrollableCandidates", source);
        Assert.Contains("scrollTrace", source);
        Assert.Contains("openedOverflow:true", source);
        Assert.Contains("url:location.href", source);
        Assert.Contains("viewport:[window.innerWidth,window.innerHeight]", source);
        Assert.Contains("composerToolbar:true", source);
        Assert.Contains("ClickPopupOptionByTextNearComposerAsync", source);
        Assert.Contains("string option = await ClickPopupOptionByTextNearComposerAsync(cwv, wanted);", source);
        Assert.Contains("reason:'popup_option_not_found'", source);
        Assert.Contains("scopedPopup:true", source);
        Assert.Contains("popupRoot", source);
        Assert.Contains("nearComposer", source);
        Assert.Contains("aria-checked", source);
        Assert.Contains("aria-pressed", source);
        Assert.Contains("aria-selected", source);
        Assert.Contains("selected && x.isChosen", source);
        Assert.Contains("findConfirmedValue", source);
        Assert.Contains(".filter(x => x.value && x.chosen)", source);
        Assert.Contains("cls:(clickable.className || '').toString().slice(0, 120)", source);
        Assert.DoesNotContain("ReadGenerationOptionLegacyAsync", source);
        Assert.DoesNotContain("bottomTexts", source);
        Assert.DoesNotContain("duration_control_not_found", source);
        Assert.DoesNotContain("ratio_control_not_found", source);
        Assert.Contains("private static Task<string> SelectDurationOptionAsync(CoreWebView2 cwv, string duration) =>", source);
        Assert.Contains("private static Task<string> SelectRatioOptionNearComposerAsync(CoreWebView2 cwv, string ratio) =>", source);
    }

    [Fact]
    public void GenerationOptionConfig_PreparesToolbarAndDismissesMenusBeforeDurationAndRatio()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("prepareDuration", source);
        Assert.Contains("prepareRatio", source);
        Assert.Contains("prepareRatioRetry", source);
        Assert.Contains("PrepareGenerationToolbarForOptionAsync", source);
        Assert.Contains("KeyboardEvent(type", source);
        Assert.Contains("key:'Escape'", source);
        Assert.Contains("scroller.scrollLeft = scrollRight ? scroller.scrollWidth : 0", source);
    }

    [Fact]
    public void GenerationOptionSelectors_AvoidEncodingSensitiveToolbarRegression()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));
        var policy = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "GenerationOptionSelectionPolicy.cs"));

        Assert.Contains("\\u89c6\\u9891\\u751f\\u6210", source);
        Assert.Contains("\\u66f4\\u591a", source);
        Assert.Contains("replace(/：/g, ':')", source);
        Assert.DoesNotContain("replace(/锛?g", source);
        Assert.Contains("Replace(\"\\uFF1A\", \":\", StringComparison.Ordinal)", policy);
    }

    [Fact]
    public void QuotaDetector_DoesNotTreatPositiveRemainingBalanceAsExhaustion()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("notEnoughByNumber", source);
        Assert.DoesNotContain("|| /今日剩余\\s*\\d+\\s*个\\s*视频生成\\s*额度/i.test(compactBody)", source);
    }

    [Fact]
    public void SingleTaskRetry_WakesSchedulerAfterResettingToPending()
    {
        var schedulerSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));
        var apiSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("public bool RetryTask(string taskId, out string error)", schedulerSource);
        Assert.Contains("QueueUpdated?.Invoke(\"retry\")", schedulerSource);
        Assert.Contains("TryProcessNext();", schedulerSource);
        Assert.Contains("_scheduler.RetryTask(request.TaskId, out var error)", apiSource);
    }

    [Fact]
    public void PromptInsertion_MustBeVerifiedBeforeSubmit()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("prompt_not_inserted", source);
        Assert.Contains("promptLooksFilled", source);
        Assert.Contains("range.selectNodeContents(targetInput)", source);
        Assert.Contains("window.__codexPromptFilled = looksFilled()", source);
    }

    [Fact]
    public void ApiSubmit_PersistsInlinePromptForRestartRetry()
    {
        var apiSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));
        var schedulerSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("PersistInlinePromptForRetry(task)", apiSource);
        Assert.Contains("tasks\", \"prompts", apiSource);
        Assert.Contains("NormalizeTask(task)", schedulerSource);
        Assert.Contains("ValidateTask(task)", schedulerSource);
    }

    [Fact]
    public void ApiSubmit_ResumesFailedDuplicateWithFreshPayload()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("CanResumeFailedDuplicate(existing, task, match)", source);
        Assert.Contains("HydrateFailedDuplicateFromSubmission(existing, task)", source);
        Assert.Contains("_scheduler.RetryTask(existing.AttemptIdentity, out var retryError)", source);
        Assert.Contains("该失败尝试已用新提交恢复并重新入队", source);
        Assert.Contains("existing.ReferenceImagePaths = incoming.ReferenceImagePaths.ToList()", source);
        Assert.Contains("existing.PromptPath = incoming.PromptPath", source);
    }

    [Fact]
    public void PublicTaskStatus_RepairsNonTerminalCompletedAtBeforeApiReads()
    {
        var schedulerSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));
        var apiSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("CompletedTime.HasValue", schedulerSource);
        Assert.Contains("TaskStatus.Pending", schedulerSource);
        Assert.Contains("TaskStatus.Retrying", schedulerSource);
        Assert.Contains("TaskStatus.AwaitingReconciliation", schedulerSource);
        Assert.Contains("CompletedTime = null", schedulerSource);
        Assert.Contains("_scheduler.RecoverTimedOutRunningTasks();", apiSource);
        Assert.Contains("proof = task.Status == TaskStatus.Completed", apiSource);
    }

    [Fact]
    public void TaskListApi_CanFilterHistoricalRecoveryNoiseForFactoryPolling()
    {
        var apiSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("activeOnly", apiSource);
        Assert.Contains("includeRecovery", apiSource);
        Assert.Contains("TaskStatus.ReadOnlyRecoveryRequired", apiSource);
    }

    [Fact]
    public void Startup_KeepsStaleNonTerminalReceiptsVisibleForFactoryStatus()
    {
        var schedulerSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("TaskStatus.Pending", schedulerSource);
        Assert.Contains("TaskStatus.Retrying", schedulerSource);
        Assert.Contains("TaskStatus.Running", schedulerSource);
        Assert.Contains("stale_nonterminal_receipt_after_restart", schedulerSource);
        Assert.Contains("TaskStatus.Failed", schedulerSource);
        Assert.DoesNotContain("ArchiveStaleNonTerminalReceipt(file, status)", schedulerSource);
    }

    [Fact]
    public void Base64ChunkDecoder_DecodesValidChunk()
    {
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("media-chunk"));

        Assert.True(Base64ChunkDecoder.TryDecode(payload, out byte[] bytes));
        Assert.Equal("media-chunk", Encoding.UTF8.GetString(bytes));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ordinary text")]
    [InlineData("https://cdn.example/video.mp4")]
    [InlineData("C:\\media\\video.mp4")]
    [InlineData("data:video/mp4;base64,AAAA")]
    public void Base64ChunkDecoder_RejectsNonChunkInputsWithoutThrowing(string payload)
    {
        Exception? exception = Record.Exception(() =>
        {
            Assert.False(Base64ChunkDecoder.TryDecode(payload, out byte[] bytes));
            Assert.Empty(bytes);
        });

        Assert.Null(exception);
    }

    [Fact]
    public void AwaitingReconciliation_IsPollingStateNotTerminalCompletion()
    {
        Assert.True(ReconciliationPolicy.ShouldContinuePolling(TaskStatus.AwaitingReconciliation));
        Assert.False(ReconciliationPolicy.ShouldNotifyTerminalCompletion(TaskStatus.AwaitingReconciliation));
    }

    [Fact]
    public void PassiveDolaCapture_DoesNotPublishImageBlobAsVideo()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "MainWindow.cs"));

        Assert.Contains("sourceTag", source);
        Assert.Contains("!sourceTag.Equals(\"VIDEO\"", source);
        Assert.Contains("!sourceTag.Equals(\"SOURCE\"", source);
        Assert.Contains("&& !/^(VIDEO|SOURCE)$/i.test(candidate.tagName || '')", source);
    }

    [Fact]
    public void BlobExtractor_RejectsFetchedImageBlobBeforeVideoFallback()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "BlobVideoExtractor.cs"));

        Assert.Contains("mime.startsWith('image/')", source);
        Assert.Contains("blob fetch returned image content", source);
    }

    [Fact]
    public void PageVideoScanner_AllowsOnlyVideoElementBlobCandidates()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("/^blob:/i.test(url)", source);
        Assert.Contains("/^(video|video-source)$/i.test(String(source || ''))", source);
        Assert.Contains("root.querySelectorAll('video').forEach", source);
    }

    [Fact]
    public void OutboxRecovery_RestoresReferenceImagesForRetryAndAudit()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("ReferenceImagePaths = ReadStringList(root", source);
        Assert.Contains("\"ReferenceImagePaths\", \"referenceImagePaths\", \"referenceImages\", \"reference_images\"", source);
    }

    [Fact]
    public void TaskListApi_ExposesTerminalErrorAndTimesForFactoryPolling()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("error = TaskScheduler.JsonSafeErrorText(t.LastError)", source);
        Assert.Contains("startedAt = t.StartTime", source);
        Assert.Contains("completedAt = t.CompletedTime", source);
        Assert.Contains("referenceImagePaths = t.ReferenceImagePaths", source);
    }

	[Fact]
	public void RatioSelector_TriesNestedPopupOpenerBeforeFailingReadback()
	{
		var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

		Assert.Contains("ClickNestedGenerationOptionOpenerAsync", source);
		Assert.Contains("nested_generation_option_opener_not_found", source);
		Assert.Contains("new[] { \"\\u6bd4\\u4f8b\", \"\\u753b\\u5e45\", \"\\u753b\\u9762\\u6bd4\\u4f8b\"", source);
		Assert.Contains("option = await ClickPopupOptionByTextNearComposerAsync(cwv, wanted);", source);
		Assert.Contains("return await ReadGenerationOptionAsync(cwv, normalizedKind, wantedValue.Trim(), opened, nested + \" | \" + option);", source);
	}

	[Fact]
	public void RatioSelector_UsesDolaVideoRatioActionbarControl()
	{
		var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

		Assert.Contains("data-input-engine-actionbar-control-key=\"video-ratio\"", source);
		Assert.Contains("actionbarControlByKey('video-ratio')", source);
		Assert.Contains("openedRatioControl:true", source);
		Assert.Contains("controlKey:'video-ratio'", source);
		Assert.Contains("actionbarControl:true", source);
	}

	[Fact]
	public void RatioSelector_OpensCompressedToolbarMoreBeforeNestedRatioPicker()
	{
		var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

		Assert.Contains("ClickOverflowMoreNearComposerAsync", source);
		Assert.Contains("overflowMore:true", source);
		Assert.Contains("overflow_more_not_found", source);
		Assert.Contains("x.exactMore || (x.hasMore && x.area <= 24000)", source);
		Assert.True(source.IndexOf("string overflow = await ClickOverflowMoreNearComposerAsync(cwv);", StringComparison.Ordinal) <
		            source.IndexOf("string nested = await ClickNestedGenerationOptionOpenerAsync(cwv, normalizedKind);", StringComparison.Ordinal));
	}

	[Fact]
	public void SpecReadbackFailureError_IsJsonSafeSummary()
	{
		var task = new VideoTask
		{
			AssignedAccountId = "dola-1",
			Duration = "10",
			Ratio = "16:9"
		};

		var error = TaskScheduler.BuildSpecReadbackFailureError(
			task,
			"https://www.dola.com/chat/1",
			"{\"reason\":\"ratio_composer_control_not_found\",\"toolbarTexts\":[\"10s\",\"更多\"],\"visibleButtons\":[{\"text\":\"参考图\"}]}");

		Assert.Contains("manager_dola_spec_control_readback_failed", error);
		Assert.Contains("reason=ratio_composer_control_not_found", error);
		Assert.Contains("toolbarTexts=10s|更多", error);
		Assert.DoesNotContain("{", error);
		Assert.DoesNotContain("\"", error);
		Assert.DoesNotContain("\\", error);
	}

	[Fact]
	public void LoginAudit_ExplainsQuotaBlockedReasonBySource()
	{
		var dir = MakeTempDir();
		try
		{
			var ledger = new QuotaLedger(dir);
			ledger.MarkExhausted("dola-ledger", "page said today limit reached");
			var account = new AccountInfo
			{
				Id = "dola-ledger",
				Name = "DOLA - ledger@example.com",
				Type = AccountType.Dola,
				LoginState = AccountLoginState.LoggedIn,
				LastLoginVerifiedAt = DateTime.Now
			};

			var item = ApiServer.AnalyzeAccountLoginReadiness(account, ledger);

			Assert.Equal("online_no_quota", item.Status);
			Assert.Equal("ledger_unconfirmed_quota_event", item.QuotaBlockedReason);
			Assert.True(item.QuotaBlockedByLedger);
			Assert.False(item.QuotaBlockedByCache);
		}
		finally
		{
			Cleanup(dir);
		}
	}

    [Fact]
    public void ApiSubmit_DoesNotReportSuccessUntilTaskIsRegistered()
    {
        var apiSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));
        var schedulerSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("accepted_submit_unreconciled_task_missing", apiSource);
        Assert.Contains("IsSubmitTaskRegistered(task.Id, task.AttemptIdentity)", apiSource);
        Assert.Contains("BuildUnreconciledSubmitResponse(task, duplicate: false, resumed: false)", apiSource);
        Assert.Contains("_scheduler.EnsureTaskReceiptCommitted(existing)", apiSource);
        Assert.Contains("if (!WriteTaskReceipt(task, success: false))", schedulerSource);

        var enqueueIndex = schedulerSource.IndexOf("_taskQueue.Add(task);", StringComparison.Ordinal);
        var receiptIndex = schedulerSource.IndexOf("if (!WriteTaskReceipt(task, success: false))", StringComparison.Ordinal);
        var pumpIndex = schedulerSource.IndexOf("TryProcessNext();", receiptIndex, StringComparison.Ordinal);
        Assert.True(enqueueIndex >= 0 && receiptIndex > enqueueIndex && pumpIndex > receiptIndex);
    }

    [Fact]
    public void Startup_RecoversFreshNonTerminalReceiptsButArchivesOldOnes()
    {
        var now = DateTime.Now;

        Assert.True(TaskScheduler.ShouldRecoverFreshNonTerminalReceipt(now.AddMinutes(-5), now.AddMinutes(-5), now));
        Assert.True(TaskScheduler.ShouldRecoverFreshNonTerminalReceipt(now.AddMinutes(-1), now.AddMinutes(-50), now));
        Assert.False(TaskScheduler.ShouldRecoverFreshNonTerminalReceipt(now.AddHours(-2), now.AddHours(-2), now));
    }

    [Fact]
    public void Startup_RequeuesRecoveredRunningReceiptsAsRetrying()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("recovered_running_receipt_after_restart", source);
        Assert.Contains("TaskStatus.Retrying", source);
        Assert.Contains("recovered_running_receipt_after_restart", source);
        Assert.Contains("SchedulePumpAfterDelayAsync(TimeSpan.FromSeconds(2", source);
    }

    [Fact]
    public void RetryTask_FailsWhenReceiptCannotBeCommitted()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("retry_task_receipt_commit_failed", source);
        Assert.Contains("out string error", source);
        Assert.Contains("LastError", source);
    }

    [Fact]
    public void TaskReceiptWritesUseAtomicTempReplacement()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("task.ReceiptPath + \".tmp\"", source);
        Assert.Contains("File.Replace", source);
        Assert.Contains("File.Move", source);
    }

    [Fact]
    public void Startup_StaleNonTerminalReceiptsRemainVisibleAsFailed()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("stale_nonterminal_receipt_after_restart", source);
        Assert.Contains("TaskStatus.Failed", source);
        Assert.DoesNotContain("ArchiveStaleNonTerminalReceipt(file, status);", source);
    }

    [Fact]
    public void RunningStateIsPersistedBeforeBrowserWorkStarts()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        var runningIndex = source.IndexOf("task.Status = TaskStatus.Running", StringComparison.Ordinal);
        var receiptIndex = source.IndexOf("WriteTaskReceipt(task, success: false);", runningIndex, StringComparison.Ordinal);
        var noAccountIndex = source.IndexOf("if (string.IsNullOrWhiteSpace(task.AssignedAccountId))", runningIndex, StringComparison.Ordinal);
        Assert.True(runningIndex >= 0 && receiptIndex > runningIndex && noAccountIndex > receiptIndex);
    }

    [Fact]
    public void TaskStatusApi_SupportsPreciseAttemptAndDigestReconciliation()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("GetTaskStatusAsync(NameValueCollection? query)", source);
        Assert.Contains("FirstQueryValue(query, \"task_id\", \"taskId\", \"id\")", source);
        Assert.Contains("FirstQueryValue(query, \"attemptIdentity\", \"attempt_identity\", \"attemptId\", \"attempt_id\")", source);
        Assert.Contains("FirstQueryValue(query, \"shotId\", \"shot_id\")", source);
        Assert.Contains("FirstQueryValue(query, \"promptDigest\", \"prompt_digest\")", source);
        Assert.Contains("latestTerminalAttempt", source);
        Assert.Contains("attempts = attempts.Select(BuildTaskDetail).ToList()", source);
        Assert.Contains("currentAttempt = BuildTaskDetail(task)", source);
    }

    [Fact]
    public void StatusApi_ExposesAccurateActiveBreakdown()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("pending = tasks.Count(t => t.Status == TaskStatus.Pending)", source);
        Assert.Contains("running = tasks.Count(t => t.Status == TaskStatus.Running)", source);
        Assert.Contains("retrying = tasks.Count(t => t.Status == TaskStatus.Retrying)", source);
        Assert.Contains("awaitingReconciliation = tasks.Count(t => t.Status == TaskStatus.AwaitingReconciliation)", source);
        Assert.Contains("activeTasks", source);
        Assert.Contains("completedToday", source);
        Assert.Contains("failedToday", source);
    }

    [Fact]
    public void CompletedTasks_ExposeLocalVideoProbeProof()
    {
        var apiSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));
        var validatorSource = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "VideoFileValidator.cs"));

        Assert.Contains("BuildVideoVerification", apiSource);
        Assert.Contains("sha256", apiSource);
        Assert.Contains("durationSec", apiSource);
        Assert.Contains("hasAudio", apiSource);
        Assert.Contains("probeOk", apiSource);
        Assert.Contains("verification = t.Status == TaskStatus.Completed ? BuildVideoVerification(t) : null", apiSource);
        Assert.Contains("DetailedProbeResult", validatorSource);
        Assert.Contains("\"stream=codec_type,width,height,duration,avg_frame_rate:format=duration\"", validatorSource);
        Assert.Contains("SHA256.HashData(stream)", validatorSource);
    }

    [Fact]
    public void ApiJsonResponses_AreUtf8Explicit()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("application/json; charset=utf-8", source);
        Assert.Contains("response.ContentEncoding = Encoding.UTF8", source);
        Assert.Contains("ResolveRequestBodyEncoding", source);
    }

    [Fact]
    public void Scheduler_ReservesQuotaBeforeConcurrentExecutionAndReleasesOnTerminal()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("_quotaReservationsByAttempt", source);
        Assert.Contains("_reservedQuotaUnitsByAccount", source);
        Assert.Contains("HasUnreservedQuota(a, platform, requiredQuotaUnits)", source);
        Assert.Contains("TryReserveQuotaForAttempt(task, leasedAccountId)", source);
        Assert.Contains("int remaining = _window.GetQuotaLedger().ResolveEffectiveRemaining(account.Id, account.PlatformRemainingQuota);", source);
        Assert.Contains("remaining >= 0 && remaining - reserved < requiredQuotaUnits", source);
        Assert.Contains("ReleaseQuotaReservationForAttempt(task.AttemptIdentity)", source);
        Assert.Contains("task.Status != TaskStatus.AwaitingReconciliation", source);
    }

    [Fact]
    public void DolaAccountHealthGate_SkipsBadAccountsBeforeTaskAttemptStarts()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("MaxAccountHealthChecksPerTask = 10", source);
        Assert.Contains("SelectHealthyAccountForTaskAsync(task", source);
        Assert.Contains("CheckDolaAccountHealthAsync", source);
        Assert.Contains("account_pool_temporarily_exhausted", source);
        Assert.Contains("login_expired", source);
        Assert.Contains("region_restricted", source);
        Assert.Contains("profile_unreachable", source);
        Assert.Contains("controls_missing", source);
        Assert.Contains("unstable_session", source);
        Assert.Contains("account-health.json", source);
        Assert.Contains("SkipAccountForTask(task, accountId)", source);
        Assert.Contains("where !IsAccountHealthCooldownOpen(a.Id)", source);
        Assert.Contains("ClassifyDolaAccountHealthPage(first, requireUploadControl: false)", source);
        Assert.Contains("ClassifyDolaAccountHealthPage(second, requireUploadControl: true)", source);
        Assert.True(source.IndexOf("task.AssignedAccountId = await SelectHealthyAccountForTaskAsync(task", StringComparison.Ordinal) <
                    source.IndexOf("TryReserveQuotaForAttempt(task, leasedAccountId)", StringComparison.Ordinal));
        Assert.True(source.IndexOf("task.AssignedAccountId = await SelectHealthyAccountForTaskAsync(task", StringComparison.Ordinal) <
                    source.IndexOf("this.TaskStarted?.Invoke(task)", StringComparison.Ordinal));
    }

    [Fact]
    public void TaskReceipts_WriteUtf8Explicitly()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "TaskScheduler.cs"));

        Assert.Contains("File.WriteAllText(text, JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8)", source);
        Assert.Contains("File.WriteAllText(text3, contents, Encoding.UTF8)", source);
        Assert.Contains("File.WriteAllText(text4, JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8)", source);
    }

    private static string FindSourceRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!string.IsNullOrWhiteSpace(dir))
        {
            var candidate = Path.Combine(dir, "src", "DaFangYue");
            if (Directory.Exists(candidate)) return Path.Combine(dir, "src");
            dir = Directory.GetParent(dir)?.FullName ?? "";
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src"));
    }

	private static string MakeTempDir()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dafangyue-tests-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	private static void Cleanup(string dir)
	{
		if (Directory.Exists(dir))
		{
			Directory.Delete(dir, recursive: true);
		}
	}
}

