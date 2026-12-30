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

        // ConcurrencyMode.MultiWriter (SharpCoreDB 2.3.18; provider option 2.3.19; MVCC transactions 2.3.20, R-CW)
        // is selectable for a local directory connection.
        Assert.Equal("SingleWriter", contract.Connection?.ConcurrencyMode);
        FeatureCapability multiWriter = GetFeature(contract, "sql.multi-writer");
        Assert.Equal(CapabilityState.Available, multiWriter.Engine);
        Assert.Equal(CapabilityState.Available, multiWriter.Studio);
        Assert.True(multiWriter.IsOffered);
        Assert.Contains("ConcurrencyMode", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("2.3.22 opens a local directory database", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("provider carries the mode", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("MVCC row store", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("crash-atomic commit", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("mvcc.layout", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("single-writer open", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("connection string", multiWriter.Reason ?? string.Empty, StringComparison.Ordinal);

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
        Assert.Contains("in its own configuration", serverMultiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("ServerConfiguration.ConcurrencyMode", serverMultiWriter.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("does not select it per session", serverMultiWriter.Reason ?? string.Empty, StringComparison.Ordinal);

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

    [Fact]
    public void Build_LocalDirectoryReadWrite_PinsEveryFeatureReasonAndAdminState()
    {
        CapabilityContract contract = _builder.Build(CreateLocalSession(DatabaseStorageMode.Directory, readOnly: false));

        Assert.Equal("SingleWriter", contract.Connection?.ConcurrencyMode);
        Assert.False(contract.Connection?.ReadOnly);
        Assert.Null(GetFeature(contract, "sql.transactions").Reason);
        Assert.Contains("confirmation", GetFeature(contract, "sql.safe-mode").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ColumnInfo", GetFeature(contract, "sql.generated-columns").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("GENERATED AS IDENTITY", GetFeature(contract, "sql.generated-columns").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("GetSequences", GetFeature(contract, "schema.sequences").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("CREATE SEQUENCE", GetFeature(contract, "schema.sequences").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("identity columns", GetFeature(contract, "schema.design").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("table designer", GetFeature(contract, "schema.design").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE INDEX", GetFeature(contract, "schema.design").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("CHECK expressions", GetFeature(contract, "schema.design").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("previews the script", GetFeature(contract, "schema.design").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("query tab", GetFeature(contract, "schema.design").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("spool file", GetFeature(contract, "data.sql-export").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("MySQL", GetFeature(contract, "data.sql-export").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("SQL File dialog", GetFeature(contract, "data.sql-export").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("CREATE SCHEMA", GetFeature(contract, "data.sql-export").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("constraint names", GetFeature(contract, "data.sql-export").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("one INSERT per row", GetFeature(contract, "data.sql-export").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("embedded provider", GetFeature(contract, "schema.metadata").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("round-trip CREATE TABLE", GetFeature(contract, "schema.metadata").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("2.3.11", GetFeature(contract, "schema.metadata").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("schema and rows into a new database", GetFeature(contract, "admin.backup").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("Backups folder", GetFeature(contract, "admin.backup").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Null(GetFeature(contract, "data.sql-import").Reason);
        Assert.Contains("atomically", GetFeature(contract, "data.edit").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VectorSearch", GetFeature(contract, "vector.search").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("Graph", GetFeature(contract, "graph.traversal").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("maintenance", GetFeature(contract, "admin.vacuum").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Full-text", GetFeature(contract, "search.fulltext").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        foreach (string id in new[] { "admin.users", "admin.password" })
        {
            FeatureCapability users = GetFeature(contract, id);
            Assert.True(users.IsOffered);
            Assert.Equal(CapabilityState.Available, users.Engine);
            Assert.Equal(CapabilityState.Available, users.Studio);
            Assert.Contains("GetUsers/DeleteUser", users.Reason ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("DatabaseFactory.ChangePassword", users.Reason ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("reconnect with the new password", users.Reason ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("SCDMS drops the session", users.Reason ?? string.Empty, StringComparison.Ordinal);
        }

        FeatureCapability convert = GetFeature(contract, "admin.convert-storage");
        Assert.True(convert.IsOffered);
        Assert.Equal(CapabilityState.Available, convert.Engine);
        Assert.Equal(CapabilityState.Available, convert.Studio);
        Assert.Contains("logical copy", convert.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CHECK constraints", convert.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("single-file layouts", convert.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("schema as DDL", convert.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("user store", convert.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("never modified", convert.Reason ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_LocalDirectoryReadOnly_MarksWriteFeaturesAndAdminUnavailable()
    {
        CapabilityContract contract = _builder.Build(CreateLocalSession(DatabaseStorageMode.Directory, readOnly: true));

        FeatureCapability transactions = GetFeature(contract, "sql.transactions");
        Assert.Equal(CapabilityState.Limited, transactions.Studio);
        Assert.Contains("read-only", transactions.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot commit", transactions.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        foreach (string id in new[] { "admin.users", "admin.password" })
        {
            FeatureCapability users = GetFeature(contract, id);
            Assert.False(users.IsOffered);
            Assert.Equal(CapabilityState.Available, users.Engine);
            Assert.Equal(CapabilityState.Unavailable, users.Studio);
            Assert.Contains("read-only", users.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("cannot be changed", users.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        FeatureCapability convert = GetFeature(contract, "admin.convert-storage");
        Assert.False(convert.IsOffered);
        Assert.Equal(CapabilityState.Available, convert.Engine);
        Assert.Equal(CapabilityState.Unavailable, convert.Studio);
        Assert.Contains("read-only", convert.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot be converted", convert.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("does not write a backup", GetFeature(contract, "admin.backup").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot be applied", GetFeature(contract, "data.edit").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reopen it without Read-only", GetFeature(contract, "data.sql-import").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_SingleFileReadWrite_MarksAdvancedSqlLimitedForAllEngineFeatures()
    {
        CapabilityContract contract = _builder.Build(CreateLocalSession(DatabaseStorageMode.SingleFile, readOnly: false));

        foreach (string id in new[] { "sql.query", "sql.parameters", "data.browse", "analytics.aggregations" })
        {
            Assert.Equal(CapabilityState.Limited, GetFeature(contract, id).Engine);
        }

        foreach (string id in new[] { "sql.query", "sql.parameters" })
        {
            FeatureCapability feature = GetFeature(contract, id);
            Assert.Contains("single-file", feature.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("advanced SQL", feature.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("sorted", GetFeature(contract, "data.browse").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not implemented", GetFeature(contract, "analytics.aggregations").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(CapabilityState.Available, GetFeature(contract, "sql.transactions").Engine);
        Assert.Equal(CapabilityState.Available, GetFeature(contract, "sql.transactions").Studio);
        Assert.Null(GetFeature(contract, "sql.transactions").Reason);
        Assert.Contains("directory layout only", GetFeature(contract, "sql.multi-writer").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("single-writer engine", GetFeature(contract, "sql.multi-writer").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CapabilityState.Unavailable, GetFeature(contract, "sql.multi-writer").Studio);
        Assert.False(GetFeature(contract, "sql.multi-writer").IsOffered);
    }

    [Fact]
    public void Build_Server_PinsAdminConvertSequencesAndGeneratedReasons()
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

        foreach (string id in new[] { "admin.users", "admin.password" })
        {
            FeatureCapability users = GetFeature(contract, id);
            Assert.False(users.IsOffered);
            Assert.Equal(CapabilityState.Unavailable, users.Engine);
            Assert.Equal(CapabilityState.Available, users.Studio);
            Assert.Contains("gRPC contract exposes no user-management RPC", users.Reason ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("managed on the server itself", users.Reason ?? string.Empty, StringComparison.Ordinal);
        }

        FeatureCapability convert = GetFeature(contract, "admin.convert-storage");
        Assert.False(convert.IsOffered);
        Assert.Equal(CapabilityState.Unavailable, convert.Engine);
        Assert.Equal(CapabilityState.Available, convert.Studio);
        Assert.Contains("storage-format conversion", convert.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("converted on the server", convert.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability sequences = GetFeature(contract, "schema.sequences");
        Assert.True(sequences.IsOffered);
        Assert.Contains("include_sequences", sequences.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("CREATE SEQUENCE", sequences.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("start value, increment and last value", sequences.Reason ?? string.Empty, StringComparison.Ordinal);

        FeatureCapability generated = GetFeature(contract, "sql.generated-columns");
        Assert.Contains("gRPC GetSchema", generated.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("sqlite_master.sql", generated.Reason ?? string.Empty, StringComparison.Ordinal);

        Assert.Contains("stored procedures", GetFeature(contract, "schema.metadata").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2.3.11", GetFeature(contract, "schema.metadata").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("part-by-part quoted names", GetFeature(contract, "schema.schemas").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("StartBackup/ListBackups/RestoreBackup", GetFeature(contract, "admin.backup").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("lists and creates backups", GetFeature(contract, "admin.backup").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("explicit confirmation", GetFeature(contract, "admin.backup").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GetMetrics and GetServerInfo", GetFeature(contract, "server.metrics").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("does not consume them", GetFeature(contract, "server.metrics").Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Null(GetFeature(contract, "data.sql-import").Reason);
        Assert.Contains("confirmation", GetFeature(contract, "sql.safe-mode").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // The server session's LocalReadOnly flag is meaningless (ReadOnly is false on the wire); no
        // read-only or local-only branch may leak into a server contract.
        CapabilityContract localFlagOnServer = _builder.Build(session with { LocalReadOnly = true });
        Assert.False(localFlagOnServer.Connection?.ReadOnly);
        Assert.Null(GetFeature(localFlagOnServer, "sql.transactions").Reason);
        Assert.True(GetFeature(localFlagOnServer, "sql.transactions").IsOffered);
        Assert.True(GetFeature(localFlagOnServer, "data.edit").IsOffered);
        Assert.Contains("server transaction", GetFeature(localFlagOnServer, "data.edit").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.True(GetFeature(localFlagOnServer, "admin.backup").IsOffered);
        Assert.Contains("administrator", GetFeature(localFlagOnServer, "admin.backup").Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CapabilityState.Available, GetFeature(localFlagOnServer, "admin.users").Studio);
        Assert.Null(GetFeature(localFlagOnServer, "data.sql-import").Reason);
        Assert.True(GetFeature(localFlagOnServer, "data.sql-import").IsOffered);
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
