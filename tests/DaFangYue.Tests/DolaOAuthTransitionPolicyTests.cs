using Xunit;

namespace DaFangYue.Tests;

public class DolaOAuthTransitionPolicyTests
{
    [Theory]
    [InlineData("https://accounts.google.com.sg/accounts/SetSID", "")]
    [InlineData("https://accounts.google.com/CheckCookie", "")]
    [InlineData("https://www.dola.com/chat/?from_login=1", "")]
    public void ShouldWaitForSettlement_KnownTransitionOrBlankLoadingPage_ReturnsTrue(string url, string pageText)
    {
        Assert.True(DolaGoogleAutoLogin.ShouldWaitForOAuthSettlement(url, pageText));
    }

    [Fact]
    public void ShouldWaitForSettlement_VisibleUnknownChallenge_ReturnsFalse()
    {
        Assert.False(DolaGoogleAutoLogin.ShouldWaitForOAuthSettlement(
            "https://accounts.google.com/signin/challenge/unknown",
            "Please confirm an unavailable security method"));
    }

    [Theory]
    [InlineData("https://accounts.google.com/v3/signin/identifier", true)]
    [InlineData("https://accounts.google.com.sg/accounts/SetSID", true)]
    [InlineData("https://workspace.google.com/terms", true)]
    [InlineData("https://www.dola.com/auth/callback#iss=https://accounts.google.com", false)]
    [InlineData("https://www.dola.com/chat/?issuer=accounts.google.com", false)]
    public void GoogleContinuation_UsesRealHostInsteadOfCallbackFragment(string url, bool expected)
    {
        Assert.Equal(expected, DolaGoogleAutoLogin.IsGoogleOAuthContinuationUrl(url));
    }

    [Theory]
    [InlineData("https://www.dola.com/auth/callback#state=abc&iss=https://accounts.google.com", true)]
    [InlineData("https://www.dola.com/chat/?from_login=1", false)]
    [InlineData("https://accounts.google.com/accounts/SetSID", false)]
    public void DolaCallback_UsesDolaHostAndCallbackPath(string url, bool expected)
    {
        Assert.Equal(expected, DolaGoogleAutoLogin.IsDolaOAuthCallbackUrl(url));
    }
}
