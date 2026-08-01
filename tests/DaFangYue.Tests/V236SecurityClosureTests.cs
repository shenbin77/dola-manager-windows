using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace DaFangYue.Tests;

public sealed class V236SecurityClosureTests
{
    [Fact]
    public void ProcessLaunchPolicy_PreservesHostileLookingArgumentAsSingleToken()
    {
        const string input = "C:\\video files\\clip \\\"quoted\\\" | whoami > leak.mp4";
        var startInfo = ProcessLaunchPolicy.CreateRedirected(
            "ffmpeg.exe", "-i", input, "-vf", "scale=240:-2");

        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(string.Empty, startInfo.Arguments);
        Assert.Equal(4, startInfo.ArgumentList.Count);
        Assert.Equal(input, startInfo.ArgumentList[1]);
    }

    [Fact]
    public void MediaProcessCallSites_DoNotComposeArgumentsStrings()
    {
        var sourceRoot = FindSourceRoot();
        foreach (var fileName in new[]
        {
            "WatermarkRemover.cs",
            "MaterialPreviewWindow.cs",
            "MaterialThumbnailService.cs",
            "MainWindow.cs"
        })
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", fileName));
            Assert.DoesNotMatch(new Regex(@"(?m)^\s*Arguments\s*=", RegexOptions.CultureInvariant), source);
            Assert.Contains("ProcessLaunchPolicy.CreateRedirected", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InvalidWatermarkPluginJson_IsFailure()
    {
        var result = WatermarkRemoverPlugin.ParseWatermarkResult("not-json-or-a-path");

        Assert.False(result.Success);
        Assert.Null(result.OutputPath);
        Assert.Contains("格式无效", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidWatermarkPluginJson_IsPreserved()
    {
        var result = WatermarkRemoverPlugin.ParseWatermarkResult(
            "{\"success\":true,\"outputPath\":\"C:\\\\clips\\\\clean.mp4\",\"message\":\"ok\"}");

        Assert.True(result.Success);
        Assert.Equal("C:\\clips\\clean.mp4", result.OutputPath);
    }

    [Fact]
    public void PluginExecution_HasDeadlineAndKillsTimedOutProcessTree()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "PluginManager.cs"));

        Assert.Contains("TimeSpan.FromMinutes(5)", source, StringComparison.Ordinal);
        Assert.Contains("WaitForExitAsync(timeout.Token)", source, StringComparison.Ordinal);
        Assert.Contains("Kill(entireProcessTree: true)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BundledFfmpegAndFfprobe_AreBothPresent()
    {
        var managerRoot = Directory.GetParent(FindSourceRoot())!.FullName;
        var toolDirectory = Path.Combine(managerRoot, "tools", "ffmpeg");

        Assert.True(File.Exists(Path.Combine(toolDirectory, "ffmpeg.exe")));
        Assert.True(File.Exists(Path.Combine(toolDirectory, "ffprobe.exe")));
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var candidate = Path.Combine(current.FullName, "src");
            if (Directory.Exists(Path.Combine(candidate, "DaFangYue")))
                return candidate;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not find manager source root.");
    }
}
