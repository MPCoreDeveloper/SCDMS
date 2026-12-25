namespace Scdms.Models;

/// <summary>
/// Object kinds the metadata route reports. The spelling matches SharpCoreDB's
/// <c>TableInfo.Type</c> and the protocol's <c>TableSchema.type</c> so nothing has to be re-mapped.
/// </summary>
public static class DatabaseObjectKinds
{
    public const string Table = "TABLE";

    public const string View = "VIEW";

    /// <summary>
    /// A stored procedure. Not a <c>TableInfo</c> type: procedures come from the engine's own
    /// registry (<c>IMetadataProvider.GetProcedures</c>, SharpCoreDB 2.3.11 / issue #658), so the
    /// catalog lists them beside tables and views.
    /// </summary>
    public const string Procedure = "PROCEDURE";

    /// <summary>
    /// A sequence. Not a <c>TableInfo</c> type: sequences come from the engine's own registry
    /// (<c>IMetadataProvider.GetSequences</c>, SharpCoreDB 2.3.17 / issue #874), so the catalog
    /// lists them beside tables, views and procedures.
    /// </summary>
    public const string Sequence = "SEQUENCE";
}

/// <summary>
/// Identity of one catalog object (a table or a view) as used by the object explorer and Open Anything.
/// </summary>
public sealed record class DatabaseObjectMetadata
{
    public required string Name { get; init; }

    public string Kind { get; init; } = DatabaseObjectKinds.Table;

    /// <summary>The schema the object lives in; <c>public</c> for an unqualified name (SharpCoreDB 2.3.17).</summary>
    public string Schema => QualifiedNames.Split(Name).Schema;

    /// <summary>The name within <see cref="Schema"/>.</summary>
    public string LocalName => QualifiedNames.Split(Name).LocalName;

    public bool IsView => string.Equals(Kind, DatabaseObjectKinds.View, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Describes explorer metadata for a selected table or view.
/// </summary>
public sealed record class TableMetadata
{
    public required string Name { get; init; }

    /// <summary><see cref="DatabaseObjectKinds.Table"/> or <see cref="DatabaseObjectKinds.View"/>.</summary>
    public string Kind { get; init; } = DatabaseObjectKinds.Table;

    /// <summary>The schema the table or view lives in; <c>public</c> when the name is unqualified (2.3.17).</summary>
    public string Schema => QualifiedNames.Split(Name).Schema;

    /// <summary>The name within <see cref="Schema"/>.</summary>
    public string LocalName => QualifiedNames.Split(Name).LocalName;

    public bool IsView => string.Equals(Kind, DatabaseObjectKinds.View, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The defining <c>SELECT</c> of a view. Only the embedded engine reports it; the gRPC
    /// <c>GetSchema</c> route exposes views but not their definition.
    /// </summary>
    public string? Definition { get; init; }

    /// <summary>
    /// <see langword="true"/> when the object is a view declared with <c>CREATE MATERIALIZED VIEW</c>.
    /// A declared flag, not a runtime promise: SharpCoreDB re-executes the definition on every query, so
    /// nothing is cached and there is no <c>REFRESH</c>. Reported by the embedded provider since 2.3.9
    /// (<c>ViewInfo.IsMaterialized</c>); the gRPC route does not carry it, so a server connection reports
    /// <see langword="false"/>.
    /// </summary>
    public bool IsMaterialized { get; init; }

    public IReadOnlyList<TableColumnMetadata> Columns { get; init; } = [];

    /// <summary>Primary-key columns in key order; empty when the table has no declared key.</summary>
    public IReadOnlyList<string> PrimaryKeyColumns { get; init; } = [];

    /// <summary>Unique constraints, each as its column names in declaration order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> UniqueConstraints { get; init; } = [];

    /// <summary>
    /// Stable row locator for a keyless table (the hidden <c>_rowid</c>), or <see langword="null"/>
    /// when the table has a declared primary key or no locator.
    /// </summary>
    public string? RowIdColumn { get; init; }

    public IReadOnlyList<string> Indexes { get; init; } = [];

    /// <summary>
    /// The declared index definitions behind <see cref="Indexes"/>: columns, engine index kind and
    /// uniqueness. SharpCoreDB persists these since 2.3.9 (and enforces a declared <c>UNIQUE</c> index on
    /// both storage layouts), so the list survives a reopen instead of describing the declaring session.
    /// Empty when the active route cannot report definitions (an older engine).
    /// </summary>
    public IReadOnlyList<TableIndexMetadata> IndexDefinitions { get; init; } = [];

    public IReadOnlyList<string> Triggers { get; init; } = [];

    /// <summary>
    /// Every constraint the engine publishes for this object: primary key, unique, NOT NULL,
    /// CHECK and FOREIGN KEY (with the referenced table/columns and its referential actions).
    /// </summary>
    public IReadOnlyList<TableConstraintMetadata> Constraints { get; init; } = [];

    /// <summary>
    /// CREATE statement for this object. For a table this is the engine's round-trip script when it
    /// provides one; for a view it is rebuilt from the view definition.
    /// </summary>
    public string Ddl { get; init; } = string.Empty;

    /// <summary>
    /// <see langword="true"/> when <see cref="Ddl"/> was reconstructed from partial metadata and must be
    /// reviewed before execution (an older engine, or a view whose definition is not exposed).
    /// </summary>
    public bool DdlIsApproximate { get; init; } = true;
}

/// <summary>
/// Describes column metadata for a selected table.
/// </summary>
public sealed record class TableColumnMetadata
{
    public required string Name { get; init; }

    public required string DataType { get; init; }

    public bool IsNullable { get; init; } = true;

    public bool IsHidden { get; init; }

    public bool IsPrimaryKey { get; init; }

    public bool IsUnique { get; init; }

    public bool IsAutoIncrement { get; init; }

    public string? DefaultValue { get; init; }

    public string? DefaultExpression { get; init; }

    /// <summary>
    /// <see langword="true"/> when the column is a computed column (<c>GENERATED ALWAYS AS (expr)</c>).
    /// SharpCoreDB 2.3.17 reports generation through <c>ColumnInfo</c>, <c>information_schema.columns</c>
    /// and the gRPC schema; on an older engine the studio falls back to the table's recorded CREATE TABLE
    /// text (<c>sqlite_master.sql</c>).
    /// </summary>
    public bool IsGenerated { get; init; }

    /// <summary>The generation expression between the parentheses; <see langword="null"/> for a plain column.</summary>
    public string? GenerationExpression { get; init; }

    /// <summary><c>STORED</c> or <c>VIRTUAL</c> as the column declared it; <see langword="null"/> when neither was written.</summary>
    public string? GeneratedStorage { get; init; }

    /// <summary>
    /// <see langword="true"/> when the column is an identity column (<c>GENERATED ALWAYS|BY DEFAULT AS
    /// IDENTITY</c>, or T-SQL <c>IDENTITY(seed, step)</c>) rather than a plain <c>AUTOINCREMENT</c> key.
    /// Reported by SharpCoreDB 2.3.17 (<c>ColumnInfo.IsIdentity</c> and the gRPC <c>ColumnMetadata</c>);
    /// an older engine reports <see langword="false"/> and the column stays a plain auto-increment key.
    /// </summary>
    public bool IsIdentity { get; init; }

    /// <summary><c>ALWAYS</c> or <c>BY DEFAULT</c> as the identity column declared it; <see langword="null"/> when the column is not an identity column.</summary>
    public string? IdentityGeneration { get; init; }

    /// <summary>The identity column's first value (<c>START WITH</c>); <see langword="null"/> when the column is not an identity column.</summary>
    public long? IdentityStart { get; init; }

    /// <summary>The identity column's increment (<c>INCREMENT BY</c>); <see langword="null"/> when the column is not an identity column.</summary>
    public long? IdentityIncrement { get; init; }
}

/// <summary>
/// One declared index as the engine reports it. <see cref="Type"/> keeps the engine's spelling
/// (<c>BTREE</c>, <c>HASH</c>, <c>VECTOR_HNSW</c>, …) instead of translating it.
/// </summary>
public sealed record class TableIndexMetadata
{
    public required string Name { get; init; }

    /// <summary>Indexed columns in declaration order.</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];

    /// <summary>Engine spelling of the index kind (empty when the route does not report one).</summary>
    public string Type { get; init; } = string.Empty;

    public bool IsUnique { get; init; }

    /// <summary>
    /// <see langword="true"/> for the primary-key index, which SharpCoreDB reports in the same view. The
    /// key itself is already described by <see cref="TableMetadata.PrimaryKeyColumns"/>.
    /// </summary>
    public bool IsPrimary { get; init; }
}

/// <summary>
/// One constraint of a table, in the SQL spelling SharpCoreDB reports. Foreign keys carry their
/// target columns and referential actions, CHECK constraints carry their expression.
/// </summary>
public sealed record class TableConstraintMetadata
{
    public required string Name { get; init; }

    /// <summary>SQL spelling of the kind: <c>PRIMARY KEY</c>, <c>UNIQUE</c>, <c>FOREIGN KEY</c>, <c>CHECK</c> or <c>NOT NULL</c>.</summary>
    public required string Kind { get; init; }

    public IReadOnlyList<string> Columns { get; init; } = [];

    public string? Expression { get; init; }

    public string? ReferencedTable { get; init; }

    public IReadOnlyList<string> ReferencedColumns { get; init; } = [];

    public string? ReferencedConstraint { get; init; }

    public string OnUpdate { get; init; } = "NO ACTION";

    public string OnDelete { get; init; } = "NO ACTION";

    /// <summary>
    /// <see langword="true"/> when <see cref="Name"/> was declared in the DDL (<c>CONSTRAINT name …</c>,
    /// SharpCoreDB 2.3.17, issue #874) rather than derived by the engine's deterministic naming scheme.
    /// Only a declared name belongs in a re-created DDL script.
    /// </summary>
    public bool IsDeclaredName { get; init; }
}

