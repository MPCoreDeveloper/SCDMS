using Microsoft.Extensions.Options;
using SharpCoreDB;
using SharpCoreDB.Client;
using SharpCoreDB.Data.Provider;
using SharpCoreDB.Interfaces;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Creates and validates viewer connections and delegates multi-connection persistence to
/// <see cref="IConnectionRegistry"/>.
/// </summary>
public sealed class ViewerConnectionService(
    DatabaseFactory databaseFactory,
    IOptions<ScdmsOptions> options,
    IConnectionRegistry registry) : IViewerConnectionService
{
    private readonly DatabaseFactory _databaseFactory = databaseFactory;
    private readonly ScdmsOptions _options = options.Value;
    private readonly IConnectionRegistry _registry = registry;

    /// <inheritdoc />
    public Guid? ActiveConnectionId => _registry.ActiveConnectionId;

    /// <inheritdoc />
    public IReadOnlyList<RegisteredConnection> GetConnections() => _registry.GetAll();

    /// <inheritdoc />
    public ViewerSessionState? GetCurrentSession() => _registry.GetActiveSession();

    /// <inheritdoc />
    public async Task<ViewerSessionState> ConnectAsync(ConnectionRequest request, CancellationToken cancellationToken = default) =>
        (await ConnectRegisteredAsync(request, cancellationToken).ConfigureAwait(false)).Session;

    /// <inheritdoc />
    public async Task<RegisteredConnection> ConnectRegisteredAsync(
        ConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.ConnectionMode == ViewerConnectionMode.Local
            && LocalDatabaseOptions.ConcurrencyModeRefusal(request.LocalConcurrencyMode, request.LocalStorageMode) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        var sessionState = request.ConnectionMode switch
        {
            ViewerConnectionMode.Server => CreateServerSession(request),
            _ => CreateLocalSession(request)
        };

        await ValidateConnectivityAsync(sessionState, cancellationToken).ConfigureAwait(false);

        string? targetKey = ConnectionTargetKey.Build(sessionState);
        IReadOnlyList<RegisteredConnection> connections = _registry.GetAll();
        RegisteredConnection? existing = connections.FirstOrDefault(connection =>
            string.Equals(ConnectionTargetKey.Build(connection.Session), targetKey, StringComparison.Ordinal));
        if (existing is null && connections.Count >= Math.Max(1, _options.MaxConnections))
        {
            throw new InvalidOperationException(
                $"At most {Math.Max(1, _options.MaxConnections)} connections can be open at once. Close a connection and try again.");
        }

        return _registry.Upsert(sessionState, existing?.Id, activate: true);
    }

    /// <inheritdoc />
    public Task<bool> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_registry.Activate(id));
    }

    /// <inheritdoc />
    public Task<bool> RemoveConnectionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_registry.Remove(id));
    }

    /// <inheritdoc />
    public Task<bool> SetSafeModeAsync(Guid id, bool enabled, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RegisteredConnection? connection = _registry.Get(id);
        if (connection is null)
        {
            return Task.FromResult(false);
        }

        _registry.Upsert(connection.Session with { SafeModeEnabled = enabled }, id, activate: false);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_registry.ActiveConnectionId is Guid activeId)
        {
            _registry.Remove(activeId);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public string BuildLocalConnectionString(ViewerSessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (session.ConnectionMode != ViewerConnectionMode.Local)
        {
            throw new InvalidOperationException("The active session is not configured for local connection mode.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Password);

        var builder = new SharpCoreDBConnectionStringBuilder
        {
            Path = session.LocalDatabasePath,
            Password = session.Password,
            ReadOnly = session.LocalReadOnly,
            Cache = "Private",
            // SharpCoreDB 2.3.16 selects the SQL dialect profile and SQLite rowid mode per connection.
            Dialect = LocalDatabaseOptions.ToEngineDialect(session.LocalSqlDialect),
            SqliteRowIdMode = LocalDatabaseOptions.ToEngineRowIdMode(session.LocalSqliteRowIdMode)
        };

        // SharpCoreDB 2.3.18 carries writer concurrency as ConcurrencyMode; written by key so the studio builds
        // against a provider that predates the option too (the studio refuses MultiWriter on such a provider).
        if (session.LocalConcurrencyMode == LocalConcurrencyMode.MultiWriter)
        {
            builder["ConcurrencyMode"] = "MultiWriter";
        }

        return builder.ConnectionString;
    }

    /// <inheritdoc />
    public string BuildServerConnectionString(ViewerSessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (session.ConnectionMode != ViewerConnectionMode.Server)
        {
            throw new InvalidOperationException("The active session is not configured for server connection mode.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(session.ServerHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.ServerDatabase);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.ServerUsername);

        var parts = new List<string>
        {
            $"Server={session.ServerHost}",
            $"Port={session.ServerPort}",
            $"Database={session.ServerDatabase}",
            $"SSL={session.ServerUseSsl}",
            $"PreferHttp3={session.ServerPreferHttp3}",
            $"Username={session.ServerUsername}",
            $"Password={session.Password}"
        };

        return string.Join(';', parts);
    }

    private async Task ValidateConnectivityAsync(ViewerSessionState sessionState, CancellationToken cancellationToken)
    {
        switch (sessionState.ConnectionMode)
        {
            case ViewerConnectionMode.Server:
                await ProbeServerConnectionAsync(sessionState, cancellationToken).ConfigureAwait(false);
                break;
            case ViewerConnectionMode.Local:
                await ProbeLocalConnectionAsync(sessionState, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(sessionState), sessionState.ConnectionMode, "Unsupported connection mode.");
        }
    }

    private async Task ProbeLocalConnectionAsync(ViewerSessionState sessionState, CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(sessionState, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The selected local database does not support metadata discovery.");
        }

        _ = metadataProvider.GetTables();
    }

    private async Task ProbeServerConnectionAsync(ViewerSessionState sessionState, CancellationToken cancellationToken)
    {
        await using var connection = new SharpCoreDB.Client.SharpCoreDBConnection(BuildServerConnectionString(sessionState));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<IDatabase> OpenLocalDatabaseAsync(ViewerSessionState sessionState, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var databaseOptions = LocalDatabaseOptions.Create(sessionState);
            var localPath = sessionState.LocalDatabasePath;
            ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
            return _databaseFactory.CreateWithOptions(localPath, sessionState.Password, databaseOptions);
        }, cancellationToken).ConfigureAwait(false);
    }

    private ViewerSessionState CreateLocalSession(ConnectionRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.LocalDatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Password);

        var normalizedPath = NormalizePath(request.LocalDatabasePath);

        return new ViewerSessionState
        {
            Name = GetConnectionName(request.Name, request.ConnectionMode, normalizedPath, null, null, null),
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = normalizedPath,
            LocalStorageMode = request.LocalStorageMode,
            LocalSqlDialect = request.LocalSqlDialect,
            LocalSqliteRowIdMode = request.LocalSqliteRowIdMode,
            LocalConcurrencyMode = request.LocalConcurrencyMode,
            LocalReadOnly = request.LocalReadOnly,
            SafeModeEnabled = request.SafeModeEnabled,
            Password = request.Password,
            ConnectedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static ViewerSessionState CreateServerSession(ConnectionRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ServerHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ServerDatabase);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ServerUsername);

        return new ViewerSessionState
        {
            Name = GetConnectionName(request.Name, request.ConnectionMode, null, request.ServerHost, request.ServerPort, request.ServerDatabase),
            ConnectionMode = ViewerConnectionMode.Server,
            ServerHost = request.ServerHost.Trim(),
            ServerPort = request.ServerPort,
            ServerUseSsl = request.ServerUseSsl,
            ServerPreferHttp3 = request.ServerPreferHttp3,
            ServerDatabase = request.ServerDatabase.Trim(),
            ServerUsername = request.ServerUsername.Trim(),
            SafeModeEnabled = request.SafeModeEnabled,
            Password = request.Password,
            ConnectedAtUtc = DateTimeOffset.UtcNow
        };
    }

    /// <summary>
    /// Resolves a database path to an absolute path. Relative paths are resolved against the
    /// SCDMS data root (same base used by "New Database…"), not against the install directory,
    /// which is typically read-only (e.g. Program Files).
    /// </summary>
    private string NormalizePath(string databasePath)
    {
        if (Path.IsPathRooted(databasePath))
        {
            return Path.GetFullPath(databasePath);
        }

        var dataRoot = string.IsNullOrWhiteSpace(_options.SampleDatabasesDirectory)
            ? ScdmsPaths.DefaultDataDirectory
            : Path.GetFullPath(_options.SampleDatabasesDirectory);

        return Path.GetFullPath(Path.Combine(dataRoot, databasePath));
    }

    private static string GetConnectionName(
        string? name,
        ViewerConnectionMode connectionMode,
        string? localDatabasePath,
        string? serverHost,
        int? serverPort,
        string? serverDatabase)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name.Trim();
        }

        if (connectionMode == ViewerConnectionMode.Server)
        {
            return $"{serverHost}:{serverPort}/{serverDatabase}";
        }

        return Path.GetFileName(localDatabasePath?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            ?? localDatabasePath
            ?? "local-database";
    }
}
