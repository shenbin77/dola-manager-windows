using System;
using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public class CompletionGapRegressionTests
{
	[Theory]
	[InlineData(null, true)]
	[InlineData("2.3.9", true)]
	[InlineData("2.3.10", false)]
	[InlineData("2.3.11", false)]
	[InlineData("9.0.0", false)]
	public void AutoLoginStartupMigration_RunsOnlyForPre2310Installs(string? lastVersion, bool expected)
	{
		Assert.Equal(expected, MainWindow.ShouldApplyAutoLoginStartupMigration(lastVersion));
	}

    // ── 旧测试：更新为新鲜度契约 ──

    [Fact]
    public void LoginAudit_LoggedInWithoutRealProbe_IsReportedAsCachedSession()
    {
        var account = new AccountInfo
        {
            Id = "dola-cached",
            Name = "DOLA - cached@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            EncryptedPassword = "encrypted"
            // LastCheckedAt 未设置 → HasFreshLoginEvidence = false
        };

        var item = ApiServer.AnalyzeAccountLoginReadiness(account);

        Assert.Equal("session_cached_unverified", item.Classification);
        Assert.False(item.SessionVerified);
        Assert.False(item.IsOnline);
        Assert.True(item.CachedOnline);
        Assert.False(item.LoginEvidenceFresh);
		Assert.Equal("usable_for_generation", item.Status);
		Assert.True(item.PreflightRequired);
		Assert.True(item.CanSchedule);
    }

    [Fact]
    public void LoginAudit_RealProbeMarksSessionAliveWithoutClearingBlockEvidence()
    {
        var account = new AccountInfo
        {
            Id = "dola-verified",
            Name = "DOLA - verified@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            EncryptedPassword = "encrypted",
			LastLoginVerifiedAt = DateTime.Now,
            AutoLoginBlockedReason = "historical_google_challenge"
        };

        var item = ApiServer.AnalyzeAccountLoginReadiness(account);

        Assert.Equal("session_alive", item.Classification);
        Assert.True(item.SessionVerified);
        Assert.True(item.IsOnline);
        Assert.True(item.CachedOnline);
        Assert.True(item.LoginEvidenceFresh);
        Assert.Equal("usable_for_generation", item.Status);
        Assert.Equal("historical_google_challenge", account.AutoLoginBlockedReason);
    }

    [Fact]
    public void LoginAudit_UnconfirmedQuotaZeroCanReturnToSchedulableAfterReset()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("dola-reset", "stale quota event");
            var account = new AccountInfo
            {
                Id = "dola-reset",
                Name = "DOLA - reset@example.com",
                Type = AccountType.Dola,
                LoginState = AccountLoginState.LoggedIn,
                LastLoginVerifiedAt = DateTime.Now
            };

            var blocked = ApiServer.AnalyzeAccountLoginReadiness(account, ledger);
            Assert.Equal("online_no_quota", blocked.Status);
            Assert.False(blocked.CanSchedule);

            Assert.True(ledger.ClearUnconfirmedExhaustion(account.Id, "test reset"));

            var schedulable = ApiServer.AnalyzeAccountLoginReadiness(account, ledger);
            Assert.Equal("usable_for_generation", schedulable.Status);
            Assert.True(schedulable.CanSchedule);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void LoginAudit_UnconfirmedQuotaZeroAfterRetryWindow_IsSchedulableWithUnknownQuota()
    {
        var dir = MakeTempDir();
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.MarkExhausted("dola-retry-ready", "page said today's generation limit was reached");
            var entry = Assert.Single(ledger.GetTodayAll());
            entry.QuotaExhaustedAt = DateTime.Now.AddMinutes(-30);
            entry.NextRetryAfter = DateTime.Now.AddMinutes(-15);

            var account = new AccountInfo
            {
                Id = "dola-retry-ready",
                Name = "DOLA - retry-ready@example.com",
                Type = AccountType.Dola,
                LoginState = AccountLoginState.LoggedIn,
                LastLoginVerifiedAt = DateTime.Now
            };

            var item = ApiServer.AnalyzeAccountLoginReadiness(account, ledger);

            Assert.Equal("usable_for_generation", item.Status);
            Assert.True(item.CanSchedule);
            Assert.False(item.LedgerExhausted);
            Assert.Equal(-1, item.RemainingQuota);
            Assert.Equal("unknown", item.QuotaSource);
            Assert.Equal("unknown", item.QuotaConfidence);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void LoginAudit_LoggedInWithoutPassword_IsSessionOnlyEvenWithVerificationLink()
    {
        var account = new AccountInfo
        {
            Id = "dola-session-asset",
            Name = "DOLA - session@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            VerificationUrl = "https://mail.example.test/message/1"
            // LastCheckedAt 未设置 → HasFreshLoginEvidence = false
        };

        var item = ApiServer.AnalyzeAccountLoginReadiness(account);

        Assert.Equal("session_only", item.Classification);
        Assert.True(item.SessionOnly);
        Assert.False(item.IsOnline);
        Assert.True(item.CachedOnline);
        Assert.False(item.LoginEvidenceFresh);
		Assert.Equal("usable_for_generation", item.Status);
		Assert.True(item.PreflightRequired);
		Assert.True(item.CanSchedule);
    }

    // ── 新增：新鲜度契约行为测试 ──

    [Fact]
    public void LoginAudit_FreshEvidenceWithin15Minutes_IsOnlineAndUsable()
    {
        var account = new AccountInfo
        {
            Id = "dola-fresh",
            Name = "DOLA - fresh@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            EncryptedPassword = "encrypted",
			LastLoginVerifiedAt = DateTime.Now.AddMinutes(-5)
        };

        var item = ApiServer.AnalyzeAccountLoginReadiness(account);

        Assert.Equal("session_alive", item.Classification);
        Assert.True(item.IsOnline);
        Assert.True(item.CachedOnline);
        Assert.True(item.LoginEvidenceFresh);
        Assert.True(item.SessionVerified);
        Assert.Equal("usable_for_generation", item.Status);
    }

    [Fact]
    public void LoginAudit_StaleEvidenceBeyond15Minutes_IsNotOnlineAndRequiresPreflight()
    {
        var account = new AccountInfo
        {
            Id = "dola-stale",
            Name = "DOLA - stale@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            EncryptedPassword = "encrypted",
			LastLoginVerifiedAt = DateTime.Now.AddMinutes(-20)
        };

        var item = ApiServer.AnalyzeAccountLoginReadiness(account);

        Assert.Equal("session_cached_unverified", item.Classification);
        Assert.False(item.IsOnline);
        Assert.True(item.CachedOnline);
        Assert.False(item.LoginEvidenceFresh);
        Assert.False(item.SessionVerified);
		Assert.Equal("usable_for_generation", item.Status);
		Assert.True(item.PreflightRequired);
		Assert.True(item.CanSchedule);
    }

    [Fact]
    public void LoginAudit_FutureTimestampIsNotTreatedAsFreshEvidence()
    {
        var account = new AccountInfo
        {
            Id = "dola-future",
            Name = "DOLA - future@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            EncryptedPassword = "encrypted",
			LastLoginVerifiedAt = DateTime.Now.AddMinutes(10)
        };

        var item = ApiServer.AnalyzeAccountLoginReadiness(account);

        // HasFreshLoginEvidence requires age >= TimeSpan.Zero; future timestamps produce negative age → not fresh
        Assert.False(item.LoginEvidenceFresh);
        Assert.False(item.IsOnline);
        Assert.True(item.CachedOnline);
        Assert.Equal("session_cached_unverified", item.Classification);
		Assert.Equal("usable_for_generation", item.Status);
		Assert.True(item.PreflightRequired);
		Assert.True(item.CanSchedule);
    }

    // ── 边界测试：刚好15分钟 ──

    [Fact]
    public void LoginAudit_EvidenceAtExactly15MinutesBoundary_IsStillFresh()
    {
        var account = new AccountInfo
        {
            Id = "dola-boundary",
            Name = "DOLA - boundary@example.com",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn,
            EncryptedPassword = "encrypted",
			LastLoginVerifiedAt = new DateTime(2026, 7, 16, 12, 0, 0)
		};

		Assert.True(account.HasFreshLoginEvidenceAt(new DateTime(2026, 7, 16, 12, 15, 0)));
    }

    // ── 以下为原有非登录新鲜度相关测试，保持不变 ──

    [Fact]
    public void StorageProtection_AutomationCannotClearLoggedInSessionAsset()
    {
        var account = new AccountInfo
        {
            Id = "dola-session-asset",
            Type = AccountType.Dola,
            LoginState = AccountLoginState.LoggedIn
        };

        Assert.True(AccountStorageProtection.IsSessionOnly(account));
        Assert.False(AccountStorageProtection.CanClearBrowserData(account, explicitUserConsent: false));
        Assert.False(AccountStorageProtection.CanClearBrowserData(account, explicitUserConsent: true));
    }

    [Fact]
    public void IdentityMigration_CanonicalizesPublicIdButKeepsExistingProfileKey()
    {
        const string legacyId = "981585f7ca03456bb491596f47875e1d";

        var result = AccountIdentityHelper.BuildIdentityMigration(
            AccountType.Dola,
            legacyId,
            "DOLA - zhouxiaohon0707@gmail.com",
            profileKey: "");

        Assert.Equal("dola-zhouxiaohon0707-gmail-com", result.Id);
        Assert.Equal("DOLA - zhouxiaohon0707@gmail.com", result.Name);
        Assert.Equal(legacyId, result.ProfileKey);
        Assert.True(result.Changed);
    }

    [Fact]
    public void IdentityMigration_PathInjectionNameGetsStableLegacyAliasAndKeepsProfile()
    {
        const string legacyId = "ba58221e1a3d4866b549fdcaf1d77c2d";

        var result = AccountIdentityHelper.BuildIdentityMigration(
            AccountType.Dola,
            legacyId,
            "DOLA - u002f10server@3x.png",
            profileKey: "");

        Assert.Equal("dola-legacy-ba58221e1a3d", result.Id);
        Assert.Equal("DOLA - legacy profile ba58221e1a3d", result.Name);
        Assert.Equal(legacyId, result.ProfileKey);
    }

    [Fact]
    public void QuotaLedger_UsesDailyBaselineWhenPlatformHasNoCurrentEvidence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DaFangYue.Tests." + Guid.NewGuid().ToString("N"));
        try
        {
            var ledger = new QuotaLedger(dir);

            Assert.Equal(6, ledger.ResolveEffectiveRemaining("dola-a", platformRemaining: 0));
            Assert.Equal("daily_baseline_estimate", ledger.ResolveEffectiveSource("dola-a", platformRemaining: 0));

            ledger.RecordConsumption("dola-a", consumed: 1, taskId: "task-1");
            Assert.Equal(4, ledger.ResolveEffectiveRemaining("dola-a", platformRemaining: -1));

            ledger.MarkExhausted("dola-a", "daily limit reached");
            Assert.Equal(0, ledger.ResolveEffectiveRemaining("dola-a", platformRemaining: -1));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void QuotaLedger_OldReconciledMarkerWithoutRawPlatformValue_IsBaselineEstimate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DaFangYue.Tests." + Guid.NewGuid().ToString("N"));
        try
        {
            var ledger = new QuotaLedger(dir);
            ledger.SynchronizeFromPlatform("dola-a", platformRemaining: 6);

            Assert.Equal("daily_baseline_estimate", ledger.ResolveEffectiveSource("dola-a", platformRemaining: -1));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static string MakeTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DaFangYue.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch { }
    }
}
