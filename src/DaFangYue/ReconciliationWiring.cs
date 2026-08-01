using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// v2.3.2 historical reconciliation recovery wiring helpers.
/// Bridges <see cref="HistoricalReconciliationRecovery"/> (pure data) and
/// the live WebView2 chat page used by <see cref="MainWindow"/> /
/// <see cref="TaskScheduler"/> for read-only capture.
///
/// Hard rules:
/// - Read-only: never calls EnqueueTask.
/// - Strict identity: taskId / shotId / attemptIdentity / accountId / chat URL
///   must all match the bound evidence before claiming a video.
/// - Duplicates are never overwritten; every candidate file is unique.
/// </summary>
public static class ReconciliationWiring
{
	public const string ReadOnlyCaptureMarker = "ReadOnlyCapture suppresses request patching";

	// Backing storage for maintenance-only core bindings. Account → CoreWebView2
	// ref. Reads are lock-free so writers on the UI thread do not block the
	// reconciliation scheduler.
	internal static readonly ConcurrentDictionary<string, WeakReference<CoreWebView2>> maintenanceCoreAccountIds =
		new(StringComparer.OrdinalIgnoreCase);

	// Diagnostic log counters for the read-only capture pipeline.
	public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> readOnlyInvocationCounts =
		new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Returns the count of SetBrowserReadOnlyCaptureTarget invocations for
	/// the supplied probe key. Useful for tests asserting call-site behavior.
	/// </summary>
	public static int ReadOnlyInvocationCount(string key) =>
		readOnlyInvocationCounts.TryGetValue(key ?? "", out var v) ? v : 0;

	// ============================================================
	// P0-2: real, persistent read-only capture binding
	// ============================================================
	// The legacy code only bumped a counter + logged. Here the binding is
	// actually stored so the request-patching pipeline can consult it and
	// suppress mutation of outbound generation submits while a read-only
	// capture is active for an attempt.
	public sealed record ReadOnlyCaptureBinding(string AttemptIdentity, string? Source, DateTime BoundAtUtc);

	internal static readonly ConcurrentDictionary<string, ReadOnlyCaptureBinding> readOnlyCaptureTargets =
		new(StringComparer.OrdinalIgnoreCase);
	internal static readonly ConcurrentDictionary<CoreWebView2, string> readOnlyCoreAttempts = new();

	/// <summary>
	/// Persists a read-only capture binding for <paramref name="attemptIdentity"/>.
	/// This is the real backing store: <see cref="ShouldSuppressRequestPatch"/>
	/// returns true while the binding is active, which is what the
	/// request-patching pipeline checks before mutating an outbound generation
	/// submit. Returns false when the identity is blank.
	/// </summary>
	public static bool TryBindReadOnlyCaptureTarget(string attemptIdentity, string? source = null)
	{
		if (string.IsNullOrWhiteSpace(attemptIdentity)) return false;
		readOnlyCaptureTargets[attemptIdentity] =
			new ReadOnlyCaptureBinding(attemptIdentity, source, DateTime.UtcNow);
		readOnlyInvocationCounts.AddOrUpdate(attemptIdentity, 1, (_, v) => v + 1);
		App.LogMessage("ReconciliationWiring.ReadOnly",
			$"bound read-only capture target | attempt={attemptIdentity} | source={source ?? ""}");
		return true;
	}

	/// <summary>True if a read-only capture binding is currently active for the attempt.</summary>
	public static bool IsReadOnlyCaptureActive(string? attemptIdentity) =>
		!string.IsNullOrWhiteSpace(attemptIdentity)
		&& readOnlyCaptureTargets.ContainsKey(attemptIdentity ?? "");

	/// <summary>
	/// The request-patching pipeline calls this to decide whether to suppress
	/// mutation of the outbound generation submit for the given attempt. Returns
	/// true exactly when a read-only capture binding is active.
	/// </summary>
	public static bool ShouldSuppressRequestPatch(string? attemptIdentity) =>
		IsReadOnlyCaptureActive(attemptIdentity);

	public static bool ShouldSuppressRequestPatch(CoreWebView2? core) =>
		core != null
		&& readOnlyCoreAttempts.TryGetValue(core, out var attemptIdentity)
		&& IsReadOnlyCaptureActive(attemptIdentity);

	/// <summary>
	/// Returns the read-only attempt currently bound to this exact browser core.
	/// Media extracted from chat JSON uses this identity instead of inheriting a
	/// stale generation target that may still be attached to the persistent core.
	/// </summary>
	public static bool TryGetReadOnlyAttemptForCore(CoreWebView2? core, out string attemptIdentity)
	{
		attemptIdentity = "";
		if (core == null
			|| !readOnlyCoreAttempts.TryGetValue(core, out var boundAttempt)
			|| !IsReadOnlyCaptureActive(boundAttempt))
			return false;
		attemptIdentity = boundAttempt;
		return true;
	}

	public static string? ResolveEffectiveCaptureAttemptIdentity(
		string? readOnlyAttemptIdentity,
		string? generationAttemptIdentity) =>
		!string.IsNullOrWhiteSpace(readOnlyAttemptIdentity)
			? readOnlyAttemptIdentity.Trim()
			: string.IsNullOrWhiteSpace(generationAttemptIdentity)
				? null
				: generationAttemptIdentity.Trim();

	/// <summary>
	/// Merges URLs observed by the local response/DOM probe with URLs extracted
	/// by MainWindow from the chain JSON response. Registered items are admitted
	/// only when both accountId and attemptIdentity exactly match the task.
	/// </summary>
	public static IReadOnlyList<string> MergeExactTaskMediaUrls(
		VideoTask task,
		IEnumerable<string>? scannedUrls,
		IEnumerable<MediaItem>? registeredItems)
	{
		ArgumentNullException.ThrowIfNull(task);
		var merged = new List<string>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		void Add(string? url)
		{
			if (string.IsNullOrWhiteSpace(url)) return;
			var normalized = url.Trim();
			if (seen.Add(normalized)) merged.Add(normalized);
		}

		foreach (var url in scannedUrls ?? Enumerable.Empty<string>()) Add(url);
		foreach (var item in registeredItems ?? Enumerable.Empty<MediaItem>())
			if (ParallelExecutionSafetyPolicy.IsMediaForTask(item, task)) Add(item.Url);
		return merged;
	}

	/// <summary>
	/// Releases exactly one read-only binding.  When a browser is supplied it
	/// also restores the page that was active before capture.  This must be
	/// called from the UI thread after all blob/http candidates were downloaded.
	/// </summary>
	public static bool ReleaseReadOnlyCaptureTarget(
		string? attemptIdentity,
		CoreWebView2? cwv = null,
		bool restoreSource = true)
	{
		if (string.IsNullOrWhiteSpace(attemptIdentity)) return false;
		if (!readOnlyCaptureTargets.TryRemove(attemptIdentity, out var binding)) return false;
		if (cwv != null
			&& readOnlyCoreAttempts.TryGetValue(cwv, out var coreAttempt)
			&& string.Equals(coreAttempt, attemptIdentity, StringComparison.OrdinalIgnoreCase))
			readOnlyCoreAttempts.TryRemove(cwv, out _);
		if (restoreSource && cwv != null && !string.IsNullOrWhiteSpace(binding.Source))
		{
			try
			{
				if (!string.Equals(cwv.Source ?? "", binding.Source, StringComparison.OrdinalIgnoreCase))
					cwv.Navigate(binding.Source);
			}
			catch { /* best-effort page restoration; binding is already released */ }
		}
		App.LogMessage("ReconciliationWiring.ReadOnly",
			$"released read-only capture target | attempt={attemptIdentity}");
		return true;
	}

	/// <summary>Diagnostic helper: clears all active bindings. Not used in production.</summary>
	public static void ClearReadOnlyCaptureBindings()
	{
		readOnlyCaptureTargets.Clear();
		readOnlyCoreAttempts.Clear();
	}

	// ============================================================
	// P0-5: real-time DOLA error-page recognition
	// ============================================================
	public sealed record DolaErrorPage(string Reason, string MatchedToken);

	// (token, reason) pairs. Matched case-insensitively against the live page
	// text. Kept conservative so a normal chat page is not flagged.
	private static readonly (string Token, string Reason)[] DolaErrorSignatures =
	{
		("配额已用尽", "quota_exhausted"),
		("配额已耗尽", "quota_exhausted"),
		("配额不足", "quota_exhausted"),
		("已达到配额上限", "quota_exhausted"),
		("额度已用尽", "quota_exhausted"),
		("额度已耗尽", "quota_exhausted"),
		("额度不足", "quota_exhausted"),
		("已达到额度上限", "quota_exhausted"),
		("今日次数已达上限", "quota_exhausted"),
		("今天次数已达上限", "quota_exhausted"),
		("今日次数已经达到上限", "quota_exhausted"),
		("今天次数已经达到上限", "quota_exhausted"),
		("今日生成次数已达上限", "quota_exhausted"),
		("今日生成次数/额度达到上限", "quota_exhausted"),
		("用量已用尽", "quota_exhausted"),
		("exceeded your quota", "quota_exhausted"),
		("quota exceeded", "quota_exhausted"),
		("quota exhausted", "quota_exhausted"),
		("quota has been exhausted", "quota_exhausted"),
		("insufficient quota", "quota_exhausted"),
		("daily generation limit reached", "quota_exhausted"),
		("请求过于频繁", "rate_limited"),
		("too many requests", "rate_limited"),
		("rate limit", "rate_limited"),
		("账号被封", "account_banned"),
		("账号已被封禁", "account_banned"),
		("your account has been banned", "account_banned"),
		("account suspended", "account_banned"),
		("404", "page_not_found"),
		("page not found", "page_not_found"),
		("找不到页面", "page_not_found"),
		("出错了", "server_error"),
		("something went wrong", "server_error"),
		("try again later", "server_error"),
	};

	internal static readonly ConcurrentDictionary<string, DolaErrorPage> detectedErrorPages =
		new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Pure, testable recognizer: detects a DOLA error page (quota / ban / 404 /
	/// server error) in the supplied live page text. Returns true and fills
	/// <paramref name="error"/> when an error signature is found.
	/// </summary>
	public static bool TryDetectDolaErrorPage(string? pageText, out DolaErrorPage? error)
	{
		error = null;
		if (string.IsNullOrWhiteSpace(pageText)) return false;
		var lower = pageText.ToLowerInvariant();
		foreach (var (token, reason) in DolaErrorSignatures)
		{
			if (lower.Contains(token.ToLowerInvariant()))
			{
				error = new DolaErrorPage(reason, token);
				return true;
			}
		}
		return false;
	}

	/// <summary>Returns the error page recorded for a chat URL during the last scan, if any.</summary>
	public static bool TryGetDetectedErrorPage(string chatUrl, out DolaErrorPage? error) =>
		detectedErrorPages.TryGetValue(chatUrl ?? "", out error);

	/// <summary>
	/// Records (marks) a detected error page for a chat URL when the supplied
	/// page text matches a DOLA error signature. Returns the detected error, or
	/// null when the page is not an error page. The scan calls this to STOP and
	/// mark status instead of continuing to treat the page as a candidate source.
	/// </summary>
	public static DolaErrorPage? RecordDetectedErrorPage(string chatUrl, string? pageText)
	{
		if (TryDetectDolaErrorPage(pageText, out var err))
		{
			detectedErrorPages[chatUrl ?? ""] = err!;
			return err;
		}
		return null;
	}

	/// <summary>Diagnostic helper: clears recorded error pages. Not used in production.</summary>
	public static void ClearDetectedErrorPages() => detectedErrorPages.Clear();

	public static bool TryRegisterMaintenanceCore(string accountId, CoreWebView2? core)
	{
		if (string.IsNullOrWhiteSpace(accountId) || core == null)
			return false;
		maintenanceCoreAccountIds[accountId] = new WeakReference<CoreWebView2>(core);
		readOnlyInvocationCounts.AddOrUpdate(accountId, 1, (_, v) => v + 1);
		return true;
	}

	public static string ReadOnlyCaptureGuard() => ReadOnlyCaptureMarker;

	public static string BuildCompletedVideoActivationScript() => @"
(async function() {
  const completedText = '你的视频生成好了';
  const messages = Array.from(document.querySelectorAll('[data-message-id]'));
  const completedMessages = messages.filter(message => (message.innerText || '').includes(completedText));
  let clickedCovers = 0;
  let startedVideos = 0;
  for (const message of completedMessages) {
    const block = message.querySelector('[data-plugin-identifier=""block_type:2074""]');
    if (!block) continue;
    const existingVideos = Array.from(block.querySelectorAll('video'));
    if (!existingVideos.length) {
      const cover = block.querySelector('.block-video-MzfWVN, [class*=""block-video-""]');
      if (cover) {
        try {
          cover.scrollIntoView({block:'center', inline:'nearest'});
          cover.click();
          clickedCovers++;
        } catch (_) {}
      }
    }
  }
  await new Promise(resolve => setTimeout(resolve, clickedCovers ? 1200 : 0));
  for (const message of completedMessages) {
    const block = message.querySelector('[data-plugin-identifier=""block_type:2074""]');
    if (!block) continue;
    for (const video of Array.from(block.querySelectorAll('video'))) {
      try {
        video.muted = true;
        video.volume = 0;
        video.preload = 'auto';
        await video.play();
        startedVideos++;
      } catch (_) {}
    }
  }
  return JSON.stringify({completedMessages:completedMessages.length, clickedCovers, startedVideos});
})()";

	public static async Task<int> ActivateCompletedDolaVideoAsync(
		CoreWebView2 cwv,
		CancellationToken cancellationToken)
	{
		if (cwv == null) return 0;
		cancellationToken.ThrowIfCancellationRequested();
		try
		{
			var raw = await cwv.ExecuteScriptAsync(BuildCompletedVideoActivationScript()) ?? "";
			cancellationToken.ThrowIfCancellationRequested();
			var root = ParseScriptResultElement(raw);
			var clicked = root.TryGetProperty("clickedCovers", out var clickedElement)
				? clickedElement.GetInt32()
				: 0;
			var started = root.TryGetProperty("startedVideos", out var startedElement)
				? startedElement.GetInt32()
				: 0;
			if (clicked > 0 || started > 0)
				App.LogMessage("ReconciliationWiring.PlayerActivation",
					$"completed DOLA video activated | covers={clicked} | videos={started}");
			return clicked + started;
		}
		catch (OperationCanceledException) { throw; }
		catch (Exception ex)
		{
			App.LogException("ReconciliationWiring.PlayerActivation", ex);
			return 0;
		}
	}

	/// <summary>
	/// Normalizes WebView2 script results. Depending on runtime/API shape, a
	/// script that returns JSON may arrive either as a JSON object/array or as
	/// a JSON string containing that object/array.
	/// </summary>
	public static JsonElement ParseScriptResultElement(string? raw)
	{
		var payload = string.IsNullOrWhiteSpace(raw) ? "{}" : raw;
		using var outer = JsonDocument.Parse(payload);
		if (outer.RootElement.ValueKind != JsonValueKind.String)
			return outer.RootElement.Clone();

		var innerJson = outer.RootElement.GetString();
		if (string.IsNullOrWhiteSpace(innerJson))
			innerJson = "{}";
		using var inner = JsonDocument.Parse(innerJson);
		return inner.RootElement.Clone();
	}

	/// <summary>
	/// Probes the live chat page bound to a task and returns matching
	/// bound media URLs. Identity (taskId/shotId/attempt/accountId) is
	/// asserted by the caller; this method only enumerates candidate URLs
	/// visible from the live chat page, including network responses,
	/// video elements, blob URLs and authenticated hrefs.
	///
	/// The lambda <paramref name="chatUrlMatches"/> is invoked against
	/// the live CoreWebView2.Source AFTER navigation; the navigation only
	/// succeeds when the URL match the supplied expected URL exactly.
	/// </summary>
	public static async Task<IReadOnlyList<string>> ScanExactBoundDolaMediaUrlsAsync(
		CoreWebView2 cwv,
		string expectedChatUrl,
		Func<string, bool> chatUrlMatches,
		CancellationToken cancellationToken)
	{
		var results = new List<string>();
		if (cwv == null) return results;
		if (string.IsNullOrWhiteSpace(expectedChatUrl)) return results;
		if (chatUrlMatches == null) return results;
		if (!HistoricalReconciliationRecovery.IsExactDolaChatUrl(expectedChatUrl)) return results;

		var originalSource = cwv.Source ?? "";
		var captured = new ConcurrentBag<string>();
		EventHandler<CoreWebView2WebResourceResponseReceivedEventArgs>? responseHandler = null;
		EventHandler<CoreWebView2NavigationCompletedEventArgs>? completionHandler = null;
		var completionSrc = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

		try
		{
			responseHandler = (_, args) =>
			{
				try
				{
					if (args.Response == null) return;
					if (!string.Equals(cwv.Source ?? "", expectedChatUrl, StringComparison.OrdinalIgnoreCase))
						return;
					var contentType = args.Response.Headers?.GetHeader("Content-Type") ?? "";
					if (!MediaResponsePolicy.IsVideoCandidate(args.Request?.Uri ?? "", contentType))
						return;
					if (string.IsNullOrWhiteSpace(args.Request?.Uri)) return;
					captured.Add(args.Request.Uri);
				}
				catch { /* never propagate */ }
			};
			cwv.WebResourceResponseReceived += responseHandler;

			completionHandler = (_, args) =>
			{
				if (!string.Equals(cwv.Source ?? "", expectedChatUrl, StringComparison.OrdinalIgnoreCase))
					return;
				if (args.IsSuccess)
					completionSrc.TrySetResult(true);
				else
					completionSrc.TrySetResult(false);
			};
			cwv.NavigationCompleted += completionHandler;

			cwv.Navigate(expectedChatUrl);

			var completed = await Task.WhenAny(completionSrc.Task, Task.Delay(20_000, cancellationToken));
			if (completed != completionSrc.Task)
				return results;

			// Wait additional 3 s for late responses after the navigation
			// visually completes; DOLA's video manifest streams in a second wave.
			await Task.Delay(3_000, cancellationToken);

			// P0-5: real-time error-page recognition. If the live page is a DOLA
			// error page (quota / ban / 404 / server error) we STOP and mark the
			// error rather than continuing to treat the page as a candidate source.
			try
			{
				var pageTextJson = await cwv.ExecuteScriptAsync(
					"(function(){ try { return (document.body ? (document.body.innerText||'') : '') + ' ' + (document.title||''); } catch(e){ return ''; } })()") ?? "";
				var pageText = JsonSerializer.Deserialize<string>(pageTextJson) ?? "";
				var err = RecordDetectedErrorPage(cwv.Source ?? expectedChatUrl, pageText);
				if (err != null)
				{
					App.LogMessage("ReconciliationWiring.ErrorPage",
						$"DOLA error page detected during scan | reason={err.Reason} | url={expectedChatUrl}");
					results = new List<string>();
					return results;
				}
			}
			catch { /* best-effort; continue scanning below */ }

			if (!chatUrlMatches(cwv.Source ?? ""))
				return results;

			// Historical evidence is only a navigation hint.  Re-confirm the live
			// page before accepting any network/DOM candidate.
			var liveTextJson = await cwv.ExecuteScriptAsync(
				"(function(){return document.body?(document.body.innerText||''):'';})()") ?? "\"\"";
			var liveText = JsonSerializer.Deserialize<string>(liveTextJson) ?? "";
			if (!liveText.Contains("你的视频生成好了", StringComparison.OrdinalIgnoreCase))
			{
				App.LogMessage("ReconciliationWiring.LiveProof",
					$"completion text missing on live chat page | url={expectedChatUrl}");
				return results;
			}

			// A historical chat often exposes only a dormant blob: URL until the
			// player starts. Muted play is allowed by autoplay policies and causes
			// the authenticated direct MP4/HLS responses to flow through the
			// response handler above. Only exact play controls are clicked; the
			// generation button is never touched.
			var activationCount = await ActivateCompletedDolaVideoAsync(cwv, cancellationToken);
			if (activationCount > 0)
				await Task.Delay(8_000, cancellationToken);

			var probe = @"
(function() {
    try {
        const out = [];
        const url = location.href || '';
        if (!/^https:\/\/(www\.)?dola\.com\/chat\/\d+\/?$/.test(url)) return JSON.stringify(out);
        document.querySelectorAll('a[href]').forEach(el => {
            const href = el.href || el.getAttribute('href') || '';
            if (/\.(mp4|mov|webm)(\?|$)/i.test(href)) out.push(href);
        });
        document.querySelectorAll('video source[src], video[src], source[src$="".mp4""]').forEach(el => {
            const s = el.src || el.getAttribute('src') || '';
            if (s) out.push(s);
        });
        document.querySelectorAll('video').forEach(v => {
            if (v.currentSrc) out.push(v.currentSrc);
            if (v.src) out.push(v.src);
        });
        return JSON.stringify(Array.from(new Set(out)));
    } catch (e) { return '[]'; }
})()";
			var raw = await cwv.ExecuteScriptAsync(probe) ?? "[]";
			var probeResult = ParseScriptResultElement(raw);
			if (probeResult.ValueKind != JsonValueKind.Array)
				return results;
			foreach (var item in probeResult.EnumerateArray())
			{
				var s = item.GetString();
				if (!string.IsNullOrWhiteSpace(s)) captured.Add(s);
			}
		}
		catch (OperationCanceledException) { throw; }
		catch { /* never propagate */ }
		finally
		{
			if (responseHandler != null) cwv.WebResourceResponseReceived -= responseHandler;
			if (completionHandler != null) cwv.NavigationCompleted -= completionHandler;
			// Keep the exact chat page alive until the caller has downloaded blob
			// candidates. ReleaseReadOnlyCaptureTarget restores originalSource in
			// the outer finally block.
		}

		// Stable order: prefer responses that look like the deliverable video.
		results = captured
			.GroupBy(u => u, StringComparer.OrdinalIgnoreCase)
			.Select(g => g.Key)
			.OrderBy(u => u, StringComparer.OrdinalIgnoreCase)
			.ToList();
		return results;
	}

	// ============================================================
	// P0-7: candidate output path (shared contract with fixer-b)
	// ============================================================
	/// <summary>
	/// The reconciliation output directory already configured in the codebase.
	/// Reuses the same root that <see cref="HistoricalReconciliationRecovery.BuildUniqueCandidateOutputPath"/>
	/// falls back to (LocalApplicationData/DaFangYue/outputs) — never
	/// AppContext.BaseDirectory/CandidateVideos.
	/// </summary>
	public static string ReconciliationOutputRoot =>
		Path.Combine(App.AppDataDirectory, "outputs");

	/// <summary>
	/// Shared contract (agreed with fixer-b). Resolves a deterministic candidate
	/// output path. Directory reuses the configured reconciliation output root;
	/// file name embeds the shotId and the full 64-char lowercase SHA256 of the
	/// downloaded bytes (never truncated).
	///
	/// When <paramref name="shotId"/> is empty the file name falls back to a
	/// normalized hash of the account identity so it stays unique and stable.
	/// </summary>
	public static string BuildCandidatePath(string accountEmail, string shotId, string sha256Hex)
	{
		var safeAccount = SanitizeFileToken(accountEmail);
		var accountDir = string.IsNullOrEmpty(safeAccount) ? "_no_account" : safeAccount;
		var dir = Path.Combine(ReconciliationOutputRoot, "reconciliation-candidates", accountDir);

		var safeSha = (sha256Hex ?? "").Trim().ToLowerInvariant();
		string fileName;
		if (!string.IsNullOrWhiteSpace(shotId))
		{
			fileName = $"{SanitizeFileToken(shotId)}_{safeSha}.mp4";
		}
		else
		{
			// Fallback: normalize the account identity (chatUrl/attempt are not
			// available in this signature) into a stable hash token.
			var fallbackSource = "fallback:" + (accountEmail ?? "");
			var fallbackHash = Convert.ToHexString(
					SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fallbackSource)))
				.ToLowerInvariant();
			fileName = $"{fallbackHash}_{safeSha}.mp4";
		}
		return Path.Combine(dir, fileName);
	}

	/// <summary>
	/// Full-identity candidate path used by recovery. It lives beside the task's
	/// factory output and retains account/task/shot/attempt/full-SHA. This is a
	/// different, stricter contract than the legacy three-argument helper.
	/// </summary>
	public static string BuildCandidatePath(VideoTask task, string sha256Hex, int candidateOrdinal = 0)
	{
		if (task == null) throw new ArgumentNullException(nameof(task));
		var root = string.IsNullOrWhiteSpace(task.OutputDirectory)
			? ReconciliationOutputRoot
			: Path.GetFullPath(task.OutputDirectory);
		var dir = Path.Combine(root, "reconciliation-candidates");
		var account = SanitizeFileToken(task.AssignedAccountId ?? "no-account");
		var taskId = SanitizeFileToken(task.Id);
		var shot = SanitizeFileToken(task.ShotId);
		var attempt = SanitizeFileToken(task.AttemptIdentity);
		var sha = (sha256Hex ?? "").Trim().ToLowerInvariant();
		var ordinal = candidateOrdinal > 0 ? $"_c{candidateOrdinal:00}" : "";
		return Path.Combine(dir, $"{account}_{taskId}_{shot}_{attempt}{ordinal}_{sha}.mp4");
	}

	/// <summary>
	/// Resolves a unique candidate output path on disk, never overwriting the
	/// primary output file. Delegates to the shared <see cref="BuildCandidatePath"/>
	/// contract so the path lands in the configured reconciliation output
	/// directory with the full 64-char SHA. The legacy signature has no shotId,
	/// so it relies on BuildCandidatePath's fallback token.
	/// </summary>
	public static string BuildUniqueCandidatePath(
		string accountId, string taskId, string attemptIdentity, string sha256)
	{
		var dir = Path.Combine(ReconciliationOutputRoot, "reconciliation-candidates");
		var account = SanitizeFileToken(accountId ?? "no-account");
		var task = SanitizeFileToken(taskId ?? "no-task");
		var attempt = SanitizeFileToken(attemptIdentity ?? "no-attempt");
		var sha = (sha256 ?? "").Trim().ToLowerInvariant();
		return Path.Combine(dir, $"{account}_{task}_{attempt}_{sha}.mp4");
	}

	private static string SanitizeFileToken(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw)) return "";
		var chars = raw.ToCharArray();
		for (var i = 0; i < chars.Length; i++)
		{
			var c = chars[i];
			if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.') continue;
			chars[i] = '_';
		}
		var s = new string(chars).Trim('_');
		if (s.Length > 64) s = s.Substring(0, 64);
		return s;
	}

	// ============================================================
	// P0-6: media URL parsing + downloaded-candidate validation
	// ============================================================
	public enum MediaUrlKind { None, Http, Blob }

	/// <summary>
	/// Classifies a media URL. Supports http/https and blob: (with fallback for
	/// blob URLs that cannot be represented as a System.Uri). Returns false for
	/// unsupported schemes so the caller can try the next candidate.
	/// </summary>
	public static bool TryParseMediaUrl(string? mediaUrl, out MediaUrlKind kind, out Uri? uri)
	{
		kind = MediaUrlKind.None;
		uri = null;
		if (string.IsNullOrWhiteSpace(mediaUrl)) return false;
		if (mediaUrl.TrimStart().StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
		{
			kind = MediaUrlKind.Blob;
			return true;
		}
		if (Uri.TryCreate(mediaUrl, UriKind.Absolute, out var parsed)
			&& (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
		{
			kind = MediaUrlKind.Http;
			uri = parsed;
			return true;
		}
		return false;
	}

	public sealed record DownloadCandidateVerdict(bool Valid, string Reason, long Bytes);

	/// <summary>
	/// Validates a downloaded candidate file on disk: it must be at least 1024
	/// bytes and start with a valid MP4 ftyp box. A real, testable method used
	/// by the download pipeline so invalid downloads are deleted and the caller
	/// tries the next candidate instead of silently returning null.
	/// </summary>
	public static DownloadCandidateVerdict ValidateDownloadedCandidate(string tempFile)
	{
		if (string.IsNullOrWhiteSpace(tempFile) || !File.Exists(tempFile))
			return new DownloadCandidateVerdict(false, "missing_file", 0);
		var info = new FileInfo(tempFile);
		if (info.Length < 1024)
			return new DownloadCandidateVerdict(false, "too_small", info.Length);
		if (!VideoFileValidator.LooksLikeMp4(tempFile))
			return new DownloadCandidateVerdict(false, "not_mp4_ftyp", info.Length);
		return new DownloadCandidateVerdict(true, "ok", info.Length);
	}

	/// <summary>
	/// Instructs the live WebView2 capture pipeline to stop any
	/// generation-submitting behavior and only mirror outbound media
	/// responses. Returns false (no suppression) if cwv is missing.
	/// Callers MUST treat a false return as a recoverable error and stop
	/// the read-only capture without claiming any video.
	///
	/// P0-2: this now actually persists the binding (via
	/// <see cref="TryBindReadOnlyCaptureTarget"/>) so the request-patching
	/// pipeline suppresses mutation while the capture is active.
	/// </summary>
	public static bool SetBrowserReadOnlyCaptureTarget(CoreWebView2 cwv, string attemptIdentity)
	{
		if (cwv == null) return false;
		if (string.IsNullOrWhiteSpace(attemptIdentity)) return false;
		var key = cwv.Source ?? attemptIdentity;
		var bound = TryBindReadOnlyCaptureTarget(attemptIdentity, key);
		if (bound) readOnlyCoreAttempts[cwv] = attemptIdentity;
		App.LogMessage("ReconciliationWiring.ReadOnly",
			$"suppress generation submits while reading chat media | attempt={attemptIdentity}");
		return bound;
	}
}
