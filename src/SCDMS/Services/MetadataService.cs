using System.Globalization;
using System.Text;
using SharpCoreDB;
using SharpCoreDB.Client;
using SharpCoreDB.DataStructures;
using SharpCoreDB.Interfaces;
using SharpCoreDB.Services;
using Scdms.Models;
using Proto = SharpCoreDB.Server.Protocol;

namespace Scdms.Services;

/// <summary>
/// Loads schema metadata for the active SharpCoreDB web viewer session.
/// </summary>
public sealed class MetadataService(IViewerConnectionService connectionService, DatabaseFactory databaseFactory) : IMetadataService
{
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly DatabaseFactory _databaseFactory = databaseFactory;

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default)
    {
        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerTableNamesAsync(session, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalTableNamesAsync(session, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default)
    {
        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerObjectsAsync(session, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalObjectsAsync(session, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <inheritdoc />
    public async Task<TableMetadata?> GetTableMetadataAsync(string tableName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerTableMetadataAsync(session, tableName, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalTableMetadataAsync(session, tableName, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProcedureMetadata>> GetProceduresAsync(CancellationToken cancellationToken = default)
    {
        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerProceduresAsync(session, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalProceduresAsync(session, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <inheritdoc />
    public async Task<ProcedureMetadata?> GetProcedureAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(procedureName);

        IReadOnlyList<ProcedureMetadata> procedures = await GetProceduresAsync(cancellationToken).ConfigureAwait(false);
        return procedures.FirstOrDefault(procedure =>
            string.Equals(procedure.Name, procedureName, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SequenceMetadata>> GetSequencesAsync(CancellationToken cancellationToken = default)
    {
        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerSequencesAsync(session, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalSequencesAsync(session, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetSchemasAsync(CancellationToken cancellationToken = default)
    {
        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerSchemasAsync(session, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalSchemasAsync(session, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <summary>
    /// Reads the schemas from the embedded engine (SharpCoreDB 2.3.17, issue #874): <c>GetSchemas()</c>
    /// lists the built-ins plus every created and implied schema. An older engine answers nothing, so the
    /// schema parts of the tables and sequences fill the gap.
    /// </summary>
    private async Task<IReadOnlyList<string>> GetLocalSchemasAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        IEnumerable<string> implied = metadataProvider.GetTables().Select(static table => table.Schema)
            .Concat(metadataProvider.GetSequences().Select(static sequence => sequence.Schema));
        return NormalizeSchemas(metadataProvider.GetSchemas(), implied);
    }

    /// <summary>
    /// Reads the schemas over gRPC. <c>SchemaResponse.schemas</c> is always filled by a 2.3.17 server;
    /// an older server leaves it empty and the table names fill the gap.
    /// </summary>
    private async Task<IReadOnlyList<string>> GetServerSchemasAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(
                tableName: null,
                includeIndexes: false,
                includeConstraints: false,
                cancellationToken,
                includeCreateTableScript: false,
                includeProcedures: false,
                includeSequences: false)
            .ConfigureAwait(false);

        IEnumerable<string> implied = schema.Tables.Select(static table =>
            string.IsNullOrWhiteSpace(table.SchemaName)
                ? QualifiedNames.Split(table.Name).Schema
                : table.SchemaName);
        return NormalizeSchemas(schema.Schemas, implied);
    }

    private static IReadOnlyList<string> NormalizeSchemas(IEnumerable<string>? registered, IEnumerable<string> implied)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { QualifiedNames.DefaultSchema };
        if (registered is not null)
        {
            foreach (string name in registered)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name.Trim());
                }
            }
        }

        foreach (string name in implied)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name.Trim());
            }
        }

        return [.. names.OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Reads the sequences from the embedded engine's own catalog (SharpCoreDB 2.3.17, issue #874). Both
    /// storage layouts persist the definition and its current value, so a reopened database reports the
    /// same sequences.
    /// </summary>
    private async Task<IReadOnlyList<SequenceMetadata>> GetLocalSequencesAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        return [.. metadataProvider.GetSequences()
            .Where(static sequence => !string.IsNullOrWhiteSpace(sequence.Name))
            .OrderBy(static sequence => sequence.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static sequence => new SequenceMetadata
            {
                Name = sequence.Name,
                Schema = string.IsNullOrWhiteSpace(sequence.Schema) ? "public" : sequence.Schema,
                LocalName = string.IsNullOrWhiteSpace(sequence.LocalName) ? sequence.Name : sequence.LocalName,
                StartWith = sequence.StartWith,
                IncrementBy = sequence.IncrementBy,
                CurrentValue = sequence.CurrentValue
            })];
    }

    /// <summary>
    /// Reads the sequences over gRPC. <c>GetSchema</c> fills its sequences list only when the request
    /// asks for it (<c>include_sequences</c>, SharpCoreDB 2.3.17, issue #874).
    /// </summary>
    private async Task<IReadOnlyList<SequenceMetadata>> GetServerSequencesAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(
                tableName: null,
                includeIndexes: false,
                includeConstraints: false,
                cancellationToken,
                includeCreateTableScript: false,
                includeProcedures: false,
                includeSequences: true)
            .ConfigureAwait(false);

        return [.. schema.Sequences
            .Where(static sequence => !string.IsNullOrWhiteSpace(sequence.Name))
            .OrderBy(static sequence => sequence.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static sequence => new SequenceMetadata
            {
                Name = sequence.Name,
                Schema = string.IsNullOrWhiteSpace(sequence.Schema) ? "public" : sequence.Schema,
                LocalName = sequence.Name.Contains('.', StringComparison.Ordinal)
                    ? sequence.Name[(sequence.Name.IndexOf('.', StringComparison.Ordinal) + 1)..]
                    : sequence.Name,
                StartWith = sequence.StartWith,
                IncrementBy = sequence.IncrementBy,
                CurrentValue = sequence.HasCurrentValue ? sequence.CurrentValue : null
            })];
    }

    private async Task<IReadOnlyList<string>> GetLocalTableNamesAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        // Views are reported by GetTables() too (since SharpCoreDB 2.3.7, issue #570); the data grid
        // lists tables only, because a view has no key or row locator to edit rows by.
        return [.. metadataProvider.GetTables()
            .Where(static table => !IsViewType(table.Type))
            .Select(static table => table.Name)
            .OrderBy(static tableName => tableName, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<IReadOnlyList<DatabaseObjectMetadata>> GetLocalObjectsAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        IEnumerable<DatabaseObjectMetadata> tableAndViewObjects = metadataProvider.GetTables()
            .Select(static table => new DatabaseObjectMetadata
            {
                Name = table.Name,
                Kind = IsViewType(table.Type) ? DatabaseObjectKinds.View : DatabaseObjectKinds.Table
            });

        // Stored procedures are not tables: they come from the engine's own registry (2.3.11, #658),
        // which both storage layouts persist, so they are read from the same handle.
        IEnumerable<DatabaseObjectMetadata> procedureObjects = metadataProvider.GetProcedures()
            .Select(static procedure => new DatabaseObjectMetadata
            {
                Name = procedure.Name,
                Kind = DatabaseObjectKinds.Procedure
            });

        // Sequences joined the object list in SharpCoreDB 2.3.17 (issue #874): the explorer can list
        // them beside tables, views and procedures, and the inspector opens their CREATE SEQUENCE.
        IEnumerable<DatabaseObjectMetadata> sequenceObjects = metadataProvider.GetSequences()
            .Where(static sequence => !string.IsNullOrWhiteSpace(sequence.Name))
            .Select(static sequence => new DatabaseObjectMetadata
            {
                Name = sequence.Name,
                Kind = DatabaseObjectKinds.Sequence
            });

        return [.. tableAndViewObjects
            .Concat(procedureObjects)
            .Concat(sequenceObjects)
            .Distinct()
            .OrderBy(static item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static item => item.Kind, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Reads the stored procedures from the embedded engine's own registry (SharpCoreDB 2.3.11, issue
    /// #658). Both storage layouts persist the definition, so a reopened database reports the same
    /// procedures instead of only the session that declared them.
    /// </summary>
    private async Task<IReadOnlyList<ProcedureMetadata>> GetLocalProceduresAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        return [.. metadataProvider.GetProcedures()
            .Where(static procedure => !string.IsNullOrWhiteSpace(procedure.Name))
            .OrderBy(static procedure => procedure.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static procedure => BuildProcedure(
                procedure.Name,
                [.. procedure.Parameters.Select(static parameter => new ProcedureParameterMetadata
                {
                    Name = parameter.Name,
                    TypeName = parameter.TypeName,
                    Mode = FormatParameterMode(parameter.Mode)
                })],
                procedure.Body))];
    }

    /// <summary>
    /// Builds the credential-free procedure shape plus the <c>CREATE PROCEDURE</c> script rebuilt from
    /// the engine's own definition (name, declared parameters, body).
    /// </summary>
    private static ProcedureMetadata BuildProcedure(
        string name,
        IReadOnlyList<ProcedureParameterMetadata> parameters,
        string? body)
    {
        string text = (body ?? string.Empty).Trim();
        return new ProcedureMetadata
        {
            Name = name,
            Parameters = parameters,
            Body = text,
            Ddl = BuildProcedureDdl(name, parameters, text),
            DdlIsApproximate = false
        };
    }

    /// <summary>
    /// The engine declares parameters inline — <c>CREATE PROCEDURE name @p1 TYPE [MODE], … BEGIN … END</c>
    /// — so the script keeps that shape instead of inventing a parenthesised form.
    /// </summary>
    private static string BuildProcedureDdl(
        string name,
        IReadOnlyList<ProcedureParameterMetadata> parameters,
        string body)
    {
        var builder = new StringBuilder("CREATE PROCEDURE ").Append(name);
        if (parameters.Count > 0)
        {
            builder.Append(' ').AppendJoin(", ", parameters.Select(DescribeParameter));
        }

        builder.AppendLine();
        builder.AppendLine("BEGIN");
        if (body.Length > 0)
        {
            builder.AppendLine(body);
        }

        builder.Append("END;");
        return builder.ToString();
    }

    private static string DescribeParameter(ProcedureParameterMetadata parameter)
    {
        string declaration = string.Concat(parameter.Name, " ", parameter.TypeName);
        return string.Equals(parameter.Mode, "IN", StringComparison.OrdinalIgnoreCase)
            ? declaration
            : string.Concat(declaration, " ", parameter.Mode);
    }

    private static string FormatParameterMode(ParameterMode mode) => mode switch
    {
        ParameterMode.Out => "OUT",
        ParameterMode.InOut => "INOUT",
        _ => "IN"
    };

    /// <summary>The gRPC route reports the mode as <c>IN</c>/<c>OUT</c>/<c>INOUT</c> text.</summary>
    private static string NormalizeParameterMode(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ? "IN" : mode.Trim().ToUpperInvariant();

    private async Task<TableMetadata?> GetLocalTableMetadataAsync(ViewerSessionState session, string tableName, CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        // Since SharpCoreDB 2.3.7 GetTables() also reports views (issue #570), so this lookup is the
        // existence check for both object kinds; IDatabase.TryGetTable would reject a view outright.
        TableInfo? tableInfo = metadataProvider.GetTables()
            .FirstOrDefault(table => string.Equals(table.Name, tableName, StringComparison.OrdinalIgnoreCase));
        if (tableInfo is null)
        {
            return null;
        }

        bool isView = IsViewType(tableInfo.Type);
        ViewInfo? view = isView
            ? metadataProvider.GetViews().FirstOrDefault(candidate =>
                string.Equals(candidate.Name, tableInfo.Name, StringComparison.OrdinalIgnoreCase))
            : null;

        // Generated columns: SharpCoreDB 2.3.17 reports them on ColumnInfo (IsGenerated,
        // GenerationExpression, GeneratedStorage); an older engine reports none of that, so the recorded
        // CREATE TABLE text in sqlite_master — which both storage layouts keep current across ALTER TABLE —
        // stays the fallback.
        string? recordedCreateSql = ReadLocalCreateSql(database, tableInfo.Name);
        IReadOnlyDictionary<string, GeneratedColumnSpec> generatedColumns = GeneratedColumnSql.Parse(recordedCreateSql);
        var columns = metadataProvider.GetColumns(tableInfo.Name)
            .Select(column =>
            {
                generatedColumns.TryGetValue(column.Name, out GeneratedColumnSpec? generated);
                return new TableColumnMetadata
                {
                    Name = column.Name,
                    DataType = column.DataType,
                    IsNullable = column.IsNullable,
                    IsHidden = column.IsHidden,
                    IsPrimaryKey = column.IsPrimaryKey,
                    IsUnique = column.IsUnique,
                    IsAutoIncrement = column.IsAutoIncrement,
                    DefaultValue = FormatDefault(column.DefaultValue),
                    DefaultExpression = column.DefaultExpression,
                    IsGenerated = column.IsGenerated || generated is not null,
                    GenerationExpression = column.IsGenerated ? column.GenerationExpression : generated?.Expression,
                    GeneratedStorage = column.IsGenerated ? column.GeneratedStorage : generated?.Storage,
                    IsIdentity = column.IsIdentity,
                    IdentityGeneration = column.IdentityGeneration,
                    IdentityStart = column.IdentityStart,
                    IdentityIncrement = column.IdentityIncrement
                };
            })
            .ToArray();

        IReadOnlyList<string> primaryKeyColumns = tableInfo.PrimaryKeyColumns;
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints =
            tableInfo.UniqueConstraints is { } constraints
                ? [.. constraints.Select(static constraint => (IReadOnlyList<string>)[.. constraint])]
                : [];
        IReadOnlyList<TableConstraintMetadata> tableConstraints =
            MapConstraints(metadataProvider.GetConstraints(tableInfo.Name));

        var escapedTableName = tableInfo.Name.Replace("'", "''", StringComparison.Ordinal);
        var indexes = TryGetLocalObjectNames(database, $"SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='{escapedTableName}' ORDER BY name");
        var triggers = TryGetLocalObjectNames(database, $"SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name='{escapedTableName}' ORDER BY name");
        (string ddl, bool ddlIsApproximate) = ResolveLocalDdl(
            tableInfo,
            view,
            metadataProvider,
            columns,
            primaryKeyColumns,
            uniqueConstraints,
            tableConstraints,
            recordedCreateSql,
            columns.Any(static column => column.IsGenerated));

        // sqlite_master only describes the indexes it catalogues; SharpCoreDB persists the declared
        // definitions separately (2.3.9), so the name list is the union of both routes.
        IReadOnlyList<TableIndexMetadata> indexDefinitions = ReadLocalIndexDefinitions(database, tableInfo.Name);
        IReadOnlyList<string> indexNames = [.. indexes
            .Concat(indexDefinitions.Select(static definition => definition.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];

        return new TableMetadata
        {
            Name = tableInfo.Name,
            Kind = isView ? DatabaseObjectKinds.View : DatabaseObjectKinds.Table,
            Definition = view?.Definition,
            IsMaterialized = view?.IsMaterialized == true,
            Columns = columns,
            PrimaryKeyColumns = primaryKeyColumns,
            UniqueConstraints = uniqueConstraints,
            RowIdColumn = tableInfo.RowIdColumn,
            Indexes = indexNames,
            IndexDefinitions = indexDefinitions,
            Triggers = triggers,
            Constraints = tableConstraints,
            Ddl = ddl,
            DdlIsApproximate = ddlIsApproximate
        };
    }

    /// <summary>
    /// Prefers the engine's own round-trip <c>CREATE TABLE</c> script (SharpCoreDB 2.3.7+, issue #574),
    /// which preserves PK/UNIQUE/FK/CHECK/DEFAULT. Only when the engine has no script does SCDMS
    /// reconstruct one from the published metadata and mark it approximate.
    /// </summary>
    private static (string Ddl, bool IsApproximate) ResolveLocalDdl(
        TableInfo tableInfo,
        ViewInfo? view,
        IMetadataProvider metadataProvider,
        IReadOnlyList<TableColumnMetadata> columns,
        IReadOnlyList<string> primaryKeyColumns,
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints,
        IReadOnlyList<TableConstraintMetadata> constraints,
        string? recordedCreateSql,
        bool hasGeneratedColumns)
    {
        if (IsViewType(tableInfo.Type))
        {
            return BuildViewDdl(tableInfo.Name, view);
        }

        string? script = metadataProvider.GetCreateTableScript(tableInfo.Name);
        if (!string.IsNullOrWhiteSpace(script)
            && (!hasGeneratedColumns || ScriptCarriesGeneratedColumns(script!)))
        {
            // SharpCoreDB 2.3.17 keeps computed and identity clauses in the round-trip script, so the
            // engine's own script is the DDL again.
            return (script.Trim(), false);
        }

        if (hasGeneratedColumns && !string.IsNullOrWhiteSpace(recordedCreateSql))
        {
            // SharpCoreDB 2.3.16 and older dropped GENERATED ALWAYS AS clauses from the round-trip
            // script; the recorded CREATE TABLE text carries them and stays current across ALTER TABLE.
            return (recordedCreateSql!.Trim(), false);
        }

        return string.IsNullOrWhiteSpace(script)
            ? (BuildDdl(tableInfo.Name, columns, primaryKeyColumns, uniqueConstraints, constraints), true)
            : (script.Trim(), false);
    }

    /// <summary>
    /// SharpCoreDB 2.3.17 scripts a computed column as <c>GENERATED ALWAYS AS (expr)</c> (issue #874);
    /// 2.3.16 and older left the clause out, so on those the recorded statement stays the DDL.
    /// </summary>
    private static bool ScriptCarriesGeneratedColumns(string script) =>
        script.Contains("GENERATED ALWAYS AS", StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<string>> GetServerTableNamesAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // GetSchema is the server's own metadata contract (columns, keys, indexes, row locator); the
        // sqlite_master/PRAGMA scraping this method used before is gone since SharpCoreDB 2.3.3.
        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(tableName: null, includeIndexes: false, includeConstraints: false, cancellationToken)
            .ConfigureAwait(false);

        // Views are part of the schema since 2.3.7 (issue #570); the data grid keeps listing tables only.
        return [.. schema.Tables
            .Where(static table => !IsViewType(table.Type))
            .Select(static table => table.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<IReadOnlyList<DatabaseObjectMetadata>> GetServerObjectsAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(
                tableName: null,
                includeIndexes: false,
                includeConstraints: false,
                cancellationToken,
                // Procedures and sequences are opt-in on the request (2.3.11 / 2.3.17, issues #658 and
                // #874) because each list is a registry of its own on the server.
                includeCreateTableScript: false,
                includeProcedures: true,
                includeSequences: true)
            .ConfigureAwait(false);

        IEnumerable<DatabaseObjectMetadata> tableAndViewObjects = schema.Tables
            .Where(static table => !string.IsNullOrWhiteSpace(table.Name))
            .Select(static table => new DatabaseObjectMetadata
            {
                Name = table.Name,
                Kind = IsViewType(table.Type) ? DatabaseObjectKinds.View : DatabaseObjectKinds.Table
            });

        IEnumerable<DatabaseObjectMetadata> procedureObjects = schema.Procedures
            .Where(static procedure => !string.IsNullOrWhiteSpace(procedure.Name))
            .Select(static procedure => new DatabaseObjectMetadata
            {
                Name = procedure.Name,
                Kind = DatabaseObjectKinds.Procedure
            });

        IEnumerable<DatabaseObjectMetadata> sequenceObjects = schema.Sequences
            .Where(static sequence => !string.IsNullOrWhiteSpace(sequence.Name))
            .Select(static sequence => new DatabaseObjectMetadata
            {
                Name = sequence.Name,
                Kind = DatabaseObjectKinds.Sequence
            });

        return [.. tableAndViewObjects
            .Concat(procedureObjects)
            .Concat(sequenceObjects)
            .Distinct()
            .OrderBy(static item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static item => item.Kind, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Reads the stored procedures over gRPC. <c>GetSchema</c> fills its procedures list only when the
    /// request asks for it (SharpCoreDB 2.3.11, issue #658), so the metadata route opts in explicitly.
    /// </summary>
    private async Task<IReadOnlyList<ProcedureMetadata>> GetServerProceduresAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(
                tableName: null,
                includeIndexes: false,
                includeConstraints: false,
                cancellationToken,
                includeCreateTableScript: false,
                includeProcedures: true)
            .ConfigureAwait(false);

        return [.. schema.Procedures
            .Where(static procedure => !string.IsNullOrWhiteSpace(procedure.Name))
            .OrderBy(static procedure => procedure.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static procedure => BuildProcedure(
                procedure.Name,
                [.. procedure.Parameters.Select(static parameter => new ProcedureParameterMetadata
                {
                    Name = parameter.Name,
                    TypeName = parameter.TypeName,
                    Mode = NormalizeParameterMode(parameter.Mode)
                })],
                procedure.Body))];
    }

    private SharpCoreDB.Client.SharpCoreDBConnection CreateServerConnection(ViewerSessionState session) =>
        new(_connectionService.BuildServerConnectionString(session));

    private async Task<TableMetadata?> GetServerTableMetadataAsync(ViewerSessionState session, string tableName, CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(
                tableName,
                includeIndexes: true,
                includeConstraints: true,
                cancellationToken,
                // The server can script a table from its own model since 2.3.7 (issue #574); it is opt-in
                // because the script is built per table.
                includeCreateTableScript: true)
            .ConfigureAwait(false);

        Proto.TableSchema? table = schema.Tables.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, tableName, StringComparison.OrdinalIgnoreCase));
        if (table is null)
        {
            return null;
        }

        bool isView = IsViewType(table.Type);
        // SharpCoreDB 2.3.17 reports computed and identity columns on the gRPC ColumnMetadata
        // (is_generated/generation_expression/generated_storage, is_identity/identity_generation/
        // identity_start/identity_increment); an older server reports none of it, so the recorded
        // CREATE TABLE text (the same sqlite_master query as a local handle) stays the fallback.
        string? recordedCreateSql = isView
            ? null
            : await ReadServerCreateSqlAsync(connection, table.Name, cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, GeneratedColumnSpec> generatedColumns = GeneratedColumnSql.Parse(recordedCreateSql);
        IReadOnlyList<string> primaryKeyColumns = ReadConstraintColumns(table, Proto.ConstraintType.PrimaryKey);
        TableColumnMetadata[] columns = [.. table.Columns
            .OrderBy(static column => column.Ordinal)
            .Select(column =>
            {
                generatedColumns.TryGetValue(column.Name, out GeneratedColumnSpec? generated);
                return new TableColumnMetadata
                {
                    Name = column.Name,
                    DataType = ToSqlTypeName(column.Type),
                    IsNullable = column.Nullable,
                    IsPrimaryKey = primaryKeyColumns.Any(name =>
                        string.Equals(name, column.Name, StringComparison.OrdinalIgnoreCase)),
                    IsUnique = column.IsUnique,
                    IsAutoIncrement = column.IsAutoIncrement,
                    DefaultValue = FormatServerDefault(column),
                    DefaultExpression = NullIfWhiteSpace(column.DefaultExpression),
                    IsGenerated = column.IsGenerated || generated is not null,
                    GenerationExpression = column.IsGenerated
                        ? NullIfWhiteSpace(column.GenerationExpression)
                        : generated?.Expression,
                    GeneratedStorage = column.IsGenerated
                        ? NullIfWhiteSpace(column.GeneratedStorage)
                        : generated?.Storage,
                    IsIdentity = column.IsIdentity,
                    IdentityGeneration = column.IsIdentity ? NullIfWhiteSpace(column.IdentityGeneration) : null,
                    IdentityStart = column.IsIdentity && column.IdentityStart != 0 ? column.IdentityStart : null,
                    IdentityIncrement = column.IsIdentity && column.IdentityIncrement != 0 ? column.IdentityIncrement : null
                };
            })];

        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints = ReadUniqueConstraints(table, primaryKeyColumns);
        IReadOnlyList<TableConstraintMetadata> constraints = ReadConstraints(table);
        IReadOnlyList<string> indexes = [.. schema.Indexes
            .Where(index => string.Equals(index.TableName, table.Name, StringComparison.OrdinalIgnoreCase))
            .Select(static index => index.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
        IReadOnlyList<string> triggers = await ReadServerTriggerNamesAsync(connection, table.Name, cancellationToken)
            .ConfigureAwait(false);

        string ddl;
        bool ddlIsApproximate;
        bool hasGeneratedColumns = columns.Any(static column => column.IsGenerated);
        if (hasGeneratedColumns
            && !ScriptCarriesGeneratedColumns(table.CreateTableScript ?? string.Empty)
            && !string.IsNullOrWhiteSpace(recordedCreateSql))
        {
            // Server 2.3.16 and older dropped GENERATED ALWAYS AS clauses from create_table_script;
            // the recorded CREATE TABLE text carries them.
            ddl = recordedCreateSql!.Trim();
            ddlIsApproximate = false;
        }
        else if (!string.IsNullOrWhiteSpace(table.CreateTableScript))
        {
            ddl = table.CreateTableScript.Trim();
            ddlIsApproximate = false;
        }
        else if (isView)
        {
            // The gRPC route reports a view but not its defining SELECT, so SCDMS cannot script it.
            (ddl, ddlIsApproximate) = BuildViewDdl(table.Name, view: null);
        }
        else
        {
            (ddl, ddlIsApproximate) = (BuildDdl(table.Name, columns, primaryKeyColumns, uniqueConstraints, constraints), true);
        }

        return new TableMetadata
        {
            Name = table.Name,
            Kind = isView ? DatabaseObjectKinds.View : DatabaseObjectKinds.Table,
            Columns = columns,
            PrimaryKeyColumns = primaryKeyColumns,
            UniqueConstraints = uniqueConstraints,
            RowIdColumn = string.IsNullOrWhiteSpace(table.RowIdColumn) ? null : table.RowIdColumn,
            Indexes = indexes,
            IndexDefinitions = ReadServerIndexDefinitions(schema, table),
            Triggers = triggers,
            Constraints = constraints,
            Ddl = ddl,
            DdlIsApproximate = ddlIsApproximate
        };
    }

    private static IReadOnlyList<string> ReadConstraintColumns(Proto.TableSchema table, Proto.ConstraintType type) =>
        [.. table.Constraints
            .Where(constraint => constraint.Type == type)
            .SelectMany(static constraint => constraint.Columns)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static IReadOnlyList<IReadOnlyList<string>> ReadUniqueConstraints(
        Proto.TableSchema table,
        IReadOnlyList<string> primaryKeyColumns) =>
        [.. table.Constraints
            .Where(static constraint => constraint.Type == Proto.ConstraintType.Unique)
            .Select(static constraint => (IReadOnlyList<string>)[.. constraint.Columns])
            .Where(static constraint => constraint.Count > 1)
            .Where(constraint => !constraint.SequenceEqual(primaryKeyColumns, StringComparer.OrdinalIgnoreCase))];

    /// <summary>
    /// Maps the engine's constraint records (embedded provider, SharpCoreDB 2.3.7 issue #574) into the
    /// credential-free shape the inspector and MCP resources publish.
    /// </summary>
    private static IReadOnlyList<TableConstraintMetadata> MapConstraints(IReadOnlyList<ConstraintDescriptor> constraints) =>
        [.. constraints.Select(static constraint => new TableConstraintMetadata
        {
            Name = constraint.Name,
            Kind = constraint.SqlName,
            Columns = [.. constraint.Columns],
            Expression = string.IsNullOrWhiteSpace(constraint.Expression) ? null : constraint.Expression,
            ReferencedTable = string.IsNullOrWhiteSpace(constraint.ReferencedTable) ? null : constraint.ReferencedTable,
            ReferencedColumns = string.IsNullOrWhiteSpace(constraint.ReferencedColumn)
                ? []
                : [constraint.ReferencedColumn],
            ReferencedConstraint = string.IsNullOrWhiteSpace(constraint.ReferencedConstraint)
                ? null
                : constraint.ReferencedConstraint,
            OnUpdate = NormalizeReferentialAction(constraint.OnUpdate),
            OnDelete = NormalizeReferentialAction(constraint.OnDelete),
            IsDeclaredName = constraint.IsDeclaredName
        })];

    /// <summary>Maps the gRPC <c>GetSchema</c> constraint messages into the same shape.</summary>
    private static IReadOnlyList<TableConstraintMetadata> ReadConstraints(Proto.TableSchema table) =>
        [.. table.Constraints.Select(static constraint => new TableConstraintMetadata
        {
            Name = string.IsNullOrWhiteSpace(constraint.Name) ? ConstraintKindName(constraint.Type) : constraint.Name,
            Kind = ConstraintKindName(constraint.Type),
            Columns = [.. constraint.Columns.Where(static name => !string.IsNullOrWhiteSpace(name))],
            Expression = string.IsNullOrWhiteSpace(constraint.Expression) ? null : constraint.Expression,
            ReferencedTable = string.IsNullOrWhiteSpace(constraint.ReferencedTable) ? null : constraint.ReferencedTable,
            ReferencedColumns = [.. constraint.ReferencedColumns.Where(static name => !string.IsNullOrWhiteSpace(name))],
            ReferencedConstraint = string.IsNullOrWhiteSpace(constraint.ReferencedConstraint)
                ? null
                : constraint.ReferencedConstraint,
            OnUpdate = NormalizeReferentialAction(constraint.OnUpdate),
            OnDelete = NormalizeReferentialAction(constraint.OnDelete),
            IsDeclaredName = IsDeclaredServerConstraintName(string.IsNullOrWhiteSpace(constraint.Name)
                ? ConstraintKindName(constraint.Type)
                : constraint.Name)
        })];

    private static readonly string[] DeterministicConstraintPrefixes =
        ["PRIMARY_KEY:", "UNIQUE:", "NOT_NULL:", "CHECK:", "FOREIGN_KEY:"];

    /// <summary>
    /// The gRPC schema carries a constraint's name but not whether the DDL declared it (SharpCoreDB
    /// 2.3.17's proto has no declared-name flag). An unnamed constraint keeps a documented deterministic
    /// identifier (<c>PRIMARY_KEY:&lt;table&gt;</c>, <c>UNIQUE:&lt;table&gt;:&lt;cols&gt;</c>,
    /// <c>NOT_NULL:&lt;table&gt;:&lt;col&gt;</c>, <c>CHECK:&lt;table&gt;:&lt;n|col&gt;</c>,
    /// <c>FOREIGN_KEY:&lt;table&gt;:&lt;col&gt;:&lt;referenced table&gt;</c>), so anything else was declared.
    /// </summary>
    private static bool IsDeclaredServerConstraintName(string name) =>
        !DeterministicConstraintPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static string ConstraintKindName(Proto.ConstraintType type) => type switch
    {
        Proto.ConstraintType.PrimaryKey => "PRIMARY KEY",
        Proto.ConstraintType.Unique => "UNIQUE",
        Proto.ConstraintType.ForeignKey => "FOREIGN KEY",
        Proto.ConstraintType.Check => "CHECK",
        _ => "NOT NULL"
    };

    private static string NormalizeReferentialAction(string? action) =>
        string.IsNullOrWhiteSpace(action) ? "NO ACTION" : action.Trim().ToUpperInvariant();

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool IsViewType(string? objectType) =>
        string.Equals(objectType, DatabaseObjectKinds.View, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Rebuilds a view's CREATE statement from its definition. The embedded engine reports the
    /// defining <c>SELECT</c>; the gRPC route reports the view but not its definition, so that case
    /// stays explicitly approximate instead of inventing a script.
    /// </summary>
    private static (string Ddl, bool IsApproximate) BuildViewDdl(string viewName, ViewInfo? view)
    {
        if (view is null || string.IsNullOrWhiteSpace(view.Definition))
        {
            return (
                string.Concat(
                    "-- The active metadata route lists view ",
                    QuoteIdentifier(viewName),
                    " but does not expose its defining SELECT.\n",
                    "-- Recreate it from source control or the script that created it."),
                true);
        }

        string keyword = view.IsMaterialized ? "CREATE MATERIALIZED VIEW " : "CREATE VIEW ";
        return (
            string.Concat(keyword, QuoteIdentifier(viewName), " AS ", view.Definition.Trim().TrimEnd(';'), ";"),
            false);
    }

    /// <summary>Maps the protocol's column type to the SQL type name SCDMS displays and reconstructs.</summary>
    private static string ToSqlTypeName(Proto.DataType dataType) => dataType switch
    {
        Proto.DataType.Integer => "INTEGER",
        Proto.DataType.Long => "BIGINT",
        Proto.DataType.Real => "REAL",
        Proto.DataType.String => "TEXT",
        Proto.DataType.Blob => "BLOB",
        Proto.DataType.Boolean => "BOOLEAN",
        Proto.DataType.Datetime => "DATETIME",
        Proto.DataType.Guid => "GUID",
        Proto.DataType.Ulid => "ULID",
        Proto.DataType.Rowref => "ROWREF",
        Proto.DataType.Vector => "VECTOR",
        Proto.DataType.Decimal => "DECIMAL",
        _ => "TEXT"
    };

    /// <summary>
    /// Formats a declared literal default. An expression default (e.g. <c>CURRENT_TIMESTAMP</c>) is
    /// reported through <see cref="TableColumnMetadata.DefaultExpression"/> instead.
    /// </summary>
    private static string? FormatServerDefault(Proto.ColumnMetadata column)
    {
        if (!string.IsNullOrWhiteSpace(column.DefaultExpression) || column.DefaultValue is not { } value)
        {
            return null;
        }

        return value.ValueCase switch
        {
            Proto.ParameterValue.ValueOneofCase.IntValue => value.IntValue.ToString(CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.LongValue => value.LongValue.ToString(CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.DoubleValue => value.DoubleValue.ToString(CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.StringValue => value.StringValue,
            Proto.ParameterValue.ValueOneofCase.BoolValue => value.BoolValue ? "1" : "0",
            Proto.ParameterValue.ValueOneofCase.BytesValue => Convert.ToHexString(value.BytesValue.ToByteArray()),
            Proto.ParameterValue.ValueOneofCase.TimestampValue => value.TimestampValue
                .ToDateTimeOffset()
                .ToString("O", CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.GuidValue => value.GuidValue,
            Proto.ParameterValue.ValueOneofCase.UlidValue => value.UlidValue,
            _ => null
        };
    }

    /// <summary>
    /// Reads the recorded CREATE TABLE text (SQLite's <c>sqlite_master.sql</c>) for one local table.
    /// SharpCoreDB persists the statement as the caller wrote it and keeps it current across ALTER TABLE.
    /// </summary>
    private static string? ReadLocalCreateSql(IDatabase database, string tableName)
    {
        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);
        try
        {
            return database
                .ExecuteQuery($"SELECT sql FROM sqlite_master WHERE type='table' AND name='{escapedTableName}'", [])
                .SelectMany(static row => row.Values.Take(1))
                .Select(static value => value?.ToString())
                .FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
        }
        catch
        {
            // Best-effort: an engine without the recorded name/query keeps the metadata approximate.
            return null;
        }
    }

    /// <summary>Server counterpart of <see cref="ReadLocalCreateSql"/>: the same query over gRPC.</summary>
    private static async Task<string?> ReadServerCreateSqlAsync(
        SharpCoreDB.Client.SharpCoreDBConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);
        try
        {
            var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT sql FROM sqlite_master WHERE type='table' AND name='{escapedTableName}'";

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var value = reader.GetValue(0);
                if (value is not null and not DBNull
                    && Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } sql)
                {
                    return sql;
                }
            }
        }
        catch
        {
            // Best-effort: older servers or restricted logins may not expose the statement text.
        }

        return null;
    }

    /// <summary>
    /// Reads trigger names for one table. <c>GetSchema</c> does not carry triggers, and since
    /// SharpCoreDB 2.3.3 <c>sqlite_master</c> honours the projection and the <c>tbl_name</c> filter.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ReadServerTriggerNamesAsync(
        SharpCoreDB.Client.SharpCoreDBConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);
        var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name='{escapedTableName}'";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var names = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var value = reader.GetValue(0);
            if (value is not null and not DBNull
                && Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } name)
            {
                names.Add(name);
            }
        }

        return [.. names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
    }

    private static string? FormatDefault(object? value)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        return value switch
        {
            string text => text,
            DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
            bool boolean => boolean ? "1" : "0",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }

    /// <summary>
    /// Reconstructs a CREATE TABLE statement from live column, key and constraint metadata. It is only
    /// used when the engine cannot script the object itself (an older engine, or a view without a
    /// definition), so callers keep marking the result as approximate.
    /// </summary>
    private static string BuildDdl(
        string tableName,
        IReadOnlyList<TableColumnMetadata> columns,
        IReadOnlyList<string> primaryKeyColumns,
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints,
        IReadOnlyList<TableConstraintMetadata> constraints)
    {
        var builder = new StringBuilder();
        AppendDdlPreamble(builder, tableName);
        List<string> tableConstraints = BuildTableConstraints(primaryKeyColumns, uniqueConstraints, constraints);

        for (var index = 0; index < columns.Count; index++)
        {
            bool isLastColumn = index == columns.Count - 1 && tableConstraints.Count == 0;
            AppendColumnDefinition(builder, columns[index], primaryKeyColumns, isLastColumn);
        }

        AppendTableConstraints(builder, tableConstraints);
        builder.Append(");");
        return builder.ToString();
    }

    private static void AppendDdlPreamble(StringBuilder builder, string tableName)
    {
        builder.AppendLine("-- DDL reconstructed from live table metadata.");
        builder.AppendLine("-- Triggers and engine-specific options are not part of table metadata; review before executing.");
        builder.Append("CREATE TABLE ").Append(QuoteIdentifier(tableName)).AppendLine(" (");
    }

    private static List<string> BuildTableConstraints(
        IReadOnlyList<string> primaryKeyColumns,
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints,
        IReadOnlyList<TableConstraintMetadata> constraints)
    {
        var tableConstraints = new List<string>();
        if (primaryKeyColumns.Count > 1)
        {
            tableConstraints.Add($"PRIMARY KEY ({string.Join(", ", primaryKeyColumns.Select(QuoteIdentifier))})");
        }

        foreach (IReadOnlyList<string> constraint in uniqueConstraints)
        {
            if (constraint.Count > 1 && !constraint.SequenceEqual(primaryKeyColumns, StringComparer.OrdinalIgnoreCase))
            {
                tableConstraints.Add($"UNIQUE ({string.Join(", ", constraint.Select(QuoteIdentifier))})");
            }
        }

        // Foreign keys and CHECK constraints are table constraints here: the builder is a fallback and
        // does not know which column declared them, but the constraint itself is preserved verbatim.
        foreach (TableConstraintMetadata constraint in constraints)
        {
            if (string.Equals(constraint.Kind, "FOREIGN KEY", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(constraint.ReferencedTable))
            {
                tableConstraints.Add(BuildForeignKeyClause(constraint, constraint.ReferencedTable));
            }
            else if (string.Equals(constraint.Kind, "CHECK", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(constraint.Expression))
            {
                tableConstraints.Add($"CHECK ({constraint.Expression})");
            }
        }

        return tableConstraints;
    }

    private static string BuildForeignKeyClause(TableConstraintMetadata constraint, string referencedTable)
    {
        var builder = new StringBuilder("FOREIGN KEY");
        if (constraint.Columns.Count > 0)
        {
            builder.Append(" (").Append(string.Join(", ", constraint.Columns.Select(QuoteIdentifier))).Append(')');
        }

        builder.Append(" REFERENCES ").Append(QuoteIdentifier(referencedTable));
        if (constraint.ReferencedColumns.Count > 0)
        {
            builder.Append(" (").Append(string.Join(", ", constraint.ReferencedColumns.Select(QuoteIdentifier))).Append(')');
        }

        AppendReferentialAction(builder, "ON UPDATE", constraint.OnUpdate);
        AppendReferentialAction(builder, "ON DELETE", constraint.OnDelete);
        return builder.ToString();
    }

    private static void AppendReferentialAction(StringBuilder builder, string clause, string action)
    {
        if (!string.IsNullOrWhiteSpace(action)
            && !string.Equals(action, "NO ACTION", StringComparison.OrdinalIgnoreCase))
        {
            builder.Append(' ').Append(clause).Append(' ').Append(action.ToUpperInvariant());
        }
    }

    private static void AppendColumnDefinition(
        StringBuilder builder,
        TableColumnMetadata column,
        IReadOnlyList<string> primaryKeyColumns,
        bool isLastColumn)
    {
        builder.Append("    ").Append(QuoteIdentifier(column.Name)).Append(' ').Append(column.DataType.ToUpperInvariant());

        if (column.IsGenerated && !string.IsNullOrWhiteSpace(column.GenerationExpression))
        {
            // SharpCoreDB 2.3.17 spells a computed column GENERATED ALWAYS AS (expr) [STORED|VIRTUAL].
            builder.Append(" GENERATED ALWAYS AS (").Append(column.GenerationExpression).Append(')');
            if (!string.IsNullOrWhiteSpace(column.GeneratedStorage))
            {
                builder.Append(' ').Append(column.GeneratedStorage.Trim().ToUpperInvariant());
            }

            builder.AppendLine(isLastColumn ? string.Empty : ",");
            return;
        }

        if (primaryKeyColumns.Count == 1 && column.IsPrimaryKey)
        {
            builder.Append(" PRIMARY KEY");
        }

        if (column.IsIdentity)
        {
            // SharpCoreDB 2.3.17 spells an identity column GENERATED {ALWAYS|BY DEFAULT} AS IDENTITY
            // (START WITH n INCREMENT BY m), as the engine's own round-trip script does.
            builder.Append(" GENERATED ").Append(column.IdentityGeneration ?? "BY DEFAULT")
                .Append(" AS IDENTITY (START WITH ")
                .Append((column.IdentityStart ?? 1).ToString(CultureInfo.InvariantCulture))
                .Append(" INCREMENT BY ")
                .Append((column.IdentityIncrement ?? 1).ToString(CultureInfo.InvariantCulture))
                .Append(')');
        }
        else if (column.IsAutoIncrement)
        {
            builder.Append(column.IsPrimaryKey ? " AUTOINCREMENT" : " AUTO");
        }

        if (column.IsUnique && !column.IsPrimaryKey)
        {
            builder.Append(" UNIQUE");
        }

        if (!column.IsNullable)
        {
            builder.Append(" NOT NULL");
        }

        AppendDefaultClause(builder, column);
        builder.AppendLine(isLastColumn ? string.Empty : ",");
    }

    private static void AppendDefaultClause(StringBuilder builder, TableColumnMetadata column)
    {
        if (!string.IsNullOrWhiteSpace(column.DefaultExpression))
        {
            builder.Append(" DEFAULT ").Append(column.DefaultExpression);
        }
        else if (column.DefaultValue is not null)
        {
            builder.Append(" DEFAULT ").Append(FormatDefaultLiteral(column.DefaultValue, column.DataType));
        }
    }

    private static void AppendTableConstraints(StringBuilder builder, List<string> tableConstraints)
    {
        for (var index = 0; index < tableConstraints.Count; index++)
        {
            builder.Append("    ").Append(tableConstraints[index]);
            builder.AppendLine(index < tableConstraints.Count - 1 ? "," : string.Empty);
        }
    }

    private static string FormatDefaultLiteral(string value, string dataType)
    {
        ReadOnlySpan<char> normalized = dataType.AsSpan().Trim();
        bool isNumeric = normalized.StartsWith("INT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("BIGINT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("SMALLINT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("REAL", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("DOUBLE", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("FLOAT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("NUMERIC", StringComparison.OrdinalIgnoreCase);
        bool isBoolean = normalized.StartsWith("BOOL", StringComparison.OrdinalIgnoreCase);

        if (isNumeric || isBoolean)
        {
            return value;
        }

        return string.Concat("'", value.Replace("'", "''", StringComparison.Ordinal), "'");
    }

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");

    private async ValueTask<IDatabase> OpenLocalDatabaseAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (session.ConnectionMode != ViewerConnectionMode.Local)
            {
                throw new InvalidOperationException("The active session is not configured for local connection mode.");
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);

            var options = LocalDatabaseOptions.Create(session);
            return _databaseFactory.CreateWithOptions(session.LocalDatabasePath, session.Password, options);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> TryGetLocalObjectNames(IDatabase database, string sql)
    {
        try
        {
            return [.. database.ExecuteQuery(sql, [])
                .SelectMany(static row => row.Values.Take(1))
                .Select(static value => value?.ToString())
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value ?? string.Empty)];
        }
        catch
        {
            // Best-effort: object-name queries can be unsupported or throw for some
            // engine/object combinations; missing metadata degrades gracefully to empty.
            return [];
        }
    }

    /// <summary>
    /// Reads the declared index definitions from <c>information_schema.indexes</c>. The view has one row per
    /// index <b>column</b> (SharpCoreDB-specific columns: <c>index_name</c>, <c>column_name</c>,
    /// <c>index_type</c>, <c>is_unique</c>, <c>is_primary</c>), so the rows are grouped back into one entry
    /// per index. SharpCoreDB 2.3.9 persists these definitions on both storage layouts; an older engine has
    /// no such view, and then the list stays empty rather than guessed.
    /// </summary>
    private static IReadOnlyList<TableIndexMetadata> ReadLocalIndexDefinitions(IDatabase database, string tableName)
    {
        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);
        List<(string Name, string Column, string Type, bool IsUnique, bool IsPrimary)> rows = [];
        try
        {
            // The view emits one row per index column in declaration order (IndexCatalog.Describe); 2.3.16
            // split a composite index into rows where 2.3.15 reported one joined column list. No ORDER BY
            // column_name here: that would sort the columns alphabetically and lose the declared order of a
            // composite index (the export writes that order back into CREATE INDEX). Index ordering is
            // applied client-side below.
            foreach (var row in database.ExecuteQuery(
                "SELECT index_name, column_name, index_type, is_unique, is_primary FROM information_schema.indexes "
                + $"WHERE table_name = '{escapedTableName}'",
                []))
            {
                object?[] values = [.. row.Values];
                // SharpCoreDB 2.3.15 and older register a quoted CREATE INDEX token verbatim in directory
                // mode, so the view reports the name and each column with their quotes (`"ix_orders"`,
                // `"customer_id"`); 2.3.16 unquotes at creation (#778), and single-file mode and the gRPC
                // route always reported bare names. Unquote here anyway so every consumer — catalog,
                // designer, SQL export — sees one spelling on both engine lines.
                string name = SqlExportDialect.UnquoteReportedName(CellText(values, 0));
                if (name.Length == 0)
                {
                    continue;
                }

                rows.Add((
                    name,
                    CellText(values, 1),
                    CellText(values, 2),
                    IsYesCell(values, 3),
                    IsYesCell(values, 4)));
            }
        }
        catch
        {
            // Best-effort, exactly like the object-name lookups: no view (older engine) means no definitions.
            return [];
        }

        return [.. rows
            .GroupBy(static row => row.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static group => new TableIndexMetadata
            {
                Name = group.Key,
                // A composite index arrives as one row whose column_name is the joined column list.
                Columns = [.. group
                    .SelectMany(static row => row.Column.Split(
                        ',',
                        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .Select(static column => SqlExportDialect.UnquoteReportedName(column))
                    .Where(static column => column.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)],
                Type = group.First().Type,
                IsUnique = group.Any(static row => row.IsUnique),
                IsPrimary = group.Any(static row => row.IsPrimary)
            })
            .OrderBy(static index => index.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Maps the gRPC <c>GetSchema</c> index messages into the same definition shape.</summary>
    private static IReadOnlyList<TableIndexMetadata> ReadServerIndexDefinitions(
        Proto.SchemaResponse schema,
        Proto.TableSchema table) =>
        [.. schema.Indexes
            .Where(index => string.Equals(index.TableName, table.Name, StringComparison.OrdinalIgnoreCase))
            .Where(static index => !string.IsNullOrWhiteSpace(index.Name))
            .Select(static index => new TableIndexMetadata
            {
                Name = index.Name,
                Columns = [.. index.Columns.Where(static column => !string.IsNullOrWhiteSpace(column))],
                Type = index.Type.ToString(),
                IsUnique = index.IsUnique
            })
            .OrderBy(static index => index.Name, StringComparer.OrdinalIgnoreCase)];

    private static string CellText(object?[] values, int index) =>
        index < values.Length && values[index] is { } value ? value.ToString() ?? string.Empty : string.Empty;

    private static bool IsYesCell(object?[] values, int index) =>
        string.Equals(CellText(values, index), "YES", StringComparison.OrdinalIgnoreCase);
}
