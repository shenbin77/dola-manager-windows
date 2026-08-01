using Xunit;

namespace DaFangYue.Tests;

public class TaskDispatchPolicyTests
{
    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(2, 0, 2)]
    [InlineData(2, 1, 1)]
    [InlineData(2, 2, 0)]
    [InlineData(9, 1, 8)]
    [InlineData(10, 1, 9)]
    [InlineData(13, 1, 11)]
    public void AvailableSlots_UsesClampedConcurrency(int configured, int running, int expected)
    {
        var config = new TaskExecutionConfig { MaxConcurrency = configured };

        Assert.Equal(expected, TaskDispatchPolicy.AvailableSlots(config, running));
    }

    [Theory]
    [InlineData(9, 0, 9)]
    [InlineData(10, 0, 10)]
    [InlineData(13, 0, 12)]
    public void AvailableSlots_DirectOverloadUsesSupportedRange(int concurrency, int running, int expected)
    {
        Assert.Equal(expected, TaskDispatchPolicy.AvailableSlots(concurrency, running));
    }


    [Fact]
    public void Jitter_IsOnlyAppliedWhenAnotherTaskIsAlreadyRunning()
    {
        Assert.False(TaskDispatchPolicy.ShouldApplyStartJitter(runningBeforeStart: 0));
        Assert.True(TaskDispatchPolicy.ShouldApplyStartJitter(runningBeforeStart: 1));
    }
}
