using System.Collections.Generic;

namespace DaFangYue;

public static class LoginCookiePolicy
{
	public static bool HasStrongLoginCookie(AccountType platform, IEnumerable<string> cookieNames)
	{
		var names = new HashSet<string>(cookieNames, System.StringComparer.OrdinalIgnoreCase);
		if (platform == AccountType.Dola)
		{
			return names.Overlaps(new[]
			{
				"sessionid", "sessionid_ss", "sid_guard", "sid_tt",
				"sid_ucp_v1", "ssid_ucp_v1", "uid_tt", "uid_tt_ss",
				"passport_auth_status", "passport_auth_status_ss"
			});
		}

		// 豆包平台的强登录 Cookie（包含字节系通用 Cookie 和豆包特有 Cookie）
		return names.Overlaps(new[]
		{
			// 字节系通用会话 Cookie
			"sessionid", "sessionid_ss", "sid_guard", "sid_tt",
			"uid_tt", "uid_tt_ss", "sso_uid_tt", "sso_uid_tt_ss",
			// 豆包特有 Cookie
			"doubao_session", "doubao_token", "doubao_auth",
			"passport_auth_status", "passport_auth_status_ss",
			// 其他可能的登录态 Cookie
			"auth_token", "access_token", "user_token"
		});
	}
}
