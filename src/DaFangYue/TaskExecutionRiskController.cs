using System;
using System.Collections.Generic;
using System.Linq;

namespace DaFangYue;

public sealed class AccountExecutionRiskState
{
	public int FailureCount { get; set; }
	public DateTimeOffset? QuarantineUntil { get; set; }
	public string LastReason { get; set; } = "";
	public DateTimeOffset? LastFailureAt { get; set; }
}

public sealed class TaskExecutionRiskState
{
	public int QualifiedConcurrency { get; set; } = 1;
	public int EffectiveConcurrency { get; set; } = 1;
	public DateTimeOffset? QualifiedAt { get; set; }
	public string QualificationEvidence { get; set; } = "";
	public DateTimeOffset? DowngradedAt { get; set; }
	public string DowngradeReason { get; set; } = "";
	public DateTimeOffset? AutoRecoverAfter { get; set; }
	public Dictionary<string, AccountExecutionRiskState> Accounts { get; set; } = new();
}

public sealed class TaskExecutionRiskController
{
	private readonly TaskExecutionRiskState _state;
	private readonly Func<DateTimeOffset> _now;

	public TaskExecutionRiskController(TaskExecutionRiskState state, Func<DateTimeOffset>? now = null)
	{
		_state = state ?? throw new ArgumentNullException(nameof(state));
		_now = now ?? (() => DateTimeOffset.Now);
		_state.QualifiedConcurrency = Math.Clamp(_state.QualifiedConcurrency, 1, TaskExecutionConfig.MaxSupportedConcurrency);
		_state.EffectiveConcurrency = Math.Clamp(_state.EffectiveConcurrency, 1, _state.QualifiedConcurrency);
		_state.Accounts ??= new Dictionary<string, AccountExecutionRiskState>();
	}

	public int GetEffectiveConcurrency(TaskExecutionConfig config)
	{
		ArgumentNullException.ThrowIfNull(config);
		TryAutoRecoverParallelism();
		return Math.Clamp(
			Math.Min(config.EffectiveMaxConcurrency, _state.EffectiveConcurrency),
			1,
			TaskExecutionConfig.MaxSupportedConcurrency);
	}

	private void TryAutoRecoverParallelism()
	{
		if (_state.EffectiveConcurrency != 1 || _state.QualifiedConcurrency <= 1 || _state.AutoRecoverAfter is not { } recoverAfter)
			return;
		var now = _now();
		if (recoverAfter > now)
			return;
		if (_state.Accounts.Values.Any(account => account.QuarantineUntil is { } until && until > now))
			return;
		_state.EffectiveConcurrency = _state.QualifiedConcurrency;
		_state.DowngradedAt = null;
		_state.DowngradeReason = "";
		_state.AutoRecoverAfter = null;
	}

	public bool QualifyConcurrency(int concurrency, string evidence)
	{
		if (string.IsNullOrWhiteSpace(evidence)) return false;
		var qualified = Math.Clamp(concurrency, 1, TaskExecutionConfig.MaxSupportedConcurrency);
		_state.QualifiedConcurrency = qualified;
		_state.EffectiveConcurrency = qualified;
		_state.QualifiedAt = _now();
		_state.QualificationEvidence = evidence.Trim();
		_state.DowngradedAt = null;
		_state.DowngradeReason = "";
		_state.AutoRecoverAfter = null;
		return true;
	}

	public void DowngradeToConservative(string reason)
	{
		_state.EffectiveConcurrency = 1;
		_state.DowngradedAt = _now();
		_state.DowngradeReason = string.IsNullOrWhiteSpace(reason) ? "risk signal" : reason.Trim();
		_state.AutoRecoverAfter = null;
	}

	public void ReportAccountFailure(string accountId, string reason, TimeSpan cooldown)
	{
		var key = NormalizeAccountId(accountId);
		if (key.Length == 0) return;
		if (!_state.Accounts.TryGetValue(key, out var accountState))
		{
			accountState = new AccountExecutionRiskState();
			_state.Accounts[key] = accountState;
		}

		accountState.FailureCount++;
		accountState.LastFailureAt = _now();
		accountState.LastReason = string.IsNullOrWhiteSpace(reason) ? "risk signal" : reason.Trim();
		accountState.QuarantineUntil = cooldown > TimeSpan.Zero ? _now().Add(cooldown) : null;
		DowngradeToConservative(accountState.LastReason);
		_state.AutoRecoverAfter = accountState.QuarantineUntil;
	}

	public bool IsAccountQuarantined(string accountId)
	{
		var key = NormalizeAccountId(accountId);
		return key.Length > 0
			&& _state.Accounts.TryGetValue(key, out var accountState)
			&& accountState.QuarantineUntil is { } until
			&& until > _now();
	}

	private static string NormalizeAccountId(string? accountId) =>
		(accountId ?? "").Trim().ToLowerInvariant();
}
