# Limits and their business and physical impact

## Current implementation and ownership

P1-03 / [#6](https://github.com/AhmedAbdElbary/saveIt/issues/6) implements
structural demand validation and immutable execution-budget values. The Web host
loads **four operational ceilings** from trusted server configuration and rejects
invalid configuration during startup, before serving requests. This does not
implement an optimizer, candidate counter, deadline scheduler, jobs, retries,
request-body limits, persistence, portable-file import, or usage tracking.

The approved scope is operational configuration only; the fixed length and text
contracts remain fixed. See [the approval evidence](ticket-assumptions-register.md#operational-limit-configuration-approval-for-p1-03--6).
No additional ticket assumptions were identified.

## Operational controls

All keys below belong under `OptimizationLimits`. Omitting the section or a
property uses its named code default; explicitly invalid values never fall back.

| Key | Default / representation | Business purpose and effect of lowering or raising | Physical impact |
| --- | --- | --- | --- |
| `MaximumDemandRows` | `1000`; positive `Int32` | Bounds supplied line records, validation work, and snapshot memory. Lowering rejects longer lists; raising admits more distinct demand rows, with higher memory/validation cost. Enumeration stops after at most the configured count plus one, including infinite sequences. | No change to stock or piece lengths. More rows may describe more distinct cutting requirements. |
| `MaximumExpandedPieces` | `10000`; positive `Int64` | Bounds the **sum of quantities**, checked without expansion. Lowering rejects larger physical orders; raising permits more pieces and potentially much more downstream search/memory work. | More demanded pieces may require more bars; this control does not alter any individual cut or relax feasibility. |
| `MaximumCandidateEvaluations` | `1000000`; positive `Int64` | Supplies the maximum requested search-work budget. Lowering reduces permitted exploration; raising allows more work and potentially CPU cost. Counting/enforcement belongs to the future solver, not this value contract. | No geometric effect. More exploration may find a better feasible arrangement but guarantees neither improvement nor global optimality. |
| `MaximumExecutionTime` | `00:00:10`; positive .NET `TimeSpan` | Supplies the maximum requested cooperative search duration per attempt. Lowering allows less search time; raising can occupy a worker longer. Deadline checks/enforcement remain future solver/worker work. | No change to lengths, kerf, trims, or feasibility. Longer search may change the selected arrangement, not the physical rules. |

A row requesting quantity 500 counts as **one row and 500 expanded pieces**.
Ten rows requesting 1000 each count as ten rows and 10,000 pieces. A single
row requesting 10,001 is rejected with default settings **before** any list of
10,001 pieces is constructed. Both independent caps apply; neither automatically
adjusts the other. The factory uses safe remaining-cap comparisons and accepts
representable configured maxima (`Int32.MaxValue` rows, `Int64.MaxValue` pieces)
without preallocating to those sizes. Representation support is not evidence
that such workloads fit memory or finish acceptably.

Execution requests must contain positive values at or below the **configured**
ceilings. Missing requests select those ceilings; valid smaller requests remain
unchanged. Over-budget requests are rejected, not clamped. Raising a server
ceiling above its original default is supported; end-user requests and portable
settings cannot raise it. These controls are neither throughput guarantees nor
proof that a complete feasible result exists. A cooperative deadline is not a
hard kill of an uncooperative solver.

## Configuring the trusted Web host

Add this section to `src/CuttingOptimizer.Web/appsettings.json` (or an
environment-specific server configuration file):

```json
{
  "OptimizationLimits": {
    "MaximumDemandRows": 1000,
    "MaximumExpandedPieces": 10000,
    "MaximumCandidateEvaluations": 1000000,
    "MaximumExecutionTime": "00:00:10"
  }
}
```

The example shows the defaults, not new physical engineering defaults. Default
values are centralized in `Domain.Cutting.DemandLimits` and
`Application.Execution.ServerLimits`; the mutable options class exists only
inside the Web configuration boundary. Standard ASP.NET Core configuration
precedence applies, including environment variables:

```sh
export OptimizationLimits__MaximumDemandRows=2000
export OptimizationLimits__MaximumExpandedPieces=20000
export OptimizationLimits__MaximumCandidateEvaluations=2000000
export OptimizationLimits__MaximumExecutionTime=00:00:20
dotnet run --project src/CuttingOptimizer.Web/CuttingOptimizer.Web.csproj --configuration Release --no-launch-profile
```

Unknown keys, nested objects instead of scalar properties, malformed types,
numeric/time overflow, zero, negative, explicitly null, empty, and whitespace-only
property values fail host startup. Positive values are bounded only by their
representations, not by the former hardcoded ceilings. Use `hh:mm:ss` or the .NET
constant format `d.hh:mm:ss.fffffff` for durations; do not supply `"10 seconds"`.
Do not pass operational controls through untrusted job inputs or portable
cutting-settings files.

The host registers one validated immutable `ServerLimits` singleton and that
same snapshot's immutable `DemandLimits`. Host startup eagerly resolves the
snapshot; it is not deferred until the first request. Configuration reload does
**not** change a running snapshot: restart the host to apply edits. Existing
immutable values/problems are not rewritten.

### Calling the validation boundaries

There are no submission/use-case services yet. Future DI consumers must inject
the registered snapshots and explicitly pass them to the static boundaries:

```csharp
// demandLimits is the injected DemandLimits; serverLimits is the injected ServerLimits.
var problem = CuttingProblemFactory.Create(material, profile, settings, pieces, demandLimits);
var execution = EffectiveExecutionLimits.Create(requestedLimits, serverLimits);
```

Pure callers may omit the final argument to use the centralized defaults.
Omitting it in a hosted consumer would deliberately bypass that host's custom
configuration; static factories do not resolve services themselves. Domain and
Application do not reference ASP.NET Core or configuration APIs. Web owns binding
and DI mapping using its existing transitive Domain reference, without altering
the approved direct project-reference matrix.

## Fixed contracts, not server knobs

- Each `Length` is 0–10 km inclusive; positive-only fields still reject zero.
  The exact scale is **1600 internal values per millimeter**, so the maximum
  stored individual value is `16_000_000_000`. Precision/range failures are
  rejected, never rounded. Raising an operational ceiling cannot admit an
  11 km stock bar or piece. This is not a limit on aggregate material accounting.
- Line IDs retain the fixed **64 ASCII-character** contract and ordinal uniqueness.
- Material/profile names retain the fixed **128 Unicode-scalar** contract after
  trimming. Text limits bound identifiers/labels, not physical sizes.

## Physical cutting settings versus operational controls

The following are existing typed settings and approved cutting semantics, **not**
additional `OptimizationLimits` keys. Structural validation checks values and
compatibility now; shared accounting, allocation, preview, and reporting remain
later implementation work. Factory success is not a fresh-bar feasibility proof.
See [1D cutting logic](1d-cutting-logic.md) for authoritative worked examples.

| Setting | Physical/business consequence |
| --- | --- |
| Units | Display-unit changes preserve physical length. Exact internal values, not presentation metadata, determine equality and capacity. |
| Stock length | Determines the initial capacity of each standard bar. Longer stock can admit different arrangements; Phase 1 uses one compatible material/profile group and one stock length, with unlimited supply. No stock-length production default is invented. |
| Blade width | Models material removed by cutting; zero is supported. Increasing it can reduce feasible allocations and increase loss; there is no production blade-width default. |
| Start/end trims | Independent allowances reduce usable capacity before piece allocation and already include trimming kerf. Both default to zero; trims must not together exceed stock length. Increasing them leaves less usable material. |
| Kerf accounting | Actual-cut exact fits consume no additional kerf. Non-exact actual cuts normally require piece plus full blade width. Conservative accounting always charges full kerf for each piece, so a whole-remainder piece with positive kerf is infeasible. |
| Actual-cut boundary policy | Default `RequireFullKerf` requires all blade width to fit. `AllowPartialKerfAtStockEnd` permits overhang and charges only material removed at that boundary; it does not shrink the blade. Combining it with conservative accounting is rejected. |
| Minimum reusable length | A positive final remainder at least this long is reusable; a shorter positive remainder is scrap. Equality is reusable; zero is neither. Changing the threshold reclassifies leftover material, not the cut geometry itself. There is no production threshold default. |
| Objective | Default bars-first prefers fewer bars, then less discarded material; waste-first reverses those priorities and may use more bars. These are heuristic priorities, not optimality guarantees or changes to feasibility. |

Every eventual feasible plan must fulfill all demand and balance each bar:
`stock = start trim + end trim + pieces + accounted kerf + final remainder`.
Operational configuration must never weaken that rule, hide unallocated pieces,
or relabel an interrupted/incomplete search as successful.

## Verification

From the repository root, using the existing SDK and test tooling:

```sh
dotnet restore CuttingOptimizer.sln --locked-mode
dotnet test CuttingOptimizer.sln --configuration Release --no-restore --filter 'FullyQualifiedName~CuttingProblemFactoryTests|FullyQualifiedName~ExecutionLimitsTests|FullyQualifiedName~OptimizationLimitsConfigurationTests|FullyQualifiedName~WebHostSmokeTests'
dotnet build CuttingOptimizer.sln --configuration Release --no-restore
dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore
```

Tests cover defaults, custom lower/higher caps, safe quantity extremes, bounded
enumeration, immutable snapshots, runtime request rejection relative to custom
ceilings, configuration/environment overrides, partial defaults, strict startup
failure, reload stability, and the original Web shell smoke test. These are not
solver performance benchmarks or proof of future worker deadline enforcement.
