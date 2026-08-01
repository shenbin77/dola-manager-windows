using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// 针对 VideoFileValidator（用 ftyp 头判断文件是否像 MP4）的稳健单测。
/// 仅覆盖公开 API：LooksLikeMp4(string path)。需要真实文件，使用临时目录。
/// </summary>
public class VideoFileValidatorTests : IDisposable
{
    private readonly string _tempDir;

    public VideoFileValidatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DaFangYue.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort cleanup */ }
        GC.SuppressFinalize(this);
    }

    private string WriteFile(string name, byte[] content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>
    /// 构造一个最小 MP4 头：4 字节大端 box size + "ftyp" + 4 字节 major brand。
    /// </summary>
    private static byte[] Mp4Header(string majorBrand, uint boxSize = 0x00000018)
    {
        var bytes = new byte[12];
        bytes[0] = (byte)(boxSize >> 24);
        bytes[1] = (byte)(boxSize >> 16);
        bytes[2] = (byte)(boxSize >> 8);
        bytes[3] = (byte)boxSize;
        var ftyp = Encoding.ASCII.GetBytes("ftyp");
        Array.Copy(ftyp, 0, bytes, 4, 4);
        var brand = Encoding.ASCII.GetBytes((majorBrand + "    ").Substring(0, 4));
        Array.Copy(brand, 0, bytes, 8, 4);
        return bytes;
    }

    [Fact]
    public void LooksLikeMp4_ValidMp4_IsomBrand_ReturnsTrue()
    {
        var path = WriteFile("valid_isom.mp4", Mp4Header("isom"));
        Assert.True(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_ValidMp4_Mp42Brand_ReturnsTrue()
    {
        var path = WriteFile("valid_mp42.mp4", Mp4Header("mp42"));
        Assert.True(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_ValidMp4_Avc1Brand_ReturnsTrue()
    {
        var path = WriteFile("valid_avc1.mp4", Mp4Header("avc1"));
        Assert.True(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_PlainTextFile_ReturnsFalse()
    {
        var path = WriteFile("note.txt", Encoding.UTF8.GetBytes("This is definitely not a video file."));
        Assert.False(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_EmptyFile_ReturnsFalse()
    {
        var path = WriteFile("empty.mp4", Array.Empty<byte>());
        Assert.False(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_TruncatedHeader_ReturnsFalse_NoThrow()
    {
        var path = WriteFile("truncated.mp4", new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66 }); // 仅 5 字节
        Assert.False(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_NonExistentFile_ReturnsFalse()
    {
        var path = Path.Combine(_tempDir, "does_not_exist.mp4");
        Assert.False(VideoFileValidator.LooksLikeMp4(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void LooksLikeMp4_NullOrWhitespacePath_ReturnsFalse(string? path)
    {
        Assert.False(VideoFileValidator.LooksLikeMp4(path!));
    }

    [Fact]
    public void LooksLikeMp4_BoxSizeTooSmall_ReturnsFalse()
    {
        // box size = 4 (< 8)，虽然紧跟 ftyp，也应被健壮性守卫拒绝
        var path = WriteFile("smallbox.mp4", Mp4Header("isom", boxSize: 4));
        Assert.False(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void LooksLikeMp4_HeaderNotFtyp_ReturnsFalse()
    {
        var bytes = Mp4Header("isom");
        var moov = Encoding.ASCII.GetBytes("moov");
        Array.Copy(moov, 0, bytes, 4, 4);
        var path = WriteFile("moov.mp4", bytes);
        Assert.False(VideoFileValidator.LooksLikeMp4(path));
    }

    [Fact]
    public void ValidateForTask_StrictProduction_Valid10Seconds16x9_ReturnsTrue()
    {
        var path = GenerateTestVideo("valid_10s_16x9.mp4", seconds: 10, width: 160, height: 90);

        var result = VideoFileValidator.ValidateForTask(path, "10", "16:9", VideoValidationMode.StrictProduction);

        Assert.True(result.Valid, result.Reason);
        Assert.InRange(result.DurationSeconds, 9.0, 11.0);
        Assert.Equal(160, result.Width);
        Assert.Equal(90, result.Height);
    }

    [Fact]
    public void ValidateForTask_StrictProduction_DurationTooShort_ReturnsFalse()
    {
        var path = GenerateTestVideo("too_short_16x9.mp4", seconds: 6, width: 160, height: 90);

        var result = VideoFileValidator.ValidateForTask(path, "10", "16:9", VideoValidationMode.StrictProduction);

        Assert.False(result.Valid);
        Assert.Equal("duration_mismatch", result.Reason);
    }

    [Fact]
    public void ValidateForTask_StrictProduction_WrongRatio_ReturnsFalse()
    {
        var path = GenerateTestVideo("wrong_ratio_10s.mp4", seconds: 10, width: 160, height: 160);

        var result = VideoFileValidator.ValidateForTask(path, "10", "16:9", VideoValidationMode.StrictProduction);

        Assert.False(result.Valid);
        Assert.Equal("ratio_mismatch", result.Reason);
    }

    private string GenerateTestVideo(string name, int seconds, int width, int height)
    {
        var ffmpeg = FfmpegLocator.ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("ffmpeg.exe is required for strict VideoFileValidator tests.");

        var path = Path.Combine(_tempDir, name);
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("lavfi");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add($"color=c=black:s={width}x{height}:r=10");
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(seconds.ToString());
        psi.ArgumentList.Add("-pix_fmt");
        psi.ArgumentList.Add("yuv420p");
        psi.ArgumentList.Add(path);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Unable to start ffmpeg.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "ffmpeg timed out");
        Assert.Equal(0, process.ExitCode);
        Assert.True(File.Exists(path), stdout + stderr);
        return path;
    }
}
