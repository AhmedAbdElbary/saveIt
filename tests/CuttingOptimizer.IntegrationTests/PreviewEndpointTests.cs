using System.Net;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CuttingOptimizer.IntegrationTests;

public class PreviewEndpointTests
{
    [Fact]
    public async Task Post_preview_compares_100_3_99_full_versus_partial_and_echoes_revision()
    {
        using var factory = CreateHost();
        using var client = factory.CreateClient();

        var fullJson = BuildPreviewJson(
            inputRevision: 7,
            unit: "mm",
            stockLength: "100",
            bladeWidth: "3",
            kerfAccountingMode: "ActualCut",
            minReusableRemnant: "10",
            boundaryPolicy: "RequireFullKerf",
            demandJson: """[{ "lineId": "S1", "length": "99", "quantity": 1 }]""",
            activeSetting: "actualCutBoundaryPolicy");

        using var fullResp = await client.SendAsync(CreatePostJson(fullJson));
        Assert.Equal(HttpStatusCode.OK, fullResp.StatusCode);
        Assert.Equal("application/json", fullResp.Content.Headers.ContentType?.MediaType);
        var full = DeserializePreview(await fullResp.Content.ReadAsStringAsync());

        Assert.Equal(ApiContractConstants.SchemaVersion, full.SchemaVersion);
        Assert.Equal(7, full.InputRevision);
        Assert.True(full.IsIllustrative);
        Assert.False(full.IsOptimizationResult);
        Assert.Equal("actualCutBoundaryPolicy", full.ActiveSetting);
        Assert.Equal("Infeasible", full.EvaluationStatus);
        Assert.Equal("Infeasible", Assert.Single(full.Placements).Status);
        Assert.Equal("FullKerfDoesNotFit", Assert.Single(full.Placements).FailureReason);
        Assert.True(full.Bar.IsMaterialBalanced);

        var partialJson = BuildPreviewJson(
            inputRevision: 8,
            unit: "mm",
            stockLength: "100",
            bladeWidth: "3",
            kerfAccountingMode: "ActualCut",
            minReusableRemnant: "10",
            boundaryPolicy: "AllowPartialKerfAtStockEnd",
            demandJson: """[{ "lineId": "S1", "length": "99", "quantity": 1 }]""",
            activeSetting: "actualCutBoundaryPolicy");

        using var partialResp = await client.SendAsync(CreatePostJson(partialJson));
        Assert.Equal(HttpStatusCode.OK, partialResp.StatusCode);
        var partial = DeserializePreview(await partialResp.Content.ReadAsStringAsync());

        Assert.Equal(8, partial.InputRevision);
        Assert.Equal("Feasible", partial.EvaluationStatus);
        var placement = Assert.Single(partial.Placements);
        Assert.Equal("Placed", placement.Status);
        Assert.Equal("1", placement.AccountedKerf!.DisplayValue);
        Assert.Equal("2", placement.BladeOverhang!.DisplayValue);
        Assert.Equal("3", partial.Bar.ConfiguredBladeWidth.DisplayValue);
        Assert.Equal("1", partial.Bar.AccountedKerf.DisplayValue);
        Assert.True(partial.Bar.IsMaterialBalanced);
        Assert.Contains(partial.Segments, static s => s.SegmentType == "BladeOverhang" && s.IsOverhang && s.StartPosition.DisplayValue == "100" && s.EndPosition.DisplayValue == "102");
        Assert.Equal(10, partial.SettingFeedback.Count);
        Assert.True(partial.ObjectiveWorkedComparison.IsIllustrative);
        Assert.False(partial.ObjectiveWorkedComparison.IsComputedOptimum);
        Assert.True(partial.BoundaryPolicyExample.IsIllustrative);
        Assert.Equal(3, partial.BoundaryPolicyExample.Cases.Count);
    }

    [Fact]
    public async Task Post_preview_runs_without_optimizer_job_usage_or_persistence_services_registered()
    {
        using var factory = CreateHost();
        var descriptors = factory.Services.GetRequiredService<IServiceProviderIsService>();
        Assert.True(descriptors.IsService(typeof(PreviewEvaluator)));
        Assert.False(descriptors.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobSubmissionPort)));
        Assert.False(descriptors.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobExecutionLeasePort)));
        Assert.False(descriptors.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobFinalizationPort)));
        Assert.False(descriptors.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobCancellationPort)));
        Assert.False(descriptors.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobRecoveryPort)));
        Assert.False(descriptors.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobQueryPort)));

        using var client = factory.CreateClient();
        var json = BuildPreviewJson(
            inputRevision: 1,
            unit: "mm",
            stockLength: "120",
            bladeWidth: "3",
            kerfAccountingMode: "ActualCut",
            minReusableRemnant: "10",
            startTrim: "5",
            endTrim: "5",
            demandJson: """[{ "lineId": "A", "length": "50", "quantity": 1 }, { "lineId": "B", "length": "54", "quantity": 1 }]""");

        using var response = await client.SendAsync(CreatePostJson(json));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = DeserializePreview(await response.Content.ReadAsStringAsync());

        Assert.Equal("Feasible", preview.EvaluationStatus);
        Assert.Equal("110", preview.Bar.UsableLength.DisplayValue);
        Assert.Equal("104", preview.Bar.PiecesLength.DisplayValue);
        Assert.Equal("6", preview.Bar.AccountedKerf.DisplayValue);
        Assert.Equal("120", preview.Bar.AccountedMaterialLength.DisplayValue);
        Assert.True(preview.Bar.IsMaterialBalanced);
    }

    [Fact]
    public async Task Minimal_standalone_di_container_without_trusted_owner_evaluates_preview()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddPreviewEvaluation();

        await using var provider = services.BuildServiceProvider();
        var evaluator = provider.GetRequiredService<PreviewEvaluator>();
        Assert.Null(provider.GetService<TrustedOwnerContext>());
        Assert.Null(provider.GetService<CuttingOptimizer.Application.Jobs.IJobSubmissionPort>());

        var json = BuildPreviewJson(
            inputRevision: 42,
            unit: "mm",
            stockLength: "10000000",
            bladeWidth: "3",
            kerfAccountingMode: "ActualCut",
            minReusableRemnant: "0",
            boundaryPolicy: "AllowPartialKerfAtStockEnd",
            demandJson: """[{ "lineId": "MAX", "length": "9999999", "quantity": 1 }]""");

        var mapped = PreviewContractMapper.EvaluateJson(Encoding.UTF8.GetBytes(json), evaluator);
        Assert.True(mapped.IsSuccess);
        Assert.Equal(42, mapped.Response!.InputRevision);
        var overhang = Assert.Single(mapped.Response.Segments, static s => s.SegmentType == "BladeOverhang");
        Assert.Equal("10000000", overhang.StartPosition.DisplayValue);
        Assert.Equal("10000002", overhang.EndPosition.DisplayValue);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{invalid")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":1,}")]
    public async Task Malformed_json_returns_400_invalid_json(string payload)
    {
        using var factory = CreateHost();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreatePostJson(payload));
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.InvalidJson);
    }

    [Fact]
    public async Task Unknown_duplicate_owner_override_and_explicit_null_optional_setting_return_400()
    {
        using var factory = CreateHost();
        using var client = factory.CreateClient();

        var withOwner = """
            {
              "schemaVersion": 1,
              "inputRevision": 1,
              "ownerId": "attacker",
              "unit": "mm",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "sampleDemand": [{ "lineId": "A", "length": "48", "quantity": 1 }]
            }
            """;
        using var ownerResp = await client.SendAsync(CreatePostJson(withOwner));
        var ownerProblem = await ReadProblemAsync(ownerResp);
        AssertProblemEnvelope(ownerProblem, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(ownerProblem.Errors, static e => e.Field == "ownerId" && e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);

        var duplicateProp = """
            {
              "schemaVersion": 1,
              "inputRevision": 1,
              "inputRevision": 2,
              "unit": "mm",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "sampleDemand": [{ "lineId": "A", "length": "48", "quantity": 1 }]
            }
            """;
        using var dupResp = await client.SendAsync(CreatePostJson(duplicateProp));
        var dupProblem = await ReadProblemAsync(dupResp);
        AssertProblemEnvelope(dupProblem, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(dupProblem.Errors, static e => e.Field == "inputRevision" && e.Code == ApiContractConstants.FieldErrorCodes.DuplicateProperty);

        var explicitNull = """
            {
              "schemaVersion": 1,
              "inputRevision": 1,
              "unit": "mm",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "startTrim": null, "minReusableRemnant": "10" },
              "sampleDemand": [{ "lineId": "A", "length": "48", "quantity": 1 }]
            }
            """;
        using var nullResp = await client.SendAsync(CreatePostJson(explicitNull));
        var nullProblem = await ReadProblemAsync(nullResp);
        AssertProblemEnvelope(nullProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(nullProblem.Errors, static e => e.Field == "settings.startTrim");
    }

    [Fact]
    public async Task Invalid_settings_precision_revision_active_setting_and_sample_caps_return_400()
    {
        using var factory = CreateHost();
        using var client = factory.CreateClient();

        var offGrid = BuildPreviewJson(1, "mm", "100.001", "3", "ActualCut", "10", demandJson: """[{ "lineId": "A", "length": "48", "quantity": 1 }]""");
        using var offGridResp = await client.SendAsync(CreatePostJson(offGrid));
        var offGridProblem = await ReadProblemAsync(offGridResp);
        AssertProblemEnvelope(offGridProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(offGridProblem.Errors, static e => e.Field == "settings.stockLength" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidLengthPrecision);

        var incompatible = BuildPreviewJson(1, "mm", "100", "3", "ConservativePerPiece", "10", boundaryPolicy: "AllowPartialKerfAtStockEnd", demandJson: """[{ "lineId": "A", "length": "48", "quantity": 1 }]""");
        using var incompatResp = await client.SendAsync(CreatePostJson(incompatible));
        var incompatProblem = await ReadProblemAsync(incompatResp);
        AssertProblemEnvelope(incompatProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(incompatProblem.Errors, static e => e.Field == "settings.actualCutBoundaryPolicy" && e.Code == ApiContractConstants.FieldErrorCodes.IncompatiblePolicy);

        var badRevAndFocus = BuildPreviewJson(-1, "mm", "100", "3", "ActualCut", "10", demandJson: """[{ "lineId": "A", "length": "48", "quantity": 1 }]""", activeSetting: "notASetting");
        using var badRevResp = await client.SendAsync(CreatePostJson(badRevAndFocus));
        var badRevProblem = await ReadProblemAsync(badRevResp);
        AssertProblemEnvelope(badRevProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(badRevProblem.Errors, static e => e.Field == "inputRevision" && e.Code == ApiContractConstants.FieldErrorCodes.OutOfRange);
        Assert.Contains(badRevProblem.Errors, static e => e.Field == "activeSetting" && e.Code == ApiContractConstants.FieldErrorCodes.UnsupportedEnumValue);

        var overExpanded = BuildPreviewJson(1, "mm", "100", "3", "ActualCut", "10", demandJson: """[{ "lineId": "A", "length": "1", "quantity": 33 }]""");
        using var overExpandedResp = await client.SendAsync(CreatePostJson(overExpanded));
        var overExpandedProblem = await ReadProblemAsync(overExpandedResp);
        AssertProblemEnvelope(overExpandedProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(overExpandedProblem.Errors, static e => e.Field == "sampleDemand" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);

        var twentyOneRows = string.Join(",", Enumerable.Range(1, PreviewLimits.MaxSampleRows + 1)
            .Select(static i => $"{{\"lineId\":\"R{i}\",\"length\":\"1\",\"quantity\":1}}"));
        var overRows = BuildPreviewJson(1, "mm", "100", "3", "ActualCut", "10", demandJson: $"[{twentyOneRows}]");
        using var overRowsResp = await client.SendAsync(CreatePostJson(overRows));
        var overRowsProblem = await ReadProblemAsync(overRowsResp);
        AssertProblemEnvelope(overRowsProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(overRowsProblem.Errors, static e => e.Field == "sampleDemand" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
    }

    [Fact]
    public async Task Oversized_payload_and_wrong_content_type_use_shared_http_boundary()
    {
        using var factory = CreateHost();
        using var client = factory.CreateClient();

        var prefix = "{\"schemaVersion\":1,\"inputRevision\":1,\"sampleLabel\":\"";
        var suffix = "\",\"unit\":\"mm\",\"settings\":{\"stockLength\":\"100\",\"bladeWidth\":\"3\",\"kerfAccountingMode\":\"ActualCut\",\"minReusableRemnant\":\"10\"},\"sampleDemand\":[{\"lineId\":\"A\",\"length\":\"10\",\"quantity\":1}]}";
        var overBytes = Encoding.UTF8.GetBytes(prefix + new string('x', ApiContractConstants.MaxRequestBodyBytes - prefix.Length - suffix.Length + 1) + suffix);

        using var overReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/preview")
        {
            Content = new ByteArrayContent(overBytes)
        };
        overReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var overResp = await client.SendAsync(overReq);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, overResp.StatusCode);
        AssertProblemEnvelope(await ReadProblemAsync(overResp), 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);

        using var wrongTypeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/preview")
        {
            Content = new StringContent("{}", Encoding.UTF8, "text/plain")
        };
        using var wrongTypeResp = await client.SendAsync(wrongTypeReq);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongTypeResp.StatusCode);
        AssertProblemEnvelope(await ReadProblemAsync(wrongTypeResp), 415, "unsupported_media_type");
    }

    [Fact]
    public async Task Direct_evaluate_json_accepts_exact_limit_and_rejects_one_byte_over_with_413()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddPreviewEvaluation();

        await using var provider = services.BuildServiceProvider();
        var evaluator = provider.GetRequiredService<PreviewEvaluator>();

        var baseJson = BuildPreviewJson(
            inputRevision: 9,
            unit: "mm",
            stockLength: "100",
            bladeWidth: "3",
            kerfAccountingMode: "ActualCut",
            minReusableRemnant: "10",
            demandJson: """[{ "lineId": "A", "length": "10", "quantity": 1 }]""");
        var baseLength = Encoding.UTF8.GetByteCount(baseJson);

        var exactBytes = Encoding.UTF8.GetBytes(baseJson + new string(' ', ApiContractConstants.MaxRequestBodyBytes - baseLength));
        Assert.Equal(ApiContractConstants.MaxRequestBodyBytes, exactBytes.Length);
        var exactResult = PreviewContractMapper.EvaluateJson(exactBytes, evaluator);
        Assert.True(exactResult.IsSuccess);
        Assert.Equal(9, exactResult.Response!.InputRevision);

        var overBytes = Encoding.UTF8.GetBytes(baseJson + new string(' ', ApiContractConstants.MaxRequestBodyBytes - baseLength + 1));
        Assert.Equal(ApiContractConstants.MaxRequestBodyBytes + 1, overBytes.Length);
        var overResult = PreviewContractMapper.EvaluateJson(overBytes, evaluator);
        Assert.False(overResult.IsSuccess);
        Assert.Null(overResult.Response);
        AssertProblemEnvelope(overResult.Error!, 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);
    }

    [Fact]
    public async Task Configured_stricter_server_limits_apply_to_preview_requested_limits_and_demand_caps()
    {
        using var factory = CreateHost(new Dictionary<string, string?>
        {
            ["OptimizationLimits:MaximumDemandRows"] = "1",
            ["OptimizationLimits:MaximumCandidateEvaluations"] = "500"
        });
        using var client = factory.CreateClient();

        var twoRows = BuildPreviewJson(
            1,
            "mm",
            "100",
            "3",
            "ActualCut",
            "10",
            demandJson: """[{ "lineId": "A", "length": "10", "quantity": 1 }, { "lineId": "B", "length": "10", "quantity": 1 }]""");
        using var rowsResp = await client.SendAsync(CreatePostJson(twoRows));
        var rowsProblem = await ReadProblemAsync(rowsResp);
        AssertProblemEnvelope(rowsProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(rowsProblem.Errors, static e => e.Field == "sampleDemand" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);

        var overEvalBudget = """
            {
              "schemaVersion": 1,
              "inputRevision": 1,
              "unit": "mm",
              "settings": {
                "stockLength": "100",
                "bladeWidth": "3",
                "kerfAccountingMode": "ActualCut",
                "minReusableRemnant": "10",
                "requestedLimits": {
                  "candidateEvaluations": 501,
                  "executionTime": "00:00:05"
                }
              },
              "sampleDemand": [{ "lineId": "A", "length": "10", "quantity": 1 }]
            }
            """;
        using var budgetResp = await client.SendAsync(CreatePostJson(overEvalBudget));
        var budgetProblem = await ReadProblemAsync(budgetResp);
        AssertProblemEnvelope(budgetProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(budgetProblem.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations");
    }

    [Fact]
    public async Task Post_preview_route_runs_without_trusted_owner_context_registered()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPreviewEvaluation();

        await using var app = builder.Build();
        app.UseApiV1Boundary();
        app.MapPreviewEndpoints();
        await app.StartAsync();

        var isService = app.Services.GetRequiredService<IServiceProviderIsService>();
        Assert.False(isService.IsService(typeof(TrustedOwnerContext)));
        Assert.False(isService.IsService(typeof(ApiBoundaryValidation)));
        Assert.False(isService.IsService(typeof(ApiV1EndpointBinding)));
        Assert.False(isService.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobSubmissionPort)));
        Assert.False(isService.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobExecutionLeasePort)));
        Assert.False(isService.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobFinalizationPort)));
        Assert.False(isService.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobCancellationPort)));
        Assert.False(isService.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobRecoveryPort)));
        Assert.False(isService.IsService(typeof(CuttingOptimizer.Application.Jobs.IJobQueryPort)));

        using var client = app.GetTestClient();

        var validJson = BuildPreviewJson(
            inputRevision: 12,
            unit: "mm",
            stockLength: "100",
            bladeWidth: "3",
            kerfAccountingMode: "ActualCut",
            minReusableRemnant: "10",
            demandJson: """[{ "lineId": "A", "length": "40", "quantity": 1 }]""");
        using var okResp = await client.SendAsync(CreatePostJson(validJson));
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var preview = DeserializePreview(await okResp.Content.ReadAsStringAsync());
        Assert.Equal(12, preview.InputRevision);
        Assert.Equal("Feasible", preview.EvaluationStatus);

        var overBytes = Encoding.UTF8.GetBytes(validJson + new string(' ', ApiContractConstants.MaxRequestBodyBytes - Encoding.UTF8.GetByteCount(validJson) + 1));
        using var overReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/preview")
        {
            Content = new ByteArrayContent(overBytes)
        };
        overReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var overResp = await client.SendAsync(overReq);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, overResp.StatusCode);
        AssertProblemEnvelope(await ReadProblemAsync(overResp), 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);

        using var malformedResp = await client.SendAsync(CreatePostJson("{invalid"));
        Assert.Equal(HttpStatusCode.BadRequest, malformedResp.StatusCode);
        AssertProblemEnvelope(await ReadProblemAsync(malformedResp), 400, ApiContractConstants.ErrorCodes.InvalidJson);
    }

    private static WebApplicationFactory<Program> CreateHost(Dictionary<string, string?>? configValues = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(configValues ?? []);
            });
        });
    }

    private static HttpRequestMessage CreatePostJson(string json)
    {
        return new HttpRequestMessage(HttpMethod.Post, "/api/v1/preview")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private static string BuildPreviewJson(
        long inputRevision,
        string unit,
        string stockLength,
        string bladeWidth,
        string kerfAccountingMode,
        string minReusableRemnant,
        string demandJson,
        string? boundaryPolicy = null,
        string? startTrim = null,
        string? endTrim = null,
        string? activeSetting = null)
    {
        var settingsParts = new List<string>
        {
            $"\"stockLength\":\"{stockLength}\"",
            $"\"bladeWidth\":\"{bladeWidth}\"",
            $"\"kerfAccountingMode\":\"{kerfAccountingMode}\"",
            $"\"minReusableRemnant\":\"{minReusableRemnant}\""
        };
        if (boundaryPolicy is not null)
        {
            settingsParts.Add($"\"actualCutBoundaryPolicy\":\"{boundaryPolicy}\"");
        }
        if (startTrim is not null)
        {
            settingsParts.Add($"\"startTrim\":\"{startTrim}\"");
        }
        if (endTrim is not null)
        {
            settingsParts.Add($"\"endTrim\":\"{endTrim}\"");
        }

        var activePart = activeSetting is null ? string.Empty : $"\"activeSetting\":\"{activeSetting}\",";
        return $"{{\"schemaVersion\":1,\"inputRevision\":{inputRevision},{activePart}\"unit\":\"{unit}\",\"settings\":{{{string.Join(",", settingsParts)}}},\"sampleDemand\":{demandJson}}}";
    }

    private static PreviewResponse DeserializePreview(string json)
    {
        return JsonSerializer.Deserialize<PreviewResponse>(json, ApiJsonSerialization.StrictOptions)!;
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<ApiProblemDetails>(json, ApiJsonSerialization.StrictOptions)!;
    }

    private static void AssertProblemEnvelope(ApiProblemDetails problem, int expectedStatus, string expectedErrorCode)
    {
        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(expectedErrorCode, problem.ErrorCode);
        Assert.Equal(ApiContractConstants.SchemaVersion, problem.SchemaVersion);
        Assert.Equal($"{ApiContractConstants.ErrorTypePrefix}{expectedErrorCode}", problem.Type);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));
    }
}
