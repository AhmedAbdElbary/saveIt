# UI design and settings preview

This specification accompanies the
[architecture decisions and roadmap](architecture-decisions-and-roadmap.md)
and [1D cutting logic](1d-cutting-logic.md). It records agreed UI requirements,
not an implemented screen.

## Required design system

Use [Carbon Design System](https://www.carbondesignsystem.com/) for the Web UI,
including configuration, job submission/status, results, and report actions.
Carbon is the shared reference for contributors and AI agents, not merely visual
inspiration for an unrelated component system.

Consult the official guidance before designing or implementing UI:

| Reference | Use |
| --- | --- |
| [Carbon home](https://www.carbondesignsystem.com/) | Current stable design-system documentation and entry points. |
| [Components](https://www.carbondesignsystem.com/building-blocks/core/components/overview/components) | Component selection and supported interaction patterns. |
| [Form guidelines](https://www.carbondesignsystem.com/building-blocks/core/components/form/guidelines) | Labels, helper text, input alignment, and validation presentation. |
| [2x Grid](https://www.carbondesignsystem.com/building-blocks/foundations/2x-grid/overview) | Responsive layout, spacing, and alignment. |
| [Accessibility](https://www.carbondesignsystem.com/building-blocks/foundations/accessibility/overview) | Keyboard interaction, meaningful text alternatives, contrast, and non-color cues. |

Use Carbon tokens, typography, spacing, color roles, component states, and icons
consistently. Follow stable guidance rather than adopting experimental future
designs by default. Keep labels and explanations in sentence case.

The application remains Blazor. The official
[`@carbon/react` documentation](https://www.carbondesignsystem.com/getting-started/developing/carbon-core/react)
describes React components, not drop-in Blazor components. Use native accessible
interactive-server Blazor/HTML controls with official `@carbon/styles`, tokens,
icons and locally bundled Sass output (QD-029). Verify licenses, maintenance
and accessibility; theme and wrapper details remain scoped to P1-22.

## Configuration screen: indicative 1D preview

Include one shared live annotated stock-bar preview on the configuration
settings screen. Focusing or changing a setting highlights the affected part
and presents a contextual explanation of that setting's effect on 1D cutting.
Every setting needs indicative feedback; not every setting changes geometry.

Show clearly labeled sample demand, separate from actual job demand and excluded
from portable settings exports. Sample lengths are illustrative, not chosen
production defaults. Make the active sample and units visible; do not silently
change the sample to make invalid settings appear feasible.

The preview should distinguish:

- Original stock and usable length.
- Start and end trimming.
- Produced pieces and separating cuts.
- Configured blade width versus accounted kerf loss.
- Scrap versus reusable remnant, including the threshold.
- Exact fit, blade overhang when enabled, and infeasible allocation.

The shared preview and explanation remain associated with the active setting.
Use Carbon's responsive grid to keep them readable alongside the form on wider
screens and in a clear reading order on narrower screens. Selecting a field by
keyboard must provide the same contextual feedback as pointer interaction.

### Required feedback by setting

| Setting | Indicative feedback |
| --- | --- |
| Units | Update labels and equivalent displayed quantities without changing physical lengths. Show unsupported precision as an error rather than rounding. |
| Stock length | Resize the stock/capacity representation and show whether the sample demand still fits. |
| Blade width | Highlight cut locations and accounted material loss; show zero kerf without implying that no separating cut is needed. |
| Kerf accounting mode | Explain the exact-fit exemption in actual-cut mode versus full per-piece reservation in conservative mode. |
| Actual-cut boundary policy | Demonstrate a near-end cut, showing full-kerf rejection or allowed blade overhang with the smaller material loss. Identify its actual-cut-only applicability. |
| Start trim | Highlight removed material at the start and the resulting usable length. State that the allowance already includes trimming kerf. |
| End trim | Highlight removed material at the end and the resulting usable length. State that the allowance already includes trimming kerf. |
| Minimum reusable length | Highlight the final remainder and its scrap/reusable classification; equality with the threshold is reusable. |
| Objective priority | Explain stock-first versus waste-first with a labeled worked comparison, rather than pretending a different optimum was calculated on every edit. |
| Search preferences and requested limits | Explain the search effort, stopping behavior, and server ceiling. Do not invent a direct geometric effect or guarantee that more search produces a better plan. |

For future settings, add an equivalent explanation and either a geometric
highlight or an explicit statement that the effect is non-geometric.

### Preview execution and validation

The preview is illustrative rule evaluation, not optimization. It must not
invoke the optimizer, submit a background optimization job, create an eligible
usage record, or claim feasibility for an actual job.

Use the same domain validation and accounting rules as the optimizer. Run the
Application evaluator on the server for hosted mode and locally for TA-040
standalone WASM. Render its geometry and explanations without duplicating cutting logic.
Keep sample demand and evaluation resource use bounded.

Update the preview after a valid edit without requiring a settings save or job
submission. For asynchronous updates, associate responses with their input
revision so an older response cannot overwrite a newer setting's preview.

Invalid input must show a field-associated error and an invalid/unavailable
preview state, not a plausible diagram computed from silent defaults. If showing
a previous valid illustration for context, label it clearly as stale and not
representative of the current invalid settings.

Reject conservative accounting paired with `AllowPartialKerfAtStockEnd`.
Explain the conflict and prevent saving; do not silently reset the policy or
change the accounting mode. A preview failure must be visible and must not be
presented as successful evaluation.

Use the 100 mm stock / 3 mm blade / 99 mm piece example from the
[logic specification](1d-cutting-logic.md) to demonstrate the two boundary
policies. Label the numbers as an example, not configuration defaults.

### Accessibility

Keep persistent field labels and helper text; tooltips alone are insufficient.
Do not rely only on color or hover to identify pieces, kerf, trims, scrap, or
remnants. Combine labels, a legend, boundaries/patterns, and relevant dimensions.

Provide a text summary of the diagram and material balance, including invalid
states, for screen readers. Associate validation errors and contextual
explanations with their fields. Preserve keyboard focus while updating the
preview and announce meaningful updates without overwhelming users.

Very narrow kerf segments may need a labeled callout or enlarged detail. Do not
misrepresent the stock scale; mark any enlarged detail as not to scale.

## Standalone browser workspace (#63)

At `/` and `/optimize`, keep the local-mode notice visible. Import and export
only portable settings, using browser limits. Actual demand uses separate
material, profile, identifiers, quantities and explicitly selected length units.
Lock inputs during search and keep Cancel available. Edits invalidate results;
reload discards state. Show raw termination, algorithm/version, evaluation
counts and no optimality claim. Print only validated plans, retaining interrupted
status. No server job, history, authoritative usage or PDF endpoint is involved.
Manual settings edits and successful imports clear previous stock-fit errors
without clearing demand or unrelated input errors. Show up to 50 bars per
screen page. For larger plans, prepare compact print text in batches and
enable printing only once all bars are ready, regardless of the visible page.

## Acceptance criteria

The internal UI gate is complete only when:

- The implementation follows Carbon guidance while retaining Blazor.
- Each configuration setting has the specified indicative feedback.
- Focus and changes update the associated explanation/highlight accessibly.
- Actual-cut exact fits, both boundary policies, conservative accounting, zero
  kerf, trimming, and remnant threshold boundaries match the shared domain rules.
- Invalid input and incompatible settings cannot appear as a valid current
  preview or be silently corrected.
- Sample previews remain separate from job demand, settings exports, optimizer
  execution, and authoritative usage records.
- Saved job results and PDFs remain based on their historical effective settings,
  regardless of later edits to the configuration screen.
- Job/result views and reports expose terminal outcomes and retained plans only
  after atomic finalization commits. Retained cancelled/timed-out plans preserve
  interrupted status; a persistence failure is not presented as durable finalization.
