using System;
using System.IO;

namespace DaFangYue;

public static class WebView2RuntimePathPolicy
{
    public static string GetPreviewUserDataFolder(string appDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(appDataDirectory))
            throw new ArgumentException("App data directory is required.", nameof(appDataDirectory));

        return Path.Combine(appDataDirectory, "WebView2", "Preview");
    }
}
