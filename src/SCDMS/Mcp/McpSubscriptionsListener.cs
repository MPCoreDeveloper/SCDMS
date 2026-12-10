using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Scdms.Mcp;

/// <summary>
/// Streams <c>notifications/resources/updated</c> for a 2026-07-28 (SEP-2575) <c>subscriptions/listen</c>
/// request. It acknowledges the granted resource URIs, then forwards matching changes over the same request
/// until the client cancels it (the SDK routes the notifications to the listen stream).
/// </summary>
public static class McpSubscriptionsListener
{
    public static async ValueTask<EmptyResult> HandleAsync(
        RequestContext<SubscriptionsListenRequestParams> request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        McpResourceSubscriptionRegistry registry =
            request.Services!.GetRequiredService<McpResourceSubscriptionRegistry>();
        IReadOnlyList<string> granted = (request.Params.Notifications.ResourceSubscriptions ?? [])
            .Where(McpResourceSubscriptionRegistry.IsKnown)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        using IDisposable registration = registry.RegisterListener(granted, out ChannelReader<string> updates);

        await SendAsync(
            request,
            NotificationMethods.SubscriptionsAcknowledgedNotification,
            new JsonObject
            {
                ["notifications"] = JsonSerializer.SerializeToNode(
                    new SubscriptionsListenNotifications { ResourceSubscriptions = [.. granted] })
            },
            cancellationToken).ConfigureAwait(false);

        try
        {
            await foreach (string uri in updates.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await SendAsync(
                    request,
                    NotificationMethods.ResourceUpdatedNotification,
                    new JsonObject { ["uri"] = uri },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) // NOSONAR(S2486): the client closed the listen stream.
        {
            // The client closed the listen stream; nothing to report and nothing to clean up.
        }

        return new EmptyResult();
    }

    /// <summary>
    /// Sends a notification over the listen request's own stream, tagged with the SEP-2575 subscription id
    /// so a client can demultiplex notifications sharing one channel (notably stdio).
    /// </summary>
    private static Task SendAsync(
        RequestContext<SubscriptionsListenRequestParams> request,
        string method,
        JsonObject parameters,
        CancellationToken cancellationToken)
    {
        parameters["_meta"] = new JsonObject
        {
            [MetaKeys.SubscriptionId] = SubscriptionIdNode(request.JsonRpcRequest.Id)
        };

        JsonRpcNotification notification = new()
        {
            Method = method,
            Params = parameters
        };

        // Only transports may carry a JsonRpcMessageContext. On stdio there is no per-request transport, so
        // the notification goes over the shared session channel instead.
        if (request.JsonRpcRequest.Context?.RelatedTransport is { } relatedTransport)
        {
            notification.Context = new JsonRpcMessageContext { RelatedTransport = relatedTransport };
        }

        return request.Server.SendMessageAsync(notification, cancellationToken);
    }

    private static JsonNode? SubscriptionIdNode(RequestId id) => id.Id switch
    {
        string stringId => JsonValue.Create(stringId),
        long longId => JsonValue.Create(longId),
        _ => null
    };
}
