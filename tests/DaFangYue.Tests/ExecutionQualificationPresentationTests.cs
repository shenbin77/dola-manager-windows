using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public class ExecutionQualificationPresentationTests
{
    [Fact]
    public void ApiServer_ExposesEvidenceBasedConcurrencyQualificationEndpoint()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "ApiServer.cs"));

        Assert.Contains("/api/v1/execution/qualify", source);
        Assert.Contains("QualifyExecutionConcurrencyAsync", source);
        Assert.Contains("ParseExecutionQualificationRequest", source);
        Assert.Contains("Evidence", source);
    }

    [Fact]
    public void WorkerCenter_ProvidesExplicitApplyQualificationAction()
    {
        var sourceRoot = FindSourceRoot();
        var xaml = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "WorkerCenterWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "WorkerCenterWindow.xaml.cs"));

        Assert.Contains("验证并生效", xaml);
        Assert.Contains("ApplyQualifiedConcurrencyButton_Click", xaml);
        Assert.Contains("QualifyConcurrency", code);
        Assert.Contains("WorkerCenter manual qualification", code);
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var sourceRoot = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(sourceRoot, "MainWindow.xaml")))
                return sourceRoot;

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate DOLA manager src directory.");
    }
}
