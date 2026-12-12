using Microsoft.Extensions.Options;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Resolves the credential of every database SCDMS manages itself (ADR-0006).
/// </summary>
/// <remarks>
/// The vault is the source of truth: an existing entry wins, a new database gets a generated password
/// that is stored before the database is handed out, and a database that already exists without an
/// entry is <b>never</b> guessed at. The only migration is the opt-in probe of the legacy configured
/// default password, which is imported and flagged so the UI can keep asking for a rotation.
/// </remarks>
public sealed class DatabaseCredentialBootstrap(
    ISampleDatabaseCatalog databases,
    IConnectionCredentialStore credentials,
    IOptions<ScdmsOptions> options,
    ILogger<DatabaseCredentialBootstrap> logger)
{
    private readonly ISampleDatabaseCatalog _databases = databases;
    private readonly IConnectionCredentialStore _credentials = credentials;
    private readonly ScdmsOptions _options = options.Value;
    private readonly ILogger<DatabaseCredentialBootstrap> _logger = logger;

    /// <summary>Ensures the default local database exists and returns the credential to open it.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The resolved credential, or an unknown one when the vault cannot supply it.</returns>
    public Task<DatabaseCredential> EnsureDefaultAsync(CancellationToken cancellationToken = default) =>
        EnsureAsync(
            _databases.GetDefaultDatabasePath(),
            _options.DefaultDatabaseName,
            (password, token) => _databases.EnsureDefaultDatabaseAsync(password, token),
            cancellationToken);

    /// <summary>Ensures a built-in sample database exists and returns the credential to open it.</summary>
    /// <param name="sampleName">Sample database name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The resolved credential.</returns>
    public Task<DatabaseCredential> EnsureSampleAsync(string sampleName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sampleName);

        SampleDatabaseInfo sample = _databases.ListSamples()
            .FirstOrDefault(item => string.Equals(item.Name, sampleName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Unknown sample database '{sampleName}'.");

        return EnsureAsync(
            _databases.GetSampleDatabasePath(sample.Name),
            sample.DisplayName,
            (password, token) => _databases.EnsureSampleAsync(sample.Name, password, token),
            cancellationToken);
    }

    /// <summary>Records a password the user chose, after a successful connect or rotation.</summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <param name="name">Display name.</param>
    /// <param name="password">Password to protect and store.</param>
    /// <param name="source">How the credential entered the vault.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the vault file is written.</returns>
    public ValueTask RecordAsync(
        string targetKey,
        string name,
        string password,
        CredentialSource source,
        CancellationToken cancellationToken = default) =>
        _credentials.StoreAsync(targetKey, name, password, source, revealed: true, cancellationToken);

    /// <summary>Resolves the vault password of the default local database, for the MCP bootstrap.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The password, or null when the vault has none.</returns>
    public ValueTask<string?> GetDefaultPasswordAsync(CancellationToken cancellationToken = default) =>
        _credentials.GetPasswordAsync($"local:{_databases.GetDefaultDatabasePath()}", cancellationToken);

    private async Task<DatabaseCredential> EnsureAsync(
        string path,
        string displayName,
        Func<string, CancellationToken, Task> create,
        CancellationToken cancellationToken)
    {
        string targetKey = $"local:{path}";

        string? stored = await _credentials.GetPasswordAsync(targetKey, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(stored))
        {
            bool legacy = await IsLegacyDefaultAsync(targetKey, cancellationToken).ConfigureAwait(false);
            return new DatabaseCredential
            {
                TargetKey = targetKey,
                Password = stored,
                UsesLegacyDefaultPassword = legacy
            };
        }

        if (Directory.Exists(path) || File.Exists(path))
        {
            return await MigrateLegacyAsync(path, displayName, targetKey, cancellationToken).ConfigureAwait(false);
        }

        string generated = DatabasePasswordGenerator.Create();
        await create(generated, cancellationToken).ConfigureAwait(false);
        await _credentials
            .StoreAsync(targetKey, displayName, generated, CredentialSource.Generated, revealed: false, cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation(
            "Created database '{Path}' with a generated password; the studio shows it once.",
            path);

        return new DatabaseCredential { TargetKey = targetKey, Password = generated };
    }

    private async Task<DatabaseCredential> MigrateLegacyAsync(
        string path,
        string displayName,
        string targetKey,
        CancellationToken cancellationToken)
    {
        string? legacyPassword = string.IsNullOrWhiteSpace(_options.DefaultDatabasePassword)
            ? null
            : _options.DefaultDatabasePassword;

        if (legacyPassword is not null
            && await _databases.CanOpenAsync(path, legacyPassword, cancellationToken).ConfigureAwait(false))
        {
            await _credentials
                .StoreAsync(targetKey, displayName, legacyPassword, CredentialSource.MigratedLegacyDefault, revealed: true, cancellationToken)
                .ConfigureAwait(false);
            _logger.LogWarning(
                "Database '{Path}' still uses the well-known default password. It was imported into the credential vault; rotate it from the studio.",
                path);

            return new DatabaseCredential
            {
                TargetKey = targetKey,
                Password = legacyPassword,
                UsesLegacyDefaultPassword = true
            };
        }

        _logger.LogWarning(
            "Database '{Path}' exists but the credential vault has no entry for it. Ask the user for the master password; it is never guessed.",
            path);
        return DatabaseCredential.Unknown(targetKey);
    }

    private async ValueTask<bool> IsLegacyDefaultAsync(string targetKey, CancellationToken cancellationToken)
    {
        IReadOnlyList<StoredCredential> entries = await _credentials.ListAsync(cancellationToken).ConfigureAwait(false);
        return entries.Any(entry =>
            string.Equals(entry.TargetKey, targetKey, StringComparison.Ordinal)
            && entry.Source == CredentialSource.MigratedLegacyDefault);
    }
}
