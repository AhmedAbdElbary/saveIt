using CuttingOptimizer.Application.Execution;

namespace CuttingOptimizer.UnitTests;

public class ExecutionLimitsTests
{
    [Fact]
    public void Missing_requests_use_only_the_approved_execution_ceilings()
    {
        var result = EffectiveExecutionLimits.Create();
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
        Assert.Equal(1_000_000, result.Value!.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(10), result.Value.ExecutionTime);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(999_999, 99_999_999)]
    [InlineData(1_000_000, 100_000_000)]
    public void Smaller_positive_and_exact_ceiling_requests_are_preserved(long evaluations, long ticks)
    {
        var requested = new RequestedExecutionLimits(evaluations, TimeSpan.FromTicks(ticks));
        var result = EffectiveExecutionLimits.Create(requested);
        Assert.True(result.IsSuccess);
        Assert.Equal(requested.CandidateEvaluations, result.Value!.CandidateEvaluations);
        Assert.Equal(requested.ExecutionTime, result.Value.ExecutionTime);
    }

    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1_000_001)]
    [InlineData(long.MaxValue)]
    public void Candidate_limits_are_rejected_not_clamped(long evaluations)
    {
        var result = EffectiveExecutionLimits.Create(new(evaluations, TimeSpan.FromSeconds(1)));
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Equal("requestedLimits.candidateEvaluations", Assert.Single(result.Errors).Field);
    }

    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(100_000_001)]
    [InlineData(long.MaxValue)]
    public void Time_limits_are_rejected_not_clamped(long ticks)
    {
        var result = EffectiveExecutionLimits.Create(new(1, TimeSpan.FromTicks(ticks)));
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Equal("requestedLimits.executionTime", Assert.Single(result.Errors).Field);
    }

    [Fact]
    public void Both_invalid_limits_are_reported_and_contracts_are_immutable()
    {
        Assert.Equal(2, EffectiveExecutionLimits.Create(new(0, TimeSpan.Zero)).Errors.Count);
        foreach (var type in new[] { typeof(RequestedExecutionLimits), typeof(EffectiveExecutionLimits) })
        {
            Assert.All(type.GetProperties(), property => Assert.False(property.SetMethod?.IsPublic ?? false));
        }

        Assert.Empty(typeof(EffectiveExecutionLimits).GetConstructors());
        Assert.All(Assert.Single(typeof(RequestedExecutionLimits).GetConstructors()).GetParameters(),
            parameter => Assert.False(parameter.IsOptional));
    }
}
