using System;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

public static class BrowserMediaSilencer
{
	public const string PauseMediaScript = """
		(function(){
		  try {
		    document.querySelectorAll('video,audio').forEach(function(el){
		      try {
		        el.pause();
		        el.muted = true;
		        el.autoplay = false;
		      } catch (_) {}
		    });
		  } catch (_) {}
		  return true;
		})()
		""";

	public static async Task PauseAndMuteAsync(CoreWebView2? core, string context = "")
	{
		if (core == null) return;
		try
		{
			core.IsMuted = true;
			await core.ExecuteScriptAsync(PauseMediaScript);
		}
		catch (Exception ex) when (WebView2AccessPolicy.IsTransientAccessException(ex))
		{
			App.LogMessage("BrowserMedia.Pause.Stale", $"{context}: {ex.Message}");
		}
		catch (Exception ex)
		{
			App.LogException($"BrowserMedia.Pause {context}", ex);
		}
	}

	public static void TrySetMuted(CoreWebView2? core, bool muted, string context = "")
	{
		if (core == null) return;
		try
		{
			core.IsMuted = muted;
		}
		catch (Exception ex) when (WebView2AccessPolicy.IsTransientAccessException(ex))
		{
			App.LogMessage("BrowserMedia.Mute.Stale", $"{context}: {ex.Message}");
		}
		catch (Exception ex)
		{
			App.LogException($"BrowserMedia.Mute {context}", ex);
		}
	}
}
