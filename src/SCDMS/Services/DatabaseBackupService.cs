using System.Globalization;
using SharpCoreDB;
using SharpCoreDB.Client;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Implements <see cref="IDatabaseBackupService"/> on top of SharpCoreDB 2.3.16: the embedded
/// <c>DatabaseFactory.CreateBackup</c> (issue #660) for a local database and the typed client wrapper
/// (issue #659) for a server database. Every call opens its own handle or connection with the session's
/// credentials, so a backup never disturbs the connection the studio is using.
/// </summary>
public sealed class DatabaseBackupService(
    IViewerConnectionService connectionService,
    DatabaseFactory databaseFactory) : IDatabaseBackupService
{
    private const string ReadOnlyReason =
        "This local connection is read-only, so SCDMS does not write a backup next to it.";

    private const string LocalRestoreReason =
        "A local backup is a complete database: connect to its path instead of replacing the live one. "
        + "Only a server database is restored in place, because the server owns those files.";

    private const string ConfirmReason =
        "Restoring replaces the database's files, so it requires explicit confirmation (confirmDestructive).";

    private const string RolledBackReason =
        "The server rolled the restore back because the restored database did not validate; the live database is unchanged.";

    private const string NotValidatedReason =
        "The server did not validate the restored database, so SCDMS does not report the restore as successful.";

    private const string LocalSource = "local";

    private const string ServerSource = "server";

    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly DatabaseFactory _databaseFactory = databaseFactory;

    /// <inheritdoc />
    public async Task<DatabaseBackupList> ListAsync(CancellationToken cancellationToken = default)
    {
        ViewerSessionState session = RequireSession();
        return session.ConnectionMode == ViewerConnectionMode.Server
            ? await ListServerAsync(session, cancellationToken).ConfigureAwait(false)
            : ListLocal(session);
    }

    /// <inheritdoc />
    public async Task<DatabaseBackupOutcome> CreateAsync(
        DatabaseBackupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ViewerSessionState session = RequireSession();
        return session.ConnectionMode == ViewerConnectionMode.Server
            ? await CreateServerAsync(session, request, cancellationToken).ConfigureAwait(false)
            : await CreateLocalAsync(session, request, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DatabaseRestoreOutcome> RestoreAsync(
        DatabaseRestoreRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BackupId);
        ViewerSessionState session = RequireSession();
        if (session.ConnectionMode != ViewerConnectionMode.Server)
        {
            throw new InvalidOperationException(LocalRestoreReason);
        }

        if (!request.ConfirmDestructive)
        {
            throw new InvalidOperationException(ConfirmReason);
        }

        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            RestoreOutcome outcome = await connection
                .RestoreBackupAsync(request.BackupId, session.ServerDatabase, cancellationToken)
                .ConfigureAwait(false);

            bool success = outcome.Validated && !outcome.RolledBack;
            return new DatabaseRestoreOutcome
            {
                Success = success,
                Error = success ? null : (outcome.RolledBack ? RolledBackReason : NotValidatedReason),
                BackupId = outcome.BackupId,
                Database = string.IsNullOrWhiteSpace(outcome.Database) ? session.ServerDatabase : outcome.Database,
                RestoredPath = string.IsNullOrWhiteSpace(outcome.RestoredPath) ? null : outcome.RestoredPath,
                BytesRestored = outcome.BytesRestored,
                Validated = outcome.Validated,
                RolledBack = outcome.RolledBack
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A permission refusal (the backup RPCs are administrator-only), an unreachable server or any
            // other rejection is reported as one honest failure instead of a 500.
            return FailedRestore(request.BackupId, session.ServerDatabase, exception.Message);
        }
    }

    private static DatabaseBackupList ListLocal(ViewerSessionState session)
    {
        string database = DatabaseNameOf(session);
        string directory = Path.Combine(ScdmsPaths.BackupsDirectory, SanitizeSegment(database));
        return new DatabaseBackupList
        {
            Source = LocalSource,
            Database = database,
            Directory = directory,
            Backups = ReadLocalBackups(directory, database),
            CanCreate = !session.LocalReadOnly,
            // A local backup is a database of its own: "restore" is connecting to it.
            CanRestore = false,
            UnavailableReason = session.LocalReadOnly ? ReadOnlyReason : null
        };
    }

    private async Task<DatabaseBackupList> ListServerAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            IReadOnlyList<BackupDescriptor> backups = await connection
                .ListBackupsAsync(session.ServerDatabase, cancellationToken)
                .ConfigureAwait(false);

            return new DatabaseBackupList
            {
                Source = ServerSource,
                Database = session.ServerDatabase ?? string.Empty,
                Backups = [.. backups.Select(backup => ToServerDescriptor(backup, session))],
                CanCreate = true,
                CanRestore = true
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The backup RPCs are administrator-only and a hosted server may be unreachable: both become a
            // reason the dialog shows (and still opens) instead of a crash or an empty list.
            return new DatabaseBackupList
            {
                Source = ServerSource,
                Database = session.ServerDatabase ?? string.Empty,
                CanCreate = false,
                CanRestore = false,
                UnavailableReason = exception.Message
            };
        }
    }

    private async Task<DatabaseBackupOutcome> CreateLocalAsync(
        ViewerSessionState session,
        DatabaseBackupRequest request,
        CancellationToken cancellationToken)
    {
        if (session.LocalReadOnly)
        {
            throw new InvalidOperationException(ReadOnlyReason);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);

        string target = ResolveLocalTargetPath(session, request.TargetPath);
        if (File.Exists(target) || Directory.Exists(target))
        {
            return Failed($"The target already exists: {target}. A backup never overwrites a database.");
        }

        string targetPassword = string.IsNullOrWhiteSpace(request.TargetPassword)
            ? session.Password
            : request.TargetPassword;
        BackupMode mode = request.Mode == DatabaseBackupMode.Snapshot
            ? BackupMode.Snapshot
            : BackupMode.LogicalCopy;

        try
        {
            // Let the engine detect the storage mode per path instead of handing it one options instance for
            // both sides. Since SharpCoreDB 2.3.13 a single-file database created with a password is really
            // encrypted (GHSA-86xv), and CreateBackup reuses a caller-supplied options object for the source
            // *and* the target after filling in the source's EncryptionPassword — a backup with a different
            // target password then opened with that password failed with an authentication-tag mismatch.
            // With options: null the engine detects the source layout and the target layout (.scdb versus a
            // directory) separately and encrypts the target with targetPassword.
            BackupResult result = await Task.Run(
                () => _databaseFactory.CreateBackup(
                    session.LocalDatabasePath,
                    session.Password,
                    target,
                    targetPassword,
                    mode,
                    config: null,
                    options: null),
                cancellationToken).ConfigureAwait(false);

            return result.Success
                ? new DatabaseBackupOutcome
                {
                    Success = true,
                    TablesCopied = result.TablesCopied,
                    RowsCopied = result.RowsCopied,
                    Backup = DescribeLocalBackup(target, DatabaseNameOf(session), mode)
                }
                : Failed(result.ErrorMessage ?? "The engine produced no backup.");
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            return Failed(exception.Message);
        }
    }

    private async Task<DatabaseBackupOutcome> CreateServerAsync(
        ViewerSessionState session,
        DatabaseBackupRequest request,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            BackupDescriptor backup = await connection
                .StartBackupAsync(
                    ToClientBackupKind(request.Kind),
                    request.BaseId,
                    session.ServerDatabase,
                    cancellationToken)
                .ConfigureAwait(false);

            return new DatabaseBackupOutcome
            {
                Success = true,
                Backup = ToServerDescriptor(backup, session)
            };
        }
        catch (ArgumentException)
        {
            // A differential without a full base is refused locally; that is caller input, not a failure
            // the endpoint should report as a 409.
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Permission refused, server unreachable, or the server rejected the request: all of them are
            // reported as one honest failure instead of a 500.
            return Failed(exception.Message);
        }
    }

    private ViewerSessionState RequireSession() =>
        _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

    private SharpCoreDB.Client.SharpCoreDBConnection CreateServerConnection(ViewerSessionState session) =>
        new(_connectionService.BuildServerConnectionString(session));

    /// <summary>The database name SCDMS uses for the backup folder and the descriptor.</summary>
    private static string DatabaseNameOf(ViewerSessionState session)
    {
        string path = (session.LocalDatabasePath ?? string.Empty)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(name) ? "database" : name;
    }

    /// <summary>
    /// Resolves where a local backup goes. An explicit path wins; otherwise the backup lands in
    /// <c>&lt;data root&gt;/Backups/&lt;database&gt;/</c> as a single-file database, with a suffix if two
    /// backups share a timestamp.
    /// </summary>
    private static string ResolveLocalTargetPath(ViewerSessionState session, string? requestedPath)
    {
        if (!string.IsNullOrWhiteSpace(requestedPath))
        {
            return Path.GetFullPath(requestedPath.Trim());
        }

        string database = SanitizeSegment(DatabaseNameOf(session));
        string directory = Path.Combine(ScdmsPaths.BackupsDirectory, database);
        Directory.CreateDirectory(directory);
        string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string baseName = string.Concat(database, "-", stamp);
        string candidate = Path.Combine(directory, string.Concat(baseName, ".scdb"));
        for (var suffix = 1; File.Exists(candidate) || Directory.Exists(candidate); suffix++)
        {
            string suffixed = string.Concat(baseName, "-", suffix.ToString(CultureInfo.InvariantCulture), ".scdb");
            candidate = Path.Combine(directory, suffixed);
        }

        return candidate;
    }

    /// <summary>Lists the databases SCDMS produced for this database: <c>.scdb</c> files and folders.</summary>
    private static IReadOnlyList<DatabaseBackupDescriptor> ReadLocalBackups(string directory, string database)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        List<DatabaseBackupDescriptor> backups =
        [
            .. Directory.EnumerateFiles(directory, "*.scdb", SearchOption.TopDirectoryOnly)
                .Select(file => DescribeLocalBackup(file, database, mode: null)),
            .. Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly)
                .Select(folder => DescribeLocalBackup(folder, database, mode: null))
        ];

        return [.. backups
            .OrderByDescending(backup => backup.CreatedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(backup => backup.Id, StringComparer.OrdinalIgnoreCase)];
    }

    private static DatabaseBackupDescriptor DescribeLocalBackup(string path, string database, BackupMode? mode)
    {
        bool isFile = File.Exists(path);
        return new DatabaseBackupDescriptor
        {
            Id = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            Database = database,
            Source = LocalSource,
            Kind = mode?.ToString() ?? string.Empty,
            Path = path,
            SizeBytes = isFile ? new FileInfo(path).Length : DirectorySize(path),
            CreatedUtc = isFile ? File.GetLastWriteTimeUtc(path) : Directory.GetCreationTimeUtc(path)
        };
    }

    /// <summary>Best-effort size of a directory-shaped backup; a file-size sum is not worth failing a list over.</summary>
    private static long DirectorySize(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static DatabaseBackupDescriptor ToServerDescriptor(BackupDescriptor backup, ViewerSessionState session) => new()
    {
        Id = backup.Id,
        Database = string.IsNullOrWhiteSpace(backup.Database) ? session.ServerDatabase ?? string.Empty : backup.Database,
        Source = ServerSource,
        // Keep the server's own spelling: a newer server may report a kind this client does not know.
        Kind = string.IsNullOrWhiteSpace(backup.RawKind) ? backup.Kind.ToString() : backup.RawKind,
        Path = string.IsNullOrWhiteSpace(backup.Path) ? null : backup.Path,
        SizeBytes = backup.SizeBytes,
        CreatedUtc = backup.CreatedUtc,
        BaseId = string.IsNullOrWhiteSpace(backup.BaseId) ? null : backup.BaseId
    };

    private static BackupKind ToClientBackupKind(DatabaseBackupKind kind) => kind switch
    {
        DatabaseBackupKind.Incremental => BackupKind.Incremental,
        DatabaseBackupKind.Differential => BackupKind.Differential,
        _ => BackupKind.Full
    };

    private static string SanitizeSegment(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (char character in value)
        {
            builder.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
        }

        return builder.Length == 0 ? "database" : builder.ToString();
    }

    private static DatabaseBackupOutcome Failed(string error) => new() { Success = false, Error = error };

    private static DatabaseRestoreOutcome FailedRestore(string backupId, string? database, string error) => new()
    {
        Success = false,
        Error = error,
        BackupId = backupId,
        Database = database
    };
}
