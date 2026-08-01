using System;

namespace DaFangYue;

/// <summary>
/// DOLA 会话检测结果枚举，与页面真实检测脚本返回的 check 字段对齐。
/// 枚举值从 0 起算：0=Unknown（未检测/无法判定）/ 1=SessionAlive（已登录，可生成）/
/// 2=SessionOnly（已登录，无密码）/ 3=LoggedOut（未登录，有密码→可重登）/
/// 4=Dead（未登录，无密码）/ 5=ManualRequired（验证码/两步验证拦截）。
/// </summary>
public enum DolaSessionCheck
{
    Unknown,
    SessionAlive,
    SessionOnly,
    LoggedOut,
    Dead,
    ManualRequired
}

/// <summary>
/// 单次真实页面会话检测的结果。
/// </summary>
public record DolaSessionResult(DolaSessionCheck Check, string Detail, string PageUrl, string PageTitle);

/// <summary>
/// 会话登录真值解析（纯函数，不依赖 WebView2 / UI，便于单元测试）。
/// 输入真实页面检测结果 <see cref="DolaSessionResult"/>，输出 (isLoggedIn, loginState)。
/// </summary>
public static class DolaSessionLoginResolver
{
    /// <summary>
    /// 将真实页面检测结果解析为登录真值与对应的 <see cref="AccountLoginState"/>。
    /// </summary>
    /// <param name="result">真实页面检测结果（来自 <see cref="DolaSessionDetector"/>）。</param>
    /// <returns>
    /// SessionAlive / SessionOnly → (true, LoggedIn)；
    /// LoggedOut / Dead → (false, LoggedOut)；
    /// ManualRequired / Unknown（以及 null）→ (false, Unknown)。
    /// </returns>
    public static (bool isLoggedIn, AccountLoginState loginState) ResolveLogin(DolaSessionResult? result)
    {
        if (result == null) return (false, AccountLoginState.Unknown);

        return result.Check switch
        {
            DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly => (true, AccountLoginState.LoggedIn),
            DolaSessionCheck.LoggedOut or DolaSessionCheck.Dead => (false, AccountLoginState.LoggedOut),
            _ => (false, AccountLoginState.Unknown)
        };
    }
}
