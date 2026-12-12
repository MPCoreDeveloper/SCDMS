# ADR-0006: Credential vault with generated database passwords

- Status: Accepted
- Date: 2026-12-12

## Context

SCDMS creates the default `scdb` database and the built-in sample databases itself, and until now it
did so with the well-known password `scdb` (`ScdmsOptions.DefaultDatabasePassword`). Recent
connections never stored a password, so every restart re-used that constant. Two consequences were
observed in practice:

- Every fresh installation shipped the same master password, i.e. the encryption at rest protected
  nothing against anybody who knows the public default.
- When a user rotated the master password (or connected with a password of their own), the next
  start failed with `Failed to decrypt database metadata` and there was no way to recover it: the
  password lived nowhere. Investigation on 2026-12-12 confirmed this is a key mismatch, not
  corruption — two sister databases created by the same app version opened fine with `scdb`, the
  affected one did not open with any engine version from 1.9.3 through 2.3.11.

A local-first studio therefore needs a **credential vault**: a single place that owns the passwords
of the databases SCDMS manages, generates strong ones for new databases, optionally protects them
with the operating system, and lets the user rotate them.

## Decision

1. **No default password.** `scdb` is no longer used to create anything. On first start SCDMS
   generates a password per managed database (`DatabasePasswordGenerator`: 32 characters from a
   128-bit random draw over an unambiguous alphabet).
2. **One vault file** at `<data root>/vault.json` (next to `settings.json`), written by
   `CredentialVault` behind `IConnectionCredentialStore`. Entries are keyed by the existing
   credential-free `ConnectionTargetKey` (`local:<path>` / `server:host:port/db`), so the vault and
   the workspace scope agree on identity.
3. **OS-backed protection by default.** Secrets are stored as `IDataProtector.Protect(password)` with
   purpose `SCDMS.CredentialVault.v1`; the Data Protection key ring is already persisted under
   `<data root>/dataprotection` with `SetApplicationName("SCDMS")`, which means DPAPI (current user)
   on Windows and user-only file permissions on Linux/macOS. No new passphrase has to be remembered
   for the common case.
4. **The generated password is shown once.** A generated entry starts with `revealedAtUtc = null`;
   the UI shows it (with copy) until the user confirms they stored it, then marks it revealed. The
   plaintext is decrypted on demand from the vault and never written anywhere else.
5. **Databases are created from the vault.** Default and sample databases are ensured through
   `DatabaseCredentialBootstrap`: it reuses the vault entry when present, generates + stores one for a
   new database, and **never guesses** for a database that already exists without an entry.
6. **Legacy migration, not silent breakage.** For a database that exists without an entry, the
   bootstrap tries the legacy configured default (`DefaultDatabasePassword`, historically `scdb`)
   exactly once. If it opens, the password is imported with `source = migrated-legacy-default` and the
   UI keeps warning that a well-known password is in use; if it does not, the database is reported as
   *password unknown* and the user is asked, never overwritten.
7. **Rotation updates the vault.** `POST /api/database/password` still performs the engine rotation
   (`DatabaseFactory.ChangePassword`) and now stores the new password in the vault in the same step.
8. **Forgetting is not deleting.** `Forget` removes the vault entry only; the database and its
   password stay untouched.

Out of scope for this record (documented follow-ups): a KeePass-style passphrase-unlocked vault for
portable/backup use, and an OS credential-manager backend (Windows Credential Manager / Keychain /
libsecret). Both fit behind `IConnectionCredentialStore` without changing callers.

## Known limitation: rotating a directory database

The vault follows a successful rotation, but the **engine** currently refuses the rotation itself once
the process has opened the database: `DatabaseFactory.CreateWithOptions` keeps the database directory
locked after the returned handle is disposed, and the directory swap at the end of the directory-layout
`ChangePassword` then fails with `Access to the path … is denied`. Reproduced outside SCDMS with a bare
`AddSharpCoreDB` container:

```csharp
var factory = new DatabaseFactory(provider);
var database = factory.CreateWithOptions(path, password, DatabaseOptions.CreateDirectoryDefault());
await ((IAsyncDisposable)database).DisposeAsync();
Directory.Move(path, path + "-moved");   // IOException: Access to the path … is denied
```

Consequences: single-file (`.scdb`) rotation re-wraps the data key and works; directory rotation only
succeeds in a process that has not opened that database (verified from a stopped app). Follow-up: fix the
handle release in SharpCoreDB, then the studio's in-process rotation works unchanged. Tracked upstream as
[SharpCoreDB #663](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/663). Until then the studio
surfaces the engine error verbatim, and recreating a database (or rotating it while SCDMS is stopped)
remains the workaround.

## Consequences

- A fresh installation no longer has a publicly known password, and the user is told the generated
  one exactly once.
- Auto-connect keeps working without prompts, because the vault is unlocked by the OS identity.
- Losing the vault file (or the Data Protection keys) means losing the stored passwords; the
  databases remain encrypted with them, so the user must know the password. This is the same trade-off
  Chrome, VS Code and Git Credential Manager make, and it must be stated in the UI and docs.
- The vault protects against other OS users, copied data folders and backups — **not** against
  malware running as the same user. Documented in `docs/security.md`.
- Existing installations migrate transparently when they still use `scdb`; otherwise they are asked,
  which is exactly the failure mode that started this record.

## Verification

- Unit tests: generator entropy/alphabet, vault round-trip, tamper detection, corrupt-file recovery,
  no plaintext on disk, reveal flag, migration source.
- E2E: a fresh data root starts with a generated password and the reveal banner; `remember password`
  and rotation survive a restart.
