using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Web.Configuration;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>DI registration and HTTP endpoint mapping for bounded server-side illustrative preview evaluation.</summary>
public static class PreviewEndpoints
{
    public static IServiceCollection AddPreviewEvaluation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(static descriptor => descriptor.ServiceType == typeof(ServerLimits)))
        {
            services.AddOptimizationLimits();
        }

        services.AddSingleton(static provider =>
        {
            return new PreviewEvaluator(provider.GetRequiredService<ServerLimits>());
        });

        return services;
    }

    public static IEndpointRouteBuilder MapPreviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapApiV1Group();
        group.MapPost("/preview", HandlePreviewAsync);
        return endpoints;
    }

    private static async Task<IResult> HandlePreviewAsync(
        HttpContext context,
        ApiV1EndpointBinding binding,
        PreviewEvaluator evaluator)
    {
        var bodyResult = await binding.ReadJsonBodyAsync(context, context.RequestAborted);
        if (!bodyResult.IsSuccess)
        {
            return ApiProblemDetailsMapper.ToHttpResult(bodyResult.Error!, context);
        }

        var mapped = PreviewContractMapper.EvaluateJson(bodyResult.Value!, evaluator);
        if (!mapped.IsSuccess)
        {
            return ApiProblemDetailsMapper.ToHttpResult(mapped.Error!, context);
        }

        return Results.Json(
            mapped.Response!,
            ApiJsonSerialization.StrictOptions,
            contentType: "application/json",
            statusCode: StatusCodes.Status200OK);
    }
}
