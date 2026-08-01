using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace DaFangYue;

[ComVisible(true)]
public class DownloadHelper
{
	private readonly MainWindow _window;
	private static readonly HttpClient DownloadHttpClient = new()
	{
		Timeout = TimeSpan.FromMinutes(5)
	};

	public DownloadHelper(MainWindow window)
	{
		_window = window;
	}

	public static async Task DownloadToFileAsync(string url, string outputPath)
	{
		if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("下载地址不能为空", nameof(url));
		if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("输出路径不能为空", nameof(outputPath));

		var directory = Path.GetDirectoryName(outputPath);
		if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
		var tempPath = outputPath + ".download";

		try
		{
			using var resp = await DownloadHttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
			resp.EnsureSuccessStatusCode();

			await using (var input = await resp.Content.ReadAsStreamAsync())
			await using (var output = File.Create(tempPath))
			{
				await input.CopyToAsync(output);
			}

			File.Move(tempPath, outputPath, overwrite: true);
		}
		catch
		{
			try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch (Exception delEx) { App.LogException("DownloadHelper.CleanupTemp", delEx); }
			throw;
		}
	}

	public static async Task<DownloadResult> DownloadVideoToFileAsync(string url, string outputPath, bool removeWatermark = true)
	{
		var watermarkRemover = new WatermarkRemover();
		var cleanUrl = WatermarkRemover.ResolveDownloadUrl(url, removeWatermark);
		var tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".download";
		var knownUnwatermarked = removeWatermark && WatermarkRemover.IsKnownUnwatermarkedUrl(cleanUrl);

		try
		{
			await DownloadToFileAsync(cleanUrl, tempPath);
		}
		catch when (!string.Equals(cleanUrl, url, StringComparison.Ordinal))
		{
			App.LogMessage("Download", "改写后视频URL下载失败，回退原始URL。");
			DeleteIfExists(tempPath);
			await DownloadToFileAsync(url, tempPath);
		}

		try
		{
			if (!VideoFileValidator.LooksLikeMp4(tempPath))
				throw new InvalidDataException("下载文件不是有效MP4");

			File.Move(tempPath, outputPath, overwrite: true);
		}
		catch
		{
			DeleteIfExists(tempPath);
			throw;
		}

		var fileInfo = new FileInfo(outputPath);
		var result = new DownloadResult
		{
			Success = true,
			FilePath = outputPath,
			FileSize = fileInfo.Exists ? fileInfo.Length : 0,
			IsWatermarkRemoved = knownUnwatermarked
		};

		if (!removeWatermark || knownUnwatermarked)
		{
			if (knownUnwatermarked) App.LogMessage("Download", "检测到平台明确无水印视频，跳过本地 FFmpeg 去水印。");
			return result;
		}

		var directory = Path.GetDirectoryName(outputPath) ?? "";
		var cleanPath = Path.Combine(
			directory,
			Path.GetFileNameWithoutExtension(outputPath) + "_clean" + Path.GetExtension(outputPath));

		App.LogMessage("Download", "开始本地 FFmpeg 去水印处理。");
		var ffmpegResult = await watermarkRemover.ProcessWithFFmpegAsync(outputPath, cleanPath, cleanUrl);
		if (ffmpegResult.Success && VideoFileValidator.LooksLikeMp4(cleanPath))
		{
			File.Delete(outputPath);
			File.Move(cleanPath, outputPath);
			var cleanInfo = new FileInfo(outputPath);
			return new DownloadResult
			{
				Success = true,
				FilePath = outputPath,
				FileSize = cleanInfo.Length,
				IsWatermarkRemoved = true
			};
		}

		try
		{
			if (File.Exists(cleanPath)) File.Delete(cleanPath);
		}
		catch (Exception ex) { App.LogException("DownloadHelper.DeleteCleanPath", ex); }
		DeleteIfExists(outputPath);
		var failure = ffmpegResult.ErrorMessage ?? "FFmpeg未生成有效的去水印视频";
		App.LogMessage("Download", $"去水印失败，已删除原始水印文件 | reason={failure}");
		return new DownloadResult
		{
			Success = false,
			ErrorMessage = "去水印失败：" + failure,
			IsWatermarkRemoved = false
		};
	}

	private static void DeleteIfExists(string path)
	{
		try
		{
			if (File.Exists(path)) File.Delete(path);
		}
		catch (Exception ex) { App.LogException("DownloadHelper.DeleteIfExists", ex); }
	}

	public void Download(string url, string type)
	{
		if (string.IsNullOrEmpty(url)) return;
		if (_window.Dispatcher.CheckAccess())
		{
			_ = DownloadOnUiThreadAsync(url, type);
		}
		else
		{
			_window.Dispatcher.BeginInvoke(new Action(() => _ = DownloadOnUiThreadAsync(url, type)));
		}
	}

	public void DownloadMedia(MediaItem item)
	{
		if (item == null || string.IsNullOrEmpty(item.Url)) return;
		if (_window.Dispatcher.CheckAccess())
		{
			_ = DownloadOnUiThreadAsync(item.Url, item.Type, item);
		}
		else
		{
			_window.Dispatcher.BeginInvoke(new Action(() => _ = DownloadOnUiThreadAsync(item.Url, item.Type, item)));
		}
	}

	public Task DownloadMediaToFileAsync(MediaItem item, string outputPath, bool showCompletionMessage = false, CoreWebView2? sourceCore = null)
	{
		if (item == null || string.IsNullOrWhiteSpace(item.Url) || string.IsNullOrWhiteSpace(outputPath))
			return Task.CompletedTask;
		if (_window.Dispatcher.CheckAccess())
			return DownloadToKnownPathOnUiThreadAsync(item, outputPath, showCompletionMessage, sourceCore);

		return _window.Dispatcher.InvokeAsync(() => DownloadToKnownPathOnUiThreadAsync(item, outputPath, showCompletionMessage, sourceCore)).Task.Unwrap();
	}

	public bool IsWatermarkRemovalAvailable() => _window.CanRemoveWatermark();

	public bool IsWatermarkRemovalEnabled() => _window.IsWatermarkRemovalEnabled();

	public void SetWatermarkRemovalEnabled(bool enabled) => _window.SetWatermarkRemovalEnabled(enabled);

	public void NotifyWatermarkRemovalUnavailable() => _window.NotifyWatermarkRemovalUnavailable();

	private async Task DownloadOnUiThreadAsync(string url, string type, MediaItem? mediaItem = null)
	{
		try
		{
			var sourceCore = ResolveSourceCore(mediaItem);
			var ext = type == "图片" ? ".jpg" : ".mp4";
			var filter = type == "图片"
				? "图片文件|*.jpg;*.png;*.jpeg;*.gif|所有文件|*.*"
				: "视频文件|*.mp4;*.avi;*.mov;*.mkv|所有文件|*.*";
			var dlg = new SaveFileDialog { FileName = $"media_{DateTime.Now:yyyyMMddHHmmss}", DefaultExt = ext, Filter = filter };
			if (dlg.ShowDialog() == true)
			{
				// [新增] 自动去水印处理（仅视频）
				if (type == "视频")
				{
					var removeWatermark = _window.IsWatermarkRemovalEnabled();
					_window.StatusTextBlock.Text = removeWatermark ? "正在下载并去除水印..." : "正在下载视频...";
					if (mediaItem != null)
					{
						mediaItem.Status = removeWatermark ? DownloadStatus.RemovingWatermark : DownloadStatus.Downloading;
						mediaItem.ErrorMessage = null;
					}
					
					var result = BlobVideoExtractor.IsBlobUrl(url)
						? await DownloadBlobVideoToFileAsync(url, dlg.FileName, removeWatermark, sourceCore, mediaItem?.Platform)
						: await DownloadVideoToFileAsync(url, dlg.FileName, removeWatermark);
					if (!result.Success)
						throw new InvalidOperationException(result.ErrorMessage ?? "视频下载失败");
					UpdateMediaItemAfterDownload(mediaItem, result.FilePath, result.FileSize, result.IsWatermarkRemoved);

					if (result.IsWatermarkRemoved)
					{
						var downloadTime = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
						_window.StatusTextBlock.Text = $"✅ 下载完成（已去水印）：{Path.GetFileName(dlg.FileName)} | {downloadTime}";
						MessageBox.Show(_window, $"下载完成！（已自动去除水印）\n文件保存至：{dlg.FileName}\n下载时间：{downloadTime}", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk);
					}
					else
					{
						var downloadTime = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
						_window.StatusTextBlock.Text = $"✅ 下载完成：{Path.GetFileName(dlg.FileName)} | {downloadTime}";
						MessageBox.Show(_window, $"下载完成。\n文件保存至：{dlg.FileName}\n下载时间：{downloadTime}", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk);
					}
				}
				else
				{
					// 图片直接下载
					if (mediaItem != null)
					{
						mediaItem.Status = DownloadStatus.Downloading;
						mediaItem.ErrorMessage = null;
					}
					await DownloadToFileAsync(url, dlg.FileName);
					var info = new FileInfo(dlg.FileName);
					UpdateMediaItemAfterDownload(mediaItem, dlg.FileName, info.Exists ? info.Length : 0, false);
					var downloadTime = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
					_window.StatusTextBlock.Text = $"✅ 下载完成：{Path.GetFileName(dlg.FileName)} | {downloadTime}";
					MessageBox.Show(_window, $"下载完成！\n文件保存至：{dlg.FileName}\n下载时间：{downloadTime}", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk);
				}
			}
		}
		catch (Exception ex)
		{
			if (mediaItem != null)
			{
				mediaItem.Status = DownloadStatus.Failed;
				mediaItem.ErrorMessage = ex.Message;
				_window.RefreshMediaDownloadPanelIfVisible();
			}
			App.LogException("DownloadHelper.Download", ex);
			MessageBox.Show(_window, "下载失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private async Task DownloadToKnownPathOnUiThreadAsync(MediaItem item, string outputPath, bool showCompletionMessage, CoreWebView2? sourceCore)
	{
		try
		{
			var removeWatermark = item.Type == "视频" && _window.IsWatermarkRemovalEnabled();
			item.Status = item.Type == "视频" && removeWatermark ? DownloadStatus.RemovingWatermark : DownloadStatus.Downloading;
			item.ErrorMessage = null;
			_window.RefreshMediaDownloadPanelIfVisible();
			_window.StatusTextBlock.Text = item.Type == "视频"
				? removeWatermark ? "正在自动保存并去除水印..." : "正在自动保存视频..."
				: "正在自动保存媒体...";

			DownloadResult result;
			if (item.Type == "视频")
			{
				result = BlobVideoExtractor.IsBlobUrl(item.Url)
					? await DownloadBlobVideoToFileAsync(item.Url, outputPath, removeWatermark, sourceCore, item.Platform)
					: await DownloadVideoToFileAsync(item.Url, outputPath, removeWatermark);
				if (!result.Success)
					throw new InvalidOperationException(result.ErrorMessage ?? "视频下载失败");
				UpdateMediaItemAfterDownload(item, result.FilePath, result.FileSize, result.IsWatermarkRemoved);
			}
			else
			{
				await DownloadToFileAsync(item.Url, outputPath);
				var info = new FileInfo(outputPath);
				UpdateMediaItemAfterDownload(item, outputPath, info.Exists ? info.Length : 0, false);
			}

			var downloadTime = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
			_window.StatusTextBlock.Text = $"✅ 自动保存完成：{Path.GetFileName(outputPath)} | {downloadTime}";
			if (showCompletionMessage)
				MessageBox.Show(_window, $"下载完成。\n文件保存至：{outputPath}\n下载时间：{downloadTime}", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk);
		}
		catch (Exception ex)
		{
			item.Status = DownloadStatus.Failed;
			item.ErrorMessage = ex.Message;
			_window.RefreshMediaDownloadPanelIfVisible();
			App.LogException("DownloadHelper.DownloadKnownPath", ex);
			_window.StatusTextBlock.Text = "自动保存失败：" + ex.Message;
		}
	}

	private async Task<DownloadResult> DownloadBlobVideoToFileAsync(
		string blobUrl,
		string outputPath,
		bool removeWatermark,
		CoreWebView2? sourceCore = null,
		string? sourcePlatform = null)
	{
		var core = sourceCore ?? (_window.TryGetCurrentCoreWebView2(out var currentCore) ? currentCore : null);
		var result = await BlobVideoExtractor.SaveBlobVideoToFileAsync(core, blobUrl, outputPath);
		if (!result.Success || !removeWatermark)
			return result;

		var cleanPath = Path.Combine(
			Path.GetDirectoryName(outputPath) ?? "",
			Path.GetFileNameWithoutExtension(outputPath) + "_clean" + Path.GetExtension(outputPath));
		var ffmpegResult = await new WatermarkRemover()
			.ProcessWithFFmpegAsync(outputPath, cleanPath, blobUrl, sourcePlatform);
		if (ffmpegResult.Success && VideoFileValidator.LooksLikeMp4(cleanPath))
		{
			File.Delete(outputPath);
			File.Move(cleanPath, outputPath);
			var info = new FileInfo(outputPath);
			return new DownloadResult
			{
				Success = true,
				FilePath = outputPath,
				FileSize = info.Exists ? info.Length : 0,
				IsWatermarkRemoved = true
			};
		}

		try { if (File.Exists(cleanPath)) File.Delete(cleanPath); } catch (Exception ex) { App.LogException("DownloadHelper.DeleteBlobCleanPath", ex); }
		DeleteIfExists(outputPath);
		var failure = ffmpegResult.ErrorMessage ?? "FFmpeg未生成有效的去水印视频";
		App.LogMessage("Download", $"blob去水印失败，已删除原始水印文件 | reason={failure}");
		return new DownloadResult
		{
			Success = false,
			ErrorMessage = "去水印失败：" + failure,
			IsWatermarkRemoved = false
		};
	}

	private void UpdateMediaItemAfterDownload(MediaItem? item, string? path, long? fileSize, bool isWatermarkRemoved)
	{
		if (item == null) return;
		item.DownloadedTime = DateTime.Now;
		item.LocalPath = path;
		item.FileSize = fileSize;
		item.IsWatermarkRemoved = isWatermarkRemoved;
		item.CleanPath = isWatermarkRemoved ? path : null;
		item.Status = isWatermarkRemoved ? DownloadStatus.WatermarkRemoved : DownloadStatus.Completed;
		item.ErrorMessage = null;
		_window.PersistMediaIndex();
		_window.UpdateRuntimeStatusBar();
		_window.QueueMediaThumbnailRefresh(item);
		_window.RefreshMediaDownloadPanelIfVisible();
	}

	private CoreWebView2? ResolveSourceCore(MediaItem? item)
	{
		if (!string.IsNullOrWhiteSpace(item?.AccountId) && _window.TryGetSessionCoreWebView2(item.AccountId, out var accountCore))
			return accountCore;
		return _window.TryGetCurrentCoreWebView2(out var currentCore) ? currentCore : null;
	}
}
