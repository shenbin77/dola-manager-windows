using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public class MainWindowWorkerPresentationTests
{
    [Fact]
    public void MainWindowWorkerLabels_UseVideoConcurrencyLanguage()
    {
        var xaml = File.ReadAllText(Path.Combine(FindSourceRoot(), "MainWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "MainWindow.cs"));

        Assert.Contains("视频并发", xaml);
        Assert.Contains("账号登录维护", xaml);
        Assert.Contains("设置 {snapshot.ConfiguredCapacity} · 生效 {snapshot.EffectiveCapacity}", code);
        Assert.DoesNotContain("正常模式 · 并发 3", xaml);
        Assert.DoesNotContain("Text=\"Worker\"", xaml);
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
