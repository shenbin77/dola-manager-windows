using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class DeletedAccountCleanupPolicyTests
{
    [Fact]
    public void CanPurge_AllowsLoggedOutAccountWithDeletedEvidence()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedOut,
            AutoLoginBlockedReason = "Google: account has been deleted"
        };

        Assert.True(DeletedAccountCleanupPolicy.CanPurge(account));
    }

    [Fact]
    public void CanPurge_ProtectsAnyLoggedInDolaSession()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            AutoLoginBlockedReason = "账号已被删除"
        };

        Assert.False(DeletedAccountCleanupPolicy.CanPurge(account));
    }

    [Fact]
    public void CanPurge_RejectsCaptchaOrChallengeOnlyEvidence()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedOut,
            AutoLoginBlockedReason = "Google CAPTCHA / 两步验证"
        };

        Assert.False(DeletedAccountCleanupPolicy.CanPurge(account));
    }

    [Fact]
    public void CanPurge_AcceptsTraditionalChineseDeletedEvidence()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedOut,
            AutoLoginBlockedReason = "找不到您的 Google 帐号，该帐号已被删除"
        };

        Assert.True(DeletedAccountCleanupPolicy.CanPurge(account));
    }

    [Fact]
    public void CanPurge_PolicyBlockedRequiresExplicitAuthorizationAndRecentStrictCheck()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedOut,
            AutoLoginBlockedReason = "登录设置不符合贵组织的两步验证政策",
            LastCheckedAt = DateTime.Now
        };

        Assert.False(DeletedAccountCleanupPolicy.CanPurge(account));
        Assert.True(DeletedAccountCleanupPolicy.CanPurge(account, allowPolicyBlocked: true));
    }

    [Fact]
    public void CanPurge_PolicyBlockedRejectsStaleSessionCheck()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedOut,
            AutoLoginBlockedReason = "登录设置不符合贵组织的两步验证政策",
            LastCheckedAt = DateTime.Now.AddMinutes(-30)
        };

        Assert.False(DeletedAccountCleanupPolicy.CanPurge(account, allowPolicyBlocked: true));
    }
}
