using System.Reflection;
using System.Text.Json;
using Xunit;

namespace DaFangYue.Tests;

/// <summary>
/// Cluster C 回归：DolaCdpApiClient 的 VideoRetryPolicy 默认参数、抖动退避计算（CalcBackoffMs，经反射调用私有静态方法）、
/// 以及 DolaCdpApiResult.IsPlatformTimeout 语义。不触发任何网络/WebView2。
/// </summary>
public class DolaCdpApiClientTests
{
    [Fact]
    public void BuildGenerateRequestJson_ForwardsAuthoritativeGenerationSpec()
    {
        var json = DolaCdpApiClient.BuildGenerateRequestJson(new VideoTask
        {
            Prompt = "test",
            Duration = "10",
            Ratio = "16:9"
        });

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(10, doc.RootElement.GetProperty("Duration").GetInt32());
        Assert.Equal("16:9", doc.RootElement.GetProperty("Ratio").GetString());
    }

    [Fact]
    public void BuildGenerateRequestJson_InvalidDuration_DoesNotFallBackToFifteenSeconds()
    {
        var task = new VideoTask { Prompt = "test", Duration = "bad", Ratio = "16:9" };

        Assert.Throws<ArgumentException>(() => DolaCdpApiClient.BuildGenerateRequestJson(task));
    }

    // VideoRetryPolicy 公有默认参数
    [Fact]
    public void VideoRetryPolicy_Defaults()
    {
        var p = new VideoRetryPolicy();
        Assert.Equal(3, p.MaxRetries);
        Assert.Equal(2000, p.BaseBackoffMs);
        Assert.Equal(0.3, p.Jitter, 6);
        Assert.Equal(1200, p.PollMaxSeconds);
    }

    // IsPlatformTimeout 语义：Fail(..., isPlatformTimeout:true) 应置位
    [Fact]
    public void DolaCdpApiResult_Fail_PlatformTimeoutTrue()
    {
        var r = DolaCdpApiResult.Fail("平台超时", "task1", isPlatformTimeout: true);
        Assert.False(r.Success);
        Assert.Equal("平台超时", r.Error);
        Assert.Equal("task1", r.TaskId);
        Assert.True(r.IsPlatformTimeout);
    }

    [Fact]
    public void DolaCdpApiResult_Fail_DefaultPlatformTimeoutFalse()
    {
        var r = DolaCdpApiResult.Fail("普通错误");
        Assert.False(r.IsPlatformTimeout);
        Assert.Null(r.TaskId);
    }

    [Fact]
    public void DolaCdpApiResult_Ok_IsPlatformTimeoutFalse()
    {
        var r = DolaCdpApiResult.Ok("taskA", "http://x/file", null, 100);
        Assert.True(r.Success);
        Assert.False(r.IsPlatformTimeout);
    }

    // CalcBackoffMs：Jitter=0 时确定性 = BaseBackoffMs * attempt * multiplier
    [Fact]
    public void CalcBackoffMs_JitterZero_Deterministic()
    {
        var method = GetCalcBackoffMs();
        var policy = new VideoRetryPolicy { Jitter = 0.0 };

        Assert.Equal(2000, (int)method.Invoke(null, new object[] { policy, 1, 1.0 })!);
        Assert.Equal(4000, (int)method.Invoke(null, new object[] { policy, 2, 1.0 })!);
        Assert.Equal(6000, (int)method.Invoke(null, new object[] { policy, 2, 1.5 })!);
    }

    // CalcBackoffMs：Jitter>0 时结果应落在 [base*(1-J), base*(1+J)] 区间内
    [Fact]
    public void CalcBackoffMs_JitterBounds()
    {
        var method = GetCalcBackoffMs();
        var policy = new VideoRetryPolicy { Jitter = 0.3 };
        const int baseMs = 2000;
        for (int i = 0; i < 50; i++)
        {
            int r = (int)method.Invoke(null, new object[] { policy, 1, 1.0 })!;
            Assert.InRange(r, (int)(baseMs * 0.7), (int)(baseMs * 1.3));
        }
    }

    private static MethodInfo GetCalcBackoffMs()
    {
        var m = typeof(DolaCdpApiClient).GetMethod("CalcBackoffMs",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(m);
        return m!;
    }
}
