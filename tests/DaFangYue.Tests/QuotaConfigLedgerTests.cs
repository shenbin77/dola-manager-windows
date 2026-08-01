using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster A 回归：QuotaConfig 全局常量 + QuotaLedger 新口径（按单位扣减、平台真值对账、全账号闭环、旧 JSON 迁移）。
/// 所有用例仅依赖内存/临时目录，不触碰 %LocalAppData%\DaFangYue\。
/// </summary>
public class QuotaConfigLedgerTests
{
    // ===== QuotaConfig 全局常量 =====
    [Fact]
    public void QuotaConfig_UnitCostPerGeneration_IsTwo()
        => Assert.Equal(2, QuotaConfig.UnitCostPerGeneration);

    [Fact]
    public void QuotaConfig_DefaultDailyQuotaUnits_IsSix()
        => Assert.Equal(6, QuotaConfig.DefaultDailyQuotaUnits);

    [Fact]
    public void QuotaConfig_ReconcileWithPlatform_IsEnabled()
        => Assert.True(QuotaConfig.ReconcileWithPlatform);

    // ===== QuotaLedger.MigrateLegacyEntries（旧 JSON 兼容） =====
    [Fact]
    public void QuotaLedger_MigrateLegacyEntries_ConvertsUsedCountToUnits()
    {
        var dir = MakeTempDir();
        try
        {
            // 旧格式：仅含 UsedCount / RemainingQuota(int)，无 UsedUnits
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            var legacy = $"[{{\"AccountId\":\"legacy1\",\"Date\":\"{today}\",\"DailyQuota\":6,\"UsedCount\":2,\"RemainingQuota\":4}}]";
            File.WriteAllText(Path.Combine(dir, "quota_ledger.json"), legacy);

            var ledger = new QuotaLedger(dir);
            // 迁移后：UsedUnits = UsedCount(2) * UnitCost(2) = 4；RemainingUnits = 6 - 4 = 2
            Assert.Equal(2.0, ledger.GetRemainingUnits("legacy1"));
            Assert.Equal(2, ledger.GetTodayRemaining("legacy1"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ===== RecordConsumption 乘单位成本 =====
    [Fact]
    public void QuotaLedger_RecordConsumption_MultipliesByUnitCost()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.RecordConsumption("acc", 1);
            // 6 - 1*2 = 4
            Assert.Equal(4.0, ledger.GetRemainingUnits("acc"));
            Assert.Equal(4, ledger.GetTodayRemaining("acc"));

            ledger.RecordConsumption("acc", 2); // 再 +4 单位 → 已用 8 > 6
            Assert.Equal(0.0, ledger.GetRemainingUnits("acc"));
            Assert.True(ledger.IsExhaustedToday("acc"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_RecordGeneration_EqualsRecordConsumption()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.RecordGeneration("accG", "task1");
            Assert.Equal(4.0, ledger.GetRemainingUnits("accG"));
            Assert.Equal(1, ledger.GetTodayUsedCount("accG"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_RecordGeneration_IsIdempotentPerAttempt()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.RecordGeneration("accI", "task-003:003:1");
            ledger.RecordGeneration("accI", "task-003:003:1");

            Assert.Equal(4.0, ledger.GetRemainingUnits("accI"));
            Assert.Equal(1, ledger.GetTodayUsedCount("accI"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_RecordGeneration_DifferentAttemptsDebitSeparately()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.RecordGeneration("accJ", "task-003:003:1");
            ledger.RecordGeneration("accJ", "task-003:003:2");

            Assert.Equal(2.0, ledger.GetRemainingUnits("accJ"));
            Assert.Equal(2, ledger.GetTodayUsedCount("accJ"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ===== SynchronizeFromPlatform 真值覆盖 =====
    [Fact]
    public void QuotaLedger_SynchronizeFromPlatform_OverridesRemaining()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.SynchronizeFromPlatform("accX", platformRemaining: 3, platformDaily: 8);
            Assert.Equal(3.0, ledger.GetRemainingUnits("accX"));

            // DailyQuota 已被真值覆盖为 8：再消耗 1 次生成(+2 单位) → 已用 5+2=7 → 剩余 8-7=1
            ledger.RecordConsumption("accX", 1);
            Assert.Equal(1.0, ledger.GetRemainingUnits("accX"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_SynchronizeFromPlatform_NullDailyKeepsDefault()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.SynchronizeFromPlatform("accY", platformRemaining: 5, platformDaily: null);
            // DailyQuota 保持默认 6：已用 6-5=1，剩余 5
            Assert.Equal(5.0, ledger.GetRemainingUnits("accY"));

            ledger.RecordConsumption("accY", 1); // +2 单位 → 已用 3 → 剩余 6-3=3
            Assert.Equal(3.0, ledger.GetRemainingUnits("accY"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_SynchronizeFromPlatform_PositiveRemainingClearsExhaustion()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("accZ", "daily limit");

            Assert.Equal(0, ledger.ResolveEffectiveRemaining("accZ", platformRemaining: -1));
            Assert.Equal("quota_event", ledger.ResolveEffectiveSource("accZ", platformRemaining: -1));

            ledger.SynchronizeFromPlatform("accZ", platformRemaining: 1, platformDaily: 6);

            Assert.Equal(1, ledger.ResolveEffectiveRemaining("accZ", platformRemaining: 1));
            Assert.Equal("platform_reconciled", ledger.ResolveEffectiveSource("accZ", platformRemaining: 1));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_MarkExhausted_DoesNotFabricateSuccessfulConsumption()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("acc-page-only", "ERROR:quota_exhausted:daily limit reached");

            var entry = Assert.Single(ledger.GetTodayAll());
            Assert.Equal(0, entry.UsedCount);
            Assert.Equal(0.0, entry.UsedUnits);
            Assert.Null(entry.LastTaskId);
            Assert.Null(entry.LastConsumedAt);
            Assert.NotNull(entry.QuotaExhaustedAt);
            Assert.NotNull(entry.NextRetryAfter);
            Assert.True(ledger.IsExhaustedToday("acc-page-only"));
            Assert.Equal(0, ledger.ResolveEffectiveRemaining("acc-page-only", platformRemaining: -1));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_MigratesLegacyFabricatedPageOnlyExhaustionToUnconfirmed()
    {
        var dir = MakeTempDir();
        try
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            var exhaustedAt = DateTime.Now.AddMinutes(-30).ToString("O");
            var tomorrow = DateTime.Today.AddDays(1).ToString("O");
            var legacy = $"[{{\"AccountId\":\"acc-legacy-page\",\"Date\":\"{today}\",\"DailyQuota\":6,\"UnitCost\":2,\"UsedCount\":3,\"RemainingQuota\":0,\"UsedUnits\":6,\"RemainingUnits\":0,\"QuotaExhaustedAt\":\"{exhaustedAt}\",\"NextRetryAfter\":\"{tomorrow}\",\"ExhaustedReason\":\"ERROR:quota_exhausted:daily limit reached\"}}]";
            File.WriteAllText(Path.Combine(dir, "quota_ledger.json"), legacy);

            var ledger = new QuotaLedger(dir);
            var entry = Assert.Single(ledger.GetTodayAll());

            Assert.Equal(0, entry.UsedCount);
            Assert.Equal(0.0, entry.UsedUnits);
            Assert.False(ledger.IsExhaustedToday("acc-legacy-page"));
            Assert.Equal(-1, ledger.ResolveEffectiveRemaining("acc-legacy-page", platformRemaining: -1));
            Assert.Equal("unknown", ledger.ResolveEffectiveSource("acc-legacy-page", platformRemaining: -1));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_ClearUnconfirmedExhaustion_ResetsQuotaEventWithoutConsumption()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("acc-stale", "quota event from stale page");

            Assert.True(ledger.CanClearUnconfirmedExhaustion("acc-stale"));
            Assert.True(ledger.ClearUnconfirmedExhaustion("acc-stale", "test reset"));

            var snapshot = ledger.ResolvePresentationSnapshot("acc-stale", platformRemaining: -1);
            Assert.Equal(-1, snapshot.Remaining);
            Assert.Equal("unknown", snapshot.Source);
            Assert.False(ledger.IsExhaustedToday("acc-stale"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_ClearUnconfirmedExhaustion_MinimumAgeProtectsFreshLiveQuotaEvent()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("acc-fresh", "ERROR:quota_exhausted:今天的生成次数已经达到上限");

            Assert.False(ledger.CanClearUnconfirmedExhaustion("acc-fresh", TimeSpan.FromHours(2)));
            Assert.False(ledger.ClearUnconfirmedExhaustion("acc-fresh", "test reset", TimeSpan.FromHours(2)));
            Assert.True(ledger.IsExhaustedToday("acc-fresh"));
            Assert.Equal(0, ledger.ResolveEffectiveRemaining("acc-fresh", platformRemaining: -1));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_ClearUnconfirmedExhaustion_DoesNotResetSuccessfulConsumption()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.RecordConsumption("acc-used", consumed: 3, taskId: "task-1");

            Assert.False(ledger.CanClearUnconfirmedExhaustion("acc-used"));
            Assert.False(ledger.ClearUnconfirmedExhaustion("acc-used", "test reset"));
            Assert.True(ledger.IsExhaustedToday("acc-used"));
            Assert.Equal(0, ledger.ResolveEffectiveRemaining("acc-used", platformRemaining: -1));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_PositiveRemainingQuotaMessage_IsNotTreatedAsExhausted()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("acc-positive", "ERROR:quota_exhausted:今日剩余2个视频生成额度。快速视频生成更多");

            Assert.False(ledger.IsExhaustedToday("acc-positive"));
            Assert.True(ledger.CanClearLikelyFalsePositiveExhaustion("acc-positive"));
            Assert.Equal(6, ledger.ResolveEffectiveRemaining("acc-positive", platformRemaining: -1));

            var snapshot = ledger.ResolvePresentationSnapshot("acc-positive", platformRemaining: -1);
            Assert.Equal(-1, snapshot.Remaining);
            Assert.Equal("unknown", snapshot.Source);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_PositiveRemainingButUnableToGenerate_StillBlocks()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("acc-blocked", "ERROR:quota_exhausted:今日剩余1个视频生成额度，无法生成该视频");

            Assert.True(ledger.IsExhaustedToday("acc-blocked"));
            Assert.False(ledger.CanClearLikelyFalsePositiveExhaustion("acc-blocked"));
            Assert.Equal(0, ledger.ResolveEffectiveRemaining("acc-blocked", platformRemaining: -1));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_PresentationSnapshot_DoesNotShowBaselineAsConfirmedQuota()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);

            var snapshot = ledger.ResolvePresentationSnapshot("acc-new", platformRemaining: -1);

            Assert.Equal(-1, snapshot.Remaining);
            Assert.Equal("unknown", snapshot.Source);
            Assert.Equal("unknown", snapshot.Confidence);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_PresentationSnapshot_LabelsPlatformReconciledAsConfirmed()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.SynchronizeFromPlatform("acc-live", platformRemaining: 2, platformDaily: 6);

            var snapshot = ledger.ResolvePresentationSnapshot("acc-live", platformRemaining: 2);

            Assert.Equal(2, snapshot.Remaining);
            Assert.Equal("platform_reconciled", snapshot.Source);
            Assert.Equal("confirmed", snapshot.Confidence);
            Assert.NotNull(snapshot.CheckedAt);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void QuotaLedger_PresentationSnapshot_OnlyFreshPageObservationIsConfirmed()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);

            var fresh = ledger.ResolvePresentationSnapshot(
                "acc-page",
                platformRemaining: 2,
                platformCheckedAt: DateTime.Now.AddMinutes(-2),
                platformSource: "page");
            var stale = ledger.ResolvePresentationSnapshot(
                "acc-page",
                platformRemaining: 2,
                platformCheckedAt: DateTime.Now.Subtract(QuotaObservationPolicy.FreshEvidenceWindow).AddSeconds(-5),
                platformSource: "page");

            Assert.Equal("platform_reconciled", fresh.Source);
            Assert.Equal("confirmed", fresh.Confidence);
            Assert.Equal("platform_cached", stale.Source);
            Assert.Equal("stale", stale.Confidence);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ===== EnsureEntryForAccount 闭环补齐 =====
    [Fact]
    public void QuotaLedger_EnsureEntryForAccount_CreatesAndBackfills()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            var e1 = ledger.EnsureEntryForAccount("accZ", 6);
            Assert.NotNull(e1);
            Assert.Equal(6, e1.DailyQuota);
            Assert.Equal(6.0, e1.RemainingUnits);
            Assert.Equal(QuotaConfig.UnitCostPerGeneration, e1.UnitCost);

            var e2 = ledger.EnsureEntryForAccount("accZ", 6);
            Assert.Same(e1, e2); // 幂等：返回同一实例
            Assert.Single(ledger.GetTodayAll());
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ===== GetTodayRemaining / GetRemainingUnits 无条目兼容 =====
    [Fact]
    public void QuotaLedger_GetRemaining_NoEntry_ReturnsDefault()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            Assert.Equal(QuotaConfig.DefaultDailyQuotaUnits, ledger.GetTodayRemaining("ghost"));
            Assert.Equal((double)QuotaConfig.DefaultDailyQuotaUnits, ledger.GetRemainingUnits("ghost"));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    // ===== 工具 =====
    private static string MakeTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DaFangYueQA_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch { /* 临时目录清理失败不应影响断言 */ }
    }
}
