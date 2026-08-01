using System;
using System.Text.Json;

namespace DaFangYue;

public static class MediaPreviewPolicy
{
	public static bool CanPreview(MediaItem? item) =>
		item != null
		&& string.Equals(item.Type, "视频", StringComparison.OrdinalIgnoreCase)
		&& (
			(!string.IsNullOrWhiteSpace(item.LocalPath) && System.IO.File.Exists(item.LocalPath))
			|| (!string.IsNullOrWhiteSpace(item.Url) && item.Url.TrimStart().StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
			|| (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri)
				&& (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
		);

	public static string GetPreviewUrl(MediaItem item)
	{
		if (!string.IsNullOrWhiteSpace(item.LocalPath) && System.IO.File.Exists(item.LocalPath))
			return new Uri(item.LocalPath).AbsoluteUri;
		return item.Url ?? "";
	}

	public static string BuildHtml(string mediaUrl)
	{
		var safeUrl = JsonSerializer.Serialize(mediaUrl ?? "");
		return $$"""
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>
html,body{margin:0;width:100%;height:100%;background:#05070b;color:#e5e7eb;font-family:"Microsoft YaHei",sans-serif;overflow:hidden}
main{display:flex;align-items:center;justify-content:center;width:100%;height:100%}
video{width:100%;height:100%;object-fit:contain;background:#05070b}
.hint{position:absolute;left:16px;right:16px;bottom:16px;padding:10px 12px;border-radius:8px;background:rgba(15,23,42,.86);color:#dbeafe;font-size:12px;line-height:1.5;display:none}
.hint.visible{display:block}
</style>
</head>
<body>
<main><video id="preview" controls autoplay playsinline preload="metadata"></video><div id="hint" class="hint"></div></main>
<script>
const video=document.getElementById('preview');
const hint=document.getElementById('hint');
const mediaUrl={{safeUrl}};
let decodeWarningSent=false;
const send=(type,detail='')=>{
  try{window.chrome.webview.postMessage({type,detail});}catch(_){ }
};
const totalVideoFrames=()=>{
  try {
    if (video.getVideoPlaybackQuality) return video.getVideoPlaybackQuality().totalVideoFrames || 0;
    return video.webkitDecodedFrameCount || 0;
  } catch (_) {
    return 0;
  }
};
const showDecodeHint=()=>{
  if (decodeWarningSent) return;
  decodeWarningSent=true;
  hint.textContent='检测到音频在播放，但视频帧没有解码。该视频可能是 HEVC/H.265 编码，当前 WebView2 无法显示画面；请下载后用本机播放器查看。';
  hint.className='hint visible';
  send('preview-decode-warning');
};
video.addEventListener('loadedmetadata',()=>send('preview-ready'));
video.addEventListener('playing',()=>{
  send('preview-playing');
  window.setTimeout(()=>{
    if (!video.paused && video.currentTime > 1 && video.videoWidth > 0 && totalVideoFrames() === 0) showDecodeHint();
  },3500);
});
video.addEventListener('timeupdate',()=>{
  if (!video.paused && video.currentTime > 4 && video.videoWidth > 0 && totalVideoFrames() === 0) showDecodeHint();
});
video.addEventListener('error',()=>send('preview-error',String(video.error?.message||video.error?.code||'media error')));
video.src=mediaUrl;
</script>
</body>
</html>
""";
	}
}
