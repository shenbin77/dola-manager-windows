using System;

namespace DaFangYue;

public static class MediaResponsePolicy
{
    public static bool IsVideoCandidate(string? url, string? contentType)
    {
        if (string.IsNullOrWhiteSpace(url)
            || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            return false;

        var path = parsed.AbsolutePath;
        if ((parsed.Host.EndsWith("dola.com", StringComparison.OrdinalIgnoreCase)
                || parsed.Host.EndsWith("doubao.com", StringComparison.OrdinalIgnoreCase))
            && path.StartsWith("/chat", StringComparison.OrdinalIgnoreCase))
            return false;

        if (IsPlatformPlayInfoEndpoint(parsed))
            return false;

        if (IsKnownImageResource(parsed, contentType))
            return false;

        if (!string.IsNullOrWhiteSpace(contentType)
            && contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            return true;

        return path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            || url.Contains("mime_type=video", StringComparison.OrdinalIgnoreCase)
            || url.Contains("video_mp4", StringComparison.OrdinalIgnoreCase)
            || url.Contains("format=mp4", StringComparison.OrdinalIgnoreCase)
            || url.Contains("video_gen", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsKnownImageResource(Uri parsed, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType)
            && contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            return true;

        var absolute = parsed.AbsoluteUri;
        var path = parsed.AbsolutePath;
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".avif", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
            || parsed.Host.Contains("flow-image", StringComparison.OrdinalIgnoreCase)
            || absolute.Contains("image-qvalue", StringComparison.OrdinalIgnoreCase)
            || absolute.Contains("tplv-", StringComparison.OrdinalIgnoreCase) && absolute.Contains("-image", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPlatformPlayInfoEndpoint(Uri parsed)
    {
        if (!parsed.Host.EndsWith("dola.com", StringComparison.OrdinalIgnoreCase)
            && !parsed.Host.EndsWith("doubao.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var path = parsed.AbsolutePath;
        return path.EndsWith("/samantha/video/get_play_info", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/samantha/media/get_play_info", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/get_play_info", StringComparison.OrdinalIgnoreCase);
    }
}
