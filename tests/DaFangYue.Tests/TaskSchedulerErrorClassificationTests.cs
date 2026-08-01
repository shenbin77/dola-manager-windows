using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster C 回归：TaskScheduler 公开的错误分类关键词匹配，以及账号可用性判定。
/// 这些是降级路由（平台超时/登录未确认 → 不写额度、切账号熔断）的前置分流依据。
/// </summary>
public class TaskSchedulerErrorClassificationTests
{
    [Fact]
    public void StripAllowedDurationText_AllowsOnlyTheCanonicalEnglishTerminalLine()
    {
        const string prompt = "Second 0-3: action begins.\nDuration: exactly 10 seconds, aspect ratio 16:9";

        var stripped = TaskScheduler.StripAllowedDurationText(prompt, "10");

        Assert.Contains("Second 0-3: action begins.", stripped);
        Assert.DoesNotContain("Duration", stripped, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("seconds", stripped, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Duration: exactly 15 seconds, aspect ratio 16:9")]
    [InlineData("Duration: about 10 seconds, aspect ratio 16:9")]
    [InlineData("Make the action last 10 seconds")]
    public void StripAllowedDurationText_DoesNotHideMismatchedOrFreeformDurationText(string prompt)
    {
        var stripped = TaskScheduler.StripAllowedDurationText(prompt, "10");

        Assert.Equal(prompt, stripped);
    }

    [Theory]
    [InlineData("{\"loggedIn\":false,\"loggedOut\":false,\"loginModal\":false,\"hasGoogleLoginButton\":false}", false)]
    [InlineData("{\"loggedIn\":true,\"loggedOut\":false,\"loginModal\":false,\"hasGoogleLoginButton\":false}", false)]
    [InlineData("{\"loggedIn\":false,\"loggedOut\":true,\"loginModal\":false,\"hasGoogleLoginButton\":false}", true)]
    [InlineData("{\"loggedIn\":false,\"loggedOut\":false,\"loginModal\":true,\"hasGoogleLoginButton\":false}", true)]
    [InlineData("{\"loggedIn\":false,\"loggedOut\":false,\"loginModal\":false,\"hasGoogleLoginButton\":true}", true)]
    public void IsExplicitLoginFailureState_DoesNotTreatUnknownPageAsLoggedOut(string stateJson, bool expected)
        => Assert.Equal(expected, TaskScheduler.IsExplicitLoginFailureState(stateJson));

    [Fact]
    public void PortraitReferenceRefusalPattern_MatchesObservedDolaResponse()
    {
        const string observed = "出于肖像保护考虑，视频无法使用真实人物照片生成。你可以尝试换其他参考图。";

        Assert.Matches(TaskScheduler.PortraitReferenceRefusalPattern, observed);
    }

    // ===== IsPlatformTimeoutError =====
    [Theory]
    [InlineData("ERROR:platform_timeout:polling exhausted")]
    [InlineData("检测到平台超时，请稍后")]
    [InlineData("platform timeout during poll")]
    public void IsPlatformTimeoutError_KeywordMatches(string err)
        => Assert.True(TaskScheduler.IsPlatformTimeoutError(err));

    [Fact]
    public void IsPlatformTimeoutError_Unrelated_ReturnsFalse()
        => Assert.False(TaskScheduler.IsPlatformTimeoutError("普通网络错误"));

    [Fact]
    public void IsPlatformTimeoutError_Null_ReturnsFalse()
        => Assert.False(TaskScheduler.IsPlatformTimeoutError(null));

    // ===== IsLoginUnconfirmedError（区别于已明确的“未登录”） =====
    [Theory]
    [InlineData("登录状态未确认")]
    [InlineData("请确认会话后继续")]
    [InlineData("登录未确认，无法生成")]
    [InlineData("会话未确认")]
    [InlineData("未确认会话状态")]
    public void IsLoginUnconfirmedError_KeywordMatches(string err)
        => Assert.True(TaskScheduler.IsLoginUnconfirmedError(err));

    [Fact]
    public void IsLoginUnconfirmedError_NotConfusedWithLoginRequired()
        => Assert.False(TaskScheduler.IsLoginUnconfirmedError("账号未登录，请重新登录"));

    [Fact]
    public void IsLoginUnconfirmedError_Null_ReturnsFalse()
        => Assert.False(TaskScheduler.IsLoginUnconfirmedError(null));

    [Theory]
    [InlineData(1, "", true)]
    [InlineData(1581, "这就为您生成电影写实风格的视频。", true)]
    [InlineData(1581, "正在为您生成视频，预计等待1-3分钟", true)]
    [InlineData(1581, "视频生成 参考图 模型 2.0 Fast 10s", false)]
    public void IsSubmissionAccepted_RequiresComposerClearOrGenerationEvidence(int inputLength, string bodyText, bool expected)
        => Assert.Equal(expected, TaskScheduler.IsSubmissionAccepted(inputLength, bodyText));

    [Fact]
    public void IsSubmitUnconfirmedError_MatchesDedicatedPrefix()
        => Assert.True(TaskScheduler.IsSubmitUnconfirmedError("ERROR:submit_unconfirmed:composer still contains prompt"));

    [Theory]
    [InlineData("ERROR:ambiguous_submit_timeout:accepted but media missing")]
    [InlineData("提交已接受但结果待对账")]
    public void IsAmbiguousSubmitTimeoutError_MatchesPostSubmitUnknownState(string err)
        => Assert.True(TaskScheduler.IsAmbiguousSubmitTimeoutError(err));

    [Theory]
    [InlineData("普通网络超时")]
    [InlineData("ERROR:platform_timeout:not submitted")]
    [InlineData(null)]
    public void IsAmbiguousSubmitTimeoutError_DoesNotMatchPreSubmitOrGenericTimeout(string? err)
        => Assert.False(TaskScheduler.IsAmbiguousSubmitTimeoutError(err));

    // ===== 其它分类器（健全性） =====
    [Theory]
    [InlineData("额度不足，请明日再来")]
    [InlineData("ERROR:quota_exhausted: daily limit")]
    public void IsQuotaInsufficientError_Matches(string err)
        => Assert.True(TaskScheduler.IsQuotaInsufficientError(err));

    [Theory]
    [InlineData("账号未登录")]
    [InlineData("请登录后操作")]
    public void IsLoginRequiredError_Matches(string err)
        => Assert.True(TaskScheduler.IsLoginRequiredError(err));

    [Theory]
    [InlineData("触发人机验证")]
    [InlineData("captcha required")]
    public void IsVerificationRequiredError_Matches(string err)
        => Assert.True(TaskScheduler.IsVerificationRequiredError(err));

    [Theory]
    [InlineData("captcha required")]
    [InlineData("触发人机验证")]
    [InlineData("too many requests")]
    [InlineData("rate limit exceeded")]
    [InlineData("duplicate submit detected")]
    [InlineData("提交重复，请勿重复操作")]
    [InlineData("账号未登录")]
    public void IsExecutionRiskSignalError_MatchesSignalsThatRequireConcurrencyDowngrade(string err)
        => Assert.True(TaskScheduler.IsExecutionRiskSignalError(err));

    [Theory]
    [InlineData("今日额度已耗尽")]
    [InlineData("普通网络超时")]
    [InlineData(null)]
    public void IsExecutionRiskSignalError_DoesNotTreatQuotaOrGenericTimeoutAsRisk(string? err)
        => Assert.False(TaskScheduler.IsExecutionRiskSignalError(err));

    [Theory]
    [InlineData("ERROR:content_refused:抱歉，无法生成对应的视频内容。")]
    [InlineData("ERROR:内容被拒绝：我暂时无法生成你要求的内容")]
    public void IsContentRefusalError_MatchesDeterministicPromptRejection(string err)
        => Assert.True(TaskScheduler.IsContentRefusalError(err));

    [Theory]
    [InlineData("ERROR:quota_exhausted:daily limit")]
    [InlineData("ERROR:ambiguous_submit_timeout:accepted")]
    [InlineData(null)]
    public void IsContentRefusalError_DoesNotMatchOtherFailures(string? err)
        => Assert.False(TaskScheduler.IsContentRefusalError(err));

    // ===== IsAccountAvailableForTask =====
	[Theory]
	[InlineData("next-account", false, QuotaFailoverAction.RotateToAvailableAccount)]
	[InlineData(null, true, QuotaFailoverAction.WaitForTemporaryLease)]
	[InlineData(null, false, QuotaFailoverAction.FailAllAccountsExhausted)]
	public void QuotaFailover_SeparatesRotationTemporaryLeaseAndTrueExhaustion(
		string? nextAccountId,
		bool eligibleIgnoringLease,
		QuotaFailoverAction expected)
	{
		Assert.Equal(expected, TaskScheduler.ResolveQuotaFailoverAction(nextAccountId, eligibleIgnoringLease));
	}

    [Fact]
    public void IsAccountAvailableForTask_OnlineSameType_ReturnsTrue()
    {
		var a = new AccountInfo { Type = AccountType.Dola, IsOnline = true, LastLoginVerifiedAt = DateTime.Now };
        a.DolaRemainingQuota = 5;
        Assert.True(TaskScheduler.IsAccountAvailableForTask(a, AccountType.Dola));
    }

    [Fact]
    public void IsAccountAvailableForTask_Offline_ReturnsFalse()
    {
        var a = new AccountInfo { Type = AccountType.Dola, IsOnline = false };
        a.DolaRemainingQuota = 5;
        Assert.False(TaskScheduler.IsAccountAvailableForTask(a, AccountType.Dola));
    }

	[Fact]
	public void IsAccountAvailableForTask_CachedLoggedInSession_IsSchedulableForLivePreflight()
	{
		var a = new AccountInfo
		{
			Type = AccountType.Dola,
			LoginState = AccountLoginState.LoggedIn,
			LastLoginVerifiedAt = DateTime.Now.AddMinutes(-30),
			DolaRemainingQuota = 5
		};
		Assert.False(a.HasFreshLoginEvidence);
		Assert.True(TaskScheduler.IsAccountAvailableForTask(a, AccountType.Dola));
	}

    [Fact]
    public void IsAccountAvailableForTask_ZeroQuota_ReturnsFalse()
    {
		var a = new AccountInfo { Type = AccountType.Dola, IsOnline = true, LastLoginVerifiedAt = DateTime.Now };
        a.DolaRemainingQuota = 0;
        Assert.False(TaskScheduler.IsAccountAvailableForTask(a, AccountType.Dola));
    }

    [Fact]
    public void IsAccountAvailableForTask_WrongType_ReturnsFalse()
    {
		var a = new AccountInfo { Type = AccountType.Doubao, IsOnline = true, LastLoginVerifiedAt = DateTime.Now };
        a.DoubaoRemainingQuota = 5;
        Assert.False(TaskScheduler.IsAccountAvailableForTask(a, AccountType.Dola));
    }
}
