using Xunit;

namespace DaFangYue.Tests;

public class DolaSessionEvidencePolicyTests
{
	[Theory]
	[InlineData("composer_only")]
	[InlineData("history_only")]
	[InlineData("unknown")]
	public void ResolveBrowserState_WeakPageEvidence_IsUnknown(string state)
	{
		Assert.Null(DolaSessionEvidencePolicy.ResolveBrowserState(state));
	}

	[Theory]
	[InlineData("logged_in", true)]
	[InlineData("logged_out", false)]
	public void ResolveBrowserState_StrongEvidence_IsDefinitive(string state, bool expected)
	{
		Assert.Equal(expected, DolaSessionEvidencePolicy.ResolveBrowserState(state));
	}
}
