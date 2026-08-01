using System;
using System.IO;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class FfmpegLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dafangyue_ffmpeg_locator_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ResolveToolPath_PrefersBundledToolFolder()
    {
        var bundled = Path.Combine(_root, "app", "tools", "ffmpeg", "ffmpeg.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(bundled)!);
        File.WriteAllText(bundled, "");

        var pathTool = Path.Combine(_root, "path", "ffmpeg.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(pathTool)!);
        File.WriteAllText(pathTool, "");

        var resolved = FfmpegLocator.ResolveToolPath(
            "ffmpeg.exe",
            Path.Combine(_root, "app"),
            Path.Combine(_root, "cwd"),
            Path.GetDirectoryName(pathTool));

        Assert.Equal(bundled, resolved);
    }

    [Fact]
    public void ResolveToolPath_FallsBackToPath()
    {
        var pathTool = Path.Combine(_root, "path", "ffprobe.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(pathTool)!);
        File.WriteAllText(pathTool, "");

        var resolved = FfmpegLocator.ResolveToolPath(
            "ffprobe.exe",
            Path.Combine(_root, "app"),
            Path.Combine(_root, "cwd"),
            Path.GetDirectoryName(pathTool));

        Assert.Equal(pathTool, resolved);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }
}
