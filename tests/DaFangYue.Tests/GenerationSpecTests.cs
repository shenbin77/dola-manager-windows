using Xunit;

namespace DaFangYue.Tests;

public class GenerationSpecTests
{
    [Theory]
    [InlineData("10", "10")]
    [InlineData("10s", "10")]
    [InlineData(" 10S ", "10")]
    public void TryNormalizeDuration_AcceptsSupportedValues(string input, string expected)
    {
        Assert.True(GenerationSpec.TryNormalizeDuration(input, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("8")]
    [InlineData("15 seconds")]
    [InlineData("bad")]
    public void TryNormalizeDuration_RejectsUnsupportedValues(string input)
    {
        Assert.False(GenerationSpec.TryNormalizeDuration(input, out _));
    }

    [Theory]
    [InlineData("16:9", "16:9")]
    [InlineData("16：9", "16:9")]
    [InlineData(" 9:16 ", "9:16")]
    public void TryNormalizeRatio_AcceptsSupportedValues(string input, string expected)
    {
        Assert.True(GenerationSpec.TryNormalizeRatio(input, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("16/9")]
    [InlineData("wide")]
    [InlineData("2:1")]
    public void TryNormalizeRatio_RejectsUnsupportedValues(string input)
    {
        Assert.False(GenerationSpec.TryNormalizeRatio(input, out _));
    }
}
