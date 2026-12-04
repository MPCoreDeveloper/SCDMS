# Safe Mode

Safe Mode is enabled by default for every new local/server connection. It blocks SQL that can
silently destroy or rewrite large amounts of data and requires an explicit confirmation before the
statement reaches SharpCoreDB.

## What is blocked

| Category | Examples |
|---|---|
| Schema destruction | `DROP …`, `TRUNCATE …`, `ALTER …` |
| Unbounded DML | `UPDATE …` / `DELETE …` without a **top-level** `WHERE` |
| Unknown grammar | Any statement whose main keyword Safe Mode cannot classify |

Reads (`SELECT`, `WITH … SELECT`, `VALUES`, `EXPLAIN`, read-only `PRAGMA`) and normal writes
(`INSERT`, `CREATE`, targeted `UPDATE`/`DELETE`, transaction control) run without an extra prompt.

The classifier tokenizes only the top-level statement:

- strings and quoted identifiers are skipped;
- comments are skipped;
- `WHERE` inside a subquery or string does not make an unbounded update look safe;
- quoted text such as `'DROP TABLE x'` cannot spoof the classifier;
- a CTE is classified by its main DML keyword (for example `WITH … SELECT` vs `WITH … UPDATE`).

Unknown or unparseable statements are treated as destructive rather than silently allowed.

## Confirmation flows

### Studio

The execution API returns `409 Conflict` with:

```json
{
  "error": "Safe Mode blocked one or more destructive statements.",
  "safeMode": [
    {
      "statementIndex": 1,
      "sqlPreview": "DELETE FROM people;",
      "reason": "DELETE without a top-level WHERE clause can modify every row."
    }
  ]
}
```

Studio displays the findings in a confirmation dialog. Confirming re-sends the same request with
`confirmDestructive: true`; cancelling leaves the database untouched.

### Classic UI

A blocked query shows every finding in the Messages pane with an **“I understand — run anyway”**
button. That button posts `Query.ConfirmDestructive=true` for the same preserved SQL.

## Per-connection toggle

- `POST /api/connections/{id}/safe-mode` with `{ "enabled": false }` toggles the active connection.
- The classic Active Session panel has an Enable/Disable Safe Mode action.
- Studio shows a `Safe Mode: On/Off` button next to the connection picker.
- The setting is stored in the server-side `ViewerSessionState` and copied to recent connection
  profiles.
- The capability contract exposes `sql.safe-mode` plus `connection.safeMode`.

## Boundaries

Safe Mode is a guard against accidental edits, not an authorization boundary. A user can disable it
for their own session, and `confirmDestructive` is intentionally not a security bypass. Use:
- local read-only connections for hard local protection;
- server RBAC/JWT for authorization;
- Safe Mode for the “did I mean to update every row?” class of mistakes.
