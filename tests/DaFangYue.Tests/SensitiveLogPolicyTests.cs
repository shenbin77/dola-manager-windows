using Xunit;

namespace DaFangYue.Tests;

public class SensitiveLogPolicyTests
{
	[Fact]
	public void Redact_PreservesJsonAndMultipleUrlStructure()
	{
		var input = "{\"url\":\"https://cdn.example/video.mp4?msToken=secret&x=1\",\"next\":\"https://cdn.example/a?dy_q=secret#part\",\"ok\":true}";

		var output = SensitiveLogPolicy.Redact(input);

		Assert.DoesNotContain("msToken=secret", output);
		Assert.DoesNotContain("dy_q=secret", output);
		Assert.Contains("\",\"next\":\"", output);
		Assert.EndsWith("\",\"ok\":true}", output);
	}
    [Fact]
    public void Redact_RemovesOAuthTokensAndBearerValues()
    {
        var input = "https://www.dola.com/auth/callback#state=abc&access_token=secret-token&id_token=secret-id Authorization: Bearer bearer-secret";

        var output = SensitiveLogPolicy.Redact(input);

        Assert.DoesNotContain("secret-token", output);
        Assert.DoesNotContain("secret-id", output);
        Assert.DoesNotContain("bearer-secret", output);
		Assert.Contains("#[REDACTED_FRAGMENT]", output);
		Assert.Contains("Bearer [REDACTED]", output);
    }
}
