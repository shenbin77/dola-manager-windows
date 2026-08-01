using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DaFangYue;

/// <summary>
/// 脏数据 / 卡死账号安全扫描器。
///
/// 设计铁律：
///   本类只读访问 MainWindow 的账号列表，并仅在内存中设置 AccountInfo.Health /
///   MarkedForReview 标记；绝不写入 settings.json、quota_ledger.json 或任何运行时
///   数据文件。真实数据修正一律由离线脚本 migrate_dirtydata.ps1（停止应用后运行）完成。
///
/// B 集群在 MainWindow 中插入调用：AccountHealthScanner.ScanAndFlag(this);
/// </summary>
public static class AccountHealthScanner
{
	/// <summary>长期离线阈值（天）：LoginState=LoggedOut 且超过该时长无成功任务/无检测则判定离线。</summary>
	private const int OfflineThresholdDays = 30;

	private static readonly object ScanLock = new();
	private static List<AccountInfo>? _lastScanAccounts;

	/// <summary>
	/// 只读扫描 mw 的账号列表，对脏数据/卡死账号做内存标记。
	/// 返回本次被标记（非 Healthy）的账号列表。绝不触发任何磁盘写入。
	/// </summary>
	public static List<AccountInfo> ScanAndFlag(MainWindow mw)
	{
		var accounts = mw.GetAccountsList();
		var flagged = new List<AccountInfo>();

		// 归一化身份 → 首次出现的账号，用于重复检测（同时覆盖 Id 与 Name 两种来源）
		var seenNorm = new Dictionary<string, AccountInfo>(StringComparer.OrdinalIgnoreCase);

		foreach (var acct in accounts)
		{
			var health = Evaluate(acct, seenNorm);
			acct.Health = health;
			if (health != AccountHealth.Healthy)
			{
				acct.MarkedForReview = true;
				flagged.Add(acct);
			}
			else
			{
				acct.MarkedForReview = false;
			}
		}

		lock (ScanLock)
		{
			_lastScanAccounts = accounts;
		}
		return flagged;
	}

	/// <summary>
	/// 汇总最近一次扫描的标记结果，供日志/UI 显示。
	/// 若尚未执行扫描，返回提示信息。
	/// </summary>
	public static string GenerateReport()
	{
		List<AccountInfo>? accounts;
		lock (ScanLock)
		{
			accounts = _lastScanAccounts;
		}
		if (accounts == null)
		{
			return "尚未执行账号健康检查（请先调用 AccountHealthScanner.ScanAndFlag(mainWindow)）。";
		}

		var counts = accounts.GroupBy(a => a.Health)
			.ToDictionary(g => g.Key, g => g.ToList());
		int total = accounts.Count;
		int flagged = accounts.Count(a => a.Health != AccountHealth.Healthy);

		var sb = new StringBuilder();
		sb.AppendLine("════════════════════════════════════════");
		sb.AppendLine("        账号健康检查报告 (AccountHealthScanner)");
		sb.AppendLine("════════════════════════════════════════");
		sb.AppendLine($"扫描时间 : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		sb.AppendLine($"账号总数 : {total}");
		sb.AppendLine($"需复核   : {flagged}");
		sb.AppendLine("────────────────────────────────────────");

		AppendGroup(sb, counts, AccountHealth.Duplicate, "重复账号 (Duplicate)");
		AppendGroup(sb, counts, AccountHealth.PathInjection, "路径注入 (PathInjection)");
		AppendGroup(sb, counts, AccountHealth.Stuck2FA, "卡死两步验证 (Stuck2FA)");
		AppendGroup(sb, counts, AccountHealth.OfflineLong, "长期离线 (OfflineLong)");
		AppendGroup(sb, counts, AccountHealth.Healthy, "健康 (Healthy)");

		sb.AppendLine("════════════════════════════════════════");
		sb.AppendLine("提示：以上仅为内存标记，未改写任何数据文件。");
		sb.AppendLine("如需修正，请停止应用后运行 migrate_dirtydata.ps1。");
		return sb.ToString();
	}

	private static void AppendGroup(StringBuilder sb, Dictionary<AccountHealth, List<AccountInfo>> counts, AccountHealth health, string title)
	{
		if (!counts.TryGetValue(health, out var list)) list = new List<AccountInfo>();
		sb.AppendLine($"[{title}] 共 {list.Count} 个");
		foreach (var a in list.Take(20))
		{
			sb.AppendLine($"  • {a.Name}  (Id={a.Id}, Type={a.Type})");
		}
		if (list.Count > 20) sb.AppendLine($"  … 另 {list.Count - 20} 个");
	}

	/// <summary>
	/// 评估单个账号的健康状态（重复 / 路径注入 / 2FA / 离线 / 健康）。
	/// </summary>
	private static AccountHealth Evaluate(AccountInfo acct, Dictionary<string, AccountInfo> seenNorm)
	{
		// 1. 重复：按归一化身份判重（Id 与 Name 任一命中即视为重复，保留首次）
		var normId = AccountIdentityHelper.NormalizedIdentity(acct.Type, acct.Id);
		var normName = AccountIdentityHelper.NormalizedIdentity(acct.Type, acct.Name);
		foreach (var norm in new[] { normId, normName })
		{
			if (string.IsNullOrEmpty(norm)) continue;
			if (seenNorm.TryGetValue(norm, out var first) && !ReferenceEquals(first, acct))
			{
				return AccountHealth.Duplicate;
			}
			if (!seenNorm.ContainsKey(norm)) seenNorm[norm] = acct;
		}

		// 2. 路径注入：ID 或 Name 含 3x.png / u002f / 路径分隔符等注入特征
		if (AccountIdentityHelper.HasPathInjectionTrait(acct.Id)
			|| AccountIdentityHelper.HasPathInjectionTrait(acct.Name))
		{
			return AccountHealth.PathInjection;
		}

		// 3. 卡 2FA / 人工验证挑战（自动登录熔断已置位）
		if (AccountIdentityHelper.IsStuckTwoFactor(acct))
		{
			return AccountHealth.Stuck2FA;
		}

		// 4. 长期离线（0 次成功恢复）
		if (IsOfflineLong(acct))
		{
			return AccountHealth.OfflineLong;
		}

		return AccountHealth.Healthy;
	}

	/// <summary>
	/// 是否长期离线：LoginState=LoggedOut 且（上次成功任务过期 或 长期未检测且从未成功）。
	/// </summary>
	private static bool IsOfflineLong(AccountInfo acct)
	{
		if (acct.LoginState != AccountLoginState.LoggedOut) return false;

		if (acct.LastSuccessfulTaskAt.HasValue)
		{
			return (DateTime.Now - acct.LastSuccessfulTaskAt.Value) > TimeSpan.FromDays(OfflineThresholdDays);
		}
		// 从未成功：需曾经做过检测且距今已超过阈值，避免误伤全新账号
		if (acct.LastCheckedAt.HasValue)
		{
			return (DateTime.Now - acct.LastCheckedAt.Value) > TimeSpan.FromDays(OfflineThresholdDays);
		}
		return false;
	}
}
