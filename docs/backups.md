# Backups and restore

SCDMS exposes the backup surface SharpCoreDB 2.3.11 published: the **embedded** API
(`DatabaseFactory.CreateBackup`, issue [#660](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/660))
and the **typed client wrapper** over the server's backup RPCs
(`ListBackupsAsync` / `StartBackupAsync` / `RestoreBackupAsync`, issue
[#659](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/659)). Both reuse the connection's own
credentials — SCDMS never grows a second transport, and it never keeps a password after the call.

Open the dialog from the Studio header (**Backups**) or call the same endpoints directly.

## The two routes are deliberately different

| | Local connection | Server connection |
|---|---|---|
| Where the backup lives | a new database in SCDMS's own folder | on the server, wherever it stores backups |
| What you choose | target path (optional), target password (optional), mode | kind (`full`/`incremental`/`differential`) and a delta base |
| Restore | **not offered** — a local backup *is* a database, so using it means connecting to it | offered, destructive, validated by the server |
| Permission | the connection's own read/write flag | the backup RPCs are **administrator-only** |

A local restore would mean swapping files under a live handle. SCDMS does not do that: it produces a
complete database instead and points you at it. That is the honest local story and it is why
`canRestore` stays `false` for `source: "local"`.

## Local backups

```
POST /api/database/backups
{ "targetPath": "C:\\data\\copy.scdb", "targetPassword": "…", "mode": "logicalCopy" }
```

- **`mode: "logicalCopy"`** (default) replays the schema as DDL and the rows as SQL. The output is a
  portable, constraint-checked database that carries CHECK constraints, indexes, views, procedures and
  the user store, and may use a different master password **and** a different storage layout.
- **`mode: "snapshot"`** copies a `*.scdb` file verbatim under an exclusive handle. It is refused while
  another handle has the database open, and it is refused for the directory layout — a torn copy is
  never produced.
- **`targetPath` omitted** puts the backup in
  `<data root>/Backups/<database>/<database>-<yyyyMMdd-HHmmss>.scdb` (a single-file database), with a
  numeric suffix if two backups share a timestamp.
- **`targetPassword` omitted** reuses the connection's password, so the backup opens exactly like the
  database it copied.
- An existing target is **refused** and nothing is modified; the engine deletes a partial target when a
  copy fails half-way.

`GET /api/database/backups` lists the `.scdb` files and directory databases in that folder with their
size and creation time.

## Server backups

```
GET  /api/database/backups
POST /api/database/backups                     { "kind": "full" | "incremental" | "differential", "baseId": "…" }
POST /api/database/backups/{id}/restore        { "confirmDestructive": true }
```

- `full` is the base every delta is measured against. An `incremental` defaults to the newest backup
  when `baseId` is empty; a `differential` **requires** a full base and is refused locally with an
  `ArgumentException` instead of paying a round trip that is guaranteed to fail.
- `restore` is destructive: it replaces the database's files. The server validates the restored
  database and **rolls the restore back** when validation fails, and SCDMS reports both facts verbatim
  (`validated`, `rolledBack`) — a rolled-back restore is reported as *not* successful, because the live
  database is unchanged.
- A `writer`/`reader` account gets the server's permission error as the list's `unavailableReason`
  (the dialog still opens and explains it) rather than a blank list.
- While a server backup is taken, the server keeps the files; SCDMS only reports the descriptor
  (`id`, `kind`, `createdUtc`, `sizeBytes`, `path`, `baseId`).

Restore requires `confirmDestructive: true`; without it SCDMS answers `409` with the reason. The Studio
asks for confirmation in the dialog, and Safe Mode is not consulted because this is not a statement.
Both endpoints also answer `409` while a transaction is open: a copy made from another handle would not
see that transaction's writes, and a restore would discard them.

## What the MCP server offers

| Tool | Behaviour |
|---|---|
| `list_backups` | lists the active connection's backups plus `canCreate`/`canRestore` |
| `create_backup` | local (`targetPath`, `targetPassword`, `mode`) or server (`kind`, `baseId`); never modifies the live database |
| `restore_backup` | server only, requires `confirmDestructive`, refused while the MCP server is read-only |

The `scdms://database/backups` resource carries the same payload as `GET /api/database/backups`.

## Capability contract

`admin.backup` is `Available` on both routes:

- **engine** — `Available` (2.3.11 ships both APIs).
- **studio** — `Available`, except on a read-only local connection, where SCDMS refuses to write a
  backup next to the database and says so.

## Verifying a deployment

Verified against `ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.18` (2026-12-24); the backup surface is unchanged through 2.3.20 (the image SCDMS pins):

- **Local:** `tests/SCDMS.Tests/DatabaseBackupServiceTests` runs the real engine — a logical copy opens
  with its password and carries the rows, an existing target and a read-only session are refused — and
  `tests/SCDMS.E2E` takes a backup from the Studio dialog and checks the file on disk.
- **Server:** `tools/ServerProbe` (22 checks) lists backups, creates a full one, asserts the
  client-side differential rule and restores a backup that brings a dropped table back. The real facts
  came back through SCDMS's own endpoints as well: `source=server`, `canRestore=true`,
  `validated=true`, `rolledBack=false`, `bytesRestored` and `restoredPath` from the server, with the
  studio session still working afterwards.
- **Restore and long-lived connections:** a server restore unregisters and re-registers the database
  instance, so the gRPC session that issued it dies with the old one and an RPC over that connection
  answers `Unknown` even though the files were replaced. SCDMS opens a connection per call, which is why
  its restore reports the server's facts; the probe restores over a dedicated connection and reads the
  result back through a fresh one for the same reason.
- **Open transactions:** both endpoints refuse while a transaction is active (`409`), because a copy made
  from another handle would not see the transaction's writes and a restore would discard them.

## Deliberately out of scope

Retention, scheduling and delta pruning stay server-side: a library has no daemon to schedule in, and
SCDMS does not invent one. Backing up before a risky maintenance action is a manual, explicit step —
`docs/safe-mode.md` and `docs/data-preview.md` describe the write gates around it.
