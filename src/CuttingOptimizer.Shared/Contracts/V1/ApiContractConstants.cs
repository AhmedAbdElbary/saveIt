namespace CuttingOptimizer.Shared.Contracts.V1;

/// <summary>Frozen v1 API constants, limits, and machine-readable error codes.</summary>
public static class ApiContractConstants
{
    public const int SchemaVersion = 1;
    public const string ApiBasePath = "/api/v1";
    public const string IdempotencyKeyHeaderName = "Idempotency-Key";
    public const int MaxIdempotencyKeyLength = 128;
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxRequestBodyBytes = 1_048_576;
    public const long InternalUnitsPerMillimeter = 1_600;
    public const string ErrorTypePrefix = "urn:cutting-optimizer:error:";

    /// <summary>Stable machine error codes used in Problem Details envelopes.</summary>
    public static class ErrorCodes
    {
        public const string ValidationFailed = "validation_failed", InvalidJson = "invalid_json",
            MissingIdempotencyKey = "missing_idempotency_key", InvalidIdempotencyKey = "invalid_idempotency_key",
            InvalidJobId = "invalid_job_id", InvalidPageSize = "invalid_page_size", InvalidCursor = "invalid_cursor",
            JobNotFound = "job_not_found", ResultNotAvailable = "result_not_available",
            IdempotencyKeyConflict = "idempotency_key_conflict", JobNotTerminal = "job_not_terminal",
            JobStateConflict = "job_state_conflict", PayloadTooLarge = "payload_too_large",
            PersistenceUnavailable = "persistence_unavailable",
            ReportRenderingFailed = "report_rendering_failed",
            ReportRenderTimeout = "report_render_timeout",
            ReportRendererBusy = "report_renderer_busy";
    }

    /// <summary>Stable field-level error codes attached to validation Problem Details.</summary>
    public static class FieldErrorCodes
    {
        public const string Required = "required", InvalidFormat = "invalid_format",
            InvalidLengthPrecision = "invalid_length_precision", OutOfRange = "out_of_range",
            UnsupportedEnumValue = "unsupported_enum_value", UnsupportedSchemaVersion = "unsupported_schema_version",
            IncompatiblePolicy = "incompatible_policy", DuplicateLineId = "duplicate_line_id",
            LimitExceeded = "limit_exceeded", InfeasibleFreshBar = "infeasible_fresh_bar",
            UnknownProperty = "unknown_property", DuplicateProperty = "duplicate_property";
    }
}
