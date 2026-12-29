// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Processes.Storage.Sqlite.Tests;

public sealed class SqliteStoreMutationCertificationTests : IClassFixture<SqliteFixture>
{
    private readonly SqliteFixture _fixture;
    private readonly SystemTextJsonProcessStateSerializer<SampleOrderState> _serializer;

    public SqliteStoreMutationCertificationTests(SqliteFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        _fixture = fixture;
        _serializer = new SystemTextJsonProcessStateSerializer<SampleOrderState>(
            SqliteTestJsonContext.Default.SampleOrderState);
    }

    private sealed class ReEntrantDeserializeSerializer(
        IProcessStateSerializer<SampleOrderState> inner,
        Func<Task> onDeserializeCallback) : IProcessStateSerializer<SampleOrderState>
    {
        public byte[] Serialize(SampleOrderState state) => inner.Serialize(state);

        public SampleOrderState Deserialize(ReadOnlySpan<byte> payload)
        {
            onDeserializeCallback().GetAwaiter().GetResult();
            return inner.Deserialize(payload);
        }
    }

    [Fact]
    public void SecurityValidator_And_SqliteStorageOptions_KillAllPathAndUriMutants()
    {
        var defaultOpts = new SqliteStorageOptions();
        defaultOpts.ConnectionString.Should().BeEmpty();
        defaultOpts.TableName.Should().Be("ProcessInstances");

        ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("   ")))
            .Should().Throw<ArgumentException>();

        // Memory modes pass straight through (including queryIdx == 0 file:?mode=memory and sandboxed memory URIs)
        SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=:memory:").Should().Be("Data Source=:memory:");
        SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=memdb;Mode=Memory;Cache=Shared").Should().Contain("Mode=Memory");
        SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:?mode=memory").Should().Be("Data Source=file:?mode=memory");
        SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:mem1?cache=shared&mode=memory").Should().Contain("mode=memory");
        SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file::memory:?cache=shared").Should().Contain("file::memory:");

        // Remote authority rejected
        ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file://evil.attacker.local/share/db.sqlite")))
            .Should().Throw<UnauthorizedAccessException>().WithMessage("*Remote host authorities*");

        // Null byte rejected (encoded %00 inside file: URI)
        ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:///tmp/bad%00file.db")))
            .Should().Throw<ArgumentException>().WithMessage("*null bytes*");

        var sandboxRoot = Path.Combine(Path.GetTempPath(), "proc-sqlite-mut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandboxRoot);
        try
        {
            var validDbFile = Path.Combine(sandboxRoot, "sub", "tenant.db");
            var sanitizedFile = SqliteStorageSecurityValidator.SanitizeAndValidatePath($"Data Source={validDbFile}", sandboxRoot);
            sanitizedFile.Should().Contain(Path.GetFullPath(validDbFile));
            if (OperatingSystem.IsWindows())
            {
                SqliteStorageSecurityValidator.SanitizeAndValidatePath(
                    $"Data Source={validDbFile.ToUpperInvariant()}",
                    sandboxRoot).Should().NotBeNullOrWhiteSpace();
            }

            // Relative path under allowedRootDirectory resolves inside sandboxRoot
            var relSanitized = SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=rel_tenant.db", sandboxRoot);
            relSanitized.Should().Contain(Path.Combine(Path.GetFullPath(sandboxRoot), "rel_tenant.db"));

            // Traversal outside allowedRootDirectory rejected (plain, backslash, file://localhost/, file:///, and double-encoded %252e%252e)
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=../escape.db", sandboxRoot)))
                .Should().Throw<UnauthorizedAccessException>().WithMessage("*resolves outside allowed directory*");
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=..\\escape_backslash.db", sandboxRoot)))
                .Should().Throw<UnauthorizedAccessException>().WithMessage("*resolves outside allowed directory*");

            var slashRoot = sandboxRoot.Replace('\\', '/').TrimStart('/');
            var validTripleSlash = $"Data Source=file:///{slashRoot}/ok.db?cache=private";
            SqliteStorageSecurityValidator.SanitizeAndValidatePath(validTripleSlash, sandboxRoot).Should().Be(validTripleSlash);

            var validLocalhost = $"Data Source=file://localhost/{slashRoot}/ok2.db";
            SqliteStorageSecurityValidator.SanitizeAndValidatePath(validLocalhost, sandboxRoot).Should().Be(validLocalhost);

            var doubleEncodedEscape = $"Data Source=file:///{slashRoot}/%252e%252e/%252e%252e/escaped.db";
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath(doubleEncodedEscape, sandboxRoot)))
                .Should().Throw<UnauthorizedAccessException>();

            // Windows URI drive-letter stripping boundaries (Length >= 3, rawPath[0] == '/', IsAsciiLetter, rawPath[2] == ':')
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("/C:/data/a.db", isWindows: true).Should().Be("C:/data/a.db");
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("/C:/data/a.db", isWindows: false).Should().Be("/C:/data/a.db");
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("/Z:", isWindows: true).Should().Be("Z:");
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("/Z", isWindows: true).Should().Be("/Z");
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("xC:/a.db", isWindows: true).Should().Be("xC:/a.db");
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("/1:/a.db", isWindows: true).Should().Be("/1:/a.db");
            SqliteStorageSecurityValidator.NormalizeWindowsUriDrivePath("/Cx/a.db", isWindows: true).Should().Be("/Cx/a.db");
            SqliteStorageSecurityValidator.GetPathComparison(isWindows: true).Should().Be(StringComparison.OrdinalIgnoreCase);
            SqliteStorageSecurityValidator.GetPathComparison(isWindows: false).Should().Be(StringComparison.Ordinal);

            SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:/a").Should().Be("Data Source=file:/a");
            if (OperatingSystem.IsWindows())
            {
                var driveRoot = Path.GetPathRoot(sandboxRoot)!;
                var driveLetterOnly = driveRoot.TrimEnd('\\', '/');
                SqliteStorageSecurityValidator.SanitizeAndValidatePath($"Data Source=file:///{driveLetterOnly}", driveRoot)
                    .Should().Be($"Data Source=file:///{driveLetterOnly}");
                ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:///1:/escape.db", sandboxRoot)))
                    .Should().Throw<UnauthorizedAccessException>();
                ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:///Cx/escape.db", sandboxRoot)))
                    .Should().Throw<UnauthorizedAccessException>();
            }

            // Traversal without allowedRootDirectory defaults to Directory.GetCurrentDirectory() boundary
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=../../../../../../outside_cwd.db", allowedRootDirectory: null)))
                .Should().Throw<UnauthorizedAccessException>();

            // Memory URIs with sandboxRoot return early without failing root prefix check (including queryIdx == 0); non-memory query with traversal is rejected
            SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:?mode=memory&x=../../../../../../../../../../outside_root.db", sandboxRoot)
                .Should().Be("Data Source=file:?mode=memory&x=../../../../../../../../../../outside_root.db");
            SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:../mem_escape?cache=shared&mode=memory", sandboxRoot)
                .Should().Be("Data Source=file:../mem_escape?cache=shared&mode=memory");
            SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file::memory:", sandboxRoot)
                .Should().Be("Data Source=file::memory:");
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:../escape_query.db?cache=private", sandboxRoot)))
                .Should().Throw<UnauthorizedAccessException>();

            // Rooted path outside allowedRootDirectory rejected
            var outsideRooted = Path.Combine(Path.GetTempPath(), "outside-rooted-" + Guid.NewGuid().ToString("N") + ".db");
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath($"Data Source={outsideRooted}", sandboxRoot)))
                .Should().Throw<UnauthorizedAccessException>();

            // Relative double-encoded file: URI traversal rejected (exercises 2 iterations of UnescapeUriPath)
            ((Action)(() => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file:sub/%252e%252e/%252e%252e/escaped_rel.db", sandboxRoot)))
                .Should().Throw<UnauthorizedAccessException>();

            // SqliteStorageOptions properties and Validate()
            var opts = new SqliteStorageOptions
            {
                ConnectionString = "Data Source=opts_tenant.db",
                AllowedRootDirectory = sandboxRoot,
                TableName = "CustomTable"
            };
            opts.TableName.Should().Be("CustomTable");
            opts.Validate().Should().Contain(Path.Combine(Path.GetFullPath(sandboxRoot), "opts_tenant.db"));
        }
        finally
        {
            if (Directory.Exists(sandboxRoot))
            {
                Directory.Delete(sandboxRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Constructor_DiExtensions_IdentifierLimits_Scopes_Transactions_LegacyMigration_And_Tracing_KillAllMutants()
    {
        // 1. Constructor & DI guards
        ((Action)(() => _ = new SqliteProcessStore<SampleOrderState>("   ", _serializer))).Should().Throw<ArgumentException>();
        ((Action)(() => _ = new SqliteProcessStore<SampleOrderState>(_fixture.ConnectionString, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new SqliteProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new SqliteProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "Bad;Drop"))).Should().Throw<ArgumentException>();

        var qualifiedStore = new SqliteProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "main.ProcessInstances");
        qualifiedStore.QuotedTableName.Should().Be("\"main\".\"ProcessInstances\"");

        IServiceCollection? nullServices = null;
        ((Action)(() => nullServices!.AddSqliteProcessStore<SampleOrderState>(_fixture.ConnectionString))).Should().Throw<ArgumentNullException>();
        var services = new ServiceCollection();
        ((Action)(() => services.AddSqliteProcessStore<SampleOrderState>("   "))).Should().Throw<ArgumentException>();
        services.AddSingleton<IProcessStateSerializer<SampleOrderState>>(_serializer);
        services.AddSqliteProcessStore<SampleOrderState>(_fixture.ConnectionString);
        using var sp = services.BuildServiceProvider();
        sp.GetRequiredService<IProcessStore<SampleOrderState>>().Should().BeOfType<SqliteProcessStore<SampleOrderState>>();

        var store = new SqliteProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer);

        // 2. Pre-canceled OpenAsync failure exercises catch { DisposeAsync; throw; } in both OpenConnectionScopeAsync and AcquireConnectionAsync
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        await ((Func<Task>)(async () => await store.BeginConnectionScopeAsync(canceledCts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await store.GetByIdAsync(ProcessId.NewId(), canceledCts.Token))).Should().ThrowAsync<OperationCanceledException>();

        // 3. Identifier validation boundaries (Guid.Empty, 128 OK vs 129 rejected, null instance)
        await ((Func<Task>)(async () => await store.SaveAsync(null!))).Should().ThrowAsync<ArgumentNullException>();

        var now = DateTimeOffset.UtcNow;
        var emptyIdInst = new ProcessInstance<SampleOrderState>(
            default,
            ProcessType.From("t.sqlite"),
            ProcessVersion.Initial,
            ProcessStatus.Initialized,
            Revision.Initial,
            CorrelationId.From("c-empty"),
            now,
            now,
            null,
            new SampleOrderState("C", 1m, false));
        await ((Func<Task>)(async () => await store.SaveAsync(emptyIdInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*Id cannot be empty*");

        var len128Type = ProcessType.From(new string('t', 128));
        var len128Corr = CorrelationId.From("c128-" + Guid.NewGuid().ToString("N")).Value.PadRight(128, 'x');
        var exact128Inst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), len128Type, ProcessVersion.Initial, CorrelationId.From(len128Corr), new SampleOrderState("C128", 10m, false), now);
        (await store.SaveAsync(exact128Inst)).Should().Be(ProcessSaveResult.Success);

        var over129TypeInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), ProcessType.From(new string('t', 129)), ProcessVersion.Initial, CorrelationId.From("c-ok-" + Guid.NewGuid()), new SampleOrderState("C", 1m, false), now);
        var over129CorrInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), ProcessType.From("t.ok"), ProcessVersion.Initial, CorrelationId.From(new string('c', 129)), new SampleOrderState("C", 1m, false), now);
        await ((Func<Task>)(async () => await store.SaveAsync(over129TypeInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.SaveAsync(over129CorrInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.GetByCorrelationIdAsync(CorrelationId.From(new string('c', 129))))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.GetByCorrelationIdAsync(default))).Should().ThrowAsync<ArgumentException>();

        var sharedDupCorr = CorrelationId.From("sqlite-dup-corr-" + Guid.NewGuid().ToString("N"));
        var dupInst1 = ProcessInstance<SampleOrderState>.Create(ProcessId.NewId(), ProcessType.From("sqlite.dup1"), ProcessVersion.Initial, sharedDupCorr, new SampleOrderState("D1", 1m, false), now);
        var dupInst2 = ProcessInstance<SampleOrderState>.Create(ProcessId.NewId(), ProcessType.From("sqlite.dup2"), ProcessVersion.Initial, sharedDupCorr, new SampleOrderState("D2", 2m, false), now);
        (await store.SaveAsync(dupInst1)).Should().Be(ProcessSaveResult.Success);
        (await store.SaveAsync(dupInst2)).Should().Be(ProcessSaveResult.ConcurrencyConflict);

        // 4. BeginConnectionScopeAsync reuse + nested no-op + disposal + active OTel ActivityListener
        var recordedSpans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "EricksonLopez.Processes" && s.Version == "3.0.0",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => recordedSpans.Add(a)
        };
        ActivitySource.AddActivityListener(listener);

        var openBefore = store.ConnectionOpenCount;
        var scopedId = ProcessId.NewId();
        await using (var outerScope = await store.BeginConnectionScopeAsync())
        {
            store.ConnectionOpenCount.Should().Be(openBefore + 1);
            await using (var nestedScope = await store.BeginConnectionScopeAsync())
            {
                nestedScope.Should().NotBeNull();
                store.ConnectionOpenCount.Should().Be(openBefore + 1);
            }

            var scopedInst = ProcessInstance<SampleOrderState>.Create(
                scopedId, ProcessType.From("sqlite.scoped"), ProcessVersion.Initial, CorrelationId.From("corr-sc-" + Guid.NewGuid()), new SampleOrderState("SC", 50m, false), now);
            (await store.SaveAsync(scopedInst)).Should().Be(ProcessSaveResult.Success);
            var withComp = scopedInst.Advance(
                new SampleOrderState("SC2", 60m, true),
                ProcessStatus.Running,
                now.AddSeconds(1),
                newCompensations: [CompensationStep.Create("SqliteStep1", "payload-1", now)]);
            (await store.SaveAsync(withComp)).Should().Be(ProcessSaveResult.Success);
            var hydratedWithComp = await store.GetByIdAsync(scopedId);
            hydratedWithComp.Should().NotBeNull();
            hydratedWithComp!.RecordedCompensations.Should().ContainSingle().Which.StepName.Should().Be("SqliteStep1");
            store.ConnectionOpenCount.Should().Be(openBefore + 1);
        }

        // After scope disposal, next call opens a fresh connection
        (await store.ExistsAsync(scopedId)).Should().BeTrue();
        store.ConnectionOpenCount.Should().Be(openBefore + 2);

        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.save" &&
            Equals(a.GetTagItem("db.system"), "sqlite") &&
            Equals(a.GetTagItem("process.id"), scopedId.Value.ToString()) &&
            Equals(a.GetTagItem("process.revision"), 1L));
        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.get_by_id" &&
            Equals(a.GetTagItem("db.system"), "sqlite") &&
            Equals(a.GetTagItem("process.id"), scopedId.Value.ToString()));

        // 5. BeginTransactionScope guards, nested restoration of previous scope, concurrent active-tx rejection, and rollback
        await using var openConn = new SqliteConnection(_fixture.ConnectionString);
        await openConn.OpenAsync();
        await using var tx = (SqliteTransaction)await openConn.BeginTransactionAsync();

        ((Action)(() => store.BeginTransactionScope(null!, tx))).Should().Throw<ArgumentNullException>().WithParameterName("connection");
        ((Action)(() => store.BeginTransactionScope(openConn, null!))).Should().Throw<ArgumentNullException>().WithParameterName("transaction");

        await using var cmdWithTx = SqliteProcessStore<SampleOrderState>.CreateCommand("SELECT 1;", openConn, tx);
        cmdWithTx.CommandText.Should().Be("SELECT 1;");
        cmdWithTx.Connection.Should().BeSameAs(openConn);
        cmdWithTx.Transaction.Should().BeSameAs(tx);
        await using var noTxConn = new SqliteConnection(_fixture.ConnectionString);
        await noTxConn.OpenAsync();
        await using var cmdNoTx = SqliteProcessStore<SampleOrderState>.CreateCommand("SELECT 1;", noTxConn, null);
        cmdNoTx.CommandText.Should().Be("SELECT 1;");
        cmdNoTx.Connection.Should().BeSameAs(noTxConn);
        cmdNoTx.Transaction.Should().BeNull();

        await using var closedConn2 = new SqliteConnection(_fixture.ConnectionString);
        ((Action)(() => store.BeginTransactionScope(closedConn2, tx))).Should().Throw<ArgumentException>().WithMessage("*must be open*");

        SqliteProcessStore<SampleOrderState>? reEntrantStore = null;
        var probeSerializer = new ReEntrantDeserializeSerializer(_serializer, async () =>
        {
            await reEntrantStore!.ExistsAsync(ProcessId.NewId());
        });
        reEntrantStore = new SqliteProcessStore<SampleOrderState>(_fixture.ConnectionString, probeSerializer);

        var txPid = ProcessId.NewId();
        await using (await store.BeginConnectionScopeAsync())
        {
            var outerCount = store.ConnectionOpenCount;
            using (store.BeginTransactionScope(openConn, tx))
            {
                var txInst = ProcessInstance<SampleOrderState>.Create(
                    txPid, ProcessType.From("sqlite.tx"), ProcessVersion.Initial, CorrelationId.From("corr-tx-" + Guid.NewGuid()), new SampleOrderState("TX", 77m, false), now);
                (await store.SaveAsync(txInst)).Should().Be(ProcessSaveResult.Success);

                using (reEntrantStore.BeginTransactionScope(openConn, tx))
                {
                    await ((Func<Task>)(async () => await reEntrantStore.GetByIdAsync(txPid)))
                        .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Concurrent operations are not supported*");
                }

                await tx.RollbackAsync();
            }

            // Outer scope was restored when BeginTransactionScope disposed -> ExistsAsync reuses outerScope without opening a new connection!
            (await store.ExistsAsync(txPid)).Should().BeFalse();
            store.ConnectionOpenCount.Should().Be(outerCount);
        }

        // 6. Legacy SQLite table without RecordedCompensations column -> EnsureRecordedCompensationsColumnAsync migrates dynamically + NULL reader fallback
        var legacyDbPath = Path.Combine(Path.GetTempPath(), $"legacy-mut-{Guid.NewGuid():N}.db");
        var legacyConnStr = $"Data Source={legacyDbPath}";
        try
        {
            await using (var legConn = new SqliteConnection(legacyConnStr))
            {
                await legConn.OpenAsync();
                await using var ddl = new SqliteCommand("""
                    CREATE TABLE LegacyProc (
                        ProcessId TEXT PRIMARY KEY,
                        ProcessType TEXT NOT NULL,
                        Version INTEGER NOT NULL,
                        Status INTEGER NOT NULL,
                        Revision INTEGER NOT NULL,
                        CorrelationId TEXT NOT NULL,
                        StatePayload TEXT NOT NULL,
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL,
                        CompletedAt TEXT NULL
                    );
                    CREATE TABLE NullableCompProc (
                        ProcessId TEXT PRIMARY KEY,
                        ProcessType TEXT NOT NULL,
                        Version INTEGER NOT NULL,
                        Status INTEGER NOT NULL,
                        Revision INTEGER NOT NULL,
                        CorrelationId TEXT NOT NULL,
                        StatePayload TEXT NOT NULL,
                        RecordedCompensations TEXT NULL,
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL,
                        CompletedAt TEXT NULL
                    );
                    CREATE VIEW ReadOnlyLegacyView AS SELECT * FROM NullableCompProc;
                    CREATE VIRTUAL TABLE VirtualFtsProc USING fts5(ProcessId, ProcessType, Version, Status, Revision, CorrelationId, StatePayload, RecordedCompensations, CreatedAt, UpdatedAt, CompletedAt);
                    """, legConn);
                await ddl.ExecuteNonQueryAsync();
            }

            var legacyStore = new SqliteProcessStore<SampleOrderState>(legacyConnStr, _serializer, "LegacyProc");
            legacyStore.IsSchemaEnsured.Should().BeFalse();
            var legId = ProcessId.NewId();
            var legInst = ProcessInstance<SampleOrderState>.Create(
                legId, ProcessType.From("leg.proc"), ProcessVersion.Initial, CorrelationId.From("leg-c1"), new SampleOrderState("LEG", 5m, false), now);
            (await legacyStore.SaveAsync(legInst)).Should().Be(ProcessSaveResult.Success);
            legacyStore.IsSchemaEnsured.Should().BeTrue();
            (await legacyStore.GetByIdAsync(legId))!.RecordedCompensations.Should().BeEmpty();

            // Second store opened in strict ReadOnly mode against already-migrated LegacyProc hits pragma_table_info hasCol != null early return!
            var secondLegacyStore = new SqliteProcessStore<SampleOrderState>($"{legacyConnStr};Mode=ReadOnly", _serializer, "LegacyProc");
            (await secondLegacyStore.GetByIdAsync(legId))!.Id.Should().Be(legId);
            secondLegacyStore.IsSchemaEnsured.Should().BeTrue();

            // Missing table returns early from EnsureRecordedCompensationsColumnAsync without latching IsSchemaEnsured
            var missingTableStore = new SqliteProcessStore<SampleOrderState>(legacyConnStr, _serializer, "NonExistentTable");
            await ((Func<Task>)(async () => await missingTableStore.GetByIdAsync(legId))).Should().ThrowAsync<SqliteException>();
            missingTableStore.IsSchemaEnsured.Should().BeFalse();

            // NULL RecordedCompensations column read via reader.IsDBNull(7) -> []
            var nullCompId = ProcessId.NewId();
            await using (var legConn2 = new SqliteConnection(legacyConnStr))
            {
                await legConn2.OpenAsync();
                await using var insNull = new SqliteCommand("""
                    INSERT INTO NullableCompProc (ProcessId, ProcessType, Version, Status, Revision, CorrelationId, StatePayload, RecordedCompensations, CreatedAt, UpdatedAt, CompletedAt)
                    VALUES ($id, 'null.comp', 1, 0, 1, 'corr-nullcomp', '{"CustomerId":"NC","TotalAmount":1.0,"IsDelivered":false}', NULL, '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00', NULL);
                    """, legConn2);
                insNull.Parameters.AddWithValue("$id", nullCompId.Value.ToString());
                await insNull.ExecuteNonQueryAsync();
            }

            var nullCompStore = new SqliteProcessStore<SampleOrderState>(legacyConnStr, _serializer, "NullableCompProc");
            var loadedNullComp = await nullCompStore.GetByIdAsync(nullCompId);
            loadedNullComp.Should().NotBeNull();
            loadedNullComp!.RecordedCompensations.Should().BeEmpty();

            var viewStore = new SqliteProcessStore<SampleOrderState>(legacyConnStr, _serializer, "ReadOnlyLegacyView");
            (await viewStore.GetByIdAsync(nullCompId))!.Id.Should().Be(nullCompId);
            viewStore.IsSchemaEnsured.Should().BeTrue();

            var virtualFtsStore = new SqliteProcessStore<SampleOrderState>(legacyConnStr, _serializer, "VirtualFtsProc");
            (await virtualFtsStore.GetByIdAsync(nullCompId)).Should().BeNull();
            virtualFtsStore.IsSchemaEnsured.Should().BeTrue();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(legacyDbPath))
            {
                File.Delete(legacyDbPath);
            }
        }
    }
}
