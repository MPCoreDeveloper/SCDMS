# SCDMS + SharpCoreDB in containers — run & test guide

This guide explains how to run **SCDMS** (the web database studio) together with a
**SharpCoreDB server** using the two container-based options the project ships, and how to
**test the whole thing yourself**:

| Option | What you get | Where it lives | Best for |
|---|---|---|---|
| **A. Docker Compose** | SharpCoreDB server + SCDMS + TLS-terminating reverse proxy | [`samples/docker/`](../samples/docker/) (Caddy, auto-TLS) — alternatives: [`samples/yarp/`](../samples/yarp/) (.NET) and [`samples/haproxy/`](../samples/haproxy/) | Production-style deployments; teams with real domain names |
| **B. .NET Aspire** | SharpCoreDB server + SCDMS as one Aspire app (Aspire dashboard, resources, endpoints) | `SCDMS.Aspire.Hosting` package + [`examples/Aspire/SCDMS.AppHost`](../examples/Aspire/SCDMS.AppHost/) | Local development & cloud-native orchestration |

Both topologies share the same data path:

```text
Browser ──► SCDMS (web UI) ──gRPC/TLS──► SharpCoreDB server
                    │                          │
              plain HTTP :8080            gRPC :5001  (TLS only)
              (TLS at reverse proxy       + HTTPS API :8443
               in production)
```

All SCDMS ⇄ SharpCoreDB data traffic flows over **gRPC**. SCDMS never talks to the server's
HTTPS management API.

---

## 1. Read this first: how TLS works (it decides what you can test)

- The SharpCoreDB server **only speaks TLS 1.2+** and refuses to start without a certificate
  and a JWT secret (`Server__Security__*` settings).
- SCDMS runs **plain HTTP on port 8080** inside a container. In production a reverse proxy
  terminates TLS for the browser.
- When SCDMS connects to the server over gRPC it **validates the server's certificate against
  the OS trust store**. No "skip certificate verification" switch exists.

Consequences for testing:

| Scenario | Container health | SCDMS auto-connect |
|---|---|---|
| Compose with **public domain** | ✅ Works | ✅ Works — the proxy serves a publicly trusted certificate |
| Compose/Aspire with `localhost` + self-signed dev cert | ✅ Works | ⚠️ Fails certificate validation; the browser also warns |
| Server container + SCDMS **run on the host** with a **trusted** dev cert | ✅ Works | ✅ Works — this is the recipe in §5 |

The recipes below verify the container and the wiring. Server mode is complete against the 2.3.22 image (the gRPC metadata contract is verified with `tools/ServerProbe`, 22 checks, against the 2.3.17 image and unchanged in 2.3.18–2.3.22):
`Connect` issues a JWT, and queries, parameters, schema metadata (`GetSchema`), the table preview and
**real transactions** all run over gRPC — provided SCDMS trusts the certificate the gRPC endpoint serves
and the credentials match a server account. Because transactions truly enlist statements, server-side
staged editing works too: a changeset is applied in one server transaction and a failure rolls it back.

---

## 2. Prerequisites

- **Docker** (Docker Desktop or a Linux engine) with the `docker compose` plugin, engine running.
- **.NET 11 SDK** (the repo's `global.json` pins `11.0.100`).
- Ports free: `80`/`443` (Compose/Caddy), `5001`/`8443` (server), `8080` (SCDMS),
  plus dynamically allocated Aspire ports.
- Container images:

  - `ghcr.io/mpcoredeveloper/sharpcoredb-server` — **published** (`2.3.22` / `latest`; `2.3.21`, `2.3.20`,
    `2.3.19`, `2.3.18`, `2.3.17`, `2.3.16`, `2.3.15`, `2.3.14`, `2.3.13`, `2.3.12` and `2.3.11` are the earlier tags; `latest` pointed at `2.1.4` before
    2026-12-04 because no `v*` tag made the Docker workflow run). SCDMS pins the image to `2.3.22`, matching the
    local embedded engine/provider, the network client and the `SharpCoreDB.Aspire.Hosting` package —
    that package requires `Aspire.Hosting` 17.0.0+ since 2.2.0, so SCDMS and the AppHost pin Aspire
    **17.0.2**.

  > **2.3.22 image notes:** 2.3.17 removed the embedded WebAdmin portal from the server (SCDMS is the
  > studio), reports computed and identity columns with their expression, storage, generation and
  > boundaries, and lists sequences through `GetSchema(include_sequences)`; 2.3.18 adds the opt-in multi-writer engine and the PostgreSQL-wire feature pass, 2.3.19 carries `ConcurrencyMode` through the ADO.NET provider and records the multi-writer layout, and 2.3.20 runs MVCC transactions, guards the layout both ways and adds `DatabaseFactory.ConvertToMultiWriter`; 2.3.21 makes transaction recovery crash-atomic on both layouts and adds covering-index INCLUDE DDL; 2.3.22 normalizes SQL comments and trailing semicolons, runs DDL inside transactions, adds SQL/JSON and covering/filtered indexes, converges the WHERE/unique paths and hardens the PostgreSQL wire (TLS, SCRAM-SHA-256, RBAC/RLS), without changing that contract. SCDMS defaults to HTTP/2 (`SCDMS__DefaultServerPreferHttp3=false`) because
  > the samples publish TCP only (no UDP/QUIC). The image starts from its shipped configuration — the
  > duplicate-`master` startup failure of 2.3.1 is fixed, so no `Server__SystemDatabases__*` override
  > is needed. It ships the development accounts `admin`, `writer` and `reader`, and it rejects an
  > empty password with `InvalidCredentials`, so set `SDB_USERNAME`/`SDB_PASSWORD` (compose) or
  > `SCDMS__DefaultServerUsername`/`SCDMS__DefaultServerPassword`. 2.3.5 rolls a session's storage
  > transaction back on **every** removal path (Disconnect, the 30-minute expiry sweep, quota cleanup
  > and REST), so a client that disappears without disconnecting can no longer block later
  > `BeginTransaction` calls for the life of the process
  > ([#563](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/563) is fixed); at worst it holds
  > the single storage transaction until its session expires. 2.3.6 additionally ends the session when
  > the client closes the connection (`CloseAsync`/`DisposeAsync`), so a graceful close releases the
  > transaction immediately instead of waiting for the sweep
  > ([#566](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/566) is fixed), and the engine
  > assembly reports its real version again. 2.3.9 adds the catalog persistence the metadata route
  > depends on: CHECK constraints, views, stored procedures and declared indexes survive a reopen on
  > both storage layouts, so a server-side `GetSchema` describes the same table on every call and a
  > reopened database no longer accepts rows its own `CHECK` constraints reject.
  - `ghcr.io/mpcoredeveloper/scdms` — built on `v*` tags. **Not published yet** → build locally:

    ```bash
    cd <repo-root>/SCDMS
    docker build -t ghcr.io/mpcoredeveloper/scdms:latest .
    ```

---

## 3. Option A — Docker Compose (production sample)

The primary sample in [`samples/docker/`](../samples/docker/) runs SharpCoreDB server, SCDMS and
**Caddy** (automatic Let's Encrypt TLS). Two drop-in alternatives with the identical topology and
wiring — but manual certificate provisioning instead of automatic TLS — are in
[`samples/yarp/`](../samples/yarp/) (all-.NET) and [`samples/haproxy/`](../samples/haproxy/)
(industry-standard HAProxy).

```text
Browser ──HTTPS (public cert)──► Caddy ──HTTP──► scdms:8080
SCDMS   ──gRPC https://<GRPC_DOMAIN>──► Caddy ──gRPC/TLS──► sharpcoredb:5001
```

### 3.1 Configure

```bash
cd samples/docker
cp .env.example .env        # PowerShell: Copy-Item .env.example .env
```

Edit `.env`:

| Variable | Value |
|---|---|
| `SCDMS_DOMAIN` | public hostname for the SCDMS UI, e.g. `scdms.example.com` |
| `GRPC_DOMAIN` | public hostname for the gRPC endpoint, e.g. `scdb.example.com` |
| `ACME_EMAIL` | your e-mail (Let's Encrypt notifications) |
| `SERVER_TLS_CERT_PATH` | `/app/certs/server.pfx` (keep default) |
| `SERVER_JWT_SECRET` | **random secret ≥ 32 characters** |
| `SDB_USERNAME` / `SDB_PASSWORD` | login SCDMS uses against the server |

### 3.2 Provide the server certificate

Place the server TLS certificate in `./server-certs/`. For testing you can create a development
PFX (see the SharpCoreDB
[`QUICKSTART.md`](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/server/QUICKSTART.md)
for the authoritative dev-cert instructions):

```bash
mkdir -p server-certs
dotnet dev-certs https -ep server-certs/server.pfx -p devonly --trust
```

> A self-signed dev certificate only works for **local** testing. For the fully working Compose
> experience you need a real public domain so Let's Encrypt can issue a publicly trusted
> certificate — then SCDMS can validate it.

### 3.3 Start & verify

```bash
docker compose up -d
docker compose ps                      # all three services "healthy"
```

Health checks (run from `samples/docker/`):

```bash
# SCDMS internal health (inside its container)
docker compose exec scdms curl -fs http://localhost:8080/health

# SharpCoreDB server health (inside its container, self-signed = -k)
docker compose exec sharpcoredb curl -fsk https://localhost:8443/api/v1/health

# Logs
docker compose logs -f scdms
```

Expected results:

- `docker compose ps` shows `caddy`, `scdms`, `sharpcoredb` all `healthy` (give it ~30-60 s).
- Open `https://<SCDMS_DOMAIN>` — the SCDMS UI loads and auto-connects to the server: the status bar
  shows `<GRPC_DOMAIN>:443/master`, the object explorer lists the server tables and the SQL editor
  runs queries. Transactions stay unavailable for server connections (see §1).
- `sharpcoredb` log line: `🚀 Primary protocol (flagship): gRPC … Endpoint: https://0.0.0.0:5001`.

### 3.4 Local-only smoke test (no public domain)

Point the browser at `https://localhost` instead and accept the browser warning. The
**containers** will still be healthy and the SCDMS UI reachable, but SCDMS's automatic gRPC connect
fails certificate validation: it validates the endpoint certificate against the OS trust store, and
Caddy's internal CA is not in it. Run SCDMS on the host instead (§5), where the server certificate is
a trusted `dotnet dev-certs` certificate.

### 3.5 Stop

```bash
docker compose down        # add -v to also delete the data volumes
```

### 3.6 Proxy alternatives: YARP & HAProxy

Prefer a different proxy than Caddy? Two drop-in samples with the identical wiring are included:

**YARP — all-.NET** ([`samples/yarp/`](../samples/yarp/)): builds a small `Yarp.ReverseProxy`
2.3.0 proxy on Kestrel (~150 lines of C#, host-based routes). TLS is terminated with a mounted
PFX; the proxy skips certificate validation only towards the *internal* server
(`DangerousAcceptAnyServerCertificate`, mirroring Caddy's `tls_insecure_skip_verify`).

```bash
cd samples/yarp
cp .env.example .env                       # set SCDMS_DOMAIN/GRPC_DOMAIN (localhost for local tests)
mkdir -p server-certs
dotnet dev-certs https -ep server-certs/server.pfx -p devonly
docker compose up -d --build               # builds the yarp proxy image
```

**HAProxy — industry standard** ([`samples/haproxy/`](../samples/haproxy/)): the most widely
deployed proxy/load balancer; SNI-based routing in `haproxy.cfg`. TLS is terminated with a
mounted **PEM** (private key + certificate):

```bash
cd samples/haproxy
cp .env.example .env                       # set SCDMS_DOMAIN/GRPC_DOMAIN (localhost for local tests)
mkdir -p server-certs
dotnet dev-certs https -ep server-certs/server.pfx -p devonly
openssl pkcs12 -in server-certs/server.pfx -out server-certs/haproxy.pem -nodes -passin pass:devonly
docker compose up -d
```

For **fully automatic** Let's Encrypt certificates the same folder ships an ACME variant
(`docker-compose.acme.yml`): HAProxy answers `http-01` challenges via the janeczku Lua plugin, a
certbot companion issues/renews the certificate, and the entrypoint reloads gracefully when the
PEM changes. Requires publicly reachable domains + ports 80/443 — see
[`samples/haproxy/README.md`](../samples/haproxy/README.md).

Caddy is the only proxy with certificate management built in; the HAProxy ACME variant automates
it as well. SCDMS always validates the proxy's *public* certificate — for a fully green local
data-path test use the trusted-dev recipe (§5). Full details:
[`samples/yarp/README.md`](../samples/yarp/README.md) and
[`samples/haproxy/README.md`](../samples/haproxy/README.md).

---

## 4. Option B — .NET Aspire (SCDMS.Aspire.Hosting)

The AppHost example in
[`examples/Aspire/SCDMS.AppHost`](../examples/Aspire/SCDMS.AppHost/) is backed by the
**`SCDMS.Aspire.Hosting`** NuGet package (`AddSharpCoreDB` + `AddSCDMS` + `WithGrpcReference`).
You can use the same package in your own Aspire app.

### 4.1 Prepare images & certificate

```bash
cd <repo-root>/SCDMS

# 1) SCDMS image (until the official image is published)
docker build -t ghcr.io/mpcoredeveloper/scdms:latest .

# 2) Pull the published server image
docker pull ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.22

# 3) Development certificate for the server container
cd examples/Aspire/SCDMS.AppHost
mkdir -p certs
dotnet dev-certs https -ep certs/server.pfx -p devonly
```

The AppHost automatically mounts `certs/server.pfx` when present and points
`Server__Security__TlsCertificatePath` at it. It also uses a dev JWT secret — override with the
`SCDMS_SERVER_JWT_SECRET` environment variable if you want your own (≥ 32 chars).

### 4.2 Run the AppHost

```bash
dotnet run     # from examples/Aspire/SCDMS.AppHost
```

The Aspire dashboard opens in the browser. Expect:

- Two resources: **`db`** (SharpCoreDB server; endpoints `grpc`, `https`) and **`admin`**
  (SCDMS; endpoint `http`), both **Running**.
- Click `admin` → open the **http** endpoint to see the SCDMS web UI.
- SCDMS has received the gRPC link as environment variables. Verify:

```bash
# find the SCDMS container created by Aspire
docker ps --format '{{.Names}}\t{{.Image}}' | grep scdms
docker inspect <container-name> --format '{{range .Config.Env}}{{println .}}{{end}}' | grep '^SCDMS__'
```

You should see `SCDMS__DefaultServerHost`, `SCDMS__DefaultServerPort`,
`SCDMS__DefaultServerUseSsl=true`, `SCDMS__DefaultServerAutoConnect=true` plus the container
defaults (`SCDMS__EnableHttps=false`, `SCDMS__DataDirectory=/app/data`, …).

> With the self-signed dev certificate, SCDMS *inside* the container cannot validate the server
> certificate, so auto-connect reports a TLS/certificate error even though the wiring (see the
> environment variables above) is correct. Mount a trusted certificate, or verify the data path with
> §5 (SCDMS on the host, trusted dev certificate). The AppHost passes
> `SCDMS__DefaultServerUsername` and — when you set the `SCDMS_SERVER_PASSWORD` environment variable —
> the matching password.

### 4.3 Stop

Stop the AppHost with `Ctrl+C` in the terminal. Containers are removed automatically
(`docker ps` afterwards should no longer list them).

---

## 5. Verify the server container and the full data path (recommended local recipe)

This runs the published server container and SCDMS on the host, where the dev certificate is trusted,
so the whole gRPC data path works: connect, query, metadata and preview. `tools/ServerProbe` repeats
the SCDMS calls without a browser.

> Run the commands below from `samples/docker/` (where §3.2 created `server-certs/server.pfx`),
> or change the `-v` source so it points at whichever folder holds your PFX (e.g. the AppHost
> `certs/` directory from §4.1).

```bash
# 1) Server container on host ports, using the dev PFX from §3.2/§4.1
#    The PFX is password-protected (dotnet dev-certs -ep … -p <pw>), so the password has to be passed in
#    Server__Security__TlsCertificatePassword. Without it the container exits with
#    "CryptographicException: The certificate data cannot be read with the provided password" — there is no
#    password-less mode for a protected PFX, and TlsPrivateKeyPath is only read for PEM certificates.
docker run -d --name scdb-test \
  -p 5001:5001 -p 8443:8443 -p 5433:5433 \
  -e Server__Security__JwtSecretKey="some-random-secret-of-at-least-32-chars!" \
  -e Server__Security__TlsCertificatePath=/certs/server.pfx \
  -e Server__Security__TlsCertificatePassword=devonly \
  -v "$(pwd)/server-certs:/certs:ro" \
  ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.22

# 2) Health check the server
curl -fsk https://localhost:8443/api/v1/health

# 3) Trust the dev certificate on the host (once)
dotnet dev-certs https --trust

# 4) Repeat the SCDMS gRPC calls without a browser (connect, metadata, preview, parameters)
SCDB_SERVER_PASSWORD=admin123 dotnet run --project tools/ServerProbe
```

`ServerProbe` prints one line per check and ends with `SERVER PROBE: ALL 22 CHECKS PASSED`: the Connect
token, the `sqlite_master` projection, zero-row and typed result metadata, multi-row `rowsAffected`, the
bounded preview, parameter binding, a transaction that really rolls back, a gracefully closed client that
must release its transaction (#566), an abandoned session that must release its transaction before the
next one may begin (#563), `GetSchema`, **stored procedures** through `GetSchema(includeProcedures)` and
`information_schema.routines` (#658), **computed, identity and sequence metadata** through
`GetSchema(includeSequences)` and the round-trip script (#874), and the **backup surface** — list,
`StartBackupAsync(Full)`, the client-side differential rule, and a restore that brings a dropped table
back (#659).

> **Self-signed certificates.** The recipe above trusts the dev certificate on the host, and the probe
> then validates the chain exactly as SCDMS does. For a throw-away container you would rather not trust
> globally, point `SCDB_SERVER_PINNED_CERT_PATH` at the certificate (`.cer`/`.pem`) that container
> serves: the probe then owns the channel and accepts **only that exact certificate** — an unexpected
> one is rejected, so nothing is disabled. It is optional on purpose: the default path is the one SCDMS
> uses.
>
> **Restore tears the caller's connection down.** A server restore unregisters and re-registers the
> database instance, so the gRPC session that issued it dies with the old instance; over a long-lived
> connection the RPC then answers `Unknown` even though the files were replaced. SCDMS opens a connection
> per call, which is why its restore reports the server's real facts (`validated`, `rolledBack`,
> `bytesRestored`) and the studio keeps working afterwards. The probe does the same: it restores over a
> dedicated connection and verifies the restored rows through a fresh one. Restoring over a connection
> you want to keep using is not supported by the server today.

Then start SCDMS from source with the default-server settings pointing at the container:

```bash
# PowerShell
$env:SCDMS__DefaultServerHost="localhost"
$env:SCDMS__DefaultServerPort="5001"
$env:SCDMS__DefaultServerUsername="admin"
$env:SCDMS__DefaultServerPassword="admin123"
$env:SCDMS__DefaultServerAutoConnect="true"
dotnet run --project src/SCDMS/SCDMS.csproj
```

```bash
# bash
export SCDMS__DefaultServerHost=localhost
export SCDMS__DefaultServerPort=5001
export SCDMS__DefaultServerUsername=admin
export SCDMS__DefaultServerPassword=admin123
export SCDMS__DefaultServerAutoConnect=true
dotnet run --project src/SCDMS/SCDMS.csproj
```

Open `https://localhost:5443` (accept SCDMS's own self-signed UI certificate once):

- The status bar shows a **connected** server session (`localhost:5001/master`, protocol `gRPC`).
- The object explorer lists the server tables; opening one shows its columns with real types, defaults,
  primary key and indexes (from the server's `GetSchema`), and the Data activity shows the preview.
- Running `SELECT …` in the SQL editor works, as does binding parameters (`@name`).
- Editing works: edit a cell, press Save, and the changeset is applied in one server transaction.
- The transaction buttons work too — commit persists, rollback discards what you ran inside it.

Clean up when done: `docker rm -f scdb-test`.

---

## 6. Use `SCDMS.Aspire.Hosting` in your own AppHost

Once published, add the package to your Aspire host:

```bash
dotnet add package SCDMS.Aspire.Hosting
```

```csharp
using Scdms.Aspire.Hosting;
using SharpCoreDB.Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);

var db = builder.AddSharpCoreDB("db")
    .WithServerContainer()
    .WithJwtSecret("your-random-secret-of-at-least-32-chars");

builder.AddSCDMS("admin", db); // SCDMS container auto-wired to the server over gRPC

builder.Build().Run();
```

`AddSCDMS` without the `db` argument starts SCDMS standalone (no default server). Both overloads
accept an optional `imageTag` and a fixed host `port` for the HTTP endpoint.

---

## 7. Troubleshooting

| Symptom | Likely cause | Fix |
|---|---|---|
| `sharpcoredb` restarts / never healthy | No certificate or no JWT secret | Check `docker compose logs sharpcoredb`. Generate the PFX (`dotnet dev-certs https -ep server-certs/server.pfx -p devonly`), keep `SERVER_JWT_SECRET` ≥ 32 chars. If the PFX cannot be loaded, see the server certificate docs (password/format). |
| `sharpcoredb` exits with `Database 'master' is already registered` | Only the 2.3.1 image had this defect (fixed in 2.3.2) | Pin `:2.3.11` or newer; the samples no longer pass `Server__SystemDatabases__Enabled`. |
| `sharpcoredb` exits with `TLS must be enabled. Plain HTTP is not supported.` | The image ships **no** certificate and Kestrel refuses cleartext HTTP/2, so `Server__Security__TlsEnabled=false` is not a way out | Mount a certificate and set `Server__Security__TlsCertificatePath` (plus `TlsCertificatePassword` for a PFX). For a throw-away local run, `dotnet dev-certs https -ep server.pfx -p <pw>` produces one; the SCDMS client then has to trust it. |
| A server restore answers `Unknown: Exception was thrown by handler` | The restore unregisters and re-registers the database instance, so the gRPC session that issued it dies with the old instance — even though the files were replaced | Restore over a dedicated connection (SCDMS opens one per call, so its endpoint reports `validated`/`rolledBack` correctly). Reconnect the long-lived session instead of reusing it. |
| SCDMS server connection returns `InvalidCredentials` | No server account matches the username/password, or the password is empty | Set `SDB_USERNAME`/`SDB_PASSWORD` (compose) or `SCDMS__DefaultServerUsername`/`SCDMS__DefaultServerPassword` to a server account — the image ships `admin`/`writer`/`reader` for development. |
| SCDMS server connection returns `Unauthenticated` | Pre-2.3.2 image (its public-method list rejected `Connect`), or the issued JWT is no longer valid | Use the `:2.3.11` image or newer; the client sends the token `Connect` returns as `authorization: Bearer`. |
| Transactions/staged editing fail with `Batch update already active` | A client vanished without `Disconnect` while the server still ran a **pre-2.3.5** image, so its storage transaction stayed open ([#563](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/563)) | Upgrade to `:2.3.11`: every session-removal path rolls the transaction back, the 30-minute sweep runs, and a closed client ends its session immediately ([#566](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/566)), so the next `BeginTransaction` recovers. On an older image, restart the `sharpcoredb` container (plain queries and DDL keep working meanwhile). |
| `scdms` unhealthy | Wrong container env or data volume permissions | Check `docker compose logs scdms`. Required: `SCDMS__EnableHttps=false`, `SCDMS__BindAddress=0.0.0.0`, writable `/app/data` (container runs as uid 1000). |
| Caddy logs certificate errors | Domain does not resolve publicly, or ports 80/443 blocked | Use real public DNS + open ports for Let's Encrypt, or switch to the local `localhost` smoke test (§3.4). |
| SCDMS UI opens but shows a server connection error | SCDMS cannot validate a self-signed server certificate | Expected with self-signed dev certs. Use a public-domain proxy (Option A) or the trusted local recipe (§5). |
| Aspire resources run but SCDMS does not connect | Certificate validation, missing credentials, or wrong `SCDMS__DefaultServer*` | Verify env via `docker inspect` (§4.2); set `SCDMS_SERVER_PASSWORD` for the AppHost, and use the trusted-certificate recipe (§5) when the container cannot validate the server certificate. |
| `dotnet` uses the wrong SDK version | Machine default is not .NET 11 | The repo's `global.json` requires a .NET 11 SDK (11.0.100). Install it; VS Code/`dotnet` pick it up automatically. |
| `docker compose`/Aspire says image not found for `scdms` | Official SCDMS image not published yet | Build it locally: `docker build -t ghcr.io/mpcoredeveloper/scdms:latest .` |

---

## 8. Related documentation

- [`docs/aspire.md`](aspire.md) — .NET Aspire design & status (issue #10)
- [`docs/usage.md`](usage.md) — SCDMS configuration, environment variables, connection modes
- [`tools/ServerProbe`](../tools/ServerProbe/Program.cs) — repeats the SCDMS gRPC calls against a running server
- [`samples/docker/README.md`](../samples/docker/README.md) — Compose sample notes (Caddy)
- [`samples/yarp/README.md`](../samples/yarp/README.md) — Compose sample notes (YARP, all-.NET)
- [`samples/haproxy/README.md`](../samples/haproxy/README.md) — Compose sample notes (HAProxy, industry standard)
- [`examples/Aspire/SCDMS.AppHost/README.md`](../examples/Aspire/SCDMS.AppHost/README.md) — AppHost example notes
- SharpCoreDB side: [`ASPIRE_INTEGRATION.md`](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/server/ASPIRE_INTEGRATION.md) and [`QUICKSTART.md`](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/server/QUICKSTART.md)



