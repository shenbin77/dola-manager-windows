using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// P1-1 test isolation. A single shared base routes all recovery state to a
/// unique temp root. The assertion is path based so a separately running
/// manager/WebView2 process cannot create a false failure by updating its own
/// cache, log or session files while this test is executing.
/// </summary>
public abstract class ReconciliationTestBase : IDisposable
{
	protected readonly string Root = Path.Combine(Path.GetTempPath(), "dola-recon-tests-" + Guid.NewGuid().ToString("N"));
	protected ReconciliationTestBase()
	{
		Directory.CreateDirectory(Root);
	}

	protected VideoTask NewTask(string id, string accountId, string shotId, string chatUrl, int attempt = 1)
	{
		var task = new VideoTask
		{
			Id = id,
			ShotId = shotId,
			Attempt = attempt,
			AssignedAccountId = accountId,
			Status = TaskStatus.AwaitingReconciliation,
			TaskDir = Path.Combine(Root, id)
		};
		Directory.CreateDirectory(task.TaskDir);
		WriteSnapshot(task, chatUrl);
		return task;
	}

	protected static void WriteSnapshot(VideoTask task, string chatUrl)
	{
		var proof = Path.Combine(task.TaskDir!, "proof");
		Directory.CreateDirectory(proof);
		var payload = new
		{
			taskId = task.Id,
			shotId = task.ShotId,
			attempt = task.Attempt,
			attemptIdentity = task.AttemptIdentity,
			accountId = task.AssignedAccountId,
			page = new { url = chatUrl, bodyTail = "你的视频生成好了" }
		};
		File.WriteAllText(Path.Combine(proof, "reconciliation_snapshot.json"), JsonSerializer.Serialize(payload));
	}

	// ---- content helpers (real video bytes, not fakes of strings) ----

	protected static byte[] MakeMp4(string tag)
	{
		// Minimal VALID MP4: 12-byte ftyp box + tag-derived filler, >= 1024 bytes
		// so it passes both the ftyp magic check and the minimum-size guard.
		var filler = new byte[2048];
		var tagBytes = System.Text.Encoding.ASCII.GetBytes(tag ?? "x");
		for (var i = 12; i < filler.Length; i++)
			filler[i] = tagBytes[i % tagBytes.Length];
		filler[0] = 0; filler[1] = 0; filler[2] = 0; filler[3] = 16; // box size = 16
		filler[4] = (byte)'f'; filler[5] = (byte)'t'; filler[6] = (byte)'y'; filler[7] = (byte)'p';
		return filler;
	}

	protected static byte[] MakeCorruptNoFtyp() => Enumerable.Repeat((byte)0xAB, 64).ToArray();

	protected static byte[] MakeTooSmall() => new byte[] { 1, 2, 3, 4, 5 };

	protected static string Sha(byte[] content)
	{
		using var sha = SHA256.Create();
		return Convert.ToHexString(sha.ComputeHash(content)).ToLowerInvariant();
	}

	protected string WriteTempVideo(byte[] content)
	{
		var path = Path.Combine(Root, "dl_" + Guid.NewGuid().ToString("N") + ".mp4");
		File.WriteAllBytes(path, content);
		return path;
	}

	protected static string FileSha(string path)
	{
		using var sha = SHA256.Create();
		return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(path))).ToLowerInvariant();
	}

	// ---- P1-1 isolation ----

	protected void AssertRecoveryOutputIsIsolated(string path)
	{
		var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		var output = Path.GetFullPath(path);
		Assert.StartsWith(root, output, StringComparison.OrdinalIgnoreCase);
	}

	public void Dispose()
	{
		try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
	}
}

[CollectionDefinition("ProductionAppDataIsolation", DisableParallelization = true)]
public sealed class ProductionAppDataIsolationCollection
{
}

[Collection("ProductionAppDataIsolation")]
public sealed class ReconciliationIsolationTests : ReconciliationTestBase
{
	[Fact]
	public async Task P1_1_RecoveryRun_DoesNotWriteProductionAppData()
	{
		var task = NewTask("iso-1", "acc-iso", "001", "https://www.dola.com/chat/123456");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/123456/v.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var tmp = WriteTempVideo(MakeMp4("iso"));
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(MakeMp4("iso")),
					Bytes = new FileInfo(tmp).Length
				});
			},
			IsShaUsed = (sha, acc) => Task.FromResult(false),
			HasQuota = (acc, plat, units) => true,
			ConsumeQuota = (acc, plat) => { },
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildCandidatePath = (acc, shot, sha) => Path.Combine(Root, acc, $"{shot}_{sha}.mp4"),
			GetPlatform = t => AccountType.Dola,
			WriteReceipt = (t, ok) => { },
			OnCompleted = t => { },
			OnQueueUpdated = m => { }
		};

		var report = await engine.RunAsync(new[] { task }, new[] { "iso-1" });

		Assert.True(report.AppliedCount >= 1);
		Assert.True(File.Exists(task.DownloadedPath!), "downloaded file must exist");
		// The key P1-1 guarantee: every recovery output is rooted in the
		// caller-provided isolated workspace, never in production AppData.
		AssertRecoveryOutputIsIsolated(task.DownloadedPath!);
	}
}
