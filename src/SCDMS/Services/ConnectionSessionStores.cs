using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;

namespace Scdms.Services;

/// <summary>Connection-registry storage backed by the ASP.NET session (web studio).</summary>
public sealed class HttpConnectionSessionStore(IHttpContextAccessor httpContextAccessor) : IConnectionSessionStore
{
    public string? Get(string key) => Session().GetString(key);

    public void Set(string key, string value) => Session().SetString(key, value);

    public void Remove(string key) => Session().Remove(key);

    private ISession Session() => httpContextAccessor.HttpContext?.Session
        ?? throw new InvalidOperationException("The current HTTP session is not available.");
}

/// <summary>Connection-registry storage kept in process memory (MCP server, tests).</summary>
public sealed class InMemoryConnectionSessionStore : IConnectionSessionStore
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key) => _values.TryGetValue(key, out string? value) ? value : null;

    public void Set(string key, string value) => _values[key] = value;

    public void Remove(string key) => _values.TryRemove(key, out _);
}

/// <summary>
/// Routes connection-registry storage per request: MCP requests (the <c>/mcp</c> endpoint, or any
/// request without an HttpContext such as the stdio server) use the in-memory MCP store, while the
/// web studio keeps using the browser session. This keeps the MCP server independent of the browser
/// session without touching the web connection model.
/// </summary>
public sealed class AmbientConnectionSessionStore(
    IHttpContextAccessor httpContextAccessor,
    HttpConnectionSessionStore httpSessionStore,
    InMemoryConnectionSessionStore mcpStore) : IConnectionSessionStore
{
    public string? Get(string key) => Current.Get(key);

    public void Set(string key, string value) => Current.Set(key, value);

    public void Remove(string key) => Current.Remove(key);

    private IConnectionSessionStore Current =>
        httpContextAccessor.HttpContext is null
        || httpContextAccessor.HttpContext.Request.Path.StartsWithSegments("/mcp")
            ? mcpStore
            : httpSessionStore;
}
