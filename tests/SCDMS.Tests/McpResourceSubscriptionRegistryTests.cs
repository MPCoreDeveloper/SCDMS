using System.Threading.Channels;
using Scdms.Mcp;

namespace Scdms.Tests;

/// <summary>Guards the resource-subscription bookkeeping used for live MCP updates.</summary>
public sealed class McpResourceSubscriptionRegistryTests
{
    private const string TablePrefix = McpResourceUris.TablePrefix;
    private const string TableUri = TablePrefix + "welcome";
    private const string SavedQueryUri = McpResourceUris.SavedQueryPrefix + "6f1c0b7e-0000-0000-0000-000000000000";
    private const string IndexesUri = McpResourceUris.SchemaPrefix + "welcome/indexes";
    private const string UnknownUri = "not-a-resource";

    [Fact]
    public void Subscribe_KnownStaticResource_IsTracked()
    {
        McpResourceSubscriptionRegistry registry = new();

        Assert.True(registry.Subscribe(McpResourceUris.Schema));
        Assert.True(registry.IsSubscribed(McpResourceUris.Schema));
        Assert.False(registry.IsSubscribed(McpResourceUris.History));
    }

    [Fact]
    public void Subscribe_InstantiatedTableTemplate_IsTracked()
    {
        McpResourceSubscriptionRegistry registry = new();

        Assert.True(registry.Subscribe(TableUri));
        Assert.True(registry.IsSubscribed(TableUri));
    }

    [Fact]
    public void Subscribe_UnknownUri_IsRejectedAndNotTracked()
    {
        McpResourceSubscriptionRegistry registry = new();

        Assert.False(registry.Subscribe(UnknownUri));
        Assert.False(registry.Subscribe(TablePrefix));
        Assert.Empty(registry.Snapshot());
    }

    [Fact]
    public void Unsubscribe_RemovesTrackedSubscription()
    {
        McpResourceSubscriptionRegistry registry = new();
        registry.Subscribe(McpResourceUris.History);

        registry.Unsubscribe(McpResourceUris.History);

        Assert.False(registry.IsSubscribed(McpResourceUris.History));
        Assert.Empty(registry.Snapshot());
    }

    [Fact]
    public void Subscribe_IsIdempotent_AndSnapshotIsDistinct()
    {
        McpResourceSubscriptionRegistry registry = new();
        registry.Subscribe(McpResourceUris.Schema);
        registry.Subscribe(McpResourceUris.Schema);

        Assert.Equal([McpResourceUris.Schema], registry.Snapshot());
    }

    [Fact]
    public void IsKnown_RecognisesStaticResourcesAndTableTemplates()
    {
        Assert.True(McpResourceSubscriptionRegistry.IsKnown(McpResourceUris.Connection));
        Assert.True(McpResourceSubscriptionRegistry.IsKnown(TableUri));
        Assert.False(McpResourceSubscriptionRegistry.IsKnown(TablePrefix));
        Assert.False(McpResourceSubscriptionRegistry.IsKnown(UnknownUri));
    }

    [Fact]
    public void PublishToListeners_DeliversOnlyMatchingChanges()
    {
        McpResourceSubscriptionRegistry registry = new();
        using IDisposable registration = registry.RegisterListener([McpResourceUris.History], out ChannelReader<string> updates);

        registry.PublishToListeners([McpResourceUris.Schema, McpResourceUris.History]);

        Assert.True(updates.TryRead(out string? received));
        Assert.Equal(McpResourceUris.History, received);
        Assert.False(updates.TryRead(out _));
    }

    [Fact]
    public void PublishToListeners_SchemaChange_ReachesTableSubscribers()
    {
        McpResourceSubscriptionRegistry registry = new();
        using IDisposable registration = registry.RegisterListener([TableUri], out ChannelReader<string> updates);

        registry.PublishToListeners([McpResourceUris.Schema]);

        Assert.True(updates.TryRead(out string? received));
        Assert.Equal(McpResourceUris.Schema, received);
    }

    [Fact]
    public void GetMatchingSubscriptions_IncludesSchemaAndTableSubscriptions()
    {
        McpResourceSubscriptionRegistry registry = new();
        registry.Subscribe(McpResourceUris.Schema);
        registry.Subscribe(TableUri);
        registry.Subscribe(McpResourceUris.History);

        string[] matched = [.. registry.GetMatchingSubscriptions(McpResourceUris.Schema)
            .OrderBy(uri => uri, StringComparer.Ordinal)];

        Assert.Equal([McpResourceUris.Schema, TableUri], matched);
    }

    [Fact]
    public void DisposedListener_NoLongerReceivesChanges()
    {
        McpResourceSubscriptionRegistry registry = new();
        IDisposable registration = registry.RegisterListener([McpResourceUris.History], out ChannelReader<string> updates);

        registration.Dispose();
        registry.PublishToListeners([McpResourceUris.History]);

        Assert.False(updates.TryRead(out _));
    }

    [Fact]
    public void SavedQueryTemplateInstance_IsKnownAndMatchesSavedQueryChanges()
    {
        Assert.True(McpResourceSubscriptionRegistry.IsKnown(SavedQueryUri));
        Assert.True(McpResourceSubscriptionRegistry.Matches(McpResourceUris.SavedQueries, SavedQueryUri));
        Assert.False(McpResourceSubscriptionRegistry.Matches(McpResourceUris.History, SavedQueryUri));
    }

    [Fact]
    public void PublishToListeners_SavedQueryChange_ReachesSavedQuerySubscribers()
    {
        McpResourceSubscriptionRegistry registry = new();
        using IDisposable registration = registry.RegisterListener([SavedQueryUri], out ChannelReader<string> updates);

        registry.PublishToListeners([McpResourceUris.SavedQueries]);

        Assert.True(updates.TryRead(out string? received));
        Assert.Equal(McpResourceUris.SavedQueries, received);
    }

    [Fact]
    public void TableIndexesTemplate_IsKnownAndMatchesSchemaChanges()
    {
        Assert.True(McpResourceSubscriptionRegistry.IsKnown(IndexesUri));
        Assert.True(McpResourceSubscriptionRegistry.Matches(McpResourceUris.Schema, IndexesUri));
        Assert.False(McpResourceSubscriptionRegistry.Matches(McpResourceUris.History, IndexesUri));
    }
}
