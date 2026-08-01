using System.IO;
using Xunit;

namespace DaFangYue.Tests;

public class LoginMaintenanceWiringTests
{
    [Fact]
    public void InteractiveAndKeepAliveAutoLogin_UseTheSharedMaintenanceLane()
    {
        var sourceRoot = FindSourceRoot();
        var mainWindow = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "MainWindow.cs"));
        var keepAlive = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "KeepAliveManager.cs"));

        Assert.Contains("RunAutoLoginMaintenanceAsync", mainWindow);
        Assert.Contains("RunAutoLoginMaintenanceAsync", keepAlive);
        Assert.Contains("TryAcquireMaintenanceLease", mainWindow);
        Assert.Contains("ReleaseMaintenanceLease", mainWindow);
        Assert.Contains("IsLoginOperationActive", keepAlive);
        Assert.Contains("LoginOperationQueueLength", keepAlive);
    }

    [Fact]
    public void BatchImport_CountsSuccessOnlyAfterFreshProfileStrictVerification()
    {
        var sourceRoot = FindSourceRoot();
        var source = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "MainWindow.cs"));
        var batchStart = source.IndexOf("internal async Task<BatchLoginSummary> BatchLoginImportedAccountsAsync", System.StringComparison.Ordinal);
        var batchEnd = source.IndexOf("public async Task<bool> AttemptAutoLoginAsync", batchStart, System.StringComparison.Ordinal);
        Assert.True(batchStart >= 0 && batchEnd > batchStart);
        var batch = source.Substring(batchStart, batchEnd - batchStart);

        var oauth = batch.IndexOf("RunWithMaintenanceBrowserAsync", System.StringComparison.Ordinal);
        var fresh = batch.IndexOf("VerifyFreshDolaSessionAsync", System.StringComparison.Ordinal);
        var success = batch.IndexOf("successCount++", System.StringComparison.Ordinal);
        Assert.True(oauth >= 0 && fresh > oauth && success > fresh);
        Assert.Contains("DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly", batch);
        Assert.Contains("fresh Profile 严格复核失败", batch);
        Assert.DoesNotContain("if (loginResult.Success)", batch);
    }

    [Fact]
    public void FreshVerification_UsesANewWebViewAndTheSharedStableDetector()
    {
        var sourceRoot = FindSourceRoot();
        var source = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "MainWindow.cs"));

        Assert.Contains("RunWithFreshMaintenanceBrowserAsync", source);
        Assert.Contains("DolaSessionDetector.CheckDolaSessionStableAsync", source);
        Assert.Contains("browser.Dispose();", source);
        Assert.Contains("post-login Continue/age dialogs can still be visible", source);
        Assert.DoesNotContain("if (source.Contains(\"dola.com/chat\", StringComparison.OrdinalIgnoreCase) && !dismissedAgeDialog) return;", source);
    }
    [Fact]
    public void BatchLoginApi_DowngradesInWindowPositiveWhenFreshProfileIsNotConfirmed()
    {
        var sourceRoot = FindSourceRoot();
        var api = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "ApiServer.cs"));

        Assert.Contains("_window.VerifyFreshDolaSessionAsync(account)", api);
        Assert.Contains("dola_logged_in_confirmed = false", api);
        Assert.Contains("fresh_profile_unconfirmed", api);
        Assert.Contains("fresh_verify_manual_required", api);
        Assert.Contains("session_only_profile_unconfirmed", api);
        Assert.DoesNotContain("fail_stage = \"skipped_session_only\"", api);
    }
    [Fact]
    public void DolaGoogleSelector_IsSemanticAcrossLargeAndSmallIconVariants()
    {
        var sourceRoot = FindSourceRoot();
        var login = File.ReadAllText(Path.Combine(sourceRoot, "DaFangYue", "DolaGoogleAutoLogin.cs"));

        Assert.Contains("Google\\s*登录", login);
        Assert.Contains("Continue\\s*with\\s*Google", login);
        Assert.Contains("rasterLooksGoogle", login);
        Assert.Contains("google_not_proven", login);
        Assert.DoesNotContain("socialButtons[1]", login);
        Assert.DoesNotContain("icons[1]", login);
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
