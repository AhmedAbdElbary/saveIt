using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Persistence.Serialization;

/// <summary>Strict versioned serializer and Domain-validated hydrator for immutable PostgreSQL JSONB snapshots.</summary>
public static class SnapshotJsonSerializer
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        WriteIndented = false
    };

    public static string SerializeProblem(CuttingProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var dto = new ProblemSnapshotJson
        {
            SchemaVersion = CurrentSchemaVersion,
            Material = PostgresNulCodec.Encode(problem.Material),
            Profile = PostgresNulCodec.Encode(problem.Profile),
            Settings = ToSettingsJson(problem.Settings),
            Pieces = problem.Pieces.Select(ToRequiredPieceJson).ToList()
        };

        return JsonSerializer.Serialize(dto, SerializerOptions);
    }

    public static CuttingProblem DeserializeProblem(string json)
    {
        var dto = DeserializeStrict<ProblemSnapshotJson>(json, "problem snapshot");
        RequireSchemaVersion(dto.SchemaVersion, "problem snapshot");

        var material = DecodeRequiredText(dto.Material, "problem snapshot.material");
        var profile = DecodeRequiredText(dto.Profile, "problem snapshot.profile");

        return BuildValidatedProblem(material, profile, dto.Settings, dto.Pieces, "problem snapshot");
    }

    public static string SerializeEffectiveLimits(EffectiveExecutionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);

        var dto = new EffectiveLimitsSnapshotJson
        {
            SchemaVersion = CurrentSchemaVersion,
            CandidateEvaluations = limits.CandidateEvaluations,
            ExecutionTimeTicks = limits.ExecutionTime.Ticks
        };

        return JsonSerializer.Serialize(dto, SerializerOptions);
    }

    public static EffectiveExecutionLimits DeserializeEffectiveLimits(string json)
    {
        var dto = DeserializeStrict<EffectiveLimitsSnapshotJson>(json, "effective limits snapshot");
        RequireSchemaVersion(dto.SchemaVersion, "effective limits snapshot");

        if (dto.CandidateEvaluations <= 0)
        {
            throw new InvalidOperationException("Effective limits snapshot candidateEvaluations must be positive.");
        }

        if (dto.ExecutionTimeTicks <= 0)
        {
            throw new InvalidOperationException("Effective limits snapshot executionTimeTicks must be positive.");
        }

        var executionTime = TimeSpan.FromTicks(dto.ExecutionTimeTicks);
        var maxEvaluations = Math.Max(ServerLimits.DefaultMaximumCandidateEvaluations, dto.CandidateEvaluations);
        var maxDuration = executionTime > ServerLimits.DefaultMaximumExecutionTime
            ? executionTime
            : ServerLimits.DefaultMaximumExecutionTime;

        var historicalCeilings = new ServerLimits(DemandLimits.Default, maxEvaluations, maxDuration);
        var requested = new RequestedExecutionLimits(dto.CandidateEvaluations, executionTime);
        var result = EffectiveExecutionLimits.Create(requested, historicalCeilings);
        if (!result.IsSuccess || result.Value is null)
        {
            var reason = string.Join("; ", result.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Effective limits snapshot is invalid: {reason}");
        }

        return result.Value;
    }

    public static string SerializePlan(CuttingPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var dto = new CuttingPlanSnapshotJson
        {
            SchemaVersion = CurrentSchemaVersion,
            Material = PostgresNulCodec.Encode(plan.Material),
            Profile = PostgresNulCodec.Encode(plan.Profile),
            Settings = ToSettingsJson(plan.Settings),
            Pieces = plan.Pieces.Select(ToRequiredPieceJson).ToList(),
            AlgorithmName = PostgresNulCodec.Encode(plan.AlgorithmName),
            AlgorithmVersion = PostgresNulCodec.Encode(plan.AlgorithmVersion),
            SolverTerminationReason = plan.SolverTerminationReason?.ToString(),
            OptimalityProven = plan.OptimalityProven,
            Bars = plan.Bars.Select(ToBarJson).ToList(),
            Totals = new CuttingPlanTotalsSnapshotJson
            {
                UsedBarCount = plan.Totals.UsedBarCount,
                TotalPieceCount = plan.Totals.TotalPieceCount,
                TotalStockInternalUnits = plan.Totals.TotalStockInternalUnits,
                TotalStartTrimInternalUnits = plan.Totals.TotalStartTrimInternalUnits,
                TotalEndTrimInternalUnits = plan.Totals.TotalEndTrimInternalUnits,
                TotalPiecesInternalUnits = plan.Totals.TotalPiecesInternalUnits,
                TotalAccountedKerfInternalUnits = plan.Totals.TotalAccountedKerfInternalUnits,
                TotalRemainingInternalUnits = plan.Totals.TotalRemainingInternalUnits,
                TotalReusableRemnantInternalUnits = plan.Totals.TotalReusableRemnantInternalUnits,
                TotalScrapInternalUnits = plan.Totals.TotalScrapInternalUnits,
                TotalDiscardedInternalUnits = plan.Totals.TotalDiscardedInternalUnits
            }
        };

        return JsonSerializer.Serialize(dto, SerializerOptions);
    }

    public static CuttingPlan DeserializePlan(string json)
    {
        var dto = DeserializeStrict<CuttingPlanSnapshotJson>(json, "cutting plan snapshot");
        RequireSchemaVersion(dto.SchemaVersion, "cutting plan snapshot");

        if (dto.OptimalityProven)
        {
            throw new InvalidOperationException("Cutting plan snapshot cannot claim optimalityProven = true.");
        }

        if (dto.Bars is null)
        {
            throw new InvalidOperationException("Cutting plan snapshot bars collection is required.");
        }

        if (dto.Totals is null)
        {
            throw new InvalidOperationException("Cutting plan snapshot totals are required.");
        }

        var material = DecodeRequiredText(dto.Material, "cutting plan snapshot.material");
        var profile = DecodeRequiredText(dto.Profile, "cutting plan snapshot.profile");
        var algorithmName = DecodeRequiredText(dto.AlgorithmName, "cutting plan snapshot.algorithmName");
        var algorithmVersion = DecodeRequiredText(dto.AlgorithmVersion, "cutting plan snapshot.algorithmVersion");

        var problem = BuildValidatedProblem(material, profile, dto.Settings, dto.Pieces, "cutting plan snapshot");
        var unit = problem.Settings.Unit!;

        SolverTerminationReason? solverReason = null;
        if (dto.SolverTerminationReason is not null)
        {
            solverReason = ParseStrictEnum<SolverTerminationReason>(dto.SolverTerminationReason, "solverTerminationReason");
        }

        var candidateBars = new List<CandidateBar>(dto.Bars.Count);
        for (var i = 0; i < dto.Bars.Count; i++)
        {
            var barDto = dto.Bars[i] ?? throw new InvalidOperationException($"Cutting plan snapshot bar[{i}] must not be null.");
            if (barDto.BarIndex != i)
            {
                throw new InvalidOperationException($"Cutting plan snapshot bar[{i}] has mismatched barIndex {barDto.BarIndex}.");
            }

            if (barDto.Placements is null)
            {
                throw new InvalidOperationException($"Cutting plan snapshot bar[{i}].placements is required.");
            }

            var placements = new List<CandidatePlacement>(barDto.Placements.Count);
            for (var j = 0; j < barDto.Placements.Count; j++)
            {
                var placementDto = barDto.Placements[j]
                    ?? throw new InvalidOperationException($"Cutting plan snapshot bar[{i}].placements[{j}] must not be null.");
                var pieceLength = FromInternalUnitsStrict(placementDto.LengthInternalUnits, unit, allowZero: false, $"bar[{i}].placements[{j}].lengthInternalUnits");
                placements.Add(new CandidatePlacement(placementDto.LineId, placementDto.InstanceIndex, pieceLength));
            }

            candidateBars.Add(new CandidateBar(placements));
        }

        var claimedTotals = new CuttingPlanTotals(
            dto.Totals.UsedBarCount,
            dto.Totals.TotalPieceCount,
            dto.Totals.TotalStockInternalUnits,
            dto.Totals.TotalStartTrimInternalUnits,
            dto.Totals.TotalEndTrimInternalUnits,
            dto.Totals.TotalPiecesInternalUnits,
            dto.Totals.TotalAccountedKerfInternalUnits,
            dto.Totals.TotalRemainingInternalUnits,
            dto.Totals.TotalReusableRemnantInternalUnits,
            dto.Totals.TotalScrapInternalUnits,
            dto.Totals.TotalDiscardedInternalUnits);

        var candidate = new CuttingPlanCandidate(
            material,
            profile,
            problem.Settings,
            candidateBars,
            algorithmName,
            algorithmVersion,
            solverReason,
            isComplete: true,
            optimalityProven: dto.OptimalityProven,
            claimedTotals: claimedTotals);

        var validation = CuttingPlanValidator.Validate(problem, candidate);
        if (!validation.IsSuccess || validation.Value is null)
        {
            var reason = string.Join("; ", validation.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Cutting plan snapshot failed domain validation: {reason}");
        }

        VerifyBarsAndPlacementKerfMatchSnapshot(validation.Value, dto.Bars);
        return validation.Value;
    }

    private static CuttingSettingsSnapshotJson ToSettingsJson(CuttingSettings settings)
    {
        var unit = settings.Unit ?? throw new ArgumentException("Cutting settings must specify an explicit display unit.", nameof(settings));

        return new CuttingSettingsSnapshotJson
        {
            UnitSymbol = unit.Symbol,
            StockLengthInternalUnits = settings.StockLength.InternalValue,
            BladeWidthInternalUnits = settings.BladeWidth.InternalValue,
            KerfAccountingMode = settings.KerfAccountingMode.ToString(),
            BoundaryPolicy = settings.BoundaryPolicy.ToString(),
            StartTrimInternalUnits = settings.StartTrim.InternalValue,
            EndTrimInternalUnits = settings.EndTrim.InternalValue,
            MinimumReusableLengthInternalUnits = settings.MinimumReusableLength.InternalValue,
            Objective = settings.Objective.ToString()
        };
    }

    private static RequiredPieceSnapshotJson ToRequiredPieceJson(RequiredPiece piece)
    {
        var lineId = piece.LineId ?? throw new ArgumentException("Required piece lineId must not be null.", nameof(piece));

        return new RequiredPieceSnapshotJson
        {
            LineId = lineId,
            LengthInternalUnits = piece.Length.InternalValue,
            Quantity = piece.Quantity
        };
    }

    private static CuttingPlanBarSnapshotJson ToBarJson(CuttingPlanBar bar)
    {
        var accounting = bar.Accounting;

        return new CuttingPlanBarSnapshotJson
        {
            BarIndex = bar.BarIndex,
            StockLengthInternalUnits = accounting.StockLength.InternalValue,
            StartTrimInternalUnits = accounting.StartTrim.InternalValue,
            EndTrimInternalUnits = accounting.EndTrim.InternalValue,
            UsableLengthInternalUnits = accounting.UsableLength.InternalValue,
            PiecesLengthInternalUnits = accounting.PiecesLength.InternalValue,
            AccountedKerfInternalUnits = accounting.AccountedKerf.InternalValue,
            RemainingLengthInternalUnits = accounting.RemainingLength.InternalValue,
            ReusableRemnantLengthInternalUnits = accounting.ReusableRemnantLength.InternalValue,
            ScrapLengthInternalUnits = accounting.ScrapLength.InternalValue,
            DiscardedLengthInternalUnits = accounting.DiscardedLength.InternalValue,
            PieceCount = accounting.PieceCount,
            Placements = bar.Placements.Select(static placement => new PlacedPieceSnapshotJson
            {
                LineId = placement.LineId,
                InstanceIndex = placement.InstanceIndex,
                LengthInternalUnits = placement.Length.InternalValue,
                AccountedKerfInternalUnits = placement.AccountedKerf.InternalValue
            }).ToList()
        };
    }

    private static CuttingProblem BuildValidatedProblem(
        string material,
        string profile,
        CuttingSettingsSnapshotJson settingsDto,
        List<RequiredPieceSnapshotJson> piecesDto,
        string context)
    {
        if (settingsDto is null)
        {
            throw new InvalidOperationException($"The {context} settings object is required.");
        }

        if (piecesDto is null || piecesDto.Count == 0)
        {
            throw new InvalidOperationException($"The {context} pieces collection must be non-empty.");
        }

        var unit = ParseUnit(settingsDto.UnitSymbol);
        var settings = new CuttingSettings(
            unit,
            FromInternalUnitsStrict(settingsDto.StockLengthInternalUnits, unit, allowZero: false, "settings.stockLengthInternalUnits"),
            FromInternalUnitsStrict(settingsDto.BladeWidthInternalUnits, unit, allowZero: true, "settings.bladeWidthInternalUnits"),
            ParseStrictEnum<KerfAccountingMode>(settingsDto.KerfAccountingMode, "settings.kerfAccountingMode"),
            FromInternalUnitsStrict(settingsDto.MinimumReusableLengthInternalUnits, unit, allowZero: true, "settings.minimumReusableLengthInternalUnits"),
            FromInternalUnitsStrict(settingsDto.StartTrimInternalUnits, unit, allowZero: true, "settings.startTrimInternalUnits"),
            FromInternalUnitsStrict(settingsDto.EndTrimInternalUnits, unit, allowZero: true, "settings.endTrimInternalUnits"),
            ParseStrictEnum<ActualCutBoundaryPolicy>(settingsDto.BoundaryPolicy, "settings.boundaryPolicy"),
            ParseStrictEnum<OptimizationObjective>(settingsDto.Objective, "settings.objective"));

        var pieces = new List<RequiredPiece>(piecesDto.Count);
        long expandedCount = 0;
        for (var i = 0; i < piecesDto.Count; i++)
        {
            var pieceDto = piecesDto[i] ?? throw new InvalidOperationException($"The {context} pieces[{i}] entry must not be null.");
            if (pieceDto.Quantity <= 0)
            {
                throw new InvalidOperationException($"The {context} pieces[{i}].quantity must be positive.");
            }

            expandedCount = checked(expandedCount + pieceDto.Quantity);
            var length = FromInternalUnitsStrict(pieceDto.LengthInternalUnits, unit, allowZero: false, $"pieces[{i}].lengthInternalUnits");
            pieces.Add(new RequiredPiece(pieceDto.LineId, length, pieceDto.Quantity));
        }

        var historicalLimits = new DemandLimits(
            Math.Max(DemandLimits.DefaultMaximumDemandRows, pieces.Count),
            Math.Max(DemandLimits.DefaultMaximumExpandedPieces, expandedCount));

        var result = CuttingProblemFactory.Create(material, profile, settings, pieces, historicalLimits);
        if (!result.IsSuccess || result.Value is null)
        {
            var reason = string.Join("; ", result.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"The {context} failed domain validation: {reason}");
        }

        return result.Value;
    }

    private static void VerifyBarsAndPlacementKerfMatchSnapshot(CuttingPlan plan, List<CuttingPlanBarSnapshotJson> snapshotBars)
    {
        for (var i = 0; i < plan.Bars.Count; i++)
        {
            var replayed = plan.Bars[i];
            var snapshot = snapshotBars[i];
            var accounting = replayed.Accounting;

            if (snapshot.StockLengthInternalUnits != accounting.StockLength.InternalValue
                || snapshot.StartTrimInternalUnits != accounting.StartTrim.InternalValue
                || snapshot.EndTrimInternalUnits != accounting.EndTrim.InternalValue
                || snapshot.UsableLengthInternalUnits != accounting.UsableLength.InternalValue
                || snapshot.PiecesLengthInternalUnits != accounting.PiecesLength.InternalValue
                || snapshot.AccountedKerfInternalUnits != accounting.AccountedKerf.InternalValue
                || snapshot.RemainingLengthInternalUnits != accounting.RemainingLength.InternalValue
                || snapshot.ReusableRemnantLengthInternalUnits != accounting.ReusableRemnantLength.InternalValue
                || snapshot.ScrapLengthInternalUnits != accounting.ScrapLength.InternalValue
                || snapshot.DiscardedLengthInternalUnits != accounting.DiscardedLength.InternalValue
                || snapshot.PieceCount != accounting.PieceCount)
            {
                throw new InvalidOperationException($"Cutting plan snapshot bar[{i}] accounting does not match replayed domain accounting.");
            }

            for (var j = 0; j < replayed.Placements.Count; j++)
            {
                if (snapshot.Placements[j].AccountedKerfInternalUnits != replayed.Placements[j].AccountedKerf.InternalValue)
                {
                    throw new InvalidOperationException(
                        $"Cutting plan snapshot bar[{i}].placements[{j}] accountedKerfInternalUnits does not match replayed domain accounting.");
                }
            }
        }
    }

    private static T DeserializeStrict<T>(string json, string context)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException($"The {context} JSON must not be null or blank.");
        }

        try
        {
            ValidateNoDuplicateProperties(json, context);
            return JsonSerializer.Deserialize<T>(json, SerializerOptions)
                ?? throw new InvalidOperationException($"The {context} JSON deserialized to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"The {context} JSON is malformed or contains unsupported properties: {ex.Message}", ex);
        }
    }

    private static void ValidateNoDuplicateProperties(string json, string context)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var readerOptions = new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow
        };
        var reader = new Utf8JsonReader(bytes, readerOptions);
        var stack = new Stack<HashSet<string>>();

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    stack.Push(new HashSet<string>(StringComparer.Ordinal));
                    break;
                case JsonTokenType.EndObject:
                    if (stack.Count > 0)
                    {
                        stack.Pop();
                    }
                    break;
                case JsonTokenType.PropertyName:
                    var propertyName = reader.GetString() ?? string.Empty;
                    if (stack.Count > 0 && !stack.Peek().Add(propertyName))
                    {
                        throw new InvalidOperationException($"The {context} JSON contains duplicate property '{propertyName}'.");
                    }
                    break;
            }
        }
    }

    private static void RequireSchemaVersion(int version, string context)
    {
        if (version != CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Unsupported {context} schemaVersion {version}; only version {CurrentSchemaVersion} is supported.");
        }
    }

    private static LengthUnit ParseUnit(string symbol)
    {
        return symbol switch
        {
            "mm" => LengthUnit.Millimeter,
            "cm" => LengthUnit.Centimeter,
            "m" => LengthUnit.Meter,
            _ => throw new InvalidOperationException($"Unsupported length unit symbol '{symbol}' in snapshot.")
        };
    }

    private static Length FromInternalUnitsStrict(long internalUnits, LengthUnit unit, bool allowZero, string field)
    {
        try
        {
            return LengthOperations.FromInternalUnits(internalUnits, unit, allowZero);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidOperationException($"Snapshot field '{field}' has invalid length {internalUnits}: {ex.Message}", ex);
        }
    }

    private static string DecodeRequiredText(string? encoded, string field)
    {
        if (encoded is null)
        {
            throw new InvalidOperationException($"Snapshot field '{field}' must not be null.");
        }

        return PostgresNulCodec.Decode(encoded);
    }

    private static TEnum ParseStrictEnum<TEnum>(string value, string field)
        where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(value, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed)
            && string.Equals(parsed.ToString(), value, StringComparison.Ordinal))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Snapshot field '{field}' has unsupported {typeof(TEnum).Name} value '{value}'.");
    }
}
