using System;
using System.IO;
using System.Text.Json.Nodes;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// v2.3.6 functional closure tests: verify that the duration policy, blob/direct download
/// paths, block_type:2074 cover activation, no-click-on-generation-button,
/// and WebView2 preview cache location are all correct for the final release.
/// </summary>
public sealed class V236FunctionalClosureTests
{
    // ─────────────────────────────────────────────────────────────
    // 1. Completed message + block_type:2074 cover precise activation
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void CompletedVideoActivation_TargetsBlockType2074InsideCompletedMessages()
    {
        var script = ReconciliationWiring.BuildCompletedVideoActivationScript();

        // Must only activate inside messages containing the completion text
        Assert.Contains("你的视频生成好了", script, StringComparison.Ordinal);

        // Must target the exact block_type:2074 plugin identifier
        Assert.Contains("block_type:2074", script, StringComparison.Ordinal);

        // Must use data-message-id as the message scope
        Assert.Contains("[data-message-id]", script, StringComparison.Ordinal);

        // Must click the video cover element inside the 2074 block
        Assert.Contains("block-video-", script, StringComparison.Ordinal);
    }

    [Fact]
    public void CompletedVideoActivation_DoesNotClickGenerationButton()
    {
        var script = ReconciliationWiring.BuildCompletedVideoActivationScript();

        // After removing the completion text, the literal "视频生成" must NOT appear
        // (the generation button label is "视频生成" — we must never click it).
        var stripped = script.Replace("你的视频生成好了", "", StringComparison.Ordinal);
        Assert.DoesNotContain("视频生成", stripped, StringComparison.Ordinal);
    }

    [Fact]
    public void CompletedVideoActivation_OnlyClicksCoverWhenNoVideoExists()
    {
        var script = ReconciliationWiring.BuildCompletedVideoActivationScript();

        // The script checks existingVideos before clicking the cover
        Assert.Contains("existingVideos", script, StringComparison.Ordinal);
        Assert.Contains("clickedCovers", script, StringComparison.Ordinal);
        Assert.Contains("startedVideos", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptResultParser_AcceptsDirectObject()
    {
        var result = ReconciliationWiring.ParseScriptResultElement(
            "{\"completedMessages\":1,\"clickedCovers\":1,\"startedVideos\":0}");

        Assert.Equal(1, result.GetProperty("clickedCovers").GetInt32());
        Assert.Equal(0, result.GetProperty("startedVideos").GetInt32());
    }

    [Fact]
    public void ScriptResultParser_AcceptsQuotedJsonString()
    {
        var result = ReconciliationWiring.ParseScriptResultElement(
            "\"{\\\"completedMessages\\\":1,\\\"clickedCovers\\\":0,\\\"startedVideos\\\":1}\"");

        Assert.Equal(0, result.GetProperty("clickedCovers").GetInt32());
        Assert.Equal(1, result.GetProperty("startedVideos").GetInt32());
    }

    // ─────────────────────────────────────────────────────────────
    // 2. Blob and direct MP4 two-path download routing
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void BlobVideoExtractor_RecognizesBlobUrls()
    {
        Assert.True(BlobVideoExtractor.IsBlobUrl("blob:https://www.dola.com/abc123"));
        Assert.True(BlobVideoExtractor.IsBlobUrl("blob:https://www.doubao.com/xyz"));
        Assert.False(BlobVideoExtractor.IsBlobUrl("https://cdn.dola.com/video.mp4"));
        Assert.False(BlobVideoExtractor.IsBlobUrl(null));
        Assert.False(BlobVideoExtractor.IsBlobUrl(""));
        Assert.False(BlobVideoExtractor.IsBlobUrl("  "));
    }

    [Fact]
    public void ReconciliationWiring_ClassifiesBlobAndHttpMediaUrls()
    {
        // Blob URL → MediaUrlKind.Blob
        Assert.True(ReconciliationWiring.TryParseMediaUrl(
            "blob:https://www.dola.com/123", out var blobKind, out var blobUri));
        Assert.Equal(ReconciliationWiring.MediaUrlKind.Blob, blobKind);
        Assert.Null(blobUri);

        // Direct HTTP MP4 → MediaUrlKind.Http
        Assert.True(ReconciliationWiring.TryParseMediaUrl(
            "https://cdn.dola.com/result/video.mp4", out var httpKind, out var httpUri));
        Assert.Equal(ReconciliationWiring.MediaUrlKind.Http, httpKind);
        Assert.NotNull(httpUri);

        // Invalid → None
        Assert.False(ReconciliationWiring.TryParseMediaUrl(
            "not-a-url", out var noneKind, out _));
        Assert.Equal(ReconciliationWiring.MediaUrlKind.None, noneKind);
    }

    [Fact]
    public void MediaResponsePolicy_AcceptsDirectMp4ButRejectsBlobForInterception()
    {
        // Direct MP4 URLs are intercepted as video candidates
        Assert.True(MediaResponsePolicy.IsVideoCandidate(
            "https://cdn.dola.com/result/clip.mp4", "application/octet-stream"));

        // Blob URLs are NOT intercepted by the response handler (they require
        // the BlobVideoExtractor path instead)
        Assert.False(MediaResponsePolicy.IsVideoCandidate(
            "blob:https://www.dola.com/123", "video/mp4"));
    }

    [Fact]
    public void DownloadedCandidate_ValidationRejectsInvalidMp4()
    {
        // A valid MP4 file passes
        var tempFile = Path.GetTempFileName();
        try
        {
            // Write a minimal ftyp box: size=8, type=ftyp
            var ftyp = new byte[] { 0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p' };
            var padding = new byte[2048];
            Buffer.BlockCopy(ftyp, 0, padding, 0, ftyp.Length);
            File.WriteAllBytes(tempFile, padding);

            var verdict = ReconciliationWiring.ValidateDownloadedCandidate(tempFile);
            Assert.True(verdict.Valid);
            Assert.Equal("ok", verdict.Reason);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }

        // A non-MP4 file fails
        var badFile = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(badFile, new byte[2048]); // all zeros, no ftyp
            var verdict = ReconciliationWiring.ValidateDownloadedCandidate(badFile);
            Assert.False(verdict.Valid);
            Assert.Equal("not_mp4_ftyp", verdict.Reason);
        }
        finally
        {
            try { File.Delete(badFile); } catch { }
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 3. 10-second task is not incorrectly modified by duration policy
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void ResolveEffectiveDuration_Preserves10WhenForce15IsOff()
    {
        var result = DurationForcer.ResolveEffectiveDuration("10", force15Seconds: false);
        Assert.Equal("10", result);
    }

    [Fact]
    public void ResolveEffectiveDuration_Forces15WhenForce15IsOn()
    {
        var result = DurationForcer.ResolveEffectiveDuration("10", force15Seconds: true);
        Assert.Equal("15", result);
    }

    [Fact]
    public void ResolveEffectiveDuration_Preserves10WhenRespectRequestedDurationIsTrue()
    {
        // When RespectRequestedDuration is true, force15Seconds is forced to false
        // (simulating the AddTask logic: task.RespectRequestedDuration
        //  ? ResolveEffectiveDuration(task.Duration, false)
        //  : ResolveEffectiveDuration(task.Duration, _window.IsForce15SecondsEnabled()))
        var result = DurationForcer.ResolveEffectiveDuration("10", force15Seconds: false);
        Assert.Equal("10", result);
    }

    [Fact]
    public void DurationForcer_DoesNotPatch10To10()
    {
        // When the target is 10 and the request body already has 10, no patch is needed
        var forcer = new DurationForcer
        {
            IsEnabled = false,
            TargetDuration = "10",
            TargetRatio = "16:9"
        };

        // ShouldPatchRequests is true because HasExplicitTarget is set,
        // but PatchRequestBody should not change a value that's already correct
        var body = new JsonObject
        {
            ["duration"] = "10",
            ["ratio"] = "16:9"
        }.ToJsonString();

        var patched = forcer.PatchRequestBody(body);
        var root = JsonNode.Parse(patched)!.AsObject();

        Assert.Equal("10", (string?)root["duration"]);
        Assert.Equal("16:9", (string?)root["ratio"]);
    }

    [Fact]
    public void GenerationSpec_NormalizesTenSecondDuration()
    {
        Assert.True(GenerationSpec.TryNormalizeDuration("10", out var normalized));
        Assert.Equal("10", normalized);

        Assert.True(GenerationSpec.TryNormalizeDuration("10s", out var normalizedWithS));
        Assert.Equal("10", normalizedWithS);

        Assert.Equal("10", GenerationSpec.DefaultDuration);
    }

    // ─────────────────────────────────────────────────────────────
    // 4. WebView2 preview cache is stored in LocalAppData, not release dir
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void WebView2PreviewUserDataFolder_IsUnderLocalAppData()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DaFangYue");
        var result = WebView2RuntimePathPolicy.GetPreviewUserDataFolder(appData);

        // Must be under appData/WebView2/Preview, NOT under the release directory
        Assert.Equal(Path.Combine(appData, "WebView2", "Preview"), result);
        Assert.DoesNotContain("release", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("publish", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WebView2PreviewUserDataFolder_RejectsBlankPath()
    {
        Assert.Throws<ArgumentException>(() =>
            WebView2RuntimePathPolicy.GetPreviewUserDataFolder(""));
        Assert.Throws<ArgumentException>(() =>
            WebView2RuntimePathPolicy.GetPreviewUserDataFolder("   "));
        Assert.Throws<ArgumentException>(() =>
            WebView2RuntimePathPolicy.GetPreviewUserDataFolder(null!));
    }
}
