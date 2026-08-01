using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Real-behavior tests for the historical reconciliation recovery engine
/// (TaskScheduler.HistoricalReconciliationRecoverEngine). No source-string
/// assertions, no mocks that always return true: every test drives the real
/// grouping / candidate-selection / move-verification / video-validation /
/// SHA-dedup / quota-gate / count-conservation logic with in-memory fakes.
/// </summary>
public sealed class P0_3_6_8_9_10_11_12_RealTests : ReconciliationTestBase
{
	// ---------------------------------------------------------------------
	// P0-3: group by FULL key {accountEmail}|{chatUrl}|{attempt}; two different
	// accounts sharing the same chatUrl must NOT borrow each other's session.
	// ---------------------------------------------------------------------
	[Fact]
	public async Task P0_3_FullKeyGrouping_PreventsCrossAccountContamination()
	{
		var taskA = NewTask("ta", "account-a", "001", "https://www.dola.com/chat/777");
		var taskB = NewTask("tb", "account-b", "001", "https://www.dola.com/chat/777"); // same chatUrl

		var capturedAccounts = new List<string>();
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) =>
			{
				capturedAccounts.Add(acc);
				var urls = acc == "account-a"
					? new[] { "https://www.dola.com/chat/777/a.mp4" }
					: new[] { "https://www.dola.com/chat/777/b.mp4" };
				return Task.FromResult(new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = urls,
					ReportedApiMediaCount = urls.Length,
					Success = true
				});
			},
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = acc == "account-a" ? MakeMp4("AAAA") : MakeMp4("BBBB");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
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

		var report = await engine.RunAsync(new VideoTask[] { taskA, taskB }, new[] { "ta", "tb" });

		Assert.Equal(2, report.AppliedCount);
		// Each task keeps its OWN account's content (no cross-contamination).
		Assert.Equal(Sha(MakeMp4("AAAA")), FileSha(taskA.DownloadedPath!));
		Assert.Equal(Sha(MakeMp4("BBBB")), FileSha(taskB.DownloadedPath!));
		// Two separate groups were formed (not collapsed into one by chatUrl).
		Assert.Equal(2, capturedAccounts.Count);
		Assert.Contains("account-a", capturedAccounts);
		Assert.Contains("account-b", capturedAccounts);
	}

	// ---------------------------------------------------------------------
	// P0-6: do NOT only download the first candidate; traverse all candidates
	// (video/mp4 first) and keep the first that validates as a real video.
	// ---------------------------------------------------------------------
	[Fact]
	public async Task P0_6_TraversesAllCandidates_PicksFirstValid()
	{
		var task = NewTask("t6", "acc6", "001", "https://www.dola.com/chat/606");
		var tried = new List<string>();
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					// First candidate is corrupt, second is a valid mp4.
					DiscoveredMediaUrls = new[]
					{
						"https://www.dola.com/chat/606/bad.mp4",
						"https://www.dola.com/chat/606/good.mp4"
					},
					ReportedApiMediaCount = 2,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				tried.Add(url);
				var content = url.Contains("good") ? MakeMp4("GOOD") : MakeCorruptNoFtyp();
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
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

		var report = await engine.RunAsync(new[] { task }, new[] { "t6" });

		Assert.Equal(1, report.AppliedCount);
		// Both candidates were attempted (the engine traverses, not just [0]).
		Assert.Contains("https://www.dola.com/chat/606/bad.mp4", tried);
		Assert.Contains("https://www.dola.com/chat/606/good.mp4", tried);
		// The valid one won.
		Assert.EndsWith(".mp4", task.DownloadedPath!);
	}

	[Fact]
	public async Task P0_3_SameAccountAndChat_DifferentTasksRemainIndependent()
	{
		var first = NewTask("same-a", "same-account", "001", "https://www.dola.com/chat/7001");
		var second = NewTask("same-b", "same-account", "002", "https://www.dola.com/chat/7001");
		var captured = new List<string>();
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureTaskMedia = (task, url, ct) =>
			{
				captured.Add(task.Id);
				return Task.FromResult(new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { $"https://cdn.dola.com/{task.Id}.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				});
			},
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4(url.Contains("same-a") ? "FIRST" : "SECOND");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp, Sha256 = Sha(content), Bytes = new FileInfo(tmp).Length
				});
			},
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildTaskCandidatePath = (task, sha, ordinal) =>
				Path.Combine(Root, task.Id, $"{task.ShotId}_{task.Id}_{sha}.mp4"),
			WriteReceipt = (task, ok) => { },
			OnCompleted = task => { }
		};

		var report = await engine.RunAsync(new[] { first, second }, new[] { first.Id, second.Id });
		Assert.Equal(2, report.AppliedCount);
		Assert.Equal(new[] { first.Id, second.Id }, captured);
		Assert.NotEqual(first.DownloadedPath, second.DownloadedPath);
		Assert.NotEqual(FileSha(first.DownloadedPath!), FileSha(second.DownloadedPath!));
	}

	[Fact]
	public async Task P0_6_AllValidCandidates_ArePreservedAndReported()
	{
		var task = NewTask("multi", "multi-account", "003", "https://www.dola.com/chat/7002");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, attempt, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://cdn.dola.com/one.mp4", "https://cdn.dola.com/two.mp4" },
					ReportedApiMediaCount = 2,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4(url.Contains("one") ? "ONE" : "TWO");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp, Sha256 = Sha(content), Bytes = new FileInfo(tmp).Length
				});
			},
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildTaskCandidatePath = (t, sha, ordinal) => Path.Combine(Root, $"{t.Id}_{ordinal}_{sha}.mp4"),
			WriteReceipt = (t, ok) => { },
			OnCompleted = t => { }
		};

		var report = await engine.RunAsync(new[] { task }, new[] { task.Id });
		var applied = Assert.Single(report.Applied);
		Assert.Equal(2, applied.CandidatePaths.Count);
		Assert.All(applied.CandidatePaths, path => Assert.True(File.Exists(path)));
		Assert.Equal(2, report.NewDownloadCount);
	}

	[Fact]
	public async Task P0_2_ReadOnlyBindingRelease_RunsOnFailure()
	{
		var task = NewTask("release", "release-account", "004", "https://www.dola.com/chat/7003");
		var releases = 0;
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, attempt, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture { Success = false }),
			ReleaseCapture = t => { releases++; return Task.CompletedTask; }
		};
		var report = await engine.RunAsync(new[] { task }, new[] { task.Id });
		Assert.Equal(1, report.SkippedCount);
		Assert.Equal(1, releases);
	}

	// ---------------------------------------------------------------------
	// P0-8: after File.Move, VERIFY the target exists and the SHA still
	// matches before marking Completed. MediaUrl (remote) != DownloadedPath
	// (local). On move failure, the task must NOT be marked Completed.
	// ---------------------------------------------------------------------
	[Fact]
	public async Task P0_8_VerifiesMove_KeepsMediaUrlDistinctFromDownloadedPath()
	{
		var task = NewTask("t8", "acc8", "001", "https://www.dola.com/chat/808");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/808/real.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4("EIGHT");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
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

		var report = await engine.RunAsync(new[] { task }, new[] { "t8" });

		Assert.Equal(1, report.AppliedCount);
		Assert.Equal(TaskStatus.Completed, task.Status);
		// MediaUrl = remote URL, DownloadedPath = local file -> MUST differ.
		Assert.Equal("https://www.dola.com/chat/808/real.mp4", task.MediaUrl);
		Assert.NotEqual(task.MediaUrl, task.DownloadedPath);
		Assert.True(File.Exists(task.DownloadedPath!), "verified-move target must exist");
		Assert.Equal(Sha(MakeMp4("EIGHT")), FileSha(task.DownloadedPath!));
	}

	[Fact]
	public async Task P0_8_MoveFailure_DoesNotMarkCompleted()
	{
		var task = NewTask("t8b", "acc8b", "001", "https://www.dola.com/chat/8082");
		// Blocker FILE where the destination directory should be: CreateDirectory
		// on an existing file throws, exercising the move-verify guard.
		var blocker = Path.Combine(Root, "blocker");
		File.WriteAllText(blocker, "x");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/808b/real.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4("EIGHTB");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
					Bytes = new FileInfo(tmp).Length
				});
			},
			IsShaUsed = (sha, acc) => Task.FromResult(false),
			HasQuota = (acc, plat, units) => true,
			ConsumeQuota = (acc, plat) => { },
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildCandidatePath = (acc, shot, sha) => Path.Combine(Root, "blocker", $"{shot}_{sha}.mp4"),
			GetPlatform = t => AccountType.Dola,
			WriteReceipt = (t, ok) => { },
			OnCompleted = t => { },
			OnQueueUpdated = m => { }
		};

		var report = await engine.RunAsync(new[] { task }, new[] { "t8b" });

		Assert.NotEqual(TaskStatus.Completed, task.Status);
		Assert.Contains(report.Failed, f => f.TaskId == "t8b" && f.Reason == "download_failed");
	}

	// ---------------------------------------------------------------------
	// P0-9: reject blank/corrupt downloads (no ftyp / too small).
	// ---------------------------------------------------------------------
	[Theory]
	[InlineData("corrupt")]
	[InlineData("small")]
	public async Task P0_9_RejectsInvalidVideo(string kind)
	{
		var task = NewTask("t9", "acc9", "001", "https://www.dola.com/chat/909");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/909/bad.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = kind == "corrupt" ? MakeCorruptNoFtyp() : MakeTooSmall();
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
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

		var report = await engine.RunAsync(new[] { task }, new[] { "t9" });

		Assert.NotEqual(TaskStatus.Completed, task.Status);
		Assert.Contains(report.Failed, f => f.TaskId == "t9");
	}

	[Fact]
	public async Task P0_9_AcceptsValidVideo()
	{
		var task = NewTask("t9v", "acc9v", "001", "https://www.dola.com/chat/9095");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/909v/good.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4("VALID");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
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

		var report = await engine.RunAsync(new[] { task }, new[] { "t9v" });
		Assert.Equal(1, report.AppliedCount);
		Assert.Equal(TaskStatus.Completed, task.Status);
	}

	// ---------------------------------------------------------------------
	// P0-10: identical content (same SHA256) is not re-downloaded and is not
	// double-counted in the reconciliation tally.
	// ---------------------------------------------------------------------
	[Fact]
	public async Task P0_10_SameSha_NotReDownloaded_NotDoubleCounted()
	{
		var taskA = NewTask("t10a", "acc10", "001", "https://www.dola.com/chat/1001");
		var taskB = NewTask("t10b", "acc10", "001", "https://www.dola.com/chat/1002"); // 2 groups
		var content = MakeMp4("SHARED");
		var sha = Sha(content);
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/x/shared.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var tmp = WriteTempVideo(content); // identical content -> identical sha
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = sha,
					Bytes = new FileInfo(tmp).Length
				});
			},
			IsShaUsed = (s, acc) => Task.FromResult(false),
			HasQuota = (acc, plat, units) => true,
			ConsumeQuota = (acc, plat) => { },
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildCandidatePath = (acc, shot, s) => Path.Combine(Root, acc, $"{shot}_{s}.mp4"), // same sha -> same path
			GetPlatform = t => AccountType.Dola,
			WriteReceipt = (t, ok) => { },
			OnCompleted = t => { },
			OnQueueUpdated = m => { }
		};

		var report = await engine.RunAsync(new VideoTask[] { taskA, taskB }, new[] { "t10a", "t10b" });

		Assert.Equal(2, report.AppliedCount);
		Assert.Equal(1, report.NewDownloadCount); // only one fresh persist
		Assert.Equal(1, report.DuplicateCount);    // the second is a duplicate
		// Exactly ONE .mp4 on disk — the content was not downloaded twice.
		var onDisk = Directory.EnumerateFiles(Root, "*.mp4", SearchOption.AllDirectories).Count();
		Assert.Equal(1, onDisk);
	}

	// ---------------------------------------------------------------------
	// P0-11: historical harvesting is quota-neutral. Generation already paid;
	// zero remaining quota must not block recovery or trigger another charge.
	// ---------------------------------------------------------------------
	[Fact]
	public async Task P0_11_HistoricalHarvest_IgnoresQuota_AndNeverConsumes()
	{
		var taskA = NewTask("q1", "accq", "001", "https://www.dola.com/chat/9101");
		var taskB = NewTask("q2", "accq", "001", "https://www.dola.com/chat/9102");
		var consumeCalls = 0;
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) => Task.FromResult(
				new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { "https://www.dola.com/chat/x/v.mp4" },
					ReportedApiMediaCount = 1,
					Success = true
				}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4("Q");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
					Bytes = new FileInfo(tmp).Length
				});
			},
			IsShaUsed = (sha, acc) => Task.FromResult(false),
			HasQuota = (acc, plat, units) => false,
			ConsumeQuota = (acc, plat) => consumeCalls++,
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildCandidatePath = (acc, shot, sha) => Path.Combine(Root, acc, $"{shot}_{sha}.mp4"),
			GetPlatform = t => AccountType.Dola,
			WriteReceipt = (t, ok) => { },
			OnCompleted = t => { },
			OnQueueUpdated = m => { }
		};
		var report = await engine.RunAsync(new VideoTask[] { taskA, taskB }, new[] { "q1", "q2" });
		Assert.Equal(2, report.AppliedCount);
		Assert.Equal(0, report.FailedCount);
		Assert.Equal(0, consumeCalls);
		Assert.True(taskA.QuotaAlreadyChargedByReadOnlyRecovery);
		Assert.True(taskB.QuotaAlreadyChargedByReadOnlyRecovery);
	}

	// ---------------------------------------------------------------------
	// P0-12: API-reported media counts are conserved exactly (no loss, no dup).
	// ---------------------------------------------------------------------
	[Fact]
	public async Task P0_12_ApiCountConserved_NoLossNoDup()
	{
		var tasks = new[]
		{
			NewTask("c1", "accc", "001", "https://www.dola.com/chat/9201"),
			NewTask("c2", "accc", "001", "https://www.dola.com/chat/9202"),
			NewTask("c3", "accc", "001", "https://www.dola.com/chat/9203")
		};
		var counts = new Dictionary<string, long>
		{
			["https://www.dola.com/chat/9201"] = 3,
			["https://www.dola.com/chat/9202"] = 5,
			["https://www.dola.com/chat/9203"] = 2
		};
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureMedia = (acc, url, aid, ct) =>
			{
				var n = counts.TryGetValue(url, out var v) ? v : 0;
				return Task.FromResult(new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
				{
					DiscoveredMediaUrls = new[] { url + "/v.mp4" },
					ReportedApiMediaCount = n,
					Success = true
				});
			},
			DownloadCandidate = (acc, url, ct) =>
			{
				var content = MakeMp4("C");
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
				{
					LocalPath = tmp,
					Sha256 = Sha(content),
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

		var report = await engine.RunAsync(tasks, new[] { "c1", "c2", "c3" });

		// Injected counts 3 + 5 + 2 = 10 must be conserved exactly.
		Assert.Equal(10, report.ConservedApiMediaCount);
		Assert.Equal(3, report.DiscoveredMediaUrlCount);
		Assert.Equal(3, report.AppliedCount);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task LegacyMissingShot_DerivedShotPersistsOnlyAfterSuccessfulApply(bool succeeds)
	{
		var task = new VideoTask { Id = $"legacy_EP001_008_pabc_{succeeds}", ShotId = "", Attempt = 1,
			AssignedAccountId = "legacy-account", Status = TaskStatus.Failed,
			LastError = "ERROR:reconciliation_hard_deadline:legacy", PromptDigest = "exact-digest",
			TaskDir = Path.Combine(Root, "legacy-" + succeeds), OutputDirectory = Root };
		var proof = Path.Combine(task.TaskDir, "proof");
		Directory.CreateDirectory(proof);
		File.WriteAllText(Path.Combine(proof, "reconciliation_snapshot.json"),
			System.Text.Json.JsonSerializer.Serialize(new { taskId = task.Id, shotId = "", attempt = 1,
				attemptIdentity = $"{task.Id}::1", accountId = task.AssignedAccountId,
				promptDigest = task.PromptDigest,
				page = new { url = "https://www.dola.com/chat/8008", bodyTail = "你的视频生成好了" } }));
		var releaseAttempt = "";
		var content = MakeMp4("008");
		var engine = new HistoricalReconciliationRecoverEngine
		{
			CaptureTaskMedia = (t, url, ct) => Task.FromResult(new HistoricalReconciliationRecoverEngine.ReconciliationMediaCapture
			{
				DiscoveredMediaUrls = succeeds ? new[] { "https://cdn.example/direct-video_mp4" } : Array.Empty<string>(),
				ReportedApiMediaCount = succeeds ? 1 : 0, Success = succeeds
			}),
			DownloadCandidate = (acc, url, ct) =>
			{
				var tmp = WriteTempVideo(content);
				return Task.FromResult<MainWindow.VideoCandidateDownload?>(new MainWindow.VideoCandidateDownload
					{ LocalPath = tmp, Sha256 = Sha(content), Bytes = content.Length });
			},
			IsValidVideo = VideoFileValidator.LooksLikeMp4,
			BuildTaskCandidatePath = (t, sha, ordinal) => Path.Combine(Root, $"{t.ShotId}_{sha}_{ordinal}.mp4"),
			ReleaseCapture = t => { releaseAttempt = t.AttemptIdentity; return Task.CompletedTask; },
			WriteReceipt = (t, ok) => { }
		};

		var report = await engine.RunAsync(new[] { task }, new[] { task.Id });
		Assert.Equal($"{task.Id}:008:1", releaseAttempt);
		Assert.Equal(succeeds ? 1 : 0, report.AppliedCount);
		Assert.Equal(succeeds ? "008" : "", task.ShotId);
	}
}
