using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CuttingOptimizer.IntegrationTests;

public class HttpBoundaryTests
{
    private const string ValidSubmitTemplate = """
        {
          "schemaVersion": 1,
          "unit": "mm",
          "material": "Steel",
          "profile": "Tube",
          "settings": {
            "stockLength": "100",
            "bladeWidth": "3",
            "kerfAccountingMode": "ActualCut",
            "minReusableRemnant": "10"
          },
          "demand": [
            { "lineId": "A", "length": "48", "quantity": 1 }
          ]
        }
        """;

    [Theory]
    [InlineData("")]
    [InlineData("{invalid")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":1,}")]
    [InlineData("{\"\\uDEAD\":0}")]
    public async Task Malformed_json_returns_400_invalid_json_problem_details(string payload)
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();
        using var request = CreatePostJson("/api/v1/_test/submit", payload, "key-malformed");

        using var response = await client.SendAsync(request);
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.InvalidJson);
    }

    [Fact]
    public async Task Duplicate_json_properties_return_400_problem_details()
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();
        var duplicateSubmit = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [ { "lineId": "A", "length": "48", "length": "49", "quantity": 1 } ]
            }
            """;
        using var req1 = CreatePostJson("/api/v1/_test/submit", duplicateSubmit, "key-dup-1");
        using var resp1 = await client.SendAsync(req1);
        var p1 = await ReadProblemAsync(resp1);
        Assert.Equal(HttpStatusCode.BadRequest, resp1.StatusCode);
        AssertProblemEnvelope(p1, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(p1.Errors, static e => e.Field == "demand[0].length" && e.Code == ApiContractConstants.FieldErrorCodes.DuplicateProperty);

        using var req2 = CreatePostJson("/api/v1/_test/strict", "{\"name\":\"a\",\"name\":\"b\"}");
        using var resp2 = await client.SendAsync(req2);
        var p2 = await ReadProblemAsync(resp2);
        Assert.Equal(HttpStatusCode.BadRequest, resp2.StatusCode);
        AssertProblemEnvelope(p2, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(p2.Errors, static e => e.Field == "name" && e.Code == ApiContractConstants.FieldErrorCodes.DuplicateProperty);
    }

    [Fact]
    public async Task Unknown_json_properties_return_400_problem_details()
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();
        var unknownSubmit = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "unexpectedFlag": true,
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
            }
            """;
        using var req1 = CreatePostJson("/api/v1/_test/submit", unknownSubmit, "key-unk-1");
        using var resp1 = await client.SendAsync(req1);
        var p1 = await ReadProblemAsync(resp1);
        Assert.Equal(HttpStatusCode.BadRequest, resp1.StatusCode);
        AssertProblemEnvelope(p1, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(p1.Errors, static e => e.Field == "unexpectedFlag" && e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);

        using var req2 = CreatePostJson("/api/v1/_test/strict", "{\"name\":\"ok\",\"extra\":1}");
        using var resp2 = await client.SendAsync(req2);
        var p2 = await ReadProblemAsync(resp2);
        Assert.Equal(HttpStatusCode.BadRequest, resp2.StatusCode);
        AssertProblemEnvelope(p2, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(p2.Errors, static e => e.Field == "extra" && e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);
    }

    [Fact]
    public async Task Invalid_length_precision_returns_400_validation_failed_problem_details()
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();
        var offGrid = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": { "stockLength": "100.001", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
            }
            """;
        using var request = CreatePostJson("/api/v1/_test/submit", offGrid, "key-precision");
        using var response = await client.SendAsync(request);
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(problem.Errors, static e => e.Field == "settings.stockLength" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidLengthPrecision);
    }

    [Fact]
    public async Task Client_supplied_owner_override_is_rejected_in_body_and_ignored_in_headers()
    {
        using var factory = CreateTestHost(configValues: new Dictionary<string, string?>
        {
            ["TrustedOwnership:OwnerId"] = "configured-owner"
        });
        using var client = factory.CreateClient();

        var ownerInBody = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "ownerId": "attacker",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
            }
            """;
        using var bodyOverrideReq = CreatePostJson("/api/v1/_test/submit", ownerInBody, "key-owner-body");
        using var bodyOverrideResp = await client.SendAsync(bodyOverrideReq);
        var bodyProblem = await ReadProblemAsync(bodyOverrideResp);
        Assert.Equal(HttpStatusCode.BadRequest, bodyOverrideResp.StatusCode);
        AssertProblemEnvelope(bodyProblem, 400, ApiContractConstants.ErrorCodes.InvalidJson);
        Assert.Contains(bodyProblem.Errors, static e => e.Field == "ownerId" && e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);

        using var headerOverrideReq = CreatePostJson("/api/v1/_test/submit", ValidSubmitTemplate, "key-owner-hdr");
        headerOverrideReq.Headers.Add("X-Owner-Id", "attacker");
        headerOverrideReq.Headers.Add("X-Trusted-Owner", "attacker");
        using var headerOverrideResp = await client.SendAsync(headerOverrideReq);
        Assert.Equal(HttpStatusCode.OK, headerOverrideResp.StatusCode);
        using var doc = JsonDocument.Parse(await headerOverrideResp.Content.ReadAsStringAsync());
        Assert.Equal("configured-owner", doc.RootElement.GetProperty("owner").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exact_one_mib_body_limit_accepts_1048576_bytes_and_rejects_1048577_bytes(bool chunkedWithoutContentLength)
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();

        var exactLimitPayload = BuildExactSizedJsonPayload(ApiContractConstants.MaxRequestBodyBytes);
        var overLimitPayload = BuildExactSizedJsonPayload(ApiContractConstants.MaxRequestBodyBytes + 1);
        Assert.Equal(1_048_576, exactLimitPayload.Length);
        Assert.Equal(1_048_577, overLimitPayload.Length);

        using var exactReq = CreateRawPayloadRequest("/api/v1/_test/strict", exactLimitPayload, chunkedWithoutContentLength);
        using var exactResp = await client.SendAsync(exactReq);
        Assert.Equal(HttpStatusCode.OK, exactResp.StatusCode);

        using var overReq = CreateRawPayloadRequest("/api/v1/_test/strict", overLimitPayload, chunkedWithoutContentLength);
        using var overResp = await client.SendAsync(overReq);
        var problem = await ReadProblemAsync(overResp);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, overResp.StatusCode);
        AssertProblemEnvelope(problem, 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Persistence_unavailable_maps_to_503_and_redacts_sql_and_stack_traces(string environmentName)
    {
        using var factory = CreateTestHost(environmentName: environmentName);
        using var client = factory.CreateClient();

        foreach (var path in new[] { "/api/v1/_test/throw-db", "/api/v1/_test/throw-persistence-unavailable" })
        {
            using var response = await client.GetAsync(path);
            var rawBody = await response.Content.ReadAsStringAsync();
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            AssertProblemEnvelope(problem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
            AssertRedacted(rawBody);
        }
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Unexpected_exceptions_and_unknown_api_routes_return_redacted_problem_details_and_preserve_blazor_shell(string environmentName)
    {
        using var factory = CreateTestHost(environmentName: environmentName);
        using var client = factory.CreateClient();

        using var errorResp = await client.GetAsync("/api/v1/_test/throw-unexpected");
        var errorBody = await errorResp.Content.ReadAsStringAsync();
        var errorProblem = JsonSerializer.Deserialize<ApiProblemDetails>(errorBody, ApiJsonSerialization.StrictOptions)!;
        Assert.Equal(HttpStatusCode.InternalServerError, errorResp.StatusCode);
        AssertProblemEnvelope(errorProblem, 500, "internal_error");
        AssertRedacted(errorBody);

        using var notFoundResp = await client.GetAsync("/api/v1/does-not-exist");
        var notFoundProblem = await ReadProblemAsync(notFoundResp);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
        AssertProblemEnvelope(notFoundProblem, 404, "not_found");

        using var missingKeyReq = CreatePostJson("/api/v1/_test/submit", ValidSubmitTemplate, idempotencyKey: null);
        using var missingKeyResp = await client.SendAsync(missingKeyReq);
        AssertProblemEnvelope(await ReadProblemAsync(missingKeyResp), 400, ApiContractConstants.ErrorCodes.MissingIdempotencyKey);

        using var paddedKeyReq = CreatePostJson("/api/v1/_test/submit", ValidSubmitTemplate, idempotencyKey: " key ");
        using var paddedKeyResp = await client.SendAsync(paddedKeyReq);
        AssertProblemEnvelope(await ReadProblemAsync(paddedKeyResp), 400, ApiContractConstants.ErrorCodes.InvalidIdempotencyKey);

        using var wrongTypeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/_test/strict")
        {
            Content = new StringContent("{\"name\":\"ok\"}", Encoding.UTF8, "text/plain")
        };
        using var wrongTypeResp = await client.SendAsync(wrongTypeReq);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongTypeResp.StatusCode);
        AssertProblemEnvelope(await ReadProblemAsync(wrongTypeResp), 415, "unsupported_media_type");

        using var shellResp = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, shellResp.StatusCode);
        Assert.Equal("text/html", shellResp.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void Trusted_ownership_startup_configuration_validates_strictly()
    {
        using var defaultFactory = CreateTestHost();
        Assert.Equal("internal-owner", defaultFactory.Services.GetRequiredService<TrustedOwnerContext>().OwnerId);

        using var customFactory = CreateTestHost(configValues: new Dictionary<string, string?>
        {
            ["TrustedOwnership:OwnerId"] = "team-alpha"
        });
        Assert.Equal("team-alpha", customFactory.Services.GetRequiredService<TrustedOwnerContext>().OwnerId);
        Assert.Equal(1_000, customFactory.Services.GetRequiredService<ServerLimits>().Demand.MaximumDemandRows);

        foreach (var invalid in new Dictionary<string, string?>[]
        {
            new() { ["TrustedOwnership:OwnerId"] = "" },
            new() { ["TrustedOwnership:OwnerId"] = "   " },
            new() { ["TrustedOwnership:OwnerId"] = null },
            new() { ["TrustedOwnership:OwnerId"] = new string('a', 129) },
            new() { ["TrustedOwnership:OwnerId"] = "bad\uD800pair" },
            new() { ["TrustedOwnership:Unknown"] = "value" },
            new() { ["TrustedOwnership:OwnerId:Nested"] = "value" },
            new() { ["TrustedOwnership"] = "scalar" }
        })
        {
            using var invalidFactory = CreateTestHost(configValues: invalid);
            Assert.ThrowsAny<Exception>(() => _ = invalidFactory.Services);
        }
    }

    [Fact]
    public async Task Direct_non_http_boundary_validation_enforces_size_json_limits_and_trusted_owner()
    {
        using var factory = CreateTestHost(configValues: new Dictionary<string, string?>
        {
            ["OptimizationLimits:MaximumDemandRows"] = "1",
            ["TrustedOwnership:OwnerId"] = "direct-owner"
        });
        var validator = factory.Services.GetRequiredService<ApiBoundaryValidation>();

        var exactBytes = BuildExactSizedJsonPayload(ApiContractConstants.MaxRequestBodyBytes);
        var overBytes = BuildExactSizedJsonPayload(ApiContractConstants.MaxRequestBodyBytes + 1);

        var exactDirect = validator.ValidateStrictJson<TestStrictPayload>(exactBytes);
        Assert.True(exactDirect.IsSuccess);

        var overDirect = validator.ValidateStrictJson<TestStrictPayload>(overBytes);
        Assert.False(overDirect.IsSuccess);
        AssertProblemEnvelope(overDirect.Error!, 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);

        await using (var overStream = new NonSeekableMemoryStream(overBytes))
        {
            var streamOverResult = await validator.ValidateJobSubmissionStreamAsync(
                overStream, "key-nonhttp-1", Guid.NewGuid(), DateTime.UtcNow);
            Assert.False(streamOverResult.IsSuccess);
            AssertProblemEnvelope(streamOverResult.Error!, 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);
        }

        var prefixedExact = new byte[1 + exactBytes.Length];
        prefixedExact[0] = (byte)' ';
        Buffer.BlockCopy(exactBytes, 0, prefixedExact, 1, exactBytes.Length);
        await using (var seekExactStream = new MemoryStream(prefixedExact, writable: false))
        {
            seekExactStream.Position = 1;
            var readExact = await validator.ReadBoundedUtf8Async(seekExactStream);
            Assert.True(readExact.IsSuccess);
            Assert.Equal(ApiContractConstants.MaxRequestBodyBytes, readExact.Value!.Length);
        }

        var prefixedOver = new byte[1 + overBytes.Length];
        prefixedOver[0] = (byte)' ';
        Buffer.BlockCopy(overBytes, 0, prefixedOver, 1, overBytes.Length);
        await using (var seekOverStream = new MemoryStream(prefixedOver, writable: false))
        {
            seekOverStream.Position = 1;
            var readOver = await validator.ReadBoundedUtf8Async(seekOverStream);
            Assert.False(readOver.IsSuccess);
            AssertProblemEnvelope(readOver.Error!, 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);
        }

        var validMapped = validator.ValidateJobSubmission(
            Encoding.UTF8.GetBytes(ValidSubmitTemplate), "key-nonhttp-ok", Guid.NewGuid(), DateTime.UtcNow);
        Assert.True(validMapped.IsSuccess);
        Assert.Equal("direct-owner", validMapped.Command!.TrustedOwner);

        var twoRowsJson = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [
                { "lineId": "A", "length": "48", "quantity": 1 },
                { "lineId": "B", "length": "49", "quantity": 1 }
              ]
            }
            """;
        var twoRowsMapped = validator.ValidateJobSubmission(
            Encoding.UTF8.GetBytes(twoRowsJson), "key-nonhttp-rows", Guid.NewGuid(), DateTime.UtcNow);
        Assert.False(twoRowsMapped.IsSuccess);
        AssertProblemEnvelope(twoRowsMapped.Error!, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(twoRowsMapped.Error!.Errors, static e => e.Field == "demand" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);

        var dupDirect = validator.ValidateStrictJson<TestStrictPayload>("{\"name\":\"a\",\"name\":\"b\"}"u8);
        Assert.False(dupDirect.IsSuccess);
        AssertProblemEnvelope(dupDirect.Error!, 400, ApiContractConstants.ErrorCodes.InvalidJson);

        var unkDirect = validator.ValidateStrictJson<TestStrictPayload>("{\"name\":\"a\",\"extra\":1}"u8);
        Assert.False(unkDirect.IsSuccess);
        AssertProblemEnvelope(unkDirect.Error!, 400, ApiContractConstants.ErrorCodes.InvalidJson);

        var offGridJson = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": { "stockLength": "100.001", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
            }
            """;
        var offGridDirect = validator.ValidateJobSubmission(
            Encoding.UTF8.GetBytes(offGridJson), "key-nonhttp-prec", Guid.NewGuid(), DateTime.UtcNow);
        Assert.False(offGridDirect.IsSuccess);
        AssertProblemEnvelope(offGridDirect.Error!, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
        Assert.Contains(offGridDirect.Error!.Errors, static e => e.Field == "settings.stockLength" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidLengthPrecision);

        Assert.False(validator.TryParseJobId("not-a-guid", out _, out var badJobIdErr));
        AssertProblemEnvelope(badJobIdErr!, 400, ApiContractConstants.ErrorCodes.InvalidJobId);
        Assert.False(validator.TryParseJobId(Guid.Empty.ToString("D"), out _, out var emptyJobIdErr));
        AssertProblemEnvelope(emptyJobIdErr!, 400, ApiContractConstants.ErrorCodes.InvalidJobId);
        var validId = Guid.NewGuid();
        Assert.True(validator.TryParseJobId(validId.ToString("D"), out var parsedId, out var okJobIdErr));
        Assert.Equal(validId, parsedId);
        Assert.Null(okJobIdErr);
    }

    [Fact]
    public async Task Pre_set_content_length_is_cleared_before_writing_problem_details()
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/_test/throw-with-content-length");
        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ApiJsonSerialization.StrictOptions)!;

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Content.Headers.ContentLength > 0);
        AssertProblemEnvelope(problem, 500, "internal_error");
        AssertRedacted(raw);
    }

    [Fact]
    public async Task Multiple_idempotency_key_headers_are_rejected_with_400_invalid_idempotency_key()
    {
        using var factory = CreateTestHost();
        using var client = factory.CreateClient();
        using var request = CreatePostJson("/api/v1/_test/submit", ValidSubmitTemplate, idempotencyKey: "key-1");
        request.Headers.Add(ApiContractConstants.IdempotencyKeyHeaderName, "key-2");

        using var response = await client.SendAsync(request);
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.InvalidIdempotencyKey);
        Assert.Contains(problem.Errors, static e =>
            e.Field == ApiContractConstants.IdempotencyKeyHeaderName &&
            e.Code == ApiContractConstants.FieldErrorCodes.InvalidFormat);
    }

    [Fact]
    public async Task Api_exceptions_are_logged_with_trace_id_and_logging_failures_never_mask_response()
    {
        var sink = new CapturingLoggerProvider(throwOnLog: false);
        using (var factory = CreateTestHost(configureServices: services => services.AddSingleton<ILoggerProvider>(sink)))
        using (var client = factory.CreateClient())
        {
            using var response = await client.GetAsync("/api/v1/_test/throw-db");
            var raw = await response.Content.ReadAsStringAsync();
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ApiJsonSerialization.StrictOptions)!;

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            AssertProblemEnvelope(problem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
            AssertRedacted(raw);

            var entry = Assert.Single(sink.Entries, static e => e.Category == "CuttingOptimizer.Web.Http.ApiV1Boundary");
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.IsType<TestDbException>(entry.Exception);
            Assert.Contains("/api/v1/_test/throw-db", entry.Message, StringComparison.Ordinal);
            Assert.Contains(problem.TraceId!, entry.Message, StringComparison.Ordinal);
        }

        var throwingSink = new CapturingLoggerProvider(throwOnLog: true);
        using (var failingLogFactory = CreateTestHost(configureServices: services => services.AddSingleton<ILoggerProvider>(throwingSink)))
        using (var client = failingLogFactory.CreateClient())
        {
            using var response = await client.GetAsync("/api/v1/_test/throw-unexpected");
            var raw = await response.Content.ReadAsStringAsync();
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ApiJsonSerialization.StrictOptions)!;

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            AssertProblemEnvelope(problem, 500, "internal_error");
            AssertRedacted(raw);
        }
    }

    private static WebApplicationFactory<Program> CreateTestHost(
        string environmentName = "Production",
        Dictionary<string, string?>? configValues = null,
        Action<IServiceCollection>? configureServices = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environmentName);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(configValues ?? []);
            });
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter, TestEndpointsStartupFilter>();
                configureServices?.Invoke(services);
            });
        });
    }

    private static HttpRequestMessage CreatePostJson(string uri, string json, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (idempotencyKey is not null)
        {
            request.Headers.Add(ApiContractConstants.IdempotencyKeyHeaderName, idempotencyKey);
        }

        return request;
    }

    private static HttpRequestMessage CreateRawPayloadRequest(string uri, byte[] payload, bool chunkedWithoutContentLength)
    {
        HttpContent content = chunkedWithoutContentLength
            ? new StreamContent(new NonSeekableMemoryStream(payload))
            : new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
        if (chunkedWithoutContentLength)
        {
            request.Headers.TransferEncodingChunked = true;
        }

        return request;
    }

    private static byte[] BuildExactSizedJsonPayload(int totalBytes)
    {
        const string prefix = "{\"name\":\"";
        const string suffix = "\"}";
        var fillCount = totalBytes - prefix.Length - suffix.Length;
        var payload = string.Concat(prefix, new string('x', fillCount), suffix);
        return Encoding.UTF8.GetBytes(payload);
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

    private static void AssertRedacted(string body)
    {
        Assert.DoesNotContain("supersecret", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password=", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SELECT ", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Host=db.internal", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HttpBoundaryTests", body, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" at CuttingOptimizer.", body, StringComparison.Ordinal);
    }

    private sealed record TestStrictPayload([property: JsonPropertyName("name")] string Name);

    private sealed class TestEndpointsStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                next(app);
                app.UseEndpoints(endpoints =>
                {
                    var group = endpoints.MapApiV1Group();
                    group.MapPost("/_test/submit", async (HttpContext context, ApiV1EndpointBinding binding) =>
                    {
                        var mapped = await binding.BindJobSubmissionAsync(context, Guid.NewGuid(), DateTime.UtcNow, context.RequestAborted);
                        if (!mapped.IsSuccess)
                        {
                            return ApiProblemDetailsMapper.ToHttpResult(mapped.Error!, context);
                        }

                        return Results.Ok(new
                        {
                            owner = mapped.Command!.TrustedOwner,
                            fingerprint = mapped.Fingerprint!.Value
                        });
                    });

                    group.MapPost("/_test/strict", async (HttpContext context, ApiV1EndpointBinding binding) =>
                    {
                        var parsed = await binding.BindStrictJsonAsync<TestStrictPayload>(context, context.RequestAborted);
                        if (!parsed.IsSuccess)
                        {
                            return ApiProblemDetailsMapper.ToHttpResult(parsed.Error!, context);
                        }

                        return Results.Ok(new { length = parsed.Value!.Name.Length });
                    });

                    group.MapGet("/_test/throw-db", static () =>
                    {
                        throw new TestDbException("Host=db.internal;Password=supersecret;SELECT * FROM jobs");
                    });

                    group.MapGet("/_test/throw-persistence-unavailable", static () =>
                    {
                        throw new PersistenceUnavailableException("Host=db.internal;Password=supersecret");
                    });

                    group.MapGet("/_test/throw-unexpected", static () =>
                    {
                        throw new InvalidOperationException("SELECT * FROM secret_table; Password=supersecret");
                    });

                    group.MapGet("/_test/throw-with-content-length", static (HttpContext context) =>
                    {
                        context.Response.Headers.ContentLength = 0;
                        throw new InvalidOperationException("SELECT * FROM secret_table; Password=supersecret");
                    });
                });
            };
        }
    }

    private sealed class CapturingLoggerProvider(bool throwOnLog) : ILoggerProvider
    {
        private readonly List<(string Category, LogLevel Level, string Message, Exception? Exception)> _entries = [];

        public IReadOnlyList<(string Category, LogLevel Level, string Message, Exception? Exception)> Entries
        {
            get
            {
                return _entries;
            }
        }

        public ILogger CreateLogger(string categoryName)
        {
            return new CapturingLogger(categoryName, _entries, throwOnLog);
        }

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(
            string category,
            List<(string Category, LogLevel Level, string Message, Exception? Exception)> entries,
            bool throwOnLog) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (throwOnLog && category == "CuttingOptimizer.Web.Http.ApiV1Boundary")
                {
                    throw new InvalidOperationException("Logger sink failure");
                }

                entries.Add((category, logLevel, formatter(state, exception), exception));
            }
        }
    }

    private sealed class TestDbException(string message) : DbException(message);

    private sealed class NonSeekableMemoryStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek
        {
            get
            {
                return false;
            }
        }

        public override long Length
        {
            get
            {
                throw new NotSupportedException();
            }
        }
    }
}
