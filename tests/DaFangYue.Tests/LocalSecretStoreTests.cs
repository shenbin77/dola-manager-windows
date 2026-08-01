using System;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// 针对 LocalSecretStore（统一 DPAPI 加解密）的稳健单测。
/// 仅覆盖公开 API：Protect / Unprotect。
/// 注意：DPAPI 使用 CurrentUser 作用域，需要用户上下文；沙箱内若不可用会明确说明。
/// </summary>
public class LocalSecretStoreTests
{
    [Fact]
    public void Protect_ReturnsDpapiPrefixedCiphertext()
    {
        var cipher = LocalSecretStore.Protect("mySecretValue123");
        Assert.StartsWith("dpapi:", cipher);
        Assert.True(cipher.Length > "dpapi:".Length);
    }

    [Fact]
    public void Protect_RoundTrip_ReturnsOriginal()
    {
        const string secret = "Hello, 世界! p@ss w0rd";
        var stored = LocalSecretStore.Protect(secret);
        var result = LocalSecretStore.Unprotect(stored, out var needsRewrite);
        Assert.Equal(secret, result);
        Assert.False(needsRewrite);
    }

    [Fact]
    public void Protect_CiphertextDiffersFromPlaintext()
    {
        const string secret = "topsecret";
        var stored = LocalSecretStore.Protect(secret);
        Assert.NotEqual(secret, stored);
    }

    [Fact]
    public void Protect_SamePlaintextTwice_DecryptsBoth()
    {
        const string secret = "repeatable-secret";
        var a = LocalSecretStore.Protect(secret);
        var b = LocalSecretStore.Protect(secret);
        Assert.Equal(secret, LocalSecretStore.Unprotect(a, out _));
        Assert.Equal(secret, LocalSecretStore.Unprotect(b, out _));
    }

    [Fact]
    public void Unprotect_Migration_PlaintextWithoutPrefix_ReturnsTrimmed_AndFlagsRewrite()
    {
        var raw = "  user@example.com  ";
        var result = LocalSecretStore.Unprotect(raw, out var needsRewrite);
        Assert.Equal("user@example.com", result);
        Assert.True(needsRewrite);
    }

    [Fact]
    public void Unprotect_PrefixedCiphertext_DoesNotFlagRewrite()
    {
        var stored = LocalSecretStore.Protect("abc");
        var result = LocalSecretStore.Unprotect(stored, out var needsRewrite);
        Assert.Equal("abc", result);
        Assert.False(needsRewrite);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Protect_EmptyOrWhitespace_ReturnsEmpty(string? secret)
    {
        Assert.Equal("", LocalSecretStore.Protect(secret!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Unprotect_EmptyOrWhitespace_ReturnsEmpty(string? stored)
    {
        var result = LocalSecretStore.Unprotect(stored!, out var needsRewrite);
        Assert.Equal("", result);
        Assert.False(needsRewrite);
    }

    [Fact]
    public void Unprotect_TamperedCiphertext_ReturnsEmpty_NoThrow()
    {
        var stored = LocalSecretStore.Protect("sensitive");
        var prefix = "dpapi:";
        var body = stored[prefix.Length..];
        // 追加字符使 base64 非法，必然触发 Convert.FromBase64String 异常并被捕获
        var tampered = prefix + body + "X";
        var result = LocalSecretStore.Unprotect(tampered, out var needsRewrite);
        Assert.Equal("", result);
        Assert.False(needsRewrite);
    }
}
