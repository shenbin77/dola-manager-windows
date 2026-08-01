using System;
using System.Runtime.InteropServices;

namespace DaFangYue;

public static class WebView2AccessPolicy
{
	public static bool IsTransientAccessException(Exception ex)
	{
		if (ex is ObjectDisposedException)
			return true;

		if (ex is COMException com && unchecked((uint)com.HResult) == 0x8000000E)
			return true;

		if (ex is COMException invalidState && unchecked((uint)invalidState.HResult) == 0x8007139F)
			return true;

		if (ex is InvalidOperationException)
		{
			var message = ex.Message ?? "";
			return message.Contains("WebView control is no longer valid", StringComparison.OrdinalIgnoreCase)
				|| message.Contains("browser process crashed", StringComparison.OrdinalIgnoreCase)
				|| message.Contains("CoreWebView2", StringComparison.OrdinalIgnoreCase);
		}

		return false;
	}
}
