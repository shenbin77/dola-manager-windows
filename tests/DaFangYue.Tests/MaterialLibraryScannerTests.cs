using System;
using System.IO;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class MaterialLibraryScannerTests
{
    [Fact]
    public void CreateRetryTask_IncrementsAttemptAndKeepsIdentityFields()
    {
        var item = new MaterialLibraryItem
        {
            NovelName = "novel",
            Episode = "EP001",
            ShotId = "shot_003",
            TimelineStartSec = 20,
            TimelineEndSec = 30,
            Attempt = 2,
            AttemptIdentity = "task-a:shot_003:2",
            Platform = "DOLA",
            Model = "Seedance 2.0 Fast",
            Duration = "10",
            Ratio = "9:16",
            Prompt = "generate a clip",
            OutputDirectory = @"D:\clips",
            ReferenceImagePaths = { @"D:\assets\role.png", @"D:\assets\scene.png" }
        };

        var task = new MaterialLibraryScanner().CreateRetryTask(item);

        Assert.Equal("task-a", task.Id);
        Assert.Equal("EP001", task.Episode);
        Assert.Equal("shot_003", task.ShotId);
        Assert.Equal(20, task.TimelineStartSec);
        Assert.Equal(30, task.TimelineEndSec);
        Assert.Equal("20-30s", task.TimeRange);
        Assert.Equal(3, task.Attempt);
        Assert.Equal("generate a clip", task.Prompt);
        Assert.Contains("try3", task.OutputFileName);
        Assert.Equal(new[] { @"D:\assets\role.png", @"D:\assets\scene.png" }, task.ReferenceImagePaths);
    }

    [Fact]
    public void MaterialLibraryItem_ShowsMissingReferenceImageState()
    {
        var item = new MaterialLibraryItem
        {
            ReferenceImageCount = 2,
            MissingReferenceImageCount = 1
        };

        Assert.Equal("缺参考图：1/2", item.ReferenceStateText);
    }

    [Fact]
    public void MaterialLibraryItem_HasThumbnail_WhenThumbnailPathExists()
    {
        var item = new MaterialLibraryItem();

        Assert.False(item.HasThumbnail);

        item.ThumbnailPath = @"D:\thumbs\clip.jpg";

        Assert.True(item.HasThumbnail);
    }

    [Fact]
    public void MaterialLibraryItem_ImageAsset_ShowsImageNormal()
    {
        var item = new MaterialLibraryItem
        {
            Type = "image",
            FileExists = true,
            LooksLikeMp4 = false
        };

        Assert.Equal("图片正常", item.FileStateText);
    }

    [Fact]
    public void MaterialLibraryItem_ProductionTimeLine_PrefersCompletedTime()
    {
        var item = new MaterialLibraryItem
        {
            CreatedTime = new DateTime(2026, 7, 10, 8, 0, 0),
            FileModifiedTime = new DateTime(2026, 7, 10, 9, 0, 0),
            CompletedTime = new DateTime(2026, 7, 10, 10, 30, 0)
        };

        Assert.Equal("完成：07/10 10:30", item.ProductionTimeLine);
    }

    [Fact]
    public void MaterialLibraryItem_ProductionTimeLine_DoesNotUseRecordCreatedTime()
    {
        var item = new MaterialLibraryItem
        {
            CreatedTime = new DateTime(2026, 7, 11, 12, 55, 0),
            FileExists = false
        };

        Assert.Equal("生产：-", item.ProductionTimeLine);
        Assert.Null(item.ProductionTime);
        Assert.Equal("none", item.ProductionTimeSource);
    }

    [Fact]
    public void MaterialLibraryItem_ProductionTimeLine_UsesFileTimeOnlyForExistingFile()
    {
        var item = new MaterialLibraryItem
        {
            FileExists = true,
            FileModifiedTime = new DateTime(2026, 7, 10, 9, 20, 0),
            CreatedTime = new DateTime(2026, 7, 11, 12, 55, 0)
        };

        Assert.Equal("文件：07/10 09:20", item.ProductionTimeLine);
        Assert.Equal(new DateTime(2026, 7, 10, 9, 20, 0), item.ProductionTime);
        Assert.Equal("file", item.ProductionTimeSource);
    }

    [Fact]
    public void MaterialLibraryItem_CanRequeue_WhenPromptPathExists()
    {
        var dir = Path.Combine(Path.GetTempPath(), "material_library_prompt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var promptPath = Path.Combine(dir, "prompt.txt");
            File.WriteAllText(promptPath, "prompt from file");

            var item = new MaterialLibraryItem { PromptPath = promptPath };

            Assert.True(item.CanRequeue);
            Assert.Equal("prompt from file", item.ResolvePrompt());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NormalizeSuccessfulMaterial_ClearsStaleFailureStateForValidMp4()
    {
        var item = new MaterialLibraryItem
        {
            Type = "video",
            Status = "Failed",
            Success = true,
            FileExists = true,
            LooksLikeMp4 = true,
            LastError = "stale_nonterminal_receipt_after_restart"
        };

        MaterialLibraryScanner.NormalizeSuccessfulMaterial(item);

        Assert.True(item.Success);
        Assert.Equal("Completed", item.Status);
        Assert.Equal("", item.LastError);
    }
}
