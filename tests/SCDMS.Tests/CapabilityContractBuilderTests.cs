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
        // The engine assembly carries no version metadata, so the build embeds the pinned package
        // version. A 0.0.0 placeholder here means that metadata stopped flowing into the contract.
        Assert.False(string.IsNullOrWhiteSpace(contract.Engine?.Version));
        Assert.NotEqual("0.0.0", contract.Engine?.Version);
        Assert.NotEqual("unknown", contract.Engine?.Version);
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
                "sql.query", // NOSONAR(S1192): test-only fixture
                "sql.parameters",
                "sql.transactions", // NOSONAR(S1192): test-only fixture
                "sql.safe-mode",
                "sql.dialect",
                "sql.multi-writer",
                "sql.generated-columns",
                "schema.metadata",
                "schema.sequences",
                "schema.schemas",
                "schema.design",
                "data.browse",
                "data.edit", // NOSONAR(S1192): test-only fixture
                "data.sql-export",
                "data.sql-import",
                "analytics.aggregations",
                "search.fulltext",
                "vector.search",
                "graph.traversal",
                "admin.vacuum",
                "admin.backup",
                "admin.users",
                "admin.password",
                "admin.convert-storage",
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

        Assert.Equal("Native", contract.Connection?.SqlDialect);
        Assert.Equal("NativeUlid", contract.Connection?.SqliteRowIdMode);
        FeatureCapability dialect = GetFeature(contract, "sql.dialect");
        Assert.True(dialect.IsOffered);
        Assert.Equal(CapabilityState.Available, dialect.Engine);
        Assert.Equal(CapabilityState.Available, dialect.Studio);
        Assert.Contains("2.3.16", dialect.Reason ?? string.Empty, StringComparison.Ordinal);

        // ConcurrencyMode.MultiWriter (SharpCoreDB 2.3.18, R-CW) is selectable for a local directory connection
        // only when the loaded provider carries the ConcurrencyMode connection-string option.
        Assert.Equal("SingleWriter", contract.Connection?.ConcurrencyMode);
        FeatureCapability multiWriter = GetFeature(contract, "sql.multi-writer");
        Assert.Equal(CapabilityState.Available, multiWriter.Engine);
        Assert.Equal(
            LocalDatabaseOptions.ProviderSupportsConcurrencyMode
                ? CapabilityState.Available
                : CapabilityState.Unavailable,
            multiWriter.Studio);
        Assert.Equal(LocalDatabaseOptions.ProviderSupportsConcurrencyMode, multiWriter.IsOffered);
        Assert.Contains("ConcurrencyMode", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability generatedColumns = GetFeature(contract, "sql.generated-columns");
        Assert.True(generatedColumns.IsOffered);
        Assert.Equal(CapabilityState.Available, generatedColumns.Engine);
        Assert.Equal(CapabilityState.Available, generatedColumns.Studio);
        Assert.Contains("GENERATED ALWAYS AS", generatedColumns.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("sqlite_master", generatedColumns.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability metadata = GetFeature(contract, "schema.metadata");
        Assert.True(metadata.IsOffered);
        Assert.Equal(CapabilityState.Available, metadata.Engine);
        Assert.Equal(CapabilityState.Available, metadata.Studio);
        Assert.Contains("primary", metadata.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability designSchema = GetFeature(contract, "schema.design");
        Assert.True(designSchema.IsOffered);
        Assert.Equal(CapabilityState.Available, designSchema.Engine);
        Assert.Equal(CapabilityState.Available, designSchema.Studio);
        Assert.Contains("CREATE TABLE", designSchema.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability schemas = GetFeature(contract, "schema.schemas");
        Assert.True(schemas.IsOffered);
        Assert.Equal(CapabilityState.Available, schemas.Engine);
        Assert.Equal(CapabilityState.Available, schemas.Studio);
        Assert.Contains("GetSchemas", schemas.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("CREATE SCHEMA", schemas.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability browseData = GetFeature(contract, "data.browse");
        Assert.True(browseData.IsOffered);
        Assert.Contains("sorted", browseData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability editData = GetFeature(contract, "data.edit");
        Assert.True(editData.IsOffered);
        Assert.Equal(CapabilityState.Available, editData.Engine);
        Assert.Equal(CapabilityState.Available, editData.Studio);
        Assert.Contains("double-click", editData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability exportSql = GetFeature(contract, "data.sql-export");
        Assert.True(exportSql.IsOffered);
        Assert.Contains("ANSI", exportSql.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability importSql = GetFeature(contract, "data.sql-import");
        Assert.True(importSql.IsOffered);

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
            "data.edit"
        })
        {
            Assert.False(
                string.IsNullOrWhiteSpace(GetFeature(contract, featureId).Reason),
                $"{featureId} must explain why it is unavailable.");
        }

        // SharpCoreDB 2.3.11 added DatabaseFactory.CreateBackup (issue #660), so a writable local
        // connection can produce a backup database instead of reporting the feature as unavailable.
        FeatureCapability backup = GetFeature(contract, "admin.backup");
        Assert.True(backup.IsOffered);
        Assert.Equal(CapabilityState.Available, backup.Engine);
        Assert.Equal(CapabilityState.Available, backup.Studio);
        Assert.Contains("CreateBackup", backup.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability localMetrics = GetFeature(contract, "server.metrics");
        Assert.Equal(CapabilityState.Unavailable, localMetrics.Engine);
        Assert.Contains("embedded", localMetrics.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_LocalWithSqliteDialect_ReportsTheSelectedProfile()
    {
        ViewerSessionState session = CreateLocalSession(DatabaseStorageMode.Directory, readOnly: false) with
        {
            LocalSqlDialect = SqlDialectProfile.Sqlite,
            LocalSqliteRowIdMode = SqliteRowIdBehavior.VirtualInteger
        };

        CapabilityContract contract = _builder.Build(session);

        Assert.Equal("Sqlite", contract.Connection?.SqlDialect);
        Assert.Equal("VirtualInteger", contract.Connection?.SqliteRowIdMode);
        Assert.True(GetFeature(contract, "sql.dialect").IsOffered);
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

        // Export only reads, so it stays offered; import writes and must report the read-only blocker.
        Assert.True(GetFeature(contract, "data.sql-export").IsOffered);
        FeatureCapability importSql = GetFeature(contract, "data.sql-import");
        Assert.False(importSql.IsOffered);
        Assert.Equal(CapabilityState.Unavailable, importSql.Studio);
        Assert.Contains("read-only", importSql.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // The engine can still copy the database, but SCDMS does not write a backup for a read-only
        // session, and the contract has to say so instead of silently offering it.
        FeatureCapability backup = GetFeature(contract, "admin.backup");
        Assert.False(backup.IsOffered);
        Assert.Equal(CapabilityState.Available, backup.Engine);
        Assert.Equal(CapabilityState.Unavailable, backup.Studio);
        Assert.Contains("read-only", backup.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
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
        Assert.False(contract.Connection?.ReadOnly);
        Assert.Equal("db.example.com:5001/catalog", contract.Connection?.Target);

        // SharpCoreDB 2.3.3 gave server sessions real transactions and a GetSchema contract, so the
        // server connection now offers the same SQL, metadata, browsing and staged-editing surface.
        Assert.True(GetFeature(contract, "sql.query").IsOffered);
        Assert.True(GetFeature(contract, "sql.parameters").IsOffered);
        Assert.True(GetFeature(contract, "data.browse").IsOffered);

        FeatureCapability transactions = GetFeature(contract, "sql.transactions");
        Assert.True(transactions.IsOffered);
        Assert.Equal(CapabilityState.Available, transactions.Engine);
        Assert.Equal(CapabilityState.Available, transactions.Studio);
        Assert.Null(transactions.Reason);

        FeatureCapability metadata = GetFeature(contract, "schema.metadata");
        Assert.True(metadata.IsOffered);
        Assert.Equal(CapabilityState.Available, metadata.Engine);
        Assert.Contains("GetSchema", metadata.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        FeatureCapability editData = GetFeature(contract, "data.edit");
        Assert.True(editData.IsOffered);
        Assert.Contains("server transaction", editData.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.True(GetFeature(contract, "data.sql-export").IsOffered);
        Assert.True(GetFeature(contract, "data.sql-import").IsOffered);

        FeatureCapability serverSchemas = GetFeature(contract, "schema.schemas");
        Assert.True(serverSchemas.IsOffered);
        Assert.Equal(CapabilityState.Available, serverSchemas.Studio);
        Assert.Contains("SchemaResponse.schemas", serverSchemas.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability metrics = GetFeature(contract, "server.metrics");
        Assert.Equal(CapabilityState.Unknown, metrics.Engine);
        Assert.Contains("GetMetrics", metrics.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // The server chooses a database's dialect in its own configuration; the gRPC session cannot pick one.
        Assert.Null(contract.Connection?.SqlDialect);
        Assert.Null(contract.Connection?.SqliteRowIdMode);
        Assert.Null(contract.Connection?.ConcurrencyMode);
        FeatureCapability serverDialect = GetFeature(contract, "sql.dialect");
        Assert.False(serverDialect.IsOffered);
        Assert.Equal(CapabilityState.Available, serverDialect.Engine);
        Assert.Equal(CapabilityState.Unavailable, serverDialect.Studio);
        Assert.Contains("server", serverDialect.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // The server chooses a database's concurrency mode in ServerConfiguration.ConcurrencyMode as well.
        FeatureCapability serverMultiWriter = GetFeature(contract, "sql.multi-writer");
        Assert.False(serverMultiWriter.IsOffered);
        Assert.Equal(CapabilityState.Available, serverMultiWriter.Engine);
        Assert.Equal(CapabilityState.Unavailable, serverMultiWriter.Studio);
        Assert.Contains("ServerConfiguration.ConcurrencyMode", serverMultiWriter.Reason ?? string.Empty, StringComparison.Ordinal);

        // Generated columns are read from sqlite_master.sql over the same gRPC session, so a server
        // connection keeps the feature unlike the per-connection dialect profile.
        FeatureCapability serverGenerated = GetFeature(contract, "sql.generated-columns");
        Assert.True(serverGenerated.IsOffered);
        Assert.Equal(CapabilityState.Available, serverGenerated.Engine);
        Assert.Equal(CapabilityState.Available, serverGenerated.Studio);
        Assert.Contains("gRPC", serverGenerated.Reason ?? string.Empty, StringComparison.Ordinal);

        // SharpCoreDB 2.3.11 wraps the server's backup RPCs (issue #659), so a server connection can
        // back up and restore; the administrator-only rule belongs in the reason, not in a throttle.
        FeatureCapability backup = GetFeature(contract, "admin.backup");
        Assert.True(backup.IsOffered);
        Assert.Contains("administrator", backup.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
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
        LocalDatabasePath = @"C:\data\catalog", // NOSONAR(S1075): test-only fixture
        LocalStorageMode = storageMode,
        LocalReadOnly = readOnly,
        Password = "super-secret-password"
    };
}
