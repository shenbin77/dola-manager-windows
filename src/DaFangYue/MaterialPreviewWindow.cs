using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DaFangYue;

public sealed class MaterialPreviewWindow : Window
{
	private readonly MaterialLibraryItem _item;
	private WebView2? _videoView;
	private TextBlock? _statusText;

	public MaterialPreviewWindow(MaterialLibraryItem item)
	{
		_item = item;
		Title = string.IsNullOrWhiteSpace(item.FileName) ? "素材预览" : item.FileName;
		Width = 920;
		Height = 760;
		MinWidth = 520;
		MinHeight = 420;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Background = Brushes.Black;
		Content = BuildContent();
		Closed += (_, _) => _videoView?.Dispose();
	}

	private UIElement BuildContent()
	{
		if (!_item.FileExists || string.IsNullOrWhiteSpace(_item.FilePath))
			return BuildMessage("素材文件不存在。");

		return _item.Type == "image"
			? BuildImagePreview(_item.FilePath)
			: BuildVideoPreview(_item.FilePath);
	}

	private static UIElement BuildImagePreview(string path)
	{
		var bitmap = new BitmapImage();
		bitmap.BeginInit();
		bitmap.CacheOption = BitmapCacheOption.OnLoad;
		bitmap.UriSource = new Uri(path, UriKind.Absolute);
		bitmap.EndInit();
		bitmap.Freeze();

		return new Grid
		{
			Children =
			{
				new Image
				{
					Source = bitmap,
					Stretch = Stretch.Uniform,
					Margin = new Thickness(14)
				}
			}
		};
	}

	private UIElement BuildVideoPreview(string path)
	{
		var root = new Grid();
		root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

		_videoView = new WebView2();
		_videoView.Loaded += async (_, _) =>
		{
			try
			{
				var previewEnvironment = await CoreWebView2Environment.CreateAsync(
					null,
					WebView2RuntimePathPolicy.GetPreviewUserDataFolder(App.AppDataDirectory));
				await _videoView.EnsureCoreWebView2Async(previewEnvironment);
				_statusText!.Text = "正在准备可播放预览...";
				var previewPath = await ResolveVideoPreviewPathAsync(path);
				if (string.IsNullOrWhiteSpace(previewPath))
				{
					_statusText.Text = "视频预览失败。";
					return;
				}
				var htmlPath = WriteVideoPreviewHtml(previewPath);
				_videoView.CoreWebView2.Navigate(new Uri(htmlPath, UriKind.Absolute).AbsoluteUri);
				_statusText.Text = Path.GetFullPath(previewPath).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
					? "正在播放原始文件"
					: "正在播放兼容预览缓存";
			}
			catch (Exception ex)
			{
				App.LogException("MaterialPreview.WebView2", ex);
				Content = BuildMessage("视频预览初始化失败。");
			}
		};
		Grid.SetRow(_videoView, 0);
		root.Children.Add(_videoView);

		_statusText = new TextBlock
		{
			Text = "正在初始化预览...",
			Foreground = Brushes.White,
			FontSize = 12,
			Margin = new Thickness(12, 0, 12, 10),
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		Grid.SetRow(_statusText, 1);
		root.Children.Add(_statusText);
		return root;
	}

	private static async Task<string?> ResolveVideoPreviewPathAsync(string sourcePath)
	{
		if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;
		var cachePath = BuildPreviewCachePath(sourcePath);
		if (VideoFileValidator.LooksLikeMp4(cachePath)) return cachePath;

		var ffmpeg = FfmpegLocator.ResolveFfmpegPath();
		if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
			return sourcePath;

		var readyPath = await CreateH264PreviewAsync(ffmpeg, sourcePath, cachePath);
		return VideoFileValidator.LooksLikeMp4(readyPath ?? "") ? readyPath : sourcePath;
	}

	private static string BuildPreviewCachePath(string sourcePath)
	{
		var identity = Path.GetFullPath(sourcePath) + "|" + new FileInfo(sourcePath).LastWriteTimeUtc.Ticks;
		var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16].ToLowerInvariant();
		var directory = Path.Combine(App.AppDataDirectory, "material-preview-cache");
		Directory.CreateDirectory(directory);
		return Path.Combine(directory, key + ".mp4");
	}

	private static async Task<string?> CreateH264PreviewAsync(string ffmpegPath, string inputPath, string outputPath)
	{
		var tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp.mp4";
		try
		{
			var psi = ProcessLaunchPolicy.CreateRedirected(
				ffmpegPath,
				"-y", "-hide_banner", "-loglevel", "error",
				"-i", inputPath,
				"-map", "0:v:0", "-map", "0:a?",
				"-c:v", "libx264", "-preset", "veryfast", "-crf", "23",
				"-pix_fmt", "yuv420p",
				"-c:a", "aac", "-b:a", "128k",
				"-movflags", "+faststart",
				tempPath);

			using var process = Process.Start(psi);
			if (process == null) return null;
			var stdoutTask = process.StandardOutput.ReadToEndAsync();
			var stderrTask = process.StandardError.ReadToEndAsync();
			using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
			try
			{
				await process.WaitForExitAsync(timeout.Token);
			}
			catch (OperationCanceledException)
			{
				try { process.Kill(entireProcessTree: true); } catch (Exception ex) { App.LogException("MaterialPreview.KillTranscode", ex); }
				return null;
			}

			_ = await stdoutTask;
			var error = await stderrTask;
			if (process.ExitCode != 0 || !VideoFileValidator.LooksLikeMp4(tempPath))
			{
				App.LogMessage("MaterialPreview.Transcode", $"ffmpeg failed: {error[..Math.Min(300, error.Length)]}");
				return null;
			}

			File.Move(tempPath, outputPath, overwrite: true);
			return outputPath;
		}
		catch (Exception ex)
		{
			App.LogException("MaterialPreview.Transcode", ex);
			return null;
		}
		finally
		{
			try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch (Exception ex) { App.LogException("MaterialPreview.DeleteTemp", ex); }
		}
	}

	private static string WriteVideoPreviewHtml(string videoPath)
	{
		var directory = Path.Combine(App.AppDataDirectory, "material-preview-cache");
		Directory.CreateDirectory(directory);
		var htmlPath = Path.Combine(directory, "preview-" + Guid.NewGuid().ToString("N") + ".html");
		File.WriteAllText(htmlPath, BuildVideoHtml(new Uri(videoPath, UriKind.Absolute).AbsoluteUri), Encoding.UTF8);
		return htmlPath;
	}

	private static string BuildVideoHtml(string videoUrl)
	{
		var encoded = WebUtility.HtmlEncode(videoUrl);
		return $$"""
<!doctype html>
<html>
<head>
  <meta charset="utf-8">
  <style>
    html, body { margin: 0; width: 100%; height: 100%; background: #000; overflow: hidden; }
    video { width: 100vw; height: 100vh; object-fit: contain; background: #000; }
  </style>
</head>
<body>
  <video src="{{encoded}}" controls autoplay playsinline></video>
</body>
</html>
""";
	}

	private static UIElement BuildMessage(string message) => new Grid
	{
		Children =
		{
			new TextBlock
			{
				Text = message,
				Foreground = Brushes.White,
				FontSize = 16,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(24)
			}
		}
	};
}
