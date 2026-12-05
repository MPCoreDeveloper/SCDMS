using System.Globalization;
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
        await using var connection = new SharpCoreDBConnection(settings.ConnectionString);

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

        await RunAsync("transaction: a gracefully closed client releases its transaction (#566)", async () =>
        {
            // 2.3.6 makes the .NET client end its server session on CloseAsync/DisposeAsync (a
            // best-effort Disconnect), so a client that closes cleanly must release the shared storage
            // transaction immediately instead of holding it until the 30-minute expiry sweep runs.
            var holder = new SharpCoreDBConnection(settings.ConnectionString);
            try
            {
                await holder.OpenAsync().ConfigureAwait(false);
                _ = await holder.BeginTransactionAsync().ConfigureAwait(false); // deliberately left open
                await NonQueryAsync(
                    holder,
                    $"INSERT INTO {ProbeTable} (id, note, score) VALUES (91, 'closed', 9.1)").ConfigureAwait(false);
            }
            finally
            {
                await holder.DisposeAsync().ConfigureAwait(false); // 2.3.6: best-effort Disconnect
            }

            await using var contender = new SharpCoreDBConnection(settings.ConnectionString);
            await contender.OpenAsync().ConfigureAwait(false);
            var recovered = await contender.BeginTransactionAsync().ConfigureAwait(false);
            await recovered.RollbackAsync().ConfigureAwait(false);

            var result = await ExecAsync(contender, $"SELECT COUNT(*) FROM {ProbeTable} WHERE id = 91")
                .ConfigureAwait(false);
            var remaining = result.Rows.Count == 1 ? result.Rows[0][0] : "<none>";
            return (remaining == "0", $"next BeginTransaction succeeded, rows with id 91: {remaining}");
        }).ConfigureAwait(false);

        await RunAsync("transaction: a removed session releases its abandoned transaction (#563)", async () =>
        {
            // Every session-removal path (Disconnect, the 30-minute expiry sweep, quota cleanup, REST)
            // must roll an open storage transaction back, so a session that disappears — killed client,
            // dropped network — cannot block later BeginTransaction calls with "Batch update already
            // active." Remove the session while its transaction is still open to prove exactly that.
            string sessionId;
            string? accessToken;
            var holder = new SharpCoreDBConnection(settings.ConnectionString);
            try
            {
                await holder.OpenAsync().ConfigureAwait(false);
                sessionId = holder.SessionId ?? throw new InvalidOperationException("holder session id missing");
                accessToken = holder.AccessToken;
                _ = await holder.BeginTransactionAsync().ConfigureAwait(false); // deliberately left open
                await NonQueryAsync(
                    holder,
                    $"INSERT INTO {ProbeTable} (id, note, score) VALUES (92, 'abandoned', 9.2)").ConfigureAwait(false);

                await DisconnectSessionAsync(settings, sessionId, accessToken).ConfigureAwait(false);
            }
            finally
            {
                // The session is already gone, so the client's best-effort Disconnect must not throw.
                await holder.DisposeAsync().ConfigureAwait(false);
            }

            await using var contender = new SharpCoreDBConnection(settings.ConnectionString);
            await contender.OpenAsync().ConfigureAwait(false);
            var recovered = await contender.BeginTransactionAsync().ConfigureAwait(false);
            await recovered.RollbackAsync().ConfigureAwait(false);

            var result = await ExecAsync(contender, $"SELECT COUNT(*) FROM {ProbeTable} WHERE id = 92")
                .ConfigureAwait(false);
            var remaining = result.Rows.Count == 1 ? result.Rows[0][0] : "<none>";
            return (remaining == "0", $"next BeginTransaction succeeded, rows with id 92: {remaining}");
        }).ConfigureAwait(false);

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

        await RunAsync("cleanup: drop the probe table", async () =>
        {
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
            return (true, "dropped");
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
        var address = $"{(settings.UseSsl ? "https" : "http")}://{settings.Host}:{settings.Port}";
        using var channel = GrpcChannel.ForAddress(address);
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
