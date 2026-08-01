using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Xunit;

namespace DaFangYue.Tests;

public sealed class TaskSchedulerFactoryContractTests : IDisposable
{
	private readonly string _tempDir;

	public TaskSchedulerFactoryContractTests()
	{
		_tempDir = Path.Combine(Path.GetTempPath(), "DaFangYue.FactoryContract." + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(_tempDir);
	}

	public void Dispose()
	{
		try { Directory.Delete(_tempDir, recursive: true); } catch { }
	}

	[Fact]
	public void InboxFormalContract_ParsesDurationReferenceImagesAndOutputPath()
	{
		var sourcePath = Path.Combine(_tempDir, "task.json");
		var json = """
		{
		  "prompt": "make a clean product shot",
		  "referenceImages": [ "refs/a.png", "refs/b.png" ],
		  "outputPath": "clips/final.mp4",
		  "duration": "10",
		  "ratio": "16:9"
		}
		""";

		var task = Assert.Single(ParseTasks(json, sourcePath));

		Assert.Equal("make a clean product shot", task.Prompt);
		Assert.Equal("10", task.Duration);
		Assert.Equal("16:9", task.Ratio);
		Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "clips", "final.mp4")), task.OutputPath);
		Assert.Equal(
			new[]
			{
				Path.GetFullPath(Path.Combine(_tempDir, "refs", "a.png")),
				Path.GetFullPath(Path.Combine(_tempDir, "refs", "b.png"))
			},
			task.ReferenceImagePaths);
	}

	[Fact]
	public void InboxFormalContractArray_UsesFactoryContractParser()
	{
		var sourcePath = Path.Combine(_tempDir, "batch.json");
		var json = """
		{
		  "tasks": [
		    {
		      "prompt": "shot one",
		      "referenceImages": [ "refs/one.png" ],
		      "outputPath": "clips/one.mp4",
		      "duration": 10,
		      "ratio": "16:9"
		    }
		  ]
		}
		""";

		var task = Assert.Single(ParseTasks(json, sourcePath));

		Assert.Equal("shot one", task.Prompt);
		Assert.Equal("10", task.Duration);
		Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "refs", "one.png")), Assert.Single(task.ReferenceImagePaths));
		Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "clips", "one.mp4")), task.OutputPath);
	}

	private static List<VideoTask> ParseTasks(string json, string sourcePath)
	{
		var method = typeof(TaskScheduler).GetMethod("ParseTasks", BindingFlags.NonPublic | BindingFlags.Static);
		Assert.NotNull(method);
		return Assert.IsType<List<VideoTask>>(method!.Invoke(null, new object?[] { json, sourcePath, null }));
	}
}
