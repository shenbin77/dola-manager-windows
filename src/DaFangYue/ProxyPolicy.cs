using System.Collections.Generic;
using System.Linq;

namespace DaFangYue;

public static class ProxyPolicy
{
	public static string BuildBrowserArguments(
		AccountType accountType,
		string dolaProxyServer,
		string dolaProxyBypassList,
		IEnumerable<string> detectedSystemProxyArguments)
	{
		if (accountType == AccountType.Doubao)
			return "--no-proxy-server";

		var args = new List<string>();
		if (!string.IsNullOrWhiteSpace(dolaProxyServer))
		{
			args.Add("--proxy-server=" + QuoteBrowserArgument(dolaProxyServer.Trim()));
		}
		else
		{
			args.AddRange(detectedSystemProxyArguments.Where(a => !string.IsNullOrWhiteSpace(a)));
		}

		if (!string.IsNullOrWhiteSpace(dolaProxyBypassList))
			args.Add("--proxy-bypass-list=" + QuoteBrowserArgument(dolaProxyBypassList.Trim()));

		return string.Join(" ", args);
	}

	public static string Describe(AccountType accountType, string dolaProxyServer)
	{
		if (accountType == AccountType.Doubao)
			return "国内直连（不走代理）";

		return string.IsNullOrWhiteSpace(dolaProxyServer)
			? "国外代理：自动读取 Windows 系统代理"
			: "国外代理：" + dolaProxyServer.Trim();
	}

	public static string QuoteBrowserArgument(string value) =>
		value.Contains(' ') ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;
}
