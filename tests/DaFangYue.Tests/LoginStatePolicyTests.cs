using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster B 回归：LoginStatePolicy.IsTransientLoggedOut(LoginStateContext)。
/// 重点验证「时间窗 + 连续失败次数 + FleetSuppress」组合判定，根治 youngkstsd 集体误报掉线。
/// </summary>
public class LoginStatePolicyTests
{
    private static LoginStatePolicy.LoginStateContext Ctx(bool hadPrevious, bool wasOnline, bool detectedOnline,
        int failures, int windowSec, int elapsedSec, bool fleetSuppress)
        => new LoginStatePolicy.LoginStateContext
        {
            HadPrevious = hadPrevious,
            WasOnline = wasOnline,
            DetectedOnline = detectedOnline,
            ConsecutiveFailures = failures,
            MaxFailedChecksBeforeAlert = LoginStatePolicy.ConsecutiveConfirmations,
            WindowSec = windowSec,
            ElapsedSec = elapsedSec,
            FleetSuppress = fleetSuppress
        };

    // 时间窗未跨过（次数已够）→ 仍瞬态（忽略）
    [Fact]
    public void IsTransientLoggedOut_WindowNotPassed_ReturnsTrue()
    {
        var ctx = Ctx(true, true, false, 6, 90, 30, false);
        Assert.True(LoginStatePolicy.IsTransientLoggedOut(ctx));
    }

    // 时间窗已跨过但次数未够 → 仍瞬态（忽略）
    [Fact]
    public void IsTransientLoggedOut_CountNotReached_ReturnsTrue()
    {
        var ctx = Ctx(true, true, false, 3, 90, 120, false);
        Assert.True(LoginStatePolicy.IsTransientLoggedOut(ctx));
    }

    // 次数 + 时间窗同时满足且无抑制 → 真实掉线
    [Fact]
    public void IsTransientLoggedOut_BothMet_ReturnsFalse()
    {
        var ctx = Ctx(true, true, false, 6, 90, 120, false);
        Assert.False(LoginStatePolicy.IsTransientLoggedOut(ctx));
    }

    // 群体翻转/网络闪断抑制 → 一律视为在线
    [Fact]
    public void IsTransientLoggedOut_FleetSuppress_ReturnsTrue()
    {
        var ctx = Ctx(true, true, false, 6, 90, 120, true);
        Assert.True(LoginStatePolicy.IsTransientLoggedOut(ctx));
    }

    // 无历史基线 → 不足以判掉线（返回 false 表示不按瞬态处理，调用方另行处理）
    [Fact]
    public void IsTransientLoggedOut_NoHistory_ReturnsFalse()
    {
        var ctx = Ctx(false, true, false, 6, 90, 120, false);
        Assert.False(LoginStatePolicy.IsTransientLoggedOut(ctx));
    }

    // WindowSec<=0 → 不启用时间窗（向后兼容）
    [Fact]
    public void IsTransientLoggedOut_WindowDisabled_ReturnsFalse()
    {
        var ctx = Ctx(true, true, false, 6, 0, 0, false);
        Assert.False(LoginStatePolicy.IsTransientLoggedOut(ctx));
    }

    // 向后兼容 5 参重载：不启用时间窗 → 次数够即判真实掉线
    [Fact]
    public void IsTransientLoggedOut_CompatOverload_RealLogout()
        => Assert.False(LoginStatePolicy.IsTransientLoggedOut(true, true, false, 6, 6));

    [Fact]
    public void IsTransientLoggedOut_CompatOverload_Transient()
        => Assert.True(LoginStatePolicy.IsTransientLoggedOut(true, true, false, 3, 6));
}
