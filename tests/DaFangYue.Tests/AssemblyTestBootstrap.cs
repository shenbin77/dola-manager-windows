using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DaFangYue.Tests;

internal static class AssemblyTestBootstrap
{
	[ModuleInitializer]
	internal static void Initialize()
	{
		var isolatedRoot = Path.Combine(
			Path.GetTempPath(),
			"DaFangYue.Tests.AppData",
			Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(isolatedRoot);
		Environment.SetEnvironmentVariable("DAFANGYUE_APPDATA_ROOT", isolatedRoot);
	}
}
