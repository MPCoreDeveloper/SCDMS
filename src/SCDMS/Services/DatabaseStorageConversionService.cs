using SharpCoreDB;
using SharpCoreDB.Storage.Scdb;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Converts the active local database with the engine's logical copy (<see cref="ScdbMigrator"/>). SCDMS
/// never switches the session: the source keeps working, and the caller connects to the target with the
/// password that was just set.
/// </summary>
public sealed class DatabaseStorageConversionService(IViewerConnectionService connectionService)
    : IDatabaseStorageConversionService
{
    private const string LocalOnlyReason =
        "Only a local database can be converted between storage layouts; a server database is converted on the server.";

    private const string ReadOnlyReason =
        "This local connection is read-only, so its database cannot be converted.";

    private readonly IViewerConnectionService _connectionService = connectionService;

    /// <inheritdoc />
    public async Task<DatabaseConversionOutcome> ConvertAsync(
        string targetPath,
        string targetPassword,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPassword);

        ViewerSessionState session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");
        if (session.ConnectionMode != ViewerConnectionMode.Local)
        {
            throw new InvalidOperationException(LocalOnlyReason);
        }

        if (session.LocalReadOnly)
        {
            throw new InvalidOperationException(ReadOnlyReason);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);

        string source = session.LocalDatabasePath;
        string target = Path.GetFullPath(targetPath);
        if (File.Exists(target) || Directory.Exists(target))
        {
            return Failed(
                source,
                target,
                $"The target already exists: {target}. A conversion never overwrites a database.");
        }

        // The target layout follows the path, exactly how the engine decides it.
        DatabaseOptions targetOptions = target.EndsWith(".scdb", StringComparison.OrdinalIgnoreCase)
            ? DatabaseOptions.CreateSingleFileDefault()
            : DatabaseOptions.CreateDirectoryDefault();

        try
        {
            using var migrator = new ScdbMigrator(
                source,
                target,
                session.Password,
                targetPassword,
                sourceOptions: null,
                targetOptions);

            // DeleteSourceAfterSuccess stays false: the source is the database this session is using.
            MigrationResult result = await migrator
                .MigrateAsync(
                    new MigrationOptions { DeleteSourceAfterSuccess = false },
                    cancellationToken)
                .ConfigureAwait(false);

            return new DatabaseConversionOutcome
            {
                Success = result.Success,
                Error = result.ErrorMessage,
                Source = source,
                Target = target,
                TablesCopied = result.TablesCopied,
                RowsCopied = result.RowsCopied
            };
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            return Failed(source, target, exception.Message);
        }
    }

    private static DatabaseConversionOutcome Failed(string source, string target, string error) => new()
    {
        Success = false,
        Error = error,
        Source = source,
        Target = target
    };
}
