namespace Scdms.Models;

/// <summary>
/// A stored procedure as the engine catalogs it (SharpCoreDB 2.3.11, issue #658). Both storage
/// layouts persist the same definition, so the metadata route can list and describe a procedure
/// without parsing DDL — and a procedure survives a reopen instead of describing one session.
/// </summary>
public sealed record class ProcedureMetadata
{
    public required string Name { get; init; }

    /// <summary>
    /// Declared parameters in declaration order; empty when the procedure takes none.
    /// </summary>
    public IReadOnlyList<ProcedureParameterMetadata> Parameters { get; init; } = [];

    /// <summary>
    /// SQL body between <c>BEGIN</c> and <c>END</c>, without either keyword — the engine's own text.
    /// </summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>
    /// The procedure rebuilt as a <c>CREATE PROCEDURE</c> statement from the engine's definition
    /// (name, declared parameters and body), so it can be opened in the editor as a script.
    /// </summary>
    public string Ddl { get; init; } = string.Empty;

    /// <summary>
    /// <see langword="true"/> when <see cref="Ddl"/> had to be reconstructed from partial metadata.
    /// A route that returns the whole definition reports <see langword="false"/>.
    /// </summary>
    public bool DdlIsApproximate { get; init; }
}

/// <summary>
/// One declared parameter of a stored procedure (issue #658), keeping the engine's spelling: the
/// name includes its <c>@</c> prefix and <see cref="Mode"/> is <c>IN</c>, <c>OUT</c> or <c>INOUT</c>.
/// </summary>
public sealed record class ProcedureParameterMetadata
{
    public required string Name { get; init; }

    /// <summary>The SQL type name as written in the DDL (<c>INTEGER</c>, <c>TEXT</c>, …).</summary>
    public string TypeName { get; init; } = string.Empty;

    /// <summary>Parameter direction: <c>IN</c>, <c>OUT</c> or <c>INOUT</c>.</summary>
    public string Mode { get; init; } = "IN";
}
