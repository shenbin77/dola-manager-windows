using Xunit;

namespace DaFangYue.Tests;

public class MediaResponsePolicyTests
{
    [Theory]
    [InlineData("https://cdn.example.com/result/clip.mp4", "application/octet-stream")]
    [InlineData("https://cdn.example.com/result/play.m3u8", "application/vnd.apple.mpegurl")]
    [InlineData("https://cdn.example.com/result/opaque?id=1", "video/mp4")]
    [InlineData("https://v3-dola.example.com/video_gen/result?id=1", "application/octet-stream")]
    public void IsVideoCandidate_AcceptsVideoEvidence(string url, string contentType)
        => Assert.True(MediaResponsePolicy.IsVideoCandidate(url, contentType));

    [Theory]
    [InlineData("https://www.dola.com/chat/123", "text/html")]
    [InlineData("https://cdn.example.com/image.webp", "image/webp")]
    [InlineData("https://p16-flow-image-sign.ibyteimg.com/tos-mya-i/rc_vlm/foo~tplv-0es2k971ck-image-qvalue.png?x=1", "video/mp4")]
    [InlineData("https://cdn.example.com/render/result.png?mime_type=video_mp4", "video/mp4")]
    [InlineData("https://cdn.example.com/app.js", "application/javascript")]
    [InlineData("blob:https://www.dola.com/123", "video/mp4")]
    [InlineData("https://www.dola.com/samantha/video/get_play_info?version_code=20800&mime_type=video", "application/json")]
    [InlineData("https://www.doubao.com/samantha/media/get_play_info?aid=497858&format=mp4", "video/mp4")]
    public void IsVideoCandidate_RejectsNonRecoverableOrNonVideoResources(string url, string contentType)
        => Assert.False(MediaResponsePolicy.IsVideoCandidate(url, contentType));
}
