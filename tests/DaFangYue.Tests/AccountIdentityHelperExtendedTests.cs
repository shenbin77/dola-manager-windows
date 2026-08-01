using System;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster D 扩展回归：AccountIdentityHelper 新增的归一化/路径注入/卡 2FA 判定，以及对既有 IsDirtyAccountId 的扩展覆盖。
/// 本文件独立于既有 AccountIdentityHelperTests.cs（30 例），仅新增 Cluster D 引入的逻辑，避免破坏原有用例。
/// </summary>
public class AccountIdentityHelperExtendedTests
{
    // ===== NormalizedIdentity =====
    [Fact]
    public void NormalizedIdentity_Dola_StripsDolaPrefix()
        => Assert.Equal("user-example-com", AccountIdentityHelper.NormalizedIdentity(AccountType.Dola, "dola-user-example-com"));

    [Fact]
    public void NormalizedIdentity_Doubao_StripsDoubaoPrefix()
        => Assert.Equal("13800138000", AccountIdentityHelper.NormalizedIdentity(AccountType.Doubao, "doubao-13800138000"));

    [Fact]
    public void NormalizedIdentity_DecodesU002f()
        => Assert.Equal("x", AccountIdentityHelper.NormalizedIdentity(AccountType.Dola, "dola-u002fx"));

    [Fact]
    public void NormalizedIdentity_Strips3xPng()
        => Assert.Equal("foo", AccountIdentityHelper.NormalizedIdentity(AccountType.Dola, "dola-3x.png-foo"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizedIdentity_NullOrEmpty_ReturnsEmpty(string? id)
        => Assert.Equal("", AccountIdentityHelper.NormalizedIdentity(AccountType.Dola, id!));

    [Fact]
    public void NormalizedIdentity_SameAccountDifferentDisplay_AreEqual()
    {
        // 同名/同邮箱的不同展示形式 → 归一化后相等（重复检测基础）
        var a = AccountIdentityHelper.NormalizedIdentity(AccountType.Dola, "dola-user-example-com");
        var b = AccountIdentityHelper.NormalizedIdentity(AccountType.Dola, "dola-user@example.com");
        Assert.Equal(a, b);
    }

    // ===== HasPathInjectionTrait（精准，不误判 GUID/手机号） =====
    [Fact]
    public void HasPathInjectionTrait_3xPng_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.HasPathInjectionTrait("dola-3x.png-foo"));

    [Fact]
    public void HasPathInjectionTrait_U002f_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.HasPathInjectionTrait("abc/u002f/def"));

    [Fact]
    public void HasPathInjectionTrait_PathSeparator_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.HasPathInjectionTrait("a\\b\\c"));

    [Fact]
    public void HasPathInjectionTrait_ServerWithoutDash_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.HasPathInjectionTrait("serverabc"));

    [Fact]
    public void HasPathInjectionTrait_ServerWithDash_ReturnsFalse()
        => Assert.False(AccountIdentityHelper.HasPathInjectionTrait("dola-server123"));

    [Fact]
    public void HasPathInjectionTrait_Guid_NotMisclassified()
        => Assert.False(AccountIdentityHelper.HasPathInjectionTrait("abcdef0123456789abcdef0123456789"));

    [Fact]
    public void HasPathInjectionTrait_Phone_NotMisclassified()
        => Assert.False(AccountIdentityHelper.HasPathInjectionTrait("13800138000"));

    [Fact]
    public void HasPathInjectionTrait_CleanEmail_ReturnsFalse()
        => Assert.False(AccountIdentityHelper.HasPathInjectionTrait("user@example.com"));

    // ===== IsStuckTwoFactor =====
    [Fact]
    public void IsStuckTwoFactor_NotBlocked_ReturnsFalse()
    {
        var a = new AccountInfo();
        Assert.False(AccountIdentityHelper.IsStuckTwoFactor(a));
    }

    [Fact]
    public void IsStuckTwoFactor_BlockedTwoStepReason_ReturnsTrue()
    {
        var a = new AccountInfo { AutoLoginBlockedReason = "卡在 Google 两步验证" };
        Assert.True(AccountIdentityHelper.IsStuckTwoFactor(a));
    }

    [Fact]
    public void IsStuckTwoFactor_BlockedCaptchaReason_ReturnsTrue()
    {
        var a = new AccountInfo { AutoLoginBlockedReason = "弹出 captcha 验证" };
        Assert.True(AccountIdentityHelper.IsStuckTwoFactor(a));
    }

    [Fact]
    public void IsStuckTwoFactor_BlockedUnrelatedReason_ReturnsFalse()
    {
        var a = new AccountInfo { AutoLoginBlockedReason = "网络超时，请稍后重试" };
        Assert.False(AccountIdentityHelper.IsStuckTwoFactor(a));
    }

    // ===== IsDirtyAccountId 扩展项（路径/注入/超长） =====
    [Fact]
    public void IsDirtyAccountId_PathSeparator_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.IsDirtyAccountId("a/b"));

    [Fact]
    public void IsDirtyAccountId_DoubleDot_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.IsDirtyAccountId("foo..bar"));

    [Fact]
    public void IsDirtyAccountId_3xPng_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.IsDirtyAccountId("abc3x.pngdef"));

    [Fact]
    public void IsDirtyAccountId_IllegalChar_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.IsDirtyAccountId("abc>def"));

    [Fact]
    public void IsDirtyAccountId_LongOver128_ReturnsTrue()
        => Assert.True(AccountIdentityHelper.IsDirtyAccountId(new string('a', 200)));

    [Fact]
    public void IsDirtyAccountId_CleanNormal_ReturnsFalse()
        => Assert.False(AccountIdentityHelper.IsDirtyAccountId("dola-normal-account"));
}
