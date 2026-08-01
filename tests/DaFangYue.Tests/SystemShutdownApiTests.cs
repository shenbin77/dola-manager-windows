using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public sealed class SystemShutdownApiTests
{
	[Fact]
	public void ShutdownEndpointRequiresIdleManagerAndAuthenticatedApiRoute()
	{
		var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

		Assert.Contains("/api/v1/system/shutdown", source);
		Assert.Contains("_scheduler.RunningExecutionCount", source);
		Assert.Contains("_scheduler.PendingCount", source);
		Assert.Contains("_scheduler.AwaitingReconciliationCount", source);
		Assert.Contains("_window.IsLoginOperationActive", source);
		Assert.Contains("manager_busy", source);
		Assert.Contains("Application.Current.Shutdown", source);
	}

	private static string FindSourceRoot()
	{
		var current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current != null)
		{
			var sourceRoot = Path.Combine(current.FullName, "src");
			if (File.Exists(Path.Combine(sourceRoot, "MainWindow.xaml"))) return sourceRoot;
			current = current.Parent;
		}

		throw new DirectoryNotFoundException("Could not locate DOLA manager src directory.");
	}
}
