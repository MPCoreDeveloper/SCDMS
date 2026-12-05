namespace Scdms.Services;

/// <summary>
/// Transport-agnostic key/value storage for connection-registry state. The web studio uses the
/// ASP.NET session; the built-in MCP server uses an in-memory store so it does not depend on a
/// browser session.
/// </summary>
public interface IConnectionSessionStore
{
    string? Get(string key);

    void Set(string key, string value);

    void Remove(string key);
}
