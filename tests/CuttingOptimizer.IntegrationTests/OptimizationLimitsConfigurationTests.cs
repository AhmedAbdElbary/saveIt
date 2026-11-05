using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CuttingOptimizer.IntegrationTests;

public class OptimizationLimitsConfigurationTests
{
    [Fact]
    public void Absent_configuration_uses_validated_defaults()
    {
        using var factory = Host();
        var server = factory.Services.GetRequiredService<ServerLimits>();
        Assert.Equal(1_000, server.Demand.MaximumDemandRows);
        Assert.Equal(10_000, server.Demand.MaximumExpandedPieces);
        Assert.Equal(1_000_000, server.MaximumCandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(10), server.MaximumExecutionTime);
    }

    [Fact]
    public void All_four_overrides_reach_singleton_domain_and_application_boundaries()
    {
        using var factory = Host(new Dictionary<string, string?>
        {
            ["OptimizationLimits:MaximumDemandRows"] = "2",
            ["OptimizationLimits:MaximumExpandedPieces"] = "3",
            ["OptimizationLimits:MaximumCandidateEvaluations"] = "4",
            ["OptimizationLimits:MaximumExecutionTime"] = "00:00:05"
        });
        var server = factory.Services.GetRequiredService<ServerLimits>();
        var demand = factory.Services.GetRequiredService<DemandLimits>();
        Assert.Same(server.Demand, demand);
        Assert.Same(server, factory.Services.GetRequiredService<ServerLimits>());
        Assert.Equal(2, demand.MaximumDemandRows);
        Assert.Equal(3, demand.MaximumExpandedPieces);
        var effective = EffectiveExecutionLimits.Create(serverLimits: server).Value!;
        Assert.Equal(4, effective.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(5), effective.ExecutionTime);
        Assert.False(EffectiveExecutionLimits.Create(new(5, TimeSpan.FromSeconds(5)), server).IsSuccess);

        var unit = LengthUnit.Millimeter;
        var length = LengthOperations.FromInternalUnits(1, unit, false);
        var settings = new CuttingSettings(unit, length, default, KerfAccountingMode.ActualCut, default);
        Assert.True(CuttingProblemFactory.Create("m", "p", settings, [new("a", length, 3)], demand).IsSuccess);
        Assert.False(CuttingProblemFactory.Create("m", "p", settings, [new("a", length, 4)], demand).IsSuccess);
        Assert.False(CuttingProblemFactory.Create("m", "p", settings,
            [new("a", length, 1), new("b", length, 1), new("c", length, 1)], demand).IsSuccess);

        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        configuration["OptimizationLimits:MaximumDemandRows"] = "99";
        ((IConfigurationRoot)configuration).Reload();
        Assert.Same(server, factory.Services.GetRequiredService<ServerLimits>());
        Assert.Equal(2, demand.MaximumDemandRows);
    }

    [Fact]
    public void Partial_configuration_keeps_only_omitted_properties_at_defaults()
    {
        using var factory = Host(new Dictionary<string, string?>
        {
            ["OptimizationLimits:MaximumDemandRows"] = "2000"
        });
        var server = factory.Services.GetRequiredService<ServerLimits>();
        Assert.Equal(2000, server.Demand.MaximumDemandRows);
        Assert.Equal(10_000, server.Demand.MaximumExpandedPieces);
        Assert.Equal(1_000_000, server.MaximumCandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(10), server.MaximumExecutionTime);
    }

    [Fact]
    public void Environment_provider_supports_all_four_overrides_above_defaults()
    {
        var prefix = $"LimitsTest{Guid.NewGuid():N}_";
        var values = new Dictionary<string, string>
        {
            ["OptimizationLimits__MaximumDemandRows"] = "2000",
            ["OptimizationLimits__MaximumExpandedPieces"] = "20000",
            ["OptimizationLimits__MaximumCandidateEvaluations"] = "2000000",
            ["OptimizationLimits__MaximumExecutionTime"] = "00:00:20"
        };
        try
        {
            foreach (var (key, value) in values) Environment.SetEnvironmentVariable(prefix + key, value);
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) => configuration.AddEnvironmentVariables(prefix)));
            var server = factory.Services.GetRequiredService<ServerLimits>();
            Assert.Equal(2000, server.Demand.MaximumDemandRows);
            Assert.Equal(20000, server.Demand.MaximumExpandedPieces);
            Assert.Equal(2000000, server.MaximumCandidateEvaluations);
            Assert.Equal(TimeSpan.FromSeconds(20), server.MaximumExecutionTime);
        }
        finally
        {
            foreach (var key in values.Keys) Environment.SetEnvironmentVariable(prefix + key, null);
        }
    }

    public static IEnumerable<object?[]> InvalidConfiguration()
    {
        foreach (var key in new[] { "MaximumDemandRows", "MaximumExpandedPieces", "MaximumCandidateEvaluations" })
        {
            foreach (var value in new string?[] { null, "", " ", "0", "-1", "no", "1.5", "9223372036854775808" })
                yield return [$"OptimizationLimits:{key}", value];
        }

        foreach (var value in new string?[] { null, "", " ", "00:00:00", "-00:00:01", "no", "999999999999:00:00" })
            yield return ["OptimizationLimits:MaximumExecutionTime", value];
        yield return ["OptimizationLimits:MaximumDemandRows", "2147483648"];
        yield return ["OptimizationLimits:Unknown", "1"];
        yield return ["OptimizationLimits:MaximumDemandRows:Nested", "1"];
        yield return ["OptimizationLimits", "scalar"];
    }

    [Theory]
    [MemberData(nameof(InvalidConfiguration))]
    public void Invalid_configuration_fails_host_start_before_first_request(string key, string? value)
    {
        using var factory = Host(new Dictionary<string, string?> { [key] = value });
        Assert.ThrowsAny<Exception>(() => _ = factory.Services);
    }

    private static WebApplicationFactory<Program> Host(Dictionary<string, string?>? values = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(values ?? [])));
    }
}
