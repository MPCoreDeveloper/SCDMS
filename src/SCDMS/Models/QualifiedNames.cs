namespace Scdms.Models;

/// <summary>
/// Splits a canonical catalog name into schema and local name, matching SharpCoreDB 2.3.17's
/// <c>QualifiedName.Split</c> (issue #874): the first dot separates them and an unqualified name
/// lives in <c>public</c>.
/// </summary>
public static class QualifiedNames
{
    /// <summary>The schema an unqualified name belongs to.</summary>
    public const string DefaultSchema = "public";

    /// <summary>Splits a canonical name at its first dot.</summary>
    /// <param name="name">The canonical name (for example <c>sales.orders</c>).</param>
    /// <returns>The schema (<see cref="DefaultSchema"/> when unqualified) and the local name.</returns>
    public static (string Schema, string LocalName) Split(string? name)
    {
        string text = name ?? string.Empty;
        int dot = text.IndexOf('.');
        return dot > 0 && dot < text.Length - 1
            ? (text[..dot], text[(dot + 1)..])
            : (DefaultSchema, text);
    }
}
