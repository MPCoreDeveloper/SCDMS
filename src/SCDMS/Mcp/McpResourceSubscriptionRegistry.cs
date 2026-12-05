namespace Scdms.Mcp;

/// <summary>
/// Tracks the resource URIs the connected MCP client subscribed to via <c>resources/subscribe</c>.
/// The registry is process-wide because SCDMS serves a single MCP session per process (stdio); the
/// stateless HTTP endpoint does not advertise subscription support. All members are thread-safe since
/// subscribe/unsubscribe requests and tool calls can arrive concurrently.
/// </summary>
public sealed class McpResourceSubscriptionRegistry
{
    /// <summary>The static resources a client may subscribe to.</summary>
    public static readonly IReadOnlyList<string> StaticResources =
    [
        McpResourceUris.Connection,
        McpResourceUris.Schema,
        McpResourceUris.SavedQueries,
        McpResourceUris.History
    ];

    private readonly HashSet<string> _subscribed = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>Records a subscription. Returns <see langword="false"/> for an unknown URI.</summary>
    public bool Subscribe(string uri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        if (!IsKnown(uri))
        {
            return false;
        }

        lock (_gate)
        {
            _subscribed.Add(uri);
        }

        return true;
    }

    /// <summary>Removes a subscription. Unknown or non-subscribed URIs are ignored.</summary>
    public void Unsubscribe(string uri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        lock (_gate)
        {
            _subscribed.Remove(uri);
        }
    }

    /// <summary>True when the client currently receives updates for <paramref name="uri"/>.</summary>
    public bool IsSubscribed(string uri)
    {
        lock (_gate)
        {
            return _subscribed.Contains(uri);
        }
    }

    /// <summary>A stable snapshot of the currently subscribed URIs.</summary>
    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate)
        {
            return [.. _subscribed];
        }
    }

    /// <summary>
    /// True for any advertised resource: one of <see cref="StaticResources"/> or an instantiated
    /// <c>scdms://table/{name}</c> template.
    /// </summary>
    public static bool IsKnown(string uri) =>
        StaticResources.Contains(uri, StringComparer.Ordinal) ||
        (uri.StartsWith(McpResourceUris.TablePrefix, StringComparison.Ordinal) &&
         uri.Length > McpResourceUris.TablePrefix.Length);
}
