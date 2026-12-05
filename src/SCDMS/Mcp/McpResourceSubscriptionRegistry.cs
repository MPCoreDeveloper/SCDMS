using System.Threading.Channels;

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
    private readonly List<ResourceListener> _listeners = [];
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
    /// True for any advertised resource: one of <see cref="StaticResources"/>, an instantiated
    /// <c>scdms://table/{name}</c> template, a <c>scdms://schema/{table}/indexes</c> template, or an
    /// instantiated <c>scdms://queries/saved/{id}</c> template.
    /// </summary>
    public static bool IsKnown(string uri) =>
        StaticResources.Contains(uri, StringComparer.Ordinal) ||
        (uri.StartsWith(McpResourceUris.TablePrefix, StringComparison.Ordinal) &&
         uri.Length > McpResourceUris.TablePrefix.Length) ||
        (uri.StartsWith(McpResourceUris.SchemaPrefix, StringComparison.Ordinal) &&
         uri.Length > McpResourceUris.SchemaPrefix.Length) ||
        (uri.StartsWith(McpResourceUris.SavedQueryPrefix, StringComparison.Ordinal) &&
         uri.Length > McpResourceUris.SavedQueryPrefix.Length);

    /// <summary>
    /// Classic subscriptions (via <c>resources/subscribe</c>) that are affected by a change to
    /// <paramref name="changedUri"/>. Used to push <c>notifications/resources/updated</c> on the caller's
    /// server session.
    /// </summary>
    public IReadOnlyList<string> GetMatchingSubscriptions(string changedUri)
    {
        lock (_gate)
        {
            return [.. _subscribed.Where(uri => Matches(changedUri, uri))];
        }
    }

    /// <summary>
    /// Registers a long-lived <c>subscriptions/listen</c> stream (2026-07-28 / SEP-2575) for the supplied
    /// resource URIs. Matching changes are written to the returned reader until the registration is disposed.
    /// </summary>
    public IDisposable RegisterListener(IReadOnlyList<string> resourceUris, out ChannelReader<string> updates)
    {
        ArgumentNullException.ThrowIfNull(resourceUris);

        Channel<string> channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        ResourceListener listener = new(resourceUris, channel.Writer);
        lock (_gate)
        {
            _listeners.Add(listener);
        }

        updates = channel.Reader;
        return new ListenerRegistration(this, listener);
    }

    /// <summary>Forwards changed URIs to every active <c>subscriptions/listen</c> that matches.</summary>
    public void PublishToListeners(IEnumerable<string> changedUris)
    {
        ArgumentNullException.ThrowIfNull(changedUris);
        string[] changes = [.. changedUris];

        ResourceListener[] listeners;
        lock (_gate)
        {
            listeners = [.. _listeners];
        }

        foreach (ResourceListener listener in listeners)
        {
            foreach (string changed in changes.Where(changed =>
                listener.ResourceUris.Any(uri => Matches(changed, uri))))
            {
                listener.Writer.TryWrite(changed);
            }
        }
    }

    /// <summary>
    /// True when a change to <paramref name="changedUri"/> affects <paramref name="subscribedUri"/>.
    /// A schema change also affects every subscribed <c>scdms://table/{name}</c> and
    /// <c>scdms://schema/{table}/indexes</c>, and a saved-query change also affects every subscribed
    /// <c>scdms://queries/saved/{id}</c> instance.
    /// </summary>
    public static bool Matches(string changedUri, string subscribedUri) =>
        string.Equals(changedUri, subscribedUri, StringComparison.Ordinal) ||
        (string.Equals(changedUri, McpResourceUris.Schema, StringComparison.Ordinal) &&
         (subscribedUri.StartsWith(McpResourceUris.TablePrefix, StringComparison.Ordinal) ||
          subscribedUri.StartsWith(McpResourceUris.SchemaPrefix, StringComparison.Ordinal))) ||
        (string.Equals(changedUri, McpResourceUris.SavedQueries, StringComparison.Ordinal) &&
         subscribedUri.StartsWith(McpResourceUris.SavedQueryPrefix, StringComparison.Ordinal));

    private void RemoveListener(ResourceListener listener)
    {
        lock (_gate)
        {
            _listeners.Remove(listener);
        }

        listener.Writer.TryComplete();
    }

    private sealed record ResourceListener(IReadOnlyList<string> ResourceUris, ChannelWriter<string> Writer);

    private sealed class ListenerRegistration(McpResourceSubscriptionRegistry registry, ResourceListener listener) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                registry.RemoveListener(listener);
            }
        }
    }
}
