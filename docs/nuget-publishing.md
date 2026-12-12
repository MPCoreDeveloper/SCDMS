# Publishing `SCDMS.Aspire.Hosting` to NuGet.org (trusted publishing)

The [NuGet workflow](../.github/workflows/publish-nuget.yml) publishes the `SCDMS.Aspire.Hosting`
package to nuget.org **without a stored API key**. GitHub Actions receives an OIDC token for the job,
[`NuGet/login`](https://github.com/NuGet/login) exchanges that token at
`https://www.nuget.org/api/v2/token` for a temporary API key, and that key performs the push.

```text
GitHub Actions job ──OIDC token──► NuGet/login ──► nuget.org (policy check)
                                                        │
                                    temporary API key ◄─┘  (1 hour, single use)
                                          │
                                          └──► dotnet nuget push SCDMS.Aspire.Hosting.<version>.nupkg
```

Consequences worth knowing:

- **One token, one key.** The key is requested in the step right before the push; it expires after one hour.
- **No secret at all.** No `NUGET_API_KEY` and no `NUGET_USER` secret: the only identity value the
  action needs is the public nuget.org account name, taken from the `NUGET_USER` repository
  **variable** and defaulting to `MPCoreDeveloper` (the same convention as SharpCoreDB's
  `publish.yml`). An old long-lived API key on nuget.org can be revoked.
- **Symbols ride along.** `dotnet nuget push` also pushes the sibling `.snupkg` unless `--no-symbols` is given.

## What the nuget.org policy must contain

Create it on nuget.org under **username → Trusted Publishing** and keep it in sync with the workflow
file. All GitHub values are matched case-insensitively, but they must be the real names:

| Policy field | Value for this repo | Notes |
|---|---|---|
| Publisher | `GitHub Actions` | GitHub OIDC provider |
| Repository Owner | `MPCoreDeveloper` | organization/user that owns the repo |
| Repository | `SCDMS` | must be the GitHub repo name, **not** the policy name |
| Workflow File | `publish-nuget.yml` | file name only — `.github/workflows/` is implied |
| Environment | *(empty)* | if you set one here, add `environment: <name>` to the `publish` job |

> ℹ️ `Repository` is the GitHub **slug** as it appears in the URL — `MPCoreDeveloper/SCDMS` — not the
> expansion of the project acronym (*S*harp *C*ore *DB* *M*anagement *S*ystem → "SCDBMS"). A repository
> named `SCDBMS` does not exist (api.github.com returns 404), so a policy filled in with that value
> never matches the OIDC claim `repository = MPCoreDeveloper/SCDMS`. The policy *name*
> (`SCDBMSPolicy`) is free text and irrelevant to the match.

> ⚠️ The workflow file **must** be named `publish-nuget.yml`. The OIDC token embeds the workflow
> path, so renaming the file (or publishing from another workflow) fails the policy check. If you
> rename it, update the policy first.

Scopes decide *what* the policy may do (publish new packages, publish new versions of existing
packages). Publishing a **new version** of `SCDMS.Aspire.Hosting` therefore needs the matching scope
for that package glob, not only "publish new packages".

Private repositories: a fresh policy can start as *temporarily active for 7 days*; it becomes
permanently active after the first successful publish (nuget.org then knows the GitHub repo/owner
IDs).

## The workflow

Triggers: tag push (`v*`) and manual `workflow_dispatch`.

1. `Compute version from git tag` — `v1.2.0` → `1.2.0`, validated against a semver-ish pattern.
   A manual run may pass `version`; without it the fallback is `1.0.0.0`.
2. `Pack SCDMS.Aspire.Hosting` — `dotnet pack` into `./artifacts` (the `.csproj` already sets
   `IncludeSymbols`/`Snupkg`).
3. `NuGet login (OIDC → temporary API key)` — `NuGet/login@v1`, `with: user: <nuget.org account name>`
   (`vars.NUGET_USER`, falling back to `MPCoreDeveloper`). Output: `steps.login.outputs.NUGET_API_KEY`.
4. `Push to NuGet.org` — `dotnet nuget push ./artifacts/*.nupkg --source https://api.nuget.org/v3/index.json --skip-duplicate`.

### Verifying the setup without publishing

Run **Actions → Publish NuGet → Run workflow** with `dry_run` checked. That packs the package and
performs the OIDC exchange (= validates the policy end-to-end), but skips the push. A green run means
the policy, workflow name, owner and repository all match.

A normal release is still just a tag:

```bash
git tag v1.2.0
git push origin v1.2.0
```

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `NuGet/login` fails with 401/403 and mentions the policy/claims | Policy mismatch. Compare owner, repository (`SCDMS`), workflow file name (`publish-nuget.yml`) and environment with the table above. |
| `NuGet/login` reports an unknown user | `user:` must be the nuget.org **account name**, not the e-mail address. Set the `NUGET_USER` repository variable (it defaults to `MPCoreDeveloper`, so normally nothing to do). |
| Login succeeds, push returns `401 (Unauthorized)` | The temporary key expired (>1 hour between login and push) or was already used. Re-run the job. |
| Push returns `403` "not allowed to publish/…" | The policy's **scopes** don't cover this package/version. Add the scope for `SCDMS.Aspire.Hosting`. |
| Push returns `409 Conflict` | The version is already on nuget.org; `--skip-duplicate` turns this into a warning, so the run stays green. Bump the tag. |
| Policy shows "temporarily active" | First publish from a private repo: publish once within 7 days to activate it permanently (or restart the window). |

## Local dry run (no publishing)

```bash
dotnet pack src/SCDMS.Aspire.Hosting/SCDMS.Aspire.Hosting.csproj \
  -c Release -o ./artifacts /p:Version=1.2.0-local
ls ./artifacts   # SCDMS.Aspire.Hosting.1.2.0-local.nupkg + .snupkg
```
