using System.Diagnostics;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Configuration;
using CuttingOptimizer.Web.Contracts.V1;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;

namespace CuttingOptimizer.Web.Http;

/// <summary>Composition and middleware registration for the shared /api/v1 HTTP boundary.</summary>
public static class ApiV1BoundaryServiceExtensions
{
    public static IServiceCollection AddApiV1Boundary(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(static descriptor => descriptor.ServiceType == typeof(ServerLimits))) { services.AddOptimizationLimits(); }

        services.AddSingleton(provider =>
        {
            var section = provider.GetRequiredService<IConfiguration>().GetSection(TrustedOwnershipOptions.SectionName);
            if (section.Value is not null) { throw new InvalidOperationException($"{TrustedOwnershipOptions.SectionName} must be a configuration object."); }
            foreach (var child in section.GetChildren())
            {
                if (string.IsNullOrWhiteSpace(child.Value) || child.GetChildren().Any())
                {
                    throw new InvalidOperationException($"{child.Path} must be a nonblank scalar value.");
                }
            }

            var options = new TrustedOwnershipOptions();
            section.Bind(options, static binding => binding.ErrorOnUnknownConfiguration = true);
            return new TrustedOwnerContext(options.OwnerId);
        });

        services.Configure<JsonOptions>(static options =>
        {
            options.SerializerOptions.PropertyNameCaseInsensitive = ApiJsonSerialization.StrictOptions.PropertyNameCaseInsensitive;
            options.SerializerOptions.PropertyNamingPolicy = ApiJsonSerialization.StrictOptions.PropertyNamingPolicy;
            options.SerializerOptions.UnmappedMemberHandling = ApiJsonSerialization.StrictOptions.UnmappedMemberHandling;
            options.SerializerOptions.AllowTrailingCommas = ApiJsonSerialization.StrictOptions.AllowTrailingCommas;
            options.SerializerOptions.ReadCommentHandling = ApiJsonSerialization.StrictOptions.ReadCommentHandling;
            options.SerializerOptions.MaxDepth = ApiJsonSerialization.StrictOptions.MaxDepth;
        });

        services.AddSingleton<ApiBoundaryValidation>();
        services.AddSingleton<ApiV1EndpointBinding>();
        services.AddHostedService<TrustedOwnershipStartupValidation>();
        return services;
    }

    public static IApplicationBuilder UseApiV1Boundary(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(static async (context, next) =>
        {
            if (!IsApiV1Request(context)) { await next(context); return; }

            var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is { IsReadOnly: false }) { sizeFeature.MaxRequestBodySize = ApiContractConstants.MaxRequestBodyBytes; }

            if (context.Request.ContentLength > ApiContractConstants.MaxRequestBodyBytes)
            {
                await ApiProblemDetailsMapper.WriteProblemAsync(context, ApiProblemDetailsMapper.CreatePayloadTooLarge(context.Request.Path.Value));
                return;
            }

            try { await next(context); }
            catch (Exception ex) when (!context.Response.HasStarted && !(ex is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
            {
                var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
                LogApiExceptionSafely(context, ex, traceId);
                await ApiProblemDetailsMapper.WriteProblemAsync(context, ApiProblemDetailsMapper.FromException(ex, context.Request.Path.Value, traceId));
                return;
            }

            if (!context.Response.HasStarted && context.Response.StatusCode >= StatusCodes.Status400BadRequest)
            {
                await ApiProblemDetailsMapper.WriteProblemAsync(context, ApiProblemDetailsMapper.FromStatusCode(context.Response.StatusCode, context.Request.Path.Value));
            }
        });
    }

    public static RouteGroupBuilder MapApiV1Group(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapGroup(ApiContractConstants.ApiBasePath)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ApiContractConstants.MaxRequestBodyBytes));
    }

    private static bool IsApiV1Request(HttpContext context)
    {
        return context.Request.Path.StartsWithSegments(ApiContractConstants.ApiBasePath, StringComparison.OrdinalIgnoreCase);
    }

    private static void LogApiExceptionSafely(HttpContext context, Exception exception, string traceId)
    {
        try
        {
            var logger = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("CuttingOptimizer.Web.Http.ApiV1Boundary");
            logger?.LogError(exception, "Unhandled exception processing {RequestPath} (traceId: {TraceId}).", context.Request.Path.Value, traceId);
        }
        catch
        {
            // Diagnostic logging failures must never mask the redacted API error response.
        }
    }

    private sealed class TrustedOwnershipStartupValidation(TrustedOwnerContext trustedOwner) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) { _ = trustedOwner; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken cancellationToken) { return Task.CompletedTask; }
    }
}
