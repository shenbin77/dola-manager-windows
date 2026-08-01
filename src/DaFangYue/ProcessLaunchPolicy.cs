using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DaFangYue;

/// <summary>
/// Builds child-process start information without composing a command line.
/// Each argument remains a distinct token even when it contains quotes,
/// whitespace, pipes or redirection characters.
/// </summary>
public static class ProcessLaunchPolicy
{
	public static ProcessStartInfo CreateRedirected(
		string executable,
		IEnumerable<string?> arguments)
	{
		if (string.IsNullOrWhiteSpace(executable))
			throw new ArgumentException("Executable is required.", nameof(executable));

		var startInfo = new ProcessStartInfo
		{
			FileName = executable,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true
		};
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument ?? string.Empty);
		return startInfo;
	}

	public static ProcessStartInfo CreateRedirected(
		string executable,
		params string?[] arguments) => CreateRedirected(executable, (IEnumerable<string?>)arguments);
}
