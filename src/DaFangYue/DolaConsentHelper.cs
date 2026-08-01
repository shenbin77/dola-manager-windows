using Microsoft.Web.WebView2.Core;
using System;
using System.Threading.Tasks;

namespace DaFangYue;

/// <summary>
/// 共享能力：消除 DOLA 网站自身的 consent / cookie 覆盖层。
/// - 合成点击（node.click()），与生成流现有 clickByText 语义一致，不依赖坐标/CDP。
/// - 扩展按钮文案与选择器兜底，覆盖常见 DOLA/ByteDance consent 文案（含带后缀变体）。
/// - 全程异常只记录、返回 false，绝不抛出中断主流程。
/// - 登录流复用本方法做通用 consent 预消除；生成流在填词前 / 提交前 / 监听等待阶段周期调用。
/// - 安全约束：绝不触碰“登录以解锁/解锁更多功能”类弹窗（避免绕过 Google 图标识别、误入 LINE CAPTCHA）；
///   弱关闭词（关闭/Close/OK/确定）仅在确认 consent 容器内生效，全局回退只用强接受词。
/// </summary>
public static class DolaConsentHelper
{
	// 测试缝：注入假的脚本执行器；生产默认走真实 CoreWebView2.ExecuteScriptAsync。
	// 设为 public 以便 tests/DaFangYue.Tests 在无 WebView2 Runtime 环境下可注入返回值做单元验证。
	public static Func<CoreWebView2?, string, Task<string?>>? ScriptExecutor { get; set; }

	private const string DismissScript = @"
(function() {
  try {
    const vis = el => { if (!el) return false; const r = el.getBoundingClientRect(); const s = window.getComputedStyle(el); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none' && s.pointerEvents !== 'none'; };
    const loginUnlockRe = /登录以解锁|解锁更多功能|sign in to unlock/i;
    // 强接受词：包含匹配，提升 DOLA 改版带后缀文案的召回（接受全部 Cookie / Accept All Cookies 等）
    const acceptRe = /(接受全部|全部接受|接受并继续|接受cookie|允许|同意并继续|我同意|同意并使用|同意并开始|接受|我知道了|我知道|知道了|agree|accept all|accept|allow|allow all|i agree|i understand|continue|got it)/i;
    // 弱关闭词：仅锚定精确，且只在确认 consent 容器内使用，避免误关“登录以解锁”弹窗
    const closeRe = /^(关闭|Close|OK|确定|X)$/i;
    // 兜底拒绝词：包含匹配
    const fallbackRe = /(拒绝非必要|拒绝可选|仅使用必要|仅必要的cookie|reject non-essential|reject|decline)/i;
    const containers = Array.from(document.querySelectorAll('[role=dialog],[class*=consent],[class*=cookie],[class*=dialog],[class*=modal],[class*=popup],.cookie-banner,.semi-modal')).filter(vis).filter(c => !loginUnlockRe.test((c.innerText||c.textContent||'')));
    const allBtns = Array.from(document.querySelectorAll('button,[role=button],a,input[type=button],input[type=submit]')).filter(vis);
    const within = cont => Array.from(cont.querySelectorAll('button,[role=button],a,input[type=button],input[type=submit]')).filter(vis);
    const matchInContainer = btns => btns.find(b => { const t = (b.innerText||b.textContent||b.value||b.getAttribute('aria-label')||'').trim(); return acceptRe.test(t); }) || btns.find(b => { const t = (b.innerText||b.textContent||b.value||b.getAttribute('aria-label')||'').trim(); return closeRe.test(t); }) || btns.find(b => { const t = (b.innerText||b.textContent||b.value||b.getAttribute('aria-label')||'').trim(); return fallbackRe.test(t); });
    const matchGlobal = btns => btns.find(b => { const t = (b.innerText||b.textContent||b.value||b.getAttribute('aria-label')||'').trim(); return acceptRe.test(t); }) || btns.find(b => { const t = (b.innerText||b.textContent||b.value||b.getAttribute('aria-label')||'').trim(); return fallbackRe.test(t); });
    let clicked = null;
    for (const c of containers) { const b = matchInContainer(within(c)); if (b) { clicked = b; break; } }
    if (!clicked) clicked = matchGlobal(allBtns);
    if (clicked) { const t = (clicked.innerText||clicked.textContent||clicked.getAttribute('aria-label')||'').trim().slice(0,40); clicked.click(); return 'DISMISSED:' + t; }
    return 'NONE:' + containers.length + ':' + allBtns.length;
  } catch (e) { return 'ERROR:' + String(e); }
})();";

	/// <summary>
	/// 尝试消除当前页面上的 DOLA consent / cookie 覆盖层。
	/// </summary>
	/// <param name="cwv">目标 CoreWebView2 实例（可为 null，此时直接返回 false，除非注入了 ScriptExecutor 供测试）。</param>
	/// <returns>若消除了任意覆盖层返回 true；否则 false。</returns>
	public static async Task<bool> TryDismissConsentAsync(CoreWebView2? cwv)
	{
		try
		{
			string? raw;
			if (ScriptExecutor is not null)
				raw = await ScriptExecutor(cwv, DismissScript);
			else if (cwv is null)
				return false;
			else
				raw = await cwv.ExecuteScriptAsync(DismissScript);

			var result = (raw ?? string.Empty).Trim().Trim('"');
			if (result.StartsWith("DISMISSED:", StringComparison.Ordinal))
			{
				App.LogMessage("Consent.TryDismiss", "已消除 DOLA consent/cookie 覆盖层: " + result);
				return true;
			}
			if (result.StartsWith("ERROR:", StringComparison.Ordinal))
			{
				App.LogException("Consent.TryDismiss", new Exception(result));
				return false;
			}
			if (result.StartsWith("NONE", StringComparison.Ordinal))
			{
				App.LogMessage("Consent.TryDismiss", "未发现可消除的 consent 覆盖层（候选容器=" + result + "）");
			}
			return false;
		}
		catch (Exception ex)
		{
			App.LogException("Consent.TryDismiss", ex);
			return false;
		}
	}
}
