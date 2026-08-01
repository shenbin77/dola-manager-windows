using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace DaFangYue;

/// <summary>
/// 内存管理器
/// 处理WebView2长期运行的内存泄漏问题：
/// 1. 空闲释放：非活跃账号的浏览器挂起/重建
/// 2. 定时GC回收
/// 3. 内存监控与告警
/// </summary>
public class MemoryManager : IDisposable
{
	private readonly MainWindow _window;
	private readonly DispatcherTimer _gcTimer;
	private readonly DispatcherTimer _idleCheckTimer;
	private readonly Dictionary<string, DateTime> _lastActiveTime = new();
	private bool _disposed;
	private bool _isIdleCheckRunning;
	private bool _isForceRecycleRunning;
	
	// 配置
	public TimeSpan IdleThreshold { get; set; } = TimeSpan.FromMinutes(30);    // 空闲阈值：30分钟
	public TimeSpan GcInterval { get; set; } = TimeSpan.FromHours(1);          // GC间隔：1小时
	public TimeSpan RecycleInterval { get; set; } = TimeSpan.FromHours(6);     // 浏览器重建间隔：6小时
	public long MemoryWarningMB { get; set; } = 1500;                          // 内存警告阈值：1.5GB
	public long MemoryCriticalMB { get; set; } = 2500;                         // 内存危险阈值：2.5GB

	[DllImport("kernel32.dll")]
	private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, int dwMinimumWorkingSetSize, int dwMaximumWorkingSetSize);

	public MemoryManager(MainWindow window)
	{
		_window = window;
		
		// 定时GC
		_gcTimer = new DispatcherTimer { Interval = GcInterval };
		_gcTimer.Tick += GcTimer_Tick;

		// 空闲检测 + 挂起非活跃浏览器
		_idleCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
		_idleCheckTimer.Tick += IdleCheckTimer_Tick;
	}

	public void Start()
	{
		App.LogMessage("Memory", $"内存管理启动 | GC间隔={GcInterval} | 空闲阈值={IdleThreshold} | 重建间隔={RecycleInterval}");
		_gcTimer.Start();
		_idleCheckTimer.Start();
	}

	public void Stop()
	{
		_gcTimer.Stop();
		_idleCheckTimer.Stop();
		App.LogMessage("Memory", "内存管理已停止");
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		Stop();
		_gcTimer.Tick -= GcTimer_Tick;
		_idleCheckTimer.Tick -= IdleCheckTimer_Tick;
		GC.SuppressFinalize(this);
	}

	private void GcTimer_Tick(object? sender, EventArgs e) => PerformGarbageCollection();

	private async void IdleCheckTimer_Tick(object? sender, EventArgs e)
	{
		if (_isIdleCheckRunning) return;
		_isIdleCheckRunning = true;
		try
		{
			await CheckAndSuspendIdleBrowsersAsync();
		}
		catch (Exception ex)
		{
			App.LogException("Memory.IdleCheck", ex);
		}
		finally
		{
			_isIdleCheckRunning = false;
		}
	}

	/// <summary>
	/// 记录账号活跃时间（在切换账号时调用）
	/// </summary>
	public void MarkAccountActive(string accountId)
	{
		_lastActiveTime[accountId] = DateTime.Now;
	}

	/// <summary>
	/// 执行垃圾回收
	/// </summary>
	private void PerformGarbageCollection()
	{
		try
		{
			var before = GC.GetTotalMemory(false);
			
			GC.Collect(2, GCCollectionMode.Forced, true);
			GC.WaitForPendingFinalizers();
			GC.Collect(2, GCCollectionMode.Forced, true);
			
			var after = GC.GetTotalMemory(false);
			var freed = (before - after) / (1024 * 1024);
			
			// 尝试释放工作集（将内存页面还给操作系统）
			TryTrimWorkingSet();
			
			var currentMem = GetCurrentProcessMemoryMB();
			App.LogMessage("Memory", $"GC完成 | 释放托管内存: {freed}MB | 当前进程: {currentMem}MB");
			
			_window.Dispatcher.Invoke(() =>
			{
				_window.StatusTextBlock.Text = $"[{DateTime.Now:HH:mm:ss}] 内存清理完成 ({currentMem}MB)";
			});

			// 内存告警检查
			if (currentMem > MemoryCriticalMB)
			{
				App.LogMessage("Memory", $"⚠️ 内存危险! {currentMem}MB > {MemoryCriticalMB}MB");
				_ = ForceRecycleIdleBrowsersAsync();
			}
			else if (currentMem > MemoryWarningMB)
			{
				App.LogMessage("Memory", $"⚠️ 内存警告: {currentMem}MB > {MemoryWarningMB}MB");
			}
		}
		catch (Exception ex)
		{
			App.LogException("Memory.GC", ex);
		}
	}

	/// <summary>
	/// 检查并挂起空闲浏览器
	/// </summary>
	private async Task CheckAndSuspendIdleBrowsersAsync()
	{
		var sessions = _window.GetSessions();
		var currentAccountId = _window.GetCurrentAccountId();
		var accountIds = RuntimeSessionSafety.SnapshotKeys(sessions);

		foreach (var accountId in accountIds)
		{
			if (accountId == currentAccountId) continue;
			var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
			if (account == null) continue;
			if (_window.ShouldPreserveDolaSessions() && !RuntimeSessionSafety.CanAutomaticallySuspend(account)) continue;
			
			var lastActive = _lastActiveTime.GetValueOrDefault(accountId, DateTime.Now);
			var idleTime = DateTime.Now - lastActive;
			
			if (idleTime > IdleThreshold)
			{
				try
				{
					if (_window.TryGetSessionCoreWebView2(accountId, out var cwv))
					{
						// [修复] 挂起前先执行保活，保持Cookie活跃
						App.LogMessage("Memory", $"账号 {accountId} 挂起前执行保活...");
						try
						{
							var keepAliveScript = @"
(function() {
    try {
        var origin = window.location.origin || '';
        if (!/doubao\.com|dola\.com/i.test(origin)) return 'skip';
        fetch(origin + '/', { method: 'GET', credentials: 'include', cache: 'no-store' });
        return 'ok';
    } catch (e) { return 'error:' + e.message; }
})()";
							await cwv.ExecuteScriptAsync(keepAliveScript);
							await Task.Delay(500); // 给fetch一点时间完成
						}
						catch (Exception ex)
						{
							App.LogMessage("Memory", $"账号 {accountId} 挂起前保活失败（继续挂起）: {ex.Message}");
						}

						// 使用 WebView2 的 TrySuspend 挂起浏览器进程
						// 这会释放大部分内存但保留状态
						var result = await cwv.TrySuspendAsync();
						App.LogMessage("Memory", 
							result
								? $"已挂起空闲浏览器: {accountId} (空闲{idleTime.TotalMinutes:F0}分钟)" 
								: $"挂起失败 {accountId}");
					}
				}
				catch (Exception ex)
				{
					App.LogException("Memory.Suspend", ex);
				}
			}
		}
	}

	/// <summary>
	/// 强制重建所有非活跃浏览器（内存紧张时使用）
	/// </summary>
	private async Task ForceRecycleIdleBrowsersAsync()
	{
		if (_isForceRecycleRunning) return;
		_isForceRecycleRunning = true;
		try
		{
			App.LogMessage("Memory", "🔄 强制重建非活跃浏览器...");
			var recycled = await _window.RecycleIdleBrowserSessionsAsync();
			App.LogMessage("Memory", $"重建完成，共回收 {recycled} 个浏览器实例");
		}
		catch (Exception ex)
		{
			App.LogException("Memory.ForceRecycle", ex);
		}
		finally
		{
			_isForceRecycleRunning = false;
		}
	}

	/// <summary>
	/// 获取当前进程内存占用(MB)
	/// </summary>
	public static long GetCurrentProcessMemoryMB()
	{
		using var proc = System.Diagnostics.Process.GetCurrentProcess();
		return proc.WorkingSet64 / (1024 * 1024);
	}

	/// <summary>
	/// 获取所有WebView2实例的预估内存占用
	/// </summary>
	public string GetMemoryReport()
	{
		var sessions = _window.GetSessions();
		var sb = new System.Text.StringBuilder();
		sb.AppendLine($"=== 内存报告 [{DateTime.Now:HH:mm:ss}] ===");
		sb.AppendLine($"进程总内存: {GetCurrentProcessMemoryMB()}MB");
		sb.AppendLine($"浏览器实例数: {sessions.Count}");
		
		foreach (var kv in sessions)
		{
			var lastActive = _lastActiveTime.GetValueOrDefault(kv.Key, DateTime.Now);
			var idleMin = (DateTime.Now - lastActive).TotalMinutes.ToString("F0");
			var isCurrent = kv.Key == _window.GetCurrentAccountId() ? " [当前]" : "";
			sb.AppendLine($"  {kv.Key}: 空闲{idleMin}分钟{isCurrent}");
		}
		
		return sb.ToString();
	}

	/// <summary>
	/// 尝试修剪工作集（将物理内存还给OS）
	/// 注意：这只是建议性的，OS可能忽略
	/// </summary>
    private static void TryTrimWorkingSet()
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(proc.Handle, -1, -1);
        }
        catch (Exception ex)
        {
            // 忽略权限错误等，但记录日志
            App.LogException("MemoryManager.TryTrimWorkingSet", ex);
        }
    }

	/// <summary>供UI调用的公开GC方法</summary>
	public void PerformGarbageCollectionPublic() => PerformGarbageCollection();
}
