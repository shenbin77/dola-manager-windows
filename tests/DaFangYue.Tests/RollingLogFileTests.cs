using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public sealed class RollingLogFileTests
{
	[Fact]
	public void Append_RotatesAtLimitAndCapsBackups()
	{
		var directory = Path.Combine(Path.GetTempPath(), $"rolling-log-{Guid.NewGuid():N}");
		var path = Path.Combine(directory, "app.log");
		try
		{
			for (var index = 0; index < 8; index++)
			{
				RollingLogFile.Append(path, $"entry-{index}-0123456789{Environment.NewLine}", 40, 2);
			}

			Assert.True(File.Exists(path));
			Assert.True(File.Exists($"{path}.1"));
			Assert.True(File.Exists($"{path}.2"));
			Assert.False(File.Exists($"{path}.3"));
			Assert.Contains("entry-7", File.ReadAllText(path));
		}
		finally
		{
			if (Directory.Exists(directory)) Directory.Delete(directory, true);
		}
	}
}
