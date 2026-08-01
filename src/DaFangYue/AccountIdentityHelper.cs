using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace DaFangYue;

public static class AccountIdentityHelper
{
	public sealed record IdentityMigration(string Id, string Name, string ProfileKey, bool Changed);

	public static string ExtractIdentifier(AccountType type, string value) =>
		type == AccountType.Dola ? ExtractEmail(value) : ExtractPhone(value);

	public static string FormatName(AccountType type, string identifier) =>
		(type == AccountType.Dola ? "DOLA - " : "豆包 - ") + identifier;

	/// <summary>
	/// 生成用于去重判重的归一化身份。
	/// 规则：去除类型前缀(dola-/doubao-) → 解码 u002f 等编码注入 → 剥离路径注入特征(3x.png/server) →
	/// 将 @ . / \ _ 统一为 - → 转小写并压缩多余连字符。
	/// 两个"同名/同邮箱"账号将得到相同归一化串，从而被判定为重复。
	/// </summary>
	public static string NormalizedIdentity(AccountType type, string id)
	{
		if (string.IsNullOrWhiteSpace(id)) return "";
		var s = id.Trim();

		// 1. 去类型前缀
		if (type == AccountType.Dola && s.StartsWith("dola-", StringComparison.OrdinalIgnoreCase))
			s = s.Substring(4);
		else if (type == AccountType.Doubao && s.StartsWith("doubao-", StringComparison.OrdinalIgnoreCase))
			s = s.Substring(7);

		// 2. 解码 Unicode/URL 编码注入
		s = DecodeUnicodeEscapes(s);

		// 3. 剥离路径注入特征
		s = StripPathInjection(s);

		// 4. 统一分隔符为 -
		s = Regex.Replace(s, @"[@./\\_]+", "-");

		// 5. 转小写、压缩连字符、去首尾 -
		s = s.ToLowerInvariant();
		s = Regex.Replace(s, @"-+", "-").Trim('-');
		return s;
	}

	/// <summary>卡死两步验证/人工验证挑战判定（依据运行时 AutoLoginBlockedReason）。</summary>
	public static bool IsStuckTwoFactor(AccountInfo account)
	{
		if (!account.IsAutoLoginBlocked) return false;
		var reason = account.AutoLoginBlockedReason ?? "";
		if (string.IsNullOrWhiteSpace(reason)) return true;
		string[] keywords =
		{
			"两步验证", "2-step", "two-step", "2fa", "two factor",
			"verification", "verify", "验证码", "captcha", "challenge"
		};
		return keywords.Any(k => reason.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
	}

	/// <summary>
	/// 精准判定"路径注入"特征（不含 32 位 hash / 长数字等可能误伤 GUID、手机号的一般脏数据规则）。
	/// 供扫描器/导入器对账号 ID 或 Name 做路径注入判定，避免将合法 GUID/手机号误判。
	/// </summary>
	public static bool HasPathInjectionTrait(string value)
	{
		if (string.IsNullOrWhiteSpace(value)) return false;
		if (value.IndexOf("u002f", StringComparison.OrdinalIgnoreCase) >= 0) return true;
		if (Regex.IsMatch(value, @"%?u[0-9a-f]{4}", RegexOptions.IgnoreCase)) return true;
		if (value.IndexOf('/') >= 0 || value.IndexOf('\\') >= 0 || value.Contains("..")) return true;
		if (value.IndexOf("3x.png", StringComparison.OrdinalIgnoreCase) >= 0) return true;
		if (value.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0 && !value.Contains("-")) return true;
		if (Regex.IsMatch(value, @"[<>:""|?*]")) return true;
		if (value.Length > 128) return true;
		return false;
	}

	private static string DecodeUnicodeEscapes(string value)
	{
		if (string.IsNullOrEmpty(value)) return value;
		return Regex.Replace(value, @"%?u([0-9a-f]{4})", m =>
		{
			try { return ((char)int.Parse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber)).ToString(); }
			catch { return m.Value; }
		}, RegexOptions.IgnoreCase);
	}

	private static string StripPathInjection(string value)
	{
		if (string.IsNullOrEmpty(value)) return value;
		var s = Regex.Replace(value, @"(?i)\b\d*x\.(png|jpg|jpeg|gif|bmp|webp)\b", "");
		s = Regex.Replace(s, @"(?i)\b(server|path|uploads|files|img|image)\b", "");
		return s;
	}

	/// <summary>
	/// 生成稳定的账号 ID：dola-{email-sanitized} 或 doubao-{phone}
	/// </summary>
	public static string GenerateStableId(AccountType type, string identifier)
	{
		if (string.IsNullOrWhiteSpace(identifier))
		{
			var guid = System.Guid.NewGuid().ToString("N");
			return $"{type.ToString().ToLowerInvariant()}-{guid[..Math.Min(16, guid.Length)]}";
		}
		var sanitized = identifier.Replace("@", "-").Replace(".", "-").Replace("+", "-").Replace("_", "-");
		return $"{type.ToString().ToLowerInvariant()}-{sanitized.ToLowerInvariant()}";
	}

	/// <summary>
	/// 判断账号 ID 是否为脏数据（哈希 ID、异常名字等）
	/// </summary>
	public static bool IsDirtyAccountId(string accountId)
	{
		if (string.IsNullOrWhiteSpace(accountId)) return true;
		// 纯哈希 ID（32位 hex，无连字符）
		if (Regex.IsMatch(accountId, @"^[a-f0-9]{32}$", RegexOptions.IgnoreCase)) return true;
		// 包含 u002f 等 Unicode 编码注入（%u002f / u002f）
		if (accountId.IndexOf("u002f", StringComparison.OrdinalIgnoreCase) >= 0) return true;
		if (Regex.IsMatch(accountId, @"%?u[0-9a-f]{4}", RegexOptions.IgnoreCase)) return true;
		// 路径分隔符或父目录标记（疑似路径注入）
		if (accountId.IndexOf('/') >= 0 || accountId.IndexOf('\\') >= 0 || accountId.Contains("..")) return true;
		// 疑似截图/注入文件名（3x.png 等）
		if (accountId.IndexOf("3x.png", StringComparison.OrdinalIgnoreCase) >= 0) return true;
		// 包含 server 等异常路径段（无连字符时更可疑）
		if (accountId.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0 && !accountId.Contains("-")) return true;
		// 非法文件名字符
		if (Regex.IsMatch(accountId, @"[<>:""|?*]")) return true;
		// 纯数字过长片段（疑似拼接）
		if (Regex.IsMatch(accountId, @"^[0-9]{10,}$")) return true;
		// 过长（可能为注入拼接）
		if (accountId.Length > 128) return true;
		return false;
	}

	/// <summary>
	/// 规范化已有账号：修复脏 ID 和名称
	/// </summary>
	public static (string Id, string Name) NormalizeAccount(AccountType type, string currentId, string currentName)
	{
		var identifier = ExtractIdentifier(type, currentName);
		if (string.IsNullOrWhiteSpace(identifier))
			identifier = ExtractIdentifier(type, currentId);

		var needsFix = IsDirtyAccountId(currentId) ||
			(!currentId.StartsWith("dola-", StringComparison.OrdinalIgnoreCase) &&
			 !currentId.StartsWith("doubao-", StringComparison.OrdinalIgnoreCase));

		string newId;
		string newName;

		if (!string.IsNullOrWhiteSpace(identifier))
		{
			newId = GenerateStableId(type, identifier);
			newName = FormatName(type, identifier);
		}
		else if (needsFix)
		{
			// 无法提取标识符，保留原 ID 但加前缀
			newId = currentId.StartsWith("dola-", StringComparison.OrdinalIgnoreCase) ||
				currentId.StartsWith("doubao-", StringComparison.OrdinalIgnoreCase)
				? currentId
				: $"{type.ToString().ToLowerInvariant()}-{currentId}";
			newName = string.IsNullOrWhiteSpace(currentName) ? FormatName(type, currentId) : currentName;
		}
		else
		{
			newId = currentId;
			newName = currentName;
		}

		return (newId, newName);
	}

	/// <summary>
	/// 规范化公开账号 ID，同时永久保留原 WebView2 profile 键。
	/// 对无法可信提取身份的路径注入数据，只生成 legacy 别名，不猜测邮箱。
	/// </summary>
	public static IdentityMigration BuildIdentityMigration(
		AccountType type,
		string currentId,
		string currentName,
		string profileKey)
	{
		currentId ??= "";
		currentName ??= "";
		var stableProfileKey = string.IsNullOrWhiteSpace(profileKey) ? currentId : profileKey;
		var suspiciousIdentity = HasPathInjectionTrait(currentName) || HasPathInjectionTrait(currentId);
		var identifier = suspiciousIdentity ? "" : ExtractIdentifier(type, currentName);
		if (string.IsNullOrWhiteSpace(identifier) && !suspiciousIdentity)
			identifier = ExtractIdentifier(type, currentId);

		string newId;
		string newName;
		if (!string.IsNullOrWhiteSpace(identifier))
		{
			newId = GenerateStableId(type, identifier);
			newName = FormatName(type, identifier);
		}
		else if (IsDirtyAccountId(currentId) || suspiciousIdentity)
		{
			var rawSuffix = Regex.Replace(currentId.ToLowerInvariant(), "[^a-z0-9]", "");
			if (string.IsNullOrWhiteSpace(rawSuffix)) rawSuffix = "unknown";
			var suffix = rawSuffix[..Math.Min(12, rawSuffix.Length)];
			newId = $"{type.ToString().ToLowerInvariant()}-legacy-{suffix}";
			newName = $"{(type == AccountType.Dola ? "DOLA" : "豆包")} - legacy profile {suffix}";
		}
		else
		{
			newId = currentId;
			newName = currentName;
		}

		var changed = !string.Equals(newId, currentId, StringComparison.Ordinal)
			|| !string.Equals(newName, currentName, StringComparison.Ordinal)
			|| !string.Equals(stableProfileKey, profileKey, StringComparison.Ordinal);
		return new IdentityMigration(newId, newName, stableProfileKey, changed);
	}

	private static string ExtractEmail(string value)
	{
		var text = Regex.Replace(value ?? "", @"\s+", " ").Trim();
		if (string.IsNullOrWhiteSpace(text)) return "";

		var markerEmail = Regex.Match(text, @"(?:identifier|email|mail|login_hint|account|邮箱)\s*[:：=\-]?\s*([A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,})", RegexOptions.IgnoreCase);
		if (markerEmail.Success) return markerEmail.Groups[1].Value.ToLowerInvariant();

		var email = Regex.Match(text, @"(?<![A-Z0-9._%+\-])([A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,})(?![A-Z0-9._%+\-])", RegexOptions.IgnoreCase);
		return email.Success ? email.Groups[1].Value.ToLowerInvariant() : "";
	}

	private static string ExtractPhone(string value)
	{
		var text = Regex.Replace(value ?? "", @"\s+", " ").Trim();
		var markerPhone = Regex.Match(text, @"(?:phone|mobile|tel|手机号|手机|账号)\s*[:：=\-]?\s*(1\d{10})(?!\d)", RegexOptions.IgnoreCase);
		if (markerPhone.Success) return markerPhone.Groups[1].Value;

		var phone = Regex.Match(text, @"(?<!\d)(1\d{10})(?!\d)");
		return phone.Success ? phone.Groups[1].Value : "";
	}
}
