using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DaFangYue;

/// <summary>
/// Durable, process-local media index storage. Writes are serialized per path,
/// use a unique temporary file in the destination directory, and are committed
/// with an atomic rename.
/// </summary>
public sealed class MediaIndexStore
{
	public const int MaximumItemCount = 500;

	private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathGates =
		new(StringComparer.OrdinalIgnoreCase);

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		PropertyNameCaseInsensitive = true
	};

	private readonly string _path;
	private readonly SemaphoreSlim _gate;

	public MediaIndexStore(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			throw new ArgumentException("Media index path is required.", nameof(path));

		_path = System.IO.Path.GetFullPath(path);
		_gate = PathGates.GetOrAdd(_path, _ => new SemaphoreSlim(1, 1));
	}

	public string Path => _path;

	/// <summary>
	/// Loads the latest valid index. A missing or malformed file is treated as an
	/// empty index so a damaged cache cannot prevent the manager from starting.
	/// </summary>
	public IReadOnlyList<MediaItem> Load()
	{
		_gate.Wait();
		try
		{
			var loaded = LoadCore(out var changed);
			if (changed)
				WriteCore(loaded);
			return loaded;
		}
		finally
		{
			_gate.Release();
		}
	}

	/// <summary>
	/// Adds or updates items without dropping entries concurrently written by
	/// another capture lane. Incoming records win for the same task-scoped key.
	/// </summary>
	public IReadOnlyList<MediaItem> Upsert(IEnumerable<MediaItem> items)
	{
		ArgumentNullException.ThrowIfNull(items);
		var incoming = items.Where(item => item != null).ToList();

		_gate.Wait();
		try
		{
			var merged = Merge(LoadCore(out _), incoming);
			WriteCore(merged);
			return merged;
		}
		finally
		{
			_gate.Release();
		}
	}

	/// <summary>
	/// Replaces the complete index. This is reserved for the explicit user
	/// command that clears the global media list.
	/// </summary>
	public IReadOnlyList<MediaItem> Replace(IEnumerable<MediaItem> items)
	{
		ArgumentNullException.ThrowIfNull(items);
		var replacement = Normalize(items);

		_gate.Wait();
		try
		{
			WriteCore(replacement);
			return replacement;
		}
		finally
		{
			_gate.Release();
		}
	}

	private IReadOnlyList<MediaItem> LoadCore(out bool changed)
	{
		changed = false;
		if (!File.Exists(_path)) return Array.Empty<MediaItem>();

		try
		{
			using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
			var items = JsonSerializer.Deserialize<List<MediaItem>>(stream, JsonOptions) ?? new();
			var normalized = Normalize(items);
			changed = normalized.Count != items.Count || HasDuplicateKeys(items);
			return normalized;
		}
		catch (JsonException)
		{
			return Array.Empty<MediaItem>();
		}
		catch (IOException)
		{
			return Array.Empty<MediaItem>();
		}
		catch (UnauthorizedAccessException)
		{
			return Array.Empty<MediaItem>();
		}
	}

	private void WriteCore(IReadOnlyCollection<MediaItem> items)
	{
		var directory = System.IO.Path.GetDirectoryName(_path)
			?? throw new InvalidOperationException("Media index path has no parent directory.");
		Directory.CreateDirectory(directory);

		var temporaryPath = System.IO.Path.Combine(
			directory,
			$".{System.IO.Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
		try
		{
			using (var stream = new FileStream(
				temporaryPath,
				FileMode.CreateNew,
				FileAccess.Write,
				FileShare.None,
				bufferSize: 16 * 1024,
				FileOptions.WriteThrough))
			{
				JsonSerializer.Serialize(stream, items, JsonOptions);
				stream.Flush(flushToDisk: true);
			}

			File.Move(temporaryPath, _path, overwrite: true);
		}
		finally
		{
			if (File.Exists(temporaryPath))
			{
				try { File.Delete(temporaryPath); }
				catch { /* Best-effort cleanup; the committed index is unaffected. */ }
			}
		}
	}

	private static IReadOnlyList<MediaItem> Merge(
		IEnumerable<MediaItem> existing,
		IEnumerable<MediaItem> incoming)
	{
		var byKey = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in existing.Concat(incoming))
		{
			if (!IsPersistable(item)) continue;
			byKey[BuildKey(item)] = item;
		}

		return Clip(byKey.Values);
	}

	private static IReadOnlyList<MediaItem> Normalize(IEnumerable<MediaItem> items)
	{
		var byKey = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in items)
		{
			if (!IsPersistable(item)) continue;
			var key = BuildKey(item);
			if (!byKey.TryGetValue(key, out var current) || item.AddedTime >= current.AddedTime)
				byKey[key] = item;
		}

		return Clip(byKey.Values);
	}

	private static IReadOnlyList<MediaItem> Clip(IEnumerable<MediaItem> items) =>
		items
			.OrderByDescending(item => item.AddedTime)
			.Take(MaximumItemCount)
			.OrderBy(item => item.AddedTime)
			.ToList();

	private static bool IsPersistable(MediaItem? item) => item != null
		&& (!string.IsNullOrWhiteSpace(item.Url) || !string.IsNullOrWhiteSpace(item.LocalPath))
		&& !IsStaleChineseVideoRecord(item)
		&& !IsStaleNonVideoRecord(item);

	private static bool IsStaleChineseVideoRecord(MediaItem item)
	{
		if (!string.Equals(item.Type, "\u89c6\u9891", StringComparison.OrdinalIgnoreCase))
			return false;

		if (!string.IsNullOrWhiteSpace(item.LocalPath) && VideoFileValidator.LooksLikeMp4(item.LocalPath))
			return false;

		return !MediaResponsePolicy.IsVideoCandidate(item.Url, null);
	}

	private static bool IsStaleNonVideoRecord(MediaItem item)
	{
		if (!string.Equals(item.Type, "视频", StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(item.Type, "video", StringComparison.OrdinalIgnoreCase))
			return false;

		if (!string.IsNullOrWhiteSpace(item.LocalPath) && VideoFileValidator.LooksLikeMp4(item.LocalPath))
			return false;

		return !MediaResponsePolicy.IsVideoCandidate(item.Url, null);
	}

	private static string BuildKey(MediaItem item)
	{
		var task = (item.TaskId ?? string.Empty).Trim();
		var identity = !string.IsNullOrWhiteSpace(item.UniqueKey)
			? item.UniqueKey.Trim()
			: !string.IsNullOrWhiteSpace(item.Url)
				? item.Url.Trim()
				: item.LocalPath?.Trim() ?? string.Empty;
		return $"{task}\u001f{identity}";
	}

	private static bool HasDuplicateKeys(IEnumerable<MediaItem> items)
	{
		var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in items)
		{
			if (!IsPersistable(item)) continue;
			if (!keys.Add(BuildKey(item))) return true;
		}
		return false;
	}
}
