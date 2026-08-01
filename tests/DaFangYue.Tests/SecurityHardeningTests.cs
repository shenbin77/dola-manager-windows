using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public sealed class SecurityHardeningTests
{
    [Fact]
    public void ApiKeyComparison_UsesSecureEqualityAndRejectsNull()
    {
        Assert.True(ApiServer.SecureApiKeysEqual("dfy_test_key", "dfy_test_key"));
        Assert.False(ApiServer.SecureApiKeysEqual("dfy_test_key_x", "dfy_test_key"));
        Assert.False(ApiServer.SecureApiKeysEqual(null, "dfy_test_key"));
    }

    [Fact]
    public void ExternalPlugin_UsesArgumentListWithoutReparsingValues()
    {
        const string hostileValue = "value with spaces & | > ' \" --still-one-argument";
        var psi = TestExternalPlugin.Build(
            @"C:\plugins\worker.py",
            new[] { "--input", hostileValue });

        Assert.Equal("python", psi.FileName);
        Assert.Equal(string.Empty, psi.Arguments);
        Assert.Equal(
            new[] { @"C:\plugins\worker.py", "--input", hostileValue },
            psi.ArgumentList);
    }

    [Fact]
    public void PreviewWebViewData_IsStoredOutsideReleaseDirectory()
    {
        var appData = Path.Combine(Path.GetTempPath(), "DaFangYue-test");
        var result = WebView2RuntimePathPolicy.GetPreviewUserDataFolder(appData);

        Assert.Equal(Path.Combine(appData, "WebView2", "Preview"), result);
        Assert.Throws<ArgumentException>(() => WebView2RuntimePathPolicy.GetPreviewUserDataFolder(" "));
    }

    [Fact]
    public void CompletedVideoActivation_IsBoundToCompletedMessageAndVideoPlugin()
    {
        var script = ReconciliationWiring.BuildCompletedVideoActivationScript();

        Assert.Contains("[data-message-id]", script, StringComparison.Ordinal);
        Assert.Contains("你的视频生成好了", script, StringComparison.Ordinal);
        Assert.Contains("block_type:2074", script, StringComparison.Ordinal);
        Assert.Contains("block-video-", script, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "视频生成",
            script.Replace("你的视频生成好了", "", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    private sealed class TestExternalPlugin : ExternalPlugin
    {
        private TestExternalPlugin()
            : base(new PluginManifest(), ".")
        {
        }

        public static ProcessStartInfo Build(string entryPath, IReadOnlyList<string> arguments) =>
            BuildProcessStartInfo(entryPath, arguments);
    }
}
