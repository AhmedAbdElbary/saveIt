# Developer setup and verification

## Toolchain

Install the exact .NET SDK version in `global.json` (10.0.403). The SDK is
deliberately pinned without roll-forward. Package versions are centralized in
`Directory.Packages.props`, and NuGet lockfiles are committed for locked restore.

## Build and test

Run these commands from the repository root:

```powershell
dotnet restore CuttingOptimizer.sln --locked-mode
dotnet build CuttingOptimizer.sln --configuration Release --no-restore
dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore
```

The unit tests verify the exact approved project-reference matrix. The
integration tests start the real Blazor Web host with ASP.NET Core's test host;
they do not provide fake application services or stand in for PostgreSQL.
PostgreSQL-backed integration fixtures belong to their owning follow-up ticket.

## Project and registration ownership

- `CuttingOptimizer.Domain` owns domain types and invariants and has no project
  references.
- `CuttingOptimizer.Application` owns use cases and ports; it depends on Domain.
- `CuttingOptimizer.Persistence` owns EF Core mappings, PostgreSQL migrations,
  and the `AddPersistence` registration extension when persistence is added.
- `CuttingOptimizer.Infrastructure` owns external adapters and its
  `AddInfrastructure` registration extension when adapters are added.
- `CuttingOptimizer.Web` is the composition root. It owns host, endpoint, and
  worker wiring and calls adapter registration extensions; it does not own
  persistence or infrastructure implementations.
- `CuttingOptimizer.Shared` is reserved for external contracts and has no
  project references.

The approved direct-reference graph is also enforced by
`CuttingOptimizer.UnitTests`. Do not add a reference to make a local change
convenient; update the approved contract first.

## Exact metric length contract (P1-02)

`CuttingOptimizer.Domain.Length` is an immutable value with checked `Int64`
`InternalUnits` at 100 units/mm. `LengthUnit` supports only `Millimeter`
(100 units), `Centimeter` (1,000), and `Meter` (100,000).
This is an individual length, bounded inclusively by 1,000,000 mm
(`MaxInternalUnits = 100_000_000`), not an aggregate accounting accumulator.
There are no stock, blade, or other engineering defaults.

Public entry points:

- `FromInternalUnits(long internalUnits, bool allowZero)` validates canonical values.
- `Parse(string text, LengthUnit unit, bool allowZero)` reads exact decimal text.
  The caller must explicitly supply the zero policy and unit; positive pieces
  and stock use `allowZero: false`, while zero-capable settings can use `true`.
- `Format(LengthUnit unit)` converts to exact text in the selected unit without
  changing the value. Display units remain separate from value equality.

The approved [TA-005](ticket-assumptions-register.md#ta-005-contract-and-approval-evidence)
grammar is `[0-9]+(\.[0-9]+)?`, with at most 2/3/5 fractional digits for mm/cm/m,
respectively, **including trailing zeros**. Leading zeros are accepted. Signs,
whitespace, grouping separators, non-ASCII digits, exponents, and unit suffixes
are rejected. There is no floating-point or decimal numeric parsing step that
could round very long input. Integer digit accumulation, scaling, and addition
are explicitly checked.

Formatting uses integer quotient/remainder and invariant ASCII decimal text:
no suffix, unnecessary leading/trailing zeros, or rounding. Zero formats as `0`.
`Parse(value.Format(unit), unit, allowZero: true)` preserves physical length
and equality for every supported unit. As with other structs, `default(Length)`
is zero; callers must still validate positive-only fields at their boundary.
Use `Format(unit)` for length presentation rather than the generated record
diagnostic `ToString()`.

Failure categories (not an API error-envelope contract):

| Failure | Exception |
| --- | --- |
| Null text | `ArgumentNullException` |
| Invalid lexical form or excess fractional digits (including `0.001` mm) | `FormatException` |
| Checked `Int64` digit accumulation, scaling, or addition overflow | `OverflowException` |
| Negative/out-of-range canonical value, disallowed zero, unsupported unit | `ArgumentOutOfRangeException` |

Malformed input that violates more than one condition has no promised error
precedence. No invalid input is rounded or replaced by a default.

Verification mapping in `tests/CuttingOptimizer.UnitTests/LengthTests.cs`:

| Acceptance | Evidence |
| --- | --- |
| Exact mm/cm/m scaling and maximum individual value | `Parse_preserves_exact_internal_units`, canonical boundary tests |
| Syntax, signs, caller zero policy, precision, range, arithmetic overflow | Invalid syntax, fractional digit, zero-policy, range and overflow tests |
| Long decimals cannot silently round | `Very_long_decimal_tails_cannot_round_to_a_valid_value` |
| Equivalent units and exact formatting round trips | Format/equality examples, culture tests, `Deterministic_grid_samples_round_trip_in_all_units` |
| No infrastructure dependencies | Existing `ProjectReferenceBoundaryTests` |

Focused invocation, after locked restore:

```text
dotnet test tests/CuttingOptimizer.UnitTests/CuttingOptimizer.UnitTests.csproj --configuration Release --no-restore --filter FullyQualifiedName~LengthTests
```

The full solution commands above also cover reference boundaries and the real
Web host smoke test. These tests do not establish optimizer, JSON, persistence,
UI, or aggregate-length behavior.

### P1-02 verification record (2026-11-03, Linux, SDK 10.0.403)

Commands executed from the repository root:

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all eight projects |
| `dotnet test tests/CuttingOptimizer.UnitTests/CuttingOptimizer.UnitTests.csproj --configuration Release --no-restore --filter FullyQualifiedName~LengthTests` | 79 passed, 0 failed, 0 skipped |
| `dotnet restore CuttingOptimizer.sln --locked-mode --force` | Succeeded; refreshed missing packages after the security scan |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore` | Succeeded, 0 warnings, 0 errors |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore` | 82 unit tests and 1 integration test passed; 0 failed or skipped |

The first post-scan build failed with `NETSDK1064` for missing cached
`xunit.analyzers` and `Microsoft.Extensions.Configuration.Binder` packages.
Forced locked restore resolved this without changing packages or lockfiles.
Read-only review reported no significant issues, secret scanning found no
secrets, and CodeQL completed actions, JavaScript and C# with 0 alerts.

Hosted CI run [41622679051](https://github.com/AhmedAbdElbary/saveIt/actions/runs/41622679051)
reported `action_required`, with 0 jobs started; this is not a hosted test pass.
Local results above do not substitute for the repository's review/CI gate.
