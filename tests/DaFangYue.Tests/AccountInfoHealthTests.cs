using System;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster D 回归：AccountInfo 健康状态枚举值与新增字段（Health / LastSuccessfulTaskAt / MarkedForReview / IsAutoLoginBlocked）。
/// </summary>
public class AccountInfoHealthTests
{
    [Fact]
    public void AccountHealth_EnumValues()
    {
        Assert.Equal(0, (int)AccountHealth.Healthy);
        Assert.Equal(1, (int)AccountHealth.Stuck2FA);
        Assert.Equal(2, (int)AccountHealth.OfflineLong);
        Assert.Equal(3, (int)AccountHealth.Duplicate);
        Assert.Equal(4, (int)AccountHealth.PathInjection);
    }

    [Fact]
    public void AccountInfo_Defaults_Healthy()
    {
        var a = new AccountInfo();
        Assert.Equal(AccountHealth.Healthy, a.Health);
        Assert.False(a.MarkedForReview);
        Assert.Null(a.LastSuccessfulTaskAt);
    }

    [Fact]
    public void AccountInfo_SetHealthAndMarkedForReview()
    {
        var a = new AccountInfo
        {
            Health = AccountHealth.Stuck2FA,
            MarkedForReview = true
        };
        Assert.Equal(AccountHealth.Stuck2FA, a.Health);
        Assert.True(a.MarkedForReview);
    }

    [Fact]
    public void AccountInfo_IsAutoLoginBlocked_ReflectsReason()
    {
        var a = new AccountInfo();
        Assert.False(a.IsAutoLoginBlocked);
        a.AutoLoginBlockedReason = "卡在两步验证";
        Assert.True(a.IsAutoLoginBlocked);
    }

    [Fact]
    public void AccountInfo_LastSuccessfulTaskAt_Settable()
    {
        var a = new AccountInfo { LastSuccessfulTaskAt = new DateTime(2026, 1, 1) };
        Assert.NotNull(a.LastSuccessfulTaskAt);
        Assert.Equal(new DateTime(2026, 1, 1), a.LastSuccessfulTaskAt);
    }
}
