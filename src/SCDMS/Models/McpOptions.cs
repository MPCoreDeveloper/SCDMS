namespace Scdms.Models;

/// <summary>
/// Configuration for the built-in MCP server, bound from the "SCDMS:Mcp" configuration section
/// (environment prefix: SCDMS__Mcp__). The connection the MCP server exposes is taken from the
/// regular <see cref="ScdmsOptions"/> default database/server settings.
/// </summary>
public sealed class McpOptions
{
    public const string SectionName = "SCDMS:Mcp";

    /// <summary>
    /// When true (default), every MCP tool refuses write statements; only read-only queries are
    /// allowed. Disable explicitly (read-write mode) to expose <c>execute_write_query</c>.
    /// </summary>
    public bool ReadOnly { get; set; } = true;

    /// <summary>
    /// When true, exposes the Streamable HTTP MCP endpoint at <c>/mcp</c> alongside the web studio.
    /// Off by default; the stdio server (<c>scdms --mcp</c>) is the primary transport.
    /// </summary>
    public bool EnableHttp { get; set; }
}
