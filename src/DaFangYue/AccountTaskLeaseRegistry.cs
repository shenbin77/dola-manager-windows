using System;
using System.Collections.Generic;
using System.Linq;

namespace DaFangYue;

public sealed record AccountTaskLeaseSnapshot(
	string AccountId,
	bool IsLeased,
	DateTimeOffset? CooldownUntil);

public sealed class AccountTaskLeaseRegistry
{
	private sealed class Entry
	{
		public string? TaskId { get; set; }
		public DateTimeOffset? CooldownUntil { get; set; }
	}

	private readonly object _gate = new();
	private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
	private readonly Func<DateTimeOffset> _now;

	public AccountTaskLeaseRegistry(Func<DateTimeOffset>? now = null)
	{
		_now = now ?? (() => DateTimeOffset.UtcNow);
	}

	public int LeasedCount
	{
		get
		{
			lock (_gate)
				return _entries.Values.Count(entry => !string.IsNullOrWhiteSpace(entry.TaskId));
		}
	}

	public bool TryAcquire(string accountId, string taskId)
	{
		if (string.IsNullOrWhiteSpace(accountId) || string.IsNullOrWhiteSpace(taskId))
			return false;

		lock (_gate)
		{
			if (!_entries.TryGetValue(accountId, out var entry))
			{
				entry = new Entry();
				_entries[accountId] = entry;
			}

			if (!string.IsNullOrWhiteSpace(entry.TaskId))
				return string.Equals(entry.TaskId, taskId, StringComparison.OrdinalIgnoreCase);

			if (entry.CooldownUntil is { } cooldownUntil && cooldownUntil > _now())
				return false;

			entry.CooldownUntil = null;
			entry.TaskId = taskId;
			return true;
		}
	}

	public bool Release(string accountId, string taskId, TimeSpan cooldown)
	{
		lock (_gate)
		{
			if (!_entries.TryGetValue(accountId, out var entry)
				|| !string.Equals(entry.TaskId, taskId, StringComparison.OrdinalIgnoreCase))
				return false;

			entry.TaskId = null;
			entry.CooldownUntil = cooldown > TimeSpan.Zero ? _now().Add(cooldown) : null;
			return true;
		}
	}

	/// <summary>
	/// Atomically hands a lease from one known owner to another. Callers must
	/// prove the expected owner is a read-only reconciliation attempt.
	/// </summary>
	public bool TryTransfer(string accountId, string expectedTaskId, string newTaskId)
	{
		if (string.IsNullOrWhiteSpace(accountId)
			|| string.IsNullOrWhiteSpace(expectedTaskId)
			|| string.IsNullOrWhiteSpace(newTaskId))
			return false;

		lock (_gate)
		{
			if (!_entries.TryGetValue(accountId, out var entry)
				|| !string.Equals(entry.TaskId, expectedTaskId, StringComparison.OrdinalIgnoreCase))
				return false;

			entry.TaskId = newTaskId;
			entry.CooldownUntil = null;
			return true;
		}
	}

	public bool IsAvailable(string accountId)
	{
		lock (_gate)
		{
			if (!_entries.TryGetValue(accountId, out var entry))
				return true;
			if (!string.IsNullOrWhiteSpace(entry.TaskId))
				return false;
			if (entry.CooldownUntil is { } cooldownUntil && cooldownUntil > _now())
				return false;

			entry.CooldownUntil = null;
			return true;
		}
	}

	public IReadOnlyList<AccountTaskLeaseSnapshot> GetSnapshot()
	{
		lock (_gate)
		{
			var now = _now();
			return _entries
				.Select(pair => new AccountTaskLeaseSnapshot(
					pair.Key,
					!string.IsNullOrWhiteSpace(pair.Value.TaskId),
					pair.Value.CooldownUntil is { } until && until > now ? until : null))
				.OrderBy(item => item.AccountId, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}
}
