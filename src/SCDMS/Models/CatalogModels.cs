namespace Scdms.Models;

/// <summary>Lightweight searchable object returned by Open Anything.</summary>
public sealed record class CatalogObjectInfo
{
    /// <summary><c>table</c>, <c>view</c>, <c>procedure</c> or <c>sequence</c>.</summary>
    public string Kind { get; init; } = "table";

    public required string Name { get; init; }

    /// <summary>The schema the object lives in; <c>public</c> when the name is unqualified (2.3.17).</summary>
    public string Schema => QualifiedNames.Split(Name).Schema;

    /// <summary>The name within <see cref="Schema"/>.</summary>
    public string LocalName => QualifiedNames.Split(Name).LocalName;

    public string? Detail { get; init; }
}

/// <summary>
/// Inspector payload for one sequence (SharpCoreDB 2.3.17, issue #874): declared start/increment,
/// the last handed-out value and its <c>CREATE SEQUENCE</c> script.
/// </summary>
public sealed record class CatalogSequenceDetails
{
    public required string Name { get; init; }

    public string Kind => DatabaseObjectKinds.Sequence;

    /// <summary>The schema the sequence lives in; <c>public</c> when the name is unqualified.</summary>
    public string Schema => QualifiedNames.Split(Name).Schema;

    /// <summary>The name within <see cref="Schema"/>.</summary>
    public string LocalName => QualifiedNames.Split(Name).LocalName;

    public long StartWith { get; init; } = 1;

    public long IncrementBy { get; init; } = 1;

    /// <summary>The value last handed out, or <see langword="null"/> before the first <c>NEXT VALUE FOR</c>.</summary>
    public long? CurrentValue { get; init; }

    public required string Ddl { get; init; }

    public bool DdlIsApproximate { get; init; }
}

/// <summary>
/// Inspector payload for one stored procedure (SharpCoreDB 2.3.11, issue #658): the declared
/// parameters, the engine's body and the rebuilt <c>CREATE PROCEDURE</c> script.
/// </summary>
public sealed record class CatalogProcedureDetails
{
    public required string Name { get; init; }

    public string Kind => DatabaseObjectKinds.Procedure;

    public IReadOnlyList<ProcedureParameterMetadata> Parameters { get; init; } = [];

    /// <summary>SQL body between <c>BEGIN</c> and <c>END</c>, without either keyword.</summary>
    public string Body { get; init; } = string.Empty;

    public required string Ddl { get; init; }

    public bool DdlIsApproximate { get; init; }
}

/// <summary>Inspector payload for one table or view.</summary>
public sealed record class CatalogTableDetails
{
    public required string Name { get; init; }

    /// <summary><see cref="DatabaseObjectKinds.Table"/> or <see cref="DatabaseObjectKinds.View"/>.</summary>
    public string Kind { get; init; } = DatabaseObjectKinds.Table;

    /// <summary>The schema the table or view lives in; <c>public</c> when the name is unqualified (2.3.17).</summary>
    public string Schema => QualifiedNames.Split(Name).Schema;

    /// <summary>The name within <see cref="Schema"/>.</summary>
    public string LocalName => QualifiedNames.Split(Name).LocalName;

    public bool IsView => string.Equals(Kind, DatabaseObjectKinds.View, StringComparison.OrdinalIgnoreCase);

    /// <summary>Defining <c>SELECT</c> of a view, when the active engine exposes it.</summary>
    public string? Definition { get; init; }

    /// <summary>
    /// Whether a view was declared <c>CREATE MATERIALIZED VIEW</c> (see
    /// <see cref="TableMetadata.IsMaterialized"/> — declared, not cached).
    /// </summary>
    public bool IsMaterialized { get; init; }

    public IReadOnlyList<CatalogColumnInfo> Columns { get; init; } = [];

    public IReadOnlyList<string> PrimaryKeyColumns { get; init; } = [];

    public IReadOnlyList<IReadOnlyList<string>> UniqueConstraints { get; init; } = [];

    public string? RowIdColumn { get; init; }

    public IReadOnlyList<string> Indexes { get; init; } = [];

    /// <summary>Declared index definitions (columns, kind, uniqueness) behind <see cref="Indexes"/>.</summary>
    public IReadOnlyList<TableIndexMetadata> IndexDefinitions { get; init; } = [];

    public IReadOnlyList<string> Triggers { get; init; } = [];

    /// <summary>Every constraint the engine publishes, including foreign keys and CHECK constraints.</summary>
    public IReadOnlyList<TableConstraintMetadata> Constraints { get; init; } = [];

    public required string Ddl { get; init; }

    public bool DdlIsApproximate { get; init; } = true;
}

public sealed record class CatalogColumnInfo
{
    public required string Name { get; init; }

    public required string DataType { get; init; }

    public bool IsNullable { get; init; }

    public bool IsHidden { get; init; }

    public bool IsPrimaryKey { get; init; }

    public bool IsUnique { get; init; }

    public bool IsAutoIncrement { get; init; }

    public string? DefaultValue { get; init; }

    public string? DefaultExpression { get; init; }

    public bool IsGenerated { get; init; }

    public string? GenerationExpression { get; init; }

    public string? GeneratedStorage { get; init; }

    /// <summary>Whether the column is a <c>GENERATED … AS IDENTITY</c> column (SharpCoreDB 2.3.17).</summary>
    public bool IsIdentity { get; init; }

    /// <summary><c>ALWAYS</c> or <c>BY DEFAULT</c> for an identity column.</summary>
    public string? IdentityGeneration { get; init; }

    public long? IdentityStart { get; init; }

    public long? IdentityIncrement { get; init; }
}
