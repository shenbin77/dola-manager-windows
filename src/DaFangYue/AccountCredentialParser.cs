using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DaFangYue;

public sealed class AccountCredentialRecord
{
	public AccountType Type { get; init; } = AccountType.Dola;
	public string Identifier { get; init; } = "";
	public string Password { get; set; } = "";
	public string VerificationUrl { get; set; } = "";
	public string RecoveryEmail { get; set; } = "";
}

public sealed class AccountImportBatchResult
{
	public int Parsed { get; init; }
	public int Created { get; init; }
	public int Updated { get; init; }
	public int Skipped { get; init; }
	public List<string> AccountIds { get; init; } = new();
}

public sealed class BatchLoginSummary
{
	public int Total { get; init; }
	public int LoginSucceeded { get; init; }
	public int LoginFailed { get; init; }
	public List<string> AccountIds { get; init; } = new();
}

public static class AccountCredentialParser
{
	private static readonly Regex EmailPattern = new(
		@"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}",
		RegexOptions.IgnoreCase | RegexOptions.Compiled);

	public static IReadOnlyList<AccountCredentialRecord> Parse(string text)
	{
		var records = new List<AccountCredentialRecord>();
		var byEmail = new Dictionary<string, AccountCredentialRecord>(StringComparer.OrdinalIgnoreCase);

		foreach (var line in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
		{
			var raw = line.Trim();
			if (raw.Length == 0 || raw.StartsWith("#", StringComparison.Ordinal)) continue;

			var emailMatch = EmailPattern.Match(raw);
			if (!emailMatch.Success) continue;

			var identifier = emailMatch.Value.ToLowerInvariant();
			if (!byEmail.TryGetValue(identifier, out var record))
			{
				record = new AccountCredentialRecord { Identifier = identifier };
				byEmail.Add(identifier, record);
				records.Add(record);
			}

			var parts = raw.Contains("---", StringComparison.Ordinal)
				? Regex.Split(raw, "-{3,}")
				: raw.Contains('|')
					? raw.Split('|')
					: Array.Empty<string>();

			foreach (var part in parts.Skip(1).Select(value => value.Trim()).Where(value => value.Length > 0))
			{
				if (part.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
					|| part.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
				{
					record.VerificationUrl = part;
				}
				else if (EmailPattern.IsMatch(part))
				{
					record.RecoveryEmail = EmailPattern.Match(part).Value.ToLowerInvariant();
				}
				else if (string.IsNullOrWhiteSpace(record.Password))
				{
					record.Password = part;
				}
			}
		}

		return records;
	}
}
