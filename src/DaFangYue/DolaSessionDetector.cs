using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 在 DOLA 页面上执行真实会话检测（依赖 WebView2）。
/// 该能力原位于 ApiServer，现抽离为共享静态类，供保活 / 登录检测等模块复用，避免重复实现。
/// 调用前确保 core 已导航到 dola.com 域。
/// </summary>
public static class DolaSessionDetector
{
    /// <summary>
    /// 单次真实会话检测：在 DOLA 页面执行脚本，解析 url/title/check 字段，返回真实检测结果。
    /// </summary>
    public static async Task<DolaSessionResult> CheckDolaSessionDeepAsync(CoreWebView2 core)
    {
        try
        {
            // 等待页面稳定：检查 readyState
            for (var i = 0; i < 10; i++)
            {
                var ready = (await core.ExecuteScriptAsync("document.readyState"))?.Trim().Trim('"');
                if (ready == "complete") break;
                await Task.Delay(500);
            }

            // 额外等待 SPA 渲染
            await Task.Delay(1500);

            var script = @"
(function() {
    var url = location.href || '';
    var title = document.title || '';
    var body = document.body;
    if (!body) return JSON.stringify({check:'Unknown', detail:'no body', url:url, title:title});
    var text = (body.innerText || body.textContent || '').replace(/\s+/g, ' ').trim();

    // ── Google OAuth / 验证页面检测 ──
    if (/accounts\.google\.com/i.test(url) || /signin\/oauth|challenge/i.test(url)) {
        if (/两步验证|2-step|verify|challenge|验证码|captcha/i.test(text))
            return JSON.stringify({check:'ManualRequired', detail:'google_2fa_or_captcha', url:url, title:title});
        return JSON.stringify({check:'ManualRequired', detail:'google_oauth', url:url, title:title});
    }

    // ── DOLA 域检查 ──
    if (!/dola\.com/i.test(url))
        return JSON.stringify({check:'Unknown', detail:'not_dola_domain:' + url.substring(0,80), url:url, title:title});

    // ── 可见元素检测 ──
    // DOLA 是 SPA；关闭后的登录弹窗可能仍留在 DOM 中。隐藏节点不能作为
    // 权威未登录证据，否则已登录账号会被保活线程误判为掉线。
    var visible = function(el) {
        if (!el || el.hidden || el.getAttribute('aria-hidden') === 'true') return false;
        var style = window.getComputedStyle(el);
        var rect = el.getBoundingClientRect();
        var opacity = parseFloat(style.opacity || '1');
        return rect.width > 1 && rect.height > 1
            && style.display !== 'none' && style.visibility !== 'hidden'
            && !Number.isNaN(opacity) && opacity > 0.01;
    };
    var anyVisible = function(selector) {
        return Array.from(document.querySelectorAll(selector)).some(visible);
    };

    // ── 登录按钮检测 ──
    var allButtons = Array.from(document.querySelectorAll('button, [role=button], a, div[class*=login], span[class*=login]')).filter(visible);
    var btnTexts = allButtons.map(function(el) {
        return (el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim();
    }).filter(function(t) { return t.length > 0 && t.length < 50; });

    var hasLoginButton = btnTexts.some(function(t) {
        return /^\s*登录\s*$|^\s*登陆\s*$|^Login$|^Log\s*in$|^Sign\s*in$/i.test(t);
    });
    var hasGoogleLoginButton = btnTexts.some(function(t) {
        return /Google.*登录|登录.*Google|Sign in with Google|Google\s*Login/i.test(t);
    });

    // ── 登录提示文案 ──
    var hasLoginPrompt = /登录以解锁|登录即代表|请输入手机号|使用.*Google.*登录/i.test(text);

    // ── 聊天输入框检测（已登录标志）──
    var hasChatInput = anyVisible('textarea[class*=chat], textarea[placeholder*=""输入""], .chat-input, [contenteditable=""true""][class*=chat], [role=""textbox""][class*=chat]');
    var hasTextarea = anyVisible('textarea');
    var hasContentEditable = anyVisible('[contenteditable=""true""]');
    var hasTextbox = anyVisible('[role=""textbox""]');

    // ── 用户头像/账号区域检测 ──
    var hasAvatar = anyVisible('img[class*=avatar], img[class*=Avatar], [class*=avatar][class*=user], [class*=UserAvatar], [class*=user-avatar]');
    var hasUserMenu = anyVisible('[class*=user-menu], [class*=UserMenu], [class*=account-menu]');

    // ── 视频生成入口检测 ──
    var hasGenerateButton = btnTexts.some(function(t) {
        return /生成|Generate|创建|Create/i.test(t);
    });

    // ── 综合判断 ──
    // Login UI is authoritative negative evidence.
    if (hasLoginButton || hasGoogleLoginButton || hasLoginPrompt) {
        return JSON.stringify({check:'LoggedOut', detail:'login_ui_visible:' + (hasGoogleLoginButton ? 'google' : 'standard'), url:url, title:title});
    }

    var isLoggedIn = false;
    var loggedReason = '';

    // A composer by itself is weak evidence: the logged-out DOLA shell can render it too.
    var hasStrongAccountEvidence = hasAvatar || hasUserMenu;
    var hasGenerationSurface = hasChatInput || hasTextarea || hasContentEditable || hasTextbox;
    if (hasStrongAccountEvidence && (hasGenerationSurface || hasGenerateButton)) {
        isLoggedIn = true;
        loggedReason = 'account_control+generation_surface';
    } else if (hasGenerationSurface && hasGenerateButton) {
        isLoggedIn = true;
        loggedReason = 'composer+generate_without_login_ui';
    } else if (hasStrongAccountEvidence) {
        return JSON.stringify({check:'SessionOnly', detail:'authenticated_account_control', url:url, title:title});
    }

    if (!isLoggedIn) {
        if (hasLoginButton || hasGoogleLoginButton || hasLoginPrompt) {
            return JSON.stringify({check:'LoggedOut', detail:'login_ui_visible:' + (hasGoogleLoginButton ? 'google' : 'standard'), url:url, title:title});
        }
        if (text.length < 50) {
            return JSON.stringify({check:'Unknown', detail:'page_too_empty:' + text.length, url:url, title:title});
        }
        return JSON.stringify({check:'Unknown', detail:'ambiguous:btns=' + btnTexts.length + ' text=' + text.length, url:url, title:title});
    }

    // 已登录：区分 session_alive vs session_only
    if (hasGenerationSurface || hasGenerateButton) {
        return JSON.stringify({check:'SessionAlive', detail:loggedReason + (hasGenerateButton ? '+generate' : ''), url:url, title:title});
    }
    return JSON.stringify({check:'SessionOnly', detail:loggedReason, url:url, title:title});
})()";
            var raw = (await core.ExecuteScriptAsync(script))?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return new DolaSessionResult(DolaSessionCheck.Unknown, "empty_script_result", "", "");

            // ExecuteScriptAsync 返回 JSON 字符串（可能带引号），需要反序列化
            var json = raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) ?? raw : raw;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var checkStr = root.GetProperty("check").GetString() ?? "Unknown";
            var detail = root.GetProperty("detail").GetString() ?? "";
            var pageUrl = root.GetProperty("url").GetString() ?? "";
            var pageTitle = root.GetProperty("title").GetString() ?? "";

            var check = Enum.TryParse<DolaSessionCheck>(checkStr, out var c) ? c : DolaSessionCheck.Unknown;
            return new DolaSessionResult(check, detail, pageUrl, pageTitle);
        }
        catch (Exception ex)
        {
            return new DolaSessionResult(DolaSessionCheck.Unknown, $"exception: {ex.Message}", "", "");
        }
    }

    /// <summary>
    /// 多次采样稳定检测：避免 SPA 刚恢复时短暂显示登录按钮造成误判。
    /// 已登录样本即可确认在线；未登录需达到 requiredLoggedOutConfirmations 次确认。
    /// </summary>
    public static async Task<DolaSessionResult> CheckDolaSessionStableAsync(CoreWebView2 core)
    {
        const int attempts = 4;
        const int requiredPositiveConfirmations = 3;
        const int requiredLoggedOutConfirmations = 3;
        var observations = new List<bool?>();
        DolaSessionResult? lastResult = null;
        DolaSessionResult? lastPositive = null;
        DolaSessionResult? lastLoggedOut = null;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var result = await CheckDolaSessionDeepAsync(core);
            lastResult = result;
            var observation = result.Check switch
            {
                DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly => true,
                DolaSessionCheck.LoggedOut or DolaSessionCheck.Dead => false,
                _ => (bool?)null
            };
            observations.Add(observation);
            if (observation == true) lastPositive = result;
            if (observation == false) lastLoggedOut = result;

            if (observations.Count(sample => sample == true) >= requiredPositiveConfirmations && lastPositive != null)
                return lastPositive;
            if (observations.Count(sample => sample == false) >= requiredLoggedOutConfirmations && lastLoggedOut != null)
                return lastLoggedOut;
            if (result.Check == DolaSessionCheck.ManualRequired) return result;

            if (attempt < attempts) await Task.Delay(1500);
        }

        return new DolaSessionResult(
            DolaSessionCheck.Unknown,
            $"unstable_session_observations:{string.Join(',', observations.Select(x => x?.ToString() ?? "unknown"))};last={lastResult?.Detail}",
            lastResult?.PageUrl ?? "",
            lastResult?.PageTitle ?? "");
    }
}
