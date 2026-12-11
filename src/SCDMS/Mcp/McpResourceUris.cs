namespace Scdms.Mcp;

/// <summary>
/// Canonical resource URIs advertised by the SCDMS MCP server. They use a private <c>scdms://</c> scheme
/// (an MCP resource identifier, not a filesystem path), hence the per-constant suppression of Sonar's
/// hardcoded-path rule.
/// </summary>
public static class McpResourceUris
{
    public const string Connection = "scdms://connection"; // NOSONAR(S1075): MCP resource identifier
    public const string Accounts = "scdms://database/accounts"; // NOSONAR(S1075): MCP resource identifier
    public const string Backups = "scdms://database/backups"; // NOSONAR(S1075): MCP resource identifier
    public const string Schema = "scdms://schema"; // NOSONAR(S1075): MCP resource identifier
    public const string SavedQueries = "scdms://queries/saved"; // NOSONAR(S1075): MCP resource identifier
    public const string SavedQueryTemplate = "scdms://queries/saved/{id}"; // NOSONAR(S1075): MCP resource template
    public const string SavedQueryPrefix = "scdms://queries/saved/"; // NOSONAR(S1075): MCP resource prefix
    public const string History = "scdms://history"; // NOSONAR(S1075): MCP resource identifier
    public const string TableTemplate = "scdms://table/{name}"; // NOSONAR(S1075): MCP resource template
    public const string TablePrefix = "scdms://table/"; // NOSONAR(S1075): MCP resource prefix
    public const string TableIndexesTemplate = "scdms://schema/{table}/indexes"; // NOSONAR(S1075): MCP resource template
    public const string SchemaPrefix = "scdms://schema/"; // NOSONAR(S1075): MCP resource prefix
}
