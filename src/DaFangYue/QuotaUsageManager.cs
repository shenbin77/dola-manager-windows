using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DaFangYue;

/// <summary>
/// 额度使用记录管理器
/// 记录每个账号的额度消耗历史
/// </summary>
public class QuotaUsageManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _dataDirectory;
    private readonly string _recordsFilePath;
    private List<QuotaUsageRecord> _records = new();
    // [修复#3] _records 读写锁，避免并发 RecordUsage/读取导致枚举与重赋值竞争
    private readonly object _recordsLock = new();

    public QuotaUsageManager(string? dataDirectory = null)
    {
        _dataDirectory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DaFangYue",
            "quota");
        _recordsFilePath = Path.Combine(_dataDirectory, "usage_records.json");
        
        Directory.CreateDirectory(_dataDirectory);
        LoadRecords();
    }

    /// <summary>
    /// 记录额度使用
    /// </summary>
    public void RecordUsage(string accountId, string accountName, string platform, 
        string taskId, string description, int amount = 1)
    {
        var record = new QuotaUsageRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            AccountId = accountId,
            AccountName = accountName,
            Platform = platform,
            TaskId = taskId,
            Amount = amount,
            UnitCost = QuotaConfig.UnitCostPerGeneration,
            Description = description,
            EventType = "usage",
            UsedAt = DateTime.Now
        };

        lock (_recordsLock)
        {
            _records.Add(record);

            // 限制记录数量，保留最近1000条
            if (_records.Count > 1000)
            {
                _records = _records.OrderByDescending(r => r.UsedAt).Take(1000).ToList();
            }
        }

        SaveRecords();

        App.LogMessage("QuotaUsage",
            $"记录额度消耗: {accountName} | {platform} | 消耗{amount}点 | 任务{taskId}");
    }

    public void RecordQuotaUnavailable(string accountId, string accountName, string platform,
        string taskId, string reason)
    {
        var record = new QuotaUsageRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            AccountId = accountId,
            AccountName = accountName,
            Platform = platform,
            TaskId = taskId,
            Amount = 0,
            UnitCost = QuotaConfig.UnitCostPerGeneration,
            Description = reason,
            EventType = "quota_unavailable",
            UsedAt = DateTime.Now
        };

        lock (_recordsLock)
        {
            _records.Add(record);
            if (_records.Count > 1000)
            {
                _records = _records.OrderByDescending(r => r.UsedAt).Take(1000).ToList();
            }
        }

        SaveRecords();

        App.LogMessage("QuotaUsage",
            $"记录额度不足: {accountName} | {platform} | 任务{taskId} | {reason}");
    }

    /// <summary>
    /// 获取今日使用统计
    /// </summary>
    public DailyUsageStats GetTodayStats()
    {
        var snapshot = _records.ToList();
        var today = DateTime.Today;
        var todayRecords = snapshot.Where(r => r.UsedAt.Date == today).ToList();
        var usageRecords = todayRecords.Where(r => r.EventType != "quota_unavailable").ToList();

        return new DailyUsageStats
        {
            Date = today,
            TotalUsage = usageRecords.Sum(r => r.Amount),
            TotalTasks = usageRecords.Count,
            QuotaUnavailableEvents = todayRecords.Count(r => r.EventType == "quota_unavailable"),
            ByPlatform = usageRecords
                .GroupBy(r => r.Platform)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Amount)),
            ByAccount = usageRecords
                .GroupBy(r => r.AccountId)
                .ToDictionary(g => g.Key, g => new AccountUsageSummary
                {
                    AccountName = g.First().AccountName,
                    Usage = g.Sum(r => r.Amount),
                    Tasks = g.Count()
                })
        };
    }

    /// <summary>
    /// 获取指定日期范围的使用记录
    /// </summary>
    public List<QuotaUsageRecord> GetRecords(DateTime startDate, DateTime endDate)
    {
        var snapshot = _records.ToList();
        return snapshot
            .Where(r => r.UsedAt.Date >= startDate.Date && r.UsedAt.Date <= endDate.Date)
            .OrderByDescending(r => r.UsedAt)
            .ToList();
    }

    /// <summary>
    /// 获取指定账号的使用记录
    /// </summary>
    public List<QuotaUsageRecord> GetAccountRecords(string accountId, int limit = 100)
    {
        var snapshot = _records.ToList();
        return snapshot
            .Where(r => r.AccountId == accountId)
            .OrderByDescending(r => r.UsedAt)
            .Take(limit)
            .ToList();
    }

    public List<QuotaUsageRecord> GetRecentQuotaUnavailableRecords(int limit = 100)
    {
        var snapshot = _records.ToList();
        return snapshot
            .Where(r => r.EventType == "quota_unavailable")
            .OrderByDescending(r => r.UsedAt)
            .Take(limit)
            .ToList();
    }

    /// <summary>
    /// 获取使用统计摘要
    /// </summary>
    public UsageSummary GetSummary(int days = 7)
    {
        var snapshot = _records.ToList();
        var startDate = DateTime.Today.AddDays(-days + 1);
        var records = snapshot.Where(r => r.UsedAt.Date >= startDate).ToList();
        var usageRecords = records.Where(r => r.EventType != "quota_unavailable").ToList();

        return new UsageSummary
        {
            Days = days,
            TotalUsage = usageRecords.Sum(r => r.Amount),
            TotalTasks = usageRecords.Count,
            QuotaUnavailableEvents = records.Count(r => r.EventType == "quota_unavailable"),
            DailyStats = usageRecords
                .GroupBy(r => r.UsedAt.Date)
                .Select(g => new DailyStat
                {
                    Date = g.Key,
                    Usage = g.Sum(r => r.Amount),
                    Tasks = g.Count()
                })
                .OrderByDescending(d => d.Date)
                .ToList(),
            TopAccounts = usageRecords
                .GroupBy(r => r.AccountId)
                .Select(g => new AccountUsageSummary
                {
                    AccountName = g.First().AccountName,
                    Usage = g.Sum(r => r.Amount),
                    Tasks = g.Count()
                })
                .OrderByDescending(a => a.Usage)
                .Take(5)
                .ToList()
        };
    }

    /// <summary>
    /// 导出使用记录到CSV
    /// </summary>
    public string ExportToCsv(DateTime startDate, DateTime endDate)
    {
        var records = GetRecords(startDate, endDate);
        var lines = new List<string>
        {
            "时间,账号,平台,任务ID,消耗额度,描述"
        };

        foreach (var r in records)
        {
            lines.Add(string.Join(",", new[]
            {
                EscapeCsv(r.UsedAt.ToString("yyyy-MM-dd HH:mm:ss")),
                EscapeCsv(r.AccountName),
                EscapeCsv(r.Platform),
                EscapeCsv(r.TaskId),
                r.Amount.ToString(),
                EscapeCsv(r.Description)
            }));
        }

        return string.Join("\n", lines);
    }

    private static string EscapeCsv(string? value)
    {
        var text = value ?? "";
        if (text.Length > 0 && "=+-@".Contains(text[0]))
            text = "'" + text;
        if (text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r'))
            text = "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }

    private void LoadRecords()
    {
        try
        {
            if (File.Exists(_recordsFilePath))
            {
                var json = File.ReadAllText(_recordsFilePath);
                var loaded = JsonSerializer.Deserialize<List<QuotaUsageRecord>>(json, JsonOptions) ?? new();
                lock (_recordsLock)
                {
                    _records = loaded;
                }
            }
        }
        catch (Exception ex)
        {
            App.LogException("QuotaUsage.Load", ex);
            lock (_recordsLock)
            {
                _records = new();
            }
        }
    }

    private void SaveRecords()
    {
        List<QuotaUsageRecord> snapshot;
        lock (_recordsLock)
        {
            snapshot = _records.ToList();
        }
        try
        {
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(_recordsFilePath, json);
        }
        catch (Exception ex)
        {
            App.LogException("QuotaUsage.Save", ex);
        }
    }
}

/// <summary>
/// 额度使用记录
/// </summary>
public class QuotaUsageRecord
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string AccountName { get; set; } = "";
    public string Platform { get; set; } = "";
    public string TaskId { get; set; } = "";
    public int Amount { get; set; } = 1;
    /// <summary>本次消耗的单位系数(UnitCost)，记录时写入 QuotaConfig.UnitCostPerGeneration，便于复盘折算。</summary>
    public int UnitCost { get; set; } = QuotaConfig.UnitCostPerGeneration;
    public string Description { get; set; } = "";
    public string EventType { get; set; } = "usage";
    public DateTime UsedAt { get; set; }
}

/// <summary>
/// 每日使用统计
/// </summary>
public class DailyUsageStats
{
    public DateTime Date { get; set; }
    public int TotalUsage { get; set; }
    public int TotalTasks { get; set; }
    public int QuotaUnavailableEvents { get; set; }
    public Dictionary<string, int> ByPlatform { get; set; } = new();
    public Dictionary<string, AccountUsageSummary> ByAccount { get; set; } = new();
}

/// <summary>
/// 账号使用摘要
/// </summary>
public class AccountUsageSummary
{
    public string AccountName { get; set; } = "";
    public int Usage { get; set; }
    public int Tasks { get; set; }
}

/// <summary>
/// 使用统计摘要
/// </summary>
public class UsageSummary
{
    public int Days { get; set; }
    public int TotalUsage { get; set; }
    public int TotalTasks { get; set; }
    public int QuotaUnavailableEvents { get; set; }
    public List<DailyStat> DailyStats { get; set; } = new();
    public List<AccountUsageSummary> TopAccounts { get; set; } = new();
}

/// <summary>
/// 每日统计
/// </summary>
public class DailyStat
{
    public DateTime Date { get; set; }
    public int Usage { get; set; }
    public int Tasks { get; set; }
}
