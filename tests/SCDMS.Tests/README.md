# SCDMS tests

The test suite uses **xUnit.net v3** on Microsoft.Testing.Platform and targets .NET 11.

## Unit and integration tests

```bash
dotnet test tests/SCDMS.Tests/SCDMS.Tests.csproj
```

- `CsvImportBuilderTests`: CSV parsing, type inference, SQL literal/identifier escaping.
- `CapabilityContractBuilderTests`: capability states, target metadata and transaction gating reasons.
- `EngineVersionResolverTests`: engine-version precedence, build-metadata stripping and the `0.0.0`
  placeholder rejection that keeps the contract from reporting a versionless SharpCoreDB assembly.
- `CatalogServiceTests`: table search and inspector mapping for columns, indexes, triggers, DDL and the
  `table`/`view`/`procedure`/`sequence` kinds Open Anything reports, plus the sequence inspector
  (schema, start, increment, last value and `CREATE SEQUENCE`).
- `SqlParsingTests`: batch splitting (including a stored-procedure `BEGIN … END` body), comments/literals
  and parameter parsing.
- `SqlSafetyClassifierTests`: Safe Mode top-level keyword/WHERE classification, quoted text/comment
  spoofing and unknown-statement handling.
- `ExecutionCoordinatorTests`: real SharpCoreDB execution, cancellation, limits, Safe Mode and the skipped
  transaction canary for the upstream provider commit fix.
- `WorkspaceTests`: credential-free target keys, workspace visibility, saved-query slots and history
  redaction of bound parameter values.
- `ConnectionRegistryTests`: legacy session migration, multi-connection add/replace/activate/remove and
  credential-free descriptors with per-connection capabilities.
- `QueryExportServiceTests`: real SharpCoreDB CSV/JSON spooling, parameter binding, escaping, typed JSON,
  row limits and cleanup.
- `SqlExportDialectTests`: dialect quoting, type mapping, identity placement, literals, defaults and
  CHECK-expression re-quoting for ANSI, T-SQL, PostgreSQL and MySQL.
- `SqlScriptWriterTests`: CREATE TABLE/INDEX/VIEW/SEQUENCE and INSERT generation from metadata, dependency order,
  hidden-column filtering, SELECT ordering, generated columns (per-dialect computed-column syntax,
  skipped in the data SELECT and INSERTs), schema-qualified quoting, `CREATE SCHEMA`, declared
  constraint names and identity generation options (START WITH / INCREMENT BY per dialect).
  skipped in the data SELECT and INSERTs).
- `GeneratedColumnSqlTests`: scanning the recorded `CREATE TABLE` text (`sqlite_master.sql`) for
  `GENERATED ALWAYS AS (expr) [STORED|VIRTUAL]` and the short `AS (expr)` form, with quoted names,
  nested calls, string literals and table constraints ignored — the fallback for an engine older than
  2.3.17, which reports generation through `ColumnInfo` and the gRPC schema.
- `TableDesignerServiceTests`: DDL preview for columns/keys/constraints/indexes, fragment and identifier
  validation, generated-column rules (storage, no PK/AUTOINCREMENT/UNIQUE/DEFAULT/CHECK), identity
  options (ALWAYS/BY DEFAULT, start, increment, increment 0 rejected) and execution.
- `SqlScriptImportServiceTests`: real SharpCoreDB script imports (schema, data, index), stop-at-first-error
  reporting, Safe Mode confirmation, size/statement limits and read-only/no-session gating.
- `SqlDialectTests`: SharpCoreDB 2.3.16+ dialect profile + SQLite rowid mode mapping into the embedded
  options and provider connection string, with real engine probes (`rowid` on keyless tables, T-SQL `TOP`).
- `ConcurrencyModeTests`: SharpCoreDB 2.3.18–2.3.20 writer concurrency (`ConcurrencyMode.MultiWriter`) mapping into
  `DatabaseOptions.DatabaseConfig` and the provider connection string (typed `ConcurrencyMode`, 2.3.19), refusal on the
  single-file layout, capability `sql.multi-writer`, a real connect through the provider on the MVCC store
  (`mvcc.layout`, `mvcc.log`, reopen with the row) and the 2.3.20 layout guard (a single-writer directory refused as
  MultiWriter, data intact).
- `TableDataServiceTests`: bounded read-only previews, identifier validation/quoting, sort directions,
  limit clamping, `hasMore` semantics and explicit editing-unavailable metadata.
- `SchemaProbeTests`: SharpCoreDB 2.3.17 SQL contract for quoted identifiers, `LIMIT`/`OFFSET`, parameterized filters (`LIKE … ESCAPE`) and descending sorts.
- `ViewerSessionStateTests`: connection display semantics and password non-disclosure.
- `MetadataServiceTests`: the embedded metadata route against a real 2.3.17 database — constraints, foreign
  keys, the engine's round-trip `CREATE TABLE`, the `ddlIsApproximate` flag, engine-reported
  computed/identity columns (2.3.17, #874) with the recorded `CREATE TABLE` text as fallback for an older
  engine, sequences and declared constraint names, schemas (`GetSchemas`, schema-qualified objects in
  the object list, identity start/increment), declared index definitions and
  stored procedures with their parameters and `CREATE PROCEDURE` script (issue #658).
- `DatabaseBackupServiceTests`: the local backup route against the real engine (issue #660) — a backup opens
  with its password and carries the rows, an existing target is refused, a read-only session is refused, and
  a local restore is refused because a backup *is* a database.
- `DatabaseStorageConversionServiceTests`: directory ⇄ single-file conversion through the engine's logical
  copy, an existing target is refused, and server/read-only sessions are refused.
- `SharpCoreDbIntegrationTests`: real SharpCoreDB 2.3.17 directory database write/read/reopen cycle.

Server mode is verified against a running `ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.18` container with
[`tools/ServerProbe`](../../tools/ServerProbe/Program.cs) — 22 checks, including procedures, the 2.3.17
computed/identity/sequence metadata and the backup
surface; the metadata contract is unchanged through 2.3.20 (the version SCDMS pins) — and the recipe in
[`docs/container-and-aspire-guide.md`](../../docs/container-and-aspire-guide.md) — it needs Docker, so it is
not part of this suite.

## Mutation tests

Stryker.NET is pinned in the repository tool manifest and runs against the same xUnit v3 suite:

```bash
dotnet tool restore
cd tests/SCDMS.Tests
dotnet stryker --config-file stryker-config.json
```

The current phase-0 mutation scope is deliberately limited to product code covered by the first tests:

- `Services/CsvImportBuilder.cs`
- `Services/CapabilityContractBuilder.cs`
- `Services/CatalogService.cs`
- `Services/ConnectionRegistry.cs`
- `Services/ConnectionTargetKey.cs`
- `Services/ExportValueFormatter.cs`
- `Services/SqlParameterParser.cs`
- `Services/SqlStatementParser.cs`
- `Services/TableDataService.cs`
- `Services/WorkspaceVisibility.cs`
- `Models/DatabaseCapabilities.cs`
- `Models/ViewerSessionState.cs`

The measured baseline is 90.99%. CI fails below the 85% break threshold and uploads the HTML/JSON reports from `StrykerOutput/`. Expand the `mutate` list as test coverage grows; do not lower the threshold to accommodate untested production code.

`SqlSafetyClassifier` has dedicated branch and spoofing tests but is intentionally excluded from the mutation scope: its case-insensitive keyword set produces equivalent mutants and tokenizer-boundary mutants are better covered by deterministic tests than by noisy mutation runs.

Browser E2E tests live in [`../SCDMS.E2E`](../SCDMS.E2E/README.md) and run separately so the unit/integration matrix does not require browser binaries.
