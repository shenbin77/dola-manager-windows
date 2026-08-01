using System;
using System.IO;
using System.Linq;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Real-behavior tests for P0-2 / P0-5 / P0-6 / P0-7.
/// Every test calls a real production method and asserts on the real output
/// or persisted state. No source-code string assertions are used.
/// </summary>
public class P0_2_5_6_7_RealTests : IDisposable
{
	private const string FullSha =
		"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

	public P0_2_5_6_7_RealTests()
	{
		// Isolate shared static state between tests.
		ReconciliationWiring.ClearReadOnlyCaptureBindings();
		ReconciliationWiring.ClearDetectedErrorPages();
	}

	public void Dispose()
	{
		ReconciliationWiring.ClearReadOnlyCaptureBindings();
		ReconciliationWiring.ClearDetectedErrorPages();
		GC.SuppressFinalize(this);
	}

	// ===================== P0-2: read-only capture binding =====================

	[Fact]
	public void ReadOnlyCapture_BlankAttempt_Rejected()
	{
		Assert.False(ReconciliationWiring.TryBindReadOnlyCaptureTarget(""));
		Assert.False(ReconciliationWiring.TryBindReadOnlyCaptureTarget("   "));
	}

	[Fact]
	public void ReadOnlyCapture_Binding_IsPersistedAndSuppressesPatch()
	{
		var attempt = "attempt-p0-2-" + Guid.NewGuid().ToString("N");

		// Before binding: not active, patch NOT suppressed.
		Assert.False(ReconciliationWiring.IsReadOnlyCaptureActive(attempt));
		Assert.False(ReconciliationWiring.ShouldSuppressRequestPatch(attempt));

		// Bind via the real persistence method.
		Assert.True(ReconciliationWiring.TryBindReadOnlyCaptureTarget(attempt, "https://www.dola.com/chat/123"));

		// After binding: active and the request-patching pipeline would suppress.
		Assert.True(ReconciliationWiring.IsReadOnlyCaptureActive(attempt));
		Assert.True(ReconciliationWiring.ShouldSuppressRequestPatch(attempt));

		// A different (unbound) attempt must not be suppressed.
		Assert.False(ReconciliationWiring.ShouldSuppressRequestPatch("other-attempt-" + Guid.NewGuid()));
	}

	[Fact]
	public void ReadOnlyCapture_CoreWebView2Overload_RejectsNullCore()
	{
		// Boundary: without a real CoreWebView2 the binding cannot be created.
		// (CoreWebView2 is a COM RCW and cannot be constructed in unit tests;
		// the persistence logic is exercised by TryBindReadOnlyCaptureTarget.)
		Assert.False(ReconciliationWiring.SetBrowserReadOnlyCaptureTarget(null!, "attempt-x"));
	}

	[Fact]
	public void ReadOnlyCapture_ClearingRemovesBinding()
	{
		var attempt = "attempt-clear-" + Guid.NewGuid().ToString("N");
		ReconciliationWiring.TryBindReadOnlyCaptureTarget(attempt);
		Assert.True(ReconciliationWiring.IsReadOnlyCaptureActive(attempt));

		ReconciliationWiring.ClearReadOnlyCaptureBindings();
		Assert.False(ReconciliationWiring.IsReadOnlyCaptureActive(attempt));
		Assert.False(ReconciliationWiring.ShouldSuppressRequestPatch(attempt));
	}

	// ===================== P0-5: error-page recognition =====================

	[Theory]
	[InlineData("您的配额已用尽，请稍后再试", "quota_exhausted")]
	[InlineData("Your account has been banned for policy violation", "account_banned")]
	[InlineData("404 Page Not Found", "page_not_found")]
	[InlineData("Something went wrong, try again later", "server_error")]
	[InlineData("请求过于频繁，请稍后重试 (rate limit)", "rate_limited")]
	public void DolaErrorPage_Recognized(string pageText, string expectedReason)
	{
		var detected = ReconciliationWiring.TryDetectDolaErrorPage(pageText, out var error);
		Assert.True(detected);
		Assert.NotNull(error);
		Assert.Equal(expectedReason, error!.Reason);
	}

	[Fact]
	public void DolaErrorPage_NormalChatPage_NotFlagged()
	{
		var normalPages = new[]
		{
			"Your video is ready. You can download it now. 你的视频生成好了",
			"你的视频生成好了。当前额度 20，可在用量中查看明细。",
			"视频已完成，账户页面可查看配额、额度与用量说明。",
		};
		foreach (var normal in normalPages)
			Assert.False(ReconciliationWiring.TryDetectDolaErrorPage(normal, out _));
		Assert.False(ReconciliationWiring.TryDetectDolaErrorPage("", out _));
		Assert.False(ReconciliationWiring.TryDetectDolaErrorPage(null, out _));
	}

	[Theory]
	[InlineData("今日额度已耗尽，请明日再试")]
	[InlineData("额度不足，无法继续生成")]
	[InlineData("今日生成次数已达上限")]
	[InlineData("今日次数已达上限")]
	[InlineData("今天次数已达上限")]
	[InlineData("今日次数已经达到上限")]
	[InlineData("Your quota has been exhausted")]
	[InlineData("Daily generation limit reached")]
	public void DolaErrorPage_ExplicitQuotaExhaustion_IsFlagged(string pageText)
	{
		Assert.True(ReconciliationWiring.TryDetectDolaErrorPage(pageText, out var error));
		Assert.Equal("quota_exhausted", error!.Reason);
	}

	[Theory]
	[InlineData("ERROR:今日次数已达上限")]
	[InlineData("ERROR:今天次数已经达到上限，请明天再来")]
	[InlineData("ERROR:quota_exhausted:今日次数已达上限")]
	[InlineData("ERROR:ambiguous_submit_timeout:提交已接受但结果待对账；今日次数已达上限")]
	public void QuotaExhaustion_NeverEntersAwaitingReconciliation(string error)
	{
		Assert.True(TaskScheduler.IsQuotaInsufficientError(error));
		Assert.False(TaskScheduler.ShouldEnterAwaitingReconciliation(error));
	}

	[Fact]
	public void GenuineAmbiguousSubmission_StillEntersAwaitingReconciliation()
	{
		const string error = "ERROR:ambiguous_submit_timeout:提交已接受但结果待对账";
		Assert.False(TaskScheduler.IsQuotaInsufficientError(error));
		Assert.True(TaskScheduler.ShouldEnterAwaitingReconciliation(error));
	}

	[Fact]
	public void DolaErrorPage_ScanMarksStatus_AndStops()
	{
		var chatUrl = "https://www.dola.com/chat/999";
		const string quotaPage = "Quota exceeded: you have used up your daily generation quota";

		// The method the live scan calls: it records the error and returns it.
		var recorded = ReconciliationWiring.RecordDetectedErrorPage(chatUrl, quotaPage);
		Assert.NotNull(recorded);
		Assert.Equal("quota_exhausted", recorded!.Reason);

		// The recorded error is queryable (this is how the scan "marks status").
		Assert.True(ReconciliationWiring.TryGetDetectedErrorPage(chatUrl, out var stored));
		Assert.Equal("quota_exhausted", stored!.Reason);

		// A healthy page is NOT recorded.
		Assert.Null(ReconciliationWiring.RecordDetectedErrorPage("https://www.dola.com/chat/1", "your video is ready"));
		Assert.False(ReconciliationWiring.TryGetDetectedErrorPage("https://www.dola.com/chat/1", out _));
	}

	// ===================== P0-6: download URL parsing + validation =====================

	[Theory]
	[InlineData("https://v3-dola.example.com/video_gen/result?id=1", ReconciliationWiring.MediaUrlKind.Http, true)]
	[InlineData("http://cdn.example.com/clip.mp4", ReconciliationWiring.MediaUrlKind.Http, true)]
	[InlineData("blob:https://www.dola.com/abc123-def456", ReconciliationWiring.MediaUrlKind.Blob, true)]
	[InlineData("ftp://example.com/x.mp4", ReconciliationWiring.MediaUrlKind.None, false)]
	[InlineData("not a url", ReconciliationWiring.MediaUrlKind.None, false)]
	[InlineData("", ReconciliationWiring.MediaUrlKind.None, false)]
	public void MediaUrl_Parsing_ClassifiesScheme(string url, ReconciliationWiring.MediaUrlKind expected, bool parsed)
	{
		var ok = ReconciliationWiring.TryParseMediaUrl(url, out var kind, out var uri);
		Assert.Equal(parsed, ok);
		Assert.Equal(expected, kind);
		if (expected == ReconciliationWiring.MediaUrlKind.Http)
		{
			Assert.NotNull(uri);
			Assert.True(uri!.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
		}
		else
		{
			Assert.Null(uri);
		}
	}

	[Fact]
	public void ValidateCandidate_TooSmall_Rejected()
	{
		var file = Path.GetTempFileName();
		try
		{
			// 100 bytes < 1024 threshold.
			File.WriteAllBytes(file, new byte[100]);
			var v = ReconciliationWiring.ValidateDownloadedCandidate(file);
			Assert.False(v.Valid);
			Assert.Equal("too_small", v.Reason);
			Assert.Equal(100, v.Bytes);
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public void ValidateCandidate_NotMp4_Rejected()
	{
		var file = Path.GetTempFileName();
		try
		{
			// >= 1024 bytes but no ftyp box (HTML-ish content).
			var bytes = new byte[2048];
			var text = System.Text.Encoding.ASCII.GetBytes("<html><body>not a video</body></html>");
			Array.Copy(text, bytes, Math.Min(text.Length, bytes.Length));
			File.WriteAllBytes(file, bytes);
			var v = ReconciliationWiring.ValidateDownloadedCandidate(file);
			Assert.False(v.Valid);
			Assert.Equal("not_mp4_ftyp", v.Reason);
		}
		finally { File.Delete(file); }
	}

	[Fact]
	public void ValidateCandidate_ValidMp4_Accepted()
	{
		var file = Path.GetTempFileName();
		try
		{
			var bytes = new byte[2048];
			// ISO-BMFF: 4-byte box size then "ftyp" at offset 4.
			bytes[0] = 0; bytes[1] = 0; bytes[2] = 0; bytes[3] = 0x20;
			bytes[4] = (byte)'f'; bytes[5] = (byte)'t'; bytes[6] = (byte)'y'; bytes[7] = (byte)'p';
			bytes[8] = (byte)'i'; bytes[9] = (byte)'s'; bytes[10] = (byte)'o'; bytes[11] = (byte)'m';
			File.WriteAllBytes(file, bytes);
			var v = ReconciliationWiring.ValidateDownloadedCandidate(file);
			Assert.True(v.Valid);
			Assert.Equal("ok", v.Reason);
			Assert.Equal(2048, v.Bytes);
		}
		finally { File.Delete(file); }
	}

	// ===================== P0-7: candidate path contract =====================

	[Fact]
	public void BuildCandidatePath_UsesConfiguredRoot_WithShotId_AndFullSha()
	{
		const string account = "user@dola.com";
		const string shot = "001";

		var path = ReconciliationWiring.BuildCandidatePath(account, shot, FullSha);

		// Directory reuses the configured reconciliation output root.
		Assert.StartsWith(ReconciliationWiring.ReconciliationOutputRoot, path);
		Assert.Contains("reconciliation-candidates", path);
		// Per-account subfolder (email sanitized: '@' -> '_').
		Assert.Contains("user_dola.com", path);

		// File name embeds shotId and the full 64-char SHA (not truncated).
		var fileName = Path.GetFileName(path);
		Assert.Equal($"{shot}_{FullSha}.mp4", fileName);
		Assert.Contains(FullSha, fileName);
		// The full (untruncated) 64-char SHA is required; the exact file-name
		// equality above (line 225) already fails if it were truncated, so a
		// truncated SHA can never slip through. Guard the assumed length too.
		Assert.Equal(64, FullSha.Length);
	}

	[Fact]
	public void BuildCandidatePath_EmptyShotId_FallsBackToAccountHash()
	{
		var path = ReconciliationWiring.BuildCandidatePath("acc-1", "", FullSha);
		var fileName = Path.GetFileName(path);
		// Fallback: file name is "<hash>_<sha>.mp4", still ends with full sha.
		Assert.EndsWith("_" + FullSha + ".mp4", fileName);
		Assert.Contains("reconciliation-candidates", path);
		Assert.Contains("acc-1", path);
	}

	[Fact]
	public void BuildUniqueCandidatePath_DelegatesToContract_FullSha()
	{
		// Legacy signature has no shotId, so it routes through the contract's
		// fallback. The path must still land in the configured directory and
		// carry the full (untruncated) SHA.
		var path = ReconciliationWiring.BuildUniqueCandidatePath("acc-1", "task-1", "shot:1:1", FullSha);
		Assert.StartsWith(ReconciliationWiring.ReconciliationOutputRoot, path);
		Assert.Contains("reconciliation-candidates", path);
		Assert.Contains("acc-1", path);
		Assert.EndsWith("_" + FullSha + ".mp4", Path.GetFileName(path));

		// Determinism: same inputs -> same canonical path.
		var again = ReconciliationWiring.BuildUniqueCandidatePath("acc-1", "task-1", "shot:1:1", FullSha);
		Assert.Equal(path, again);

		// Different SHA -> different path.
		var other = ReconciliationWiring.BuildUniqueCandidatePath("acc-1", "task-1", "shot:1:1",
			"fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210");
		Assert.NotEqual(path, other);
	}

	[Fact]
	public void BuildCandidatePath_NeverUsesAppBaseDirectory()
	{
		var path = ReconciliationWiring.BuildCandidatePath("acc-1", "001", FullSha);
		Assert.DoesNotContain("CandidateVideos", path);
		Assert.DoesNotContain(AppContext.BaseDirectory, path);
	}
}
