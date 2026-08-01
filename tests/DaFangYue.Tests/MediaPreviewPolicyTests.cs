using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class MediaPreviewPolicyTests
{
    [Fact]
    public void CanPreview_RequiresHttpVideo()
    {
        Assert.True(MediaPreviewPolicy.CanPreview(new MediaItem
        {
            Type = "视频",
            Url = "https://v19-dola.dola.com/video.mp4?token=abc"
        }));
        Assert.True(MediaPreviewPolicy.CanPreview(new MediaItem { Type = "视频", Url = "blob:https://www.dola.com/123" }));
        Assert.False(MediaPreviewPolicy.CanPreview(new MediaItem { Type = "图片", Url = "https://example.com/a.png" }));
        Assert.False(MediaPreviewPolicy.CanPreview(new MediaItem { Type = "视频", Url = "C:\\temp\\a.mp4" }));
        Assert.False(MediaPreviewPolicy.CanPreview(new MediaItem { Type = "视频", Url = "" }));
    }

    [Fact]
    public void BuildHtml_UsesControlsAndEscapesUntrustedUrl()
    {
        const string url = "https://example.com/video.mp4?x='</script><script>alert(1)</script>";

        var html = MediaPreviewPolicy.BuildHtml(url);

        Assert.Contains("<video", html);
        Assert.Contains("controls", html);
        Assert.Contains("preview-ready", html);
        Assert.Contains("preview-decode-warning", html);
        Assert.Contains("HEVC/H.265", html);
        Assert.Contains("preview-error", html);
        Assert.DoesNotContain("</script><script>alert(1)</script>", html);
    }
}
