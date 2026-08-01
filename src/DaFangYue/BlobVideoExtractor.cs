using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

public static class BlobVideoExtractor
{
	public static bool IsBlobUrl(string? url) =>
		!string.IsNullOrWhiteSpace(url)
		&& url.TrimStart().StartsWith("blob:", StringComparison.OrdinalIgnoreCase);

	public static async Task<DownloadResult> SaveBlobVideoToFileAsync(CoreWebView2? core, string blobUrl, string outputPath)
	{
		if (core == null)
			return new DownloadResult { Success = false, ErrorMessage = "blob video requires the live WebView page context" };
		if (!IsBlobUrl(blobUrl))
			return new DownloadResult { Success = false, ErrorMessage = "not a blob video URL" };

		var directory = Path.GetDirectoryName(outputPath);
		if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
		var tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".blob.download";
		var blobKey = "codexBlob_" + Guid.NewGuid().ToString("N");

		try
		{
			var initScript = $@"
(async () => {{
  const targetUrl = {JsonSerializer.Serialize(blobUrl)};
  const storeKey = {JsonSerializer.Serialize(blobKey)};
  const finish = async (blob, source) => {{
    if (!blob || !blob.size) throw new Error(source + ': empty blob');
    const bytes = new Uint8Array(await blob.arrayBuffer());
    if (!bytes.length) throw new Error(source + ': empty bytes');
    window.__codexBlobStore = window.__codexBlobStore || {{}};
    window.__codexBlobStore[storeKey] = bytes;
    return {{ ok:true, size:bytes.length, mime:blob.type || '', source }};
  }};
  let fetchError = '';
  try {{
    const response = await fetch(targetUrl);
    if (!response.ok) throw new Error('fetch failed: ' + response.status);
    const blob = await response.blob();
    const mime = blob && blob.type ? String(blob.type).toLowerCase() : '';
    if (blob && blob.size > 1024 && !mime.startsWith('image/')) return JSON.stringify(await finish(blob, 'blob_fetch'));
    fetchError = mime.startsWith('image/')
      ? 'blob fetch returned image content: ' + mime
      : 'blob fetch returned too few bytes';
  }} catch (e) {{
    fetchError = e && e.message ? e.message : String(e);
  }}

  // DOLA commonly exposes a MediaSource-backed blob URL. The URL remains
  // playable by its video element but is not necessarily fetchable after a
  // chat reload. Record that already-generated element as a read-only fallback.
  try {{
    const videos = Array.from(document.querySelectorAll('video'));
    const video = videos.find(v => (v.currentSrc || '') === targetUrl || (v.src || '') === targetUrl);
    if (!video) throw new Error('matching video element not found');
    const capture = video.captureStream || video.mozCaptureStream;
    if (typeof capture !== 'function') throw new Error('captureStream unavailable');
    if (video.readyState < 2) {{
      await new Promise((resolve, reject) => {{
        const timer = setTimeout(() => reject(new Error('video readiness timeout')), 10000);
        video.addEventListener('loadeddata', () => {{ clearTimeout(timer); resolve(); }}, {{ once:true }});
        video.load();
      }});
    }}
    try {{
      video.pause();
      video.currentTime = 0;
      await new Promise(resolve => {{
        if (video.currentTime === 0) return resolve();
        const timer = setTimeout(resolve, 3000);
        video.addEventListener('seeked', () => {{ clearTimeout(timer); resolve(); }}, {{ once:true }});
      }});
    }} catch (_) {{}}
    video.muted = true;
    video.volume = 0;
    video.playbackRate = 1;
    video.loop = false;
    const stream = capture.call(video);
    const mimeTypes = [
      'video/mp4;codecs=avc1.42E01E,mp4a.40.2',
      'video/mp4',
      'video/webm;codecs=vp9,opus',
      'video/webm;codecs=vp8,opus',
      'video/webm'
    ];
    const mimeType = mimeTypes.find(type => MediaRecorder.isTypeSupported(type)) || '';
    const options = mimeType ? {{ mimeType, videoBitsPerSecond: 8000000, audioBitsPerSecond: 192000 }} : undefined;
    const chunks = [];
    const recorder = new MediaRecorder(stream, options);
    recorder.addEventListener('dataavailable', event => {{ if (event.data && event.data.size) chunks.push(event.data); }});
    const stopped = new Promise((resolve, reject) => {{
      recorder.addEventListener('stop', resolve, {{ once:true }});
      recorder.addEventListener('error', event => reject(event.error || new Error('MediaRecorder error')), {{ once:true }});
    }});
    recorder.start(250);
    const ended = new Promise(resolve => video.addEventListener('ended', resolve, {{ once:true }}));
    await video.play();
    const durationMs = Number.isFinite(video.duration) && video.duration > 0
      ? Math.ceil(video.duration * 1000) + 5000
      : 20000;
    await Promise.race([ended, new Promise(resolve => setTimeout(resolve, Math.min(durationMs, 30000)))]);
    if (recorder.state !== 'inactive') recorder.stop();
    await stopped;
    const recorded = new Blob(chunks, {{ type: recorder.mimeType || mimeType || 'video/webm' }});
    return JSON.stringify(await finish(recorded, 'media_recorder'));
  }} catch (recordError) {{
    const message = recordError && recordError.message ? recordError.message : String(recordError);
    return JSON.stringify({{ ok:false, error:'fetch=' + fetchError + '; recorder=' + message }});
  }}
}})()";
			var initJson = DecodeScriptString(await core.ExecuteScriptAsync(initScript));
			using var initDoc = JsonDocument.Parse(initJson);
			var initRoot = initDoc.RootElement;
			if (!initRoot.TryGetProperty("ok", out var okElement) || okElement.ValueKind != JsonValueKind.True)
			{
				var error = initRoot.TryGetProperty("error", out var errorElement)
					? errorElement.GetString()
					: "unable to read blob video";
				App.LogMessage("BlobVideo.Extract", $"blob extraction failed | url={blobUrl} | error={error}");
				return new DownloadResult { Success = false, ErrorMessage = error };
			}

			var size = initRoot.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
			if (size <= 0)
				return new DownloadResult { Success = false, ErrorMessage = "blob video is empty" };

			const int chunkSize = 256 * 1024;
			await using (var output = File.Create(tempPath))
			{
				for (long offset = 0; offset < size; offset += chunkSize)
				{
					var take = (int)Math.Min(chunkSize, size - offset);
					var chunkScript = $@"
(() => {{
  const bytes = window.__codexBlobStore && window.__codexBlobStore[{JsonSerializer.Serialize(blobKey)}];
  if (!bytes) return '';
  let binary = '';
  const start = {offset};
  const end = Math.min(start + {take}, bytes.length);
  for (let i = start; i < end; i += 0x8000) {{
    binary += String.fromCharCode.apply(null, bytes.subarray(i, Math.min(i + 0x8000, end)));
  }}
  return btoa(binary);
}})()";
					var base64 = DecodeScriptString(await core.ExecuteScriptAsync(chunkScript));
					var bytes = Convert.FromBase64String(base64);
					await output.WriteAsync(bytes);
				}
			}

			await CleanupAsync(core, blobKey);

			if (!VideoFileValidator.LooksLikeMp4(tempPath))
			{
				var transcoded = await TryTranscodeToMp4Async(tempPath);
				if (string.IsNullOrWhiteSpace(transcoded) || !VideoFileValidator.LooksLikeMp4(transcoded))
					throw new InvalidDataException("blob content is not a valid MP4 and fallback transcode failed");
				File.Delete(tempPath);
				File.Move(transcoded, tempPath, overwrite: true);
			}

			File.Move(tempPath, outputPath, overwrite: true);
			var info = new FileInfo(outputPath);
			return new DownloadResult
			{
				Success = true,
				FilePath = outputPath,
				FileSize = info.Exists ? info.Length : 0,
				IsWatermarkRemoved = false
			};
		}
		catch (Exception ex)
		{
			try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch (Exception delEx) { App.LogException("BlobVideo.DeleteTemp", delEx); }
			try { await CleanupAsync(core, blobKey); } catch (Exception cleanupEx) { App.LogException("BlobVideo.Cleanup", cleanupEx); }
			return new DownloadResult { Success = false, ErrorMessage = ex.Message };
		}
	}

	private static async Task CleanupAsync(CoreWebView2 core, string blobKey) =>
		await core.ExecuteScriptAsync($@"delete (window.__codexBlobStore || {{}})[{JsonSerializer.Serialize(blobKey)}];");

	private static async Task<string?> TryTranscodeToMp4Async(string inputPath)
	{
		var ffmpeg = FfmpegLocator.ResolveFfmpegPath();
		if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
		{
			App.LogMessage("BlobVideo.Transcode", "ffmpeg unavailable for MediaRecorder fallback");
			return null;
		}
		var outputPath = inputPath + ".mp4";
		var keepOutput = false;
		try
		{
			var start = ProcessLaunchPolicy.CreateRedirected(
				ffmpeg,
				"-y", "-i", inputPath,
				"-map", "0:v:0", "-map", "0:a?",
				"-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p",
				"-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", outputPath);

			using var process = Process.Start(start);
			if (process == null) return null;
			var stdoutTask = process.StandardOutput.ReadToEndAsync();
			var stderrTask = process.StandardError.ReadToEndAsync();
			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
			try
			{
				await process.WaitForExitAsync(cts.Token);
			}
			catch (OperationCanceledException) when (cts.IsCancellationRequested)
			{
				await TerminateProcessAsync(process, "BlobVideo.Transcode");
				var timeoutError = await ReadProcessOutputAsync(stderrTask);
				App.LogMessage("BlobVideo.Transcode",
					$"ffmpeg timed out after 90s | {timeoutError[..Math.Min(300, timeoutError.Length)]}");
				return null;
			}

			_ = await ReadProcessOutputAsync(stdoutTask);
			var error = await ReadProcessOutputAsync(stderrTask);
			if (process.ExitCode == 0 && File.Exists(outputPath))
			{
				keepOutput = true;
				return outputPath;
			}
			App.LogMessage("BlobVideo.Transcode", $"ffmpeg failed | exit={process.ExitCode} | {error[..Math.Min(300, error.Length)]}");
		}
		catch (Exception ex)
		{
			App.LogException("BlobVideo.Transcode", ex);
		}
		finally
		{
			if (!keepOutput)
			{
				try { if (File.Exists(outputPath)) File.Delete(outputPath); }
				catch (Exception ex) { App.LogException("BlobVideo.DeleteTranscodeTemp", ex); }
			}
		}
		return null;
	}

	private static async Task TerminateProcessAsync(Process process, string logContext)
	{
		try
		{
			if (!process.HasExited)
				process.Kill(entireProcessTree: true);
		}
		catch (Exception ex)
		{
			App.LogException($"{logContext}.Kill", ex);
		}

		try
		{
			if (!process.HasExited)
				await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
		}
		catch (Exception ex)
		{
			App.LogException($"{logContext}.Reap", ex);
		}
	}

	private static async Task<string> ReadProcessOutputAsync(Task<string> outputTask)
	{
		try { return await outputTask.WaitAsync(TimeSpan.FromSeconds(5)); }
		catch { return ""; }
	}

	private static string DecodeScriptString(string scriptResult)
	{
		try { return JsonSerializer.Deserialize<string>(scriptResult) ?? ""; }
		catch { return scriptResult.Trim('"'); }
	}
}
