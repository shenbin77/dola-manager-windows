using Xunit;

namespace DaFangYue.Tests;

public class TaskExecutionConfigTests
{
    [Fact]
    public void Defaults_AreConservative()
    {
        var config = new TaskExecutionConfig();

        Assert.Equal(12, TaskExecutionConfig.MaxSupportedConcurrency);
        Assert.Equal(1, config.EffectiveMaxConcurrency);
        Assert.Equal(1, config.PerAccountConcurrency);
        Assert.True(config.EffectiveJitterMaxSeconds >= config.EffectiveJitterMinSeconds);
        Assert.True(config.EffectivePerAccountCooldownSeconds >= 0);
    }

    [Theory]
    [InlineData(-2, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(8, 8)]
    [InlineData(9, 9)]
    [InlineData(10, 10)]
    [InlineData(12, 12)]
    [InlineData(13, 12)]
    public void MaxConcurrency_IsClampedToSupportedRange(int configured, int expected)
    {
        var config = new TaskExecutionConfig { MaxConcurrency = configured };

        Assert.Equal(expected, config.EffectiveMaxConcurrency);
    }

    [Fact]
    public void InvalidTimingValues_AreNormalized()
    {
        var config = new TaskExecutionConfig
        {
            JitterMinSeconds = -5,
            JitterMaxSeconds = -10,
            PerAccountCooldownSeconds = -1
        };

        Assert.Equal(0, config.EffectiveJitterMinSeconds);
        Assert.Equal(0, config.EffectiveJitterMaxSeconds);
        Assert.Equal(0, config.EffectivePerAccountCooldownSeconds);
    }

    [Fact]
    public void JitterMaximum_CannotBeBelowMinimum()
    {
        var config = new TaskExecutionConfig
        {
            JitterMinSeconds = 30,
            JitterMaxSeconds = 10
        };

        Assert.Equal(30, config.EffectiveJitterMinSeconds);
        Assert.Equal(30, config.EffectiveJitterMaxSeconds);
    }
}
