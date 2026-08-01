using DaFangYue;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace DaFangYue.Tests;

public class FrontendPresentationTests
{
	[Fact]
	public void LoginEvidence_RejectsFutureAndExpiredTimestamps()
	{
		var account = new AccountInfo { LoginState = AccountLoginState.LoggedIn };

		account.LastLoginVerifiedAt = DateTime.Now.AddMinutes(1);
		Assert.False(account.HasFreshLoginEvidence);

		account.LastLoginVerifiedAt = DateTime.Now.AddMinutes(-16);
		Assert.False(account.HasFreshLoginEvidence);

		account.LastLoginVerifiedAt = DateTime.Now;
		Assert.True(account.HasFreshLoginEvidence);
	}
    [Fact]
    public void DolaQuotaCard_ShowsEffectiveUnitsAndTenSecondSlots()
    {
        var account = new AccountInfo { Type = AccountType.Dola };

        account.SetQuotaPresentation(6, "daily_baseline_estimate", null);

        Assert.Equal("DOLA 未确认", account.PlatformQuotaText);
        Assert.Equal("未确认", account.PlatformQuotaDetailText);
        Assert.Contains("没有平台实测余额", account.PlatformQuotaToolTip);
    }

    [Fact]
    public void DolaQuotaCard_DistinguishesLivePlatformCheckFromCachedPlatformValue()
    {
        var account = new AccountInfo { Type = AccountType.Dola };
        var checkedAt = DateTime.Now.AddSeconds(-8);
        var expectedClock = checkedAt.ToString("HH:mm:ss");

        account.SetQuotaPresentation(2, "platform_reconciled", checkedAt);

        Assert.StartsWith($"平台实测 · {expectedClock} · ", account.PlatformQuotaDetailText);
        Assert.Contains("秒前", account.PlatformQuotaDetailText);

        account.SetQuotaPresentation(2, "platform_cached", checkedAt);

        Assert.Equal("DOLA 参考 2 · 1段", account.PlatformQuotaText);
        Assert.StartsWith($"平台缓存需复查 · {expectedClock} · ", account.PlatformQuotaDetailText);
    }

    [Fact]
    public void QuotaText_ShowsInsufficientSegment_WhenUnitsBelowGenerationCost()
    {
		var account = new AccountInfo
		{
			Type = AccountType.Dola,
			LoginState = AccountLoginState.LoggedIn,
			LastLoginVerifiedAt = DateTime.Now
		};

        account.SetQuotaPresentation(1, "platform_reconciled", DateTime.Now);

        Assert.Equal("DOLA 1 · 不足一段", account.PlatformQuotaText);
        Assert.Equal(0, account.GenerationSlotsRemaining);
    }

    [Fact]
    public void DolaQuotaCard_ShowsExhaustionEvidenceAndCheckTime()
    {
        var account = new AccountInfo
        {
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
			LastLoginVerifiedAt = DateTime.Now
        };
        var checkedAt = new DateTime(2026, 7, 10, 20, 28, 0);
        var nextRetry = DateTime.Now.AddHours(2);

        account.SetQuotaPresentation(0, "quota_event", checkedAt, nextRetry);

        Assert.Equal("DOLA 今日用完", account.PlatformQuotaText);
        Assert.Matches(@"^恢复倒计时 \d{2}:\d{2}:\d{2}$", account.PlatformQuotaDetailText);
        Assert.Equal("#DC2626", account.PlatformQuotaDetailForeground);
        Assert.Contains("2026-07-10 20:28", account.PlatformQuotaToolTip);
        Assert.Contains("今日生成次数/额度达到上限", account.PlatformQuotaToolTip);
        Assert.Equal("#EAB308", account.StatusColor);
    }

    [Fact]
    public void DolaQuotaCard_ShowsRecheckWhenResetTimePassed()
    {
        var account = new AccountInfo { Type = AccountType.Dola };

        account.SetQuotaPresentation(0, "quota_event", DateTime.Now.AddHours(-2), DateTime.Now.AddMinutes(-1));

        Assert.Equal("待复查", account.PlatformQuotaDetailText);
    }

    [Fact]
    public void DolaQuotaCard_DoesNotRenderUnknownAsZero()
    {
        var account = new AccountInfo { Type = AccountType.Dola };

        account.SetQuotaPresentation(-1, "unknown", null);

        Assert.Equal("DOLA 未确认", account.PlatformQuotaText);
        Assert.Equal("额度未确认", account.PlatformQuotaDetailText);
    }

    [Fact]
    public void AppVersionLabel_UsesAssemblyVersion()
    {
        Assert.Equal("2.3.11", AppVersionInfo.Current);
        Assert.Equal("豆包DOLA多开管理器 v2.3.11", AppVersionInfo.WindowTitle);
        Assert.Equal("v2.3.11 专业版", AppVersionInfo.ProductLabel);
    }

    [Fact]
    public void XamlInteractiveEvents_ResolveToImplementedHandlers()
    {
        var sourceRoot = FindSourceRoot();
        var sourceFiles = Directory.GetFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .ToArray();
        var eventPattern = new Regex("\\b(Click|Checked|Unchecked|SelectionChanged|MouseLeftButtonDown|MouseLeftButtonUp|MouseDoubleClick|KeyDown|Loaded|Closed)\\s*=\\s*\"([^\"]+)\"");
        var missing = new List<string>();
        var checkedCount = 0;

        foreach (var xamlPath in Directory.GetFiles(sourceRoot, "*.xaml", SearchOption.AllDirectories))
        {
            var xaml = File.ReadAllText(xamlPath);
            foreach (Match match in eventPattern.Matches(xaml))
            {
                var handler = match.Groups[2].Value;
                if (handler.StartsWith("{", StringComparison.Ordinal)) continue;

                checkedCount++;
                var methodPattern = new Regex(@"\b" + Regex.Escape(handler) + @"\s*\(");
                if (!sourceFiles.Any(text => methodPattern.IsMatch(text)))
                    missing.Add($"{Path.GetRelativePath(sourceRoot, xamlPath)} -> {handler}");
            }
        }

        Assert.True(checkedCount >= 50, $"Expected to audit the main frontend event surface, checked {checkedCount} handlers.");
        Assert.Empty(missing);
    }

    [Fact]
    public void XamlButtonsAndMenuItems_AreActionableOrExplicitContainers()
    {
        var sourceRoot = FindSourceRoot();
        var controlPattern = new Regex(@"<(?<tag>Button|ToggleButton|MenuItem)(?=[\s>/])(?<attrs>[^>]*)>", RegexOptions.IgnoreCase);
        var violations = new List<string>();
        var checkedCount = 0;

        foreach (var xamlPath in Directory.GetFiles(sourceRoot, "*.xaml", SearchOption.AllDirectories))
        {
            var xaml = File.ReadAllText(xamlPath);
            foreach (Match match in controlPattern.Matches(xaml))
            {
                checkedCount++;
                var tag = match.Groups["tag"].Value;
                var attrs = match.Groups["attrs"].Value;
                var hasAction = Regex.IsMatch(attrs, @"\b(Click|Command|Checked|Unchecked)\s*=");
                var isMenuContainer = tag.Equals("MenuItem", StringComparison.OrdinalIgnoreCase)
                    && !attrs.TrimEnd().EndsWith("/", StringComparison.Ordinal);

                if (!hasAction && !isMenuContainer)
                    violations.Add($"{Path.GetRelativePath(sourceRoot, xamlPath)} -> {match.Value.ReplaceLineEndings(" ")}");
            }
        }

        Assert.True(checkedCount >= 40, $"Expected to audit the main frontend controls, checked {checkedCount} controls.");
        Assert.Empty(violations);
    }

    [Fact]
    public void WorkerCenterXaml_UsesExplicitVideoConcurrencyLanguage()
    {
        var xaml = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "WorkerCenterWindow.xaml"));

        Assert.Contains("Text=\"视频并发数\"", xaml);
        Assert.Contains("设置并发", xaml);
        Assert.Contains("当前生效并发", xaml);
        Assert.Contains("登录维护不占视频并发", xaml);
    }

    [Fact]
    public void WorkerCenterXaml_OffersAllVideoConcurrencyPresetsInOneContainer()
    {
        var xaml = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "WorkerCenterWindow.xaml"));
        var presetTags = Regex.Matches(xaml, @"<Button\b[^>]*\bTag=""(?<value>\d+)""[^>]*/>")
            .Select(match => int.Parse(match.Groups["value"].Value))
            .ToArray();

        Assert.Contains("x:Name=\"ConcurrencyButtonsPanel\"", xaml);
        Assert.Equal(new[] { 1, 2, 3, 5, 7, 9, 12 }, presetTags);
        Assert.Contains("<RowDefinition Height=\"Auto\"/>", xaml);
    }

    [Fact]
    public void WorkerCenterCodeBehind_StylesConcurrencyButtonsByContainerTag()
    {
        var codeBehind = File.ReadAllText(Path.Combine(FindSourceRoot(), "DaFangYue", "WorkerCenterWindow.xaml.cs"));

        Assert.Contains("ConcurrencyButtonsPanel.Children.OfType<Button>()", codeBehind);
        Assert.Contains("button.Tag", codeBehind);
        Assert.DoesNotContain("Concurrency1Button", codeBehind);
        Assert.DoesNotContain("Concurrency9Button", codeBehind);
    }

    [Fact]
    public void WorkerPanels_DoNotShowDisabledRiskControlSlots()
    {
        var sourceRoot = FindSourceRoot();
        var workerCode = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "WorkerCenterWindow.xaml.cs"));
        var mainCode = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "MainWindow.cs"));

        Assert.DoesNotContain("已停用", workerCode);
        Assert.DoesNotContain("风险控制暂时关闭此执行槽", workerCode);
        Assert.DoesNotContain("并发已自动降级", workerCode);
        Assert.DoesNotContain("风险控制停用", mainCode);
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var sourceRoot = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(sourceRoot, "MainWindow.xaml")))
                return sourceRoot;

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate DOLA manager src directory.");
    }
}
