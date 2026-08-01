using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DaFangYue;

/// <summary>
/// 请求频率限制器
/// 防止触发服务端风控
/// </summary>
public sealed class RateLimiter
{
    private readonly Queue<DateTime> _requestTimes = new();
    private readonly object _lock = new();
    
    // 配置
    public int MaxRequestsPerMinute { get; set; } = AppConfig.MaxRequestsPerMinute;
    public int MaxRequestsPerHour { get; set; } = AppConfig.MaxRequestsPerHour;
    public TimeSpan MinRequestInterval { get; set; } = AppConfig.RequestDelay;
    
    private DateTime _lastRequestTime = DateTime.MinValue;

    /// <summary>
    /// 等待并获取请求许可
    /// </summary>
    public async Task WaitForPermissionAsync()
    {
        while (true)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                
                // 清理过期的记录（1小时前）
                while (_requestTimes.Count > 0 && _requestTimes.Peek() < now.AddHours(-1))
                {
                    _requestTimes.Dequeue();
                }
                
                // 检查最小间隔
                var timeSinceLastRequest = now - _lastRequestTime;
                if (timeSinceLastRequest < MinRequestInterval)
                {
                    // 需要等待
                }
                // 检查每分钟限制
                else if (_requestTimes.Count(t => t > now.AddMinutes(-1)) >= MaxRequestsPerMinute)
                {
                    // 需要等待
                }
                // 检查每小时限制
                else if (_requestTimes.Count >= MaxRequestsPerHour)
                {
                    // 需要等待
                }
                else
                {
                    // 获得许可
                    _requestTimes.Enqueue(now);
                    _lastRequestTime = now;
                    return;
                }
            }
            
            // 等待后重试
            await Task.Delay(100);
        }
    }

    /// <summary>
    /// 获取当前统计信息
    /// </summary>
    public RateLimitStats GetStats()
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            return new RateLimitStats
            {
                RequestsLastMinute = _requestTimes.Count(t => t > now.AddMinutes(-1)),
                RequestsLastHour = _requestTimes.Count,
                MaxRequestsPerMinute = MaxRequestsPerMinute,
                MaxRequestsPerHour = MaxRequestsPerHour,
                IsThrottled = _requestTimes.Count(t => t > now.AddMinutes(-1)) >= MaxRequestsPerMinute
            };
        }
    }
}

public sealed class RateLimitStats
{
    public int RequestsLastMinute { get; set; }
    public int RequestsLastHour { get; set; }
    public int MaxRequestsPerMinute { get; set; }
    public int MaxRequestsPerHour { get; set; }
    public bool IsThrottled { get; set; }
    
    public override string ToString() => 
        $"请求频率: {RequestsLastMinute}/{MaxRequestsPerMinute}/分钟, {RequestsLastHour}/{MaxRequestsPerHour}/小时";
}
