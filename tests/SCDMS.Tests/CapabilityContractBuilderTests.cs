using System.Text.Json;
using Scdms.Models;
using Scdms.Services;

namespace SCDMS.Tests;

public sealed class CapabilityContractBuilderTests
{
    private readonly CapabilityContractBuilder _builder = new();

    [Fact]
    public void Build_DisconnectedContract_HasNoFeaturesAndVersions()
    {
        CapabilityContract contract = _builder.Build(null);

        Assert.False(contract.Connected);
        Assert.Empty(contract.Features);
        Assert.Null(contract.Connection);
        Assert.Equal("SharpCoreDB", contract.Engine?.Name);
        Assert.False(string.IsNullOrWhiteSpace(contract.Engine?.Version));
        Assert.False(string.IsNullOrWhiteSpace(contract.Engine?.StudioVersion));
    }

    [Fact]
    public void Build_LocalDirectory_OffersImplementedSqlButNotUnwiredStudios()
    {
        ViewerSessionState session = CreateLocalSession(DatabaseStorageMode.Directory, readOnly: false);

        CapabilityContract contract = _builder.Build(session);

        Assert.True(contract.Connected);
        Assert.Equal("SharpCoreDB", contract.Engine?.Name);
        Assert.Equal("local", contract.Connection?.Name);
        Assert.Equal("Local", contract.Connection?.Mode);
        Assert.Equal(@"C:\data\catalog", contract.Connection?.Target);
        Assert.Equal("Embedded", contract.Connection?.Protocol);
        Assert.Equal("Directory", contract.Connection?.StorageMode);
        Assert.False(contract.Connection?.ReadOnly);
        Assert.Equal(
            [
                "sql.query",
                "sql.parameters",
                "sql.transactions",
                "sql.safe-mode",
                "schema.metadata",
                "data.browse",
                "data.edit",
                "analytics.aggregations",
                "search.fulltext",
                "vector.search",
                "graph.traversal",
                "admin.vacuum",
                "admin.backup",
                "server.metrics"
            ],
            contract.Features.Select(feature => feature.Id));

        FeatureCapability query = GetFeature(contract, "sql.query");
        Assert.True(query.IsOffered);
        Assert.Equal(CapabilityState.Available, query.Engine);
        Assert.Equal(CapabilityState.Available, query.Studio);
        Assert.Null(query.Reason);
        Assert.Null(GetFeature(contract, "sql.parameters").Reason);

        FeatureCapability transactions = GetFeature(contract, "sql.transactions");
        Assert.True(transactions.IsOffered);
        Assert.Equal(CapabilityState.Available, transactions.Engine);
        Assert.Equal(CapabilityState.Available, transactions.Studio);
        Assert.Null(transactions.Reason);

        FeatureCapability safeMode = GetFeature(contract, "sql.safe-mode");
        Assert.True(safeMode.IsOffered);
        Assert.True(contract.Connection?.SafeMode);
        Assert.Contains("confirmation", safeMode.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability metadata = GetFeature(contract, "schema.metadata");
        Assert.True(metadata.IsOffered);
        Assert.Equal(CapabilityState.Available, metadata.Engine);
        Assert.Equal(CapabilityState.Available, metadata.Studio);
        Assert.Contains("primary", metadata.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability browseData = GetFeature(contract, "data.browse");
        Assert.True(browseData.IsOffered);
        Assert.Contains("sorted", browseData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability editData = GetFeature(contract, "data.edit");
        Assert.True(editData.IsOffered);
        Assert.Equal(CapabilityState.Available, editData.Engine);
        Assert.Equal(CapabilityState.Available, editData.Studio);
        Assert.Contains("double-click", editData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability analytics = GetFeature(contract, "analytics.aggregations");
        Assert.False(analytics.IsOffered);
        Assert.Equal(CapabilityState.Unavailable, analytics.Studio);
        Assert.Contains("not implemented", analytics.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        foreach (string featureId in new[]
        {
            "search.fulltext",
            "vector.search",
            "graph.traversal",
            "admin.vacuum",
            "admin.backup",
            "data.edit"
        })
        {
            Assert.False(
                string.IsNullOrWhiteSpace(GetFeature(contract, featureId).Reason),
                $"{featureId} must explain why it is unavailable.");
        }

        FeatureCapability localMetrics = GetFeature(contract, "server.metrics");
        Assert.Equal(CapabilityState.Unavailable, localMetrics.Engine);
        Assert.Contains("embedded", localMetrics.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_LocalWithSafeModeDisabled_MarksSafeModeLimited()
    {
        ViewerSessionState session = CreateLocalSession(DatabaseStorageMode.Directory, readOnly: false) with
        {
            SafeModeEnabled = false
        };

        CapabilityContract contract = _builder.Build(session);
        FeatureCapability safeMode = GetFeature(contract, "sql.safe-mode");

        Assert.False(contract.Connection?.SafeMode);
        Assert.Equal(CapabilityState.Available, safeMode.Engine);
        Assert.Equal(CapabilityState.Limited, safeMode.Studio);
        Assert.False(safeMode.IsOffered);
        Assert.Contains("disabled", safeMode.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_SingleFileReadOnly_MarksAdvancedSqlLimited()
    {
        ViewerSessionState session = CreateLocalSession(DatabaseStorageMode.SingleFile, readOnly: true);

        CapabilityContract contract = _builder.Build(session);

        Assert.True(contract.Connection?.ReadOnly);
        FeatureCapability query = GetFeature(contract, "sql.query");
        Assert.Equal(CapabilityState.Limited, query.Engine);
        Assert.False(query.IsOffered);
        Assert.Contains("single-file", query.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.False(GetFeature(contract, "sql.transactions").IsOffered);
        FeatureCapability editData = GetFeature(contract, "data.edit");
        Assert.False(editData.IsOffered);
        Assert.Equal(CapabilityState.Unavailable, editData.Studio);
        Assert.Contains("read-only", editData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_Server_IsReadOnlyAndDoesNotLeakCredentials()
    {
        ViewerSessionState session = new()
        {
            Name = "production",
            ConnectionMode = ViewerConnectionMode.Server,
            ServerHost = "db.example.com",
            ServerPort = 5001,
            ServerDatabase = "catalog",
            ServerUsername = "operator",
            Password = "super-secret-password"
        };

        CapabilityContract contract = _builder.Build(session);
        string json = JsonSerializer.Serialize(contract);

        Assert.Equal("gRPC", contract.Connection?.Protocol);
        Assert.True(contract.Connection?.ReadOnly);
        Assert.Equal("db.example.com:5001/catalog", contract.Connection?.Target);

        // Server mode connects (SharpCoreDB 2.3.2 fixed Connect), so queries, parameters and browsing
        // are offered; the server's transaction endpoints do not enrol statements, so transactions and
        // staged editing stay gated.
        Assert.True(GetFeature(contract, "sql.query").IsOffered);
        Assert.True(GetFeature(contract, "sql.parameters").IsOffered);
        Assert.True(GetFeature(contract, "data.browse").IsOffered);

        FeatureCapability transactions = GetFeature(contract, "sql.transactions");
        Assert.Equal(CapabilityState.Unknown, transactions.Engine);
        Assert.Equal(CapabilityState.Unavailable, transactions.Studio);
        Assert.False(transactions.IsOffered);
        Assert.Contains("autocommit", transactions.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability metadata = GetFeature(contract, "schema.metadata");
        Assert.Equal(CapabilityState.Limited, metadata.Engine);
        Assert.Equal(CapabilityState.Limited, metadata.Studio);
        Assert.Contains("PRAGMA", metadata.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability editData = GetFeature(contract, "data.edit");
        Assert.Equal(CapabilityState.Unavailable, editData.Studio);
        Assert.False(editData.IsOffered);
        Assert.Contains("transaction", editData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability metrics = GetFeature(contract, "server.metrics");
        Assert.Equal(CapabilityState.Unknown, metrics.Engine);
        Assert.Contains("management endpoint", metrics.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("super-secret-password", json, StringComparison.Ordinal);
        Assert.DoesNotContain("operator", json, StringComparison.Ordinal);
        Assert.Contains("\"Available\"", json, StringComparison.Ordinal);
    }

    private static FeatureCapability GetFeature(CapabilityContract contract, string id) =>
        Assert.Single(contract.Features, feature => feature.Id == id);

    private static ViewerSessionState CreateLocalSession(DatabaseStorageMode storageMode, bool readOnly) => new()
    {
        Name = "local",
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = @"C:\data\catalog",
        LocalStorageMode = storageMode,
        LocalReadOnly = readOnly,
        Password = "super-secret-password"
    };
}
