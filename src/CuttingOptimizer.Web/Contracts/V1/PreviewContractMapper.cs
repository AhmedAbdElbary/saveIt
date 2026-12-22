using System.Globalization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Validation;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Http;

namespace CuttingOptimizer.Web.Contracts.V1;

/// <summary>Outcome of validating and evaluating a v1 illustrative preview request.</summary>
public sealed record PreviewEvaluationMappingResult(PreviewResponse? Response, ApiProblemDetails? Error)
{
    public bool IsSuccess
    {
        get
        {
            return Response is not null && Error is null;
        }
    }
}

/// <summary>Maps strict v1 preview DTOs to and from <see cref="PreviewEvaluator"/>.</summary>
public static class PreviewContractMapper
{
    public static PreviewEvaluationMappingResult EvaluateJson(ReadOnlySpan<byte> utf8Json, PreviewEvaluator evaluator)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        if (utf8Json.Length > ApiContractConstants.MaxRequestBodyBytes)
        {
            return new PreviewEvaluationMappingResult(null, ApiProblemDetailsMapper.CreatePayloadTooLarge());
        }

        if (!ApiJsonSerialization.TryDeserializePreviewRequest(utf8Json, out var request, out var jsonError))
        {
            return new PreviewEvaluationMappingResult(null, jsonError);
        }

        return Evaluate(request!, evaluator);
    }

    public static PreviewEvaluationMappingResult Evaluate(PreviewRequest request, PreviewEvaluator evaluator)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(evaluator);

        var serverLimits = evaluator.ServerLimits;
        var errors = new List<ApiFieldError>();

        if (!request.SchemaVersion.HasValue)
        {
            errors.Add(new ApiFieldError("schemaVersion", ApiContractConstants.FieldErrorCodes.Required, "Schema version is required."));
        }
        else if (request.SchemaVersion.Value != ApiContractConstants.SchemaVersion)
        {
            errors.Add(new ApiFieldError(
                "schemaVersion",
                ApiContractConstants.FieldErrorCodes.UnsupportedSchemaVersion,
                $"Only schemaVersion {ApiContractConstants.SchemaVersion} is supported."));
        }

        if (!request.InputRevision.HasValue)
        {
            errors.Add(new ApiFieldError("inputRevision", ApiContractConstants.FieldErrorCodes.Required, "Input revision is required."));
        }
        else if (request.InputRevision.Value < 0)
        {
            errors.Add(new ApiFieldError("inputRevision", ApiContractConstants.FieldErrorCodes.OutOfRange, "Input revision must be non-negative."));
        }

        var unit = JobRequestMapper.ParseUnit(request.Unit, errors);
        var settings = JobRequestMapper.MapSettings(request.Settings, unit, serverLimits, errors, out var requestedLimits, out _);

        PreviewSettingKey? activeSetting = null;
        if (request.ActiveSetting is not null)
        {
            if (PreviewSettingKeys.TryParse(request.ActiveSetting, out var parsedKey))
            {
                activeSetting = parsedKey;
            }
            else
            {
                errors.Add(new ApiFieldError(
                    "activeSetting",
                    ApiContractConstants.FieldErrorCodes.UnsupportedEnumValue,
                    $"Unsupported activeSetting '{request.ActiveSetting}'."));
            }
        }

        if (request.SampleLabel is not null)
        {
            var labelResult = new NameValidator().Validate(request.SampleLabel, "sampleLabel");
            foreach (var labelError in labelResult.Errors)
            {
                errors.Add(JobRequestMapper.NormalizeDomainError(labelError));
            }
        }

        var maxRows = Math.Min(PreviewLimits.MaxSampleRows, serverLimits.Demand.MaximumDemandRows);
        var maxExpanded = Math.Min(PreviewLimits.MaxExpandedSamplePieces, serverLimits.Demand.MaximumExpandedPieces);
        var demand = MapSampleDemand(request.SampleDemand, unit, maxRows, maxExpanded, errors, out var demandValid);

        if (errors.Count != 0 || settings is null || !demandValid || !request.InputRevision.HasValue)
        {
            return new PreviewEvaluationMappingResult(null, CreateValidationProblem(errors));
        }

        var evaluationRequest = new PreviewEvaluationRequest(
            request.InputRevision.Value,
            settings,
            demand,
            requestedLimits,
            activeSetting,
            request.SampleLabel);

        var evaluation = evaluator.Evaluate(evaluationRequest);
        if (!evaluation.IsSuccess)
        {
            var mappedErrors = evaluation.Errors.Select(JobRequestMapper.NormalizeDomainError).ToArray();
            return new PreviewEvaluationMappingResult(null, CreateValidationProblem(mappedErrors));
        }

        return new PreviewEvaluationMappingResult(MapResponse(evaluation.Value!), null);
    }

    private static List<RequiredPiece> MapSampleDemand(
        IReadOnlyList<DemandRowRequest?>? rows,
        LengthUnit? unit,
        int maxRows,
        long maxExpanded,
        List<ApiFieldError> errors,
        out bool demandValid)
    {
        var pieces = new List<RequiredPiece>();
        demandValid = true;

        if (rows is null)
        {
            errors.Add(new ApiFieldError("sampleDemand", ApiContractConstants.FieldErrorCodes.Required, "Sample demand is required."));
            demandValid = false;
            return pieces;
        }

        if (rows.Count == 0)
        {
            errors.Add(new ApiFieldError("sampleDemand", ApiContractConstants.FieldErrorCodes.Required, "At least one sample demand row is required."));
            demandValid = false;
            return pieces;
        }

        var limit = Math.Min(rows.Count, maxRows);
        var identifiers = new IdentifierValidator();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        long totalExpanded = 0;

        for (var i = 0; i < limit; i++)
        {
            var row = rows[i];
            var field = $"sampleDemand[{i}]";
            if (row is null)
            {
                errors.Add(new ApiFieldError(field, ApiContractConstants.FieldErrorCodes.Required, "A sample demand row is required."));
                demandValid = false;
                continue;
            }

            var rowOk = true;
            var idResult = identifiers.Validate(row.LineId, $"{field}.lineId");
            if (!idResult.IsSuccess)
            {
                foreach (var err in idResult.Errors)
                {
                    errors.Add(JobRequestMapper.NormalizeDomainError(err));
                }

                rowOk = false;
            }
            else if (!seenIds.Add(idResult.Value!))
            {
                errors.Add(new ApiFieldError(
                    $"{field}.lineId",
                    ApiContractConstants.FieldErrorCodes.DuplicateLineId,
                    "Line identifiers must be unique using ordinal comparison."));
                rowOk = false;
            }

            var lengthOk = JobRequestMapper.TryParseLength(row.Length, unit, false, $"{field}.length", errors, out var length);
            rowOk &= lengthOk;

            if (!row.Quantity.HasValue)
            {
                errors.Add(new ApiFieldError($"{field}.quantity", ApiContractConstants.FieldErrorCodes.Required, "Quantity is required."));
                rowOk = false;
            }
            else if (row.Quantity.Value <= 0)
            {
                errors.Add(new ApiFieldError($"{field}.quantity", ApiContractConstants.FieldErrorCodes.OutOfRange, "Quantity must be a positive integer."));
                rowOk = false;
            }
            else if (row.Quantity.Value > maxExpanded - totalExpanded)
            {
                errors.Add(new ApiFieldError(
                    "sampleDemand",
                    ApiContractConstants.FieldErrorCodes.LimitExceeded,
                    $"Expanded sample demand must not exceed {maxExpanded} pieces."));
                totalExpanded = maxExpanded;
                rowOk = false;
            }
            else
            {
                totalExpanded = checked(totalExpanded + row.Quantity.Value);
            }

            demandValid &= rowOk;
            if (rowOk)
            {
                pieces.Add(new RequiredPiece(idResult.Value!, length, row.Quantity!.Value));
            }
        }

        if (rows.Count > maxRows)
        {
            errors.Add(new ApiFieldError(
                "sampleDemand",
                ApiContractConstants.FieldErrorCodes.LimitExceeded,
                $"Sample demand must not exceed {maxRows} rows."));
            demandValid = false;
        }

        return pieces;
    }

    private static PreviewResponse MapResponse(PreviewEvaluationResult result)
    {
        var unit = result.Unit;
        var s = result.EffectiveSettings;
        var settingsResponse = new EffectiveSettingsResponse(
            unit.Symbol,
            ToLength(s.StockLength, unit),
            ToLength(s.BladeWidth, unit),
            s.KerfAccountingMode.ToString(),
            s.BoundaryPolicy.ToString(),
            ToLength(s.StartTrim, unit),
            ToLength(s.EndTrim, unit),
            ToLength(s.MinimumReusableLength, unit),
            s.Objective.ToString());

        var limitsResponse = new EffectiveExecutionLimitsResponse(
            result.EffectiveLimits.CandidateEvaluations,
            result.EffectiveLimits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture));

        var demandResponse = Array.AsReadOnly(result.SampleDemand
            .Select(row => new DemandRowResponse(row.LineId!, ToLength(row.Length, unit), row.Quantity))
            .ToArray());

        var placementsResponse = Array.AsReadOnly(result.Placements
            .Select(p => new PreviewPlacementOutcomeResponse(
                p.LineId,
                p.InstanceIndex,
                ToLength(p.Length, unit),
                p.Status.ToString(),
                p.AccountedKerf.HasValue ? ToLength(p.AccountedKerf.Value, unit) : null,
                p.BladeOverhang.HasValue ? ToLength(p.BladeOverhang.Value, unit) : null,
                p.IsExactFit,
                p.FailureReason?.ToString()))
            .ToArray());

        var b = result.Bar;
        var barResponse = new PreviewBarSummaryResponse(
            ToLength(b.StockLength, unit),
            ToLength(b.StartTrim, unit),
            ToLength(b.EndTrim, unit),
            ToLength(b.UsableLength, unit),
            ToLength(b.PiecesLength, unit),
            ToLength(b.AccountedKerf, unit),
            ToLength(b.ConfiguredBladeWidth, unit),
            ToLength(b.RemainingLength, unit),
            ToLength(b.ReusableRemnantLength, unit),
            ToLength(b.ScrapLength, unit),
            ToLength(b.DiscardedLength, unit),
            ToLength(b.AccountedMaterialLength, unit),
            b.IsMaterialBalanced,
            b.RemainderClassification.ToString());

        var segmentsResponse = Array.AsReadOnly(result.Segments
            .Select(seg => new PreviewBarSegmentResponse(
                seg.SegmentType.ToString(),
                ToCoordinate(seg.StartInternalUnits, unit),
                ToCoordinate(seg.EndInternalUnits, unit),
                ToCoordinate(seg.LengthInternalUnits, unit),
                seg.LineId,
                seg.InstanceIndex,
                seg.ConfiguredBladeWidth.HasValue ? ToLength(seg.ConfiguredBladeWidth.Value, unit) : null,
                seg.IsExactFit,
                seg.IsOverhang,
                Array.AsReadOnly(seg.AffectedBySettings.Select(PreviewSettingKeys.ToWireName).ToArray())))
            .ToArray());

        var feedbackResponse = Array.AsReadOnly(result.SettingFeedback
            .Select(f => new PreviewSettingFeedbackResponse(
                PreviewSettingKeys.ToWireName(f.SettingKey),
                f.EffectKind.ToString(),
                f.IsApplicable,
                f.Summary,
                Array.AsReadOnly(f.AffectedSegmentTypes.Select(static t => t.ToString()).ToArray())))
            .ToArray());

        var obj = result.ObjectiveWorkedComparison;
        var objUnit = obj.Unit;
        var objectiveResponse = new PreviewObjectiveWorkedComparisonResponse(
            obj.IsIllustrative,
            obj.IsComputedOptimum,
            objUnit.Symbol,
            ToLength(obj.StockLength, objUnit),
            ToLength(obj.BladeWidth, objUnit),
            ToLength(obj.MinimumReusableLength, objUnit),
            Array.AsReadOnly(obj.SamplePieces.Select(p => ToLength(p, objUnit)).ToArray()),
            Array.AsReadOnly(obj.Candidates.Select(c => new PreviewObjectiveCandidateSummaryResponse(
                c.Label,
                c.UsedBarCount,
                ToLength(c.DiscardedLength, objUnit),
                Array.AsReadOnly(c.ReusableRemnants.Select(r => ToLength(r, objUnit)).ToArray()))).ToArray()),
            obj.BarsThenWastePreferredLabel,
            obj.WasteThenBarsPreferredLabel,
            obj.Explanation);

        var bp = result.BoundaryPolicyExample;
        var bpUnit = bp.Unit;
        var boundaryResponse = new PreviewBoundaryPolicyExampleResponse(
            bp.IsIllustrative,
            bpUnit.Symbol,
            ToLength(bp.StockLength, bpUnit),
            ToLength(bp.BladeWidth, bpUnit),
            ToLength(bp.PieceLength, bpUnit),
            Array.AsReadOnly(bp.Cases.Select(c => new PreviewBoundaryPolicyCaseResponse(
                c.KerfAccountingMode.ToString(),
                c.BoundaryPolicy.ToString(),
                c.IsFeasible,
                c.AccountedKerf.HasValue ? ToLength(c.AccountedKerf.Value, bpUnit) : null,
                c.BladeOverhang.HasValue ? ToLength(c.BladeOverhang.Value, bpUnit) : null,
                c.RemainingLength.HasValue ? ToLength(c.RemainingLength.Value, bpUnit) : null,
                c.FailureReason?.ToString(),
                c.Explanation)).ToArray()),
            bp.Explanation);

        return new PreviewResponse(
            ApiContractConstants.SchemaVersion,
            result.InputRevision,
            result.IsIllustrative,
            result.IsOptimizationResult,
            unit.Symbol,
            result.ActiveSetting.HasValue ? PreviewSettingKeys.ToWireName(result.ActiveSetting.Value) : null,
            result.SampleLabel,
            result.EvaluationStatus.ToString(),
            settingsResponse,
            limitsResponse,
            demandResponse,
            placementsResponse,
            barResponse,
            segmentsResponse,
            feedbackResponse,
            objectiveResponse,
            boundaryResponse,
            result.TextSummary);
    }

    private static LengthValueResponse ToLength(Length length, LengthUnit unit)
    {
        var withUnit = LengthOperations.WithDisplayUnit(length, unit);
        return new LengthValueResponse(withUnit.InternalValue, LengthOperations.Format(withUnit));
    }

    private static LengthValueResponse ToCoordinate(long internalUnits, LengthUnit unit)
    {
        if (internalUnits >= 0 && internalUnits <= LengthOperations.MaxInternalUnits)
        {
            var length = LengthOperations.FromInternalUnits(internalUnits, unit, allowZero: true);
            return new LengthValueResponse(length.InternalValue, LengthOperations.Format(length));
        }

        // Blade overhang coordinates can extend slightly past the 10 km individual Length maximum.
        var (unitScale, decimalScale, precision) = unit.Symbol switch
        {
            "mm" => (ApiContractConstants.InternalUnitsPerMillimeter, 1_000_000L, 6),
            "cm" => (ApiContractConstants.InternalUnitsPerMillimeter * 10L, 10_000_000L, 7),
            "m" => (ApiContractConstants.InternalUnitsPerMillimeter * 1_000L, 1_000_000_000L, 9),
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit.Symbol, "Unsupported length unit.")
        };
        var whole = (internalUnits / unitScale).ToString(CultureInfo.InvariantCulture);
        var remainder = internalUnits % unitScale;
        if (remainder == 0)
        {
            return new LengthValueResponse(internalUnits, whole);
        }

        var fraction = checked(remainder * (decimalScale / unitScale));
        var formattedFraction = fraction.ToString($"D{precision}", CultureInfo.InvariantCulture).TrimEnd('0');
        return new LengthValueResponse(internalUnits, $"{whole}.{formattedFraction}");
    }

    private static ApiProblemDetails CreateValidationProblem(IReadOnlyList<ApiFieldError> errors)
    {
        return JobResponseMapper.CreateProblem(
            400,
            ApiContractConstants.ErrorCodes.ValidationFailed,
            "Validation failed",
            "One or more preview request fields are invalid.",
            errors);
    }
}
