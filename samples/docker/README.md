# SCDMS + SharpCoreDB — Docker Compose sample (gRPC + reverse proxy)

This sample runs:

- **SCDMS** — the web studio, serving plain HTTP on `:8080` inside the container.
- **SharpCoreDB server** — the gRPC database server (`:5001`, TLS).
- **Caddy** — reverse proxy that terminates TLS with a publicly trusted
  (Let's Encrypt) certificate for both the SCDMS web UI and the gRPC endpoint.

All SCDMS ⇄ SharpCoreDB data traffic flows over **gRPC**. SCDMS connects to
`https://<GRPC_DOMAIN>:443` and validates the public certificate; the proxy re-encrypts
to the server's internal certificate, so no custom CA is needed inside SCDMS.

## Quick start

1. `cp .env.example .env` and edit the domains + secrets.
2. Put the SharpCoreDB server TLS certificate (e.g. `server.pfx`) in `./server-certs/`.
3. Make sure the container images are available (see below).
4. `docker compose up -d`
5. Open `https://<SCDMS_DOMAIN>` — the UI loads and auto-connects to the server. `.env.example`
   sets `SDB_USERNAME=admin`/`SDB_PASSWORD=admin123` (the development account the image ships — change
   it before exposing the stack); an empty password fails with `InvalidCredentials`. Against 2.3.10
   queries, `GetSchema` metadata (including views, foreign keys and the round-trip DDL), staged editing
   and transactions all work over gRPC.

## Container images

The compose file references published images by default:

- `ghcr.io/mpcoredeveloper/scdms:latest` — built by the `docker-publish.yml` workflow on every
  `v*` tag. Until it is published, build it locally (see below).
- `ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.10` — **published** (`latest` follows the newest
  release; 2.3.3 added real server transactions, `GetSchema` on the client, typed/zero-row result
  metadata and the client-shaped release probe, 2.3.4 carries those binaries, 2.3.5 releases a
  session's storage transaction on every removal path — SharpCoreDB #563 — 2.3.6 ends the session
  on `CloseAsync`/`DisposeAsync`, so a graceful close releases it immediately — SharpCoreDB #566 —
  2.3.7 adds views, foreign-key/CHECK metadata and a round-trip `CREATE TABLE` — SharpCoreDB #570/#574 —
  2.3.9 persists that catalog, so CHECK constraints and views survive a reopen, and 2.3.10 is the
  log-hygiene patch on top of it — the tag the samples pin).

To build the SCDMS image locally, uncomment the SCDMS `build:` block in `docker-compose.yml`:

```yaml
# for scdms
build:
  context: ../..
  dockerfile: Dockerfile

# for sharpcoredb (optional: only needed when you want to build the server image yourself)
build:
  context: /path/to/SharpCoreDB
  dockerfile: src/SharpCoreDB.Server/Dockerfile
```

## gRPC-only note

The SharpCoreDB server exposes gRPC (5001) and an HTTPS management API (8443). SCDMS uses
only gRPC for data access. If you connect SCDMS straight to the server (without the proxy)
inside a private network, either keep the proxy pattern above or supply a certificate that
SCDMS can validate (or terminate at the proxy — see [docs/usage.md](../../docs/usage.md)).
