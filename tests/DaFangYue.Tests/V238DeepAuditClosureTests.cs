using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace DaFangYue.Tests;

public sealed class V238DeepAuditClosureTests
{
    [Fact]
    public void CsvParser_PreservesQuotedCommaAndEscapedQuote()
    {
        var fields = ParseDelimitedFields(
            "account,DOLA,user@example.com,\"pass,word\",\"note \"\"quoted\"\"\"",
            ',');

        Assert.Equal(5, fields.Length);
        Assert.Equal("pass,word", fields[3]);
        Assert.Equal("note \"quoted\"", fields[4]);
    }

    [Fact]
    public void CsvParser_PreservesTabDelimitedFields()
    {
        var fields = ParseDelimitedFields("account\tuser@example.com\t\"pass\tword\"", '\t');

        Assert.Equal(new[] { "account", "user@example.com", "pass\tword" }, fields);
    }

    [Fact]
    public void LegacyPassword_IsMigratedOnceToDpapi()
    {
        const string password = "legacy,password|with symbols";
        var legacyCipher = ProtectWithLegacyMachineAes(password);

        Assert.True(AccountSecretProtector.TryMigrateLegacyToDpapi(legacyCipher, out var migrated));
        Assert.StartsWith("dpapi:", migrated, StringComparison.Ordinal);
        Assert.Equal(password, AccountSecretProtector.Unprotect(migrated));
        Assert.False(AccountSecretProtector.TryMigrateLegacyToDpapi(migrated, out var unchanged));
        Assert.Equal(migrated, unchanged);
    }

    [Fact]
    public void BlobTranscode_DrainsOutputAndKillsTimedOutProcessTree()
    {
        var source = ReadSource("BlobVideoExtractor.cs");

        Assert.Contains("ProcessLaunchPolicy.CreateRedirected", source, StringComparison.Ordinal);
        Assert.Contains("StandardOutput.ReadToEndAsync()", source, StringComparison.Ordinal);
        Assert.Contains("StandardError.ReadToEndAsync()", source, StringComparison.Ordinal);
        Assert.Contains("catch (OperationCanceledException)", source, StringComparison.Ordinal);
        Assert.Contains("Kill(entireProcessTree: true)", source, StringComparison.Ordinal);
        Assert.Contains("BlobVideo.DeleteTranscodeTemp", source, StringComparison.Ordinal);
    }

    [Fact]
    public void VideoValidator_UsesSharedArgumentPolicyAndReapsTimeout()
    {
        var source = ReadSource("VideoFileValidator.cs");

        Assert.Contains("ProcessLaunchPolicy.CreateRedirected", source, StringComparison.Ordinal);
        Assert.Contains("Kill(entireProcessTree: true)", source, StringComparison.Ordinal);
        Assert.Contains("process.WaitForExit(5_000)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepAlive_PublicStatusAccessIsDispatcherBound()
    {
        var source = ReadSource("KeepAliveManager.cs");

        Assert.Contains("if (!_window.Dispatcher.CheckAccess())", source, StringComparison.Ordinal);
        Assert.Contains("() => CheckSingleAccountLoginAsync(accountId, cwv)", source, StringComparison.Ordinal);
        Assert.Contains("return _window.Dispatcher.Invoke(() => GetLoginStatus(accountId));", source, StringComparison.Ordinal);
        Assert.Contains("return _window.Dispatcher.Invoke(() => GetLastCheckTime(accountId));", source, StringComparison.Ordinal);
    }

	[Fact]
	public void WatermarkUrlPolicy_DoesNotCreateFalseCleanUrlFromNormalizationOnly()
	{
		const string original = "https://v16-dola.dola.com/video/file.mp4?lr=cici_ai&download=true";
		Assert.Equal(original, WatermarkRemover.ResolveDownloadUrl(original, removeWatermark: true));

		const string marked = "https://cdn.example.com/file.mp4?watermark=1&download=true";
		var cleaned = WatermarkRemover.ResolveDownloadUrl(marked, removeWatermark: true);
		Assert.DoesNotContain("watermark=", cleaned, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void DolaWatermarkFilter_UsesDedicatedBottomRightProfile()
	{
		var filter = WatermarkRemover.BuildDelogoFilter(
			1280,
			720,
			"https://v16-dola.dola.com/video/file.mp4?lr=cici_ai");

		Assert.Equal("delogo=x=1049:y=657:w=230:h=50:show=0", filter);
	}

	[Fact]
	public void HistoricalRecovery_AppliesWatermarkPolicyBeforeHashingCandidate()
	{
		var source = ReadSource("MainWindow.cs");
		var methodStart = source.IndexOf("public async Task<VideoCandidateDownload?> DownloadVideoCandidateAsync", StringComparison.Ordinal);
		var nextMethod = source.IndexOf("private static void TryDeleteTempCandidate", methodStart, StringComparison.Ordinal);
		var method = source.Substring(methodStart, nextMethod - methodStart);

		Assert.Contains("var removeWatermark = IsWatermarkRemovalEnabled();", method, StringComparison.Ordinal);
		Assert.Contains("ProcessWithFFmpegAsync(tempFile, cleanFile, mediaUrl, AccountType.Dola.ToString())", method, StringComparison.Ordinal);
		Assert.Contains("historical watermark removal failed", method, StringComparison.Ordinal);
		Assert.Contains("WatermarkOutcome = watermarkOutcome", method, StringComparison.Ordinal);
	}

	[Fact]
	public void UnscopedHistoricalMedia_IsNotPersistedToCurrentMediaIndex()
	{
		var source = ReadSource("MainWindow.cs");

		Assert.Contains("skip unscoped historical video candidate", source, StringComparison.Ordinal);
		Assert.Contains("skip {list.Count} unscoped historical media items", source, StringComparison.Ordinal);
		Assert.Contains("skip unscoped DOM video candidate", source, StringComparison.Ordinal);
		Assert.Contains("string.IsNullOrWhiteSpace(captureAttempt)", source, StringComparison.Ordinal);
	}

	[Fact]
	public void RequestedWatermarkFailure_DoesNotReturnRawFileAsSuccess()
	{
		var downloadHelper = ReadSource("DownloadHelper.cs");
		var scheduler = ReadSource("TaskScheduler.cs");

		Assert.DoesNotContain("usedCleanUrl", downloadHelper, StringComparison.Ordinal);
		Assert.Contains("去水印失败，已删除原始水印文件", downloadHelper, StringComparison.Ordinal);
		Assert.Contains("blob去水印失败，已删除原始水印文件", scheduler, StringComparison.Ordinal);
	}

    private static string[] ParseDelimitedFields(string line, char delimiter)
    {
        var method = typeof(AccountImporter).GetMethod(
            "ParseDelimitedFields",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsType<string[]>(method!.Invoke(null, new object[] { line, delimiter }));
    }

    private static string ProtectWithLegacyMachineAes(string password)
    {
        var machineInfo = $"{Environment.MachineName}_{Environment.UserName}_{Environment.OSVersion.Version}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(machineInfo));
        using var aes = Aes.Create();
        aes.Key = hash[0..32];
        aes.IV = hash[16..32];
        using var encryptor = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(password);
        return Convert.ToBase64String(encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length));
    }

    private static string ReadSource(string fileName)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var candidate = Path.Combine(current.FullName, "src", "DaFangYue", fileName);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            current = current.Parent;
        }

        throw new DirectoryNotFoundException($"Could not find {fileName}.");
    }
}
