using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 视频时长请求修正器 - 基于浏览器插件原理实现
/// </summary>
public class DurationForcer
{
    private bool _isEnabled = false;
    private string _targetDuration = GenerationSpec.DefaultDuration;
    private string _targetRatio = GenerationSpec.DefaultRatio;
    private bool _hasExplicitTarget;
    
    /// <summary>
    /// 是否启用15秒强制
    /// </summary>
    public bool IsEnabled 
    { 
        get => _isEnabled;
        set
        {
            _isEnabled = value;
            App.LogMessage("DurationForcer", value ? $"✅ 时长修正已启用：{TargetDuration}s" : "❌ 时长修正已禁用");
        }
    }

    public string TargetDuration
    {
        get => _targetDuration;
        set
        {
            _targetDuration = GenerationSpec.TryNormalizeDuration(value, out var normalized)
                ? normalized
                : GenerationSpec.DefaultDuration;
            _hasExplicitTarget = true;
        }
    }

    public string TargetRatio
    {
        get => _targetRatio;
        set
        {
            _targetRatio = GenerationSpec.TryNormalizeRatio(value, out var normalized)
                ? normalized
                : GenerationSpec.DefaultRatio;
            _hasExplicitTarget = true;
        }
    }

    public bool ShouldPatchRequests => _isEnabled || _hasExplicitTarget;

    public static string ResolveEffectiveDuration(string duration, bool force15Seconds)
    {
        if (force15Seconds) return "15";
        return NormalizeDuration(duration);
    }

    public static string GetToggleLabel(bool isEnabled) => isEnabled ? "15秒 开" : "15秒 关";

    public static bool IsGenerationSubmitRequest(string? uri, string? method)
    {
        if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (!uri.Contains("doubao.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Contains("dola.com", StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.Contains("/chat/completion", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("/im/chain/single", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("generate", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 注入时长修正脚本到WebView2
    /// </summary>
    public async Task InjectScriptAsync(CoreWebView2 webView)
    {
        if (!_isEnabled) return;

        var targetDuration = JsonSerializer.Serialize(TargetDuration);
        var targetDurationInt = int.TryParse(TargetDuration, out var parsedTarget) ? parsedTarget : 15;
        var script = @"
(function forceDolaDuration15() {
  const targetDuration = __TARGET_DURATION__;
  const targetDurationNumber = __TARGET_DURATION_NUMBER__;
  window.__DOLA_FORCE_DURATION_TARGET__ = targetDuration;
  if (window.__DOLA_FORCE_DURATION_INSTALLED__) return;
  window.__DOLA_FORCE_DURATION_INSTALLED__ = true;
  const durationOption = { show_name: targetDuration + 's', value: targetDuration, is_default: true, sub_display: '' };

  function forceSkillPack(json) {
    const activeTarget = window.__DOLA_FORCE_DURATION_TARGET__ || targetDuration;
    const meta = json && json.data && json.data.video_generation && json.data.video_generation.meta;
    if (!meta) return json;
    const option = Array.isArray(meta.option_list) && meta.option_list.find((item) => item && item.value === 'duration');
    if (option) option.options = [{ show_name: activeTarget + 's', value: activeTarget, is_default: true, sub_display: '' }];
    if (meta.model_capability && typeof meta.model_capability === 'object') {
      for (const capability of Object.values(meta.model_capability)) {
        if (capability && Array.isArray(capability.supported_durations)) {
          capability.supported_durations = [activeTarget];
        }
      }
    }
    return json;
  }

  function forceActionBar(value, seen = new Set()) {
    if (!value || typeof value !== 'object' || seen.has(value)) return false;
    const activeTarget = window.__DOLA_FORCE_DURATION_TARGET__ || targetDuration;
    seen.add(value);
    let changed = false;
    if (Array.isArray(value)) {
      for (const item of value) changed = forceActionBar(item, seen) || changed;
      return changed;
    }
    // 匹配时长选项：中文、英文、以及可能的变体
    var isDurationLabel = value.label === '时长' || value.label === '鏃堕暱' || 
                          value.label === 'Duration' || value.label === 'duration' ||
                          value.label === '视频时长' || value.label === 'Video Duration' ||
                          value.option_key === 'duration' || value.option_key === 'time_duration';
    if (isDurationLabel && Array.isArray(value.option_list)) {
      value.option_list = [{ id: 1, display_text: activeTarget + 's', message_text: '', option_key: activeTarget }];
      changed = true;
    }
    for (const key of Object.keys(value)) {
      const child = value[key];
      if (typeof child === 'string' && (child.includes('时长') || child.includes('鏃堕暱'))) {
        try {
          const parsed = JSON.parse(child);
          if (forceActionBar(parsed)) {
            value[key] = JSON.stringify(parsed);
            changed = true;
          }
        } catch (_) {}
      } else {
        changed = forceActionBar(child, seen) || changed;
      }
    }
    return changed;
  }

  function forceDurationPayload(value, seen = new Set()) {
    if (!value || typeof value !== 'object' || seen.has(value)) return false;
    const activeTarget = window.__DOLA_FORCE_DURATION_TARGET__ || targetDuration;
    const activeTargetNumber = Number(activeTarget) || targetDurationNumber;
    seen.add(value);
    let changed = false;
    if (Array.isArray(value)) {
      for (const item of value) changed = forceDurationPayload(item, seen) || changed;
      return changed;
    }
    for (const key of Object.keys(value)) {
      const child = value[key];
      if (/duration|time_duration|video_duration|requested_clip_seconds|clip_seconds/i.test(key) && (child === '15' || child === 15 || child === '10' || child === 10 || child === '8' || child === 8 || child === '5' || child === 5 || child === '15s' || child === '10s' || child === '8s' || child === '5s')) {
        value[key] = typeof child === 'number' ? activeTargetNumber : activeTarget;
        changed = true;
      } else if (typeof child === 'string') {
        const trimmed = child.trim();
        if (trimmed.startsWith('{') || trimmed.startsWith('[')) {
          try {
            const parsed = JSON.parse(child);
            if (forceDurationPayload(parsed)) {
              value[key] = JSON.stringify(parsed);
              changed = true;
            }
          } catch (_) {}
        }
      } else if (child && typeof child === 'object') {
        changed = forceDurationPayload(child, seen) || changed;
      }
    }
    return changed;
  }

  async function patchedResponse(response, patcher) {
    try {
      const text = await response.clone().text();
      const json = JSON.parse(text);
      patcher(json);
      return new Response(JSON.stringify(json), {
        status: response.status,
        statusText: response.statusText,
        headers: response.headers,
      });
    } catch (_) {
      return response;
    }
  }

  const originalFetch = window.fetch;
  window.fetch = async function patchedFetch(input, init) {
    const url = typeof input === 'string' ? input : (input && input.url) || '';
    let nextInput = input;
    let nextInit = init;

    if (url.includes('/chat/completion') && init && typeof init.body === 'string') {
      try {
        const body = JSON.parse(init.body);
        if (forceDurationPayload(body)) {
          nextInit = { ...init, body: JSON.stringify(body) };
          console.info('[DOLA duration] patched chat/completion duration to ' + (window.__DOLA_FORCE_DURATION_TARGET__ || targetDuration) + 's');
        }
      } catch (_) {}
    }

    const response = await originalFetch.call(this, nextInput, nextInit);
    if (url.includes('/samantha/skill/pack')) {
      console.info('[DOLA 15s] patched skill/pack response');
      return patchedResponse(response, forceSkillPack);
    }
    if (url.includes('/alice/slot/action_bar_v3/get_item_conf')) {
      console.info('[DOLA 15s] patched action_bar response');
      return patchedResponse(response, forceActionBar);
    }
    return response;
  };
  
  console.log('%c[DOLA duration] 时长修正已激活: ' + targetDuration + 's', 'color: #10b981; font-size: 14px; font-weight: bold');
})();
".Replace("__TARGET_DURATION__", targetDuration, StringComparison.Ordinal)
 .Replace("__TARGET_DURATION_NUMBER__", targetDurationInt.ToString(), StringComparison.Ordinal);

        await webView.ExecuteScriptAsync(script);
        App.LogMessage("DurationForcer", $"✅ 时长修正脚本已注入：{TargetDuration}s");
    }

    /// <summary>
    /// 修改请求体中的时长参数
    /// </summary>
    public string PatchRequestBody(string body)
    {
        if (!ShouldPatchRequests) return body;

        try
        {
            var json = JsonNode.Parse(body);
            if (json == null) return body;

            var patchedDuration = PatchDurationNode(json);
            var patchedRatio = PatchRatioNode(json);
            if (patchedDuration || patchedRatio)
            {
                App.LogMessage("DurationForcer", patchedRatio
                    ? $"🔄 请求体已修改为{TargetDuration}秒、{TargetRatio}"
                    : $"🔄 请求体时长已修改为{TargetDuration}秒");
                return json.ToJsonString();
            }
        }
        catch (Exception ex)
        {
            App.LogException("DurationForcer.PatchRequestBody", ex);
        }

        return body;
    }

    private bool PatchDurationNode(JsonNode node)
    {
        bool changed = false;
        
        if (node is JsonObject obj)
        {
            foreach (var kv in obj.ToList())
            {
                if (IsDurationKey(kv.Key))
                {
                    if (kv.Value is JsonValue val)
                    {
                        if (val.TryGetValue<int>(out var intValue)
                            && IsPatchableDuration(intValue.ToString()))
                        {
                            var targetInt = int.TryParse(TargetDuration, out var parsed) ? parsed : 15;
                            if (intValue != targetInt)
                            {
                                obj[kv.Key] = targetInt;
                                changed = true;
                            }
                        }
                        else if (val.TryGetValue<string>(out var str)
                            && IsPatchableDuration(str))
                        {
                            var replacement = TargetDuration;
                            if (!string.Equals(str, replacement, StringComparison.Ordinal))
                            {
                                obj[kv.Key] = replacement;
                                changed = true;
                            }
                        }
                    }
                }
                else if (kv.Value is JsonNode childNode)
                {
                    if (childNode is JsonValue value && TryPatchJsonString(value, out var patchedJson))
                    {
                        obj[kv.Key] = patchedJson;
                        changed = true;
                    }
                    else
                    {
                        changed = PatchDurationNode(childNode) || changed;
                    }
                }
            }
        }
        else if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++)
            {
                var item = arr[i];
                if (item != null)
                {
                    if (item is JsonValue value && TryPatchJsonString(value, out var patchedJson))
                    {
                        arr[i] = patchedJson;
                        changed = true;
                    }
                    else
                    {
                        changed = PatchDurationNode(item) || changed;
                    }
                }
            }
        }

        return changed;
    }

    private bool TryPatchJsonString(JsonValue value, out string patchedJson)
    {
        patchedJson = "";
        if (!value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("{", StringComparison.Ordinal) && !trimmed.StartsWith("[", StringComparison.Ordinal))
            return false;

        try
        {
            var nested = JsonNode.Parse(text);
            if (nested == null || !PatchDurationNode(nested))
                return false;

            patchedJson = nested.ToJsonString();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDurationKey(string key)
    {
        return key.Contains("duration", StringComparison.OrdinalIgnoreCase)
            || key.Contains("time_duration", StringComparison.OrdinalIgnoreCase)
            || key.Contains("video_duration", StringComparison.OrdinalIgnoreCase)
            || key.Contains("requested_clip_seconds", StringComparison.OrdinalIgnoreCase)
            || key.Contains("clip_seconds", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDuration(string? duration)
    {
        var text = string.IsNullOrWhiteSpace(duration) ? GenerationSpec.DefaultDuration : duration.Trim();
        return text.EndsWith("s", StringComparison.OrdinalIgnoreCase)
            ? text[..^1]
            : text;
    }

    private static string NormalizeRatio(string? ratio)
    {
        var text = string.IsNullOrWhiteSpace(ratio) ? GenerationSpec.DefaultRatio : ratio.Trim();
        return text.Replace("：", ":", StringComparison.Ordinal);
    }

    private static bool IsPatchableDuration(string? value)
    {
        var normalized = NormalizeDuration(value);
        return normalized is "5" or "8" or "10" or "15";
    }

    private bool PatchRatioNode(JsonNode node)
    {
        bool changed = false;
        var targetRatio = TargetRatio;

        if (node is JsonObject obj)
        {
            foreach (var kv in obj.ToList())
            {
                if (IsRatioKey(kv.Key))
                {
                    if (kv.Value is JsonValue val
                        && val.TryGetValue<string>(out var str)
                        && IsKnownRatio(str))
                    {
                        if (!string.Equals(NormalizeRatio(str), targetRatio, StringComparison.Ordinal))
                        {
                            obj[kv.Key] = targetRatio;
                            changed = true;
                        }
                    }
                }
                else if (kv.Value is JsonNode childNode)
                {
                    if (childNode is JsonValue value && TryPatchRatioJsonString(value, out var patchedJson))
                    {
                        obj[kv.Key] = patchedJson;
                        changed = true;
                    }
                    else
                    {
                        changed = PatchRatioNode(childNode) || changed;
                    }
                }
            }
        }
        else if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++)
            {
                var item = arr[i];
                if (item == null) continue;
                if (item is JsonValue value && TryPatchRatioJsonString(value, out var patchedJson))
                {
                    arr[i] = patchedJson;
                    changed = true;
                }
                else
                {
                    changed = PatchRatioNode(item) || changed;
                }
            }
        }

        return changed;
    }

    private bool TryPatchRatioJsonString(JsonValue value, out string patchedJson)
    {
        patchedJson = "";
        if (!value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("{", StringComparison.Ordinal) && !trimmed.StartsWith("[", StringComparison.Ordinal))
            return false;

        try
        {
            var nested = JsonNode.Parse(text);
            if (nested == null || !PatchRatioNode(nested))
                return false;

            patchedJson = nested.ToJsonString();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRatioKey(string key)
    {
        return key.Contains("ratio", StringComparison.OrdinalIgnoreCase)
            || key.Contains("aspect_ratio", StringComparison.OrdinalIgnoreCase)
            || key.Contains("aspectRatio", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsKnownRatio(string value)
    {
        var normalized = NormalizeRatio(value);
        return normalized is "9:16" or "16:9" or "1:1" or "3:4" or "4:3" or "21:9";
    }
}
