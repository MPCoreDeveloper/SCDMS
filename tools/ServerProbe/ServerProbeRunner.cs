using System.Globalization;
using SharpCoreDB.Client;

namespace ServerProbe;

/// <summary>
/// Repeats the gRPC calls SCDMS makes in server mode against a running SharpCoreDB server, and
/// reports which parts of server mode work today.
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

        await RunAsync("metadata: sqlite_master table list returns table names", async () =>
        {
            var rows = await QueryAsync(
                connection,
                "SELECT type, name, tbl_name, rootpage, sql FROM sqlite_master WHERE type='table'")
                .ConfigureAwait(false);
            var names = rows.Select(static row => ReadName(row)).Where(static name => !string.IsNullOrWhiteSpace(name)).ToArray();
            Console.WriteLine($"  tables ({names.Length}): {string.Join(", ", names)}");
            var looksLikeNames = names.Length > 0 && names.All(static name => !string.Equals(name, "table", StringComparison.Ordinal));
            return (looksLikeNames, $"{names.Length} table(s)");
        }).ConfigureAwait(false);

        await RunAsync("DDL: create the probe table", async () =>
        {
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
            await NonQueryAsync(
                connection,
                $"CREATE TABLE {ProbeTable} (id INTEGER PRIMARY KEY, note TEXT NOT NULL, score REAL)").ConfigureAwait(false);
            return (true, "created");
        }).ConfigureAwait(false);

        await RunAsync("metadata: PRAGMA table_info exposes columns and the primary key", async () =>
        {
            var rows = await QueryAsync(connection, $"PRAGMA table_info('{ProbeTable}')").ConfigureAwait(false);
            foreach (var row in rows)
            {
                Console.WriteLine($"  column: {string.Join(" | ", row)}");
            }

            var primaryKey = rows.SingleOrDefault(static row =>
                string.Equals(row.ElementAtOrDefault(1), "id", StringComparison.Ordinal));
            var isPrimaryKey = primaryKey is not null
                && primaryKey.ElementAtOrDefault(5) is { } flag
                && flag != "0";
            return (rows.Count == 3 && isPrimaryKey, $"{rows.Count} column(s), id pk={isPrimaryKey}");
        }).ConfigureAwait(false);

        await RunAsync("DML: insert rows", async () =>
        {
            await NonQueryAsync(connection, $"INSERT INTO {ProbeTable} (id, note, score) VALUES (1, 'hello', 1.5)").ConfigureAwait(false);
            await NonQueryAsync(connection, $"INSERT INTO {ProbeTable} (id, note, score) VALUES (2, 'world', 2.5)").ConfigureAwait(false);
            return (true, "2 rows");
        }).ConfigureAwait(false);

        await RunAsync("table preview SQL (quoted identifiers, ORDER BY, LIMIT)", async () =>
        {
            var rows = await QueryAsync(
                connection,
                $"SELECT \"id\", \"note\", \"score\" FROM \"{ProbeTable}\" ORDER BY \"id\" ASC LIMIT 3").ConfigureAwait(false);
            return (rows.Count == 2, $"{rows.Count} row(s)");
        }).ConfigureAwait(false);

        await RunAsync("parameters: @name binding", async () =>
        {
            var rows = await QueryAsync(
                connection,
                $"SELECT \"note\" FROM \"{ProbeTable}\" WHERE \"id\" = @id",
                ("@id", 2)).ConfigureAwait(false);
            return (rows.Count == 1 && rows[0][0] == "world", rows.Count == 1 ? rows[0][0] ?? "<null>" : "no row");
        }).ConfigureAwait(false);

        await RunAsync("schema change: drop the probe table", async () =>
        {
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
            return (true, "dropped");
        }).ConfigureAwait(false);

        await ReportTransactionBehaviourAsync(connection).ConfigureAwait(false);

        return Report();
    }

    /// <summary>
    /// Reports whether the server enlists statements in a session transaction. SCDMS keeps server
    /// transactions and staged editing gated while the endpoints accept Begin/Commit/Rollback but
    /// execute every statement in autocommit mode, so this is an observation, not a pass/fail check.
    /// </summary>
    private static async Task ReportTransactionBehaviourAsync(SharpCoreDBConnection connection)
    {
        try
        {
            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
            await NonQueryAsync(
                connection,
                $"CREATE TABLE {ProbeTable} (id INTEGER PRIMARY KEY, note TEXT NOT NULL)").ConfigureAwait(false);

            var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
            await NonQueryAsync(connection, $"INSERT INTO {ProbeTable} (id, note) VALUES (90, 'rollback-probe')").ConfigureAwait(false);
            await transaction.RollbackAsync().ConfigureAwait(false);

            var rows = await QueryAsync(connection, $"SELECT COUNT(*) FROM {ProbeTable}").ConfigureAwait(false);
            var rolledBack = rows is [[ "0" ]];
            Console.WriteLine(rolledBack
                ? "INFO: server transactions roll back statements — SCDMS may offer server transactions."
                : "INFO: server transactions do NOT enrol statements (autocommit) — SCDMS keeps server " +
                  "transactions and staged editing gated.");

            await NonQueryAsync(connection, $"DROP TABLE IF EXISTS {ProbeTable}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"INFO: transaction behaviour could not be observed: {ex.GetType().Name}: {ex.Message}");
        }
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

    private static async Task<List<string?[]>> QueryAsync(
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

        return rows;
    }

    private static async Task<int> NonQueryAsync(SharpCoreDBConnection connection, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The server answers sqlite_master with its five columns (type, name, tbl_name, rootpage, sql);
    /// a server that honours the projection returns only the requested column.
    /// </summary>
    private static string? ReadName(IReadOnlyList<string?> row) => row.Count switch
    {
        0 => null,
        1 => row[0],
        _ => row[1]
    };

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
