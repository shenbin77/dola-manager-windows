using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DaFangYue;

public static class FactoryRootResolver
{
	public const string EnvironmentVariableName = "DOLA_FACTORY_ROOT";

	private static readonly string FactoryDirectoryName = "AI\u77ed\u5267\u81ea\u52a8\u5de5\u5382";

	public static string ResolveFactoryRoot(string? configuredRoot = null)
	{
		foreach (var candidate in EnumerateCandidates(
			configuredRoot,
			Environment.GetEnvironmentVariable(EnvironmentVariableName),
			AppContext.BaseDirectory,
			Directory.GetCurrentDirectory()))
		{
			if (IsFactoryRoot(candidate))
				return Path.GetFullPath(candidate);
		}

		return "";
	}

	public static string ResolveProjectsRoot(string? configuredRoot = null)
	{
		var root = ResolveFactoryRoot(configuredRoot);
		return string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "projects");
	}

	public static string ResolveFactoryConfigFile(string fileName, string? configuredRoot = null)
	{
		var root = ResolveFactoryRoot(configuredRoot);
		return string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "config", fileName);
	}

	public static bool IsFactoryRoot(string? path)
	{
		if (string.IsNullOrWhiteSpace(path)) return false;

		try
		{
			var fullPath = Path.GetFullPath(path);
			if (!Directory.Exists(fullPath)) return false;

			var hasKnownChild = Directory.Exists(Path.Combine(fullPath, "projects"))
				|| Directory.Exists(Path.Combine(fullPath, "config"));
			return hasKnownChild || string.Equals(Path.GetFileName(fullPath), FactoryDirectoryName, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private static IEnumerable<string> EnumerateCandidates(
		string? configuredRoot,
		string? environmentRoot,
		string? appBaseDirectory,
		string? currentDirectory)
	{
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var direct in new[] { configuredRoot, environmentRoot })
		{
			if (TryAddCandidate(seen, direct, out var candidate))
				yield return candidate;
		}

		foreach (var start in new[] { appBaseDirectory, currentDirectory })
		{
			foreach (var ancestor in EnumerateAncestors(start))
			{
				if (TryAddCandidate(seen, ancestor, out var ancestorCandidate))
					yield return ancestorCandidate;

				var sibling = Path.Combine(ancestor, FactoryDirectoryName);
				if (TryAddCandidate(seen, sibling, out var siblingCandidate))
					yield return siblingCandidate;
			}
		}
	}

	private static IEnumerable<string> EnumerateAncestors(string? start)
	{
		if (string.IsNullOrWhiteSpace(start)) yield break;

		DirectoryInfo? current;
		try { current = new DirectoryInfo(Path.GetFullPath(start)); }
		catch { yield break; }

		if (File.Exists(current.FullName))
			current = current.Parent;

		while (current != null)
		{
			yield return current.FullName;
			current = current.Parent;
		}
	}

	private static bool TryAddCandidate(HashSet<string> seen, string? path, out string candidate)
	{
		candidate = "";
		if (string.IsNullOrWhiteSpace(path)) return false;

		try
		{
			candidate = Path.GetFullPath(path);
			return seen.Add(candidate);
		}
		catch
		{
			return false;
		}
	}
}
