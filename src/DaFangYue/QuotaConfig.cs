using System;

namespace DaFangYue;

/// <summary>
/// 额度台账全局配置（Cluster A 新增）。
/// 集中管理额度扣减口径相关常量，避免散落到 AppConfig 等他人文件。
/// </summary>
public static class QuotaConfig
{
    /// <summary>
    /// 1 次视频生成消耗多少 ledger 单位（UnitCost）。
    /// 平台实测每次生成消耗 2~3 个额度单位，取保守值 2 以防台账剩余被虚高估计。
    /// 影响 RecordConsumption 的本地保守估算；平台真值对账(SynchronizeFromPlatform)会覆盖该估算。
    /// </summary>
    public static int UnitCostPerGeneration = 2;

    /// <summary>
    /// 每账号每日默认总额度单位（当平台未探测到每日额度时的兜底值）。
    /// </summary>
    public static int DefaultDailyQuotaUnits = 6;

    /// <summary>
    /// 是否启用与平台真值对账（覆盖本地估算，根治台账虚高）。
    /// </summary>
    public static bool ReconcileWithPlatform = true;
}
