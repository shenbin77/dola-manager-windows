using System;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// 针对 AccountIdentityHelper（抽取邮箱/手机号、生成稳定 ID、脏 ID 清洗）的稳健单测。
/// 仅覆盖公开 API：ExtractIdentifier / FormatName / GenerateStableId / IsDirtyAccountId / NormalizeAccount。
/// </summary>
public class AccountIdentityHelperTests
{
    // ===== ExtractIdentifier =====
    [Fact]
    public void ExtractIdentifier_Dola_StandardEmail()
    {
        Assert.Equal("user@example.com", AccountIdentityHelper.ExtractIdentifier(AccountType.Dola, "user@example.com"));
    }

    [Fact]
    public void ExtractIdentifier_Dola_EmailWithMarker_NormalizedToLower()
    {
        Assert.Equal("john.doe@example.com", AccountIdentityHelper.ExtractIdentifier(AccountType.Dola, "email: John.Doe@Example.COM"));
    }

    [Fact]
    public void ExtractIdentifier_Dola_ChineseMarker()
    {
        Assert.Equal("abc@corp.cn", AccountIdentityHelper.ExtractIdentifier(AccountType.Dola, "邮箱：abc@corp.cn"));
    }

    [Fact]
    public void ExtractIdentifier_Doubao_StandardPhone()
    {
        Assert.Equal("13800138000", AccountIdentityHelper.ExtractIdentifier(AccountType.Doubao, "13800138000"));
    }

    [Fact]
    public void ExtractIdentifier_Doubao_PhoneWithMarker()
    {
        Assert.Equal("13912345678", AccountIdentityHelper.ExtractIdentifier(AccountType.Doubao, "手机号: 13912345678"));
    }

    [Fact]
    public void ExtractIdentifier_Dola_NoEmail_ReturnsEmpty()
    {
        Assert.Equal("", AccountIdentityHelper.ExtractIdentifier(AccountType.Dola, "no contact information here"));
    }

    [Fact]
    public void ExtractIdentifier_Doubao_NoPhone_ReturnsEmpty()
    {
        Assert.Equal("", AccountIdentityHelper.ExtractIdentifier(AccountType.Doubao, "no phone number"));
    }

    // ===== FormatName =====
    [Fact]
    public void FormatName_Dola_PrefixesDOLA()
    {
        Assert.Equal("DOLA - a@b.com", AccountIdentityHelper.FormatName(AccountType.Dola, "a@b.com"));
    }

    [Fact]
    public void FormatName_Doubao_PrefixesDoubao()
    {
        Assert.Equal("豆包 - 13800138000", AccountIdentityHelper.FormatName(AccountType.Doubao, "13800138000"));
    }

    // ===== GenerateStableId =====
    [Fact]
    public void GenerateStableId_Dola_Email_Sanitized()
    {
        Assert.Equal("dola-user-example-com", AccountIdentityHelper.GenerateStableId(AccountType.Dola, "User@Example.com"));
    }

    [Fact]
    public void GenerateStableId_Doubao_Phone()
    {
        Assert.Equal("doubao-13800138000", AccountIdentityHelper.GenerateStableId(AccountType.Doubao, "13800138000"));
    }

    [Fact]
    public void GenerateStableId_SameInput_SameOutput()
    {
        var id1 = AccountIdentityHelper.GenerateStableId(AccountType.Dola, "x@y.com");
        var id2 = AccountIdentityHelper.GenerateStableId(AccountType.Dola, "x@y.com");
        Assert.Equal(id1, id2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GenerateStableId_EmptyIdentifier_GeneratesPrefixedGuid(string? identifier)
    {
        var id = AccountIdentityHelper.GenerateStableId(AccountType.Dola, identifier!);
        Assert.StartsWith("dola-", id);
        Assert.True(id.Length > "dola-".Length);
    }

    // ===== IsDirtyAccountId =====
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsDirtyAccountId_NullOrEmpty_ReturnsTrue(string? id)
    {
        Assert.True(AccountIdentityHelper.IsDirtyAccountId(id!));
    }

    [Fact]
    public void IsDirtyAccountId_ThirtyTwoHex_ReturnsTrue()
    {
        Assert.True(AccountIdentityHelper.IsDirtyAccountId("abcdef0123456789abcdef0123456789"));
    }

    [Fact]
    public void IsDirtyAccountId_ContainsU002f_ReturnsTrue()
    {
        Assert.True(AccountIdentityHelper.IsDirtyAccountId("dola-u002f-xyz"));
    }

    [Fact]
    public void IsDirtyAccountId_ServerWithoutDash_ReturnsTrue()
    {
        Assert.True(AccountIdentityHelper.IsDirtyAccountId("serverabc"));
    }

    [Fact]
    public void IsDirtyAccountId_ServerWithDash_NotDirtyByServerRule()
    {
        // 含 "server" 但含 "-"，server 规则不触发
        Assert.False(AccountIdentityHelper.IsDirtyAccountId("dola-server123"));
    }

    [Fact]
    public void IsDirtyAccountId_PureLongDigits_ReturnsTrue()
    {
        Assert.True(AccountIdentityHelper.IsDirtyAccountId("1234567890123"));
    }

    [Fact]
    public void IsDirtyAccountId_ValidId_ReturnsFalse()
    {
        Assert.False(AccountIdentityHelper.IsDirtyAccountId("dola-user-example-com"));
        Assert.False(AccountIdentityHelper.IsDirtyAccountId("doubao-13800138000"));
    }

    // ===== NormalizeAccount =====
    [Fact]
    public void NormalizeAccount_Doubao_DirtyNumericId_WithPhoneName_Recovers()
    {
        var (id, name) = AccountIdentityHelper.NormalizeAccount(AccountType.Doubao, "1234567890", "13800138000");
        Assert.Equal("doubao-13800138000", id);
        Assert.Equal("豆包 - 13800138000", name);
    }

    [Fact]
    public void NormalizeAccount_Dola_DirtyHashId_WithEmailName_Recovers()
    {
        var (id, name) = AccountIdentityHelper.NormalizeAccount(AccountType.Dola, "abcdef0123456789abcdef0123456789", "user@example.com");
        Assert.Equal("dola-user-example-com", id);
        Assert.Equal("DOLA - user@example.com", name);
    }

    [Fact]
    public void NormalizeAccount_AlreadyClean_Idempotent()
    {
        var (id, name) = AccountIdentityHelper.NormalizeAccount(AccountType.Doubao, "doubao-13800138000", "豆包 - 13800138000");
        Assert.Equal("doubao-13800138000", id);
        Assert.Equal("豆包 - 13800138000", name);
    }

    [Fact]
    public void NormalizeAccount_UnknownNoIdentifier_AddsPrefix()
    {
        var (id, _) = AccountIdentityHelper.NormalizeAccount(AccountType.Doubao, "someunknown", "");
        Assert.Equal("doubao-someunknown", id);
    }

    [Fact]
    public void NormalizeAccount_CleanWithPrefix_UnknownName_Idempotent()
    {
        var (id, name) = AccountIdentityHelper.NormalizeAccount(AccountType.Doubao, "doubao-abc", "anything");
        Assert.Equal("doubao-abc", id);
        Assert.Equal("anything", name);
    }

    [Fact]
    public void ExtractIdentifier_And_GenerateStableId_NoException_OnLongInput()
    {
        var longValue = new string('a', 5000) + "@example.com";
        var id = AccountIdentityHelper.ExtractIdentifier(AccountType.Dola, longValue);
        Assert.Equal(longValue.ToLowerInvariant(), id);
        var stable = AccountIdentityHelper.GenerateStableId(AccountType.Dola, id);
        Assert.StartsWith("dola-", stable);
    }
}
