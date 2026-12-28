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

The architecture tests verify the exact approved project-reference matrix and
compiled layer boundaries. The integration tests start the real Blazor Web host
with ASP.NET Core's test host and real PostgreSQL 18 containers via
Testcontainers; they do not provide fake application services or stand in for
PostgreSQL. PostgreSQL integration tests require a running, reachable Docker
daemon and fail explicitly with `InvalidOperationException` if Docker is
unavailable.

## Architecture tests

After the locked **solution** restore above, run the dedicated architecture
suite from the repository root. `CuttingOptimizer.ArchitectureTests` directly
references all eight production projects, so running it standalone builds and
verifies the full production graph in the active configuration and target
framework.

```powershell
dotnet test tests\CuttingOptimizer.ArchitectureTests\CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-restore --verbosity normal
```

[`ProjectReferenceBoundaryTests`](../tests/CuttingOptimizer.ArchitectureTests/ProjectReferenceBoundaryTests.cs)
and [`CompiledLayerDependencyTests`](../tests/CuttingOptimizer.ArchitectureTests/CompiledLayerDependencyTests.cs)
enforce the following rules. The normal solution test run includes both suites.

| Rule | Test |
| --- | --- |
| Eight production and three test projects on disk and in the solution | `ProjectReferenceBoundaryTests.Solution_contains_exactly_the_approved_projects` |
| Exact direct project references across all eleven projects (TA-003) | `ProjectReferenceBoundaryTests.Direct_project_references_match_the_approved_matrix` |
| Browser package graph excludes hosted and database dependencies | `ProjectReferenceBoundaryTests.Ui_and_wasm_do_not_declare_or_restore_server_or_database_dependencies` |
| Only the portable JSON adapter may be explicitly compiled from sibling sources | `ProjectReferenceBoundaryTests.Browser_projects_share_only_the_approved_portable_adapter_source` |
| Browser assemblies exclude database and server hosting references | `CompiledLayerDependencyTests.Ui_and_wasm_do_not_depend_on_ef_core_or_aspnetcore_server_hosting` |
| Domain and Shared use the base SDK without extra dependencies in project declarations, lockfiles or restored assets | `ProjectReferenceBoundaryTests.Domain_and_shared_have_no_external_or_framework_dependencies` |
| All eight production assemblies are present and readable in the active output | `CompiledLayerDependencyTests.All_production_assemblies_are_present_and_readable` |
| Emitted internal `CuttingOptimizer.*` assembly references stay within approved layer edges (allows unused declared edges and Web's transitive Domain types; rejects sibling coupling, core -> Shared, and production -> tests) | `CompiledLayerDependencyTests.Production_assemblies_only_emit_permitted_internal_layer_dependencies` |
| Domain and Application reject emitted JSON serialization (`System.Text.Json`, `Newtonsoft.Json`, `System.Runtime.Serialization.Json`, `Utf8Json`), EF Core / `Npgsql`, and `Microsoft.AspNetCore` assembly references | `CompiledLayerDependencyTests.Domain_and_application_do_not_depend_on_json_ef_core_or_aspnetcore` |
| Evaluator rejects forbidden internal edges and core dependencies with source, target, and rule details | `CompiledLayerDependencyTests.Evaluator_rejects_forbidden_internal_edges_and_core_dependencies_with_actionable_details` |

`CompiledLayerDependencyTests` inspects compiled PE `AssemblyReferences` via
`System.Reflection.Metadata`; it does not inspect type/member-level IL or
dynamic runtime reflection.

### Current architecture test suite (10 checks across 11 projects)

Since `#63` (adding `CuttingOptimizer.Ui`, `CuttingOptimizer.Web.Wasm`, and
browser boundary rules) and `#86` (stream-based `.csproj` loading in
`ProjectReferenceBoundaryTests` for paths containing `#`), the suite enforces
all **10 checks across 11 projects (8 production + 3 test)** listed in the rule
table above.

### Historical architecture test verification (#61, 2026-12-16, Windows, SDK 10.0.403)

At `#61` (prior to `#63`), the solution contained 6 production / 9 total
projects and 7 architecture checks:

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all nine projects |
| `dotnet test tests\CuttingOptimizer.ArchitectureTests\CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-restore --logger "console;verbosity=normal"` | 7 passed, 0 failed, 0 skipped |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore --verbosity minimal` | Succeeded, 0 warnings, 0 errors |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --logger "console;verbosity=minimal"` | 7 architecture tests, 273 unit tests, and 48 integration tests passed; 0 failed or skipped |

Linux/hosted CI runs were not executed locally in that environment.

When changing a [boundary](architecture-decisions-and-roadmap.md#7-architecture-and-project-boundaries),
follow [the agent policy](../AGENTS.md#architecture-test-maintenance). Update
the affected tests, table and verified commands together. For a new rule, show
that a representative violation fails the intended assertion, not merely the
build. Remove temporary violations, rebuild and run the affected checks. Report
the commands, discovered counts, results and any unverified cases in the handoff.

## Project and registration ownership

- `CuttingOptimizer.Domain` owns domain types and invariants and has no project
  references.
- `CuttingOptimizer.Application` owns use cases and ports; it depends on Domain.
- `CuttingOptimizer.Persistence` owns EF Core mappings, PostgreSQL migrations,
  and the `AddPersistence` registration extension when persistence is added.
- `CuttingOptimizer.Infrastructure` owns external adapters and its
  `AddInfrastructure` registration extension when adapters are added.
- `CuttingOptimizer.Ui` owns shared Carbon assets and Razor components.
- `CuttingOptimizer.Web.Wasm` composes the standalone browser application.
- `CuttingOptimizer.Web` is the server composition root. It owns host, endpoint, and
  worker wiring and calls adapter registration extensions; it does not own
  persistence or infrastructure implementations.
- `CuttingOptimizer.Shared` is reserved for external contracts and has no
  project references.

The approved direct-reference graph and compiled layer boundaries are enforced
by `CuttingOptimizer.ArchitectureTests`. Do not add a reference to make a local
change convenient; update the approved contract first.

## Standalone browser verification (#63)

After locked restore, Release build and Chromium setup (see Carbon section),
run the same static browser checks as the Pages workflow:

```powershell
dotnet test tests\CuttingOptimizer.IntegrationTests -c Release --no-build --no-restore --filter "FullyQualifiedName~WasmStaticPublishSmokeTests&Category=Browser"
```

The tests publish twice (default `/` and `-p:WasmBaseHref=/saveIt/`) and
serve only the published `wwwroot` with a Pages-style `404.html`. They verify
`.nojekyll`, boot resources, direct `/optimize` loads and reloads, unknown
routes, accessibility, preview, settings files, local solving, cancellation
and print media. Only the fallback navigation itself should return 404.
No hosted application, PostgreSQL or external API is needed for these checks.
Live deployment remains manual and is not verified by a local test.

Browser limits are 250,000 evaluations and 10 seconds unless the user requests
lower limits. `OptimizeAsync` shares the synchronous optimizer's deterministic
search and full validation. Its built-in loops yield in batches; deadlines are
cooperative, not hard process termination or bounds on rendering and printing.

## Exact metric length contract (P1-02)

`CuttingOptimizer.Domain.Length` is an immutable value with checked `Int64`
`InternalValue`. The stored-value scale is 1,600 internal values per millimeter
(one value is 0.000625 mm), and an individual value is bounded inclusively at
10 km (`MaxInternalUnits = 16_000_000_000`), not an aggregate accounting
accumulator. `LengthUnit` provides millimeter, centimeter, and meter instances
and derives from `MeasurementUnit`, which carries shared `Name` and `Symbol`
metadata. `Length.DisplayUnit` records presentation only and does not affect
physical equality. Area/volume value models and unit catalogs are not included.
There are no stock, blade, or other engineering defaults.

Public entry points:

- `LengthOperations.FromInternalUnits(long internalUnits, LengthUnit displayUnit, bool allowZero)`
  validates stored values and records the explicit display unit.
- `LengthOperations.Parse(string text, LengthUnit unit, bool allowZero)` reads exact decimal text.
  The caller must explicitly supply the zero policy and unit; positive pieces
  and stock use `allowZero: false`, while zero-capable settings can use `true`.
- `LengthOperations.WithDisplayUnit(Length length, LengthUnit displayUnit)`
  changes only the presentation metadata.
- `LengthOperations.Format(Length length)` formats using its `DisplayUnit`;
  formatting zero does not require a display unit.

The approved [TA-005](ticket-assumptions-register.md#ta-005-contract-and-approval-evidence)
grammar is `[0-9]+(\.[0-9]+)?`, with at most 6/7/9 fractional digits for
mm/cm/m, respectively, **including trailing zeros**. Leading zeros are
accepted. Values must map exactly to the 1,600-units/mm grid; representable
values up to 10 km are accepted. Signs, whitespace, grouping separators,
non-ASCII digits, exponents, and unit suffixes are rejected. There is no
floating-point or decimal numeric parsing step that could round very long
input. Integer digit accumulation, scaling, and addition are explicitly checked.

Formatting uses integer quotient/remainder and invariant ASCII decimal text:
no suffix, unnecessary leading/trailing zeros, or rounding. Zero formats as `0`.
To round-trip in a selected unit, format
`LengthOperations.WithDisplayUnit(value, unit)` and then parse that text with
the same `unit` and `allowZero: true`. This preserves physical length and
equality for every supported unit. As with other structs, `default(Length)` is
zero; callers must still validate positive-only fields at their boundary. Use
`LengthOperations.Format(value)` for length presentation rather than the
generated record diagnostic `ToString()`.

Failure categories (not an API error-envelope contract):

| Failure | Exception |
| --- | --- |
| Null text | `ArgumentNullException` |
| Invalid lexical form, off-grid decimal value (including `0.001` mm), or excess fractional digits | `FormatException` |
| Checked `Int64` digit accumulation, scaling, or addition overflow | `OverflowException` |
| Negative/out-of-range stored value or disallowed zero | `ArgumentOutOfRangeException` |
| Null unit argument | `ArgumentNullException` |

Malformed input that violates more than one condition has no promised error
precedence. No invalid input is rounded or replaced by a default.

Verification mapping in `tests/CuttingOptimizer.UnitTests/LengthTests.cs`:

| Acceptance | Evidence |
| --- | --- |
| Exact mm/cm/m scaling and maximum individual value | `Parse_preserves_exact_internal_units`, stored-value boundary tests |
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

### P1-02 prior verification record (2026-11-03, Linux, SDK 10.0.403)

The commands below validated the implementation at that revision. They do not
validate subsequent API, scale, unit-type, or test changes.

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

### P1-02 verification after exact-grid and display-unit updates (2026-11-03, Windows, SDK 10.0.403)

Commands executed from the repository root:

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all eight projects |
| `dotnet test tests\CuttingOptimizer.UnitTests\CuttingOptimizer.UnitTests.csproj --configuration Release --no-restore --filter FullyQualifiedName~LengthTests --logger "console;verbosity=minimal"` | 88 passed, 0 failed, 0 skipped |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore` | Succeeded, 0 warnings, 0 errors |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore` | 91 unit tests and 1 integration test passed; 0 failed or skipped |

Hosted CI run [41622679051](https://github.com/AhmedAbdElbary/saveIt/actions/runs/41622679051)
reported `action_required`, with 0 jobs started; this is not a hosted test pass.
Local results above do not substitute for the repository's review/CI gate.

## Settings and structural demand contract (P1-03 / #6)

Public interfaces:

- `Domain.Settings.CuttingSettings` requires explicit `LengthUnit`, stock,
  blade width, `KerfAccountingMode`, and minimum reusable length constructor
  arguments. Only trims (zero), `RequireFullKerf`, and `BarsThenWaste` default.
  Settings and `Domain.Cutting.RequiredPiece(lineId, length, quantity)` are
  immutable intermediate inputs; construction alone does not validate them.
- `Domain.Cutting.CuttingProblemFactory.Create(material, profile, settings, pieces, limits)`
  returns `CreationResult<CuttingProblem>`. Only this structural boundary creates
  a problem through its non-public constructor. It validates required/nonblank
  fields, positive stock/pieces/quantities, individual length ranges, enums,
  compatible kerf policies, combined trims, unique ordinal line IDs, and caps.
  Its output snapshots the demand without expanding quantities. The optional
  immutable `DemandLimits` supplies configured caps; omission uses named defaults.
- `Domain.Validation.TextValidator.Validate(value, field)` shares required,
  strict Unicode decoding, and scalar-count checks. `NameValidator` trims edges
  and allows valid Unicode names up to 128 scalars; `IdentifierValidator` accepts
  1–64 ASCII `[A-Za-z0-9._-]` characters without trimming. Names retain case,
  internal spacing, and original Unicode composition. See [TA-006](ticket-assumptions-register.md#ta-006-contract-and-approval-evidence).
- `CreationResult<T>` contains either a non-null value and no errors or a null
  value and a nonempty immutable error snapshot. `ValidationError(Field, Reason)`
  is notification data, not an approved public API machine-code/envelope schema.
- `Application.Execution.EffectiveExecutionLimits.Create(requestedLimits, serverLimits)`
  accepts immutable `RequestedExecutionLimits` or missing limits. Missing limits
  use the immutable `ServerLimits` ceilings (default 1,000,000 candidate
  evaluations and 10 seconds per attempt); explicit values must be positive and
  at or below the configured ceilings, with no clamping. Omitted server limits
  use centralized defaults for pure callers.

Demand is required and nonempty. The factory checks at most the configured row
cap plus one (default 1,001 supplied rows for a 1,000-row cap), even for an infinite
enumerable, and validates the configured expanded-piece cap (default 10,000)
before any expansion. Quantity sums and trim checks
use stored integers safely; display-unit metadata cannot change constraints.
An enumerable that blocks or throws is not converted into a successful result.

**Structural success is not feasibility.** A 99-length piece on 100 stock with
3 blade width/full kerf, or a conservative 100-on-100 piece, passes this boundary.
P1-04 owns fresh-bar accounting; P1-12 must compose it before acceptance (TA-015).
No cutting/solver logic, JSON, persistence, jobs, or usage side effects are added.
Execution limits are values, not candidate-counting or deadline scheduling logic.

Web's `AddOptimizationLimits` binds trusted `OptimizationLimits` configuration
strictly and validates it during host startup. It registers one immutable
`ServerLimits` snapshot and its `DemandLimits`; hosted callers must inject and
pass these explicitly to the static factories. Only missing properties use
defaults; invalid/unknown/blank/null properties fail startup. Standard environment
variables work; reload does not replace the snapshot, so changes require restart.
Domain/Application have no configuration dependencies and the direct-reference
matrix is unchanged. See [Limits and business impact](limits-and-business-impact.md)
for all four settings, examples, ownership, and physical-versus-operational effects.

Acceptance evidence:

| Issue #6 criterion | Focused evidence |
| --- | --- |
| Explicit inputs and only approved defaults | `SettingsTests.Required_physical_inputs_cannot_be_omitted_while_only_approved_defaults_exist`, missing-settings/unit tests |
| Positive stock/pieces/quantities; nonnegative settings and combined trims | `SettingsTests` range and trim-boundary cases; `CuttingProblemFactoryTests.Invalid_or_excessive_quantities_are_rejected_without_expansion` |
| Configured row/piece caps (defaults 1,000 / 10,000), safe before expansion | Factory default/custom row/count boundary tests, extreme quantities, and bounded infinite-enumeration tests |
| Incompatible policies and excessive requested budgets rejected | `SettingsTests.Policy_combinations_are_explicit`; `ExecutionLimitsTests` ceiling and invalid-limit cases |
| No job/usage side effects; no feasibility claim | Factory depends only on immutable Domain inputs and text validators; `Structural_success_is_not_a_fresh_bar_feasibility_guarantee` exercises repeatable pure validation |
| Unique ordinal identities and immutable snapshots | Factory identity/snapshot tests and `TextValidationTests` Unicode, grammar, normalization, and notification-snapshot cases |
| Trusted configurable ceilings, strict startup, immutable DI snapshots | `OptimizationLimitsConfigurationTests` default/partial/all-key/environment tests, invalid values and reload stability; `ExecutionLimitsTests` custom-budget cases |

`AGENTS.md` was reviewed and left unchanged: documenting the new Settings,
Cutting, Validation, and Application Execution surfaces there requires separate
user confirmation. Public API error codes/envelopes remain outside this ticket.

Focused invocation, after locked restore:

```text
dotnet test /home/runner/work/saveIt/saveIt/tests/CuttingOptimizer.UnitTests/CuttingOptimizer.UnitTests.csproj --configuration Release --no-restore --filter 'FullyQualifiedName~SettingsTests|FullyQualifiedName~CuttingProblemFactoryTests|FullyQualifiedName~TextValidationTests|FullyQualifiedName~ExecutionLimitsTests'
```

### P1-03 verification (2026-11-04, Linux, SDK 10.0.403)

| Command | Result |
| --- | --- |
| Focused invocation above, after restore | 86 passed, 0 failed, 0 skipped |
| `dotnet restore /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --locked-mode` | Succeeded for all eight projects |
| `dotnet build /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --configuration Release --no-restore` | Succeeded, 0 warnings, 0 errors |
| `dotnet test /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --configuration Release --no-build --no-restore` | 177 unit tests and 1 integration test passed; 0 failed or skipped |
| `git -C /home/runner/work/saveIt/saveIt diff --check` | Passed |

The first focused `--no-restore` invocation exited successfully but discovered
no tests because restore assets were absent; it is not counted as test evidence.
Locked restore supplied the assets, and the focused invocation then executed
all 86 selected tests. No dependencies or lockfiles changed. These local checks
do not establish hosted CI, PostgreSQL, or optimizer behavior.

### Configurable operational limits verification (2026-11-04, Linux, SDK 10.0.403)

The approved follow-up retains default values but makes all four implemented
operational ceilings configurable. No dependencies or lockfiles changed.

| Command | Result |
| --- | --- |
| `dotnet restore /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --locked-mode` | Succeeded for all eight projects |
| `dotnet test /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --configuration Release --no-restore --filter 'FullyQualifiedName~CuttingProblemFactoryTests\|FullyQualifiedName~ExecutionLimitsTests\|FullyQualifiedName~OptimizationLimitsConfigurationTests\|FullyQualifiedName~WebHostSmokeTests' --logger 'console;verbosity=minimal'` | 60 unit tests and 40 integration tests passed; 0 failed or skipped |
| `dotnet restore /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --locked-mode --force` | Succeeded; restored missing cached packages after the security scan |
| `dotnet build /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --configuration Release --no-restore` | Succeeded, 0 warnings, 0 errors |
| `dotnet test /home/runner/work/saveIt/saveIt/CuttingOptimizer.sln --configuration Release --no-build --no-restore --logger 'console;verbosity=minimal'` | 198 unit tests and 40 integration tests passed; 0 failed or skipped |
| `git -C /home/runner/work/saveIt/saveIt diff --check` | Passed |

As in the earlier environment, the first focused `--no-restore` invocation
returned without discovering tests because assets were absent. It is not test
evidence; the counts above are from execution after locked restore.
CodeQL completed actions and JavaScript with zero alerts but timed out before
all languages completed; no completed C# analysis is claimed. The first
post-scan build failed with `NETSDK1064` for missing cached `xunit.analyzers`
and `Microsoft.Extensions.Configuration.Binder`; forced locked restore resolved
this without manifest or lockfile changes. The final build/full-test counts
above were verified again after that restore. No hosted CI,
solver-performance, durable-job, or deadline-enforcement result is implied.

## Trim, kerf, and remnant accounting (P1-04 / #9)

`Domain.Cutting.CuttingBar.Create(settings)` validates settings through the same
shared validator used by `CuttingProblemFactory`, then creates an immutable
per-bar state with start/end trims deducted once. `EvaluatePlacement(pieceLength)`
returns a `CreationResult<PlacementEvaluation>`: invalid lengths are validation
errors; valid but infeasible pieces return an evaluation with `IsFeasible == false`
and an explicit `PlacementFailureReason`; feasible evaluations carry the updated
bar state and actual kerf material consumed. The static
`CuttingBar.EvaluateFreshBar(settings, pieceLength)` provides preflight evaluation
using that same placement implementation without optimizer or job side effects.

The bar state exposes placed-piece total, accounted kerf, remaining stock,
reusable-remnant length, scrap length, discarded material, and total accounted
material. A used bar's accounted material equals original stock; positive
remainders at the threshold are reusable, shorter positive remainders are scrap,
and zero is neither. `CuttingSettingsValidation` is shared so incompatible
conservative/partial-kerf settings and invalid trim totals are rejected at both
structural and accounting entry points.

Acceptance evidence:

| Issue #9 criterion | Focused evidence |
| --- | --- |
| Actual-cut exact/full-kerf and partial-kerf boundaries | `CuttingAccountingTests.Actual_cut_full_kerf_observes_exact_and_near_fit_rules`; `Actual_cut_partial_kerf_charges_only_stock_material_and_keeps_configured_width` |
| Conservative full-kerf fit and incompatible policy | `Conservative_accounting_accepts_piece_plus_full_kerf_at_capacity`; `Conservative_accounting_requires_full_kerf_even_on_exact_fit`; `Conservative_accounting_rejects_partial_boundary_policy` |
| Sequential placement and material balance, including trim example | `Sequence_uses_exact_fit_exemption_and_balances_material`; `Trims_are_deducted_once_and_material_balance_includes_both` |
| Threshold equality, scrap, zero remainder, zero threshold/kerf | `Remainders_follow_positive_threshold_and_zero_rules`; `Zero_threshold_classifies_every_positive_remainder_as_reusable` |
| Fresh-bar preflight and invalid settings/input | `Fresh_bar_helper_matches_sequential_placement`; `Zero_usable_length_cannot_accept_a_positive_piece`; `Invalid_settings_and_piece_lengths_are_reported` |

### P1-04 verification (2026-11-05, Windows, SDK 10.0.403)

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all eight projects |
| `dotnet test tests\CuttingOptimizer.UnitTests\CuttingOptimizer.UnitTests.csproj --configuration Release --no-restore --filter FullyQualifiedName~CuttingAccountingTests --logger "console;verbosity=minimal"` | 20 passed, 0 failed, 0 skipped |
| `dotnet test tests\CuttingOptimizer.UnitTests\CuttingOptimizer.UnitTests.csproj --configuration Release --no-restore --logger "console;verbosity=minimal"` | 218 passed, 0 failed, 0 skipped |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore --verbosity minimal` | Succeeded, 0 warnings, 0 errors |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --logger "console;verbosity=minimal"` | 218 unit tests and 40 integration tests passed; 0 failed or skipped |

No package references or lockfiles changed. The integration suite remains the
existing Web-host smoke coverage; this change adds no solver, persistence, job,
usage, or PostgreSQL behavior. `AGENTS.md` remains accurate: its 1,600
internal-values-per-millimeter statement matches the code, and the optimizer,
persistence behavior, and product workflows remain unimplemented; P1-04 adds
only shared Domain accounting.

## Server-side illustrative preview evaluation (P1-21 / #27)

`Application.Preview.PreviewEvaluator` evaluates explicitly labeled sample
demand sequentially on a single bar using `CuttingBar.Create`,
`CuttingBar.EvaluatePlacement`, `CuttingBar.EvaluateFreshBar`,
`CuttingPlanValidator`, `CuttingPlanScoring`, `EffectiveExecutionLimits`, and
`IdentifierValidator`. It accepts only an optional `ServerLimits` snapshot and
has no optimizer, job, usage, persistence, or `TrustedOwnerContext` dependency
(`TA-022`).

Shared v1 DTOs live in `CuttingOptimizer.Shared.Contracts.V1.PreviewContracts`,
reusing `#11` `JobSettingsRequest`, `DemandRowRequest`, `LengthValueResponse`,
`EffectiveSettingsResponse`, `EffectiveExecutionLimitsResponse`, and
`DemandRowResponse`. `Web.Contracts.V1.PreviewContractMapper` reuses
`ApiJsonSerialization` strict parsing (unknown/duplicate properties, comments,
trailing commas, and explicit `null` on optional scalar settings) and
`internal` `JobRequestMapper` helpers. `Web.Http.PreviewEndpoints` registers
`AddPreviewEvaluation()` and maps `POST /api/v1/preview` on `MapApiV1Group()`,
consuming `#38`'s `ApiV1EndpointBinding.ReadJsonBodyAsync` (1 MiB cap / `413` /
`415`). No `Idempotency-Key` is required.

Fixed preview caps in `PreviewLimits` are `MaxSampleRows = 20` and
`MaxExpandedSamplePieces = 32` (further bounded by `ServerLimits.Demand` when
stricter). Structurally invalid inputs return `400`/`413`/`415` Problem Details;
valid settings with pieces that do not fit return `200 OK` with
`evaluationStatus: "Infeasible"`, preserving exact bar accounting and marking
remaining expanded pieces `NotEvaluated`. See
[TA-023](ticket-assumptions-register.md#ta-023-contract-and-approval-evidence)
for the approved contract.

Acceptance evidence:

| Issue #27 criterion | Focused evidence |
| --- | --- |
| Kerf/trim/remnant fixtures match Domain, including `100/3/99` full vs partial | `PreviewEvaluatorTests.Actual_cut_full_and_partial_100_3_99_match_domain_rules`, `Single_piece_fixtures_match_cutting_bar_domain_rules`, `Sequential_48_49_and_trimmed_120_5_5_examples_balance_material`, `Zero_kerf_still_emits_separating_cut_and_remnant_threshold_classifies_equality_as_reusable`; `PreviewEndpointTests.Post_preview_compares_100_3_99_full_versus_partial_and_echoes_revision` |
| Invalid input explicit, caps apply, response echoes `inputRevision` | `PreviewEvaluatorTests.Conservative_with_partial_kerf_policy_is_explicitly_rejected`, `Unit_change_preserves_exact_physical_values_and_sample_bounds_reject_excess_without_expansion`, `Max_stock_length_with_partial_kerf_overhang_succeeds_without_range_overflow`; `PreviewEndpointTests.Malformed_json_returns_400_invalid_json`, `Unknown_duplicate_owner_override_and_explicit_null_optional_setting_return_400`, `Invalid_settings_precision_revision_active_setting_and_sample_caps_return_400`, `Oversized_payload_and_wrong_content_type_use_shared_http_boundary`, `Configured_stricter_server_limits_apply_to_preview_requested_limits_and_demand_caps` |
| No optimizer/write ports; works without registering them | `PreviewEvaluatorTests.Preview_evaluator_has_no_optimizer_job_usage_or_persistence_dependencies`; `PreviewEndpointTests.Post_preview_runs_without_optimizer_job_usage_or_persistence_services_registered`, `Minimal_standalone_di_container_without_trusted_owner_evaluates_preview` |
| No fake sibling interfaces; no browser cutting rules | `ProjectReferenceBoundaryTests` and `CompiledLayerDependencyTests` (all 9 checks passed); no UI/JS changes |

### P1-21 verification (2026-12-22, Windows, SDK 10.0.403, temporary `subst X:`)

Running directly under the deep worktree path hit Windows `MAX_PATH` inside
`ProjectReferenceBoundaryTests` (`XDocument.Load` threw `UriFormatException`).
Commands below were run from a temporary `subst X:` mapping to avoid
`MAX_PATH` (with `-m:1 -nodeReuse:false` on the MSBuild invocation); `X:` was
unmapped afterward.

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode --verbosity minimal` | Exit 0 (all 11 projects up-to-date) |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore -m:1 -nodeReuse:false --verbosity minimal` | Exit 0, 0 warnings, 0 errors |
| `dotnet test tests\CuttingOptimizer.UnitTests\CuttingOptimizer.UnitTests.csproj --configuration Release --no-build --no-restore --filter FullyQualifiedName~PreviewEvaluatorTests --logger "console;verbosity=minimal"` | Exit 0; 18 passed, 0 failed, 0 skipped (395 ms) |
| `dotnet test tests\CuttingOptimizer.IntegrationTests\CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~PreviewEndpointTests|FullyQualifiedName~ApiContractMappingTests|FullyQualifiedName~HttpBoundaryTests" --logger "console;verbosity=minimal"` | Exit 0; 39 passed, 0 failed, 0 skipped (7 s) |
| `dotnet test tests\CuttingOptimizer.ArchitectureTests\CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-build --no-restore --logger "console;verbosity=normal"` | Exit 0; 9 passed, 0 failed, 0 skipped (4.90 s) |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --logger "console;verbosity=minimal"` | Exit 0; 291 unit tests, 9 architecture tests, and 81 integration tests passed (381 total); 0 failed, 0 skipped |

No packages, `.csproj` files, lockfiles, or `AGENTS.md` were changed. Hosted
Linux CI and Playwright browser tests were not run locally.

## PostgreSQL 18 integration fixtures and local setup (P1-11 / #13)

### Integration test fixtures (`CuttingOptimizer.IntegrationTests`)

- `Fixtures.PostgreSqlContainerFixture` (`[Collection(PostgreSqlCollection.Name)]`)
  starts one pinned PostgreSQL 18 Testcontainers instance per collection using
  `postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5`,
  an ephemeral per-fixture password, bounded startup (`2m`) and teardown (`30s`)
  timeouts, and an explicit `server_version_num >= 180000` check. If Docker is
  unavailable or container startup fails, `InitializeAsync` throws an explicit
  `InvalidOperationException` (never a silent skip or pass).
- `Fixtures.PostgresTestDatabase` allocates an isolated per-test database
  (`co_test_<32-hex-guid>`) with its own `ConnectionString` and `NpgsqlDataSource`,
  `BeginTransactionScopeAsync` (explicit or dispose-time rollback), `ResetAsync`
  (truncates non-system tables with `RESTART IDENTITY CASCADE`), and bounded
  `DisposeAsync` that runs `pg_terminate_backend` scoped strictly to that test
  database before `DROP DATABASE IF EXISTS`.
- `Fixtures.ControlledTimeProvider` provides a thread-safe deterministic UTC
  `TimeProvider` (`Advance`, `AdvanceTo`, `Reset`, synchronized `GetTimestamp`),
  and `Fixtures.PostgresFaultSeam` / `Fixtures.DeterministicCheckpointBarrier`
  provide scripted transient/connection fault injection and bounded concurrency
  synchronization for downstream persistence and lifecycle tests.

### Local developer PostgreSQL 18 setup

Local development uses a dedicated, loopback-bound PostgreSQL 18 container
strictly separate from the ephemeral containers, random passwords, and dynamic
ports managed by Testcontainers during integration tests. Do not commit
production or personal credentials to `appsettings*.json`.

Start a local development PostgreSQL 18 instance on `127.0.0.1:5432` (choose a
local-only password for `<local-dev-password>`):

```powershell
docker run -d `
  --name saveit-pg18-dev `
  --restart unless-stopped `
  -p 127.0.0.1:5432:5432 `
  -e POSTGRES_USER=saveit_dev `
  -e POSTGRES_PASSWORD=<local-dev-password> `
  -e POSTGRES_DB=cutting_optimizer_dev `
  -v saveit-pg18-dev-data:/var/lib/postgresql `
  postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5
```

When downstream persistence work (`#14`) wires `CuttingOptimizer.Persistence`
and `CuttingOptimizer.Web`, supply the local connection string through user
secrets or an environment variable rather than committed configuration files:

```powershell
dotnet user-secrets --project src\CuttingOptimizer.Web\CuttingOptimizer.Web.csproj set "ConnectionStrings:CuttingOptimizer" "Host=127.0.0.1;Port=5432;Database=cutting_optimizer_dev;Username=saveit_dev;Password=<local-dev-password>"
```

Or via environment variable in the shell session:

```powershell
$env:ConnectionStrings__CuttingOptimizer = "Host=127.0.0.1;Port=5432;Database=cutting_optimizer_dev;Username=saveit_dev;Password=<local-dev-password>"
```

In `P1-11 / #13`, `CuttingOptimizer.Web` and `CuttingOptimizer.Persistence` did
not yet consume a database connection string or register EF Core `DbContext`.
For restricted single-host Docker Compose deployment, secrets, explicit
migrations, health probes, backup/restore, and recovery, see the
[deployment and recovery runbook](deployment-and-recovery.md).

### P1-11 verification (2026-12-22, Windows, SDK 10.0.403, Docker Desktop 4.99.0)

| Command | Result |
| --- | --- |
| `dotnet restore tests\CuttingOptimizer.IntegrationTests\CuttingOptimizer.IntegrationTests.csproj --force-evaluate` | Regenerated `tests/CuttingOptimizer.IntegrationTests/packages.lock.json` cleanly |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all 11 projects |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore --verbosity minimal` | Succeeded, 0 warnings, 0 errors across all 11 projects |
| `dotnet test tests\CuttingOptimizer.IntegrationTests\CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~PostgreSqlFixtureTests" --logger "console;verbosity=normal"` | 10 passed, 0 failed, 0 skipped against real `postgres:18.7-alpine` |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --logger "console;verbosity=minimal"` | 9 architecture tests, 273 unit tests, and 80 integration tests passed; 0 failed or skipped |

Linux/hosted CI runs were not executed locally in this environment; `.github/workflows/ci.yml` targets `ubuntu-24.04`, where Docker is available for Testcontainers.

## Cut-sheet PDF reporting contract (P1-27 / #32)

Application contracts (`src/CuttingOptimizer.Application/Reporting/`):

- `ICutSheetPdfRenderer.Render(CutSheetReportModel report, CancellationToken cancellationToken = default)`
  renders an immutable snapshot to `CutSheetPdfDocument` synchronously without
  invoking an optimizer, database, or HTTP service. DI registration is deferred
  to `#33` (`P1-28`) so `CuttingOptimizer.Infrastructure` requires no extra DI
  abstraction package.
- `CutSheetReportModel.FromCommittedResult(CommittedJobResult result)` validates
  required metadata, explicit display unit, per-bar material balance, aggregate
  totals balance, and placement kerf/boundary classification (`IsExactFitZeroKerf`,
  `IsPartialKerfOverhang`, `BladeOverhangLength`), sorting demand rows by
  `StringComparer.Ordinal` on `LineId`.
- `LengthTotalFormatter.FormatInternalUnits(long internalUnits, LengthUnit unit)`
  formats non-negative aggregate totals using checked `Int64` integer division
  and remainder arithmetic matching `LengthOperations.Format` rules without
  rounding or enforcing the single-length 10 km maximum.
- `CutSheetPdfDocument` defensively copies rendered PDF bytes, exposes
  `ContentType = "application/pdf"`, `PageCount`, and header-safe
  `BuildSuggestedFileName(Guid jobId)` (`cut-sheet-{jobId:D}.pdf`).
- `CutSheetRenderingException` surfaces native-asset load failures, missing or
  corrupt embedded fonts, unsupported Unicode code points, and PDF creation
  errors explicitly without host-font fallback or silent glyph loss.

Infrastructure adapter (`src/CuttingOptimizer.Infrastructure/Reporting/`):

- `SkiaCutSheetPdfRenderer` uses MIT-licensed `SkiaSharp` `4.159.0` and
  `SkiaSharp.NativeAssets.Linux.NoDependencies` `4.159.0` (verified on NuGet;
  no `CuttingOptimizer.Shared` reference, preserving `TA-003`).
- `BundledFontProvider` loads embedded SIL OFL-1.1 IBM Plex Sans Regular and
  Bold (`@ibm/plex-sans@1.3.6`, notices in `Reporting/Fonts/OFL-1.1.txt` and
  `Reporting/Fonts/THIRD-PARTY-NOTICES.md`) strictly from memory via
  `SKTypeface.FromData`, validating glyph coverage with `SKFont.ContainsGlyph`
  and failing explicitly with `U+XXXX` code points when uncovered.
- Renders A4 landscape (`842 × 595 pt`, `36 pt` margins) with deterministic
  `CommittedAtUtc` metadata, running header/footer (`Page X of Y`), interrupted
  warning banner (`Cancelled`/`TimedOut`) separating committed vs raw solver stop
  reasons, `Optimality proven: false`, exact settings/limits/totals/balance,
  ordinal-sorted demand table (paginating on overflow), non-color-cued 1D vector
  bar diagrams (hatched trims/scrap, dashed exact-fit boundary, hatched red
  partial-kerf overhang marker, double-bordered reusable remnants), and per-bar
  placement tables (paginating with repeated continuation headers when large).
  Displays both 1-based operator bar numbers and 0-based `barIndex` values
  (`Bar 1 (index 0)`).

### P1-27 verification (2026-12-22, Windows, SDK 10.0.403)

Tests were executed using SDK `10.0.403` (`$env:USERPROFILE\.dotnet\dotnet.exe`)
with an isolated `C:` NuGet cache (because `D:` had only 0.29 GB free) and a
temporary `subst R:` drive mapping (because the worktree directory name contains
`#32`, which triggers `System.UriFormatException` in `XDocument.Load` inside
`ProjectReferenceBoundaryTests`).

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all 11 projects |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore --verbosity minimal` | Succeeded, 0 warnings, 0 errors |
| `dotnet test tests/CuttingOptimizer.UnitTests/CuttingOptimizer.UnitTests.csproj --configuration Release --no-build --no-restore --filter FullyQualifiedName~CutSheetReportModelTests --verbosity minimal` | 5 passed, 0 failed, 0 skipped |
| `dotnet test tests/CuttingOptimizer.IntegrationTests/CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter FullyQualifiedName~SkiaCutSheetPdfRendererTests --verbosity minimal` | 10 passed, 0 failed, 0 skipped (semantic `PdfPig` 0.1.16 inspection) |
| `dotnet test tests/CuttingOptimizer.ArchitectureTests/CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-build --no-restore --verbosity normal` | 9 passed, 0 failed, 0 skipped |
| `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --verbosity minimal` | 9 architecture, 278 unit, and 80 integration tests passed; 0 failed or skipped |

**Linux CI verification and script boundary (`#86` / `TA-029` Option A, 2026-12-28):**
Hosted `ubuntu-24.04` Linux CI verified `libSkiaSharp.so` native-asset loading
and font-free semantic PDF rendering in [PR #73](https://github.com/AhmedAbdElbary/saveIt/pull/73)
([run 51061297355](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51061297355)),
[PR #94](https://github.com/AhmedAbdElbary/saveIt/pull/94)
([run 52033843549](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52033843549)),
and [PR #100](https://github.com/AhmedAbdElbary/saveIt/pull/100)
([run 52266460083](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52266460083)).
Phase 1 accepts the bundled IBM Plex Sans Regular + Bold (SIL OFL-1.1) script
boundary covering Extended Latin, Cyrillic, and Greek, failing explicitly with
`CutSheetRenderingException` (`500 report_rendering_failed`) on uncovered
Unicode code points (e.g., CJK `U+92FC`). Multi-script fallback fonts and
HarfBuzz shaping remain deferred post-Phase 1; see
[TA-029 contract and approval evidence](ticket-assumptions-register.md#ta-029-contract-and-approval-evidence).

## Carbon assets and Blazor shell (P1-22 / #23)

Local Carbon Design System assets are owned by `src/CuttingOptimizer.Ui`:

- `src/CuttingOptimizer.Ui/package.json` + `package-lock.json` pin exact dev dependencies:
  `@carbon/styles` `1.122.0` (Apache-2.0), `@carbon/icons` `11.94.0` (Apache-2.0),
  `sass` `1.109.0` (Dart Sass 1.x matching `@carbon/styles`'s `^1.33.0` peer range),
  `@ibm/plex-sans` `2.0.0` (SIL OFL-1.1), and `@ibm/plex-mono` `2.5.0` (SIL OFL-1.1).
- `src/CuttingOptimizer.Ui/styles/carbon.scss` configures Carbon's `white` theme
  (`$prefix: 'cds'`, `$css--font-face: false`, `$use-akamai-cdn: false`,
  `$use-flexbox-grid: true`), imports only used Carbon modules, and declares
  relative `@font-face` rules for the bundled IBM Plex `.woff2` files so assets
  resolve on both `/` and `/saveIt/` with zero external/CDN requests.
- `src/CuttingOptimizer.Ui/wwwroot/css/carbon.css`,
  `src/CuttingOptimizer.Ui/wwwroot/fonts/*` (`.woff2` + `OFL-1.1.txt`), and
  `src/CuttingOptimizer.Ui/wwwroot/licenses/Apache-2.0.txt` (Carbon license) are
  committed so .NET-only builds and `pages.yml` do not require Node; CI verifies
  freshness and determinism via `npm --prefix src/CuttingOptimizer.Ui run build:assets`
  followed by `git diff --exit-code -- src/CuttingOptimizer.Ui/wwwroot`.
- Native accessible Blazor controls in `CuttingOptimizer.Ui`: `AppShell`,
  `CarbonIcon`, `CarbonButton`, `CarbonTextInput`, `CarbonSelect`, and
  `CarbonInlineNotification`. `CuttingOptimizer.Web` consumes `carbon.css` and
  `AppShell` while leaving `CuttingOptimizer.Web/Program.cs`,
  `CuttingOptimizer.Web.Wasm/*`, and `.github/workflows/pages.yml` unchanged.
- `AppShell` marks its skip link with `data-enhance-nav="false"` so Blazor
  enhanced navigation does not intercept `#main-content` fragment activation.
  `CuttingOptimizer.Web/Components/Routes.razor` renders
  `<FocusOnNavigate RouteData="routeData" Selector="h1" />` only on enhanced
  navigation requests (`Accept` containing `blazor-enhanced-nav=on`), so initial
  full-page loads keep `.cds--skip-to-content` as the first `Tab` stop while
  client-side route transitions continue to move focus to `<h1>` (`#86`).

Browser and automated accessibility tests live in
`tests/CuttingOptimizer.IntegrationTests/Browser/` with
`[Trait("Category", "Browser")]`, using pinned `Microsoft.Playwright` `1.66.1`
and `Deque.AxeCore.Playwright` `4.14.0` against real Kestrel loopback hosts
(zero fake production routes). Axe-core enforces zero violations across
`wcag2a`, `wcag2aa`, `wcag21a`, and `wcag21aa` (all impacts).

Rebuild local assets (Windows PowerShell uses `npm.cmd` if `.ps1` shims are blocked):

```powershell
cd src\CuttingOptimizer.Ui
npm.cmd ci
npm.cmd run build:assets
```

Run non-browser and browser test suites (with pinned SDK `10.0.403`):

```powershell
dotnet restore CuttingOptimizer.sln --locked-mode
dotnet build CuttingOptimizer.sln --configuration Release --no-restore
dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --filter "Category!=Browser" --verbosity minimal
pwsh tests/CuttingOptimizer.IntegrationTests/bin/Release/net10.0/playwright.ps1 install chromium
dotnet test tests/CuttingOptimizer.IntegrationTests/CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "Category=Browser" --verbosity normal
```

### P1-22 verification (2026-12-22, Windows, SDK 10.0.403)

On Windows, the deep worktree path triggered `\\?\` extended-path errors in
`ProjectReferenceBoundaryTests` (`XDocument.Load`), `WasmStaticPublishSmokeTests`
(`dotnet publish` `MSB4019`), and Playwright's bundled `node.exe` launch. Running
the same commands from a short `subst Q:` mapping resolved the path length
without modifying any out-of-scope files.

| Command | Result |
| --- | --- |
| `npm.cmd run build:assets` (run twice) | Deterministic `wwwroot/css/carbon.css`, identical across both runs; CI enforces that it matches the committed file |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Succeeded for all 11 projects |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore` | Succeeded, 0 warnings, 0 errors |
| `dotnet test Q:\tests\CuttingOptimizer.ArchitectureTests\CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-build --no-restore --verbosity normal` | 9 passed, 0 failed, 0 skipped |
| `dotnet test Q:\tests\CuttingOptimizer.UnitTests\CuttingOptimizer.UnitTests.csproj --configuration Release --no-build --no-restore --verbosity minimal` | 273 passed, 0 failed, 0 skipped |
| `dotnet test Q:\tests\CuttingOptimizer.IntegrationTests\CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "Category!=Browser" --verbosity minimal` | 73 passed, 0 failed, 0 skipped (includes `CarbonAssetIntegrityTests`, `WebHostSmokeTests`, `WasmStaticPublishSmokeTests`) |
| `dotnet test Q:\tests\CuttingOptimizer.IntegrationTests\CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "Category=Browser" --verbosity normal` | 4 passed, 0 failed, 0 skipped (after `playwright.ps1 install chromium` v1260 and `data-enhance-nav="false"` skip-link fix) |

Hosted `ubuntu-24.04` Linux CI (`build-and-test` + `browser-and-a11y`) passed
on [PR #70](https://github.com/AhmedAbdElbary/saveIt/pull/70)
([run 51135780150](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51135780150))
and [PR #100](https://github.com/AhmedAbdElbary/saveIt/pull/100)
([run 52266460083](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52266460083)).

## Batch 2 configuration and settings UI verification index (#22, #26, #25, #36)

| Ticket / PR | Primary test suites | Verified `ubuntu-24.04` `develop` CI run |
| --- | --- | --- |
| [P1-20 / #22](https://github.com/AhmedAbdElbary/saveIt/issues/22) — [PR #75](https://github.com/AhmedAbdElbary/saveIt/pull/75) (`858fca6`) | `PortableSettingsJsonSerializerTests`, `PortableSettingsValidationTests` | [run 51303916392](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51303916392) (`success`) |
| [P1-23 / #26](https://github.com/AhmedAbdElbary/saveIt/issues/26) — [PR #77](https://github.com/AhmedAbdElbary/saveIt/pull/77) (`515f8a6`) | `SettingsDraftControllerTests`, `SettingsFormBrowserTests` | [run 51307753851](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51307753851) (`success`) |
| [P1-24 / #25](https://github.com/AhmedAbdElbary/saveIt/issues/25) — [PR #82](https://github.com/AhmedAbdElbary/saveIt/pull/82) (`1c5eded`) | `SettingsPreviewCoordinatorTests`, `SettingsPreviewBrowserTests` | [run 51329308187](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51329308187) (`success`) |
| [P1-34 / #36](https://github.com/AhmedAbdElbary/saveIt/issues/36) — [PR #81](https://github.com/AhmedAbdElbary/saveIt/pull/81) (`802f7fd`) | `SettingsFileDraftIntegrationTests`, `SettingsFileActionsBrowserTests` | [run 51335049406](https://github.com/AhmedAbdElbary/saveIt/actions/runs/51335049406) (`success`) |

See [portable-settings-contract.md](portable-settings-contract.md) for the
`TA-020` JSON v1 schema and golden cases, and
[TA-021](ticket-assumptions-register.md#ta-021-contract-and-approval-evidence) /
[TA-026](ticket-assumptions-register.md#assumptions-and-scoped-choice-index)
for the approved transport and live-preview decisions.

## Capacity and stopping-budget measurements (P1-31 / #34)

Heavy full-cap measurement tests (`1,000` rows, `10,000` expanded pieces,
`1,000,000` evaluation budget, `1 MiB` portable settings round-trip, and
multi-bar SkiaSharp PDF rendering) are tagged with
`[Trait("Category", "Capacity")]`. Default CI (`build-and-test` in
`.github/workflows/ci.yml`) excludes both browser and capacity runs via:

```powershell
dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --filter "Category!=Browser&Category!=Capacity" --verbosity minimal
```

Run the heavy capacity and stopping-budget tests reproducibly with:

```powershell
dotnet test tests/CuttingOptimizer.UnitTests/CuttingOptimizer.UnitTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~CapacityAndStoppingBudgetTests" --logger "console;verbosity=detailed"
dotnet test tests/CuttingOptimizer.IntegrationTests/CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~CapacityAndStoppingIntegrationTests|Category=Capacity" --logger "console;verbosity=detailed"
```

Automated assertions check deterministic invariants only (exact caps,
`EvaluationsUsed <= WorkBudget`, `TA-009` precedence, material balance, single
active solver, `25`/pass recovery, `5s` finalization budget, `TA-030` PDF
bounds, and `PdfPig` semantic checks) rather than brittle wall-clock or memory
thresholds. Note that `CuttingOptimizer.Web` reads its PostgreSQL 18 connection
string from `ConnectionStrings:CuttingOptimizer` (not `DefaultConnection`,
which appears in the historical P1-11 note above). See
[capacity-and-stopping-report.md](capacity-and-stopping-report.md) for recorded
host specs, actual measurements, and limitations.

## Full browser journey and accessibility regression suite (P1-29 / #28)

`tests/CuttingOptimizer.IntegrationTests/Browser/` adds full-stack end-to-end
verification against real Kestrel loopback hosts, real PostgreSQL 18 containers
via Testcontainers, isolated per-test migrated databases, and the hosted
`DurableJobWorker` (zero fake services, zero silent skips):

- `BrowserTestSupport`: shared `RequestTracker` (zero external/CDN requests,
  zero console/page/failed asset errors), `AssertNoAxeViolationsAsync`
  (`wcag2a`, `wcag2aa`, `wcag21a`, `wcag21aa`), `PdfPig` semantic helper, and
  Playwright wait/overflow/storage helpers.
- `FullStackBrowserHostFixture`: `IAsyncLifetime` fixture composing
  `PostgreSqlContainerFixture`, per-test `PostgresTestDatabase` + EF Core
  `MigrateAsync`, real Kestrel hosting `Program`, and explicit Docker/Chromium
  failure messages.
- `FullJourneyBrowserTests`: import/export/invalid file round-trip + preview
  activity asserting zero DB jobs/attempts/usage rows; `/jobs/new` submit ->
  durable acceptance -> polling to `Succeeded` -> `/jobs/{id}` -> immutable
  settings check after editing `/settings` -> real `PdfPig` PDF verification
  (`IBMPlexSans`, material balance, `Optimality proven: false (heuristic plan)`);
  invalid settings/rows/fresh-bar fit creating 0 DB jobs; 320px/375px reflow
  and axe-core WCAG 2.1 A/AA across `/`, `/settings`, `/jobs/new`, `/jobs`,
  `/jobs/{id}`; seeded `Cancelled`, `TimedOut`, `Failed`, `Unknown` duration,
  retry-pending, and `503 Persistence unavailable` views.
- `SettingsPreviewBrowserTests`: covers all 10 setting focus-highlight checks
  (`unit`, `stockLength`, `bladeWidth`, `kerfAccountingMode`,
  `actualCutBoundaryPolicy`, `startTrim`, `endTrim`, `minReusableRemnant`,
  `objective`, `requestedLimits`); out-of-order async suppression remains
  verified deterministically in `SettingsPreviewCoordinatorTests`.
- `.github/workflows/ci.yml`: `browser-and-a11y` (`ubuntu-24.04`) runs a
  fail-fast `docker version` + `docker info` readiness check before executing
  `--filter "Category=Browser"`.

### P1-29 verification (2026-12-27, Windows, SDK 10.0.403, Docker Desktop 29.9.3)

| Command | Result |
| --- | --- |
| `dotnet restore CuttingOptimizer.sln --locked-mode` | Exit 0 (all 11 projects) |
| `dotnet build CuttingOptimizer.sln --configuration Release --no-restore` | Exit 0, 0 warnings, 0 errors |
| `dotnet test tests/CuttingOptimizer.ArchitectureTests/CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-build --no-restore --verbosity normal` | 10 passed, 0 failed, 0 skipped |
| `dotnet test tests/CuttingOptimizer.IntegrationTests/CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "Category=Browser" --verbosity minimal` | 80 passed, 1 failed, 0 skipped (transient 5s timeout in pre-existing `SubmitJobBrowserTests.Uncertain_submit_retains_key_locks_inputs_retries_safely_and_abandon_rotates_key` while still `Submitting...`) |
| Re-run `--filter "FullyQualifiedName~Uncertain_submit_retains_key_locks_inputs_retries_safely_and_abandon_rotates_key" --verbosity normal` | 1 passed, 0 failed, 0 skipped (9s) |

All new `FullJourneyBrowserTests` and expanded `SettingsPreviewBrowserTests`
passed on the first run; `FullStackBrowserHostFixture` starts a second
PostgreSQL 18 container concurrently with `PostgreSqlCollection`, which can
briefly contend on memory-constrained local Docker Desktop hosts (4.81 GB RAM).
Hosted Linux `ubuntu-24.04` CI verification runs on the pull request.

## Phase 1 integrated acceptance verification (P1-33 / #37)

See [phase-1-acceptance-matrix.md](phase-1-acceptance-matrix.md) for full
requirement-to-PR/commit/test traceability and
[phase-1-handoff.md](phase-1-handoff.md) for the operational readiness summary,
residual limitations, and proposed `AGENTS.md` synchronization diff (awaiting
explicit user confirmation).

### Verification on `c7bd80d` (`origin/develop`, 2026-12-28)

| Environment / Command | Result |
| --- | --- |
| Hosted `ubuntu-24.04` `CI` ([run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241)) — `build-and-test` | **success**: Build 0W/0E; `ArchitectureTests` **10/10**; `UnitTests` (`Category!=Capacity`) **544/544**; `IntegrationTests` (`Category!=Browser&Category!=Capacity`, PG 18) **340/340** |
| Hosted `ubuntu-24.04` `CI` ([run 52291065241](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065241)) — `browser-and-a11y` | **success**: deterministic Carbon asset build; Build 0W/0E; `Category=Browser` (PG 18 + Playwright + axe-core WCAG 2.1 A/AA) **83/83** |
| Hosted `ubuntu-24.04` `GitHub Pages` ([run 52291065204](https://github.com/AhmedAbdElbary/saveIt/actions/runs/52291065204)) | **success**: `build-and-verify` + `deploy-pages` |
| Local Windows (`10.0.403`) — `npm.cmd --prefix src/CuttingOptimizer.Ui ci && npm.cmd --prefix src/CuttingOptimizer.Ui run build:assets && git diff --exit-code --ignore-cr-at-eol -- src/CuttingOptimizer.Ui/wwwroot` | Exit `0` (only Windows `core.autocrlf` LF-vs-CRLF notices; `wwwroot` restored cleanly) |
| Local Windows (`10.0.403`) — `dotnet restore CuttingOptimizer.sln --locked-mode && dotnet build CuttingOptimizer.sln --configuration Release --no-restore` | Exit `0`, `0` warnings, `0` errors |
| Local Windows (`10.0.403`, Docker `29.9.3`) — `dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --filter "Category!=Browser&Category!=Capacity"` | **PASS**: `ArchitectureTests` **10/10** (`1 s`), `UnitTests` **544/544** (`954 ms`), `IntegrationTests` (PG 18) **340/340** (`1m 44s`) |
| Local Windows (`10.0.403`, Docker `29.9.3`) — `dotnet test tests/CuttingOptimizer.IntegrationTests/CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "Category=Browser"` | **PASS**: **83/83** passed (`2m 3s`), `0` failed, `0` skipped |
| Local Windows (`Docker 29.9.3`) — `docker compose -p saveit-accept-p133` full rebuild, double `--migrate`, health, HTTP/preview/job/replay/409/PDF(`PdfPig`)/cancel/restart, `pg_dump`/`pg_restore` parity, `down -v` | **PASS** (`2026-12-28T12:18:36Z–12:20:12Z`; `127.0.0.1:18080`, `0` PG host ports, `1` replica, `IBMPlexSans` PDF `193,299` B, parity `job_attempts=1 \| job_results=1 \| job_usage_records=1 \| jobs=2`) |
