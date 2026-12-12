using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class CredentialVaultTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "scdms-vault-tests",
        Guid.NewGuid().ToString("N"));

    private string VaultFile => Path.Combine(_directory, "vault.json");

    private CredentialVault CreateVault(IDataProtectionProvider? provider = null) =>
        new(provider ?? new EphemeralDataProtectionProvider(), NullLogger<CredentialVault>.Instance, VaultFile);

    [Fact]
    public async Task Store_then_get_roundtrips_and_never_writes_the_plaintext()
    {
        CredentialVault vault = CreateVault();

        await vault.StoreAsync("local:/data/scdb", "scdb", "S3cret-Passw0rd", CredentialSource.Generated, revealed: false);

        Assert.Equal("S3cret-Passw0rd", await vault.GetPasswordAsync("local:/data/scdb"));
        string json = await File.ReadAllTextAsync(VaultFile);
        Assert.DoesNotContain("S3cret-Passw0rd", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Store_replaces_the_previous_password_for_the_same_target()
    {
        CredentialVault vault = CreateVault();
        await vault.StoreAsync("local:/data/scdb", "scdb", "first", CredentialSource.Generated, revealed: true);
        await vault.StoreAsync("local:/data/scdb", "scdb", "second", CredentialSource.Rotated, revealed: true);

        Assert.Equal("second", await vault.GetPasswordAsync("local:/data/scdb"));
        StoredCredential entry = Assert.Single(await vault.ListAsync());
        Assert.Equal(CredentialSource.Rotated, entry.Source);
    }

    [Fact]
    public async Task Forget_removes_the_entry_and_leaves_a_readable_vault()
    {
        CredentialVault vault = CreateVault();
        await vault.StoreAsync("local:/data/a", "a", "pw", CredentialSource.User, revealed: true);

        await vault.ForgetAsync("local:/data/a");

        Assert.Null(await vault.GetPasswordAsync("local:/data/a"));
        Assert.Empty(await vault.ListAsync());
        Assert.Empty(await vault.GetPendingRevealsAsync());
    }

    [Fact]
    public async Task A_different_key_ring_lists_the_entry_but_cannot_read_it()
    {
        await CreateVault().StoreAsync("local:/data/a", "a", "pw", CredentialSource.User, revealed: true);

        CredentialVault otherKeyRing = CreateVault(new EphemeralDataProtectionProvider());

        Assert.Null(await otherKeyRing.GetPasswordAsync("local:/data/a"));
        Assert.Single(await otherKeyRing.ListAsync());
        Assert.Empty(await otherKeyRing.GetPendingRevealsAsync());
    }

    [Fact]
    public async Task Generated_passwords_stay_pending_until_the_user_confirms()
    {
        CredentialVault vault = CreateVault();
        await vault.StoreAsync("local:/data/a", "a", "generated-pw", CredentialSource.Generated, revealed: false);

        PendingCredentialReveal reveal = Assert.Single(await vault.GetPendingRevealsAsync());
        Assert.Equal("generated-pw", reveal.Password);
        Assert.False(Assert.Single(await vault.ListAsync()).Revealed);

        await vault.MarkRevealedAsync("local:/data/a");

        Assert.Empty(await vault.GetPendingRevealsAsync());
        Assert.True(Assert.Single(await vault.ListAsync()).Revealed);
    }

    [Fact]
    public async Task An_unreadable_vault_is_set_aside_and_rebuilt()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(VaultFile, "{ this is not json");
        CredentialVault vault = CreateVault();

        Assert.Empty(await vault.ListAsync());

        await vault.StoreAsync("local:/data/a", "a", "pw", CredentialSource.User, revealed: true);

        Assert.Equal("pw", await vault.GetPasswordAsync("local:/data/a"));
        Assert.Single(Directory.GetFiles(_directory, "vault.json.corrupt-*"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
