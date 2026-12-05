using ServerProbe;

// ServerProbe: repeats the SCDMS ⇄ sharpcoredb-server gRPC calls (Connect + bearer token, the
// sqlite_master projection, zero-row and typed result metadata, rowsAffected, the bounded table
// preview, parameter binding, a committed-rollback transaction, the release of a closed session's
// transaction (#566), the release of an abandoned session's transaction (#563) and GetSchema) against a running
// server container, so the container recipe in docs/container-and-aspire-guide.md can be verified
// without a browser.
//
// Run with: dotnet run --project tools/ServerProbe
// Configuration (environment): SCDB_SERVER_HOST (localhost), SCDB_SERVER_PORT (5001),
// SCDB_SERVER_DATABASE (master), SCDB_SERVER_USERNAME (admin), SCDB_SERVER_PASSWORD (required),
// SCDB_SERVER_SSL (true).
return await ServerProbeRunner.RunAsync().ConfigureAwait(false);
