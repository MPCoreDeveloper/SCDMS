# ADR-0002: Editor and result-grid selection

- Status: Accepted for Release A; dependency selection deferred
- Date: 2026-12-03

## Context

The current textarea-plus-mirror editor cannot provide schema-aware completion, reliable
diagnostics, multi-cursor editing or accessible large-document editing. The result panel originally
rendered a complete HTML table and converted every value to a string.

SCDMS runs under a strict CSP with self-hosted assets and currently has no npm/bundler build stage.
The execution API and typed result model must remain independent of any editor/grid widget.

## Spike outcome

Release A keeps the existing CSP-safe editor/highlighter and the custom result grid:

- the editor is a small vanilla script (`sql-editor.js`, ~7 KB) with no worker, CDN or bundler
  requirement;
- the Studio grid now renders typed values and virtualizes above 120 rows, with a tested 150-row
  window/scrolling flow in Chromium, Firefox and WebKit;
- the Studio command palette and keyboard workflow add navigation without introducing a library;
- adding CodeMirror 6 or Monaco would require a new self-hosted bundle, worker/CSP configuration and
  a much larger asset budget before proving a user-visible advantage;
- adding a commercial or third-party grid would introduce a license and accessibility review before
  it beats the current virtualized table for the Release A result shape.

## Decision

Do **not** add CodeMirror, Monaco or a third-party grid for Release A. Continue with the custom editor
and virtualized grid, and revisit the dependency decision when one of these triggers is real:

1. schema-aware completion, signature help or diagnostics become a committed workflow;
2. multi-cursor, folding, bracket-pairing parity or 100 KB SQL editing becomes a user requirement;
3. large-result navigation needs pinned/frozen columns, grouping, column resizing/reordering or
   cell selection beyond the current table;
4. the 100,000-row / 100-column spike shows the custom grid cannot meet interaction budgets;
5. a self-hosted bundle can prove CSP/worker compatibility and asset budgets without a CDN.

The execution API, typed result model and export/spooling paths must not depend on the widget choice.
When triggered, add a superseding ADR with measured bundle, CSP, keyboard, mobile and license results.

## Consequences

- Release A stays dependency-light and offline/CSP-friendly.
- The custom editor remains intentionally limited; missing completion/diagnostics are not hidden.
- A future editor/grid migration is a UI-island change, not an execution-API change.
- The 100 KB SQL / 100-column / 100,000-row comparative benchmark is still required before selecting
  a third-party component.

