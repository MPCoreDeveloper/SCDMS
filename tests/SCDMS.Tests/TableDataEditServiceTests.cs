using Microsoft.Extensions.DependencyInjection;
using Scdms.Models;
using Scdms.Services;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;

namespace SCDMS.Tests;

public sealed class TableDataEditServiceTests
{
    [Fact]
    public async Task ApplyAsync_UpdateInsertDelete_CommitsAtomically()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: true);
            TableChangesetResult result = await service.ApplyAsync(
                "people", // NOSONAR(S1192): test-only fixture
                new TableChangesetRequest
                {
                    ConfirmDestructive = true,
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "update", // NOSONAR(S1192): test-only fixture
                            Key = new Dictionary<string, string?> { ["id"] = "1" },
                            Values = new Dictionary<string, string?> { ["name"] = "Ada Lovelace" },
                            OriginalValues = new Dictionary<string, string?> { ["name"] = "Ada" }
                        },
                        new TableRowChange
                        {
                            Kind = "insert", // NOSONAR(S1192): test-only fixture
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "3",
                                ["name"] = "Linus",
                                ["note"] = null
                            }
                        },
                        new TableRowChange
                        {
                            Kind = "delete", // NOSONAR(S1192): test-only fixture
                            Key = new Dictionary<string, string?> { ["id"] = "2" },
                            OriginalValues = new Dictionary<string, string?> { ["name"] = "Grace" }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            Assert.Equal("people", result.Table);
            Assert.Equal(1, result.Inserted);
            Assert.Equal(1, result.Updated);
            Assert.Equal(1, result.Deleted);
            Assert.Equal(3, result.AffectedRows);

            IReadOnlyList<string?[]> rows = await ReadRowsAsync(databasePath);
            Assert.Equal(2, rows.Count);
            Assert.Equal(["1", "Ada Lovelace", null], rows[0]);
            Assert.Equal(["3", "Linus", null], rows[1]);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_ConcurrentUpdateRollsBackTheWholeChangeset()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApplyAsync(
                    "people",
                    new TableChangesetRequest
                    {
                        Changes =
                        [
                            new TableRowChange
                            {
                                Kind = "update",
                                Key = new Dictionary<string, string?> { ["id"] = "1" },
                                Values = new Dictionary<string, string?> { ["name"] = "Overwritten" },
                                OriginalValues = new Dictionary<string, string?> { ["name"] = "not-the-current-value" }
                            },
                            new TableRowChange
                            {
                                Kind = "delete",
                                Key = new Dictionary<string, string?> { ["id"] = "2" }
                            }
                        ]
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("matched no row", exception.Message, StringComparison.OrdinalIgnoreCase);
            IReadOnlyList<string?[]> rows = await ReadRowsAsync(databasePath);
            Assert.Equal(2, rows.Count);
            Assert.Equal("Ada", rows[0][1]);
            Assert.Equal("Grace", rows[1][1]);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }
    [Fact]
    public async Task ApplyAsync_SafeModeRequiresExplicitConfirmation()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: true);
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApplyAsync(
                    "people",
                    new TableChangesetRequest
                    {
                        Changes =
                        [
                            new TableRowChange
                            {
                                Kind = "delete",
                                Key = new Dictionary<string, string?> { ["id"] = "1" }
                            }
                        ]
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("Safe Mode", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, (await ReadRowsAsync(databasePath)).Count);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_RejectsTableWithoutIdentity()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false, includeIdentity: false);
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApplyAsync(
                    "people",
                    new TableChangesetRequest
                    {
                        Changes =
                        [
                            new TableRowChange
                            {
                                Kind = "update",
                                Key = new Dictionary<string, string?> { ["name"] = "Ada" },
                                Values = new Dictionary<string, string?> { ["name"] = "Changed" }
                            }
                        ]
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("no primary key", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_RejectsInvalidArgumentsAndOversizedChangesets()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApplyAsync(" ", new TableChangesetRequest(), TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                service.ApplyAsync("people", null!, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApplyAsync("people", new TableChangesetRequest(), TestContext.Current.CancellationToken));

            TableChangesetRequest tooMany = new()
            {
                Changes =
                [
                    .. Enumerable.Range(0, 1001).Select(index => new TableRowChange
                    {
                        Kind = "delete",
                        Key = new Dictionary<string, string?> { ["id"] = index.ToString() }
                    })
                ]
            };
            ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApplyAsync("people", tooMany, TestContext.Current.CancellationToken));
            Assert.Contains("at most 1000", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_RejectsUnavailableSessionModes()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService noSession = CreateService(databasePath, safeMode: false, hasSession: false);
            InvalidOperationException noSessionError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noSession.ApplyAsync("people", RequestUpdate(), TestContext.Current.CancellationToken));
            Assert.Contains("No active database", noSessionError.Message, StringComparison.OrdinalIgnoreCase);

            // A server session now takes the gRPC changeset path instead of a "local connections only"
            // guard; this fake cannot build a server connection string, which is what surfaces here. The
            // live server path is covered by tools/ServerProbe and the container recipe.
            TableDataEditService server = CreateService(
                databasePath,
                safeMode: false,
                mode: ViewerConnectionMode.Server);
            await Assert.ThrowsAsync<NotSupportedException>(() =>
                server.ApplyAsync("people", RequestUpdate(), TestContext.Current.CancellationToken));

            TableDataEditService readOnly = CreateService(databasePath, safeMode: false, readOnly: true);
            InvalidOperationException readOnlyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                readOnly.ApplyAsync("people", RequestUpdate(), TestContext.Current.CancellationToken));
            Assert.Contains("read-only", readOnlyError.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_RejectsAnUnsupportedConnectionMode()
    {
        // The enum only has Local and Server today; an unknown value must be named by the guard instead of
        // silently taking the local editing path.
        TableDataEditService service = CreateService(
            @"C:\data\unused", // NOSONAR(S1075): the guard runs before any database access
            safeMode: false,
            mode: (ViewerConnectionMode)7);

        NotSupportedException exception = await Assert.ThrowsAsync<NotSupportedException>(() =>
            service.ApplyAsync("people", RequestUpdate(), TestContext.Current.CancellationToken));

        Assert.Contains("not supported", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("7", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyAsync_RejectsAView()
    {
        var service = new TableDataEditService(
            new ViewMetadataService(),
            new FakeConnectionService(
                @"C:\data\unused", // NOSONAR(S1075): the guard runs before any database access
                safeMode: false,
                hasSession: true,
                ViewerConnectionMode.Local,
                readOnly: false));

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyAsync("people_public", RequestUpdate(), TestContext.Current.CancellationToken));

        Assert.Contains("view is read-only", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static TableChangesetRequest RequestUpdate() => new()
    {
        Changes =
        [
            new TableRowChange
            {
                Kind = "update",
                Key = new Dictionary<string, string?> { ["id"] = "1" },
                Values = new Dictionary<string, string?> { ["name"] = "Changed" }
            }
        ]
    };


    [Fact]
    public async Task ApplyAsync_RejectsInvalidChangeShapes()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;

            await AssertChangeErrorAsync(
                () => service.ApplyAsync("missing", RequestUpdate(), cancellationToken),
                "not found");
            await AssertChangeErrorAsync(
                () => ApplySingle(service, "people", new TableRowChange { Kind = "merge" }, cancellationToken),
                "unsupported kind");
            await AssertChangeErrorAsync(
                () => ApplySingle(service, "people", new TableRowChange { Kind = "insert" }, cancellationToken),
                "Insert change 1 has no values");
            await AssertChangeErrorAsync(
                () => ApplySingle(service, "people", new TableRowChange { Kind = "update" }, cancellationToken),
                "Update change 1 has no values");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "insert",
                        Values = new Dictionary<string, string?> { ["_rowid"] = "x" } // NOSONAR(S1192): test-only fixture
                    },
                    cancellationToken),
                "cannot write hidden column");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "insert",
                        Values = new Dictionary<string, string?> { ["id"] = "" }
                    },
                    cancellationToken),
                "no writable values");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "update",
                        Key = new Dictionary<string, string?> { ["id"] = "1" },
                        Values = new Dictionary<string, string?> { ["id"] = "2" }
                    },
                    cancellationToken),
                "cannot change row identity");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "update",
                        Key = new Dictionary<string, string?> { ["id"] = "1" },
                        Values = new Dictionary<string, string?> { ["_rowid"] = "x" }
                    },
                    cancellationToken),
                "cannot write hidden column");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "update",
                        Key = new Dictionary<string, string?> { ["id"] = "1" },
                        Values = new Dictionary<string, string?> { ["missing"] = "x" }
                    },
                    cancellationToken),
                "unknown column");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "delete",
                        Key = new Dictionary<string, string?>()
                    },
                    cancellationToken),
                "missing identity");
            await AssertChangeErrorAsync(
                () => ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "delete",
                        Key = new Dictionary<string, string?> { ["id"] = null }
                    },
                    cancellationToken),
                "null identity");
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static Task<TableChangesetResult> ApplySingle(
        TableDataEditService service,
        string tableName,
        TableRowChange change,
        CancellationToken cancellationToken) =>
        service.ApplyAsync(
            tableName,
            new TableChangesetRequest { Changes = [change] },
            cancellationToken);

    private static async Task AssertChangeErrorAsync(
        Func<Task<TableChangesetResult>> action,
        string expectedMessage)
    {
        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(action);
        Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
    }


    [Fact]
    public async Task ApplyAsync_ConvertsTypedValuesAndNulls()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            TableChangesetResult result = await service.ApplyAsync(
                "typed", // NOSONAR(S1192): test-only fixture
                new TableChangesetRequest
                {
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "1",
                                ["i"] = "42",
                                ["r"] = "3.5",
                                ["d"] = "12.34",
                                ["b"] = "1",
                                ["t"] = "2026-12-04T09:00:00Z",
                                ["s"] = "hello"
                            }
                        },
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "2",
                                ["i"] = "7",
                                ["r"] = "2.5",
                                ["d"] = "3.5",
                                ["b"] = "true",
                                ["t"] = "2026-01-01",
                                ["s"] = null
                            }
                        },
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "3",
                                ["b"] = "0"
                            }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            Assert.Equal(3, result.Inserted);
            Assert.Equal(3, (await ReadTypedRowsAsync(databasePath)).Count);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_ReportsInvalidTypedValues()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;

            await AssertChangeErrorAsync(
                () => ApplyTypedUpdateAsync(service, "i", "abc", cancellationToken),
                "expects an integer");
            await AssertChangeErrorAsync(
                () => ApplyTypedUpdateAsync(service, "r", "abc", cancellationToken),
                "expects a number");
            await AssertChangeErrorAsync(
                () => ApplyTypedUpdateAsync(service, "d", "abc", cancellationToken),
                "expects a decimal number");
            await AssertChangeErrorAsync(
                () => ApplyTypedUpdateAsync(service, "b", "yes", cancellationToken),
                "true/false or 1/0");
            await AssertChangeErrorAsync(
                () => ApplyTypedUpdateAsync(service, "t", "not-a-date", cancellationToken),
                "expects an ISO date/time");
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static Task<TableChangesetResult> ApplyTypedUpdateAsync(
        TableDataEditService service,
        string column,
        string value,
        CancellationToken cancellationToken) =>
        ApplySingle(
            service,
            "typed",
            new TableRowChange
            {
                Kind = "update",
                Key = new Dictionary<string, string?> { ["id"] = "1" },
                Values = new Dictionary<string, string?> { [column] = value }
            },
            cancellationToken);

    private static async Task<IReadOnlyList<string?[]>> ReadTypedRowsAsync(string databasePath)
    {
        await using var connection = new SharpCoreDBConnection(BuildConnectionString(databasePath));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var command = new SharpCoreDBCommand(
            "SELECT id, i, r, d, b, t, s FROM typed ORDER BY id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string?[]>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var values = new string?[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++)
            {
                object value = reader.GetValue(index);
                values[index] = value is DBNull
                    ? null
                    : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }

            rows.Add(values);
        }

        return rows;
    }


    [Fact]
    public async Task ApplyAsync_UsesRowIdForKeylessTable()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            string rowId = await ReadNoteRowIdAsync(databasePath);
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            TableChangesetResult result = await service.ApplyAsync(
                "notes", // NOSONAR(S1192): test-only fixture
                new TableChangesetRequest
                {
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "update",
                            Key = new Dictionary<string, string?> { ["_rowid"] = rowId },
                            Values = new Dictionary<string, string?> { ["body"] = "updated note" },
                            OriginalValues = new Dictionary<string, string?> { ["body"] = "first note" }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            Assert.Equal(1, result.Updated);
            Assert.Equal("updated note", await ReadNoteBodyAsync(databasePath));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_RequiresTheKeyEvenWhenOriginalValuesMatchAnotherRow()
    {
        string databasePath = await CreateDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ApplySingle(
                    service,
                    "people",
                    new TableRowChange
                    {
                        Kind = "update",
                        Key = new Dictionary<string, string?> { ["id"] = "999" },
                        Values = new Dictionary<string, string?> { ["name"] = "ShouldNotApply" },
                        OriginalValues = new Dictionary<string, string?> { ["name"] = "Ada" }
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("Change 1", exception.Message, StringComparison.Ordinal);
            Assert.Equal("Ada", (await ReadRowsAsync(databasePath))[0][1]);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static async Task<string> ReadNoteRowIdAsync(string databasePath)
    {
        await using var connection = new SharpCoreDBConnection(BuildConnectionString(databasePath));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var command = new SharpCoreDBCommand(
            "SELECT _rowid FROM notes LIMIT 1",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException("notes._rowid was null.");
    }

    private static async Task<string?> ReadNoteBodyAsync(string databasePath)
    {
        await using var connection = new SharpCoreDBConnection(BuildConnectionString(databasePath));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var command = new SharpCoreDBCommand("SELECT body FROM notes LIMIT 1", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        object value = reader.GetValue(0);
        return value is DBNull
            ? null
            : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }


    [Fact]
    public async Task ApplyAsync_InsertIntoGeneratedColumn_IsRefusedBeforeTheEngine()
    {
        string databasePath = await CreateComputedDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApplyAsync(
                    "computed",
                    new TableChangesetRequest
                    {
                        Changes =
                        [
                            new TableRowChange
                            {
                                Kind = "insert",
                                Values = new Dictionary<string, string?>
                                {
                                    ["id"] = "2",
                                    ["qty"] = "1",
                                    ["price"] = "2",
                                    ["total"] = "2"
                                }
                            }
                        ]
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("generated column", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("1", await ReadScalarAsync(databasePath, "SELECT COUNT(*) FROM computed"));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_InsertWithoutGeneratedColumn_DerivesTheValue()
    {
        string databasePath = await CreateComputedDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            TableChangesetResult result = await service.ApplyAsync(
                "computed",
                new TableChangesetRequest
                {
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "2",
                                ["qty"] = "4",
                                ["price"] = "2.5"
                            }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            Assert.Equal(1, result.Inserted);
            string? total = await ReadScalarAsync(databasePath, "SELECT total FROM computed WHERE id = 2");
            Assert.Equal(10m, Convert.ToDecimal(total, System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_UpdateGeneratedColumn_IsRefusedBeforeTheEngine()
    {
        string databasePath = await CreateComputedDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApplyAsync(
                    "computed",
                    new TableChangesetRequest
                    {
                        Changes =
                        [
                            new TableRowChange
                            {
                                Kind = "update",
                                Key = new Dictionary<string, string?> { ["id"] = "1" },
                                Values = new Dictionary<string, string?> { ["total"] = "99" },
                                OriginalValues = new Dictionary<string, string?> { ["total"] = "7.5" }
                            }
                        ]
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("generated column", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_InsertExplicitIdentityAlways_AddsOverridingSystemValue()
    {
        string databasePath = await CreateComputedDatabaseAsync();
        try
        {
            // SharpCoreDB 2.3.17 refuses an explicit value for GENERATED ALWAYS AS IDENTITY unless the
            // INSERT says OVERRIDING SYSTEM VALUE, so the changeset adds the clause.
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            TableChangesetResult result = await service.ApplyAsync(
                "gadgets",
                new TableChangesetRequest
                {
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "42",
                                ["name"] = "explicit"
                            }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            Assert.Equal(1, result.Inserted);
            Assert.Equal("42", await ReadScalarAsync(databasePath, "SELECT id FROM gadgets WHERE name = 'explicit'"));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_InsertIdentityAlwaysWithoutValue_LetsTheEngineGenerateIt()
    {
        string databasePath = await CreateComputedDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            TableChangesetResult result = await service.ApplyAsync(
                "gadgets",
                new TableChangesetRequest
                {
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?>
                            {
                                ["id"] = "",
                                ["name"] = "auto"
                            }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            Assert.Equal(1, result.Inserted);
            Assert.Equal("1", await ReadScalarAsync(databasePath, "SELECT id FROM gadgets WHERE name = 'auto'"));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ApplyAsync_UpdateIdentityAlwaysColumn_IsRefusedBeforeTheEngine()
    {
        string databasePath = await CreateComputedDatabaseAsync();
        try
        {
            TableDataEditService service = CreateService(databasePath, safeMode: false);
            await service.ApplyAsync(
                "counters",
                new TableChangesetRequest
                {
                    Changes =
                    [
                        new TableRowChange
                        {
                            Kind = "insert",
                            Values = new Dictionary<string, string?> { ["id"] = "1", ["label"] = "first" }
                        }
                    ]
                },
                TestContext.Current.CancellationToken);

            ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApplyAsync(
                    "counters",
                    new TableChangesetRequest
                    {
                        Changes =
                        [
                            new TableRowChange
                            {
                                Kind = "update",
                                Key = new Dictionary<string, string?> { ["id"] = "1" },
                                Values = new Dictionary<string, string?> { ["seq"] = "8" },
                                OriginalValues = new Dictionary<string, string?> { ["seq"] = "1" }
                            }
                        ]
                    },
                    TestContext.Current.CancellationToken));

            Assert.Contains("GENERATED ALWAYS AS IDENTITY", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static TableDataEditService CreateService(
        string databasePath,
        bool safeMode,
        bool includeIdentity = true,
        bool hasSession = true,
        ViewerConnectionMode mode = ViewerConnectionMode.Local,
        bool readOnly = false) =>
        new(
            new FakeMetadataService(includeIdentity),
            new FakeConnectionService(databasePath, safeMode, hasSession, mode, readOnly));

    private static async Task<string> CreateDatabaseAsync()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-edit-tests",
            Guid.NewGuid().ToString("N"));
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
        await using var database = await Task.Run(
            () => factory.CreateWithOptions(
                databasePath,
                "edit-test-password",
                DatabaseOptions.CreateDirectoryDefault()));
        await database.ExecuteSQLAsync("CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, note TEXT);", TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (1, 'Ada', NULL);", TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (2, 'Grace', 'navy');", TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync("CREATE TABLE typed (id INTEGER PRIMARY KEY, i INTEGER, r REAL, d DECIMAL, b BOOLEAN, t DATETIME, s TEXT);", TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync("CREATE TABLE notes (body TEXT);", TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync("INSERT INTO notes (body) VALUES ('first note');", TestContext.Current.CancellationToken);
        return databasePath;
    }

    private static async Task<string> CreateComputedDatabaseAsync()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-edit-tests",
            Guid.NewGuid().ToString("N"));
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
        await using var database = await Task.Run(
            () => factory.CreateWithOptions(
                databasePath,
                "edit-test-password",
                DatabaseOptions.CreateDirectoryDefault()));
        await database.ExecuteSQLAsync(
            "CREATE TABLE computed (id INTEGER PRIMARY KEY, qty INTEGER NOT NULL, price DECIMAL NOT NULL, "
            + "total DECIMAL GENERATED ALWAYS AS (qty * price) STORED);",
            TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync(
            "INSERT INTO computed (id, qty, price) VALUES (1, 3, 2.5);",
            TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync(
            "CREATE TABLE gadgets (id INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name TEXT);",
            TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync(
            "CREATE TABLE counters (id INTEGER PRIMARY KEY, seq INTEGER GENERATED ALWAYS AS IDENTITY, label TEXT);",
            TestContext.Current.CancellationToken);
        return databasePath;
    }

    private static async Task<string?> ReadScalarAsync(string databasePath, string sql)
    {
        await using var connection = new SharpCoreDBConnection(BuildConnectionString(databasePath));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var command = new SharpCoreDBCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        if (!await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            return null;
        }

        object value = reader.GetValue(0);
        return value is DBNull
            ? null
            : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<IReadOnlyList<string?[]>> ReadRowsAsync(string databasePath)
    {
        await using var connection = new SharpCoreDBConnection(BuildConnectionString(databasePath));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var command = new SharpCoreDBCommand(
            "SELECT id, name, note FROM people ORDER BY id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string?[]>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var values = new string?[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++)
            {
                object value = reader.GetValue(index);
                values[index] = value is DBNull
                    ? null
                    : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }

            rows.Add(values);
        }

        return rows;
    }

    private static string BuildConnectionString(string databasePath) => new SharpCoreDBConnectionStringBuilder
    {
        Path = databasePath,
        Password = "edit-test-password",
        ReadOnly = false,
        Cache = "Private"
    }.ConnectionString;

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException exception)
        {
            System.Diagnostics.Debug.WriteLine($"Cleanup failed: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            System.Diagnostics.Debug.WriteLine($"Cleanup denied: {exception.Message}");
        }
    }

    private sealed class ViewMetadataService : IMetadataService
    {
        public Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["people_public"]);

        public Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseObjectMetadata>>(
                [new() { Name = "people_public", Kind = DatabaseObjectKinds.View }]);

        public Task<IReadOnlyList<ProcedureMetadata>> GetProceduresAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProcedureMetadata>>([]);

        public Task<ProcedureMetadata?> GetProcedureAsync(
            string procedureName,
            CancellationToken cancellationToken = default) => Task.FromResult<ProcedureMetadata?>(null);

        public Task<IReadOnlyList<string>> GetSchemasAsync(CancellationToken cancellationToken = default) =>

            Task.FromResult<IReadOnlyList<string>>(["public"]);


        public Task<IReadOnlyList<SequenceMetadata>> GetSequencesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SequenceMetadata>>([]);

        public Task<TableMetadata?> GetTableMetadataAsync(
            string tableName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<TableMetadata?>(new TableMetadata
            {
                Name = tableName,
                Kind = DatabaseObjectKinds.View,
                Definition = "SELECT id FROM people",
                Columns = [new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false }]
            });
    }

    private sealed class FakeMetadataService(bool includeIdentity) : IMetadataService
    {
        public Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["people", "typed", "notes"]);

        public Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseObjectMetadata>>(
            [
                new() { Name = "notes" },
                new() { Name = "people" },
                new() { Name = "typed" }
            ]);

        public Task<IReadOnlyList<ProcedureMetadata>> GetProceduresAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProcedureMetadata>>([]);

        public Task<ProcedureMetadata?> GetProcedureAsync(
            string procedureName,
            CancellationToken cancellationToken = default) => Task.FromResult<ProcedureMetadata?>(null);

        public Task<IReadOnlyList<string>> GetSchemasAsync(CancellationToken cancellationToken = default) =>

            Task.FromResult<IReadOnlyList<string>>(["public"]);


        public Task<IReadOnlyList<SequenceMetadata>> GetSequencesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SequenceMetadata>>([]);

        public Task<TableMetadata?> GetTableMetadataAsync(
            string tableName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(GetMetadata(tableName));

        private TableMetadata? GetMetadata(string tableName) => tableName switch
        {
            "people" => new TableMetadata
            {
                Name = "people",
                PrimaryKeyColumns = includeIdentity ? ["id"] : [],
                Columns =
                [
                    new TableColumnMetadata
                    {
                        Name = "id",
                        DataType = "INTEGER",
                        IsNullable = false,
                        IsPrimaryKey = includeIdentity,
                        IsAutoIncrement = true
                    },
                    new TableColumnMetadata { Name = "name", DataType = "TEXT", IsNullable = true },
                    new TableColumnMetadata { Name = "note", DataType = "TEXT", IsNullable = true },
                    new TableColumnMetadata { Name = "_rowid", DataType = "TEXT", IsHidden = true }
                ]
            },
            "typed" => new TableMetadata
            {
                Name = "typed",
                PrimaryKeyColumns = ["id"],
                Columns =
                [
                    new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsPrimaryKey = true, IsNullable = false },
                    new TableColumnMetadata { Name = "i", DataType = "INTEGER", IsNullable = true },
                    new TableColumnMetadata { Name = "r", DataType = "REAL", IsNullable = true },
                    new TableColumnMetadata { Name = "d", DataType = "DECIMAL", IsNullable = true },
                    new TableColumnMetadata { Name = "b", DataType = "BOOLEAN", IsNullable = true },
                    new TableColumnMetadata { Name = "t", DataType = "DATETIME", IsNullable = true },
                    new TableColumnMetadata { Name = "s", DataType = "TEXT", IsNullable = true }
                ]
            },
            "notes" => new TableMetadata
            {
                Name = "notes",
                RowIdColumn = "_rowid",
                Columns =
                [
                    new TableColumnMetadata { Name = "body", DataType = "TEXT", IsNullable = true },
                    new TableColumnMetadata { Name = "_rowid", DataType = "TEXT", IsHidden = true }
                ]
            },
            "computed" => new TableMetadata
            {
                Name = "computed",
                PrimaryKeyColumns = ["id"],
                Columns =
                [
                    new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false, IsPrimaryKey = true },
                    new TableColumnMetadata { Name = "qty", DataType = "INTEGER", IsNullable = false },
                    new TableColumnMetadata { Name = "price", DataType = "DECIMAL", IsNullable = false },
                    new TableColumnMetadata
                    {
                        Name = "total",
                        DataType = "DECIMAL",
                        IsNullable = true,
                        IsGenerated = true,
                        GenerationExpression = "qty * price",
                        GeneratedStorage = "STORED"
                    }
                ]
            },
            "counters" => new TableMetadata
            {
                Name = "counters",
                PrimaryKeyColumns = ["id"],
                Columns =
                [
                    new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false, IsPrimaryKey = true },
                    new TableColumnMetadata
                    {
                        Name = "seq",
                        DataType = "INTEGER",
                        IsNullable = true,
                        IsAutoIncrement = true,
                        IsIdentity = true,
                        IdentityGeneration = "ALWAYS",
                        IdentityStart = 1,
                        IdentityIncrement = 1
                    },
                    new TableColumnMetadata { Name = "label", DataType = "TEXT", IsNullable = true }
                ]
            },
            "gadgets" => new TableMetadata
            {
                Name = "gadgets",
                PrimaryKeyColumns = ["id"],
                Columns =
                [
                    new TableColumnMetadata
                    {
                        Name = "id",
                        DataType = "INTEGER",
                        IsNullable = false,
                        IsPrimaryKey = true,
                        IsAutoIncrement = true,
                        IsIdentity = true,
                        IdentityGeneration = "ALWAYS",
                        IdentityStart = 1,
                        IdentityIncrement = 1
                    },
                    new TableColumnMetadata { Name = "name", DataType = "TEXT", IsNullable = true }
                ]
            },
            _ => null
        };
    }

    private sealed class FakeConnectionService(
        string databasePath,
        bool safeMode,
        bool hasSession,
        ViewerConnectionMode mode,
        bool readOnly) : IViewerConnectionService
    {
        public Guid? ActiveConnectionId => null;

        public ViewerSessionState? GetCurrentSession() => hasSession
            ? new ViewerSessionState
            {
                Name = "test",
                ConnectionMode = mode,
                LocalDatabasePath = databasePath,
                LocalStorageMode = DatabaseStorageMode.Directory,
                LocalReadOnly = readOnly,
                SafeModeEnabled = safeMode,
                Password = "edit-test-password"
            }
            : null;

        public Task<ViewerSessionState> ConnectAsync(
            ConnectionRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RegisteredConnection> ConnectRegisteredAsync(
            ConnectionRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IReadOnlyList<RegisteredConnection> GetConnections() => [];

        public Task<bool> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> RemoveConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> SetSafeModeAsync(
            Guid id,
            bool enabled,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public string BuildLocalConnectionString(ViewerSessionState session) =>
            TableDataEditServiceTests.BuildConnectionString(
                session.LocalDatabasePath ?? throw new InvalidOperationException("Missing local path."));

        public string BuildServerConnectionString(ViewerSessionState session) =>
            throw new NotSupportedException();
    }
}

