using System.Text.RegularExpressions;

namespace DaFangYue;

public static class SensitiveLogPolicy
{
	private static readonly Regex OAuthParameter = new(
		@"(?i)(\b(?:access_token|id_token|refresh_token|code|state)=)[^&\s]+",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex BearerToken = new(
		@"(?i)(Bearer\s+)[A-Za-z0-9._~+\-/]+=*",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex UrlQuery = new(
		@"(?i)(https?://[^\s?#]+)\?[^\s#\""'<>\)\}\],]+",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex UrlFragment = new(
		@"(?i)(https?://[^\s#]+)#[^\s\""'<>\)\}\],]+",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	public static string Redact(string? value)
	{
		var text = value ?? "";
		text = OAuthParameter.Replace(text, "$1[REDACTED]");
		text = BearerToken.Replace(text, "$1[REDACTED]");
		text = UrlQuery.Replace(text, "$1?[REDACTED_QUERY]");
		return UrlFragment.Replace(text, "$1#[REDACTED_FRAGMENT]");
	}
}
