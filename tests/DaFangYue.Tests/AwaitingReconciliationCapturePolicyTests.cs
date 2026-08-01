using System;
using System.Text.Json;
using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class AwaitingReconciliationCapturePolicyTests
{
    [Fact]
    public void Refresh_IsLowFrequencyAndBounded()
    {
        var now = new DateTime(2026, 7, 15, 20, 0, 0);
        var task = new VideoTask { Status = TaskStatus.AwaitingReconciliation };
        Assert.True(AwaitingReconciliationCapturePolicy.ShouldRefresh(task, now));

        AwaitingReconciliationCapturePolicy.RecordRefresh(task, now);
        Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(task, now.AddMinutes(1)));
        Assert.True(AwaitingReconciliationCapturePolicy.ShouldRefresh(task, now.AddMinutes(2)));

        AwaitingReconciliationCapturePolicy.RecordRefresh(task, now.AddMinutes(2));
        AwaitingReconciliationCapturePolicy.RecordRefresh(task, now.AddMinutes(4));
        Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(task, now.AddHours(1)));
    }

    [Fact]
    public void RefreshBound_SurvivesReceiptSerializationAndRestart()
    {
        var last = new DateTime(2026, 7, 15, 20, 4, 0);
        var original = new VideoTask
        {
            Status = TaskStatus.AwaitingReconciliation,
            ReconciliationCaptureRefreshCount = AwaitingReconciliationCapturePolicy.MaxRefreshes,
            LastReconciliationCaptureRefreshAt = last
        };
        var restored = JsonSerializer.Deserialize<VideoTask>(JsonSerializer.Serialize(original));

        Assert.NotNull(restored);
        Assert.Equal(AwaitingReconciliationCapturePolicy.MaxRefreshes, restored!.ReconciliationCaptureRefreshCount);
        Assert.Equal(last, restored.LastReconciliationCaptureRefreshAt);
        Assert.False(AwaitingReconciliationCapturePolicy.ShouldRefresh(restored, last.AddDays(1)));
        Assert.Equal(TaskStatus.AwaitingReconciliation, restored.Status);
    }
}