using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public sealed class V2310FeatureClosureTests
{
    [Fact]
    public void DolaBlobWatermark_UsesDolaProfileFromPlatformHint()
    {
        var filter = WatermarkRemover.BuildDelogoFilter(1280, 720, "blob:https://www.dola.com/id", "Dola");

        Assert.Equal("delogo=x=1049:y=657:w=230:h=50:show=0", filter);
    }

    [Theory]
    [InlineData("https://www.dola.com/video/file.mp4?lr=unwatermarked")]
    [InlineData("https://v16-dola.dola.com/video/file.mp4?watermark=0")]
    [InlineData("https://www.dola.com/video/file.mp4?wm=0")]
    public void DolaQueryFlags_AreNotTrustedAsPixelCleanEvidence(string url)
    {
        Assert.False(WatermarkRemover.IsKnownUnwatermarkedUrl(url));
    }

    [Fact]
    public void SessionDetector_IgnoresHiddenLoginDomAndRequiresVisiblePositiveEvidence()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "DolaSessionDetector.cs"));

        Assert.Contains(".filter(visible)", source);
        Assert.Contains("var anyVisible", source);
        Assert.Contains("var hasChatInput = anyVisible", source);
        Assert.Contains("var hasAvatar = anyVisible", source);
        Assert.Contains("el.getAttribute('aria-hidden') === 'true'", source);
    }

    [Fact]
    public void SensitiveLogs_RemoveEntireSignedUrlQuery()
    {
        var safe = SensitiveLogPolicy.Redact("download https://cdn.example/video.mp4?msToken=secret&a_bogus=also-secret");

        Assert.Equal("download https://cdn.example/video.mp4?[REDACTED_QUERY]", safe);
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var candidate = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(candidate, "DaFangYue", "DolaSessionDetector.cs")))
                return candidate;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Unable to locate source root.");
    }
}
