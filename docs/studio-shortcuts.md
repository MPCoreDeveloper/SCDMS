# Studio keyboard workflow

Studio is keyboard-first. The command palette and shortcuts use the same actions as the visible
buttons, so every command remains discoverable.

## Global shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+K`, `Ctrl+Shift+P`, `Ctrl+O`, `F1` | Open the command palette / Open Anything |
| `Ctrl+T` | New query tab |
| `Ctrl+S` | Save the current query |
| `Ctrl+PageDown` / `Ctrl+PageUp` | Next / previous query tab |
| `F5`, `Ctrl+Enter` (editor/parameters focused) | Run the current batch |
| `Esc` | Close the command palette or a dialog |

`Cmd` works in place of `Ctrl` on macOS.

## Command palette

The palette is dynamically rebuilt on every open from the current state:

- Run query / cancel execution
- New, rename, close, next and previous query tabs
- Save current query
- Focus SQL editor or parameters
- Toggle Safe Mode
- Show Objects, Saved Queries or Query History; refresh workspace
- Show the Data activity or return to the query workspace
- Show Capabilities, Backups, Database Accounts and the storage-layout conversion
- Export SQL Script and Import SQL Script (the SQL File dialog; see
  [sql-export-import.md](sql-export-import.md))
- Cycle theme
- Open the classic UI
- Switch to any other open connection, with its display target as the hint
- Open a table in the inspector, browse its data, or open a saved query/history entry in a new tab

Filtering is token-based: `show history` matches “Show Query History”. Use `↑`/`↓`, `Home`/`End`,
`Enter` and `Esc`.

## Scope

This workflow does not add CodeMirror/Monaco. See
[ADR-0002](adr/0002-editor-and-result-grid.md) for the deferred editor/grid dependency decision and
its revisit triggers.
