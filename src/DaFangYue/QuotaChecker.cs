using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 账号额度信息
/// </summary>
public class QuotaInfo
{
	public string AccountId { get; set; } = "";
	public string AccountName { get; set; } = "";
	
	// 豆包额度
	public int DoubaoDailyQuota { get; set; } = -1;     // 每日总额度(-1=未知)
	public int DoubaoUsedQuota { get; set; } = 0;        // 已使用
	public int DoubaoRemainingQuota { get; set; } = -1;  // 剩余
	
	// DOLA额度
	public int DolaDailyQuota { get; set; } = -1;
	public int DolaUsedQuota { get; set; } = 0;
	public int DolaRemainingQuota { get; set; } = -1;
	
	// 状态
	public bool IsAvailable { get; set; } = true;        // 账号是否可用（未被封禁）
	public string? StatusMessage { get; set; }
	public string QuotaSource { get; set; } = "unknown";
	public string? RawQuotaText { get; set; }
	public DateTime LastCheckTime { get; set; }
	public int ErrorCode { get; set; } = 0;
}

/// <summary>
/// 账号额度检测器
/// 定期检测每个账号的剩余额度并显示在UI上
/// </summary>
public class QuotaChecker : IDisposable
{
	private readonly MainWindow _window;
	private readonly DispatcherTimer _checkTimer;
	private readonly Dictionary<string, QuotaInfo> _quotaCache = new();
	private static HttpClient CreateHttpClient()
	{
		var handler = new System.Net.Http.SocketsHttpHandler
		{
			PooledConnectionLifetime = TimeSpan.FromMinutes(5),  // 定期重建连接避免DNS过期
			MaxConnectionsPerServer = 10,
			EnableMultipleHttp2Connections = true
		};
		
		return new HttpClient(handler)
		{
			Timeout = TimeSpan.FromSeconds(AppConfig.QuotaCheckTimeoutSeconds)
		};
	}
	
	private static readonly HttpClient _httpClient = CreateHttpClient();
	private readonly RateLimiter _rateLimiter = new();
	private bool _disposed;
	private bool _isChecking;

	// 配置
	public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(30); // 每30分钟检测一次

	public event Action<string, QuotaInfo>? QuotaUpdated; // accountId, quotaInfo
	public event Action<IReadOnlyList<QuotaInfo>>? AllQuotasUpdated;

	public IReadOnlyDictionary<string, QuotaInfo> AllQuotas => _quotaCache;

	public QuotaChecker(MainWindow window)
	{
		_window = window;
		_checkTimer = new DispatcherTimer { Interval = CheckInterval };
		_checkTimer.Tick += CheckTimer_Tick;
	}

	public void Start()
	{
		App.LogMessage("Quota", $"额度检测启动 | 间隔={CheckInterval}");
		_checkTimer.Start();
		_ = RunInitialChecksAsync();
	}

	public void Stop()
	{
		_checkTimer.Stop();
		App.LogMessage("Quota", "额度检测已停止");
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		Stop();
		_checkTimer.Tick -= CheckTimer_Tick;
		GC.SuppressFinalize(this);
	}

	private async void CheckTimer_Tick(object? sender, EventArgs e)
	{
		if (_isChecking) return;
		_isChecking = true;
		try
		{
			await CheckAllAccountsAsync();
		}
		catch (Exception ex)
		{
			App.LogException("Quota.Tick", ex);
		}
		finally
		{
			_isChecking = false;
		}
	}

	private async Task RunInitialChecksAsync()
	{
		foreach (var delay in new[] { 2000, 30000, 90000 })
		{
			await Task.Delay(delay);
			if (_disposed) return;
			try
			{
				App.LogMessage("Quota", $"启动额度同步: delay={delay}ms");
				await CheckAllAccountsAsync();
			}
			catch (Exception ex)
			{
				App.LogException("Quota.InitialCheck", ex);
			}
		}
	}

	/// <summary>手动触发检测所有账号</summary>
	public async Task CheckAllAccountsAsync()
	{
		_window.NormalizeDailyQuotaStates();
		var sessions = _window.GetSessions();
		var results = new List<QuotaInfo>();
		
		foreach (var kv in sessions)
		{
			var info = await CheckSingleAccountAsync(
				kv.Key,
				_window.TryGetSessionCoreWebView2(kv.Key, out var cwv) ? cwv : null);
			if (info != null) results.Add(info);
		}
		
		if (results.Count > 0)
			AllQuotasUpdated?.Invoke(results);
		
		UpdateStatusBarSummary(results);
	}

	/// <summary>检测单个账号额度</summary>
	public async Task<QuotaInfo?> CheckSingleAccountAsync(string accountId, CoreWebView2? cwv)
	{
		var info = new QuotaInfo
		{
			AccountId = accountId,
			AccountName = accountId,
			LastCheckTime = DateTime.Now
		};

		if (cwv == null)
		{
			info.IsAvailable = false;
			info.StatusMessage = "浏览器未初始化";
			return info;
		}

		try
		{
			var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
			var platform = account?.Type
				?? (cwv.Source?.Contains("dola.com", StringComparison.OrdinalIgnoreCase) == true ? AccountType.Dola : AccountType.Doubao);
			var cookieOrigin = platform == AccountType.Dola ? "https://www.dola.com" : "https://www.doubao.com";
			var cookies = string.Join("; ",
				(await cwv.CookieManager.GetCookiesAsync(cookieOrigin))
					.Select(c => $"{c.Name}={c.Value}"));

			if (string.IsNullOrEmpty(cookies))
			{
				info.IsAvailable = false;
				info.StatusMessage = "无Cookie，可能未登录";
				_quotaCache[accountId] = info;
				QuotaUpdated?.Invoke(accountId, info);
				return info;
			}

			if (platform == AccountType.Dola)
			{
				var dolaResult = await CheckDolaQuotaAsync(cookies);
				info.DolaDailyQuota = dolaResult.daily;
				info.DolaUsedQuota = dolaResult.used;
				info.DolaRemainingQuota = dolaResult.remaining;
				info.IsAvailable = dolaResult.available;
				info.QuotaSource = dolaResult.remaining >= 0 ? "api" : "unknown";
				if (dolaResult.remaining <= 0)
					ApplyPageQuotaFallback(info, await CheckQuotaFromPageTextAsync(cwv, platform), platform);
			}
			else
			{
				var doubaoResult = await CheckDoubaoQuotaAsync(cookies);
				info.DoubaoDailyQuota = doubaoResult.daily;
				info.DoubaoUsedQuota = doubaoResult.used;
				info.DoubaoRemainingQuota = doubaoResult.remaining;
				info.IsAvailable = doubaoResult.available;
				info.QuotaSource = doubaoResult.remaining >= 0 ? "api" : "unknown";
				if (doubaoResult.remaining <= 0)
					ApplyPageQuotaFallback(info, await CheckQuotaFromPageTextAsync(cwv, platform), platform);
			}
			var remaining = platform == AccountType.Dola ? info.DolaRemainingQuota : info.DoubaoRemainingQuota;
			if (remaining < 0 && info.QuotaSource == "unknown")
			{
				info.IsAvailable = false;
				info.StatusMessage = "额度未知";
			}
			else
			{
				info.StatusMessage = info.IsAvailable
					? info.QuotaSource == "page" ? $"页面额度: {info.RawQuotaText}" : "正常"
					: "可能受限";
			}

			_quotaCache[accountId] = info;
			QuotaUpdated?.Invoke(accountId, info);

			// [Cluster A] 平台真值对账 + 全账号闭环台账：根治台账虚高（与平台真值脱节）
			try
			{
				var ledger = _window.GetQuotaLedger();
				if (QuotaConfig.ReconcileWithPlatform && platform == AccountType.Dola && info.DolaRemainingQuota >= 0)
				{
					// 平台探测到 DOLA 剩余额度：以真值覆盖本地估算（UsedUnits/RemainingUnits 将被重写）
					ledger.SynchronizeFromPlatform(
						accountId,
						info.DolaRemainingQuota,
						info.DolaDailyQuota >= 0 ? info.DolaDailyQuota : null);
				}
				// 其余（含 Doubao 或无可用的 DOLA 真值）：下方 EnsureEntryForAccount 统一补齐台账条目（闭环）

				// 全账号闭环：确保任意有 session 的账号今日都有台账条目（解决 17 个无 entry 缺口）
				ledger.EnsureEntryForAccount(accountId, QuotaConfig.DefaultDailyQuotaUnits);
			}
			catch (Exception ex)
			{
				App.LogException("QuotaChecker.Reconcile", ex);
			}

			App.LogMessage("Quota", 
				$"[{accountId}] {platform}: 豆包:{info.DoubaoRemainingQuota}/{info.DoubaoDailyQuota} " +
				$"DOLA:{info.DolaRemainingQuota}/{info.DolaDailyQuota} source={info.QuotaSource}");
		}
		catch (Exception ex)
		{
			info.ErrorCode = -1;
			info.StatusMessage = ex.Message;
			info.IsAvailable = false;
			App.LogException("Quota.Check", ex);
		}

		return info;
	}

	private static void ApplyPageQuotaFallback(
		QuotaInfo info,
		(bool found, int daily, int used, int remaining, string sourceText) page,
		AccountType platform)
	{
		if (!page.found) return;
		if (page.remaining <= 0)
		{
			App.LogMessage("Quota.PageText", $"忽略页面检测到的非正额度，避免旧对话误写0 | {platform} | {page.sourceText}");
			return;
		}
		if (platform == AccountType.Dola)
		{
			info.DolaDailyQuota = page.daily;
			info.DolaUsedQuota = page.used;
			info.DolaRemainingQuota = page.remaining;
		}
		else
		{
			info.DoubaoDailyQuota = page.daily;
			info.DoubaoUsedQuota = page.used;
			info.DoubaoRemainingQuota = page.remaining;
		}
		info.QuotaSource = "page";
		info.RawQuotaText = page.sourceText;
		info.IsAvailable = page.remaining >= 0;
	}

	/// <summary>
	/// 检测豆包额度
	 /// 通过调用豆包用户信息/配额API获取
	/// </summary>
	private async Task<(int daily, int used, int remaining, bool available)> CheckDoubaoQuotaAsync(string cookies)
	{
		try
		{
			// 方案1: 尝试调用豆包内部配额接口
			using var req = new HttpRequestMessage(HttpMethod.Get,
				"https://www.doubao.com/samantha/user/info?" +
				"aid=497858&device_platform=web&samantha_web=1&version_code=20800");
			req.Headers.Add("Cookie", cookies);
			req.Headers.Add("Referer", "https://www.doubao.com/");
			req.Headers.Add("Origin", "https://www.doubao.com");

			await _rateLimiter.WaitForPermissionAsync();
			using var resp = await _httpClient.SendAsync(req);
			var body = await resp.Content.ReadAsStringAsync();

			if (resp.IsSuccessStatusCode)
			{
				return ParseQuotaFromJson(body, "doubao");
			}

			// 方案2: 通过页面JS检测
			return (-1, 0, -1, resp.StatusCode != System.Net.HttpStatusCode.Unauthorized);
		}
		catch
		{
			return (-1, 0, -1, false);
		}
	}

	/// <summary>
	/// 检测DOLA额度
	/// </summary>
	private async Task<(int daily, int used, int remaining, bool available)> CheckDolaQuotaAsync(string cookies)
	{
		try
		{
			using var req = new HttpRequestMessage(HttpMethod.Get,
				"https://www.dola.com/samantha/user/info?" +
				"aid=497858&device_platform=web&samantha_web=1&version_code=20800");
			req.Headers.Add("Cookie", cookies);
			req.Headers.Add("Referer", "https://www.dola.com/");
			req.Headers.Add("Origin", "https://www.dola.com");

			await _rateLimiter.WaitForPermissionAsync();
			using var resp = await _httpClient.SendAsync(req);
			var body = await resp.Content.ReadAsStringAsync();

			if (resp.IsSuccessStatusCode)
			{
				return ParseQuotaFromJson(body, "dola");
			}

			return (-1, 0, -1, resp.StatusCode != System.Net.HttpStatusCode.Unauthorized);
		}
		catch
		{
			return (-1, 0, -1, false);
		}
	}

	/// <summary>
	/// 从JSON响应中解析额度信息
	/// 支持多种可能的返回格式
	/// </summary>
	private (int daily, int used, int remaining, bool available) ParseQuotaFromJson(string json, string source)
	{
		try
		{
			var doc = JsonDocument.Parse(json);
			var root = doc.RootElement;

			// 检查错误码
			if (root.TryGetProperty("code", out var code) && code.GetInt32() != 0)
			{
				var msg = root.TryGetProperty("msg", out var m) ? m.GetString() ?? "" : "未知错误";
				App.LogMessage($"Quota.{source}", $"API返回错误: {code.GetInt32()} - {msg}");
				return (-1, 0, -1, false);
			}

			int daily = -1, used = 0, remaining = -1;

			// 尝试多种字段名格式
			string[] dailyKeys = { "daily_quota", "dailyQuota", "daily_limit", "dailyLimit", "total_quota", "totalQuota", "quota", "limit" };
			string[] usedKeys = { "used_quota", "usedQuota", "used", "consumed", "count" };
			string[] remainKeys = { "remaining", "remain", "left", "remaining_quota", "remainingQuota" };

			// 优先从 data 字段获取
			JsonElement dataEl = root;
			if (root.TryGetProperty("data", out var data))
				dataEl = data;

			foreach (var key in dailyKeys)
				if (TryGetInt(dataEl, key, out var d)) { daily = d; break; }
			foreach (var key in usedKeys)
				if (TryGetInt(dataEl, key, out var u)) { used = u; break; }
			foreach (var key in remainKeys)
				if (TryGetInt(dataEl, key, out var r)) { remaining = r; break; }

			// 如果remaining没找到但daily和used有，计算一下
			if (remaining == -1 && daily > 0)
				remaining = Math.Max(0, daily - used);

			return (daily, used, remaining, true);
		}
		catch (Exception ex)
		{
			App.LogException($"Quota.Parse.{source}", ex);
			return (-1, 0, -1, true);
		}
	}

	private static bool TryGetInt(JsonElement el, string property, out int value)
	{
		value = 0;
		if (!el.TryGetProperty(property, out var prop)) return false;
		switch (prop.ValueKind)
		{
			case JsonValueKind.Number:
				value = prop.GetInt32(); return true;
			case JsonValueKind.String:
				return int.TryParse(prop.GetString(), out value);
			default:
				return false;
		}
	}

	/// <summary>
	 /// 通过JS注入方式检测页面上的额度显示
	 /// 作为API方式的补充
	/// </summary>
	private static string ShortText(string text, int maxLength = 120)
	{
		var compact = Regex.Replace(text, @"\s+", " ").Trim();
		return compact.Length <= maxLength ? compact : compact[..maxLength] + "...";
	}

	private async Task<(bool found, int daily, int used, int remaining, string sourceText)> CheckQuotaFromPageTextAsync(CoreWebView2 cwv, AccountType platform)
	{
		try
		{
			var encoded = await cwv.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
			var text = JsonSerializer.Deserialize<string>(encoded) ?? "";
			var parsed = ParseQuotaFromPageText(text, platform);
			if (parsed.found)
			{
				App.LogMessage("Quota.PageText", $"{platform} parsed remaining={parsed.remaining} | {parsed.sourceText}");
			}
			else if (text.Contains("额度", StringComparison.OrdinalIgnoreCase) || text.Contains("quota", StringComparison.OrdinalIgnoreCase))
			{
				App.LogMessage("Quota.PageText", $"{platform} no match | {ShortText(text, 240)}");
			}
			return parsed;
		}
		catch (Exception ex)
		{
			App.LogException("Quota.PageText", ex);
			return (false, -1, 0, -1, "");
		}
	}

	private static (bool found, int daily, int used, int remaining, string sourceText) ParseQuotaFromPageText(string text, AccountType platform)
	{
		if (string.IsNullOrWhiteSpace(text)) return (false, -1, 0, -1, "");
		var compact = Regex.Replace(text, @"\s+", " ").Trim();
		var costPerVideo = ExtractFirstInt(compact, @"(?:将消耗|消耗)\s*(\d+)\s*个视频生成额度");
		if (costPerVideo <= 0) costPerVideo = 1;

		var directVideoPatterns = new[]
		{
			@"(?:今天|今日).*?(?:还能|可|可以|能)\s*生成\s*(\d+)\s*个",
			@"(?:每天|每日)\s*(?:能|可|可以)\s*生成\s*(\d+)\s*个"
		};
		foreach (var pattern in directVideoPatterns)
		{
			var match = Regex.Match(compact, pattern, RegexOptions.IgnoreCase);
			if (match.Success && int.TryParse(match.Groups[1].Value, out var remaining))
				return (true, -1, 0, remaining * costPerVideo, ShortText(match.Value));
		}

		var rawQuotaPatterns = new[]
		{
			@"(?:今日|今天)\s*剩余\s*(\d+)\s*个视频生成额度",
			@"(?:今日|今天).*?剩余\s*(\d+).*?视频生成额度",
			@"剩余\s*(\d+)\s*个视频生成额度",
			@"视频生成额度\s*(?:剩余)?\s*(\d+)"
		};
		foreach (var pattern in rawQuotaPatterns)
		{
			var match = Regex.Match(compact, pattern, RegexOptions.IgnoreCase);
			if (!match.Success || !int.TryParse(match.Groups[1].Value, out var rawRemaining)) continue;
			return (true, -1, 0, Math.Max(0, rawRemaining), ShortText(match.Value));
		}

		return (false, -1, 0, -1, "");
	}

	private static int ExtractFirstInt(string text, string pattern)
	{
		var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
		return match.Success && int.TryParse(match.Groups[1].Value, out var value) ? value : -1;
	}

	public async Task<QuotaInfo?> CheckViaPageJsAsync(string accountId, CoreWebView2 cwv)
	{
		try
		{
			var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
			var platform = account?.Type ?? AccountType.Doubao;
			var parsed = await CheckQuotaFromPageTextAsync(cwv, platform);
			var info = new QuotaInfo
			{
				AccountId = accountId,
				LastCheckTime = DateTime.Now,
				DoubaoRemainingQuota = platform == AccountType.Doubao && parsed.remaining > 0 ? parsed.remaining : -1,
				DoubaoDailyQuota = platform == AccountType.Doubao ? parsed.daily : -1,
				DolaRemainingQuota = platform == AccountType.Dola && parsed.remaining > 0 ? parsed.remaining : -1,
				DolaDailyQuota = platform == AccountType.Dola ? parsed.daily : -1,
				QuotaSource = parsed.found && parsed.remaining > 0 ? "page" : "unknown",
				RawQuotaText = parsed.sourceText,
				StatusMessage = parsed.found && parsed.remaining <= 0 ? "页面额度疑似旧对话，未更新" : parsed.found ? "页面检测成功" : "未找到额度信息"
			};

			_quotaCache[accountId] = info;
			return info;
		}
		catch (Exception ex)
		{
			App.LogException("Quota.JsCheck", ex);
			return null;
		}
	}

	private void UpdateStatusBarSummary(List<QuotaInfo> results)
	{
		try
		{
			int available = results.Count(q => q.IsAvailable);
			int lowQuota = results.Count(q =>
			{
				var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == q.AccountId);
				var remaining = account?.Type == AccountType.Dola ? q.DolaRemainingQuota : q.DoubaoRemainingQuota;
				return remaining >= 0 && remaining <= 2;
			});
			var sb = new StringBuilder();
			sb.Append($"[{DateTime.Now:HH:mm:ss}] 额度检测: {available}/{results.Count}在线");
			if (lowQuota > 0) sb.Append($" | ⚠️{lowQuota}个账号额度不足");
			
			_window.Dispatcher.Invoke(() => _window.StatusTextBlock.Text = sb.ToString());
		}
		catch (Exception ex) { App.LogException("QuotaChecker.UpdateStatusBarSummary", ex); }
	}

	/// <summary>生成额度报告</summary>
	public string GenerateReport()
	{
		var sb = new StringBuilder();
		sb.AppendLine($"═══ 额度报告 [{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ═══");
		sb.AppendLine($"{"账号",-20} {"豆包剩余",-10} {"DOLA剩余",-10} {"状态",-8}");
		sb.AppendLine(new string('─', 55));
		
		foreach (var kv in _quotaCache.OrderBy(q => q.Key))
		{
			var q = kv.Value;
			var doubaoStr = q.DoubaoRemainingQuota >= 0 ? $"{q.DoubaoRemainingQuota}/{q.DoubaoDailyQuota}" : "未知";
			var dolaStr = q.DolaRemainingQuota >= 0 ? $"{q.DolaRemainingQuota}/{q.DolaDailyQuota}" : "未知";
			var status = q.IsAvailable ? "✅" : "❌";
			
			sb.AppendLine($"{q.AccountName,-20} {doubaoStr,-10} {dolaStr,-10} {status,-8}");
		}
		
		return sb.ToString();
	}
}
