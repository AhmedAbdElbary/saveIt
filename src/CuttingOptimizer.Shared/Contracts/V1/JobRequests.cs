using System.Text.Json.Serialization;

namespace CuttingOptimizer.Shared.Contracts.V1;

/// <summary>Optional user-requested execution budget ceiling overrides.</summary>
public sealed record RequestedExecutionLimitsRequest(
    [property: JsonPropertyName("candidateEvaluations")] long? CandidateEvaluations,
    [property: JsonPropertyName("executionTime")] string? ExecutionTime);

/// <summary>Cutting settings supplied with a job submission request.</summary>
public sealed record JobSettingsRequest(
    [property: JsonPropertyName("stockLength")] string? StockLength,
    [property: JsonPropertyName("bladeWidth")] string? BladeWidth,
    [property: JsonPropertyName("kerfAccountingMode")] string? KerfAccountingMode,
    [property: JsonPropertyName("actualCutBoundaryPolicy"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActualCutBoundaryPolicy,
    [property: JsonPropertyName("startTrim"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StartTrim,
    [property: JsonPropertyName("endTrim"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndTrim,
    [property: JsonPropertyName("minReusableRemnant")] string? MinReusableRemnant,
    [property: JsonPropertyName("objective"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Objective,
    [property: JsonPropertyName("requestedLimits")] RequestedExecutionLimitsRequest? RequestedLimits = null);

/// <summary>Single demanded piece line item in a job submission request.</summary>
public sealed record DemandRowRequest(
    [property: JsonPropertyName("lineId")] string? LineId,
    [property: JsonPropertyName("length")] string? Length,
    [property: JsonPropertyName("quantity")] long? Quantity);

/// <summary>External v1 request payload for submitting a durable 1D cutting optimization job.</summary>
public sealed record SubmitJobRequest(
    [property: JsonPropertyName("schemaVersion")] int? SchemaVersion,
    [property: JsonPropertyName("unit")] string? Unit,
    [property: JsonPropertyName("material")] string? Material,
    [property: JsonPropertyName("profile")] string? Profile,
    [property: JsonPropertyName("settings")] JobSettingsRequest? Settings,
    [property: JsonPropertyName("demand")] IReadOnlyList<DemandRowRequest?>? Demand);
