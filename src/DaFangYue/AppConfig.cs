using System;

namespace DaFangYue;

/// <summary>
/// 应用程序全局配置常量
/// 所有硬编码值集中管理
/// </summary>
public static class AppConfig
{
    // ========== URL配置 ==========
    public const string DoubaoHomeUrl = "https://www.doubao.com";
    public const string DolaHomeUrl = "https://www.dola.com";
    public const string DoubaoApiBase = "https://www.doubao.com";
    public const string DolaApiBase = "https://www.dola.com";
    
    // ========== 保活配置 ==========
    public static readonly TimeSpan DefaultKeepAliveInterval = TimeSpan.FromHours(3);
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromMinutes(15);
    public const int DefaultMaxFailedChecks = 2;
    
    // ========== 内存管理配置 ==========
    public static readonly TimeSpan DefaultIdleThreshold = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan DefaultGcInterval = TimeSpan.FromHours(1);
    public static readonly TimeSpan DefaultRecycleInterval = TimeSpan.FromHours(6);
    public const long MemoryWarningMB = 1500;
    public const long MemoryCriticalMB = 2500;
    
    // ========== 额度检测配置 ==========
    public static readonly TimeSpan DefaultQuotaCheckInterval = TimeSpan.FromMinutes(30);
    public const int QuotaCheckTimeoutSeconds = 15;
    
    // ========== 任务调度配置 ==========
    public const int DefaultMaxRetries = 3;
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);
    public const int DefaultMaxConcurrentTasks = 1;
    public const string DefaultDolaCdpApiBaseUrl = "http://127.0.0.1:18762";
    public const int DolaCdpApiPollSeconds = 5;
    public const int DolaCdpApiMaxWaitSeconds = 1200;
    
    // ========== 请求频率限制 ==========
    public const int MaxRequestsPerMinute = 30;      // 每分钟最大请求数
    public const int MaxRequestsPerHour = 500;       // 每小时最大请求数
    public static readonly TimeSpan RequestDelay = TimeSpan.FromMilliseconds(100); // 请求间隔
    
    // ========== UI配置 ==========
    public const int MaxAccountNameLength = 50;
    public const int MaxAccountsLimit = 100;         // 最大账号数量限制
    
    // ========== 文件路径 ==========
    public const string SettingsFileName = "settings.json";
    public const string LogFileName = "app.log";
    public const string ImportCacheFileName = "import_cache.json";
    public const string AccountsDataFolderName = "WebView2\\Accounts";
}
