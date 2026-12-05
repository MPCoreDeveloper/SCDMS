namespace Scdms.Services;

/// <summary>
/// A single-connection changeset scope: every statement runs inside one transaction that is either
/// committed or rolled back as a whole. Implemented for the local provider and for the gRPC client,
/// because SharpCoreDB 2.3.3 made server transactions real (issue #560).
/// </summary>
internal interface IChangesetSession : IAsyncDisposable
{
    /// <summary>Creates a command on this session's connection.</summary>
    IChangesetCommand CreateCommand();

    /// <summary>Commits the changeset's transaction.</summary>
    Task CommitAsync(CancellationToken cancellationToken);

    /// <summary>Rolls the changeset's transaction back.</summary>
    Task RollbackAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The subset of the two SharpCoreDB command APIs a changeset needs, so the SQL building and the
/// concurrency checks are shared between local and server connections.
/// </summary>
internal interface IChangesetCommand : IDisposable
{
    string CommandText { get; set; }

    void AddParameter(string name, object value);

    Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken);
}


/// <summary>Changeset scope over an embedded (local provider) connection.</summary>
internal sealed class LocalChangesetSession : IChangesetSession
{
    private readonly SharpCoreDB.Data.Provider.SharpCoreDBConnection _connection;
    private readonly SharpCoreDB.Data.Provider.SharpCoreDBTransaction _transaction;

    private LocalChangesetSession(
        SharpCoreDB.Data.Provider.SharpCoreDBConnection connection,
        SharpCoreDB.Data.Provider.SharpCoreDBTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public static async Task<LocalChangesetSession> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new SharpCoreDB.Data.Provider.SharpCoreDBConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = (SharpCoreDB.Data.Provider.SharpCoreDBTransaction)
                await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            return new LocalChangesetSession(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public IChangesetCommand CreateCommand() => new LocalChangesetCommand(_connection);

    public Task CommitAsync(CancellationToken cancellationToken) => _transaction.CommitAsync(cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken) => _transaction.RollbackAsync(cancellationToken);

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync().ConfigureAwait(false);

    private sealed class LocalChangesetCommand : IChangesetCommand
    {
        private readonly SharpCoreDB.Data.Provider.SharpCoreDBCommand _command;

        public LocalChangesetCommand(SharpCoreDB.Data.Provider.SharpCoreDBConnection connection) =>
            _command = new SharpCoreDB.Data.Provider.SharpCoreDBCommand(string.Empty, connection)
            {
                CommandTimeout = 30 // seconds for the embedded provider
            };

        public string CommandText
        {
            get => _command.CommandText;
            set => _command.CommandText = value;
        }

        public void AddParameter(string name, object value) => _command.Parameters.Add(name, value);

        public Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) =>
            _command.ExecuteNonQueryAsync(cancellationToken);

        public void Dispose() => _command.Dispose();
    }
}

/// <summary>Changeset scope over a gRPC server connection (SharpCoreDB 2.3.3+ server transactions).</summary>
internal sealed class ServerChangesetSession : IChangesetSession
{
    private readonly SharpCoreDB.Client.SharpCoreDBConnection _connection;
    private readonly SharpCoreDB.Client.SharpCoreDBTransaction _transaction;

    private ServerChangesetSession(
        SharpCoreDB.Client.SharpCoreDBConnection connection,
        SharpCoreDB.Client.SharpCoreDBTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public static async Task<ServerChangesetSession> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new SharpCoreDB.Client.SharpCoreDBConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return new ServerChangesetSession(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public IChangesetCommand CreateCommand() => new ServerChangesetCommand(_connection);

    public Task CommitAsync(CancellationToken cancellationToken) => _transaction.CommitAsync(cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken) => _transaction.RollbackAsync(cancellationToken);

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync().ConfigureAwait(false);

    private sealed class ServerChangesetCommand : IChangesetCommand
    {
        private readonly SharpCoreDB.Client.SharpCoreDBCommand _command;

        public ServerChangesetCommand(SharpCoreDB.Client.SharpCoreDBConnection connection) =>
            _command = connection.CreateCommand();

        public string CommandText
        {
            get => _command.CommandText;
            set => _command.CommandText = value;
        }

        public void AddParameter(string name, object value) => _command.AddParameter(name, value);

        public Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) =>
            _command.ExecuteNonQueryAsync(cancellationToken);

        public void Dispose()
        {
            // The client command holds no unmanaged state; nothing to release.
        }
    }
}
