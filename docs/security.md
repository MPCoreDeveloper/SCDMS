# Security notes

## Database passwords (credential vault)

SCDMS no longer ships a default database password. Every database it creates itself gets a strong random
password (`DatabasePasswordGenerator`: 32 characters from a 128-bit draw), and that password is kept in the
**credential vault**: `<data root>/vault.json`, one entry per connection identity
(`local:<path>` / `server:<host>:<port>/<db>`).

- The password itself is never written to the vault in plaintext. Each entry stores
  `IDataProtector.Protect(password)` with the purpose `SCDMS.CredentialVault.v1`, using the Data Protection
  key ring under `<data root>/dataprotection` (`SetApplicationName("SCDMS")`).
- On Windows those keys are encrypted with **DPAPI (current user)**; on Linux/macOS the key files and the
  vault are written user-only (`chmod 600`). On Windows the vault lives in the user profile, whose ACL is
  already restricted to that user.
- A generated password is shown **once** in the studio (reveal banner, copyable) until the user confirms it.
  Afterwards the vault can still auto-connect, but the plaintext is not displayed again.
- `Remember this password` on the connect form stores a password the user typed; `Forget` removes it. Forgetting
  never touches the database — it only drops the stored key.
- Existing databases that still use the legacy `scdb` password are imported into the vault with
  `source = migrated-legacy-default`; the studio keeps warning to rotate them. A database whose password the
  vault does not know is never guessed: the user is asked.

### Back up the vault with the databases

`vault.json` **and** `dataprotection/` are as important as the data files: without them the stored passwords
cannot be decrypted, and the databases themselves cannot be opened. Copy all three together (data root,
`vault.json`, `dataprotection/`). The vault is machine/user-bound on purpose — a copied data folder cannot be
opened elsewhere without the password.

### What it protects against

| Threat | Covered |
|---|---|
| Another OS user reading the data folder, a backup or a synced copy | ✅ (DPAPI / user-only files) |
| A leaked repository or log with credentials | ✅ (nothing is stored in the repo or logged) |
| Malware running as the same user | ❌ — same trade-off as browser and Git credential stores |
| A forgotten master password | ❌ — AES-256-GCM has no recovery path by design |

## Master-password rotation

Both storage layouts rotate in-process since SharpCoreDB 2.3.12 fixed the directory handle release (#663):
a single-file database (`.scdb`) re-wraps its data key, while a directory database is rewritten through the
engine's logical copy into a sibling directory and swapped in. After a successful rotation the studio drops
the session and reconnects with the new password. See
[ADR-0006](adr/0006-credential-vault.md#rotating-a-directory-database).

## Other surfaces

- HTTPS uses a locally generated self-signed certificate (`certs/localhost.pfx`, password in
  `certs/localhost.pfx.key`), regenerated per data root.
- SQL never runs with interpolated user input: identifiers are validated against live metadata and values are
  bound as parameters. Safe Mode requires an explicit confirmation for destructive statements.
- API endpoints are same-origin only and state-changing calls require the antiforgery token that the page
  embeds in `meta[name='scdb-request-verification-token']`.
