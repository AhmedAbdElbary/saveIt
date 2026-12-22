using System.Globalization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;
using CuttingOptimizer.Shared.Contracts.V1;

namespace CuttingOptimizer.Web.Contracts.V1;

/// <summary>Outcome of extracting ceiling-independent replay identity from a submission request.</summary>
public sealed record JobSubmissionIdentityResult(string? IdempotencyKey, RequestFingerprint? Fingerprint, ApiProblemDetails? Error)
{
    public bool IsSuccess { get { return IdempotencyKey is not null && Fingerprint is not null && Error is null; } }
}

/// <summary>Outcome of mapping an external submission request to an Application command and fingerprint.</summary>
public sealed record JobSubmissionMappingResult(JobSubmissionCommand? Command, RequestFingerprint? Fingerprint, ApiProblemDetails? Error)
{
    public bool IsSuccess { get { return Command is not null && Fingerprint is not null && Error is null; } }
}

/// <summary>Maps and validates v1 job requests against Domain and Application rules.</summary>
public static class JobRequestMapper
{
    private static readonly DemandLimits UnboundedStructuralDemandLimits = new(int.MaxValue, long.MaxValue);

    public static JobSubmissionIdentityResult TryExtractSubmissionIdentityJson(ReadOnlySpan<byte> utf8Json, string? idempotencyKey)
    {
        if (!TryValidateKey(idempotencyKey, out var keyError)) { return new(null, null, keyError); }
        if (!ApiJsonSerialization.TryDeserializeSubmitJobRequest(utf8Json, out var request, out var jsonError)) { return new(null, null, jsonError); }
        return TryExtractSubmissionIdentity(request!, idempotencyKey);
    }

    public static JobSubmissionIdentityResult TryExtractSubmissionIdentity(SubmitJobRequest request, string? idempotencyKey)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ValidateCore(request, idempotencyKey, UnboundedStructuralDemandLimits, null, out _, out _, out var fp, out var err)) { return new(null, null, err); }
        return new(idempotencyKey, fp, null);
    }

    public static JobSubmissionMappingResult ValidateAndMapSubmissionJson(
        ReadOnlySpan<byte> utf8Json, string? idempotencyKey, Guid jobId, string trustedOwner, DateTime submittedAtUtc, ServerLimits serverLimits)
    {
        if (!TryValidateKey(idempotencyKey, out var keyError)) { return new(null, null, keyError); }
        if (!ApiJsonSerialization.TryDeserializeSubmitJobRequest(utf8Json, out var request, out var jsonError)) { return new(null, null, jsonError); }
        return ValidateAndMapSubmission(request!, idempotencyKey, jobId, trustedOwner, submittedAtUtc, serverLimits);
    }

    public static JobSubmissionMappingResult ValidateAndMapSubmission(
        SubmitJobRequest request, string? idempotencyKey, Guid jobId, string trustedOwner, DateTime submittedAtUtc, ServerLimits serverLimits)
    {
        ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(serverLimits);
        if (!ValidateCore(request, idempotencyKey, serverLimits.Demand, serverLimits, out var problem, out var effectiveLimits, out var fp, out var err)) { return new(null, null, err); }
        return new(new JobSubmissionCommand(jobId, idempotencyKey!, fp!.Value, trustedOwner, problem!, effectiveLimits!, submittedAtUtc), fp, null);
    }

    private static bool ValidateCore(
        SubmitJobRequest request, string? idempotencyKey, DemandLimits demandLimits, ServerLimits? serverLimits,
        out CuttingProblem? problem, out EffectiveExecutionLimits? effectiveLimits, out RequestFingerprint? fingerprint, out ApiProblemDetails? error)
    {
        problem = null; effectiveLimits = null; fingerprint = null;
        if (!TryValidateKey(idempotencyKey, out error)) { return false; }

        var errors = new List<ApiFieldError>();
        if (!request.SchemaVersion.HasValue) { errors.Add(new("schemaVersion", ApiContractConstants.FieldErrorCodes.Required, "Schema version is required.")); }
        else if (request.SchemaVersion.Value != ApiContractConstants.SchemaVersion) { errors.Add(new("schemaVersion", ApiContractConstants.FieldErrorCodes.UnsupportedSchemaVersion, $"Only schemaVersion {ApiContractConstants.SchemaVersion} is supported.")); }

        var unit = ParseUnit(request.Unit, errors);
        var settings = MapSettings(request.Settings, unit, serverLimits, errors, out var requestedLimits, out effectiveLimits);
        var pieces = MapDemand(request.Demand, unit, demandLimits, errors, out var demandParseOk);
        var problemResult = settings is not null && demandParseOk ? CuttingProblemFactory.Create(request.Material, request.Profile, settings, pieces, demandLimits) : null;
        if (problemResult is { IsSuccess: false }) { foreach (var err in problemResult.Errors) { errors.Add(NormalizeDomainError(err)); } }
        else if (problemResult is null) { ValidateNamesAndMissingDemand(request.Material, request.Profile, request.Demand, demandLimits.MaximumDemandRows, errors); }

        if (errors.Count != 0 || problemResult?.Value is null || (serverLimits is not null && effectiveLimits is null))
        { error = JobResponseMapper.CreateProblem(400, ApiContractConstants.ErrorCodes.ValidationFailed, "Validation failed", "One or more request fields are invalid.", errors); return false; }

        problem = problemResult.Value;
        fingerprint = RequestFingerprintCalculator.Compute(problem, requestedLimits, ApiContractConstants.SchemaVersion);
        error = null; return true;
    }

    private static bool TryValidateKey(string? idempotencyKey, out ApiProblemDetails? error)
    {
        var status = IdempotencyKeyRules.Validate(idempotencyKey, out var message);
        if (status == IdempotencyKeyValidationStatus.Valid) { error = null; return true; }
        var errorCode = status == IdempotencyKeyValidationStatus.Missing ? ApiContractConstants.ErrorCodes.MissingIdempotencyKey : ApiContractConstants.ErrorCodes.InvalidIdempotencyKey;
        var fieldCode = status == IdempotencyKeyValidationStatus.Missing ? ApiContractConstants.FieldErrorCodes.Required : ApiContractConstants.FieldErrorCodes.InvalidFormat;
        error = JobResponseMapper.CreateProblem(400, errorCode, "Invalid Idempotency-Key", message, [new ApiFieldError(ApiContractConstants.IdempotencyKeyHeaderName, fieldCode, message)]);
        return false;
    }

    internal static LengthUnit? ParseUnit(string? unitText, List<ApiFieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(unitText)) { errors.Add(new("unit", ApiContractConstants.FieldErrorCodes.Required, "Unit is required.")); return null; }
        if (unitText is "mm" or "cm" or "m") { return unitText == "mm" ? LengthUnit.Millimeter : (unitText == "cm" ? LengthUnit.Centimeter : LengthUnit.Meter); }
        errors.Add(new("unit", ApiContractConstants.FieldErrorCodes.UnsupportedEnumValue, "Unit must be 'mm', 'cm', or 'm'.")); return null;
    }

    internal static CuttingSettings? MapSettings(
        JobSettingsRequest? req, LengthUnit? unit, ServerLimits? serverLimits, List<ApiFieldError> errors,
        out RequestedExecutionLimits? requestedLimits, out EffectiveExecutionLimits? effectiveLimits)
    {
        requestedLimits = null; effectiveLimits = null;
        if (req is null) { errors.Add(new("settings", ApiContractConstants.FieldErrorCodes.Required, "Settings are required.")); return null; }
        var ok = TryParseLength(req.StockLength, unit, false, "settings.stockLength", errors, out var stock)
            & TryParseLength(req.BladeWidth, unit, true, "settings.bladeWidth", errors, out var blade)
            & TryParseLength(req.MinReusableRemnant, unit, true, "settings.minReusableRemnant", errors, out var remnant)
            & TryParseLength(req.StartTrim ?? "0", unit, true, "settings.startTrim", errors, out var startTrim)
            & TryParseLength(req.EndTrim ?? "0", unit, true, "settings.endTrim", errors, out var endTrim)
            & TryParseEnum<KerfAccountingMode>(req.KerfAccountingMode, true, "settings.kerfAccountingMode", errors, out var kerfMode)
            & TryParseEnum<ActualCutBoundaryPolicy>(req.ActualCutBoundaryPolicy ?? nameof(ActualCutBoundaryPolicy.RequireFullKerf), false, "settings.actualCutBoundaryPolicy", errors, out var boundary)
            & TryParseEnum<OptimizationObjective>(req.Objective ?? nameof(OptimizationObjective.BarsThenWaste), false, "settings.objective", errors, out var objective);
        effectiveLimits = ResolveLimits(req.RequestedLimits, serverLimits, errors, out requestedLimits);
        if (!ok && kerfMode == KerfAccountingMode.ConservativePerPiece && boundary == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd)
        { errors.Add(new("settings.actualCutBoundaryPolicy", ApiContractConstants.FieldErrorCodes.IncompatiblePolicy, "Partial kerf is incompatible with conservative accounting.")); }
        return ok && unit is not null ? new CuttingSettings(unit, stock, blade, kerfMode, remnant, startTrim, endTrim, boundary, objective) : null;
    }

    private static EffectiveExecutionLimits? ResolveLimits(
        RequestedExecutionLimitsRequest? req, ServerLimits? serverLimits, List<ApiFieldError> errors, out RequestedExecutionLimits? requestedLimits)
    {
        requestedLimits = null;
        if (req is not null)
        {
            if (!req.CandidateEvaluations.HasValue) { errors.Add(new("settings.requestedLimits.candidateEvaluations", ApiContractConstants.FieldErrorCodes.Required, "Candidate evaluations are required.")); }
            var time = TimeSpan.Zero;
            var hasTime = !string.IsNullOrWhiteSpace(req.ExecutionTime) && TimeSpan.TryParseExact(req.ExecutionTime, "c", CultureInfo.InvariantCulture, out time);
            if (string.IsNullOrWhiteSpace(req.ExecutionTime)) { errors.Add(new("settings.requestedLimits.executionTime", ApiContractConstants.FieldErrorCodes.Required, "Execution time is required.")); }
            else if (!hasTime) { errors.Add(new("settings.requestedLimits.executionTime", ApiContractConstants.FieldErrorCodes.InvalidFormat, "Execution time must use invariant hh:mm:ss[.fffffff] format.")); }
            if (!req.CandidateEvaluations.HasValue || !hasTime) { return null; }
            requestedLimits = new RequestedExecutionLimits(req.CandidateEvaluations.Value, time);
        }
        if (requestedLimits is not null)
        {
            if (requestedLimits.CandidateEvaluations <= 0) { errors.Add(new("settings.requestedLimits.candidateEvaluations", ApiContractConstants.FieldErrorCodes.OutOfRange, "Candidate evaluations must be positive.")); }
            if (requestedLimits.ExecutionTime <= TimeSpan.Zero) { errors.Add(new("settings.requestedLimits.executionTime", ApiContractConstants.FieldErrorCodes.OutOfRange, "Execution time must be positive.")); }
        }
        if (serverLimits is null) { return null; }
        var result = EffectiveExecutionLimits.Create(requestedLimits, serverLimits);
        if (result.IsSuccess) { return result.Value; }
        foreach (var err in result.Errors)
        {
            if (requestedLimits is not null &&
                ((err.Field == "requestedLimits.candidateEvaluations" && requestedLimits.CandidateEvaluations <= 0) ||
                 (err.Field == "requestedLimits.executionTime" && requestedLimits.ExecutionTime <= TimeSpan.Zero)))
            { continue; }
            errors.Add(NormalizeDomainError(err));
        }
        return null;
    }

    private static List<RequiredPiece?>? MapDemand(IReadOnlyList<DemandRowRequest?>? rows, LengthUnit? unit, DemandLimits limits, List<ApiFieldError> errors, out bool parseOk)
    {
        parseOk = true; if (rows is null) { return null; }
        var limit = Math.Min(rows.Count, limits.MaximumDemandRows); var pieces = new List<RequiredPiece?>(limit);
        for (var i = 0; i < limit; i++)
        {
            var row = rows[i]; if (row is null) { pieces.Add(null); continue; }
            var field = $"demand[{i}]";
            var rowOk = TryParseLength(row.Length, unit, false, $"{field}.length", errors, out var length);
            if (!row.Quantity.HasValue) { errors.Add(new($"{field}.quantity", ApiContractConstants.FieldErrorCodes.Required, "Quantity is required.")); rowOk = false; }
            parseOk &= rowOk; if (rowOk) { pieces.Add(new RequiredPiece(row.LineId, length, row.Quantity!.Value)); }
        }
        if (rows.Count > limits.MaximumDemandRows) { errors.Add(new("demand", ApiContractConstants.FieldErrorCodes.LimitExceeded, $"Demand must not exceed {limits.MaximumDemandRows} rows.")); parseOk = false; }
        return pieces;
    }

    internal static bool TryParseLength(string? text, LengthUnit? unit, bool allowZero, string field, List<ApiFieldError> errors, out Length value)
    {
        value = default; if (text is null) { errors.Add(new(field, ApiContractConstants.FieldErrorCodes.Required, "Length value is required.")); return false; }
        if (unit is null) { return false; }
        try { value = LengthOperations.Parse(text, unit, allowZero); return true; }
        catch (FormatException ex) { errors.Add(new(field, ex.Message.Contains("fractional", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("grid", StringComparison.OrdinalIgnoreCase) ? ApiContractConstants.FieldErrorCodes.InvalidLengthPrecision : ApiContractConstants.FieldErrorCodes.InvalidFormat, ex.Message)); return false; }
        catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
        {
            errors.Add(new(field, ApiContractConstants.FieldErrorCodes.OutOfRange,
                allowZero ? "Length must be between 0 and 10 km inclusive." : "Length must be greater than 0 and at most 10 km."));
            return false;
        }
    }

    internal static bool TryParseEnum<TEnum>(string? text, bool required, string field, List<ApiFieldError> errors, out TEnum value) where TEnum : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) { errors.Add(new(field, required ? ApiContractConstants.FieldErrorCodes.Required : ApiContractConstants.FieldErrorCodes.UnsupportedEnumValue, "Value is required.")); return false; }
        if ((text[0] is >= '0' and <= '9' or '-' or '+') || !Enum.TryParse(text, ignoreCase: false, out value) || !Enum.IsDefined(value) || !string.Equals(value.ToString(), text, StringComparison.Ordinal))
            { errors.Add(new(field, ApiContractConstants.FieldErrorCodes.UnsupportedEnumValue, $"Unsupported value '{text}'.")); return false; }
        return true;
    }

    private static void ValidateNamesAndMissingDemand(string? material, string? profile, IReadOnlyList<DemandRowRequest?>? rows, int maxRows, List<ApiFieldError> errors)
    {
        var names = new NameValidator();
        foreach (var err in names.Validate(material, "material").Errors) { errors.Add(NormalizeDomainError(err)); }
        foreach (var err in names.Validate(profile, "profile").Errors) { errors.Add(NormalizeDomainError(err)); }
        if (rows is null) { errors.Add(new("demand", ApiContractConstants.FieldErrorCodes.Required, "Demand is required.")); return; }
        if (rows.Count == 0) { errors.Add(new("demand", ApiContractConstants.FieldErrorCodes.Required, "At least one demand row is required.")); return; }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var limit = Math.Min(rows.Count, maxRows);
        for (var i = 0; i < limit; i++)
        {
            if (rows[i]?.LineId is { } id && !string.IsNullOrWhiteSpace(id) && !seen.Add(id))
            { errors.Add(new($"demand[{i}].lineId", ApiContractConstants.FieldErrorCodes.DuplicateLineId, "Line identifiers must be unique using ordinal comparison.")); }
        }
    }

    internal static ApiFieldError NormalizeDomainError(ValidationError error)
    {
        var field = error.Field switch
        {
            "settings.unit" => "unit", "settings.boundaryPolicy" => "settings.actualCutBoundaryPolicy",
            "settings.minimumReusableLength" => "settings.minReusableRemnant",
            "requestedLimits.candidateEvaluations" => "settings.requestedLimits.candidateEvaluations",
            "requestedLimits.executionTime" => "settings.requestedLimits.executionTime", _ => error.Field
        };
        var code = error.Reason switch
        {
            var r when r.Contains("required", StringComparison.OrdinalIgnoreCase) => ApiContractConstants.FieldErrorCodes.Required,
            var r when r.Contains("unique", StringComparison.OrdinalIgnoreCase) => ApiContractConstants.FieldErrorCodes.DuplicateLineId,
            var r when r.Contains("incompatible", StringComparison.OrdinalIgnoreCase) => ApiContractConstants.FieldErrorCodes.IncompatiblePolicy,
            var r when (r.Contains("must not exceed", StringComparison.OrdinalIgnoreCase) && !field.EndsWith("material", StringComparison.Ordinal) && !field.EndsWith("profile", StringComparison.Ordinal) && !field.EndsWith("lineId", StringComparison.Ordinal))
                || r.Contains("between 1 and", StringComparison.OrdinalIgnoreCase) || r.Contains("at most", StringComparison.OrdinalIgnoreCase) => ApiContractConstants.FieldErrorCodes.LimitExceeded,
            var r when r.Contains("positive", StringComparison.OrdinalIgnoreCase) || r.Contains("range", StringComparison.OrdinalIgnoreCase) || r.Contains("scalar", StringComparison.OrdinalIgnoreCase) => ApiContractConstants.FieldErrorCodes.OutOfRange,
            _ => ApiContractConstants.FieldErrorCodes.InvalidFormat
        };
        return new ApiFieldError(field, code, error.Reason);
    }
}
