using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DaFangYue;

/// <summary>
/// 额度日账本：跟踪每账号每天的额度使用情况
/// DOLA 每账号每天约 6 个单位额度；1 次视频生成消耗 QuotaConfig.UnitCostPerGeneration 个单位。
///
/// Cluster A 变更要点：
/// 1) 扣减口径由「按生成次数(int)线性扣减」改为「按单位(Units, double)扣减，乘平台单位系数」；
/// 2) 新增平台真值对账(SynchronizeFromPlatform)与全账号闭环(EnsureEntryForAccount)，根治台账虚高；
/// 3) 旧 JSON(仅含 UsedCount/RemainingQuota int 字段)反序列化兼容：Load 时迁移到新 Units 字段。
/// </summary>
public class QuotaLedger
{
    public static readonly TimeSpan UnconfirmedQuotaRetryCooldown = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _ledgerFilePath;
    private List<QuotaLedgerEntry> _entries = new();
    private readonly object _lock = new();

    /// <summary>DOLA 每账号每天默认总额度（单位数）。保留以兼容 ApiServer 等既有引用。</summary>
    public const int DefaultDolaDailyQuota = 6;

    public QuotaLedger(string? dataDirectory = null)
    {
        var dir = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DaFangYue",
            "quota");
        Directory.CreateDirectory(dir);
        _ledgerFilePath = Path.Combine(dir, "quota_ledger.json");
        Load();
    }

    /// <summary>
    /// 记录一次额度消耗（悲观估算，供本地写入）。
    /// consumed = 生成次数；内部按 QuotaConfig.UnitCostPerGeneration 折算为单位消耗。
    /// 签名 (string, int) 保持不变以兼容 TaskScheduler 等调用方。
    /// </summary>
    public void RecordConsumption(string accountId, int consumed = 1, string? taskId = null)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);

            if (entry == null)
            {
                entry = new QuotaLedgerEntry
                {
                    AccountId = accountId,
                    Date = today,
                    DailyQuota = QuotaConfig.DefaultDailyQuotaUnits,
                    UnitCost = QuotaConfig.UnitCostPerGeneration,
                    UsedUnits = 0,
                    RemainingUnits = QuotaConfig.DefaultDailyQuotaUnits,
                    UsedCount = 0,
                    RemainingQuota = QuotaConfig.DefaultDailyQuotaUnits
                };
                _entries.Add(entry);
            }

            entry.ProcessedAttemptIds ??= new List<string>();
            if (!string.IsNullOrWhiteSpace(taskId)
                && entry.ProcessedAttemptIds.Contains(taskId, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            // 新口径：按单位消耗，乘平台单位系数
            entry.UnitCost = QuotaConfig.UnitCostPerGeneration;
            entry.UsedCount += consumed;
            entry.UsedUnits += consumed * QuotaConfig.UnitCostPerGeneration;
            entry.RemainingUnits = Math.Max(0, entry.DailyQuota - entry.UsedUnits);
            // 旧字段镜像，保证旧读者兼容
            entry.RemainingQuota = (int)Math.Floor(entry.RemainingUnits);
            entry.LastConsumedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(taskId))
            {
                entry.LastTaskId = taskId;
                entry.ProcessedAttemptIds.Add(taskId);
            }

            if (entry.RemainingUnits <= 0 && entry.QuotaExhaustedAt == null)
            {
                entry.QuotaExhaustedAt = DateTime.Now;
                entry.NextRetryAfter = DateTime.Today.AddDays(1);
            }

            Save();
        }

        App.LogMessage("QuotaLedger",
            $"[{accountId}] 消耗 {consumed} 次生成({(consumed * QuotaConfig.UnitCostPerGeneration)}单位) | 剩余 {GetTodayRemaining(accountId)}");
        }

        /// <summary>
        /// 记录一次视频生成完成（等价于 RecordConsumption(accountId, 1, taskId)）。
        /// 保持 (string, string) 签名以兼容既有调用方与测试。
        /// </summary>
        public void RecordGeneration(string accountId, string taskId)
        {
            RecordConsumption(accountId, consumed: 1, taskId: taskId);
        }

        /// <summary>
        /// 平台真值覆盖：用平台探测到的剩余/每日额度重写本地台账，根治台账与平台真值脱节（虚高）。
    /// platformDaily 为 null 时保持本地 DailyQuota 不变。
    /// </summary>
    public void SynchronizeFromPlatform(string accountId, double platformRemaining, double? platformDaily = null)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);

            if (entry == null)
            {
                entry = new QuotaLedgerEntry
                {
                    AccountId = accountId,
                    Date = today,
                    DailyQuota = QuotaConfig.DefaultDailyQuotaUnits,
                    UnitCost = QuotaConfig.UnitCostPerGeneration,
                    UsedCount = 0,
                    RemainingQuota = 0
                };
                _entries.Add(entry);
            }

            if (platformDaily.HasValue && platformDaily.Value > 0)
                entry.DailyQuota = (int)platformDaily.Value;

            entry.UnitCost = QuotaConfig.UnitCostPerGeneration;
            entry.UsedUnits = Math.Max(0, entry.DailyQuota - platformRemaining);
            entry.RemainingUnits = platformRemaining;
            // 旧字段镜像（生成次数 / 剩余整数）
            entry.UsedCount = (int)Math.Ceiling(entry.UsedUnits / entry.UnitCost);
            entry.RemainingQuota = (int)Math.Floor(platformRemaining);
            entry.LastReconciledAt = DateTime.Now;
            if (platformRemaining > 0)
            {
                entry.QuotaExhaustedAt = null;
                entry.NextRetryAfter = null;
                entry.ExhaustedReason = null;
            }
            else
            {
                entry.QuotaExhaustedAt ??= DateTime.Now;
                entry.NextRetryAfter ??= DateTime.Today.AddDays(1);
            }

            var syncedDaily = entry.DailyQuota;
            Save();

            App.LogMessage("QuotaLedger",
                $"[{accountId}] 平台真值对账: 剩余={platformRemaining} 每日={syncedDaily}");
        }
    }

    /// <summary>
    /// 确保账号今日存在台账条目（含无 entry 的账号），用于全账号闭环追踪。
    /// 若不存在则创建（按 dailyQuotaFallback 或 QuotaConfig 默认值）；若存在则补全缺失的新字段。
    /// 返回该账号今日条目。
    /// </summary>
    public QuotaLedgerEntry EnsureEntryForAccount(string accountId, int dailyQuotaFallback)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return null!;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);

            bool modified = false;
            if (entry == null)
            {
                var daily = dailyQuotaFallback > 0 ? dailyQuotaFallback : QuotaConfig.DefaultDailyQuotaUnits;
                entry = new QuotaLedgerEntry
                {
                    AccountId = accountId,
                    Date = today,
                    DailyQuota = daily,
                    UnitCost = QuotaConfig.UnitCostPerGeneration,
                    UsedUnits = 0,
                    RemainingUnits = daily,
                    UsedCount = 0,
                    RemainingQuota = daily
                };
                _entries.Add(entry);
                modified = true;
            }
            else
            {
                if (entry.UnitCost <= 0)
                {
                    entry.UnitCost = QuotaConfig.UnitCostPerGeneration;
                    modified = true;
                }
                if (entry.RemainingUnits == 0 && entry.UsedUnits == 0 && entry.DailyQuota > 0)
                {
                    entry.RemainingUnits = entry.DailyQuota;
                    entry.RemainingQuota = (int)Math.Floor(entry.RemainingUnits);
                    modified = true;
                }
            }

            if (modified) Save();
            return entry;
        }
    }

    /// <summary>
    /// 标记账号今日额度耗尽
    /// </summary>
    public void MarkExhausted(string accountId, string reason = "")
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);

            if (entry == null)
            {
                entry = new QuotaLedgerEntry
                {
                    AccountId = accountId,
                    Date = today,
                    DailyQuota = QuotaConfig.DefaultDailyQuotaUnits,
                    UnitCost = QuotaConfig.UnitCostPerGeneration,
                    UsedUnits = 0,
                    RemainingUnits = 0,
                    UsedCount = 0,
                    RemainingQuota = 0
                };
                _entries.Add(entry);
            }

            var now = DateTime.Now;
            entry.UnitCost = QuotaConfig.UnitCostPerGeneration;
            entry.RemainingUnits = 0;
            entry.RemainingQuota = 0;
            entry.QuotaExhaustedAt ??= now;
            if (!string.IsNullOrWhiteSpace(reason))
                entry.ExhaustedReason = reason;
            entry.NextRetryAfter = IsUnconfirmedExhaustion(entry)
                ? now.Add(UnconfirmedQuotaRetryCooldown)
                : DateTime.Today.AddDays(1);

            Save();
        }

        App.LogMessage("QuotaLedger", $"[{accountId}] 今日额度已耗尽: {reason}");
    }

    /// <summary>
    /// 清理仅由额度事件写成的本地 0 额度。
    /// 已有成功扣减、本地任务绑定或平台对账证据的条目不会被清理。
    /// </summary>
    public bool ClearUnconfirmedExhaustion(string accountId, string reason = "", TimeSpan? minimumAge = null)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return false;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);
            if (entry == null || !IsUnconfirmedExhaustion(entry, minimumAge)) return false;

            var daily = entry.DailyQuota > 0 ? entry.DailyQuota : QuotaConfig.DefaultDailyQuotaUnits;
            entry.DailyQuota = daily;
            entry.UnitCost = QuotaConfig.UnitCostPerGeneration;
            entry.UsedCount = 0;
            entry.UsedUnits = 0;
            entry.RemainingUnits = daily;
            entry.RemainingQuota = (int)Math.Floor(entry.RemainingUnits);
            entry.QuotaExhaustedAt = null;
            entry.NextRetryAfter = null;
            entry.ExhaustedReason = string.IsNullOrWhiteSpace(reason) ? "cleared_unconfirmed_quota_zero" : reason;
            entry.LastReconciledAt = null;
            entry.LastConsumedAt = null;
            entry.LastTaskId = null;
            entry.ProcessedAttemptIds ??= new List<string>();

            Save();
        }

        App.LogMessage("QuotaLedger", $"[{accountId}] 已清理未确认的本地0额度: {reason}");
        return true;
    }

    public bool CanClearUnconfirmedExhaustion(string accountId, TimeSpan? minimumAge = null)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return false;
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);
            return entry != null && IsUnconfirmedExhaustion(entry, minimumAge);
        }
    }

    public bool CanClearLikelyFalsePositiveExhaustion(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return false;
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);
            return entry != null
                && IsUnconfirmedExhaustion(entry)
                && LooksLikePositiveQuotaBalanceMessage(entry.ExhaustedReason);
        }
    }

    /// <summary>
    /// 获取账号今日剩余额度（整数向下取整，兼容旧调用方）
    /// </summary>
    public int GetTodayRemaining(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return QuotaConfig.DefaultDailyQuotaUnits;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);

            if (entry == null) return QuotaConfig.DefaultDailyQuotaUnits;
            return (int)Math.Floor(entry.RemainingUnits);
        }
    }

    /// <summary>
    /// 获取账号今日剩余额度（单位，double，含小数精度）
    /// </summary>
    public double GetRemainingUnits(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return QuotaConfig.DefaultDailyQuotaUnits;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);
            return entry?.RemainingUnits ?? QuotaConfig.DefaultDailyQuotaUnits;
        }
    }

    /// <summary>
    /// 获取账号今日已用生成次数（兼容旧调用方）
    /// </summary>
    public int GetTodayUsedCount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return 0;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);
            return entry?.UsedCount ?? 0;
        }
    }

    /// <summary>
    /// 账号今日额度是否已耗尽
    /// </summary>
    public bool IsExhaustedToday(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return false;
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e =>
                e.AccountId == accountId && e.Date == today);
            if (entry == null) return false;
            if (LooksLikePositiveQuotaBalanceMessage(entry.ExhaustedReason)) return false;
            if (IsUnconfirmedExhaustion(entry) && IsRetryReady(entry, DateTime.Now)) return false;
            return entry.RemainingUnits <= 0 || entry.RemainingQuota == 0;
        }
    }

    /// <summary>
    /// 解析调度/API 应使用的今日有效剩余额度。
    /// 平台真值优先；其次使用今天的成功扣减/额度事件；两者都没有时使用每日基线估算。
    /// 原始平台字段仍保留 -1，调用方可通过 ResolveEffectiveSource 区分估算与平台真值。
    /// </summary>
    public int ResolveEffectiveRemaining(string accountId, int platformRemaining)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var now = DateTime.Now;
        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e => e.AccountId == accountId && e.Date == today);
            if (entry != null && IsUnconfirmedExhaustion(entry) && IsRetryReady(entry, now))
                return platformRemaining > 0 ? platformRemaining : -1;

            if (entry != null && HasQuotaEvidence(entry))
            {
                if (LooksLikePositiveQuotaBalanceMessage(entry.ExhaustedReason))
                    return platformRemaining > 0 ? platformRemaining : QuotaConfig.DefaultDailyQuotaUnits;
                var ledgerRemaining = (int)Math.Floor(entry.RemainingUnits);
                if (entry.QuotaExhaustedAt != null || ledgerRemaining <= 0) return 0;
                return platformRemaining > 0
                    ? Math.Min(platformRemaining, ledgerRemaining)
                    : ledgerRemaining;
            }

            if (platformRemaining > 0) return platformRemaining;

            var dailyBaseline = entry?.DailyQuota > 0
                ? entry.DailyQuota
                : QuotaConfig.DefaultDailyQuotaUnits;
            return dailyBaseline;
        }
    }

    public string ResolveEffectiveSource(string accountId, int platformRemaining)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var now = DateTime.Now;
        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e => e.AccountId == accountId && e.Date == today);
            if (entry != null && IsUnconfirmedExhaustion(entry) && IsRetryReady(entry, now))
                return platformRemaining > 0 ? "platform_cached" : "unknown";

            if (entry != null && HasQuotaEvidence(entry))
            {
                if (LooksLikePositiveQuotaBalanceMessage(entry.ExhaustedReason))
                    return platformRemaining > 0 ? "platform_cached" : "daily_baseline_estimate";
                if (entry.QuotaExhaustedAt != null || entry.RemainingUnits <= 0) return "quota_event";
                if (entry.LastReconciledAt != null && platformRemaining > 0) return "platform_reconciled";
                if (entry.LastConsumedAt != null || !string.IsNullOrWhiteSpace(entry.LastTaskId)) return "local_success_ledger";
                if (entry.LastReconciledAt != null && entry.RemainingUnits < entry.DailyQuota) return "platform_reconciled_cached";
            }
            return platformRemaining > 0 ? "platform_cached" : "daily_baseline_estimate";
        }
    }

    public QuotaPresentationSnapshot ResolvePresentationSnapshot(string accountId, int platformRemaining, DateTime? platformCheckedAt = null, string platformSource = "unknown")
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var now = DateTime.Now;
        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e => e.AccountId == accountId && e.Date == today);
            if (entry != null && LooksLikePositiveQuotaBalanceMessage(entry.ExhaustedReason))
            {
                if (platformRemaining > 0)
                    return new QuotaPresentationSnapshot(platformRemaining, "platform_cached", "stale", platformCheckedAt, null);
                return new QuotaPresentationSnapshot(-1, "unknown", "unknown", null, null);
            }
            if (entry != null && IsUnconfirmedExhaustion(entry) && IsRetryReady(entry, now))
                return platformRemaining > 0
                    ? new QuotaPresentationSnapshot(platformRemaining, "platform_cached", "stale", platformCheckedAt, null)
                    : new QuotaPresentationSnapshot(-1, "unknown", "unknown", null, null);

            if (entry?.QuotaExhaustedAt != null)
                return new QuotaPresentationSnapshot(
                    0,
                    IsUnconfirmedExhaustion(entry) ? "quota_event_unconfirmed" : "quota_event",
                    IsUnconfirmedExhaustion(entry) ? "unconfirmed" : "confirmed",
                    entry.QuotaExhaustedAt,
                    entry.NextRetryAfter);

            if (entry != null && entry.LastReconciledAt != null)
            {
                var ledgerRemaining = Math.Max(0, (int)Math.Floor(entry.RemainingUnits));
                var fresh = QuotaObservationPolicy.IsFreshPlatformEvidence(entry.LastReconciledAt, now);
                if (platformRemaining > 0)
                    return new QuotaPresentationSnapshot(
                        Math.Min(platformRemaining, ledgerRemaining),
                        fresh ? "platform_reconciled" : "platform_reconciled_cached",
                        fresh ? "confirmed" : "stale",
                        entry.LastReconciledAt,
                        entry.NextRetryAfter);

                if (ledgerRemaining > 0 && entry.RemainingUnits < entry.DailyQuota)
                    return new QuotaPresentationSnapshot(ledgerRemaining, "platform_reconciled_cached", "stale", entry.LastReconciledAt, entry.NextRetryAfter);
            }

            if (platformRemaining > 0)
            {
                var fresh = QuotaObservationPolicy.IsFreshPlatformEvidence(platformCheckedAt, now)
                    && platformSource is "api" or "page" or "platform_reconciled";
                return new QuotaPresentationSnapshot(
                    platformRemaining,
                    fresh ? "platform_reconciled" : "platform_cached",
                    fresh ? "confirmed" : platformCheckedAt.HasValue ? "stale" : "unknown",
                    platformCheckedAt,
                    null);
            }

            if (entry != null && (entry.LastConsumedAt != null || !string.IsNullOrWhiteSpace(entry.LastTaskId)))
            {
                var ledgerRemaining = Math.Max(0, (int)Math.Floor(entry.RemainingUnits));
                return new QuotaPresentationSnapshot(
                    ledgerRemaining,
                    ledgerRemaining <= 0 ? "quota_event" : "local_success_ledger",
                    ledgerRemaining <= 0 ? "confirmed" : "local",
                    entry.LastConsumedAt,
                    entry.NextRetryAfter);
            }

            return new QuotaPresentationSnapshot(-1, "unknown", "unknown", null, null);
        }
    }

    public void MigrateAccountId(string oldAccountId, string newAccountId)
    {
        if (string.IsNullOrWhiteSpace(oldAccountId)
            || string.IsNullOrWhiteSpace(newAccountId)
            || string.Equals(oldAccountId, newAccountId, StringComparison.OrdinalIgnoreCase)) return;

        lock (_lock)
        {
            var changed = false;
            foreach (var source in _entries.Where(e => string.Equals(e.AccountId, oldAccountId, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var target = _entries.FirstOrDefault(e =>
                    string.Equals(e.AccountId, newAccountId, StringComparison.OrdinalIgnoreCase) && e.Date == source.Date);
                if (target == null)
                {
                    source.AccountId = newAccountId;
                }
                else
                {
                    target.UsedCount = Math.Max(target.UsedCount, source.UsedCount);
                    target.UsedUnits = Math.Max(target.UsedUnits, source.UsedUnits);
                    target.RemainingQuota = Math.Min(target.RemainingQuota, source.RemainingQuota);
                    target.RemainingUnits = Math.Min(target.RemainingUnits, source.RemainingUnits);
                    target.QuotaExhaustedAt ??= source.QuotaExhaustedAt;
                    target.NextRetryAfter ??= source.NextRetryAfter;
                    target.ExhaustedReason ??= source.ExhaustedReason;
                    target.LastTaskId ??= source.LastTaskId;
                    target.ProcessedAttemptIds = (target.ProcessedAttemptIds ?? new List<string>())
                        .Concat(source.ProcessedAttemptIds ?? new List<string>())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    target.LastConsumedAt ??= source.LastConsumedAt;
                    target.LastReconciledAt ??= source.LastReconciledAt;
                    _entries.Remove(source);
                }
                changed = true;
            }
            if (changed) Save();
        }
    }

    private static bool IsUnconfirmedExhaustion(QuotaLedgerEntry entry, TimeSpan? minimumAge = null)
    {
        if (entry.QuotaExhaustedAt == null
            || entry.LastConsumedAt != null
            || entry.LastReconciledAt != null
            || !string.IsNullOrWhiteSpace(entry.LastTaskId)
            || (entry.ProcessedAttemptIds?.Count ?? 0) > 0)
            return false;

        if (minimumAge is { } age && age > TimeSpan.Zero)
        {
            var exhaustedAt = entry.QuotaExhaustedAt.Value;
            if (exhaustedAt.Kind == DateTimeKind.Unspecified)
                exhaustedAt = DateTime.SpecifyKind(exhaustedAt, DateTimeKind.Local);
            if (DateTime.Now - exhaustedAt < age)
                return false;
        }

        return true;
    }

    private static bool IsRetryReady(QuotaLedgerEntry entry, DateTime now)
    {
        if (entry.NextRetryAfter == null) return false;
        var retryAfter = entry.NextRetryAfter.Value;
        if (retryAfter.Kind == DateTimeKind.Unspecified)
            retryAfter = DateTime.SpecifyKind(retryAfter, DateTimeKind.Local);
        return retryAfter <= now;
    }

    private static bool HasQuotaEvidence(QuotaLedgerEntry entry) =>
        entry.QuotaExhaustedAt != null
        || entry.LastConsumedAt != null
        || entry.LastReconciledAt != null
        || !string.IsNullOrWhiteSpace(entry.LastTaskId)
        || entry.UsedUnits > 0;

    private static bool LooksLikePositiveQuotaBalanceMessage(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return false;
        var compact = Regex.Replace(reason, @"\s+", "");
        var match = Regex.Match(compact, @"今日剩余(?<remaining>[1-9]\d*)个视频生成额度");
        if (!match.Success) return false;
        return !Regex.IsMatch(compact, @"额度不足|无法生成该视频|今日剩余\d+个视频生成额度[^,，。]*无法生成|已用完|达到上限|明天再来|quota\s*(exhausted|limit|unavailable)|insufficient\s*quota|limit\s*reached", RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// 获取所有账号今日的额度状态
    /// </summary>
    public List<QuotaLedgerEntry> GetTodayAll()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        lock (_lock)
        {
            return _entries.Where(e => e.Date == today).ToList();
        }
    }

    /// <summary>
    /// 获取指定账号的额度历史
    /// </summary>
    public List<QuotaLedgerEntry> GetAccountHistory(string accountId, int days = 7)
    {
        var startDate = DateTime.Today.AddDays(-days + 1).ToString("yyyy-MM-dd");
        lock (_lock)
        {
            return _entries
                .Where(e => e.AccountId == accountId && string.Compare(e.Date, startDate) >= 0)
                .OrderByDescending(e => e.Date)
                .ToList();
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_ledgerFilePath))
            {
                var json = File.ReadAllText(_ledgerFilePath);
                _entries = JsonSerializer.Deserialize<List<QuotaLedgerEntry>>(json, JsonOptions) ?? new();
                if (MigrateLegacyEntries())
                    Save();
            }
        }
        catch (Exception ex)
        {
            App.LogException("QuotaLedger.Load", ex);
            _entries = new();
        }
    }

    /// <summary>
    /// 旧版 JSON 兼容：旧条目仅含 UsedCount/RemainingQuota(int)，无 UsedUnits 等字段。
    /// 将其按单位系数迁移到新 Units 模型，避免按旧「生成次数」线性口径导致剩余虚高。
    /// </summary>
    private bool MigrateLegacyEntries()
    {
        var changed = false;
        foreach (var e in _entries)
        {
            e.ProcessedAttemptIds ??= new List<string>();
            if (e.UnitCost <= 0)
            {
                e.UnitCost = QuotaConfig.UnitCostPerGeneration;
                changed = true;
            }

            // 旧格式：有 UsedCount 但无 UsedUnits → 迁移（1 次生成 = UnitCost 单位）
            if (e.UsedUnits == 0 && e.UsedCount > 0)
            {
                e.UsedUnits = e.UsedCount * e.UnitCost;
                e.RemainingUnits = Math.Max(0, e.DailyQuota - e.UsedUnits);
                e.RemainingQuota = (int)Math.Floor(e.RemainingUnits);
                changed = true;
            }

            // 全新/未消耗条目：剩余单位对齐每日额度
            if (IsUnconfirmedExhaustion(e) && e.UsedUnits >= e.DailyQuota && e.DailyQuota > 0)
            {
                e.UsedCount = 0;
                e.UsedUnits = 0;
                e.RemainingUnits = 0;
                e.RemainingQuota = 0;
                var exhaustedAt = e.QuotaExhaustedAt.GetValueOrDefault(DateTime.Now);
                e.NextRetryAfter = exhaustedAt.Add(UnconfirmedQuotaRetryCooldown);
                e.ExhaustedReason = string.IsNullOrWhiteSpace(e.ExhaustedReason)
                    ? "unconfirmed_quota_event_migrated"
                    : e.ExhaustedReason + " | unconfirmed_quota_event_migrated";
                changed = true;
            }

            if (e.RemainingUnits == 0 && e.UsedUnits == 0 && e.DailyQuota > 0 && e.QuotaExhaustedAt == null)
            {
                e.RemainingUnits = e.DailyQuota;
                e.RemainingQuota = (int)Math.Floor(e.RemainingUnits);
                changed = true;
            }
        }
        return changed;
    }

    private void Save()
    {
        try
        {
            // 清理超过 30 天的旧记录
            var cutoff = DateTime.Today.AddDays(-30).ToString("yyyy-MM-dd");
            _entries.RemoveAll(e => string.Compare(e.Date, cutoff) < 0);

            var json = JsonSerializer.Serialize(_entries, JsonOptions);

            // 原子写：先写入同目录临时文件，确保落盘后再原子替换目标文件，
            // 避免进程崩溃/并发写入导致半截文件或损坏。
            var tmpPath = _ledgerFilePath + ".tmp";
            try
            {
                // WriteThrough 绕过 OS 文件缓存，确保字节真正落盘后再做 Move
                using var fs = new FileStream(
                    tmpPath, FileMode.Create, FileAccess.Write, FileShare.None,
                    bufferSize: 4096, FileOptions.WriteThrough);
                using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(json);
                writer.Flush();
                fs.Flush();
            }
            catch (Exception)
            {
                // 写入失败：清理临时文件，保留旧文件不被破坏
                SafeDelete(tmpPath);
                throw;
            }

            // 同一目录内的 Move 在同一卷上是原子操作，瞬间替换旧文件
            File.Move(tmpPath, _ledgerFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            App.LogException("QuotaLedger.Save", ex);
        }
    }

    /// <summary>
    /// 安全删除临时文件；删除失败不影响主流程与原始异常。
    /// </summary>
    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理临时文件失败不应掩盖原始异常
        }
    }
}

/// <summary>
/// 额度账本条目
/// </summary>
public class QuotaLedgerEntry
{
    public string AccountId { get; set; } = "";
    public string Date { get; set; } = ""; // yyyy-MM-dd

    /// <summary>每日总额度（单位数）</summary>
    public int DailyQuota { get; set; } = QuotaConfig.DefaultDailyQuotaUnits;

    // —— 旧字段：保留以兼容旧版 JSON 反序列化；新写入以 Units 字段为准 ——
    public int UsedCount { get; set; }
    public int RemainingQuota { get; set; } = QuotaConfig.DefaultDailyQuotaUnits;

    // —— 新字段：以「单位(Units)」计，考虑平台单位系数(UnitCost) ——
    public double UsedUnits { get; set; }
    public double RemainingUnits { get; set; } = QuotaConfig.DefaultDailyQuotaUnits;
    public int UnitCost { get; set; } = QuotaConfig.UnitCostPerGeneration;
    public DateTime? LastReconciledAt { get; set; }

    public DateTime? QuotaExhaustedAt { get; set; }
    public DateTime? NextRetryAfter { get; set; }
    public string? ExhaustedReason { get; set; }
    public string? LastTaskId { get; set; }
    public DateTime? LastConsumedAt { get; set; }
    public List<string> ProcessedAttemptIds { get; set; } = new();
}

public sealed record QuotaPresentationSnapshot(
    int Remaining,
    string Source,
    string Confidence,
    DateTime? CheckedAt,
    DateTime? NextRetryAfter);
