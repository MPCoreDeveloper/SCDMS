# SCDMS + SharpCoreDB — .NET Aspire sample (gRPC)

This Aspire host runs SharpCoreDB server and SCDMS as one application, the same topology as the
production Docker Compose sample in [`samples/docker/`](../../../samples/docker/README.md):

- **SharpCoreDB server** container (`ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.10`) — HTTPS gRPC
  on container port 5001, HTTPS REST API on container port 8443.
- **SCDMS** web studio container (`ghcr.io/mpcoredeveloper/scdms`) — plain HTTP on container
  port 8080, auto-wired to the server over **gRPC**.

All SCDMS ⇄ SharpCoreDB data traffic flows over gRPC.

## Prerequisites

- .NET 11 SDK and Docker (with a running Docker engine).
- SharpCoreDB server image: published (`ghcr.io/mpcoredeveloper/sharpcoredb-server`).
- SCDMS image: defaults to `ghcr.io/mpcoredeveloper/scdms:latest`. Until that image is
  published, build it locally from the repository root:

  ```bash
  docker build -t ghcr.io/mpcoredeveloper/scdms:latest .
  ```

## Run

The SharpCoreDB server only speaks TLS and requires a certificate. For a local run, generate a
development certificate and drop it next to this project (`certs/server.pfx`); the AppHost
mounts it automatically when present:

```bash
# from the SCDMS.AppHost folder so ./certs resolves:
cd examples/Aspire/SCDMS.AppHost
dotnet dev-certs https -ep certs/server.pfx -p devonly
dotnet run
```

The AppHost never defaults a credential: pass the certificate password out of band, exactly like the
server login. Without it the container exits with
`The certificate data cannot be read with the provided password`.

```bash
SCDB_SERVER_CERT_PASSWORD="devonly" dotnet run
```

`dotnet run` uses the `https` launch profile from `Properties/launchSettings.json` (Aspire requires an
https `applicationUrl`). Pass `--launch-profile http` when no dev certificate is trusted on the host;
that profile sets `ASPIRE_ALLOW_UNSECURED_TRANSPORT=true`.

Optional overrides:

```bash
# different JWT secret for the dev server (min. 32 characters)
SCDMS_SERVER_JWT_SECRET="some-random-32-char-secret!" dotnet run

# SCDMS login for the server container. The image ships the development account "admin"; pass its
# password out-of-band — SCDMS sends an empty password otherwise and the server answers
# InvalidCredentials.
SCDMS_SERVER_PASSWORD="admin123" dotnet run

# pin a different SharpCoreDB server image tag instead of the tested 2.3.10 default
SCDB_IMAGE_TAG="2.3.10" dotnet run
```

The Aspire dashboard opens automatically; the resources (`db`, `admin`) and their endpoints are
listed there. Open the SCDMS **http** endpoint to reach the web studio.

> Note: with the self-signed `dotnet dev-certs` certificate, the *browser* will warn about the
> SCDMS endpoint certificate **only if** you open the dashboard/SCDMS over TLS. SCDMS itself
> serves plain HTTP inside the container. SCDMS validates the server certificate against the OS
> trust store of *its own* container, so a full auto-connect in this container-only dev setup needs a
> certificate that the SCDMS container trusts — see the TLS section below.
>
> The AppHost pins `2.3.10` (issue #550 made `Connect` hand the client a JWT; 2.3.3 added real server
> transactions, client `GetSchema` and typed/zero-row result metadata; 2.3.5 rolls a session's storage
> transaction back on every removal path, so a vanished client no longer blocks later transactions for
> the life of the process — SharpCoreDB #563 — 2.3.6 ends the session when the client closes it, so
> a graceful close releases the transaction immediately — SharpCoreDB #566 — 2.3.7 reports views,
> foreign keys and CHECK constraints with a round-trip `CREATE TABLE` — SharpCoreDB #570/#574 — and
> 2.3.9 persists that catalog, so a reopened database keeps its CHECK constraints and views) and passes
> `SCDMS__DefaultServerUsername` plus, when you set `SCDMS_SERVER_PASSWORD`, the password. Without a
> trusted certificate the connection reports a TLS error instead of `Unauthenticated`; use the
> trusted-certificate recipe in
> [`docs/container-and-aspire-guide.md`](../../../docs/container-and-aspire-guide.md) §5 to verify the
> data path, and `tools/ServerProbe` to check the server on its own. Transactions, staged editing and
> `GetSchema` metadata all work against that image.

## TLS & production notes

- In **production**, terminate TLS at a reverse proxy holding a publicly trusted certificate
  (Let's Encrypt) and let SCDMS reach the gRPC endpoint through that proxy — exactly what the
  [`samples/docker/`](../../../samples/docker/README.md) compose sample does.
- The SharpCoreDB server always enforces TLS 1.2+ and refuses to start without a certificate
  and a JWT secret (`WithJwtSecret`). For local development you can mount a `dotnet dev-certs`
  PFX as shown above — the AppHost also forwards the password you pass with
  `SCDB_SERVER_CERT_PASSWORD`, because a password-protected PFX cannot be loaded without one. See the
  SharpCoreDB
  [`ASPIRE_INTEGRATION.md`](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/server/ASPIRE_INTEGRATION.md)
  for the full server-side development-certificate story.
- Persist SCDMS state by mounting a volume on `/app/data`
  (`scdms.WithVolume(...)`/`WithBindMount(...)`); by default state is ephemeral.

A full end-to-end test guide (both Docker Compose and Aspire) lives in
[`docs/container-and-aspire-guide.md`](../../../docs/container-and-aspire-guide.md).
