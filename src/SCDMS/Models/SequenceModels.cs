namespace Scdms.Models;

/// <summary>
/// A sequence as the engine catalogs it (SharpCoreDB 2.3.17, issue #874). Both storage layouts
/// persist the definition <em>and</em> its current value, so a reopened database reports the same
/// sequence — and a schema export can write its <c>CREATE SEQUENCE</c> instead of losing it.
/// </summary>
public sealed record class SequenceMetadata
{
    /// <summary>
    /// Canonical flat name <c>NEXT VALUE FOR</c> accepts (<c>order_seq</c>, or <c>sales.seq</c> for a
    /// schema-qualified sequence).
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The schema part of <see cref="Name"/>; <c>public</c> for an unqualified sequence.</summary>
    public string Schema { get; init; } = "public";

    /// <summary>The name without its schema prefix (equal to <see cref="Name"/> when the schema is <c>public</c>).</summary>
    public string LocalName { get; init; } = string.Empty;

    public long StartWith { get; init; } = 1;

    public long IncrementBy { get; init; } = 1;

    /// <summary>
    /// The value last handed out, or <see langword="null"/> before the first <c>NEXT VALUE FOR</c>
    /// (the next call then returns <see cref="StartWith"/>).
    /// </summary>
    public long? CurrentValue { get; init; }
}
