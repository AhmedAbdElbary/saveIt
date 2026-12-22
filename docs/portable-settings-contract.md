# Portable settings JSON contract (v1)

Status: **Approved** on `2026-12-22` (`07:38–07:39 UTC`) for
[P1-19 / #21](https://github.com/AhmedAbdElbary/saveIt/issues/21).
See the approval evidence in
[TA-020](ticket-assumptions-register.md#ta-020-contract-and-approval-evidence)
and decision records `QD-048` through `QD-050` in the
[ticket assumptions register](ticket-assumptions-register.md#question-and-user-decision-log).

This document defines the versioned portable settings **file format** only.
It does **not** claim that a serializer, Application port, UI file action, or
HTTP endpoint exists. Implementation belongs to
[P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22) and UI file
handoff belongs to
[P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36) (`TA-021`).

Approval of `/api/v1` DTOs ([P1-08 / #11](https://github.com/AhmedAbdElbary/saveIt/issues/11),
`TA-010`) did **not** approve this file format; this contract was approved
separately to close the `TA-020` gate.

## 1. Purpose and scope

Reusable cutting settings live in portable JSON files only (no database
settings profiles and no browser persistence). Each file carries a single
reusable configuration snapshot that can be exported from and imported into the
settings draft without embedding job data or trusted server configuration.

Per the approved architecture boundaries:

- File serialization and JSON APIs belong behind an Application boundary in
  `CuttingOptimizer.Infrastructure`, never in `CuttingOptimizer.Domain` or
  `CuttingOptimizer.Application`.
- Imported files never alter trusted ownership, database provider selection, or
  server resource ceilings.
- Importing a settings file does not alter previously accepted jobs or saved
  PDF reports; each job stores its own immutable effective-settings snapshot.
- Maximum file size is **1 MiB (`1,048,576` bytes)**.

## 2. Length representation comparison (`TA-005` decision)

Before approval, three lossless representations were compared against the
approved [TA-005](ticket-assumptions-register.md#ta-005-contract-and-approval-evidence)
exact metric contract (`1,600` internal values per mm, `10 km` max individual
value, `mm`/`cm`/`m` only):

| Criterion | Option A: Stored `Int64` internal units + `"unit"` | **Option B (Approved): Declared-unit exact decimal strings + `"unit"`** | Option C: Dual object (`internalUnits` + `displayValue`) |
| --- | --- | --- | --- |
| Human readability / editing | Low (requires multiplying by `1,600` / `16,000` / `1,600,000`) | High (matches shop-floor units directly) | Medium (verbose, redundant) |
| Lossless precision | Exact integer | Exact (reuses `TA-005` `LengthOperations.Parse`/`Format`) | Exact, but introduces mismatch risk |
| Resilience to internal grid changes | Fragile (requires scale guard; grid already changed once from 100 to 1,600 in `#8`) | Resilient (physical value is independent of internal integer scaling) | Partially fragile (still carries `internalUnits`) |
| JSON numeric-parser safety | Safe below `2^53`, but raw numbers lack overflow clarity | Strings eliminate float/rounding ambiguity completely | Mixed |
| Alignment with `/api/v1` | Differs from request DTOs | Matches `JobRequests.cs` decimal-string grammar | Matches `JobResponses.cs` |
| Import validation | `FromInternalUnits` + scale check + non-float integer check | Direct reuse of `LengthOperations.Parse` | Must parse both and reject mismatch |

**Approved choice:** **Option B** — declared-unit exact decimal strings paired
with the required top-level `"unit"` field (`"mm"`, `"cm"`, or `"m"`).

## 3. Envelope and field specification

Portable settings v1 uses a **flat top-level JSON object** with case-sensitive
`camelCase` property names matching `/api/v1` `JobSettingsRequest` where fields
overlap.

Note on Domain vs. file/API naming:

- Domain `CuttingSettings.BoundaryPolicy` maps to `"actualCutBoundaryPolicy"`.
- Domain `CuttingSettings.MinimumReusableLength` maps to `"minReusableRemnant"`.

### 3.1 Top-level fields

| Field | JSON type | Required | Default when omitted | Allowed values & validation rules |
| --- | --- | --- | --- | --- |
| `schemaVersion` | integer | Yes | None | Must be JSON integer `1` exactly. Reject missing, string (`"1"`), float (`1.0`), boolean, `<= 0`, and `>= 2`. |
| `format` | string | Yes | None | Must equal `"cutting-optimizer-settings"` (exact ordinal match). Distinguishes portable settings files from `/api/v1` job requests and unrelated JSON. |
| `unit` | string | Yes | None | Exact lowercase unit symbol: `"mm"`, `"cm"`, or `"m"`. Reject other units, uppercase symbols, or whitespace. |
| `stockLength` | string | Yes | None | Exact `TA-005` decimal string in `unit`, strictly positive (`> 0` and `<= 10 km`). |
| `bladeWidth` | string | Yes | None | Exact `TA-005` decimal string in `unit`, non-negative (`>= 0` and `<= 10 km`). Zero is valid. |
| `kerfAccountingMode` | string | Yes | None | Exact PascalCase enum name: `"ActualCut"` or `"ConservativePerPiece"`. Reject numeric values and wrong casing. |
| `actualCutBoundaryPolicy` | string | No | `"RequireFullKerf"` | Exact PascalCase enum name: `"RequireFullKerf"` or `"AllowPartialKerfAtStockEnd"`. Explicit `null` rejected. Combining `"AllowPartialKerfAtStockEnd"` with `"ConservativePerPiece"` is rejected. |
| `startTrim` | string | No | `"0"` | Exact `TA-005` decimal string in `unit`, non-negative (`>= 0` and `<= 10 km`). Explicit `null` rejected. Includes its trimming kerf. |
| `endTrim` | string | No | `"0"` | Exact `TA-005` decimal string in `unit`, non-negative (`>= 0` and `<= 10 km`). Explicit `null` rejected. Includes its trimming kerf. |
| `minReusableRemnant` | string | Yes | None | Exact `TA-005` decimal string in `unit`, non-negative (`>= 0` and `<= 10 km`). Zero is valid. |
| `objective` | string | No | `"BarsThenWaste"` | Exact PascalCase enum name: `"BarsThenWaste"` or `"WasteThenBars"`. Explicit `null` rejected. |
| `requestedLimits` | object | No | Omitted (server ceilings apply) | Optional stricter execution-budget overrides. Explicit `null` rejected. When present, **both** child fields below are required. |

Cross-field rules:

- Checked combined trims must satisfy `startTrim + endTrim <= stockLength` in
  internal units. Equal trims (`U = 0`) remain structurally valid for settings
  files; job admission separately enforces positive usable stock for positive
  demand.
- `kerfAccountingMode == "ConservativePerPiece"` combined with
  `actualCutBoundaryPolicy == "AllowPartialKerfAtStockEnd"` MUST be rejected.
  Never silently ignore the policy or switch accounting modes. Omitting
  `actualCutBoundaryPolicy` under `ConservativePerPiece` defaults to
  `"RequireFullKerf"`, which is valid.

### 3.2 `requestedLimits` object (when present)

| Field | JSON type | Required (when object present) | Allowed values & validation rules |
| --- | --- | --- | --- |
| `candidateEvaluations` | integer | Yes | Positive JSON integer (`Int64`, `>= 1`). Reject zero, negative, float, string, overflow, or `null`. Must not exceed the receiving server's configured `OptimizationLimits.MaximumCandidateEvaluations` ceiling (no clamping). |
| `executionTime` | string | Yes | Positive invariant .NET `TimeSpan` constant (`"c"`) format string (`[d.]hh:mm:ss[.fffffff]`, optional day component and up to 7 fractional digits; e.g. `"00:00:05"`, `"00:00:02.5000000"`, `"1.00:00:00"`). Must parse strictly with `TimeSpan.TryParseExact(..., "c", CultureInfo.InvariantCulture, ...)` and be `> TimeSpan.Zero`, with no sign or whitespace. Reject zero, negative, whitespace, or prose strings (e.g. `"5 seconds"`). Must not exceed the receiving server's configured `OptimizationLimits.MaximumExecutionTime` ceiling (no clamping). |

When `requestedLimits` is omitted, the file does not pin execution budgets;
the receiving server's configured `OptimizationLimits` ceilings apply at job
execution time.

### 3.3 Exact length grammar (`TA-005` summary)

Every length field uses `CuttingOptimizer.Domain.LengthOperations.Parse`:

- Grammar: `[0-9]+(\.[0-9]+)?` (ASCII digits and at most one decimal point).
- No signs (`+`/`-`), whitespace, grouping separators, exponents (`1e3`),
  non-ASCII digits, or embedded unit suffixes (`"100mm"`).
- Maximum fractional digits (**including trailing zeros**):
  - `mm`: `6` (grid step `0.000625 mm` = `1` internal unit)
  - `cm`: `7` (grid step `0.0000625 cm` = `1` internal unit)
  - `m`: `9` (grid step `0.000000625 m` = `1` internal unit)
- Values must land exactly on the `1,600` internal values/mm grid; off-grid
  values (e.g. `"0.001"` in `mm`, which is `1.6` internal values) are rejected
  without rounding.
- Individual length maximum: `10 km` (`16,000,000,000` internal values),
  equivalent to `"10000000"` (`mm`), `"1000000"` (`cm`), or `"10000"` (`m`).
- Formatting via `LengthOperations.Format` outputs invariant ASCII decimal text
  with no unit suffix, no unnecessary leading or trailing zeros, and `"0"` for
  zero.

## 4. Explicit exclusions

The following MUST NEVER appear in portable settings files. On import, any of
them MUST be rejected as an unknown property:

- Job demand data (`demand`, `lineId`, `length`, `quantity`).
- Material or profile grouping (`material`, `profile`).
- Optimization results or allocations (`jobId`, `status`, `bars`, `placements`,
  `totals`, `terminationReason`, `solverTerminationReason`, `algorithmName`,
  `algorithmVersion`, `optimalityProven`).
- Preview sample data or UI draft state.
- Ownership / tenancy / auth data (`ownerId`, user IDs, credentials, tokens).
- Database or deployment configuration (connection strings, provider names).
- Trusted server resource ceilings (`maximumDemandRows`,
  `maximumExpandedPieces`, `maximumCandidateEvaluations`,
  `maximumExecutionTime`, `maxFileSizeBytes`, `OptimizationLimits`).

## 5. Strict JSON parsing and resource limits

Align strict parsing with `CuttingOptimizer.Web.Contracts.V1.ApiJsonSerialization`:

| Rule | Required behavior |
| --- | --- |
| Encoding | Strict UTF-8 **without BOM** (`0xEF 0xBB 0xBF` rejected). Invalid UTF-8 byte sequences rejected. |
| File size | Maximum **1 MiB (`1,048,576` bytes)** inclusive. Reject larger payloads before full deserialization without buffering unbounded input. |
| Root value | Non-empty JSON object (`{ ... }`). Reject empty files, arrays, strings, numbers, booleans, and `null`. |
| Nesting depth | `MaxDepth = 32` (matches `ApiJsonSerialization`). |
| Property names | Case-sensitive exact `camelCase` match. |
| Unknown properties | **Disallowed** at root and inside `requestedLimits`. |
| Duplicate properties | **Disallowed** at every object depth (ordinal comparison). |
| Comments | **Disallowed** (`//` and `/* ... */`). Explanatory comments belong in docs/code, never in exported JSON. |
| Trailing commas | **Disallowed**. |
| Explicit `null` | **Disallowed** for all required fields, all optional scalar/enum settings (`actualCutBoundaryPolicy`, `startTrim`, `endTrim`, `objective`), and `requestedLimits` (and its children). |
| Enum & unit tokens | Case-sensitive string tokens only; reject numeric enum values and wrong casing. |
| Numeric tokens | `schemaVersion` and `requestedLimits.candidateEvaluations` must be exact JSON integers (not strings, floats, booleans, or exponents such as `1e0` if disallowed by strict integer parsing). |

## 6. Versioning, future-version behavior, and migration policy

- **Supported version:** `schemaVersion: 1` (JSON integer) only.
- **Missing, malformed, or unsupported version:** Explicitly reject.
  - Missing `schemaVersion` → `required`.
  - Non-integer (`"1"`, `1.0`, `true`, `null`) → `invalid_format`.
  - Integer `<= 0` or `>= 2` (future versions) → `unsupported_schema_version`.
- **Future-version behavior:** Never ignore unknown fields, never downgrade a
  future version into v1, and never fall back to silent defaults.
- **Migration policy:** **No automatic migration in Phase 1.** If a breaking
  schema version is introduced later, it requires a separate user-approved
  specification and an explicit, versioned, tested migration step — never
  silent in-place conversion or silent field dropping.

## 7. Export canonicalization policy

When exporting a valid settings draft (implemented in `#22` / `#36`):

- Encode as **UTF-8 without BOM**.
- Format as **2-space indented** JSON with **LF (`\n`)** line endings, no
  comments, and no trailing commas.
- Write properties in the canonical specification order shown in Section 3.1.
- Write **all physical and policy fields explicitly**, including effective
  values for defaulted fields (`actualCutBoundaryPolicy`, `startTrim`,
  `endTrim`, `objective`).
- Format every length using `LengthOperations.Format` in the selected `unit`
  (no unit suffix, no unnecessary leading/trailing zeros, `"0"` for zero).
- **Omit `requestedLimits`** unless the user explicitly configured stricter
  limits; never bake current server default ceilings into an exported file, so
  exports remain portable across servers with different ceilings.
- When `requestedLimits` is explicitly configured, emit both
  `candidateEvaluations` and `executionTime` (formatted with invariant `"c"`
  format).

## 8. Validation failure taxonomy

Exact Application/UI error envelope types remain owned by
[P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22). To keep
vocabulary consistent with `/api/v1` (`ApiContractConstants.FieldErrorCodes`),
validation errors should map to these failure reasons:

| Failure category | Reason code (aligned with `FieldErrorCodes`) |
| --- | --- |
| Payload > `1,048,576` bytes | `payload_too_large` |
| Empty, BOM, invalid UTF-8, non-object root, depth > 32, comments, trailing commas, invalid JSON syntax | `invalid_json` / `invalid_format` |
| Unknown property (including excluded job/server fields) | `unknown_property` |
| Duplicate property name | `duplicate_property` |
| Missing required field (including missing sibling inside `requestedLimits`) | `required` |
| Wrong JSON type, explicit `null`, invalid `format` discriminator, invalid `TimeSpan` `"c"` string, invalid length syntax | `invalid_format` |
| Off-grid length or excess fractional digits | `invalid_length_precision` |
| `stockLength == 0`, length `> 10 km`, length overflow, combined trims `> stockLength`, non-positive `requestedLimits` | `out_of_range` |
| Unsupported unit symbol or enum string | `unsupported_enum_value` |
| `schemaVersion != 1` (integer `< 1` or `>= 2`) | `unsupported_schema_version` |
| `ConservativePerPiece` + `AllowPartialKerfAtStockEnd` | `incompatible_policy` |
| `requestedLimits` exceeds receiving server's `ServerLimits` | `limit_exceeded` |

Never replace an invalid field with a silent default, and never overwrite the
user's active draft until the entire imported file passes validation.

## 9. Golden valid JSON examples

Every valid example below contains strict UTF-8 JSON with no comments or
trailing commas. Lengths use illustrative example values, **not** production
defaults.

### V1. Minimal valid file (omits all optional fields — mm)

Uses approved defaults: `actualCutBoundaryPolicy = "RequireFullKerf"`,
`startTrim = "0"`, `endTrim = "0"`, `objective = "BarsThenWaste"`, and server
ceilings for execution limits.

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3.2",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### V2. Canonical full export (all fields explicit, no `requestedLimits` — mm)

Expected canonical export for V1 (2-space indent, LF, explicit defaults):

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3.2",
  "kerfAccountingMode": "ActualCut",
  "actualCutBoundaryPolicy": "RequireFullKerf",
  "startTrim": "0",
  "endTrim": "0",
  "minReusableRemnant": "150",
  "objective": "BarsThenWaste"
}
```

### V3. Full file with partial kerf, trims, waste-first objective, and stricter `requestedLimits`

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3.2",
  "kerfAccountingMode": "ActualCut",
  "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
  "startTrim": "5",
  "endTrim": "7.5",
  "minReusableRemnant": "150",
  "objective": "WasteThenBars",
  "requestedLimits": {
    "candidateEvaluations": 250000,
    "executionTime": "00:00:05"
  }
}
```

### V4. Equivalent physical values in centimeters (`cm`)

Identical internal values to V3's lengths (`9,600,000`, `5,120`, `8,000`,
`12,000`, `240,000`), formatted in `cm`:

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "cm",
  "stockLength": "600",
  "bladeWidth": "0.32",
  "kerfAccountingMode": "ActualCut",
  "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
  "startTrim": "0.5",
  "endTrim": "0.75",
  "minReusableRemnant": "15",
  "objective": "WasteThenBars"
}
```

### V5. Equivalent physical values in meters (`m`)

Identical internal values to V4, formatted in `m`:

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "m",
  "stockLength": "6",
  "bladeWidth": "0.0032",
  "kerfAccountingMode": "ActualCut",
  "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
  "startTrim": "0.005",
  "endTrim": "0.0075",
  "minReusableRemnant": "0.15",
  "objective": "WasteThenBars"
}
```

### V6. Conservative accounting with omitted policy (defaults to `RequireFullKerf`) and zero kerf/threshold

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "100",
  "bladeWidth": "0",
  "kerfAccountingMode": "ConservativePerPiece",
  "minReusableRemnant": "0"
}
```

### V7. Exact `TA-005` boundaries: `10 km` maximum stock and `1` internal unit (`0.000625 mm`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "10000000",
  "bladeWidth": "0.000625",
  "kerfAccountingMode": "ActualCut",
  "actualCutBoundaryPolicy": "RequireFullKerf",
  "startTrim": "0",
  "endTrim": "0",
  "minReusableRemnant": "0.000625",
  "objective": "BarsThenWaste"
}
```

## 10. Golden invalid JSON examples

### I1. Malformed syntax: JSON comment (`invalid_json`)

```text
{
  // comments are not allowed in strict portable JSON
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I2. Malformed syntax: trailing comma (`invalid_json`)

```text
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150",
}
```

### I3. Non-object root (`invalid_json`)

```text
[]
```

### I4. Duplicate property (`duplicate_property` at `stockLength`)

```text
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "stockLength": "5000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I5. Future version (`unsupported_schema_version` at `schemaVersion`)

```json
{
  "schemaVersion": 2,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I6. Non-integer version string (`invalid_format` at `schemaVersion`)

```json
{
  "schemaVersion": "1",
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I7. Wrong format discriminator (`invalid_format` at `format`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-job",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I8. Excluded job data (`unknown_property` at `demand` / `material`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "material": "Aluminum",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150",
  "demand": [
    {
      "lineId": "L1",
      "length": "1000",
      "quantity": 2
    }
  ]
}
```

### I9. Excluded server ceiling / owner (`unknown_property` at `ownerId` / `maximumDemandRows`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150",
  "ownerId": "client-override",
  "maximumDemandRows": 50000
}
```

### I10. Wrong property casing (`unknown_property` at `StockLength`, `required` at `stockLength`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "StockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I11. Explicit `null` on optional field (`invalid_format` at `startTrim`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "startTrim": null,
  "minReusableRemnant": "150"
}
```

### I12. Missing required field (`required` at `minReusableRemnant`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut"
}
```

### I13. Incompatible kerf mode and boundary policy (`incompatible_policy` at `actualCutBoundaryPolicy`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ConservativePerPiece",
  "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
  "minReusableRemnant": "150"
}
```

### I14. Numeric length instead of exact decimal string (`invalid_format` at `bladeWidth`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": 3,
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I15. Off-grid precision (`invalid_length_precision` at `bladeWidth`)

`0.001 mm` equals `1.6` internal values and cannot be represented exactly on the
`1,600` units/mm grid:

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "0.001",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I16. Excess fractional digits (`invalid_length_precision` at `bladeWidth`)

7 fractional digits in `mm` exceeds the 6-digit `mm` limit (even for a trailing
zero):

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3.0000000",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I17. Exceeds `10 km` individual maximum (`out_of_range` at `stockLength`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "10000001",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150"
}
```

### I18. Combined trims exceed stock length (`out_of_range`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "100",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "startTrim": "60",
  "endTrim": "41",
  "minReusableRemnant": "10"
}
```

### I19. Partial `requestedLimits` object (`required` at `requestedLimits.executionTime`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150",
  "requestedLimits": {
    "candidateEvaluations": 250000
  }
}
```

### I20. Malformed `executionTime` (`invalid_format` at `requestedLimits.executionTime`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "mm",
  "stockLength": "6000",
  "bladeWidth": "3",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "150",
  "requestedLimits": {
    "candidateEvaluations": 250000,
    "executionTime": "5 seconds"
  }
}
```

### I21. Unsupported unit (`unsupported_enum_value` at `unit`)

```json
{
  "schemaVersion": 1,
  "format": "cutting-optimizer-settings",
  "unit": "in",
  "stockLength": "240",
  "bladeWidth": "0.125",
  "kerfAccountingMode": "ActualCut",
  "minReusableRemnant": "6"
}
```

Additional runtime-only rejection cases (to be covered by `#22` tests, not
representable as small static JSON snippets alone):

- File size `1,048,577` bytes (`payload_too_large`).
- Leading UTF-8 BOM (`0xEF 0xBB 0xBF`) or invalid UTF-8 bytes (`invalid_json`).
- Object nesting depth `> 32` (`invalid_json`).
- Empty file / whitespace-only file (`invalid_json`).
- `requestedLimits.candidateEvaluations` or `executionTime` exceeding the
  receiving server's configured `OptimizationLimits` (`limit_exceeded`, no
  clamping).
- `schemaVersion: 1.0` (non-integer float) → `invalid_format`; `schemaVersion: 0`
  or `-1` → `unsupported_schema_version`.
- `requestedLimits: null` → `invalid_format`.
- `stockLength: "0"` → `out_of_range`.

## 11. Related specifications and follow-through

- [1D cutting logic](1d-cutting-logic.md) — physical formulas and rules.
- [Architecture decisions and roadmap](architecture-decisions-and-roadmap.md) —
  boundary rules (`Section 4`).
- [Limits and business impact](limits-and-business-impact.md) — trusted server
  `OptimizationLimits` vs user `requestedLimits`.
- [Ticket assumptions register](ticket-assumptions-register.md) — `TA-005`,
  `TA-010`, `TA-020`, `TA-021`, `QD-048` through `QD-050`.
- Downstream tickets:
  - [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22):
    Application serialization boundary, Infrastructure strict JSON adapter,
    unit/integration tests covering all golden valid and invalid cases above.
  - [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36):
    UI import/export actions and `TA-021` file transport decision.
