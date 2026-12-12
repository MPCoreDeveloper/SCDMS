using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// File-backed credential vault (ADR-0006): <c>vault.json</c> under the SCDMS data root, with every
/// secret protected through ASP.NET Core Data Protection.
/// </summary>
/// <remarks>
/// The Data Protection key ring is already persisted under <c>&lt;data root&gt;/dataprotection</c> with
/// the application name <c>SCDMS</c>, so the ciphertext is bound to the OS user (DPAPI on Windows) and
/// the file is written user-only on Unix. The vault therefore protects against other OS users, copied
/// data folders and backups — not against malware running as the same user.
/// </remarks>
public sealed class CredentialVault : IConnectionCredentialStore
{
    /// <summary>File name of the vault under the SCDMS data root.</summary>
    public const string FileName = "vault.json";

    private const string ProtectionPurpose = "SCDMS.CredentialVault.v1";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly IDataProtector _protector;
    private readonly ILogger<CredentialVault> _logger;
    private readonly string _vaultPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Initializes a new vault over the configured Data Protection key ring.</summary>
    /// <param name="dataProtectionProvider">Data Protection provider that protects every secret.</param>
    /// <param name="logger">Logger for vault diagnostics.</param>
    /// <param name="vaultPath">Vault file to use; defaults to <see cref="VaultPath"/>.</param>
    public CredentialVault(
        IDataProtectionProvider dataProtectionProvider,
        ILogger<CredentialVault> logger,
        string? vaultPath = null)
    {
        ArgumentNullException.ThrowIfNull(dataProtectionProvider);
        _protector = dataProtectionProvider.CreateProtector(ProtectionPurpose);
        _logger = logger;
        _vaultPath = vaultPath ?? VaultPath;
    }

    /// <summary>Absolute path of the vault file.</summary>
    public static string VaultPath => Path.Combine(ScdmsPaths.RootDirectory, FileName);

    /// <inheritdoc />
    public async ValueTask<string?> GetPasswordAsync(string targetKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKey);

        CredentialVaultDocument document = await LoadAsync(cancellationToken).ConfigureAwait(false);
        VaultCredential? entry = Find(document, targetKey);
        if (entry is null)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(entry.ProtectedSecret);
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or FormatException)
        {
            // The key ring no longer holds the key that wrote this entry (profile reset, copied vault).
            // Treat it as missing so the user is asked again instead of seeing a crash.
            _logger.LogWarning(
                "Credential vault entry for '{TargetKey}' cannot be unprotected; the Data Protection keys changed. Ask for the password again.",
                targetKey);
            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<StoredCredential>> ListAsync(CancellationToken cancellationToken = default)
    {
        CredentialVaultDocument document = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return [.. document.Entries
            .Select(entry => new StoredCredential
            {
                TargetKey = entry.TargetKey,
                Name = entry.Name,
                Source = entry.Source,
                Revealed = entry.RevealedAtUtc is not null,
                CreatedAtUtc = entry.CreatedAtUtc,
                RotatedAtUtc = entry.RotatedAtUtc
            })
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <inheritdoc />
    public async ValueTask StoreAsync(
        string targetKey,
        string name,
        string password,
        CredentialSource source,
        bool revealed,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CredentialVaultDocument document = await LoadAsync(cancellationToken).ConfigureAwait(false);
            List<VaultCredential> entries = [.. document.Entries.Where(entry => !IsTarget(entry, targetKey))];
            entries.Add(new VaultCredential
            {
                TargetKey = targetKey,
                Name = name,
                ProtectedSecret = _protector.Protect(password),
                Source = source,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                RotatedAtUtc = source == CredentialSource.Rotated ? DateTimeOffset.UtcNow : null,
                RevealedAtUtc = revealed ? DateTimeOffset.UtcNow : null
            });

            await WriteAsync(new CredentialVaultDocument { Entries = entries }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask ForgetAsync(string targetKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKey);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CredentialVaultDocument document = await LoadAsync(cancellationToken).ConfigureAwait(false);
            List<VaultCredential> entries = [.. document.Entries.Where(entry => !IsTarget(entry, targetKey))];
            if (entries.Count == document.Entries.Count)
            {
                return;
            }

            await WriteAsync(new CredentialVaultDocument { Entries = entries }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PendingCredentialReveal>> GetPendingRevealsAsync(CancellationToken cancellationToken = default)
    {
        CredentialVaultDocument document = await LoadAsync(cancellationToken).ConfigureAwait(false);
        List<PendingCredentialReveal> reveals = [];
        foreach (VaultCredential entry in document.Entries.Where(entry => entry.RevealedAtUtc is null))
        {
            try
            {
                reveals.Add(new PendingCredentialReveal(entry.TargetKey, entry.Name, _protector.Unprotect(entry.ProtectedSecret)));
            }
            catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or FormatException)
            {
                _logger.LogWarning(
                    "Generated password for '{TargetKey}' cannot be unprotected any more; it can no longer be revealed.",
                    entry.TargetKey);
            }
        }

        return reveals;
    }

    /// <inheritdoc />
    public async ValueTask MarkRevealedAsync(string targetKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKey);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CredentialVaultDocument document = await LoadAsync(cancellationToken).ConfigureAwait(false);
            VaultCredential? entry = Find(document, targetKey);
            if (entry is null || entry.RevealedAtUtc is not null)
            {
                return;
            }

            List<VaultCredential> entries = [.. document.Entries.Select(item =>
                IsTarget(item, targetKey) ? item with { RevealedAtUtc = DateTimeOffset.UtcNow } : item)];
            await WriteAsync(new CredentialVaultDocument { Entries = entries }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsTarget(VaultCredential entry, string targetKey) =>
        string.Equals(entry.TargetKey, targetKey, StringComparison.Ordinal);

    private static VaultCredential? Find(CredentialVaultDocument document, string targetKey) =>
        document.Entries.FirstOrDefault(entry => IsTarget(entry, targetKey));

    private async Task<CredentialVaultDocument> LoadAsync(CancellationToken cancellationToken)
    {
        string path = _vaultPath;
        if (!File.Exists(path))
        {
            return new CredentialVaultDocument();
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            _logger.LogWarning(exception, "Credential vault '{Path}' could not be read; continuing without stored passwords.", path);
            return new CredentialVaultDocument();
        }

        try
        {
            CredentialVaultDocument? document = JsonSerializer.Deserialize<CredentialVaultDocument>(json, SerializerOptions);
            return document ?? new CredentialVaultDocument();
        }
        catch (JsonException exception)
        {
            // Keep the unreadable file for inspection instead of silently overwriting user secrets.
            string backup = $"{path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            _logger.LogWarning(
                exception,
                "Credential vault '{Path}' is not valid JSON. It was moved to '{Backup}' and a new vault will be written on the next change.",
                path,
                backup);
            TryMove(path, backup);
            return new CredentialVaultDocument();
        }
    }

    private async Task WriteAsync(CredentialVaultDocument document, CancellationToken cancellationToken)
    {
        string path = _vaultPath;
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temporary = $"{path}.tmp";
        await File.WriteAllTextAsync(
            temporary,
            JsonSerializer.Serialize(document, SerializerOptions),
            cancellationToken).ConfigureAwait(false);

        if (!OperatingSystem.IsWindows())
        {
            // User-only on Unix; on Windows the file already lives in the user profile, whose ACL is
            // restricted to the current user (documented in docs/security.md).
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static void TryMove(string source, string destination)
    {
        try
        {
            File.Move(source, destination, overwrite: true);
        }
        catch (IOException)
        {
            // Best-effort: an unreadable vault is still better than deleting it.
        }
        catch (UnauthorizedAccessException)
        {
            // Same: leave the original file in place.
        }
    }
}
