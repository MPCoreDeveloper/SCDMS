# Architecture decision records

| ADR | Status | Decision |
|---|---|---|
| [0001](0001-razor-typescript-islands.md) | Accepted | Keep Razor Pages as host and add TypeScript interaction islands |
| [0002](0002-editor-and-result-grid.md) | Accepted for Release A | Keep the custom CSP-safe editor/grid; defer CodeMirror/Monaco until measured triggers |
| [0003](0003-asynchronous-query-execution.md) | Accepted | Run queries as asynchronous executions with streamed progress |
| [0004](0004-capability-contract.md) | Accepted | Gate every advanced feature through a runtime capability contract |
| [0005](0005-test-stack.md) | Accepted | xUnit v3, Stryker.NET and Playwright form the quality stack |
| [0006](0006-credential-vault.md) | Accepted | Generate database passwords and keep them in an OS-protected credential vault |

ADRs are changed by adding a superseding record; do not silently rewrite a previously accepted
decision.
