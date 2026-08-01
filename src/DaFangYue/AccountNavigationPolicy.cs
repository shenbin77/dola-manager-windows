using System;

namespace DaFangYue;

public static class AccountNavigationPolicy
{
	public static string GetDefaultHomeUrl(AccountType type) =>
		type == AccountType.Dola ? "https://www.dola.com/chat/" : "https://www.doubao.com/chat/";

	public static string NormalizeUrlForAccount(string? value, AccountType type)
	{
		var normalized = NormalizeUrl(value, type);
		if (IsBlockedDolaRegionUrl(normalized) || IsExplicitDolaLogoutUrl(normalized, type))
			return GetDefaultHomeUrl(type);
		return IsUrlForAccountType(normalized, type) ? normalized : GetDefaultHomeUrl(type);
	}

	public static bool ShouldPersistUrlForAccount(string? url, AccountType type) =>
		IsUrlForAccountType(url, type)
		&& !IsBlockedDolaRegionUrl(url)
		&& !IsExplicitDolaLogoutUrl(url, type);

	public static bool IsUrlForAccountType(string? url, AccountType type)
	{
		if (string.IsNullOrWhiteSpace(url)) return false;
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		var host = uri.Host;
		return type == AccountType.Dola
			? host.Equals("dola.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".dola.com", StringComparison.OrdinalIgnoreCase)
			: host.Equals("doubao.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".doubao.com", StringComparison.OrdinalIgnoreCase);
	}

	public static bool IsBlockedDolaRegionUrl(string? url)
	{
		if (string.IsNullOrWhiteSpace(url)) return false;
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		return (uri.Host.Equals("dola.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".dola.com", StringComparison.OrdinalIgnoreCase))
			&& uri.AbsolutePath.Contains("/security/region-restricted", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsExplicitDolaLogoutUrl(string? url, AccountType type)
	{
		if (type != AccountType.Dola || string.IsNullOrWhiteSpace(url)) return false;
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var pair = part.Split('=', 2);
			if (pair.Length == 2
				&& Uri.UnescapeDataString(pair[0]).Equals("from_logout", StringComparison.OrdinalIgnoreCase)
				&& Uri.UnescapeDataString(pair[1]).Equals("1", StringComparison.OrdinalIgnoreCase))
				return true;
		}
		return false;
	}

	private static string NormalizeUrl(string? value, AccountType type)
	{
		var text = (value ?? "").Trim();
		if (string.IsNullOrWhiteSpace(text)) return GetDefaultHomeUrl(type);
		return text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
	}
}
