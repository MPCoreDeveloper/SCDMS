using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using SharpCoreDB.Client;
using Proto = SharpCoreDB.Server.Protocol;

namespace ServerProbe;

/// <summary>
/// Repeats the gRPC calls SCDMS makes in server mode against a running SharpCoreDB server, and fails
/// when the server stops honouring them. Every check here corresponds to a defect that once shipped,
/// so a green run is the evidence the SCDMS capability contract relies on.
/// </summary>
public static class ServerProbeRunner
{
    private const string ProbeTable = "scdms_server_probe";

    private const string ProbeProcedure = "scdms_server_probe_seed";

    private const string ProbeComputedTable = "scdms_server_probe_computed";

    private const string ProbeSequence = "scdms_server_probe_seq";

    private static readonly List<(string Check, bool Passed, string Detail)> Results = [];

    /// <summary>Runs every probe check and returns the process exit code.</summary>
    public static async Task<int> RunAsync()
    {
        if (!ServerProbeSettings.TryFromEnvironment(out ServerProbeSettings? settings, out string? error))
        {
            Console.WriteLine(error);
            return 2;
        }

        Console.WriteLine($"Server: {settings}");
        (SharpCoreDBConnection connection, GrpcChannel? ownedChannel) = CreateConnection(settings);
        await using var connectionScope = connection;
        using var channelScope = ownedChannel;

        try
        {
            await connection.OpenAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Record("connect over gRPC/TLS", false, $"{ex.GetType().Name}: {ex.Message}");
            return Report();
        }

        Console.WriteLine(
            $"Connected: server={connection.ServerVersion} session={connection.SessionId} " +
            $"accessToken={(string.IsNullOrEmpty(connection.AccessToken) ? "none" : "issued")}");
        Record("connect over gRPC/TLS", true, connection.ServerVersion ?? "unknown");
        Record(
            "connect issues an access token (used as Bearer on every call)",
            !string.IsNullOrEmpty(connection.AccessToken),
            string.IsNullOrEmpty(connection.AccessToken) ? "no token" : "issued");

        string? probeBackupId = null;

        await RunAsync("metadata: sqlite_master honours the projection", async () =>
        {
            var result = await ExecAsync(connection, "SELECT name FROM sqlite_master WHERE type='table'")
                .ConfigureAwait(false);
            var names = result.Rows
                .Select(static row => row.Length == 0 ? string.Empty : row[0] ?? string.Empty)
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .ToArray();
            Console.WriteLine($"  tables ({names.Length}): {string.Join(", ", names)}");
            var projectionHonoured = result.Fields == 1
                && names.All(static name => !string.Equals(name, "table", StringComparison.Ordinal));
            return (projectionHonoured, $"fieldCount={result.Fields}, {names.Length} table(s)");
        }).ConfigureAwait(false);

        await RunAsync("DDL: create the probe table", async () =>
        {
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
            await NonQueryAsync(
                connection,
                $"CREATE TABLE {ProbeTable} (id INTEGER PRIMARY KEY, note TEXT NOT NULL, score REAL)").ConfigureAwait(false);
            return (true, "created");
        }).ConfigureAwait(false);

        await RunAsync("metadata: a zero-row SELECT keeps its projection", async () =>
        {
            var result = await ExecAsync(connection, $"SELECT * FROM {ProbeTable}").ConfigureAwait(false);
            return (result is { Rows.Count: 0, Fields: 3 },
                $"fieldCount={result.Fields}, names=[{string.Join(",", result.Names)}]");
        }).ConfigureAwait(false);

        await RunAsync("metadata: a REAL column is reported as a numeric type", async () =>
        {
            var result = await ExecAsync(connection, $"SELECT \"score\" FROM {ProbeTable} LIMIT 1").ConfigureAwait(false);
            var type = result.Types.FirstOrDefault();
            return (type == Proto.DataType.Real, $"type={type}");
        }).ConfigureAwait(false);

        await RunAsync("DML: a two-row INSERT reports 2 rows affected", async () =>
        {
            var affected = await NonQueryAsync(
                connection,
                $"INSERT INTO {ProbeTable} (id, note, score) VALUES (1, 'hello', 1.5), (2, 'world', 2.5)").ConfigureAwait(false);
            return (affected == 2, $"affected={affected}");
        }).ConfigureAwait(false);

        await RunAsync("DML: a two-row UPDATE reports 2 rows affected", async () =>
        {
            var affected = await NonQueryAsync(
                connection,
                $"UPDATE {ProbeTable} SET note = note || '!' WHERE id >= 1").ConfigureAwait(false);
            return (affected == 2, $"affected={affected}");
        }).ConfigureAwait(false);

        await RunAsync("table preview SQL (quoted identifiers, ORDER BY, LIMIT)", async () =>
        {
            var result = await ExecAsync(
                connection,
                $"SELECT \"id\", \"note\", \"score\" FROM \"{ProbeTable}\" ORDER BY \"id\" ASC LIMIT 3").ConfigureAwait(false);
            return (result.Rows.Count == 2, $"{result.Rows.Count} row(s)");
        }).ConfigureAwait(false);

        await RunAsync("parameters: @name binding", async () =>
        {
            var result = await ExecAsync(
                connection,
                $"SELECT \"note\" FROM \"{ProbeTable}\" WHERE \"id\" = @id",
                ("@id", 2)).ConfigureAwait(false);
            return (result.Rows.Count == 1 && result.Rows[0][0] == "world!",
                result.Rows.Count == 1 ? result.Rows[0][0] ?? "<null>" : "no row");
        }).ConfigureAwait(false);

        await RunAsync("transaction: begin → insert → rollback leaves no row", async () =>
        {
            var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
            await NonQueryAsync(connection, $"INSERT INTO {ProbeTable} (id, note, score) VALUES (90, 'rolled-back', 9.0)")
                .ConfigureAwait(false);
            await transaction.RollbackAsync().ConfigureAwait(false);

            var result = await ExecAsync(connection, $"SELECT COUNT(*) FROM {ProbeTable} WHERE id = 90").ConfigureAwait(false);
            var remaining = result.Rows.Count == 1 ? result.Rows[0][0] : "<none>";
            return (remaining == "0", $"rows with id 90 after rollback: {remaining}");
        }).ConfigureAwait(false);

        await RunAsync("transaction: a gracefully closed client releases its transaction (#566)", () =>
            // 2.3.6 makes the .NET client end its server session on CloseAsync/DisposeAsync (a best-effort
            // Disconnect), so a client that closes cleanly must release the shared storage transaction
            // immediately instead of holding it until the 30-minute expiry sweep runs.
            VerifyTransactionReleaseAsync(settings, 91, "closed", static _ => Task.CompletedTask)).ConfigureAwait(false);

        await RunAsync("transaction: a removed session releases its abandoned transaction (#563)", () =>
            // Every session-removal path (Disconnect, the 30-minute expiry sweep, quota cleanup, REST) must
            // roll an open storage transaction back, so a session that disappears — killed client, dropped
            // network — cannot block later BeginTransaction calls with "Batch update already active."
            VerifyTransactionReleaseAsync(settings, 92, "abandoned", async holder =>
            {
                string sessionId = holder.SessionId ?? throw new InvalidOperationException("holder session id missing");
                await DisconnectSessionAsync(settings, sessionId, holder.AccessToken).ConfigureAwait(false);
            })).ConfigureAwait(false);

        await RunAsync("GetSchema: columns, primary key and indexes", async () =>
        {
            Proto.SchemaResponse schema = await connection
                .GetSchemaAsync(ProbeTable, includeIndexes: true, includeConstraints: true)
                .ConfigureAwait(false);
            Proto.TableSchema? table = schema.Tables.FirstOrDefault();
            string[] primaryKey = [.. (table?.Constraints ?? [])
                .Where(static constraint => constraint.Type == Proto.ConstraintType.PrimaryKey)
                .SelectMany(static constraint => constraint.Columns)];
            var ok = table is { Columns.Count: 3 }
                && primaryKey.Contains("id", StringComparer.OrdinalIgnoreCase)
                && table.Columns.Any(static column => column.Name == "score" && column.Type == Proto.DataType.Real);
            return (ok, $"columns={table?.Columns.Count}, pk=[{string.Join(",", primaryKey)}]");
        }).ConfigureAwait(false);

        await RunAsync("procedures: CREATE PROCEDURE reaches GetSchema with its parameters (#658)", async () =>
        {
            await NonQueryAsync(connection, $"DROP PROCEDURE IF EXISTS {ProbeProcedure}").ConfigureAwait(false);
            await NonQueryAsync(
                connection,
                $"CREATE PROCEDURE {ProbeProcedure} @id INTEGER, @note TEXT OUT " +
                $"BEGIN INSERT INTO {ProbeTable} (id, note, score) VALUES (@id, 'probe', 0.5); END").ConfigureAwait(false);

            Proto.SchemaResponse requested = await connection
                .GetSchemaAsync(
                    tableName: null,
                    includeIndexes: false,
                    includeConstraints: false,
                    includeCreateTableScript: false,
                    includeProcedures: true)
                .ConfigureAwait(false);
            Proto.SchemaResponse notRequested = await connection
                .GetSchemaAsync(tableName: null, includeIndexes: false, includeConstraints: false)
                .ConfigureAwait(false);

            Proto.ProcedureSchema? procedure = requested.Procedures.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, ProbeProcedure, StringComparison.OrdinalIgnoreCase));
            bool parameterModes = procedure is not null
                && procedure.Parameters.Any(static parameter => parameter.Mode == "OUT");
            bool ok = procedure is { Parameters.Count: 2 }
                && parameterModes
                && !string.IsNullOrWhiteSpace(procedure.Body)
                && notRequested.Procedures.Count == 0;
            Console.WriteLine($"  procedure body: {procedure?.Body}");
            return (ok,
                $"procedures={requested.Procedures.Count}, parameters={procedure?.Parameters.Count}, "
                + $"optInOnly={notRequested.Procedures.Count == 0}");
        }).ConfigureAwait(false);

        await RunAsync("procedures: information_schema.routines lists the procedure (#658)", async () =>
        {
            var result = await ExecAsync(
                connection,
                $"SELECT routine_name FROM information_schema.routines WHERE routine_name = '{ProbeProcedure}'")
                .ConfigureAwait(false);
            string listed = result.Rows.Count == 1 ? result.Rows[0][0] ?? "<null>" : "<none>";
            return (result.Rows.Count == 1, $"routine={listed}, names=[{string.Join(",", result.Names)}]");
        }).ConfigureAwait(false);

        await RunAsync("metadata: computed, identity and sequence metadata (#874)", async () =>
        {
            // SharpCoreDB 2.3.17: GetSchema carries the computed column's expression and storage, the
            // identity column's generation and boundaries, the sequence list (opt-in) and a round-trip
            // script that keeps the GENERATED ALWAYS AS clause.
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeComputedTable}").ConfigureAwait(false);
            await NonQueryAsync(connection, $"DROP SEQUENCE IF EXISTS {ProbeSequence}").ConfigureAwait(false);
            await NonQueryAsync(
                connection,
                $"CREATE SEQUENCE {ProbeSequence} START WITH 10 INCREMENT BY 5").ConfigureAwait(false);
            await NonQueryAsync(
                connection,
                $"CREATE TABLE {ProbeComputedTable} (id INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, "
                + "qty INTEGER NOT NULL, price DECIMAL NOT NULL, "
                + "total DECIMAL GENERATED ALWAYS AS (qty * price) STORED)").ConfigureAwait(false);

            Proto.SchemaResponse schema = await connection
                .GetSchemaAsync(
                    tableName: ProbeComputedTable,
                    includeIndexes: true,
                    includeConstraints: true,
                    includeCreateTableScript: true,
                    includeSequences: true)
                .ConfigureAwait(false);
            Proto.TableSchema? table = schema.Tables.FirstOrDefault();
            Proto.ColumnMetadata? id = table?.Columns.FirstOrDefault(static column => column.Name == "id");
            Proto.ColumnMetadata? total = table?.Columns.FirstOrDefault(static column => column.Name == "total");
            Proto.SequenceSchema? sequence = schema.Sequences.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, ProbeSequence, StringComparison.OrdinalIgnoreCase));

            bool scriptHasGenerated = table?.CreateTableScript.Contains(
                "GENERATED ALWAYS AS",
                StringComparison.OrdinalIgnoreCase) == true;
            bool ok = id is { IsIdentity: true }
                && string.Equals(id.IdentityGeneration, "ALWAYS", StringComparison.OrdinalIgnoreCase)
                && total is { IsGenerated: true }
                && string.Equals(total.GenerationExpression, "qty * price", StringComparison.Ordinal)
                && string.Equals(total.GeneratedStorage, "STORED", StringComparison.OrdinalIgnoreCase)
                && sequence is { StartWith: 10, IncrementBy: 5 }
                && scriptHasGenerated;

            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeComputedTable}").ConfigureAwait(false);
            await NonQueryAsync(connection, $"DROP SEQUENCE IF EXISTS {ProbeSequence}").ConfigureAwait(false);
            return (ok,
                $"identity={id?.IsIdentity}/{id?.IdentityGeneration}, "
                + $"generated={total?.IsGenerated}/{total?.GenerationExpression}/{total?.GeneratedStorage}, "
                + $"sequence={sequence?.Name}/{sequence?.StartWith}/{sequence?.IncrementBy}, "
                + $"scriptHasGenerated={scriptHasGenerated}");
        }).ConfigureAwait(false);

        await RunAsync("backup: the list, a full backup and its descriptor (#659)", async () =>
        {
            IReadOnlyList<BackupDescriptor> before = await connection.ListBackupsAsync().ConfigureAwait(false);
            BackupDescriptor created = await connection.StartBackupAsync(BackupKind.Full).ConfigureAwait(false);
            IReadOnlyList<BackupDescriptor> after = await connection.ListBackupsAsync().ConfigureAwait(false);

            probeBackupId = created.Id;
            bool listed = after.Any(backup => string.Equals(backup.Id, created.Id, StringComparison.Ordinal));
            bool ok = !string.IsNullOrWhiteSpace(created.Id)
                && listed
                && created.Kind == BackupKind.Full;
            return (ok,
                $"id={created.Id}, kind={created.Kind}/{created.RawKind}, size={created.SizeBytes}, "
                + $"path={created.Path}, before={before.Count}, after={after.Count}");
        }).ConfigureAwait(false);

        await RunAsync("backup: a differential without a base is refused client-side (#659)", async () =>
        {
            try
            {
                _ = await connection.StartBackupAsync(BackupKind.Differential).ConfigureAwait(false);
                return (false, "the client sent the request instead of refusing it");
            }
            catch (ArgumentException exception)
            {
                return (true, $"refused locally: {exception.Message}");
            }
        }).ConfigureAwait(false);

        await RunAsync("cleanup: drop the probe table", async () =>
        {
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
            return (true, "dropped");
        }).ConfigureAwait(false);

        await RunAsync("backup: restoring the full backup brings the dropped table back (#659)", async () =>
        {
            if (string.IsNullOrWhiteSpace(probeBackupId))
            {
                throw new InvalidOperationException("no backup id: the create check did not run.");
            }

            // The server replaces the database's files and re-registers it, which tears down the instance
            // the restoring session is bound to. Restoring over its own throwaway connection keeps that
            // teardown away from the long-lived probe connection, and the outcome then reports real facts.
            string? restoreError = null;
            RestoreOutcome? outcome = null;
            (SharpCoreDBConnection restorer, GrpcChannel? restorerChannel) = CreateConnection(settings);
            await using (restorer)
            using (restorerChannel)
            {
                await restorer.OpenAsync().ConfigureAwait(false);
                try
                {
                    outcome = await restorer.RestoreBackupAsync(probeBackupId).ConfigureAwait(false);
                }
                catch (RpcException exception)
                {
                    restoreError = $"{exception.StatusCode}: {exception.Status.Detail}";
                }
            }

            // Read the restored database through a fresh connection: the live probe connection was killed
            // with the instance.
            (SharpCoreDBConnection verifier, GrpcChannel? verifierChannel) = CreateConnection(settings);
            await using (verifier)
            using (verifierChannel)
            {
                await verifier.OpenAsync().ConfigureAwait(false);
                var result = await ExecAsync(verifier, $"SELECT COUNT(*) FROM {ProbeTable}").ConfigureAwait(false);
                string rows = result.Rows.Count == 1 ? result.Rows[0][0] ?? "<null>" : "<none>";
                bool restored = rows == "2";
                bool ok = restored && (outcome is null || (outcome.Validated && !outcome.RolledBack));
                return (ok,
                    $"restored={restored}, rows={rows}, rpc={(restoreError ?? "ok")}, "
                    + $"validated={outcome?.Validated}, rolledBack={outcome?.RolledBack}, "
                    + $"bytes={outcome?.BytesRestored}, restoredPath={outcome?.RestoredPath}");
            }
        }).ConfigureAwait(false);

        await RunAsync("cleanup: drop the probe table and procedure", async () =>
        {
            // A restore re-registers the database, so the long-lived connection is gone by now; clean up
            // over a fresh one.
            (SharpCoreDBConnection cleanup, GrpcChannel? cleanupChannel) = CreateConnection(settings);
            await using (cleanup)
            using (cleanupChannel)
            {
                await cleanup.OpenAsync().ConfigureAwait(false);
                await NonQueryAsync(cleanup, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
                await NonQueryAsync(cleanup, $"DROP TABLE IF EXISTS {ProbeComputedTable}").ConfigureAwait(false);
                await NonQueryAsync(cleanup, $"DROP PROCEDURE IF EXISTS {ProbeProcedure}").ConfigureAwait(false);
                await NonQueryAsync(cleanup, $"DROP SEQUENCE IF EXISTS {ProbeSequence}").ConfigureAwait(false);
                return (true, "dropped");
            }
        }).ConfigureAwait(false);

        return Report();
    }


    private static async Task RunAsync(string check, Func<Task<(bool Passed, string Detail)>> action)
    {
        try
        {
            var (passed, detail) = await action().ConfigureAwait(false);
            Record(check, passed, detail);
        }
        catch (Exception ex)
        {
            Record(check, false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds the gRPC channel the probe dials. Without a pinned certificate the client owns the channel
    /// and validates the chain exactly as SCDMS does. With <c>SCDB_SERVER_PINNED_CERT_PATH</c> the probe
    /// owns the channel and accepts the connection only when it presents that exact certificate — chain
    /// errors are tolerated for a self-signed certificate, but nothing else is: an unexpected certificate
    /// is rejected, which is what keeps a throw-away container verifiable without trusting it globally.
    /// </summary>
    private static GrpcChannel CreateChannel(ServerProbeSettings settings)
    {
        if (settings.PinnedServerCertificatePath is not { } pinnedPath)
        {
            return GrpcChannel.ForAddress(settings.Address);
        }

        using X509Certificate2 pinned = X509CertificateLoader.LoadCertificateFromFile(pinnedPath);
        byte[] pinnedBytes = pinned.RawData;
        return GrpcChannel.ForAddress(settings.Address, new GrpcChannelOptions
        {
            HttpHandler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                {
                    if (errors == SslPolicyErrors.None)
                    {
                        return true;
                    }

                    return certificate is not null
                        && CryptographicOperations.FixedTimeEquals(certificate.RawData, pinnedBytes);
                }
            }
        });
    }

    /// <summary>
    /// Opens a connection the way SCDMS does. The returned channel is <see langword="null"/> unless the
    /// probe owns the transport, so the caller disposes it only when it is set.
    /// </summary>
    /// <param name="settings">The probe's connection settings.</param>
    /// <returns>The connection plus the channel the probe must dispose, if any.</returns>
    private static (SharpCoreDBConnection Connection, GrpcChannel? Channel) CreateConnection(
        ServerProbeSettings settings)
    {
        if (settings.PinnedServerCertificatePath is null)
        {
            return (new SharpCoreDBConnection(settings.ConnectionString), null);
        }

        GrpcChannel channel = CreateChannel(settings);
        return (new SharpCoreDBConnection(settings.ConnectionString, channel.CreateCallInvoker()), channel);
    }

    /// <summary>
    /// Opens a transaction on a holder connection, leaves it uncommitted and verifies that a contender can
    /// begin a new transaction and that the uncommitted row was rolled back. <paramref name="abandon"/>
    /// runs while the transaction is open, so a check can remove the session through a server-side removal
    /// path instead of letting the client close it gracefully.
    /// </summary>
    /// <param name="settings">The probe's connection settings.</param>
    /// <param name="rowId">The probe row the holder inserts and the contender must no longer see.</param>
    /// <param name="note">The note value stored with that row.</param>
    /// <param name="abandon">The removal action, or a no-op for a graceful client close.</param>
    /// <returns>Whether the transaction was released, with a detail line for the report.</returns>
    private static async Task<(bool Passed, string Detail)> VerifyTransactionReleaseAsync(
        ServerProbeSettings settings,
        int rowId,
        string note,
        Func<SharpCoreDBConnection, Task> abandon)
    {
        (SharpCoreDBConnection holder, GrpcChannel? holderChannel) = CreateConnection(settings);
        using var holderChannelScope = holderChannel;
        try
        {
            await holder.OpenAsync().ConfigureAwait(false);
            _ = await holder.BeginTransactionAsync().ConfigureAwait(false); // deliberately left open

            var insert = holder.CreateCommand();
            insert.CommandText = $"INSERT INTO {ProbeTable} (id, note, score) VALUES (@id, @note, 9.0)";
            insert.AddParameter("@id", rowId);
            insert.AddParameter("@note", note);
            await insert.ExecuteNonQueryAsync().ConfigureAwait(false);

            await abandon(holder).ConfigureAwait(false);
        }
        finally
        {
            await holder.DisposeAsync().ConfigureAwait(false); // 2.3.6: best-effort Disconnect
        }

        (SharpCoreDBConnection contender, GrpcChannel? contenderChannel) = CreateConnection(settings);
        await using var contenderScope = contender;
        using var contenderChannelScope = contenderChannel;
        await contender.OpenAsync().ConfigureAwait(false);
        var recovered = await contender.BeginTransactionAsync().ConfigureAwait(false);
        await recovered.RollbackAsync().ConfigureAwait(false);

        var result = await ExecAsync(
            contender,
            $"SELECT COUNT(*) FROM {ProbeTable} WHERE id = @id",
            ("@id", rowId)).ConfigureAwait(false);
        string remaining = result.Rows.Count == 1 ? result.Rows[0][0] ?? "<null>" : "<none>";
        return (remaining == "0", $"next BeginTransaction succeeded, rows with id {rowId}: {remaining}");
    }

    private static async Task<(int Fields, string[] Names, Proto.DataType[] Types, List<string?[]> Rows)> ExecAsync(
        SharpCoreDBConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.AddParameter(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        var rows = new List<string?[]>();
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            var values = new string?[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++)
            {
                var value = reader.GetValue(index);
                values[index] = value is DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            rows.Add(values);
        }

        // The client fills its column metadata with the first response frame, so the projection is read
        // after the rows; a zero-row result then still reports its names and types.
        var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var types = Enumerable.Range(0, reader.FieldCount).Select(index => reader.Columns[index].Type).ToArray();

        return (reader.FieldCount, names, types, rows);
    }

    private static async Task<int> NonQueryAsync(SharpCoreDBConnection connection, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Ends a server session through the raw <c>Disconnect</c> RPC — the removal path the 30-minute
    /// expiry sweep, quota cleanup and REST use as well. The ADO.NET client does not wrap it, so the
    /// probe opens its own channel and replays the bearer token the holder got on <c>Connect</c>.
    /// </summary>
    /// <param name="settings">The probe's connection settings, used for the address.</param>
    /// <param name="sessionId">The abandoned session to remove.</param>
    /// <param name="accessToken">That session's token, or <see langword="null"/> when none was issued.</param>
    private static async Task DisconnectSessionAsync(
        ServerProbeSettings settings,
        string sessionId,
        string? accessToken)
    {
        using GrpcChannel channel = CreateChannel(settings);
        var raw = new Proto.DatabaseService.DatabaseServiceClient(channel);

        var headers = new Metadata();
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            headers.Add("authorization", $"Bearer {accessToken}");
        }

        Proto.DisconnectResponse response = await raw
            .DisconnectAsync(new Proto.DisconnectRequest { SessionId = sessionId }, headers)
            .ConfigureAwait(false);
        if (!response.Success)
        {
            throw new InvalidOperationException($"Disconnect for session {sessionId} was rejected.");
        }
    }

    private static void Record(string check, bool passed, string detail)
    {
        Results.Add((check, passed, detail));
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")}: {check} — {detail}");
    }

    private static int Report()
    {
        var failed = Results.Count(static result => !result.Passed);
        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? $"SERVER PROBE: ALL {Results.Count} CHECKS PASSED"
            : $"SERVER PROBE: {failed} OF {Results.Count} CHECKS FAILED");
        return failed == 0 ? 0 : 1;
    }
}
