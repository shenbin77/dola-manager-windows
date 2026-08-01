using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster D 回归：AccountHealthScanner.ScanAndFlag(MainWindow) 仅做内存标记（不写盘）。
/// 由于 MainWindow.GetAccountsList 非虚方法，这里用 GetUninitializedObject 构造最小 MainWindow 桩，
/// 仅注入 accounts 集合，完全避开 WPF/WebView2 初始化。ScanAndFlag 只读 accounts 并就地设置 Health/MarkedForReview。
/// </summary>
public class AccountHealthScannerTests
{
    private static MainWindow CreateStubMainWindow(List<AccountInfo> accounts)
    {
        // 避开 MainWindow 的 WPF 构造函数（InitializeComponent/Dispatcher），直接分配托管对象
#pragma warning disable SYSLIB0050 // Formatter-based serialization is obsolete
        var mw = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
#pragma warning restore SYSLIB0050
        var field = typeof(MainWindow).GetField("accounts",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("MainWindow.accounts 字段未找到");
        var list = (System.Collections.IList)Activator.CreateInstance(field.FieldType)!;
        foreach (var a in accounts) list.Add(a);
        field.SetValue(mw, list);
        return mw;
    }

    [Fact]
    public void ScanAndFlag_HealthyAccount_StaysHealthy()
    {
        var acc = new AccountInfo
        {
            Id = "dola-healthy1",
            Name = "DOLA - healthy1",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn
        };
        var mw = CreateStubMainWindow(new List<AccountInfo> { acc });

        var flagged = AccountHealthScanner.ScanAndFlag(mw);

        Assert.Empty(flagged);
        Assert.Equal(AccountHealth.Healthy, acc.Health);
        Assert.False(acc.MarkedForReview);
    }

    [Fact]
    public void ScanAndFlag_DuplicateFlagged()
    {
        // 两个账号归一化身份相同（同邮箱出现在 Name）→ 后者判 Duplicate
        var acc1 = new AccountInfo
        {
            Id = "dola-user-example-com",
            Name = "DOLA - user@example.com",
            Type = AccountType.Dola
        };
        var acc2 = new AccountInfo
        {
            Id = "dola-another",
            Name = "DOLA - user@example.com",
            Type = AccountType.Dola
        };
        var mw = CreateStubMainWindow(new List<AccountInfo> { acc1, acc2 });

        var flagged = AccountHealthScanner.ScanAndFlag(mw);

        Assert.Contains(acc2, flagged);
        Assert.DoesNotContain(acc1, flagged);
        Assert.Equal(AccountHealth.Duplicate, acc2.Health);
        Assert.True(acc2.MarkedForReview);
        Assert.Equal(AccountHealth.Healthy, acc1.Health);
    }

    [Fact]
    public void ScanAndFlag_PathInjectionFlagged()
    {
        var acc = new AccountInfo
        {
            Id = "dola-u002f-evil",
            Name = "DOLA - u002f-evil",
            Type = AccountType.Dola
        };
        var mw = CreateStubMainWindow(new List<AccountInfo> { acc });

        var flagged = AccountHealthScanner.ScanAndFlag(mw);

        Assert.Contains(acc, flagged);
        Assert.Equal(AccountHealth.PathInjection, acc.Health);
        Assert.True(acc.MarkedForReview);
    }

    [Fact]
    public void ScanAndFlag_Stuck2FAFlagged()
    {
        var acc = new AccountInfo
        {
            Id = "dola-stuck1",
            Name = "DOLA - stuck1",
            Type = AccountType.Dola,
            AutoLoginBlockedReason = "卡在 Google 两步验证"
        };
        var mw = CreateStubMainWindow(new List<AccountInfo> { acc });

        var flagged = AccountHealthScanner.ScanAndFlag(mw);

        Assert.Contains(acc, flagged);
        Assert.Equal(AccountHealth.Stuck2FA, acc.Health);
        Assert.True(acc.MarkedForReview);
    }

    [Fact]
    public void ScanAndFlag_OfflineLongFlagged()
    {
        var acc = new AccountInfo
        {
            Id = "dola-offline1",
            Name = "DOLA - offline1",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedOut,
            LastSuccessfulTaskAt = DateTime.Now.AddDays(-60),
            LastCheckedAt = DateTime.Now.AddDays(-60)
        };
        var mw = CreateStubMainWindow(new List<AccountInfo> { acc });

        var flagged = AccountHealthScanner.ScanAndFlag(mw);

        Assert.Contains(acc, flagged);
        Assert.Equal(AccountHealth.OfflineLong, acc.Health);
        Assert.True(acc.MarkedForReview);
    }

    [Fact]
    public void ScanAndFlag_OnlyMemoryMark_DoesNotThrow()
    {
        // ScanAndFlag 不依赖任何磁盘/网络，纯内存标记；多账号混合场景也不应抛异常
        var accounts = new List<AccountInfo>
        {
            new() { Id = "dola-a", Name = "DOLA - a", Type = AccountType.Dola, LoginState = AccountLoginState.LoggedIn },
            new() { Id = "dola-u002f-x", Name = "DOLA - u002f-x", Type = AccountType.Dola },
            new() { Id = "dola-b", Name = "DOLA - b", Type = AccountType.Dola, AutoLoginBlockedReason = "captcha" }
        };
        var mw = CreateStubMainWindow(accounts);

        var ex = Record.Exception(() => AccountHealthScanner.ScanAndFlag(mw));
        Assert.Null(ex);
    }
}
