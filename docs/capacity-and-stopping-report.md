# Capacity and stopping-budget measurement report (P1-31 / #34)

This report records reproducible boundary verification and actual observed measurements for the approved Phase 1 starting ceilings under [`TA-033`](ticket-assumptions-register.md).

> **Disclaimer:** These measurements describe a single local developer host run on the deterministic workloads listed below. They are **not** universal throughput guarantees, SLA commitments, memory-usage guarantees, hard-kill termination guarantees, or proofs of global optimality. Cooperative deadlines stop starting new search work when observed at checkpoints (`TA-009`).

## Environment and revision

| Field | Value |
| --- | --- |
| Base commit SHA (`develop`) | `57fe9dc107fc5ab2d9a190149dfe35a990df0db4` (originally branched from `3dd50bd7a804e15d1660d890a2dcfec37f2d67eb`) |
| Tested feature commit SHA | `c89134ac4fec0e15d3657085463195f52b4132af` (branch `feature/34-capacity-stopping-measurements`; all unit, architecture, and integration capacity suites re-run on this exact state) |
| Issue | [P1-31 / #34](https://github.com/AhmedAbdElbary/saveIt/issues/34) |
| Operating system | Microsoft Windows 11 Pro `10.0.26300` (64-bit) |
| CPU | Intel(R) Core(TM) i7-10750H @ 2.60 GHz (6 cores / 12 logical processors) |
| RAM | 49,020 MB (~47.9 GiB) |
| .NET SDK | `10.0.403` (pinned in `global.json`; runtime `10.0.14`) |
| Docker | Engine `29.9.3` (Testcontainers `postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5`) |
| Build configuration | `Release` (`--locked-mode` restore, 0 warnings, 0 errors) |

## Configured policies verified

| Policy surface | Approved default | Source |
| --- | --- | --- |
| `OptimizationLimits:MaximumDemandRows` | `1,000` rows | `DemandLimits.DefaultMaximumDemandRows` |
| `OptimizationLimits:MaximumExpandedPieces` | `10,000` expanded pieces | `DemandLimits.DefaultMaximumExpandedPieces` |
| `OptimizationLimits:MaximumCandidateEvaluations` | `1,000,000` evaluations | `ServerLimits.DefaultMaximumCandidateEvaluations` |
| `OptimizationLimits:MaximumExecutionTime` | `00:00:10` (10 seconds cooperative) | `ServerLimits.DefaultMaximumExecutionTime` |
| Fixed individual `Length` maximum | `10 km` (`16,000,000,000` internal units; 1,600/mm) | `LengthOperations.MaxInternalUnits` |
| HTTP request body / portable settings JSON | `1,048,576` bytes (`1 MiB`), `MaxJsonDepth = 32` | `ApiContractConstants.MaxRequestBodyBytes`, `PortableSettingsConstants` |
| Preview sample bounds | `20` rows / `32` expanded pieces (capped by stricter `ServerLimits`) | `PreviewLimits` |
| `JobExecutionPolicy` | `MaxAttempts = 3`, backoff `1s` / `5s`, lease `30s`, renewal `5s`, poll `1s`, validation/finalization budget `5s` | `JobExecutionPolicy` |
| Recovery batch bound | `25` jobs per pass (keyset paginated) | `JobRecoveryCoordinator.DefaultBatchSize` |
| `ReportRendering` (`TA-030`) | `MaxConcurrentRenders = 2`, `AcquireWaitTimeout = 2s`, `RenderTimeout = 10s`, `MaxPdfBytes = 26,214,400` (25 MiB), `Cache-Control: no-store` | `ReportRenderingOptions` |

## Actual observed measurements (`[Trait("Category", "Capacity")]` + integration)

| Workload | Key metrics observed |
| --- | --- |
| Unit full-cap (`1,000` rows × `10` = `10,000` expanded pieces, `1,000,000` eval budget, `10s` ceiling) | `createMs=5`, `solveMs=455`, `evaluationsUsed=1,000,000`, `termination=WorkBudgetExhausted`, `hasPlan=True`, `usedBars=10,000`, `discardedUnits=48,000,000`, `reusableUnits=90,432,000,000`, `allocatedBytes=126,443,000` (~120.6 MiB), `gc0=21`, `gc1=3`, `gc2=2` |
| Unit eval exhaustion (`40` rows × `3` = `120` expanded pieces, `WasteThenBars`, `1,000,000` eval budget) | `solveMs=1,311`, `evaluationsUsed=1,000,000`, `termination=WorkBudgetExhausted`, `usedBars=29`, `discardedUnits=556,800`, `allocatedBytes=283,295,560` (~270.2 MiB), `gc0=46`, `gc1=2`, `gc2=1` |
| Integration full-cap (`POST /api/v1/jobs` + real PG 18 + `DurableJobWorker`, `1,000` rows × `10`) | `payloadBytes=48,298`, `submitMs=125`, `endToEndMs=2,124`, `status=Succeeded`, `committedReason=WorkBudgetExhausted`, `rawReason=WorkBudgetExhausted`, `hasPlan=True`, `workingSetBeforeBytes=234,696,704` (~223.8 MiB), `workingSetAfterBytes=277,188,608` (~264.3 MiB), `gc0=29`, `gc1=8`, `gc2=2` |
| Active cancellation checkpoint (`POST /api/v1/jobs/{id}/cancel` during blocked solve) | `cancelToTerminalMs=5,096` (observed on the approved 5-second `LeaseRenewalInterval` renewal tick; committed `Cancelled`, `IsUsageEligible=true`) |
| SkiaSharp PDF multi-bar (`50` bars × `10` = `500` pieces, `PdfPig` verified) | `renderMs=451`, `pdfBytes=392,082` (~382.9 KiB), `pages=53`, `allocatedBytes=5,770,704` (~5.5 MiB) |
| HTTP PDF endpoint — small saved job (`GET /api/v1/jobs/{id}/report.pdf` through PG 18) | `httpSmallPdfMs=249`, `httpSmallPdfBytes=195,843` (~191.3 KiB), `httpSmallPdfPages=2`, `Cache-Control: no-store` |
| HTTP PDF endpoint — persisted 50-bar/500-piece job (`GET /api/v1/jobs/{id}/report.pdf` through PG 18, `PdfPig` verified) | `httpLargePdfMs=300`, `httpLargePdfBytes=392,082` (~382.9 KiB), `httpLargePdfPages=53`, `Cache-Control: no-store` |
| Portable settings exact `1 MiB` (`1,048,576` B) import/export | `importMs=17`, `importAllocatedBytes=48,696` (~47.6 KiB), `exportMs=1`, `exportBytes=316` |

## Invariant verification summary (`TA-033`)

Automated assertions are intentionally **deterministic / invariant-only** (no brittle wall-clock or memory-threshold CI failures):

- **Exact caps & overrides:** `1,000` rows / `10,000` expanded pieces accepted; `1,001` / `10,001` rejected before expansion; custom stricter and higher `OptimizationLimits` ceilings enforced at exact and `+1`.
- **10 km length boundary:** `16,000,000,000` internal units accepted (including partial-kerf overhang without overflow); `16,000,000,001` (`10000000.000625 mm`) rejected.
- **1 MiB payloads & depth:** `POST /api/v1/jobs` and `PortableSettingsJsonSerializer` accept exact `1,048,576` bytes and reject `1,048,577` bytes (`413 payload_too_large` / `payload_too_large`); `MaxJsonDepth = 32` parses depth while `33` is rejected as `invalid_json`.
- **Evaluation counting & precedence (`TA-009`):** `BoundedLocalSearch1D` v`1.0.0`, `EvaluationsUsed <= WorkBudget`, `OptimalityProven == false`, deterministic repeat counts/totals, and fake-clock checkpoint precedence `Cancelled > TimedOut > WorkBudgetExhausted`.
- **Truthful stopping & finalization (`TA-017`):** No-plan exhaustion/timeout/cancellation remain distinct from retained validated incumbents; material balance and full demand fulfillment hold on retained plans; `JobAttemptExecutor` enforces the separate `5s` `ValidationFinalizationBudget` via injected `TimeProvider` and commits `ValidationBudgetExhausted` on expiry.
- **Single active solver & bounded recovery:** `DurableJobWorker` ran 3 queued jobs with `MaxObservedConcurrency == 1`; `JobRecoveryCoordinator` processed exactly `25` of `30` expired leases on pass 1 and the remaining `5` on pass 2.
- **Preview & PDF bounds (`TA-030`):** `POST /api/v1/preview` enforces `20` rows / `32` expanded pieces and stricter `ServerLimits`; `GET /api/v1/jobs/{id}/report.pdf` returns `503 report_renderer_busy` when concurrency slots are exhausted, `504 report_render_timeout` on render timeout, and `Cache-Control: no-store` on success.
- **Architecture boundaries (`TA-003`):** 0 `src/` files changed, 0 `.csproj` or NuGet changes; all 10 `ArchitectureTests` passed.

## Repeatable commands

Default CI (`build-and-test` in `.github/workflows/ci.yml`) excludes both browser and heavy capacity measurements via `--filter "Category!=Browser&Category!=Capacity"`:

```powershell
dotnet restore CuttingOptimizer.sln --locked-mode
dotnet build CuttingOptimizer.sln --configuration Release --no-restore
dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore --filter "Category!=Browser&Category!=Capacity" --verbosity minimal
dotnet test tests/CuttingOptimizer.ArchitectureTests/CuttingOptimizer.ArchitectureTests.csproj --configuration Release --no-build --no-restore --verbosity normal
dotnet test tests/CuttingOptimizer.UnitTests/CuttingOptimizer.UnitTests.csproj --configuration Release --no-build --no-restore --filter FullyQualifiedName~CapacityAndStoppingBudgetTests --logger "console;verbosity=detailed"
dotnet test tests/CuttingOptimizer.IntegrationTests/CuttingOptimizer.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~CapacityAndStoppingIntegrationTests|Category=Capacity" --logger "console;verbosity=detailed"
```

## Results recorded for this run

- `CuttingOptimizer.ArchitectureTests`: **10 passed, 0 failed, 0 skipped** (`4.30 s`, run on `c89134a`).
- `CapacityAndStoppingBudgetTests` (UnitTests, includes 2 `Category=Capacity` tests): **8 passed, 0 failed, 0 skipped** (`3.79 s`, run on `c89134a`).
- `CapacityAndStoppingIntegrationTests` + `Category=Capacity` (IntegrationTests, real PG 18 Testcontainers + `PdfPig`): **10 passed, 0 failed, 0 skipped** (`32.07 s`, run on `c89134a`).
- **Known gaps:** `Category=Capacity` is excluded from default PR CI (`build-and-test` runs `--filter "Category!=Browser&Category!=Capacity"`). Consequently, Linux (`ubuntu-24.04`) `Category=Capacity` timings remain manual/unexecuted until run explicitly on Linux. Hosted PR CI still executes the non-capacity tests (including `libSkiaSharp.so` rendering in non-capacity integration tests). No additional throughput/memory CI thresholds were added (`TA-033`).
