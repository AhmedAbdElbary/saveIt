using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Shared.Contracts.V1;

namespace CuttingOptimizer.IntegrationTests;

/// <summary>Deterministic workload and boundary-payload builders for P1-31 (#34) capacity tests.</summary>
internal static class CapacityWorkloadFixtures
{
    public const long MaxLengthInternalUnits = 16_000_000_000;
    public const int ExactOneMiB = ApiContractConstants.MaxRequestBodyBytes; // 1,048,576 bytes
    public const int OneByteOverOneMiB = ApiContractConstants.MaxRequestBodyBytes + 1; // 1,048,577 bytes

    public static string BuildJobSubmitJson(
        int rowCount,
        int quantityPerRow,
        string unit = "mm",
        string stockLength = "6000",
        string bladeWidth = "3",
        string minReusableRemnant = "150",
        string kerfAccountingMode = "ActualCut",
        string actualCutBoundaryPolicy = "RequireFullKerf",
        string objective = "BarsThenWaste",
        string basePieceLength = "250",
        long? requestedEvaluations = null,
        string? requestedExecutionTime = null)
    {
        var sb = new StringBuilder(capacity: Math.Max(512, rowCount * 48));
        sb.Append('{');
        sb.Append("\"schemaVersion\":1,");
        sb.Append("\"unit\":\"").Append(unit).Append("\",");
        sb.Append("\"material\":\"Steel\",");
        sb.Append("\"profile\":\"Cap-Profile\",");
        sb.Append("\"settings\":{");
        sb.Append("\"stockLength\":\"").Append(stockLength).Append("\",");
        sb.Append("\"bladeWidth\":\"").Append(bladeWidth).Append("\",");
        sb.Append("\"kerfAccountingMode\":\"").Append(kerfAccountingMode).Append("\",");
        sb.Append("\"actualCutBoundaryPolicy\":\"").Append(actualCutBoundaryPolicy).Append("\",");
        sb.Append("\"startTrim\":\"0\",");
        sb.Append("\"endTrim\":\"0\",");
        sb.Append("\"minReusableRemnant\":\"").Append(minReusableRemnant).Append("\",");
        sb.Append("\"objective\":\"").Append(objective).Append("\"");
        if (requestedEvaluations.HasValue && !string.IsNullOrEmpty(requestedExecutionTime))
        {
            sb.Append(",\"requestedLimits\":{\"candidateEvaluations\":")
                .Append(requestedEvaluations.Value)
                .Append(",\"executionTime\":\"")
                .Append(requestedExecutionTime)
                .Append("\"}");
        }

        sb.Append("},\"demand\":[");
        for (var i = 0; i < rowCount; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append("{\"lineId\":\"R")
                .Append(i.ToString("D4"))
                .Append("\",\"length\":\"")
                .Append(basePieceLength)
                .Append("\",\"quantity\":")
                .Append(quantityPerRow)
                .Append('}');
        }

        sb.Append("]}");
        return sb.ToString();
    }

    public static byte[] BuildExactByteLengthJobJson(int targetByteLength)
    {
        var baseJson = BuildJobSubmitJson(
            rowCount: 1,
            quantityPerRow: 1,
            stockLength: "100",
            bladeWidth: "3",
            minReusableRemnant: "10",
            basePieceLength: "48");

        return PadJsonWhitespaceToExactBytes(baseJson, targetByteLength);
    }

    public static byte[] BuildExactByteLengthPortableSettingsJson(int targetByteLength)
    {
        var baseJson = """
            {"schemaVersion":1,"format":"cutting-optimizer-settings","unit":"mm","stockLength":"6000","bladeWidth":"3.2","kerfAccountingMode":"ActualCut","actualCutBoundaryPolicy":"RequireFullKerf","startTrim":"0","endTrim":"0","minReusableRemnant":"150","objective":"BarsThenWaste"}
            """;

        return PadJsonWhitespaceToExactBytes(baseJson.Trim(), targetByteLength);
    }

    public static byte[] BuildNestedJsonAtDepth(int objectDepth)
    {
        var sb = new StringBuilder();
        sb.Append("{\"schemaVersion\":1,\"format\":\"cutting-optimizer-settings\",\"extra\":");
        // Top-level object accounts for depth 1, so add (objectDepth - 1) nested objects.
        for (var i = 1; i < objectDepth; i++)
        {
            sb.Append("{\"a\":");
        }

        sb.Append('1');
        for (var i = 1; i < objectDepth; i++)
        {
            sb.Append('}');
        }

        sb.Append('}');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static string BuildPreviewRequestJson(
        int rowCount,
        int quantityPerRow,
        string stockLength = "6000",
        string bladeWidth = "3",
        string pieceLength = "100",
        long? requestedEvaluations = null,
        string? requestedExecutionTime = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\"schemaVersion\":1,\"inputRevision\":1,\"unit\":\"mm\",\"settings\":{");
        sb.Append("\"stockLength\":\"").Append(stockLength).Append("\",");
        sb.Append("\"bladeWidth\":\"").Append(bladeWidth).Append("\",");
        sb.Append("\"kerfAccountingMode\":\"ActualCut\",");
        sb.Append("\"actualCutBoundaryPolicy\":\"RequireFullKerf\",");
        sb.Append("\"startTrim\":\"0\",\"endTrim\":\"0\",\"minReusableRemnant\":\"150\",");
        sb.Append("\"objective\":\"BarsThenWaste\"");
        if (requestedEvaluations.HasValue && !string.IsNullOrEmpty(requestedExecutionTime))
        {
            sb.Append(",\"requestedLimits\":{\"candidateEvaluations\":")
                .Append(requestedEvaluations.Value)
                .Append(",\"executionTime\":\"")
                .Append(requestedExecutionTime)
                .Append("\"}");
        }

        sb.Append("},\"sampleDemand\":[");
        for (var i = 0; i < rowCount; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append("{\"lineId\":\"S")
                .Append(i.ToString("D2"))
                .Append("\",\"length\":\"")
                .Append(pieceLength)
                .Append("\",\"quantity\":")
                .Append(quantityPerRow)
                .Append('}');
        }

        sb.Append("]}");
        return sb.ToString();
    }

    public static CutSheetReportModel BuildMultiBarReportModel(int barCount, int piecesPerBar, DateTime committedAtUtc, Guid jobId)
    {
        var (_, limits, plan) = BuildMultiBarPlan(barCount, piecesPerBar);

        var committed = new CommittedJobResult(
            jobId,
            JobStatus.Succeeded,
            JobTerminationReason.Completed,
            SolverTerminationReason.Completed,
            limits,
            plan,
            committedAtUtc);

        return CutSheetReportModel.FromCommittedResult(committed);
    }

    public static (CuttingProblem Problem, EffectiveExecutionLimits Limits, CuttingPlan Plan) BuildMultiBarPlan(
        int barCount,
        int piecesPerBar)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            LengthOperations.FromInternalUnits(6_000L * 1_600L, LengthUnit.Millimeter, allowZero: false),
            LengthOperations.FromInternalUnits(3L * 1_600L, LengthUnit.Millimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.FromInternalUnits(150L * 1_600L, LengthUnit.Millimeter, allowZero: true),
            boundaryPolicy: ActualCutBoundaryPolicy.RequireFullKerf,
            objective: OptimizationObjective.BarsThenWaste);

        var totalPieces = checked(barCount * piecesPerBar);
        var pieceLengthUnits = 1_600L * 500L; // 500 mm
        var demand = new List<RequiredPiece>(barCount);
        var bars = new List<CandidateBar>(barCount);

        for (var b = 0; b < barCount; b++)
        {
            var lineId = $"B{b:D4}";
            var pieceLen = LengthOperations.FromInternalUnits(pieceLengthUnits, LengthUnit.Millimeter, allowZero: false);
            demand.Add(new RequiredPiece(lineId, pieceLen, piecesPerBar));

            var placements = new List<CandidatePlacement>(piecesPerBar);
            for (var p = 0; p < piecesPerBar; p++)
            {
                placements.Add(new CandidatePlacement(lineId, p, pieceLen));
            }

            bars.Add(new CandidateBar(placements));
        }

        var problem = CuttingProblemFactory.Create(
            "Steel",
            $"MultiBar-{barCount}x{piecesPerBar}",
            settings,
            demand,
            new DemandLimits(Math.Max(DemandLimits.DefaultMaximumDemandRows, barCount), Math.Max(DemandLimits.DefaultMaximumExpandedPieces, totalPieces))).Value!;

        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            bars,
            "BoundedLocalSearch1D",
            "1.0.0",
            SolverTerminationReason.Completed);

        var validated = CuttingPlanValidator.Validate(problem, candidate);
        if (!validated.IsSuccess || validated.Value is null)
        {
            throw new InvalidOperationException("Failed to build valid multi-bar cutting plan for PDF report model.");
        }

        var limits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(1_000_000, TimeSpan.FromSeconds(10)),
            new ServerLimits(
                new DemandLimits(Math.Max(DemandLimits.DefaultMaximumDemandRows, barCount), Math.Max(DemandLimits.DefaultMaximumExpandedPieces, totalPieces)),
                1_000_000,
                TimeSpan.FromSeconds(10))).Value!;

        return (problem, limits, validated.Value);
    }

    public static byte[] PadJsonWhitespaceToExactBytes(string json, int targetByteLength)
    {
        var baseBytes = Encoding.UTF8.GetBytes(json);
        if (baseBytes.Length > targetByteLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetByteLength),
                $"Base JSON ({baseBytes.Length} bytes) already exceeds target length ({targetByteLength} bytes).");
        }

        var result = new byte[targetByteLength];
        Array.Copy(baseBytes, 0, result, 0, baseBytes.Length);
        Array.Fill(result, (byte)' ', baseBytes.Length, targetByteLength - baseBytes.Length);
        return result;
    }

    public static bool IsValidStrictUtf8JsonBytes(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.ValueKind == JsonValueKind.Object;
    }
}
