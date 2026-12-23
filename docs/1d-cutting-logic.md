# 1D cutting logic

This document elaborates the
[architecture decisions and roadmap](architecture-decisions-and-roadmap.md).
It specifies intended behavior, not an implemented solver or final API schema.

## Quantities and usable stock

Convert declared mm/cm/m input units exactly into checked signed 64-bit
integers: 1,600 internal values equal 1 mm (one value is 0.000625 mm). An
individual length is bounded inclusively at 10 km. Reject values that do not
map exactly to this grid, values outside the range, and arithmetic overflow;
do not silently round. Piece lengths are positive, quantities are positive
integers, and kerf/trim/remnant-threshold values are non-negative.

`Length.InternalValue` is the stored physical value. `Length.DisplayUnit`
records its presentation unit and is excluded from physical equality.
`LengthUnit` derives from `MeasurementUnit`, which carries shared name and symbol
metadata. This does not introduce area/volume value types or unit catalogs.

For each stock bar, let:

- `S` be the original stock length.
- `Ts` and `Te` be start and end trim allowances.
- `U = S - Ts - Te` be usable stock before allocating pieces.
- `R` be the current remaining usable length, initially `U`.
- `P` be the next piece length.
- `K` be configured blade width.

Reject allowances exceeding stock length. Zero usable length cannot fulfill
positive demand. Trims already include trimming kerf: do not deduct that kerf a
second time. Each job contains one compatible material/profile group and one
stock length with unlimited supply.

## Configurable kerf boundary policy

There are two independent choices, subject to the compatibility rule below:

1. Kerf accounting mode: actual-cut or conservative kerf-per-piece.
2. Actual-cut boundary policy: `RequireFullKerf` or
   `AllowPartialKerfAtStockEnd`.

The boundary policy defaults to `RequireFullKerf`. It is a reusable user setting,
included in portable configuration and each job's effective-settings snapshot.

### Actual-cut accounting

First reject `P > R`. If `P == R`, the piece exactly matches the remainder:
charge zero kerf, perform no additional separating cut, and set `R` to zero,
regardless of boundary policy.

For `P < R`, a separating cut is needed:

| Policy | Feasibility rule | Kerf material consumed | New remainder |
| --- | --- | --- | --- |
| `RequireFullKerf` | Require `P + K <= R`. | `K` | `R - P - K` |
| `AllowPartialKerfAtStockEnd` | Require `P <= R`. Blade overhang is permitted. | `min(K, R - P)` | `R - P - min(K, R - P)` |

Under partial-kerf policy, a near-end cut may consume less stock than the blade
width because part of the blade extends beyond the stock end. The blade width
does not change. Record the material consumed separately from configured width.
With zero kerf, the accounting remains valid; a separating cut can still be
needed even though its modeled material loss is zero.

### Conservative kerf-per-piece accounting

For every piece, require `P + K <= R`, consume the full `K`, and set the remainder
to `R - P - K`. When `K > 0`, `P == R` is infeasible, not an allocation with a
negative remainder. Only actual-cut accounting has the no-additional-cut
exact-fit exemption.

`AllowPartialKerfAtStockEnd` with conservative accounting is an incompatible
configuration. Reject it explicitly in imports and job submissions, and identify
the conflict in the settings UI. Do not silently ignore the policy or switch
accounting modes. The UI must prevent saving that invalid combination.

### Configuration illustration and explanatory comment

The following is a partial, illustrative JSON shape, not a complete importable
configuration or the finalized serialization schema. Portable files remain
strict JSON; explanatory comments belong in code/documentation, not JSON exports.

```json
{
  "kerf": {
    "bladeWidth": 3,
    "accountingMode": "ActualCut",
    "actualCutBoundaryPolicy": "RequireFullKerf"
  }
}
```

In this illustration, lengths use the configuration's declared units. The
intended policy names and default are already agreed; for the approved portable
settings JSON v1 file contract and golden examples (`#21` / `TA-020`), see
[Portable settings JSON contract (v1)](portable-settings-contract.md).

An illustrative declaration captures the requested explanatory comment:

```csharp
public enum ActualCutBoundaryPolicy
{
    RequireFullKerf,

    // Permit blade overhang at the stock end; count only stock material removed.
    AllowPartialKerfAtStockEnd
}
```

This snippet is documentation, not evidence that the enum exists in application
code. The setting controls feasibility and accounting, not just visualization.

## Hand-worked kerf examples

All lengths in this table are millimeters. Start with `R = 100`, `K = 3`, and
no trimming. Evaluate each row independently.

| Accounting | Boundary policy | Piece | Feasible? | Kerf consumed | Remainder |
| --- | --- | --- | --- | --- | --- |
| Actual-cut | RequireFullKerf | 100 | Yes; no additional cut. | 0 | 0 |
| Actual-cut | RequireFullKerf | 97 | Yes. | 3 | 0 |
| Actual-cut | RequireFullKerf | 99 | No; a full kerf will not fit. | Not allocated | Not allocated |
| Actual-cut | AllowPartialKerfAtStockEnd | 100 | Yes; no additional cut. | 0 | 0 |
| Actual-cut | AllowPartialKerfAtStockEnd | 97 | Yes. | 3 | 0 |
| Actual-cut | AllowPartialKerfAtStockEnd | 99 | Yes; the blade extends beyond the end. | 1 | 0 |
| Conservative | RequireFullKerf | 100 | No; full kerf is still reserved. | Not allocated | Not allocated |
| Conservative | RequireFullKerf | 97 | Yes. | 3 | 0 |
| Conservative | RequireFullKerf | 99 | No. | Not allocated | Not allocated |
| Conservative | AllowPartialKerfAtStockEnd | Any | Invalid configuration. | Not allocated | Not allocated |

For an actual-cut sequence of 48 mm and 49 mm with full-kerf policy:
the first piece consumes 48 + 3 = 51 mm, leaving 49 mm; the second is an exact
fit and consumes no additional kerf. Pieces total 97 mm and kerf totals 3 mm.

For a 120 mm bar with 5 mm trim at each end, usable length is 110 mm. Pieces
of 50 mm and 54 mm with 3 mm full kerf each consume all usable stock:
`120 = 5 + 5 + 50 + 3 + 54 + 3`. No extra trimming kerf is charged.

These examples verify rules and accounting, not global solver optimality.

## Material accounting and remnants

For every allocated bar, require:

```text
original stock = start trim + end trim + produced pieces
                 + accounted kerf + final remainder
```

Let `M` be the minimum reusable remnant length. A positive final remainder
`R >= M` is a reusable remnant; a positive `R < M` is scrap. Equality is reusable.
A zero remainder is neither scrap nor an inventory item. If `M == 0`, every
positive remainder is reusable.

Total discarded material is accounted kerf plus trims plus scrap, summed over
all used bars. Report reusable remnants separately. Neither configuration nor
this classification introduces remnant inventory or reuse across jobs.

## Objectives and feasibility

Compare candidate plans lexicographically:

- Stock-first: `(stock bar count, discarded material)`.
- Waste-first: `(discarded material, stock bar count)`.

For example, with 100 mm stock, zero kerf/trims, a 10 mm remnant threshold, and
demand of 60 mm plus 35 mm:

| Candidate | Bars | Discarded | Reusable remnants |
| --- | --- | --- | --- |
| Both pieces on one bar | 1 | 5 mm | None |
| One piece on each of two bars | 2 | 0 mm | 40 mm and 65 mm |

Stock-first prefers the first candidate; waste-first prefers the second. This
illustrates objective ordering, not a promise that a heuristic always finds the
best candidate.

A feasible result fulfills every requested piece quantity, respects material
isolation, and satisfies all selected capacity/kerf/trim rules. An incomplete
allocation is not a feasible result. Timeout or cancellation can retain only a
fully validated feasible plan, with interrupted status and no optimality claim.

## Consistency across surfaces

Validation, optimization, sample-preview evaluation, result validation, and
reports must use the same domain rules, not independent kerf implementations.
Evaluate preview geometry from explicitly labeled sample demand without invoking
the optimizer or creating a job/usage record. Browser code renders the evaluation
and must not become a second cutting-rule authority.

In hosted mode, persist effective settings and versioned results. PDFs read those saved values;
changing a default or preview must not reinterpret a historical job.
Standalone WASM instead prints the validated in-memory plan with its effective
settings and termination reason. Never derive cut-sheet accounting from preview samples.
