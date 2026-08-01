using Xunit;

namespace DaFangYue.Tests;

public class AccountNavigationPolicyTests
{
    [Theory]
    [InlineData("https://www.dola.com/chat/?from_logout=1")]
    [InlineData("https://www.dola.com/chat?foo=bar&from_logout=1")]
    public void DolaLogoutRoute_IsNeverPersistedOrRestored(string url)
    {
        Assert.False(AccountNavigationPolicy.ShouldPersistUrlForAccount(url, AccountType.Dola));
        Assert.Equal(
            AccountNavigationPolicy.GetDefaultHomeUrl(AccountType.Dola),
            AccountNavigationPolicy.NormalizeUrlForAccount(url, AccountType.Dola));
    }

    [Theory]
    [InlineData("https://www.dola.com/chat/")]
    [InlineData("https://www.dola.com/chat/?from_login=1")]
    public void DolaUsableRoute_RemainsPersistable(string url)
    {
        Assert.True(AccountNavigationPolicy.ShouldPersistUrlForAccount(url, AccountType.Dola));
        Assert.Equal(url, AccountNavigationPolicy.NormalizeUrlForAccount(url, AccountType.Dola));
    }
}
