using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DaFangYue;

public sealed class DolaCdpApiClient
{
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNameCaseInsensitive = true
	};

	private static readonly HttpClient Http = new()
	{
		Timeout = TimeSpan.FromSeconds(30)
	};

	private static readonly Random JitterRandom = new();

	private readonly Uri _baseUri;

	/// <summary>
	/// 视频生成重试默认策略（集群C：本地降级/重试，退避加入抖动）。
	/// </summary>
	public static readonly VideoRetryPolicy DefaultRetryPolicy = new();

	public DolaCdpApiClient(string baseUrl)
	{
		_baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
	}

	public static string ResolveBaseUrl()
	{
		var env = Environment.GetEnvironmentVariable("DOLA_CDP_API_BASE");
		return string.IsNullOrWhiteSpace(env) ? AppConfig.DefaultDolaCdpApiBaseUrl : env.Trim();
	}

	public async Task<bool> IsHealthyAsync()
	{
		try
		{
			using var resp = await Http.GetAsync(new Uri(_baseUri, "health"));
			if (!resp.IsSuccessStatusCode) return false;
			var json = await resp.Content.ReadAsStringAsync();
			var health = JsonSerializer.Deserialize<HealthResponse>(json, JsonOptions);
			return health?.Ok == true && health.CdpOk;
		}
		catch (Exception ex)
		{
			App.LogMessage("DolaCdpApi.Health", ex.Message);
			return false;
		}
	}

	public async Task<DolaCdpApiResult> GenerateAndDownloadAsync(VideoTask task, string outputPath, CancellationToken cancellationToken = default, VideoRetryPolicy? retryPolicy = null)
	{
		// 集群C：应用可配置的重试策略（默认 3 次、带抖动退避、可配轮询上限）
		var policy = retryPolicy ?? DefaultRetryPolicy;
		int maxRetries = policy.MaxRetries;
		DolaCdpApiResult? lastError = null;

		for (int attempt = 1; attempt <= maxRetries; attempt++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			try
			{
				var result = await ExecuteGenerateAndDownloadAsync(task, outputPath, attempt, maxRetries, policy, cancellationToken);
				if (result.Success) return result;

				lastError = result;

				// 判断是否值得重试（网络错误、超时、服务端错误）
				if (IsRetryableError(result.Error))
				{
					App.LogMessage("DolaCdpApi.Retry",
						$"{task.Id} 重试 ({attempt}/{maxRetries}): {result.Error}");
					await Task.Delay(CalcBackoffMs(policy, attempt), cancellationToken); // 带抖动退避
					continue;
				}

				// 非可重试错误（如参数错误、权限问题），直接返回
				return result;
			}
			catch (HttpRequestException httpEx)
			{
				lastError = DolaCdpApiResult.Fail($"网络异常: {httpEx.Message}");
				App.LogMessage("DolaCdpApi.Network",
					$"{task.Id} 网络错误 ({attempt}/{maxRetries}): {httpEx.Message}");
				await Task.Delay(CalcBackoffMs(policy, attempt), cancellationToken);
			}
			catch (TimeoutException timeoutEx)
			{
				lastError = DolaCdpApiResult.Fail($"请求超时: {timeoutEx.Message}");
				App.LogMessage("DolaCdpApi.Timeout",
					$"{task.Id} 超时 ({attempt}/{maxRetries}): {timeoutEx.Message}");
				await Task.Delay(CalcBackoffMs(policy, attempt, 1.5), cancellationToken); // 超时等待更久（含抖动）
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				return DolaCdpApiResult.Fail("用户取消");
			}
			catch (Exception ex)
			{
				App.LogException("DolaCdpApi.Unexpected", ex);
				return DolaCdpApiResult.Fail($"未知错误: {ex.Message}");
			}
		}

		// 所有重试都失败，返回最后一次错误
		return lastError ?? DolaCdpApiResult.Fail("所有重试都失败了");
	}

	/// <summary>
	/// 计算带抖动的指数退避：BaseBackoffMs * attempt * (1 ± Jitter 随机)。
	/// multiplier 用于区分超时等更需等待的场景。
	/// </summary>
	private static int CalcBackoffMs(VideoRetryPolicy policy, int attempt, double multiplier = 1.0)
	{
		var jitterFactor = 1.0 + (JitterRandom.NextDouble() * 2 - 1) * policy.Jitter; // [1-Jitter, 1+Jitter]
		var rawMs = policy.BaseBackoffMs * attempt * multiplier * jitterFactor;
		return (int)Math.Max(0, rawMs);
	}

	/// <summary>
	/// 执行单次生成和下载操作
	/// </summary>
	private async Task<DolaCdpApiResult> ExecuteGenerateAndDownloadAsync(VideoTask task, string outputPath, int attempt, int maxAttempts, VideoRetryPolicy policy, CancellationToken cancellationToken)
	{
		var submit = BuildGenerateRequest(task);
		var submitJson = JsonSerializer.Serialize(submit, JsonOptions);
		using var submitResp = await Http.PostAsync(
			new Uri(_baseUri, "video/generate"),
			new StringContent(submitJson, Encoding.UTF8, "application/json"));
		var submitBody = await submitResp.Content.ReadAsStringAsync();
		if (!submitResp.IsSuccessStatusCode)
			return DolaCdpApiResult.Fail($"submit HTTP {(int)submitResp.StatusCode}: {submitBody}");

		var submitResult = JsonSerializer.Deserialize<SubmitResponse>(submitBody, JsonOptions);
		if (string.IsNullOrWhiteSpace(submitResult?.TaskId))
			return DolaCdpApiResult.Fail($"submit missing taskId: {submitBody}");

		App.LogMessage("DolaCdpApi.Submit", $"{task.Id} apiTask={submitResult.TaskId} images={submit.ImageBase64List.Count} duration={submit.Duration} ratio={submit.Ratio} attempt={attempt}/{maxAttempts}");

		StatusResponse? status = null;
		int consecutiveErrors = 0; // 连续错误计数
		for (var elapsed = 0; elapsed <= policy.PollMaxSeconds; elapsed += AppConfig.DolaCdpApiPollSeconds)
		{
			await Task.Delay(TimeSpan.FromSeconds(AppConfig.DolaCdpApiPollSeconds), cancellationToken);

			try
			{
				status = await GetStatusAsync(submitResult.TaskId);
				consecutiveErrors = 0; // 成功请求，重置错误计数
			}
			catch (Exception statusEx)
			{
				consecutiveErrors++;
				App.LogMessage("DolaCdpApi.PollError",
					$"{task.Id} 状态查询失败 ({consecutiveErrors}/3): {statusEx.Message}");

				// 连续3次查询失败，放弃本次尝试
				if (consecutiveErrors >= 3)
					return DolaCdpApiResult.Fail($"状态查询连续失败{consecutiveErrors}次", submitResult.TaskId);

				continue; // 继续轮询
			}

			App.LogMessage("DolaCdpApi.Poll", $"{task.Id} apiTask={submitResult.TaskId} elapsed={elapsed + AppConfig.DolaCdpApiPollSeconds}s status={status?.Status} stage={status?.Stage} error={status?.Error}");

			if (string.Equals(status?.Status, "completed", StringComparison.OrdinalIgnoreCase))
				break;
			if (string.Equals(status?.Status, "failed", StringComparison.OrdinalIgnoreCase))
				return DolaCdpApiFailResultWithErrorHandling(status, submitResult.TaskId);

			// 处理排队中/处理中的特殊状态
			if (IsTransientStatus(status?.Status))
			{
				App.LogMessage("DolaCdpApi.Transient",
					$"{task.Id} 短暂状态: {status?.Status} → 继续等待");
			}
		}

		if (!string.Equals(status?.Status, "completed", StringComparison.OrdinalIgnoreCase))
			return DolaCdpApiResult.Fail($"api timeout after {policy.PollMaxSeconds}s; last={status?.Status}/{status?.Stage}", submitResult.TaskId, isPlatformTimeout: true);

		var result = await GetResultWithRetryAsync(submitResult.TaskId, cancellationToken);
		if (result?.VideoReady != true)
			return DolaCdpApiResult.Fail($"api completed but video not ready; remotePath={result?.VideoPath}", submitResult.TaskId);

		return await DownloadVideoFileAsync(task, outputPath, submitResult.TaskId, result, attempt, maxAttempts, cancellationToken);
	}

	/// <summary>
	/// 带重试的结果获取
	/// </summary>
	private async Task<ResultResponse?> GetResultWithRetryAsync(string taskId, CancellationToken cancellationToken)
	{
		for (int i = 1; i <= 3; i++)
		{
			try
			{
				return await GetResultAsync(taskId);
			}
			catch (Exception ex)
			{
				App.LogMessage("DolaCdpApi.ResultRetry", $"结果获取失败 ({i}/3): {ex.Message}");
				if (i < 3) await Task.Delay(1000 * i, cancellationToken);
			}
		}
		return null;
	}

	/// <summary>
	/// 带重试的视频文件下载
	/// </summary>
	private async Task<DolaCdpApiResult> DownloadVideoFileAsync(VideoTask task, string outputPath, string taskId, ResultResponse result, int attempt, int maxAttempts, CancellationToken cancellationToken)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
		var fileUri = ResolveFileUri(taskId, result.FileUrl);
		var fileUrl = fileUri.ToString();
		var tempPath = outputPath + ".download";

		// 下载重试机制
		for (int downloadAttempt = 1; downloadAttempt <= 3; downloadAttempt++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			try
			{
				DeleteIfExists(tempPath);

				using var fileResp = await Http.GetAsync(fileUri, HttpCompletionOption.ResponseHeadersRead);
				if (!fileResp.IsSuccessStatusCode)
				{
					var body = await fileResp.Content.ReadAsStringAsync();
					App.LogMessage("DolaCdpApi.DownloadError",
						$"{task.Id} 下载HTTP错误 ({downloadAttempt}/3): {(int)fileResp.StatusCode}");
					if (downloadAttempt < 3) { await Task.Delay(2000 * downloadAttempt, cancellationToken); continue; }
					return DolaCdpApiResult.Fail($"file HTTP {(int)fileResp.StatusCode}: {body}", taskId);
				}

				await using (var input = await fileResp.Content.ReadAsStreamAsync())
				await using (var output = File.Create(tempPath))
				{
					await input.CopyToAsync(output, cancellationToken);
				}

				var fileInfo = new FileInfo(tempPath);
				if (VideoFileValidator.LooksLikeMp4(tempPath))
				{
					File.Move(tempPath, outputPath, overwrite: true);
					App.LogMessage("DolaCdpApi.DownloadSuccess",
						$"{task.Id} 下载成功 | size={fileInfo.Length:N0} bytes | attempt={downloadAttempt}");
					return DolaCdpApiResult.Ok(taskId, fileUrl, result.VideoPath, fileInfo.Length);
				}

				App.LogMessage("DolaCdpApi.DownloadInvalid",
					$"{task.Id} 下载文件不是有效MP4: {fileInfo.Length} bytes | attempt={downloadAttempt}");
				DeleteIfExists(tempPath);
				if (downloadAttempt < 3) { await Task.Delay(1000, cancellationToken); continue; }
				return DolaCdpApiResult.Fail("downloaded file is not a valid MP4", taskId);
			}
			catch (Exception downloadEx)
			{
				App.LogException("DolaCdpApi.DownloadException", downloadEx);
				DeleteIfExists(tempPath);
				if (downloadAttempt < 3) await Task.Delay(2000 * downloadAttempt, cancellationToken);
			}
		}

		return DolaCdpApiResult.Fail("下载重试耗尽", taskId);
	}

	private Uri ResolveFileUri(string taskId, string? fileUrl)
	{
		var value = string.IsNullOrWhiteSpace(fileUrl)
			? $"video/file/{Uri.EscapeDataString(taskId)}"
			: fileUrl.Trim();

		return Uri.TryCreate(value, UriKind.Absolute, out var absoluteUri)
			? absoluteUri
			: new Uri(_baseUri, value.TrimStart('/'));
	}

	private static void DeleteIfExists(string path)
	{
		try
		{
			if (File.Exists(path)) File.Delete(path);
		}
		catch (Exception ex) { App.LogException("DolaCdpApiClient.DeleteIfExists", ex); }
	}

	/// <summary>
	/// 判断是否是可重试的错误
	/// </summary>
	private static bool IsRetryableError(string? error)
	{
		if (string.IsNullOrWhiteSpace(error)) return false;

		var lowerError = error.ToLowerInvariant();
		return lowerError.Contains("timeout")  // 超时
		    || lowerError.Contains("network")  // 网络错误
		    || lowerError.Contains("http 5")   // 服务端错误 (500, 502, 503, 504)
		    || lowerError.Contains("服务过载")
		    || lowerError.Contains("服务不可用")
		    || lowerError.Contains("rate limit") // 频率限制
		    || lowerError.Contains("too many requests")
		    || lowerError.Contains("connection") // 连接问题
		    || lowerError.Contains("socket")
		    || lowerError.Contains("连续失败")     // 我们自己的重试逻辑
		    || lowerError.Contains("状态查询失败");
	}

	/// <summary>
	/// 判断是否是短暂状态（需要继续等待）
	/// </summary>
	private static bool IsTransientStatus(string? status)
	{
		if (string.IsNullOrWhiteSpace(status)) return true;

		var lowerStatus = status.ToLowerInvariant();
		return lowerStatus.Equals("pending")
		    || lowerStatus.Equals("queued")
		    || lowerStatus.Equals("processing")
		    || lowerStatus.Equals("running")
		    || lowerStatus.Equals("waiting")
		    || lowerStatus.Contains("排队")
		    || lowerStatus.Contains("处理中")
		    || lowerStatus.Contains("生成中");
	}

	/// <summary>
	/// 带详细日志的失败结果
	/// </summary>
	private static DolaCdpApiResult DolaCdpApiFailResultWithErrorHandling(StatusResponse? status, string taskId)
	{
		var errorMsg = status?.Error ?? "api task failed";
		App.LogMessage("DolaCdpApi.Failed", $"任务失败: {taskId} | reason={errorMsg} | stage={status?.Stage}");
		return DolaCdpApiResult.Fail(errorMsg, taskId);
	}

	private async Task<StatusResponse?> GetStatusAsync(string taskId)
	{
		using var resp = await Http.GetAsync(new Uri(_baseUri, $"video/status/{Uri.EscapeDataString(taskId)}"));
		var body = await resp.Content.ReadAsStringAsync();
		if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"status HTTP {(int)resp.StatusCode}: {body}");
		return JsonSerializer.Deserialize<StatusResponse>(body, JsonOptions);
	}

	private async Task<ResultResponse?> GetResultAsync(string taskId)
	{
		using var resp = await Http.GetAsync(new Uri(_baseUri, $"video/result/{Uri.EscapeDataString(taskId)}"));
		var body = await resp.Content.ReadAsStringAsync();
		if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"result HTTP {(int)resp.StatusCode}: {body}");
		return JsonSerializer.Deserialize<ResultResponse>(body, JsonOptions);
	}

	public static string BuildGenerateRequestJson(VideoTask task) =>
		JsonSerializer.Serialize(BuildGenerateRequest(task), JsonOptions);

	private static GenerateRequest BuildGenerateRequest(VideoTask task)
	{
		var duration = GenerationSpec.RequireDuration(task.Duration);
		return new GenerateRequest
		{
			Prompt = task.Prompt,
			Duration = int.Parse(duration),
			Ratio = GenerationSpec.RequireRatio(task.Ratio),
			ImageBase64List = task.ReferenceImagePaths
				.Where(File.Exists)
				.Select(path => Convert.ToBase64String(File.ReadAllBytes(path)))
				.ToList()
		};
	}

	private sealed class HealthResponse
	{
		public bool Ok { get; set; }
		public bool CdpOk { get; set; }
	}

	private sealed class GenerateRequest
	{
		public string Prompt { get; set; } = "";
		public int Duration { get; set; }
		public string Ratio { get; set; } = GenerationSpec.DefaultRatio;
		public List<string> ImageBase64List { get; set; } = new();
	}

	private sealed class SubmitResponse
	{
		public string? TaskId { get; set; }
	}

	private sealed class StatusResponse
	{
		public string? Status { get; set; }
		public string? Stage { get; set; }
		public string? Error { get; set; }
	}

	private sealed class ResultResponse
	{
		public bool VideoReady { get; set; }
		public string? FileUrl { get; set; }
		public string? VideoPath { get; set; }
	}
}

public sealed class VideoRetryPolicy
{
	public int MaxRetries = 3;             // 最大重试次数
	public int BaseBackoffMs = 2000;       // 基础退避毫秒
	public double Jitter = 0.3;            // 抖动系数 [0,1)，实际退避落在 (1-Jitter)~(1+Jitter) 倍之间
	public int PollMaxSeconds = 1200;      // 单次生成轮询上限（秒）
}

public sealed class DolaCdpApiResult
{
	private DolaCdpApiResult(bool success, string? error, string? taskId, string? fileUrl, string? remoteVideoPath, long fileSize, bool isPlatformTimeout)
	{
		Success = success;
		Error = error;
		TaskId = taskId;
		FileUrl = fileUrl;
		RemoteVideoPath = remoteVideoPath;
		FileSize = fileSize;
		IsPlatformTimeout = isPlatformTimeout;
	}

	public bool Success { get; }
	public string? Error { get; }
	public string? TaskId { get; }
	public string? FileUrl { get; }
	public string? RemoteVideoPath { get; }
	public long FileSize { get; }
	/// <summary>
	/// 平台侧超时：轮询耗尽且 lastStatus=UNKNOWN 或从未 completed。
	/// 此时平台未确认扣费，调用方不应写入额度。
	/// </summary>
	public bool IsPlatformTimeout { get; }

	public static DolaCdpApiResult Ok(string taskId, string fileUrl, string? remoteVideoPath, long fileSize) =>
		new(true, null, taskId, fileUrl, remoteVideoPath, fileSize, false);

	public static DolaCdpApiResult Fail(string error, string? taskId = null, bool isPlatformTimeout = false) =>
		new(false, error, taskId, null, null, 0, isPlatformTimeout);
}
