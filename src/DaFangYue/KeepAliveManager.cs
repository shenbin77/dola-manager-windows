using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 检测 + 自动保活管理器
/// 定时访问首页保持Cookie活跃 + 掉线检测 + 弹窗提醒
/// </summary>
public class KeepAliveManager : IDisposable
{
	private readonly MainWindow _window;
	private readonly DispatcherTimer _keepAliveTimer;
	private readonly DispatcherTimer _checkTimer;
	private readonly Dictionary<string, DateTime> _lastCheckTime = new();
	private readonly Dictionary<string, DateTime> _lastInactiveKeepAliveTime = new();
	private readonly Dictionary<string, bool> _loginStatusCache = new();
	private bool _disposed;
	private bool _isKeepingAlive;
	private bool _isCheckingLogin;
	
	// 配置
	public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromMinutes(10);  // [修复] 保活间隔：10分钟（更频繁保持Cookie活跃）
	public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(3);       // [修复] 掉线检测间隔：3分钟（更快发现问题）
	public int MaxFailedChecksBeforeAlert { get; set; } = 6;                     // 连续失败6次才处理，避免短暂加载/误判导致重复登录
	public bool AutoReloginEnabled { get; set; } = true;                         // 启用自动重登
	public int InactiveSessionKeepAliveBatchSize { get; set; } = 8;              // 空闲时分批唤醒未打开的DOLA会话，避免长期不触碰导致掉线
	public TimeSpan InactiveSessionMinInterval { get; set; } = TimeSpan.FromHours(2);
	private readonly Dictionary<string, int> _consecutiveFailures = new();
	private readonly RateLimiter _rateLimiter = new();

	// [Cluster B] 检测器误报抑制：群体翻转检测
	private static readonly int FleetFlipWindowSeconds = 30;   // 群体翻转统计滑动窗口（秒）
	private static readonly int FleetFlipSuppressThreshold = 5; // 窗口内≥此数账号掉线翻转即判定为群体事件

	// [Cluster B] 重登死循环熔断
	private static readonly int ReloginCooldownMinutes = 30;   // 熔断后冷却时间（分钟）
	private static readonly int ReloginMaxAttempts = 3;        // 单账号连续重登尝试上限

	// [Cluster B] 检测抖动：避免所有账号同步翻转触发群体误报
	private static readonly int JitterSeconds = 45;            // 每账号检测前随机延迟上限（秒）

	private readonly FleetFlipDetector _fleetFlipDetector = new(FleetFlipWindowSeconds, FleetFlipSuppressThreshold);
	private readonly ReloginCircuitBreaker _circuitBreaker = new(ReloginMaxAttempts, TimeSpan.FromMinutes(ReloginCooldownMinutes));
	private readonly Dictionary<string, DateTime> _firstFailureTime = new();
	private readonly Random _jitterRandom = new();
	public bool IsRunning { get; private set; }
	public DateTime? LastKeepAliveTime { get; private set; }
	public int LastKeepAliveAccountCount { get; private set; }

	public event Action<string, bool>? LoginStatusChanged
	{
		add => _loginStatusChanged += value;
		remove => _loginStatusChanged -= value;
	}

	public KeepAliveManager(MainWindow window)
	{
		_window = window;

		// 保活定时器：静默刷新首页
		_keepAliveTimer = new DispatcherTimer { Interval = KeepAliveInterval };
		_keepAliveTimer.Tick += KeepAliveTimer_Tick;
		
		// 检测定时器：检查登录状态
		_checkTimer = new DispatcherTimer { Interval = CheckInterval };
		_checkTimer.Tick += CheckTimer_Tick;
	}

	public void Start()
	{
		App.LogMessage("KeepAlive", $"保活系统启动 | 保活间隔={KeepAliveInterval} | 检测间隔={CheckInterval}");
		IsRunning = true;
		_keepAliveTimer.Start();
		_checkTimer.Start();
	}

	public void Stop()
	{
		_keepAliveTimer.Stop();
		_checkTimer.Stop();
		IsRunning = false;
		App.LogMessage("KeepAlive", "保活系统已停止");
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		Stop();
		_keepAliveTimer.Tick -= KeepAliveTimer_Tick;
		_checkTimer.Tick -= CheckTimer_Tick;
		_loginStatusChanged = null;
		GC.SuppressFinalize(this);
	}
	
	private Action<string, bool>? _loginStatusChanged;

	private async void KeepAliveTimer_Tick(object? sender, EventArgs e)
	{
		if (_isKeepingAlive) return;
		_isKeepingAlive = true;
		try
		{
			await PerformKeepAliveAsync();
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.Tick", ex);
		}
		finally
		{
			_isKeepingAlive = false;
		}
	}

	private async void CheckTimer_Tick(object? sender, EventArgs e)
	{
		if (_isCheckingLogin) return;
		_isCheckingLogin = true;
		try
		{
			await CheckAllAccountsLoginStatusAsync();
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.CheckTick", ex);
		}
		finally
		{
			_isCheckingLogin = false;
		}
	}

	/// <summary>
	/// 执行保活：轻触当前站点和首页，保持账号 profile 活跃；不清 Cookie、不强制重登。
	/// </summary>
	private async Task PerformKeepAliveAsync()
	{
		App.LogMessage("KeepAlive", "=== 开始执行智能保活 ===");
		var sessions = _window.GetSessions();
		int count = 0;
		
		foreach (var kv in sessions)
		{
			try
			{
				if (!_window.TryGetSessionCoreWebView2(kv.Key, out var cwv)) continue;
				
				await _rateLimiter.WaitForPermissionAsync();
				
				var result = await TouchCurrentPageAsync(cwv);
				count++;
				App.LogMessage("KeepAlive", $"轻量保活账号 {kv.Key} -> {result}");
			}
			catch (Exception ex)
			{
				App.LogException("KeepAlive.PerformKeepAlive", ex);
			}
		}

		var inactiveCount = await PerformInactiveDolaSessionKeepAliveAsync(sessions.Keys);
		
		LastKeepAliveTime = DateTime.Now;
		LastKeepAliveAccountCount = count + inactiveCount;
		App.LogMessage("KeepAlive", $"=== 轻量保活完成，活动会话 {count} 个，后台唤醒 {inactiveCount} 个 ===");
		_window.StatusTextBlock.Text = $"[{DateTime.Now:HH:mm:ss}] 轻量保活完成，{count}+{inactiveCount}个账号在线";
	}

	private static async Task<string> TouchCurrentPageAsync(CoreWebView2 cwv)
	{
		// 轻量保活：只访问当前页面和首页/聊天页，记录真实状态；不假设某个私有 API 一定存在。
		return await cwv.ExecuteScriptAsync(@"
(function() {
    try {
        var loc = new URL(window.location.href);
        var origin = loc.origin || '';
        var host = loc.hostname || '';
        var isDola = /(^|\.)dola\.com$/i.test(host);
        var isDoubao = /(^|\.)doubao\.com$/i.test(host);
        if (!isDola && !isDoubao) {
            return JSON.stringify({status: 'skip', url: window.location.href});
        }
        
        fetch(window.location.href, {
            method: 'GET',
            credentials: 'include',
            cache: 'no-store'
        }).catch(function() {});
        
        var keepUrl = isDola ? origin + '/chat/' : origin + '/';
        fetch(keepUrl, {
            method: 'GET',
            credentials: 'include',
            cache: 'no-store'
        }).catch(function() {});
        
        var text = (document.body && (document.body.innerText || document.body.textContent) || '').replace(/\s+/g, ' ');
        var hasComposer = !!document.querySelector('textarea, [contenteditable=""true""]')
            || /发消息|视频生成|图像生成|新对话|AI\s*创作/i.test(text);
        var hasLoginUi = /登录|登陆|Login|Log in|Sign in/i.test(text) && !hasComposer;
        var cookieCount = document.cookie ? document.cookie.split(';').filter(Boolean).length : 0;
        
        return JSON.stringify({
            status: 'sent',
            url: window.location.href,
            hasComposer: hasComposer,
            hasLoginUi: hasLoginUi,
            cookieCount: cookieCount
        });
    } catch (e) {
        return 'error:' + (e && e.message ? e.message : e);
    }
})()");
	}

	private async Task<int> PerformInactiveDolaSessionKeepAliveAsync(IEnumerable<string> activeSessionIds)
	{
		if (InactiveSessionKeepAliveBatchSize <= 0) return 0;
		if (_window.IsLoginOperationActive || _window.LoginOperationQueueLength > 0)
		{
			App.LogMessage("KeepAlive.InactiveSweep", "登录维护通道正在工作，跳过本轮后台保活");
			return 0;
		}
		if (HasActiveVideoTasks())
		{
			App.LogMessage("KeepAlive.InactiveSweep", "检测到视频任务队列非空，跳过未活跃账号后台保活，避免抢占生成账号");
			return 0;
		}

		var activeIds = activeSessionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var now = DateTime.Now;
		var candidates = _window.GetAccountsList()
			.Where(a => a.Type == AccountType.Dola
			            && a.LoginState == AccountLoginState.LoggedIn
			            && !activeIds.Contains(a.Id))
			.Where(a => !_lastInactiveKeepAliveTime.TryGetValue(a.Id, out var last)
			            || now - last >= InactiveSessionMinInterval)
			.OrderBy(a => _lastInactiveKeepAliveTime.TryGetValue(a.Id, out var last) ? last : DateTime.MinValue)
			.ThenBy(a => a.LastCheckedAt ?? DateTime.MinValue)
			.Take(InactiveSessionKeepAliveBatchSize)
			.ToList();

		if (candidates.Count == 0) return 0;

		App.LogMessage("KeepAlive.InactiveSweep", $"开始后台唤醒未活跃DOLA会话 {candidates.Count} 个");
		var touched = 0;
		foreach (var account in candidates)
		{
			try
			{
				await _rateLimiter.WaitForPermissionAsync();
				await _window.SwitchAccountAsync(account);
				await Task.Delay(1500);
				if (!_window.TryGetSessionCoreWebView2(account.Id, out var cwv)) continue;

				var keepAlive = await TouchCurrentPageAsync(cwv);
				var status = await CheckSingleAccountLoginAsync(account.Id, cwv);
				_lastInactiveKeepAliveTime[account.Id] = DateTime.Now;
				touched++;
				App.LogMessage("KeepAlive.InactiveSweep",
					$"后台保活账号 {account.Id} -> keepAlive={keepAlive}; login={status?.ToString() ?? "unknown"}");
			}
			catch (Exception ex)
			{
				App.LogException("KeepAlive.InactiveSweep", ex);
			}
		}

		return touched;
	}

	private bool HasActiveVideoTasks()
	{
		try
		{
			return _window.GetTaskScheduler().Tasks.Any(t =>
				t.Status is TaskStatus.Pending or TaskStatus.Running or TaskStatus.Retrying or TaskStatus.AwaitingReconciliation);
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.ActiveTaskCheck", ex);
			return true;
		}
	}

	/// <summary>
	/// 检查所有账号的登录状态
	/// </summary>
	private async Task CheckAllAccountsLoginStatusAsync()
	{
		var sessions = _window.GetSessions();
		var accountIds = RuntimeSessionSafety.SnapshotKeys(sessions);
		foreach (var accountId in accountIds)
		{
			// [Cluster B] 每账号检测前加随机抖动，打散同步翻转，避免群体误报
			await Task.Delay(TimeSpan.FromSeconds(_jitterRandom.Next(0, JitterSeconds + 1)));
			await CheckSingleAccountLoginAsync(
				accountId,
				_window.TryGetSessionCoreWebView2(accountId, out var cwv) ? cwv : null);
		}
	}

	/// <summary>
	/// 检查单个账号是否在线。返回 null 表示页面状态无法可靠判断。
	/// </summary>
	public async Task<bool?> CheckSingleAccountLoginAsync(string accountId, CoreWebView2? cwv)
	{
		if (!_window.Dispatcher.CheckAccess())
		{
			var dispatcherOperation = _window.Dispatcher.InvokeAsync(
				() => CheckSingleAccountLoginAsync(accountId, cwv));
			var nested = await dispatcherOperation.Task.ConfigureAwait(false);
			return await nested.ConfigureAwait(false);
		}

		if (cwv == null) return null;
		
		try
		{
			var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
			var platform = account?.Type
				?? (cwv.Source?.Contains("dola.com", StringComparison.OrdinalIgnoreCase) == true ? AccountType.Dola : AccountType.Doubao);
			var source = cwv.Source ?? "";
			var onLoginPage = false;
			if (Uri.TryCreate(source, UriKind.Absolute, out var currentUri))
			{
				var host = currentUri.Host;
				var path = currentUri.AbsolutePath;
				onLoginPage = host.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase)
					|| host.Contains("passport", StringComparison.OrdinalIgnoreCase)
					|| path.Contains("/login", StringComparison.OrdinalIgnoreCase)
					|| path.Contains("/signin", StringComparison.OrdinalIgnoreCase)
					|| path.Contains("/passport", StringComparison.OrdinalIgnoreCase);
			}
			var serverCookies = await cwv.CookieManager.GetCookiesAsync(
				platform == AccountType.Dola ? "https://www.dola.com" : "https://www.doubao.com");
			var cookieNames = serverCookies.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var hasStrongLoginCookie = LoginCookiePolicy.HasStrongLoginCookie(platform, cookieNames);

			// 多种检测策略组合
			var detectScript = @"
(function() {
    function visible(el) {
        if (!el) return false;
        var style = window.getComputedStyle(el);
        var rect = el.getBoundingClientRect();
        return style && style.display !== 'none' && style.visibility !== 'hidden'
            && style.opacity !== '0' && rect.width > 0 && rect.height > 0;
    }
    function text(el) {
        return ((el && (el.innerText || el.textContent)) || '').replace(/\s+/g, ' ').trim();
    }
    var candidates = Array.from(document.querySelectorAll('button,a,[role=""button""],[class*=""login""],[class*=""Login""],div,span')).filter(visible);
    var hasLoginBtn = candidates.some(function(el) {
        var t = text(el);
        return /^(登录|登陆|Login|Log in|Sign in|Sign up|注册)$/i.test(t);
    });
    var bodyText = text(document.body);
    var hasLoginText = /登录|登陆|Login|Log in|Sign in|Sign up|注册/i.test(bodyText);
    var hasLogout = /退出登录|退出账号|Log out|Logout|Sign out/i.test(bodyText);
    var hasAccountIdentity = /个人中心|账号设置|账户设置|账号中心|我的频道|creator balance|user[A-Za-z0-9]{3,}|@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/i.test(bodyText);

    // 检查cookie是否存在关键值
    var hasSession = document.cookie.includes('session') 
                  || document.cookie.includes('token')
                  || document.cookie.includes('sid')
                  || document.cookie.includes('passport')
                  || document.cookie.includes('sso');
    
    var loc = new URL(window.location.href);
    var host = loc.hostname.toLowerCase();
    var path = loc.pathname.toLowerCase();
    var isDolaHost = host === 'dola.com' || host.endsWith('.dola.com');
    var isDoubaoHost = host === 'doubao.com' || host.endsWith('.doubao.com');
    
    // DOLA 特有检测
    var hasDolaHistory = isDolaHost && /历史对话|主对话/i.test(bodyText);
    var hasDolaUserMenu = isDolaHost && candidates.some(function(el) {
        var t = text(el);
        if (t.length < 3 || t.length > 80) return false;
        if (/关于\s*Dola|Cookie|隐私|条款|我知道了|下载电脑版|登录|注册|新对话|AI\s*创作|发现智能体|媒体下载/i.test(t)) return false;
        var rect = el.getBoundingClientRect();
        return rect.left >= 0 && rect.left < 320 && rect.top > window.innerHeight - 180;
    });
    var hasDolaComposer = isDolaHost && (
        document.querySelector('textarea, [contenteditable=""true""]') !== null
        || /发消息|描述你想要的视频|视频生成|图像生成|帮我写作|快速|更多/i.test(bodyText)
    );
    
    // 豆包特有检测
    var hasDoubaoHistory = isDoubaoHost && /历史对话|主对话|查看历史/i.test(bodyText);
    var hasDoubaoUserMenu = isDoubaoHost && candidates.some(function(el) {
        var t = text(el);
        if (t.length < 3 || t.length > 80) return false;
        // 排除常见按钮，匹配用户菜单
        if (/关于\s*豆包|Cookie|隐私|条款|我知道了|下载电脑版|登录|注册|新对话|AI\s*创作|发现智能体|媒体下载|去水印|15秒/i.test(t)) return false;
        var rect = el.getBoundingClientRect();
        // 豆包用户菜单通常在左下角或左上角
        return (rect.left >= 0 && rect.left < 320 && rect.top > window.innerHeight - 180) ||
               (rect.left >= 0 && rect.left < 200 && rect.top < 100);
    });
    var hasDoubaoInput = isDoubaoHost && document.querySelector('textarea, [contenteditable=""true""]') !== null;
    
    var isLoginUrl = host.includes('accounts.google.com')
                  || host.includes('passport')
                  || /\/(login|signin|passport)(\/|$)/i.test(path);
    
    if (isDolaHost) {
        if (isLoginUrl || hasLoginBtn) return 'logged_out';
        if (hasLoginText && /下载电脑版|Cookie|我知道了/i.test(bodyText) && !hasDolaUserMenu) return 'logged_out';
        if (hasLogout || hasDolaUserMenu || hasAccountIdentity) return 'logged_in';
        if (path.startsWith('/chat') && hasDolaComposer) return 'composer_only';
        if (hasDolaHistory) return 'history_only';
        if (hasSession) return 'unknown';
        return 'unknown';
    }
    
    if (isDoubaoHost) {
        if (isLoginUrl || hasLoginBtn) return 'logged_out';
        if (hasLoginText && /下载电脑版|Cookie|我知道了/i.test(bodyText) && !hasDoubaoUserMenu && !hasDoubaoInput) return 'logged_out';
        if (hasLogout || hasDoubaoUserMenu || hasDoubaoInput || (hasDoubaoHistory && !hasLoginText)) return 'logged_in';
        if (hasSession) return 'unknown';
        return 'unknown';
    }

    if (isLoginUrl) return 'logged_out';
    if (hasLoginBtn) return 'logged_out';
    if (hasLogout || hasAccountIdentity) return 'logged_in';
    if (hasSession) return 'unknown';
    return 'unknown';
})()";

			var result = await cwv.ExecuteScriptAsync(detectScript);
			// ExecuteScriptAsync 返回JSON字符串，需要解析
			var statusStr = JsonSerializer.Deserialize<string>(result) ?? result.Trim('"');
			if (platform != AccountType.Dola && hasStrongLoginCookie && !onLoginPage)
			{
				statusStr = "logged_in";
				App.LogMessage("KeepAlive", $"账号 {accountId} {platform}强登录Cookie命中: {string.Join(",", cookieNames.Where(n => n.Contains("sid", StringComparison.OrdinalIgnoreCase) || n.Contains("uid", StringComparison.OrdinalIgnoreCase) || n.Contains("session", StringComparison.OrdinalIgnoreCase) || n.Contains("auth", StringComparison.OrdinalIgnoreCase)).Take(8))}");
			}
			
			if (statusStr == "unknown")
			{
				_lastCheckTime[accountId] = DateTime.Now;
				_loginStatusCache.Remove(accountId);
				_consecutiveFailures[accountId] = 0;
				_firstFailureTime.Remove(accountId);
				App.LogMessage("KeepAlive", $"账号 {accountId} 登录状态未知");
				return null;
			}

			var resolvedStatus = platform == AccountType.Dola
				? DolaSessionEvidencePolicy.ResolveBrowserState(statusStr)
				: statusStr == "logged_in" ? true : statusStr == "logged_out" ? false : null;
			if (resolvedStatus.HasValue && account != null)
			{
				var checkedAt = DateTime.Now;
				if (resolvedStatus == true)
					account.MarkLoginVerified(checkedAt);
				else
					account.LastCheckedAt = checkedAt;
				_window.SaveSettings();
			}
			// Visible DOLA login UI is authoritative negative evidence.
			if (platform == AccountType.Dola && statusStr == "logged_out")
			{
				var hadCachedStatus = _loginStatusCache.TryGetValue(accountId, out var cachedStatus);
				var persistedOnline = account?.LoginState == AccountLoginState.LoggedIn;
				_loginStatusCache[accountId] = false;
				_lastCheckTime[accountId] = DateTime.Now;
				_consecutiveFailures[accountId] = 0;
				_firstFailureTime.Remove(accountId);
				if (!hadCachedStatus || cachedStatus || persistedOnline)
					_window.Dispatcher.Invoke(() => _loginStatusChanged?.Invoke(accountId, false));
				App.LogMessage("KeepAlive", $"账号 {accountId} DOLA 登录界面可见，立即判定为未登录，不使用旧缓存");
				return false;
			}

			if (!resolvedStatus.HasValue)
			{
				_lastCheckTime[accountId] = DateTime.Now;
				_loginStatusCache.Remove(accountId);
				_consecutiveFailures[accountId] = 0;
				_firstFailureTime.Remove(accountId);
				App.LogMessage("KeepAlive", $"账号 {accountId} 登录状态未知: {statusStr}");
				return null;
			}

			bool isOnline = resolvedStatus.Value;
			bool hadPrevious = _loginStatusCache.ContainsKey(accountId);
			bool wasOnline = hadPrevious && _loginStatusCache[accountId];
			_lastCheckTime[accountId] = DateTime.Now;

			if (isOnline)
			{
				_loginStatusCache[accountId] = true;
				if (!hadPrevious || !wasOnline)
					_window.Dispatcher.Invoke(() => _loginStatusChanged?.Invoke(accountId, true));
				_consecutiveFailures[accountId] = 0;
				_firstFailureTime.Remove(accountId);
				if (hadPrevious && !wasOnline)
					App.LogMessage("KeepAlive", $"账号 {accountId} 已恢复在线");
				return true;
			}

			var persistedAccount = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
			if (!hadPrevious && persistedAccount?.LoginState == AccountLoginState.LoggedIn)
			{
				_loginStatusCache[accountId] = true;
				_consecutiveFailures[accountId] = 1;
				_firstFailureTime[accountId] = DateTime.Now;
				App.LogMessage("KeepAlive", $"账号 {accountId} 首次检测疑似掉线，保留已登录状态 (1/{MaxFailedChecksBeforeAlert})");
				return true;
			}

			if (hadPrevious && wasOnline)
			{
				// [Cluster B] 记录首次失败时间，用于掉线确认时间窗
				if (_consecutiveFailures.GetValueOrDefault(accountId, 0) == 0)
					_firstFailureTime[accountId] = DateTime.Now;

				_consecutiveFailures[accountId] = _consecutiveFailures.GetValueOrDefault(accountId, 0) + 1;

				App.LogMessage("KeepAlive", $"账号 {accountId} 可能掉线 ({_consecutiveFailures[accountId]}/{MaxFailedChecksBeforeAlert})");

				// [Cluster B] 群体翻转/网络闪断抑制：窗口内大量账号同时掉线翻转时，抑制本轮回登
				if (_fleetFlipDetector.RegisterOfflineFlip(accountId, DateTime.Now))
				{
					App.LogMessage("KeepAlive.FleetSuppress",
						$"账号 {accountId} 触发群体掉线翻转抑制（窗口 {FleetFlipWindowSeconds}s 内≥{FleetFlipSuppressThreshold} 个账号翻转），本轮回登被抑制，重置所有账号连续失败计数");
					// 重置全部账号连续失败计数，避免群体误报累积
					_consecutiveFailures.Clear();
					_firstFailureTime.Clear();
					_loginStatusCache[accountId] = true;
					return true;
				}

				// [Cluster B] 时间窗 + 群体抑制 语义下的瞬态判定
				int elapsedSec = _firstFailureTime.TryGetValue(accountId, out var firstFail)
					? (int)(DateTime.Now - firstFail).TotalSeconds
					: 0;
				if (LoginStatePolicy.IsTransientLoggedOut(new LoginStatePolicy.LoginStateContext
				{
					HadPrevious = hadPrevious,
					WasOnline = wasOnline,
					DetectedOnline = isOnline,
					ConsecutiveFailures = _consecutiveFailures[accountId],
					MaxFailedChecksBeforeAlert = MaxFailedChecksBeforeAlert,
					WindowSec = LoginStatePolicy.MinConfirmSeconds,
					ElapsedSec = elapsedSec,
					FleetSuppress = false
				}))
					return true;

				_loginStatusCache[accountId] = false;

				// [修复] 触发自动重登，而不是只弹窗
				var dispatcherOperation = _window.Dispatcher.InvokeAsync(async () =>
				{
					_loginStatusChanged?.Invoke(accountId, false);

					if (AutoReloginEnabled)
					{
						App.LogMessage("KeepAlive", $"账号 {accountId} 触发自动重登...");
						var success = await AttemptAutoReloginAsync(accountId);
						if (success)
						{
							App.LogMessage("KeepAlive", $"账号 {accountId} 自动重登成功");
							_loginStatusCache[accountId] = true;
							_loginStatusChanged?.Invoke(accountId, true);
						}
						else
						{
							App.LogMessage("KeepAlive", $"账号 {accountId} 自动重登失败，已静默记录");
							App.LogMessage("KeepAlive.AlertSuppressed",
								$"账号 [{accountId}] 已掉线，自动重登失败；检测时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
						}
					}
					else
					{
						App.LogMessage("KeepAlive.AlertSuppressed",
							$"账号 [{accountId}] 已掉线；自动重登被禁用；检测时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
					}
				});
				await RuntimeSessionSafety.AwaitNestedAsync(dispatcherOperation.Task);
				_consecutiveFailures[accountId] = 0;
				_firstFailureTime.Remove(accountId);
				return false;
			}

			_loginStatusCache[accountId] = false;
			if (!hadPrevious)
				_window.Dispatcher.Invoke(() => _loginStatusChanged?.Invoke(accountId, false));
			_consecutiveFailures[accountId] = 0;
			_firstFailureTime.Remove(accountId);

			return false;
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.CheckLogin", ex);
			return _loginStatusCache.TryGetValue(accountId, out var cached) ? cached : null;
		}
	}

	/// <summary>
	/// 手动触发一次保活（可从UI按钮调用）
	/// </summary>
	public async Task ManualKeepAliveAsync()
	{
		// [修复#9] 与定时 Tick 守护一致，避免与周期保活/登录检查重入
		if (_isKeepingAlive || _isCheckingLogin) return;
		_isKeepingAlive = true;
		_isCheckingLogin = true;
		try
		{
			_window.StatusTextBlock.Text = "正在执行手动保活...";
			await PerformKeepAliveAsync();
			await CheckAllAccountsLoginStatusAsync();
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.Manual", ex);
		}
		finally
		{
			_isKeepingAlive = false;
			_isCheckingLogin = false;
		}
	}

	/// <summary>
	/// 获取指定账号的当前登录状态
	/// </summary>
	public bool? GetLoginStatus(string accountId)
	{
		if (!_window.Dispatcher.CheckAccess())
			return _window.Dispatcher.Invoke(() => GetLoginStatus(accountId));
		return _loginStatusCache.TryGetValue(accountId, out var status) ? status : null;
	}

	/// <summary>
	/// 获取最后一次检测时间
	/// </summary>
	public DateTime? GetLastCheckTime(string accountId)
	{
		if (!_window.Dispatcher.CheckAccess())
			return _window.Dispatcher.Invoke(() => GetLastCheckTime(accountId));
		return _lastCheckTime.TryGetValue(accountId, out var time) ? time : null;
	}

	/// <summary>
	/// [修复] 尝试自动重登指定账号。[Cluster B] 接入重登死循环熔断器。
	/// </summary>
	private async Task<bool> AttemptAutoReloginAsync(string accountId)
	{
		try
		{
			var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
			if (account == null)
			{
				App.LogMessage("KeepAlive.AutoRelogin", $"账号 {accountId} 不存在");
				return false;
			}

			if (account.ClearExpiredAutoLoginBlock(DateTime.Now))
				_window.SaveSettings();

			// 检查是否有密码
			if (!account.HasPassword)
			{
				App.LogMessage("KeepAlive.AutoRelogin", $"账号 {accountId} 没有保存密码，无法自动重登");
				return false;
			}

			// 检查是否被标记为需要人工干预（如2FA/CAPTCHA）
			if (account.IsAutoLoginBlocked
				&& !(account.AutoLoginBlockedReason ?? "").StartsWith("circuit_breaker:", StringComparison.OrdinalIgnoreCase))
			{
				App.LogMessage("KeepAlive.AutoRelogin", $"账号 {accountId} 被标记为需要人工干预，跳过自动重登");
				return false;
			}

			// [Cluster B] 重登死循环熔断：冷却中或已达上限则阻断
			var now = DateTime.Now;
			if (!_circuitBreaker.TryAttempt(accountId, now))
			{
				account.MarkAutoLoginBlocked(
					"circuit_breaker:relogin",
					DateTime.Now,
					TimeSpan.FromMinutes(ReloginCooldownMinutes));
				_window.SaveSettings();
				App.LogMessage("KeepAlive.CircuitBreaker",
					$"账号 {accountId} 自动重登被熔断阻断（已达 {ReloginMaxAttempts} 次上限或冷却未过）；原因={account.AutoLoginBlockedReason}");
				return false;
			}

			// 调用MainWindow的自动登录方法
			App.LogMessage("KeepAlive.AutoRelogin", $"开始为账号 {accountId} 执行自动重登...");
			var success = await _window.RunAutoLoginMaintenanceAsync(account, "keepalive-relogin");

			if (success)
			{
				_circuitBreaker.MarkSuccess(accountId);
				App.LogMessage("KeepAlive.AutoRelogin", $"账号 {accountId} 自动重登成功");
				account.MarkLoginVerified(DateTime.Now);
				account.ClearAutoLoginBlock();
				_window.SaveSettings();
				return true;
			}
			else
			{
				_circuitBreaker.MarkFailure(accountId, now);
				App.LogMessage("KeepAlive.AutoRelogin",
					$"账号 {accountId} 自动重登失败（累计 {_circuitBreaker.GetAttempts(accountId)}/{ReloginMaxAttempts}）");
				if (_circuitBreaker.IsBlocked(accountId, DateTime.Now))
				{
					account.MarkAutoLoginBlocked(
						"circuit_breaker:relogin",
						DateTime.Now,
						TimeSpan.FromMinutes(ReloginCooldownMinutes));
					_window.SaveSettings();
					App.LogMessage("KeepAlive.CircuitBreaker",
						$"账号 {accountId} 自动重登已达上限，熔断阻断直至冷却过期（{ReloginCooldownMinutes} 分钟）");
				}
				return false;
			}
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.AutoRelogin", ex);
			return false;
		}
	}

	/// <summary>
	/// [Cluster B] 启动期重登扫描：遍历未登录且未被熔断阻断的账号，
	/// 复用 MainWindow.BatchLoginImportedAccountsAsync 闭环做启动期重登。
	/// </summary>
	public async Task RunStartupLoginSweepAsync()
	{
		try
		{
			if (!_window.Dispatcher.CheckAccess())
			{
				var dispatcherOperation = _window.Dispatcher.InvokeAsync(RunStartupLoginSweepAsync);
				await RuntimeSessionSafety.AwaitNestedAsync(dispatcherOperation.Task);
				return;
			}

			var allAccounts = _window.GetAccountsList();
			var blockStateChanged = false;
			foreach (var account in allAccounts)
				blockStateChanged |= account.ClearExpiredAutoLoginBlock(DateTime.Now);
			if (blockStateChanged)
				_window.SaveSettings();

			var candidates = allAccounts
				.Where(a => !a.HasFreshLoginEvidence
				            && !a.IsAutoLoginBlocked
				            && a.HasPassword)
				.ToList();

			if (candidates.Count == 0)
			{
				App.LogMessage("KeepAlive.StartupSweep", "启动期会话复核：没有待复核或需重登的账号");
				return;
			}

			App.LogMessage("KeepAlive.StartupSweep",
				$"启动期会话复核：发现 {candidates.Count} 个待复核或需重登账号，调用批量登录闭环");

			var entries = candidates.Select(a =>
			{
				// 由 account.Id 反推导入时的 identifier（StableAccountId 反推），
				// 使 BatchLoginImportedAccountsAsync 内部 StableAccountId 能匹配回同一账号。
				var suffix = a.Id.StartsWith("dola-", StringComparison.OrdinalIgnoreCase)
					? a.Id.Substring("dola-".Length)
					: a.Id.StartsWith("doubao-", StringComparison.OrdinalIgnoreCase)
						? a.Id.Substring("doubao-".Length)
						: a.Id;
				return (type: a.Type, identifier: suffix, password: "", verificationUrl: a.VerificationUrl, recoveryEmail: a.RecoveryEmail);
			}).ToList();

			await _window.BatchLoginImportedAccountsAsync(entries, showSummaryDialog: false);
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.StartupSweep", ex);
		}
	}

	/// <summary>
	/// [Cluster B] 群体翻转检测器：在滑动时间窗内统计掉线翻转的账号数，
	/// 达到阈值即判定为群体事件（网络闪断/批量误报），用于抑制误重登。
	/// </summary>
	private sealed class FleetFlipDetector
	{
		private readonly int _windowSeconds;
		private readonly int _threshold;
		private readonly Dictionary<string, DateTime> _flips = new();
		private readonly object _lock = new();

		public FleetFlipDetector(int windowSeconds, int threshold)
		{
			_windowSeconds = windowSeconds;
			_threshold = threshold;
		}

		/// <summary>
		/// 登记一次账号掉线翻转。返回 true 表示已触发群体翻转抑制。
		/// </summary>
		public bool RegisterOfflineFlip(string accountId, DateTime now)
		{
			lock (_lock)
			{
				var cutoff = now.AddSeconds(-_windowSeconds);
				foreach (var key in _flips.Keys.ToList())
					if (_flips[key] < cutoff) _flips.Remove(key);

				_flips[accountId] = now;
				return _flips.Count >= _threshold;
			}
		}

		public void Reset()
		{
			lock (_lock) _flips.Clear();
		}
	}

	/// <summary>
	/// [Cluster B] 重登死循环熔断器：限制单账号连续重登尝试次数，
	/// 超额后阻断自动重登直至冷却过期，避免 fxwbno×108 / svnlwj×62 之类的空转。
	/// </summary>
	private sealed class ReloginCircuitBreaker
	{
		private readonly int _maxAttempts;
		private readonly TimeSpan _cooldown;
		private readonly Dictionary<string, int> _attempts = new();
		private readonly Dictionary<string, DateTime> _blockedUntil = new();
		private readonly object _lock = new();

		public ReloginCircuitBreaker(int maxAttempts, TimeSpan cooldown)
		{
			_maxAttempts = maxAttempts;
			_cooldown = cooldown;
		}

		/// <summary>是否允许本次重登尝试（冷却中或已达上限则返回 false）。</summary>
		public bool TryAttempt(string accountId, DateTime now)
		{
			lock (_lock)
			{
				if (_blockedUntil.TryGetValue(accountId, out var until))
				{
					if (now < until) return false;
					_blockedUntil.Remove(accountId);
					_attempts.Remove(accountId);
				}
				return _attempts.GetValueOrDefault(accountId, 0) < _maxAttempts;
			}
		}

		public void MarkSuccess(string accountId)
		{
			lock (_lock)
			{
				_attempts.Remove(accountId);
				_blockedUntil.Remove(accountId);
			}
		}

		public void MarkFailure(string accountId, DateTime now)
		{
			lock (_lock)
			{
				var attempts = _attempts.GetValueOrDefault(accountId, 0) + 1;
				_attempts[accountId] = attempts;
				if (attempts >= _maxAttempts)
					_blockedUntil[accountId] = now.Add(_cooldown);
			}
		}

		public bool IsBlocked(string accountId, DateTime now)
		{
			lock (_lock)
				if (_blockedUntil.TryGetValue(accountId, out var until))
				{
					if (now < until) return true;
					_blockedUntil.Remove(accountId);
					_attempts.Remove(accountId);
				}
				return false;
		}

		public int GetAttempts(string accountId)
		{
			lock (_lock) return _attempts.GetValueOrDefault(accountId, 0);
		}
	}
}
