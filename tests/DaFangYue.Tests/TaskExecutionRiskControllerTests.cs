using System;
using Xunit;

namespace DaFangYue.Tests;

public class TaskExecutionRiskControllerTests
{
    [Fact]
    public void DefaultState_AllowsOnlyOneWorker()
    {
        var controller = new TaskExecutionRiskController(new TaskExecutionRiskState());
        var config = new TaskExecutionConfig { MaxConcurrency = 9 };

        Assert.Equal(1, controller.GetEffectiveConcurrency(config));
    }

    [Fact]
    public void Qualification_RequiresEvidenceAndClampsToSupportedMaximum()
    {
        var state = new TaskExecutionRiskState();
        var controller = new TaskExecutionRiskController(state);

        Assert.False(controller.QualifyConcurrency(2, ""));
        Assert.True(controller.QualifyConcurrency(13, "account pool qualification passed"));
        Assert.Equal(12, state.QualifiedConcurrency);
        Assert.Equal(12, state.EffectiveConcurrency);
        Assert.Equal(12, controller.GetEffectiveConcurrency(new TaskExecutionConfig { MaxConcurrency = 12 }));
        Assert.NotNull(state.QualifiedAt);
    }


    [Fact]
    public void Downgrade_PersistsAcrossControllerRecreation()
    {
        var state = new TaskExecutionRiskState();
        var first = new TaskExecutionRiskController(state);
        first.QualifyConcurrency(9, "qualification evidence");

        first.DowngradeToConservative("captcha detected");
        var afterRestart = new TaskExecutionRiskController(state);

        Assert.Equal(1, afterRestart.GetEffectiveConcurrency(new TaskExecutionConfig { MaxConcurrency = 9 }));
        Assert.Equal("captcha detected", state.DowngradeReason);
        Assert.NotNull(state.DowngradedAt);
    }

    [Fact]
	public void AccountFailure_QuarantinesUntilDeadlineAndIncrementsCounter()
    {
        var now = new DateTimeOffset(2026, 7, 10, 12, 0, 0, TimeSpan.Zero);
		var state = new TaskExecutionRiskState();
		var controller = new TaskExecutionRiskController(state, () => now);
		controller.QualifyConcurrency(9, "qualification evidence");

        controller.ReportAccountFailure("account-a", "rate limit", TimeSpan.FromHours(1));

        Assert.True(controller.IsAccountQuarantined("account-a"));
        Assert.Equal(1, state.Accounts["account-a"].FailureCount);

        now = now.AddHours(1);

		Assert.False(controller.IsAccountQuarantined("account-a"));
		Assert.Equal(9, controller.GetEffectiveConcurrency(new TaskExecutionConfig { MaxConcurrency = 9 }));
	}
}
