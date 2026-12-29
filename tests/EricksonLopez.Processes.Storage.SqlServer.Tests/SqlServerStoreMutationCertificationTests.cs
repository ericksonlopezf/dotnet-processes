// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace EricksonLopez.Processes.Storage.SqlServer.Tests;

[Trait("Category", "Integration")]
public sealed class SqlServerStoreMutationCertificationTests : IClassFixture<MsSqlFixture>
{
    private readonly MsSqlFixture _fixture;
    private readonly SystemTextJsonProcessStateSerializer<SampleOrderState> _serializer;

    public SqlServerStoreMutationCertificationTests(MsSqlFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        _fixture = fixture;
        _serializer = new SystemTextJsonProcessStateSerializer<SampleOrderState>(
            SqlServerTestJsonContext.Default.SampleOrderState);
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

    private sealed class CapturingLogger : ILogger<SqlServerProcessStore<SampleOrderState>>
    {
        public readonly List<(LogLevel Level, EventId Id, string Message)> Entries = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }

    [Fact]
    public void SqlServerStorageOptions_ValidateCrossPlatformTlsConfiguration_KillsAllMutants()
    {
        var opts = new SqlServerStorageOptions();
        opts.ConnectionString.Should().BeEmpty();
        opts.TableName.Should().Be("ProcessInstances");
        opts.ConnectionString = "Server=db;";
        opts.TableName = "dbo.Custom";
        opts.ConnectionString.Should().Be("Server=db;");
        opts.TableName.Should().Be("dbo.Custom");

        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration("   ", logger: null, simulateNonWindows: true).Should().BeFalse();
        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration("invalid === conn string", logger: null, simulateNonWindows: true).Should().BeFalse();
        if (OperatingSystem.IsWindows())
        {
            SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
                "Server=localhost;Encrypt=True;TrustServerCertificate=False;",
                logger: null,
                simulateNonWindows: false).Should().BeFalse();
        }
        else
        {
            SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
                "Server=localhost;Encrypt=True;TrustServerCertificate=False;",
                logger: null,
                simulateNonWindows: false).Should().BeTrue();
        }

        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            "Server=localhost;Encrypt=False;TrustServerCertificate=False;",
            logger: null,
            simulateNonWindows: true).Should().BeFalse();

        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            "Server=localhost;Encrypt=True;TrustServerCertificate=True;",
            logger: null,
            simulateNonWindows: true).Should().BeFalse();

        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            "Server=localhost;Encrypt=True;TrustServerCertificate=False;",
            logger: null,
            simulateNonWindows: true).Should().BeTrue();

        var logger = new CapturingLogger();
        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            "Server=localhost;Encrypt=True;TrustServerCertificate=False;",
            logger,
            simulateNonWindows: true).Should().BeTrue();
        logger.Entries.Should().ContainSingle();
        logger.Entries[0].Level.Should().Be(LogLevel.Warning);
        logger.Entries[0].Id.Id.Should().Be(1848);
        logger.Entries[0].Message.Should().Contain("Encrypt=True");
        logger.Entries[0].Message.Should().Contain(RuntimeInformation.OSDescription);
    }

    [Fact]
    public async Task Constructor_DiExtensions_IdentifierLimits_Scopes_Transactions_And_Tracing_KillAllMutants()
    {
        // 1. Constructor & DI guards
        ((Action)(() => _ = new SqlServerProcessStore<SampleOrderState>("   ", _serializer))).Should().Throw<ArgumentException>();
        ((Action)(() => _ = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "bad;drop"))).Should().Throw<ArgumentException>();

        var qualifiedStore = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "dbo.ProcessInstances");
        qualifiedStore.QuotedTableName.Should().Be("[dbo].[ProcessInstances]");

        var ctorLogger = new CapturingLogger();
        _ = new SqlServerProcessStore<SampleOrderState>(
            "Server=localhost;Encrypt=True;TrustServerCertificate=False;",
            _serializer,
            "dbo.ProcessInstances",
            ctorLogger);
        if (!OperatingSystem.IsWindows())
        {
            ctorLogger.Entries.Should().ContainSingle(e => e.Id.Id == 1848 && e.Level == LogLevel.Warning);
        }

        IServiceCollection? nullServices = null;
        ((Action)(() => nullServices!.AddSqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString))).Should().Throw<ArgumentNullException>();
        var services = new ServiceCollection();
        ((Action)(() => services.AddSqlServerProcessStore<SampleOrderState>("   "))).Should().Throw<ArgumentException>();
        services.AddSingleton<IProcessStateSerializer<SampleOrderState>>(_serializer);
        services.AddSqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString);
        using var sp = services.BuildServiceProvider();
        sp.GetRequiredService<IProcessStore<SampleOrderState>>().Should().BeOfType<SqlServerProcessStore<SampleOrderState>>();

        var store = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer);

        // 2. Pre-canceled OpenAsync failure exercises catch { DisposeAsync; throw; }
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        await ((Func<Task>)(async () => await store.BeginConnectionScopeAsync(canceledCts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await store.GetByIdAsync(ProcessId.NewId(), canceledCts.Token))).Should().ThrowAsync<OperationCanceledException>();

        // 3. Identifier validation boundaries (Guid.Empty, 128 OK vs 129 rejected, null instance)
        await ((Func<Task>)(async () => await store.SaveAsync(null!))).Should().ThrowAsync<ArgumentNullException>();

        var now = DateTimeOffset.UtcNow;
        var emptyIdInst = new ProcessInstance<SampleOrderState>(
            default,
            ProcessType.From("t.sql"),
            ProcessVersion.Initial,
            ProcessStatus.Initialized,
            Revision.Initial,
            CorrelationId.From("c-empty"),
            now,
            now,
            null,
            new SampleOrderState("C", 1m, false));
        await ((Func<Task>)(async () => await store.SaveAsync(emptyIdInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*Id cannot be empty*");

        var len128Type = ProcessType.From(new string('s', 128));
        var len128Corr = ("sql128-" + Guid.NewGuid().ToString("N")).PadRight(128, 'x');
        var exact128Inst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), len128Type, ProcessVersion.Initial, CorrelationId.From(len128Corr), new SampleOrderState("C128", 10m, false), now);
        (await store.SaveAsync(exact128Inst)).Should().Be(ProcessSaveResult.Success);
        (await store.GetByCorrelationIdAsync(CorrelationId.From(len128Corr)))!.Id.Should().Be(exact128Inst.Id);

        var over129TypeInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), ProcessType.From(new string('s', 129)), ProcessVersion.Initial, CorrelationId.From("c-ok-" + Guid.NewGuid()), new SampleOrderState("C", 1m, false), now);
        var over129CorrInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), ProcessType.From("s.ok"), ProcessVersion.Initial, CorrelationId.From(new string('c', 129)), new SampleOrderState("C", 1m, false), now);
        await ((Func<Task>)(async () => await store.SaveAsync(over129TypeInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.SaveAsync(over129CorrInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.GetByCorrelationIdAsync(CorrelationId.From(new string('c', 129))))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.GetByCorrelationIdAsync(default))).Should().ThrowAsync<ArgumentException>();

        var sharedDupCorr = CorrelationId.From("sql-dup-corr-" + Guid.NewGuid().ToString("N"));
        var dupInst1 = ProcessInstance<SampleOrderState>.Create(ProcessId.NewId(), ProcessType.From("sql.dup1"), ProcessVersion.Initial, sharedDupCorr, new SampleOrderState("D1", 1m, false), now);
        var dupInst2 = ProcessInstance<SampleOrderState>.Create(ProcessId.NewId(), ProcessType.From("sql.dup2"), ProcessVersion.Initial, sharedDupCorr, new SampleOrderState("D2", 2m, false), now);
        (await store.SaveAsync(dupInst1)).Should().Be(ProcessSaveResult.Success);
        (await store.SaveAsync(dupInst2)).Should().Be(ProcessSaveResult.ConcurrencyConflict);

        // 4. BeginConnectionScopeAsync reuse + nested no-op + parallel Task.WhenAll exclusive fallback + OTel spans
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
                scopedId, ProcessType.From("sql.scoped"), ProcessVersion.Initial, CorrelationId.From("corr-sqlsc-" + Guid.NewGuid()), new SampleOrderState("SC", 50m, false), now);
            (await store.SaveAsync(scopedInst)).Should().Be(ProcessSaveResult.Success);
            var withComp = scopedInst.Advance(
                new SampleOrderState("SC2", 60m, true),
                ProcessStatus.Running,
                now.AddSeconds(1),
                newCompensations: [CompensationStep.Create("SqlStep1", "p1", now)]);
            (await store.SaveAsync(withComp)).Should().Be(ProcessSaveResult.Success);

            var r1 = store.GetByIdAsync(scopedId).AsTask();
            var r2 = store.GetByIdAsync(scopedId).AsTask();
            var r3 = store.ExistsAsync(scopedId).AsTask();
            await Task.WhenAll(r1, r2, r3);
            (await r1)!.RecordedCompensations.Should().ContainSingle().Which.StepName.Should().Be("SqlStep1");
            (await r2).Should().NotBeNull();
            (await r3).Should().BeTrue();
        }

        var countAfterScope = store.ConnectionOpenCount;
        (await store.ExistsAsync(scopedId)).Should().BeTrue();
        store.ConnectionOpenCount.Should().Be(countAfterScope + 1);

        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.save" &&
            Equals(a.GetTagItem("db.system"), "mssql") &&
            Equals(a.GetTagItem("process.id"), scopedId.Value.ToString()) &&
            Equals(a.GetTagItem("process.revision"), 1L));
        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.get_by_id" &&
            Equals(a.GetTagItem("db.system"), "mssql") &&
            Equals(a.GetTagItem("process.id"), scopedId.Value.ToString()));

        // 5. BeginTransactionScope guards, nested scope restoration, concurrent active-tx rejection, & rollback atomicity
        await using var openConn = new SqlConnection(_fixture.ConnectionString);
        await openConn.OpenAsync();
        await using var tx = (SqlTransaction)await openConn.BeginTransactionAsync();

        ((Action)(() => store.BeginTransactionScope(null!, tx))).Should().Throw<ArgumentNullException>().WithParameterName("connection");
        ((Action)(() => store.BeginTransactionScope(openConn, null!))).Should().Throw<ArgumentNullException>().WithParameterName("transaction");

        await using var closedConn2 = new SqlConnection(_fixture.ConnectionString);
        ((Action)(() => store.BeginTransactionScope(closedConn2, tx))).Should().Throw<ArgumentException>().WithMessage("*must be open*");

        SqlServerProcessStore<SampleOrderState>? reEntrantStore = null;
        var probeSerializer = new ReEntrantDeserializeSerializer(_serializer, async () =>
        {
            await reEntrantStore!.ExistsAsync(ProcessId.NewId());
        });
        reEntrantStore = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, probeSerializer);

        var txPid = ProcessId.NewId();
        await using (await store.BeginConnectionScopeAsync())
        {
            var outerCount = store.ConnectionOpenCount;
            using (store.BeginTransactionScope(openConn, tx))
            {
                var txInst = ProcessInstance<SampleOrderState>.Create(
                    txPid, ProcessType.From("sql.tx"), ProcessVersion.Initial, CorrelationId.From("corr-sqltx-" + Guid.NewGuid()), new SampleOrderState("TX", 77m, false), now);
                (await store.SaveAsync(txInst)).Should().Be(ProcessSaveResult.Success);

                using (reEntrantStore.BeginTransactionScope(openConn, tx))
                {
                    await ((Func<Task>)(async () => await reEntrantStore.GetByIdAsync(txPid)))
                        .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Concurrent operations are not supported*");
                }

                await tx.RollbackAsync();
            }

            (await store.ExistsAsync(txPid)).Should().BeFalse();
            store.ConnectionOpenCount.Should().Be(outerCount);
        }

        // 6. Legacy table with NULL RecordedCompensations exercises reader.IsDBNull(7) fallback
        const string legacyDdl = """
            IF OBJECT_ID(N'dbo.LegacyNullCompProcessInstances', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.LegacyNullCompProcessInstances (
                    ProcessId UNIQUEIDENTIFIER PRIMARY KEY,
                    ProcessType NVARCHAR(128) NOT NULL,
                    Version INT NOT NULL,
                    Status INT NOT NULL,
                    Revision BIGINT NOT NULL,
                    CorrelationId NVARCHAR(128) NOT NULL,
                    StatePayload NVARCHAR(MAX) NOT NULL,
                    RecordedCompensations NVARCHAR(MAX) NULL,
                    CreatedAt DATETIMEOFFSET NOT NULL,
                    UpdatedAt DATETIMEOFFSET NOT NULL,
                    CompletedAt DATETIMEOFFSET NULL
                );
            END
            """;
        var legacyPid = ProcessId.NewId();
        var legacyPayload = System.Text.Encoding.UTF8.GetString(_serializer.Serialize(new SampleOrderState("Legacy", 12m, false)));
        await using (var legacyCmd = new SqlCommand(legacyDdl, openConn))
        {
            await legacyCmd.ExecuteNonQueryAsync();
        }

        const string insertNullCompSql = """
            INSERT INTO dbo.LegacyNullCompProcessInstances (
                ProcessId, ProcessType, Version, Status, Revision, CorrelationId,
                StatePayload, RecordedCompensations, CreatedAt, UpdatedAt, CompletedAt
            )
            VALUES (
                @Id, N'sql.legacy', 1, 1, 0, @Corr,
                @Payload, NULL, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), NULL
            );
            """;
        await using (var insCmd = new SqlCommand(insertNullCompSql, openConn))
        {
            insCmd.Parameters.AddWithValue("@Id", legacyPid.Value);
            insCmd.Parameters.AddWithValue("@Corr", "legacy-corr-" + Guid.NewGuid().ToString("N"));
            insCmd.Parameters.AddWithValue("@Payload", legacyPayload);
            await insCmd.ExecuteNonQueryAsync();
        }

        var legacyStore = new SqlServerProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "dbo.LegacyNullCompProcessInstances");
        var legacyHydrated = await legacyStore.GetByIdAsync(legacyPid);
        legacyHydrated.Should().NotBeNull();
        legacyHydrated!.RecordedCompensations.Should().BeEmpty();
    }
}
