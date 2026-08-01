using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 去水印管理器 - 基于浏览器插件原理实现
/// </summary>
public class WatermarkRemover
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(5)
    };
    
    public WatermarkRemover()
    {
    }

    /// <summary>
    /// 注入去水印脚本到WebView2
    /// </summary>
    public async Task InjectWatermarkScriptAsync(CoreWebView2 webView)
    {
        _ = webView;
        await Task.CompletedTask;
    }

    /// <summary>
    /// 尝试获取无水印视频URL
    /// 原理：修改URL参数去除水印标记
    /// </summary>
    public string GetCleanVideoUrl(string originalUrl)
    {
        return CleanVideoUrl(originalUrl);
    }

    public static string ResolveDownloadUrl(string originalUrl, bool removeWatermark)
    {
        return removeWatermark ? CleanVideoUrl(originalUrl) : originalUrl;
    }

    public static bool IsToggleAvailable() => true;

    public static bool IsDownloadProcessingEnabled(bool featureAvailable, bool userEnabled) =>
        IsToggleAvailable() && userEnabled;

    public static bool IsKnownUnwatermarkedUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        try
        {
            var uri = new Uri(url);
			// DOLA's query flags are not proof of clean pixels. In production the
			// same signed bytes were returned after changing lr to
			// "unwatermarked", so DOLA media must still pass the local filter.
			if (IsDolaVideoUrl(url)) return false;
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var lrValue = query["lr"] ?? "";
            
            // DOLA 无水印标记
            if (string.Equals(lrValue, "unwatermarked", StringComparison.OrdinalIgnoreCase)
                || string.Equals(query["watermark"], "0", StringComparison.OrdinalIgnoreCase)
                || string.Equals(query["wm"], "0", StringComparison.OrdinalIgnoreCase))
                return true;
                
            if (lrValue.Contains("unwatermarked", StringComparison.OrdinalIgnoreCase))
                return true;
                
            return false;
        }
        catch (Exception ex)
        {
            App.LogException("WatermarkRemover.IsKnownUnwatermarkedUrl", ex);
            return url.Contains("unwatermarked", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static string GetToggleLabel(bool featureAvailable, bool userEnabled)
    {
        return userEnabled ? "去水印 开" : "去水印 关";
    }

    private static string CleanVideoUrl(string originalUrl)
    {
        if (string.IsNullOrWhiteSpace(originalUrl))
            return originalUrl;

        try
        {
            var uri = new Uri(originalUrl);
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
			var hasWatermarkParameter = query["watermark"] != null
				|| query["wm"] != null
				|| query["logo"] != null;
			if (!hasWatermarkParameter)
				return originalUrl;
            
            // 去除常见水印参数
            query.Remove("watermark");
            query.Remove("wm");
            query.Remove("logo");
            
            // 重建URL
            var builder = new UriBuilder(uri)
            {
                Query = query.ToString()
            };
            
            var cleanUrl = builder.ToString();
            
            if (cleanUrl != originalUrl)
            {
                App.LogMessage("Watermark", $"🔄 URL去水印: {Preview(originalUrl)} -> {Preview(cleanUrl)}");
            }
            
            return cleanUrl;
        }
        catch
        {
            return originalUrl;
        }
    }

    /// <summary>
    /// 下载视频（自动尝试获取无水印版本）
    /// </summary>
    public async Task<DownloadResult> DownloadVideoAsync(string videoUrl, string savePath)
    {
        var tempPath = savePath + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            // 1. 尝试获取无水印URL
            var cleanUrl = GetCleanVideoUrl(videoUrl);
            
            // 2. 下载视频
            App.LogMessage("Watermark", $"⬇️ 开始下载: {cleanUrl[..Math.Min(60, cleanUrl.Length)]}...");
            
            Directory.CreateDirectory(Path.GetDirectoryName(savePath) ?? ".");
            using var resp = await Http.GetAsync(cleanUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            await using (var input = await resp.Content.ReadAsStreamAsync())
            await using (var output = File.Create(tempPath))
            {
                await input.CopyToAsync(output);
            }

            if (!VideoFileValidator.LooksLikeMp4(tempPath))
            {
                DeleteIfExists(tempPath);
                return new DownloadResult
                {
                    Success = false,
                    ErrorMessage = "下载文件不是有效MP4"
                };
            }

            File.Move(tempPath, savePath, overwrite: true);
            
            var fileSize = new FileInfo(savePath).Length;
            
            App.LogMessage("Watermark", $"✅ 下载完成: {fileSize / 1024 / 1024} MB -> {savePath}");
            
            return new DownloadResult
            {
                Success = true,
                FilePath = savePath,
                FileSize = fileSize,
                IsWatermarkRemoved = cleanUrl != videoUrl
            };
        }
        catch (Exception ex)
        {
            DeleteIfExists(tempPath);
            App.LogException("Watermark.Download", ex);
            return new DownloadResult
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    /// <summary>
    /// 使用FFmpeg处理视频（后期去水印）
    /// </summary>
    public async Task<DownloadResult> ProcessWithFFmpegAsync(
        string inputPath,
        string outputPath,
        string? videoUrl = null,
        string? sourcePlatform = null)
    {
        try
        {
            if (!File.Exists(inputPath))
            {
                return new DownloadResult 
                { 
                    Success = false, 
                    ErrorMessage = "输入文件不存在" 
                };
            }

            var ffprobePath = FfmpegLocator.ResolveFfprobePath();
            if (string.IsNullOrWhiteSpace(ffprobePath))
            {
                return new DownloadResult
                {
                    Success = false,
                    ErrorMessage = FfmpegLocator.MissingFfprobeMessage
                };
            }

            var ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
            if (string.IsNullOrWhiteSpace(ffmpegPath))
            {
                return new DownloadResult
                {
                    Success = false,
                    ErrorMessage = FfmpegLocator.MissingFfmpegMessage
                };
            }

            var (videoWidth, videoHeight) = await GetVideoDimensionsAsync(inputPath, ffprobePath);
            if (videoWidth <= 0 || videoHeight <= 0)
            {
                return new DownloadResult
                {
                    Success = false,
                    ErrorMessage = "无法读取视频尺寸"
                };
            }

            var delogoFilter = BuildDelogoFilter(videoWidth, videoHeight, videoUrl, sourcePlatform);

            var psi = ProcessLaunchPolicy.CreateRedirected(
                ffmpegPath,
                "-y", "-i", inputPath,
                "-vf", delogoFilter,
                "-c:a", "copy",
                outputPath);

            using var process = System.Diagnostics.Process.Start(psi);
            if (process == null)
            {
                return new DownloadResult 
                { 
                    Success = false, 
                    ErrorMessage = "无法启动FFmpeg" 
                };
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(10));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception killEx) { App.LogException("WatermarkRemover.KillProcess", killEx); }
                return new DownloadResult
                {
                    Success = false,
                    ErrorMessage = "FFmpeg处理超时"
                };
            }

            _ = await stdoutTask;
            var error = await stderrTask;

            if (process.ExitCode == 0 && VideoFileValidator.LooksLikeMp4(outputPath))
            {
                var fileSize = new FileInfo(outputPath).Length;
                App.LogMessage("Watermark", $"✅ FFmpeg处理完成: {fileSize / 1024 / 1024} MB");
                
                return new DownloadResult
                {
                    Success = true,
                    FilePath = outputPath,
                    FileSize = fileSize,
                    IsWatermarkRemoved = true
                };
            }
            else
            {
                DeleteIfExists(outputPath);
                return new DownloadResult 
                { 
                    Success = false, 
                    ErrorMessage = $"FFmpeg失败: {error[..Math.Min(200, error.Length)]}" 
                };
            }
        }
        catch (Exception ex)
        {
            App.LogException("Watermark.FFmpeg", ex);
            return new DownloadResult 
            { 
                Success = false, 
                ErrorMessage = ex.Message 
            };
        }
    }

    public static string BuildDelogoFilter(
        int videoWidth,
        int videoHeight,
        string? videoUrl = null,
        string? sourcePlatform = null)
    {
        var filters = new System.Collections.Generic.List<string>();
        var isDoubaoVideo = IsDoubaoVideoUrl(videoUrl);
		var isDolaVideo = IsDolaVideoUrl(videoUrl)
			|| string.Equals(sourcePlatform, "Dola", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(sourcePlatform, "DOLA", StringComparison.OrdinalIgnoreCase);
        if (isDoubaoVideo)
        {
            var topLeftX = Clamp((int)Math.Round(videoWidth * 0.045), 24, 44);
            var topLeftY = Clamp((int)Math.Round(videoHeight * 0.025), 20, 36);
            var topLeftWidth = Clamp((int)Math.Round(videoWidth * 0.28), 150, Math.Min(220, videoWidth - topLeftX - 2));
            var topLeftHeight = Clamp((int)Math.Round(videoHeight * 0.045), 44, Math.Min(64, videoHeight - topLeftY - 2));
            filters.Add(Delogo(topLeftX, topLeftY, topLeftWidth, topLeftHeight));
        }

		var bottomRightWidth = isDoubaoVideo
            ? Clamp((int)Math.Round(videoWidth * 0.375), 220, Math.Min(300, videoWidth - 2))
			: isDolaVideo
				? Clamp((int)Math.Round(videoWidth * 0.18), 180, Math.Min(260, videoWidth - 2))
            : Clamp((int)Math.Round(videoWidth * 0.28), 120, Math.Min(200, videoWidth - 2));
        var bottomRightHeight = isDoubaoVideo
            ? Clamp((int)Math.Round(videoHeight * 0.078), 76, Math.Min(120, videoHeight - 2))
			: isDolaVideo
				? Clamp((int)Math.Round(videoHeight * 0.07), 48, Math.Min(72, videoHeight - 2))
            : Clamp((int)Math.Round(videoHeight * 0.05), 40, Math.Min(64, videoHeight - 2));
        var bottomRightPadding = isDoubaoVideo
            ? Clamp((int)Math.Round(videoHeight * 0.019), 18, 30)
			: isDolaVideo
				? Clamp((int)Math.Round(videoHeight * 0.018), 12, 22)
            : Clamp((int)Math.Round(videoHeight * 0.018), 16, 28);
        var bottomRightX = Math.Max(0, videoWidth - bottomRightWidth - 1);
        var bottomRightY = Math.Max(0, videoHeight - bottomRightHeight - bottomRightPadding);
        filters.Add(Delogo(bottomRightX, bottomRightY, bottomRightWidth, bottomRightHeight));

        return string.Join(",", filters);
    }

    private static string Delogo(int x, int y, int width, int height) =>
        $"delogo=x={x}:y={y}:w={width}:h={height}:show=0";

    private static int Clamp(int value, int min, int max)
    {
        if (max < min) return Math.Max(1, max);
        return Math.Min(max, Math.Max(min, value));
    }

    private static bool IsDoubaoVideoUrl(string? videoUrl)
    {
        if (string.IsNullOrWhiteSpace(videoUrl)) return false;
        if (!Uri.TryCreate(videoUrl, UriKind.Absolute, out var uri)) return false;
        return uri.Host.Contains("doubao.com", StringComparison.OrdinalIgnoreCase);
    }

	private static bool IsDolaVideoUrl(string? videoUrl)
	{
		if (string.IsNullOrWhiteSpace(videoUrl)) return false;
		if (!Uri.TryCreate(videoUrl, UriKind.Absolute, out var uri)) return false;
		return uri.Host.Equals("dola.com", StringComparison.OrdinalIgnoreCase)
			|| uri.Host.EndsWith(".dola.com", StringComparison.OrdinalIgnoreCase);
	}

    private static async Task<(int width, int height)> GetVideoDimensionsAsync(string inputPath, string ffprobePath)
    {
        try
        {
            var psi = ProcessLaunchPolicy.CreateRedirected(
                ffprobePath,
                "-v", "error",
                "-select_streams", "v:0",
                "-show_entries", "stream=width,height",
                "-of", "csv=s=x:p=0",
                inputPath);

            using var process = System.Diagnostics.Process.Start(psi);
            if (process == null) return (0, 0);
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception killEx) { App.LogException("Watermark.FFprobeKill", killEx); }
                App.LogMessage("Watermark.FFprobe", "ffprobe timed out after 30 seconds");
                return (0, 0);
            }
            var output = (await outputTask).Trim();
            _ = await errorTask;
            var parts = output.Split('x', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts.Length == 2
                && int.TryParse(parts[0], out var width)
                && int.TryParse(parts[1], out var height)
                ? (width, height)
                : (0, 0);
        }
        catch (Exception ex)
        {
            App.LogException("Watermark.FFprobe", ex);
            return (0, 0);
        }
    }

    private static string Preview(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= 80 ? value : value[..80] + "...";
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            App.LogException("WatermarkRemover.DeleteIfExists", ex);
        }
    }
}

/// <summary>
/// 下载结果
/// </summary>
public class DownloadResult
{
    public bool Success { get; set; }
    public string? FilePath { get; set; }
    public long FileSize { get; set; }
    public bool IsWatermarkRemoved { get; set; }
    public string? ErrorMessage { get; set; }
}
