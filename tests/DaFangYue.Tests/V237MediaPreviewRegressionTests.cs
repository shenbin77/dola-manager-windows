using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public sealed class V237MediaPreviewRegressionTests
{
    [Fact]
    public void SidePanelPreview_ReusesOneWebViewInitializationTask()
    {
        var source = ReadMainWindowSource();

        Assert.Contains("private Task? _mediaPreviewInitializationTask;", source, StringComparison.Ordinal);
        Assert.Contains("private CoreWebView2Environment? _mediaPreviewEnvironment;", source, StringComparison.Ordinal);
        Assert.Contains("initializationTask = _mediaPreviewInitializationTask;", source, StringComparison.Ordinal);
        Assert.Contains("_mediaPreviewInitializationTask = initializationTask;", source, StringComparison.Ordinal);
        Assert.Contains("await EnsureMediaPreviewWebViewInitializedAsync();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SidePanelPreview_DoesNotReinitializeAnExistingCoreWebView2()
    {
        var source = ReadMainWindowSource();
        var helperStart = source.IndexOf(
            "private async Task EnsureMediaPreviewWebViewInitializedAsync()",
            StringComparison.Ordinal);
        var coreStart = source.IndexOf(
            "private async Task InitializeMediaPreviewWebViewCoreAsync()",
            helperStart,
            StringComparison.Ordinal);
        var helper = source.Substring(helperStart, coreStart - helperStart);

        Assert.True(helperStart >= 0);
        Assert.True(coreStart > helperStart);
        Assert.Contains("if (MediaPreviewWebView.CoreWebView2 != null)", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreWebView2Environment.CreateAsync", helper, StringComparison.Ordinal);
    }

    [Fact]
    public void SidePanelPreview_AllowsRetryAfterInitializationFailure()
    {
        var source = ReadMainWindowSource();
        var helperStart = source.IndexOf(
            "private async Task EnsureMediaPreviewWebViewInitializedAsync()",
            StringComparison.Ordinal);
        var coreStart = source.IndexOf(
            "private async Task InitializeMediaPreviewWebViewCoreAsync()",
            helperStart,
            StringComparison.Ordinal);
        var helper = source.Substring(helperStart, coreStart - helperStart);

        Assert.Contains("catch", helper, StringComparison.Ordinal);
        Assert.Contains("_mediaPreviewInitializationTask = null;", helper, StringComparison.Ordinal);
        Assert.Contains("throw;", helper, StringComparison.Ordinal);
    }

    [Fact]
    public void SidePanelPreview_RetryReusesTheSameEnvironment()
    {
        var source = ReadMainWindowSource();
        var coreStart = source.IndexOf(
            "private async Task InitializeMediaPreviewWebViewCoreAsync()",
            StringComparison.Ordinal);
        var nextMethod = source.IndexOf(
            "private static bool TryBuildLocalPreviewPage",
            coreStart,
            StringComparison.Ordinal);
        var helper = source.Substring(coreStart, nextMethod - coreStart);

        Assert.Contains("var previewEnvironment = _mediaPreviewEnvironment;", helper, StringComparison.Ordinal);
        Assert.Contains("if (previewEnvironment == null)", helper, StringComparison.Ordinal);
        Assert.Contains("_mediaPreviewEnvironment = previewEnvironment;", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("_mediaPreviewEnvironment = null", helper, StringComparison.Ordinal);
    }

    [Fact]
    public void SidePanelPreview_StaleFailureCannotOverwriteCurrentStatus()
    {
        var source = ReadMainWindowSource();

        Assert.Contains(
            "if (requestId == _mediaPreviewRequestId && ReferenceEquals(_previewMediaItem, item))",
            source,
            StringComparison.Ordinal);
    }

    private static string ReadMainWindowSource()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var candidate = Path.Combine(current.FullName, "src", "DaFangYue", "MainWindow.cs");
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not find MainWindow.cs.");
    }
}
