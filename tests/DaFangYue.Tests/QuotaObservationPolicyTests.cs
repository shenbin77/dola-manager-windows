using System;
using Xunit;

namespace DaFangYue.Tests;

public class QuotaObservationPolicyTests
{
    private static readonly DateTime Now = new(2026, 7, 10, 12, 0, 0, DateTimeKind.Local);

    [Fact]
    public void UnconfirmedCachedBaseline_IsNotReportedAsPlatformTruth()
    {
        Assert.Equal(-1, QuotaObservationPolicy.ResolveRawPlatformRemaining(6, null, false, Now));
    }

    [Fact]
    public void YesterdayPlatformObservation_ExpiresToUnknown()
    {
        Assert.Equal(-1, QuotaObservationPolicy.ResolveRawPlatformRemaining(2, Now.AddDays(-1), false, Now));
    }

    [Fact]
    public void TodayPlatformObservation_RemainsPlatformTruth()
    {
        Assert.Equal(2, QuotaObservationPolicy.ResolveRawPlatformRemaining(2, Now.AddMinutes(-5), false, Now));
    }

    [Fact]
    public void TodayExhaustionEvent_OverridesCachedValue()
    {
        Assert.Equal(0, QuotaObservationPolicy.ResolveRawPlatformRemaining(6, null, true, Now));
    }
}
