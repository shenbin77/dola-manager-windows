using Xunit;

namespace DaFangYue.Tests;

public class SessionObservationPolicyTests
{
    [Fact]
    public void Resolve_TransientLoggedOutThenAlive_ReturnsAlive()
    {
        Assert.True(SessionObservationPolicy.Resolve(new bool?[] { false, false, true }, 3));
    }

    [Fact]
    public void Resolve_SingleLoggedOutSample_DoesNotConfirmLogout()
    {
        Assert.Null(SessionObservationPolicy.Resolve(new bool?[] { false }, 3));
    }

    [Fact]
    public void Resolve_ThreeLoggedOutSamples_ConfirmsLogout()
    {
        Assert.False(SessionObservationPolicy.Resolve(new bool?[] { false, false, false }, 3));
    }

    [Fact]
    public void Resolve_UnknownMixedWithLogout_DoesNotConfirmLogout()
    {
        Assert.Null(SessionObservationPolicy.Resolve(new bool?[] { false, null, false }, 3));
    }
}
