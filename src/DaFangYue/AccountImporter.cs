using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace DaFangYue;

/// <summary>
/// 账号导入数据模型
/// </summary>
public class AccountImportEntry
{
	public string Name { get; set; } = "";
	public AccountType Type { get; set; } = AccountType.Doubao; // 账号类型：豆包/DOLA
	public string Email { get; set; } = "";
	public string PasswordEncrypted { get; set; } = "";  // 加密存储
	public string VerificationUrl { get; set; } = "";
	public string RecoveryEmail { get; set; } = "";
	public string? CookieJson { get; set; }
	public string? Notes { get; set; } = "";
	public DateTime ImportTime { get; set; } = DateTime.Now;
	public string Status { get; set; } = "待验证"; // 待验证/可用/失效

	/// <summary>唯一标识（用于事件通知等）</summary>
	public string Id => !string.IsNullOrEmpty(Name) ? Name : Email;
}

/// <summary>
/// 一键账号导入管理器
/// 支持 CSV / JSON / TXT 批量导入 + 自动登录分析
/// </summary>
public class AccountImporter
{
	private readonly MainWindow _window;
	private readonly List<AccountImportEntry> _importEntries = new();
	private readonly string _cachePath;

	public IReadOnlyList<AccountImportEntry> ImportedAccounts => _importEntries.AsReadOnly();
	public event Action<int>? AccountsImported;
	public event Action<string, string>? LoginProgress;

	public AccountImporter(MainWindow window)
	{
		_window = window;
		_cachePath = Path.Combine(App.AppDataDirectory, "import_cache.json");
		LoadImportCache();
	}

	/// <summary>从文件批量导入（CSV/JSON/TXT）</summary>
	public int ImportFromFile()
	{
		var dlg = new OpenFileDialog
		{
			Title = "选择账号文件",
			Filter = "账号文件|*.csv;*.json;*.txt|所有文件|*.*"
		};
		if (dlg.ShowDialog() != true) return 0;

		var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
		var content = File.ReadAllText(dlg.FileName, Encoding.UTF8);
		int count = 0;

		try
		{
			count = ext switch
			{
				".json" => ImportFromJson(content),
				".csv" => ImportFromCsv(content),
				_ => ImportFromText(content)
			};
			SaveImportCache();
			AccountsImported?.Invoke(count);
			App.LogMessage("AccountImport", $"导入 {count} 个账号: {Path.GetFileName(dlg.FileName)}");
		}
		catch (Exception ex)
		{
			App.LogException("Account.ImportFile", ex);
			MessageBox.Show(_window, $"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
		return count;
	}

	private int ImportFromJson(string json)
	{
		var entries = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(json) ?? new();
		int count = 0;
		foreach (var entry in entries)
		{
			var e = new AccountImportEntry
			{
				Name = TryGetStr(entry, "name") ?? $"账号 {_importEntries.Count + 1}",
				Type = ParseAccountType(TryGetStr(entry, "type"), TryGetStr(entry, "email") ?? ""),
				Email = TryGetStr(entry, "email") ?? "",
				PasswordEncrypted = Encrypt(TryGetStr(entry, "password") ?? ""),
				VerificationUrl = TryGetStr(entry, "verificationUrl") ?? TryGetStr(entry, "verification_url") ?? "",
				RecoveryEmail = TryGetStr(entry, "recoveryEmail") ?? TryGetStr(entry, "recovery_email") ?? "",
				CookieJson = entry.ContainsKey("cookies") ? entry["cookies"].GetRawText() : null,
				Notes = TryGetStr(entry, "notes")
			};
			if (!string.IsNullOrWhiteSpace(e.Email)) { _importEntries.Add(e); count++; }
		}
		return count;
	}

	private int ImportFromCsv(string csv)
	{
		var lines = csv.Split('\n', '\r').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
		if (lines.Count == 0) return 0;
		char delim = lines[0].Contains('\t') ? '\t' : ',';
		int count = 0;
		for (int i = 0; i < lines.Count; i++)
		{
			var parts = ParseDelimitedFields(lines[i], delim);
			// 支持格式: 名称,类型,邮箱,密码,备注 或 名称,邮箱,密码
			if (parts.Length >= 2)
			{
				var type = AccountType.Doubao;
				var emailIndex = 1;
				var passIndex = 2;
				
				// 检测第二列是否是类型
				if (parts.Length >= 3 && (parts[1].Equals("dola", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("豆包", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("doubao", StringComparison.OrdinalIgnoreCase)))
				{
					type = parts[1].Equals("dola", StringComparison.OrdinalIgnoreCase) ? AccountType.Dola : AccountType.Doubao;
					emailIndex = 2;
					passIndex = 3;
				}
				
				if (parts[emailIndex].Contains("@"))
				{
					if (type == AccountType.Doubao) type = AccountType.Dola;
					var extra = parts.Length > passIndex + 1 ? parts[passIndex + 1] : "";
					_importEntries.Add(new AccountImportEntry
					{
						Name = parts[0],
						Type = type,
						Email = parts[emailIndex],
						PasswordEncrypted = Encrypt(parts.Length > passIndex ? parts[passIndex] : ""),
						VerificationUrl = LooksLikeVerificationUrl(extra) ? extra : "",
						RecoveryEmail = IsEmail(extra) ? extra : "",
						Notes = !LooksLikeVerificationUrl(extra) && !IsEmail(extra) ? extra : ""
					});
					count++;
				}
			}
		}
		return count;
	}

	internal static string[] ParseDelimitedFields(string line, char delimiter)
	{
		if (line == null) throw new ArgumentNullException(nameof(line));
		var fields = new List<string>();
		var field = new StringBuilder();
		var quoted = false;
		for (var index = 0; index < line.Length; index++)
		{
			var ch = line[index];
			if (ch == '"')
			{
				if (quoted && index + 1 < line.Length && line[index + 1] == '"')
				{
					field.Append('"');
					index++;
				}
				else
				{
					quoted = !quoted;
				}
				continue;
			}

			if (ch == delimiter && !quoted)
			{
				fields.Add(field.ToString().Trim());
				field.Clear();
				continue;
			}

			field.Append(ch);
		}
		fields.Add(field.ToString().Trim());
		return fields.ToArray();
	}

	private int ImportFromText(string text)
	{
		int count = 0;
		foreach (var line in text.Split('\n', '\r'))
		{
			var trimmed = line.Trim();
			if (trimmed.Contains("@") && !trimmed.StartsWith("#"))
			{
				var parts = trimmed.Contains("----") || trimmed.Contains("---")
					? trimmed.Split(new[] { "----", "---" }, StringSplitOptions.RemoveEmptyEntries)
					: trimmed.Split([' ', '\t', '|', ','], StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length == 0) continue;
				var email = parts[0].Trim();
				var password = "";
				var verificationUrl = "";
				var recoveryEmail = "";
				foreach (var part in parts.Skip(1).Select(p => p.Trim()).Where(p => p.Length > 0))
				{
					if (LooksLikeVerificationUrl(part)) verificationUrl = part;
					else if (IsEmail(part)) recoveryEmail = part;
					else if (string.IsNullOrWhiteSpace(password)) password = part;
				}
				_importEntries.Add(new AccountImportEntry
				{
					Name = $"账号 {_importEntries.Count + 1}",
					Type = AccountType.Dola,
					Email = email,
					PasswordEncrypted = Encrypt(password),
					VerificationUrl = verificationUrl,
					RecoveryEmail = recoveryEmail
				});
				count++;
			}
		}
		return count;
	}

	/// <summary>
	/// 将导入的账号创建为实际可用的浏览器账号
	/// </summary>
	public async Task CreateAccountsFromImportAsync()
	{
		var existingAccounts = _window.GetAccountsList();
		foreach (var entry in _importEntries.Where(e => e.Status == "待验证"))
		{
			LoginProgress?.Invoke(entry.IdOrName(), $"正在准备: {entry.Name} ({entry.TypeDisplay()})...");

			// 路径注入拒绝：含 3x.png / u002f 等注入特征的账号直接拒绝，绝不写入设置
			if (IsPathInjectionEntry(entry))
			{
				entry.Status = "拒绝(路径注入)";
				LoginProgress?.Invoke(entry.IdOrName(), $"⛔ 拒绝含路径注入特征的账号: {entry.Name}");
				await Task.Delay(200);
				continue;
			}

			// 按归一化身份去重：已存在相同身份则跳过（避免重复脏数据写入）
			if (IsDuplicateEntry(entry, existingAccounts))
			{
				entry.Status = "重复跳过";
				LoginProgress?.Invoke(entry.IdOrName(), $"⚠️ 重复账号已跳过: {entry.Name}");
				await Task.Delay(200);
				continue;
			}

			try
			{
				await _window.AddAccountAsync(entry.Name, entry.Type, entry.PasswordEncrypted, entry.VerificationUrl, entry.RecoveryEmail);
				entry.Status = "已导入";
				entry.PasswordEncrypted = "";
				entry.VerificationUrl = "";
				entry.RecoveryEmail = "";
				entry.CookieJson = null;
				LoginProgress?.Invoke(entry.IdOrName(), $"✅ 已添加: {entry.Name} ({entry.TypeDisplay()})");
			}
			catch (Exception ex)
			{
				entry.Status = "导入失败";
				LoginProgress?.Invoke(entry.IdOrName(), $"❌ 失败: {ex.Message}");
			}

			await Task.Delay(500); // 避免过快创建
		}
		SaveImportCache();
	}

	/// <summary>
	 /// 关于自动登录的客观分析：
	 /// 
	 /// 【方案对比】
	 /// 
	 /// 方案A - Cookie注入（推荐）⭐⭐⭐⭐⭐
	 /// ──────────────────────────
	 /// 原理：从已登录的浏览器导出Cookie → 注入到WebView2
	 /// 优点：
	 ///   ✅ 成功率95%+，不需要模拟点击
	 ///   ✅ 速度快（毫秒级）
	 ///   ✅ 不触发Google的安全检测
	 ///   ✅ 可以批量处理
	 /// 缺点：
	 ///   ⚠️ Cookie有过期时间（通常7-30天）
	 ///   ⚠️ 需要先用正常方式登录一次导出Cookie
	 /// 
	 /// 方案B - 模拟人工登录 ⭐⭐
	 /// ────────────────────────
	 /// 原理：自动填写邮箱密码 → 点击登录按钮 → 处理验证码
	 /// 优点：
	 ///   ✅ 全自动化
	 /// 缺点：
	 ///   ❌ Google有严格的反自动化检测
	 ///   ❌ 需要处理 reCAPTCHA / 手机验证
	 ///   ❌ 大概率触发安全审核导致账号被封
	 ///   ❌ 维护成本极高（Google经常改UI）
	 /// 
	 /// 方案C - 半自动（折中推荐）⭐⭐⭐⭐
	 /// ───────────────────────────
	 /// 原理：程序打开登录页面 → 用户手动完成验证码 → 程序自动保存Cookie
	 /// 优点：
	 ///   ✅ 安全可靠，不会触发反爬
	 ///   ✅ 只需手动操作一次
	 ///   ✅ 后续可复用保存的Cookie
	 /// 
	 /// 【最终建议】
	 /// 对于你的场景（买Google账号做DOLA），最佳策略是：
	 /// 1. 买来账号后，用半自动方式逐个登录一次
	 /// 2. 程序自动保存每个账号的Cookie和Session数据
	 /// 3. 后续通过Cookie注入实现"自动登录"
	 /// 4. Cookie过期时提醒用户重新登录该账号
	 /// </summary>
	public Task AnalyzeAutoLoginFeasibilityAsync()
	{
		var report = @"
═══════════════════════════════════════
    Google/DOLA 自动登录可行性分析
═══════════════════════════════════════

【结论】不建议全自动模拟登录！原因：

1. Google 反自动化极强
   ├── 检测 Selenium/WebDriver 特征
   ├── 行为分析（鼠标轨迹、输入节奏）
   ├── IP/指纹关联
   └── 触发后直接封号或要求手机验证

2. DOLA 登录依赖 Google OAuth
   ├── 即使绕过Google，DOLA也有自己的风控
   ├── 新设备/新IP首次登录需要额外验证
   └── 批量登录同IP必触发风控

【推荐方案】半自动 + Cookie持久化

步骤:
① 程序依次打开每个账号的登录页
② 你手动完成验证（约10秒/账号）
③ 程序自动保存登录态到本地
④ 之后每次启动自动恢复登录态
⑤ Cookie快过期时弹窗提醒

技术实现:
├── WebView2 自带 UserDataFolder 隔离
│   └── 每个账号独立目录，Cookie自动持久化
├── 启动时检查登录状态
│   └── 掉线的标记为""待重新登录""
└── 提供""一键重新登录""按钮
    └── 打开该账号浏览器的登录页面

预期效果:
✅ 每个账号只需手动登录一次
✅ 之后自动保持登录（配合保活功能）
✅ 掉线时精准定位哪个账号
✅ 不会触发任何风控机制
";
		App.LogMessage("AutoLoginAnalysis", report);
		return Task.CompletedTask;
	}

	// ---- 工具方法 ----

	private static string? TryGetStr(Dictionary<string, JsonElement> dict, string key)
		=> dict.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

	private static string Encrypt(string plain)
	{
		return AccountSecretProtector.Protect(plain);
	}

	private static string Decrypt(string cipher)
	{
		return AccountSecretProtector.Unprotect(cipher);
	}

	private static AccountType ParseAccountType(string? value, string email)
	{
		if (string.Equals(value, "dola", StringComparison.OrdinalIgnoreCase)) return AccountType.Dola;
		if (string.Equals(value, "doubao", StringComparison.OrdinalIgnoreCase) || value == "豆包") return AccountType.Doubao;
		return email.Contains("@") ? AccountType.Dola : AccountType.Doubao;
	}

	private static bool IsEmail(string value)
		=> !string.IsNullOrWhiteSpace(value) && value.Contains("@") && value.Contains(".");

	private static bool LooksLikeVerificationUrl(string value)
		=> value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
			|| value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

	// ---- 导入安全：去重 / 路径注入拒绝 ----

	private static bool IsPathInjectionEntry(AccountImportEntry entry)
	{
		return AccountIdentityHelper.HasPathInjectionTrait(entry.Email)
			|| AccountIdentityHelper.HasPathInjectionTrait(entry.Name);
	}

	private static bool IsDuplicateEntry(AccountImportEntry entry, IReadOnlyList<AccountInfo> existing)
	{
		var rawId = !string.IsNullOrWhiteSpace(entry.Email) ? entry.Email : entry.Name;
		var norm = AccountIdentityHelper.NormalizedIdentity(entry.Type, rawId);
		if (!string.IsNullOrEmpty(norm)
			&& existing.Any(a => string.Equals(
				AccountIdentityHelper.NormalizedIdentity(a.Type, a.Id), norm, StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}
		// 同名同类型也视为重复
		return existing.Any(a => a.Type == entry.Type
			&& string.Equals(a.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
	}

	private void SaveImportCache()
	{
		try
		{
			Directory.CreateDirectory(App.AppDataDirectory);
			var cacheEntries = _importEntries.Select(entry => new AccountImportEntry
			{
				Name = entry.Name,
				Type = entry.Type,
				Email = entry.Email,
				PasswordEncrypted = entry.PasswordEncrypted,
				VerificationUrl = entry.VerificationUrl,
				RecoveryEmail = entry.RecoveryEmail,
				CookieJson = null,
				Notes = entry.Notes,
				ImportTime = entry.ImportTime,
				Status = entry.Status
			}).ToList();
			File.WriteAllText(_cachePath, JsonSerializer.Serialize(cacheEntries, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
		}
		catch (Exception ex) { App.LogException("ImportCache.Save", ex); }
	}

	private void LoadImportCache()
	{
		try
		{
			if (File.Exists(_cachePath))
			{
				var data = File.ReadAllText(_cachePath, Encoding.UTF8);
				var list = JsonSerializer.Deserialize<List<AccountImportEntry>>(data);
				if (list != null) _importEntries.AddRange(list);
			}
		}
		catch (Exception ex) { App.LogException("ImportCache.Load", ex); }
	}
}

public static class AccountImportExt
{
	public static string IdOrName(this AccountImportEntry e) => !string.IsNullOrEmpty(e.Name) ? e.Name : e.Email;
	public static string TypeDisplay(this AccountImportEntry e) => e.Type == AccountType.Doubao ? "豆包" : "DOLA";
}
