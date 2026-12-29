// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace EricksonLopez.Processes.Storage.PostgreSql.Tests;

[Trait("Category", "Integration")]
public sealed class PostgreSqlProcessAdr046Tests : IClassFixture<PostgreSqlFixture>
{
    private readonly PostgreSqlFixture _fixture;
    private readonly SystemTextJsonProcessStateSerializer<SampleOrderState> _serializer;

    public PostgreSqlProcessAdr046Tests(PostgreSqlFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        _fixture = fixture;
        _serializer = new SystemTextJsonProcessStateSerializer<SampleOrderState>(
            PostgreSqlTestJsonContext.Default.SampleOrderState);
    }

    private sealed class OrderProjectionWriter : IProcessProjectionWriter<SampleOrderState>
    {
        public string ProjectionTableName { get; init; } = "order_process_projections";
        public bool ShouldThrow { get; init; }
        public int InvocationCount { get; private set; }

        public async ValueTask ProjectAsync(
            ProcessInstance<SampleOrderState> instance,
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            if (ShouldThrow)
            {
                throw new InvalidOperationException("Simulated projection failure.");
            }

            var sql = $"""
                INSERT INTO {ProjectionTableName} (process_id, customer_id, total_amount, status, revision)
                VALUES ($1, $2, $3, $4, $5)
                ON CONFLICT (process_id) DO UPDATE
                SET customer_id = EXCLUDED.customer_id,
                    total_amount = EXCLUDED.total_amount,
                    status = EXCLUDED.status,
                    revision = EXCLUDED.revision;
                """;

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = transaction;
            cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, instance.Id.Value);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, instance.State.CustomerId);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Numeric, instance.State.TotalAmount);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Integer, (int)instance.Status);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Bigint, instance.Revision.Value);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private sealed class TestLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue((logLevel, formatter(state, exception), exception));
        }
    }

    private async Task EnsureProjectionTableAsync(string tableName = "order_process_projections")
    {
        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {tableName} (
                process_id UUID PRIMARY KEY,
                customer_id TEXT NOT NULL,
                total_amount NUMERIC(18,2) NOT NULL,
                status INT NOT NULL,
                revision BIGINT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public void GenerateSchemaDdl_WithDefaultAndPathOpsOptions_ProducesValidGinIndexAndValidationGuards()
    {
        ((Action)(() => _ = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl(null!)))
            .Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl("123-bad")))
            .Should().Throw<ArgumentException>();
        ((Action)(() => _ = PostgreSqlProcessSchema.GenerateSchemaDdl("bad;table")))
            .Should().Throw<ArgumentException>();

        var defaultGin = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl("public.custom_sagas");
        defaultGin.Should().Be(
            "CREATE INDEX IF NOT EXISTS \"idx_public_custom_sagas_state_payload_gin\" ON \"public\".\"custom_sagas\" USING GIN (state_payload);");

        var pathOpsGin = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl("sagas", useJsonbPathOps: true);
        pathOpsGin.Should().Be(
            "CREATE INDEX IF NOT EXISTS \"idx_sagas_state_payload_gin\" ON \"sagas\" USING GIN (state_payload jsonb_path_ops);");

        var fullDdl = PostgreSqlProcessSchema.GenerateSchemaDdl("sagas", useJsonbPathOps: true);
        fullDdl.Should().Contain("CREATE TABLE IF NOT EXISTS \"sagas\"");
        fullDdl.Should().Contain("idx_sagas_correlation_id");
        fullDdl.Should().Contain("idx_sagas_status_updated_at");
        fullDdl.Should().Contain("USING GIN (state_payload jsonb_path_ops)");
    }

    [Fact]
    public async Task EnsureSchemaAsync_AgainstRealPostgres_CreatesGinIndexAndSupportsJsonbContainmentQueries()
    {
        await ((Func<Task>)(async () => await PostgreSqlProcessSchema.EnsureSchemaAsync((NpgsqlConnection)null!)))
            .Should().ThrowAsync<ArgumentNullException>();
        (await ((Func<Task>)(async () => await PostgreSqlProcessSchema.EnsureSchemaAsync((string)null!)))
            .Should().ThrowAsync<ArgumentNullException>()).Which.ParamName.Should().Be("connectionString");
        (await ((Func<Task>)(async () => await PostgreSqlProcessSchema.EnsureSchemaAsync("   ")))
            .Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("connectionString");

        const string tableName = "adr046_gin_sagas";
        var store = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, tableName);
        await store.EnsureSchemaAsync(useJsonbPathOps: false);

        var id = ProcessId.NewId();
        var instance = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.gin"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-gin-{id.Value:N}"),
            new SampleOrderState("VIP-GIN-42", 499.50m, true),
            DateTimeOffset.UtcNow);
        (await store.SaveAsync(instance)).Should().Be(ProcessSaveResult.Success);

        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();

        await using var idxCmd = conn.CreateCommand();
        idxCmd.CommandText = """
            SELECT indexname, indexdef
            FROM pg_indexes
            WHERE tablename = $1;
            """;
        idxCmd.Parameters.AddWithValue(NpgsqlDbType.Text, tableName);

        var indexes = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var reader = await idxCmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                indexes[reader.GetString(0)] = reader.GetString(1);
            }
        }

        indexes.Should().ContainKey($"idx_{tableName}_state_payload_gin");
        indexes[$"idx_{tableName}_state_payload_gin"].Should().Contain("USING gin (state_payload)");
        indexes.Should().ContainKey($"idx_{tableName}_correlation_id");
        indexes.Should().ContainKey($"idx_{tableName}_status_updated_at");

        await using var jsonbCmd = conn.CreateCommand();
        jsonbCmd.CommandText = $"SELECT process_id FROM \"{tableName}\" WHERE state_payload @> '{{\"CustomerId\":\"VIP-GIN-42\"}}'::jsonb;";
        var found = await jsonbCmd.ExecuteScalarAsync();
        found.Should().Be(id.Value);
    }

    [Fact]
    public async Task SaveAsync_WithProjectionWriter_PersistsStateAndRelationalProjectionAtomically()
    {
        await EnsureProjectionTableAsync();
        var writer = new OrderProjectionWriter();
        var store = new PostgreSqlProcessStore<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            "process_instances",
            logger: null,
            projectionWriter: writer);

        var id = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.proj"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-proj-{id.Value:N}"),
            new SampleOrderState("CUST-PROJ-1", 125.00m, false),
            now);

        (await store.SaveAsync(initial)).Should().Be(ProcessSaveResult.Success);
        writer.InvocationCount.Should().Be(1);

        var advanced = initial.Advance(
            new SampleOrderState("CUST-PROJ-1", 275.00m, true),
            ProcessStatus.Completed,
            now.AddSeconds(2));

        (await store.SaveAsync(advanced)).Should().Be(ProcessSaveResult.Success);
        writer.InvocationCount.Should().Be(2);

        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT customer_id, total_amount, status, revision FROM order_process_projections WHERE process_id = $1;";
        cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, id.Value);

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetString(0).Should().Be("CUST-PROJ-1");
        reader.GetDecimal(1).Should().Be(275.00m);
        reader.GetInt32(2).Should().Be((int)ProcessStatus.Completed);
        reader.GetInt64(3).Should().Be(2L);
    }

    [Fact]
    public async Task SaveAsync_WhenProjectionWriterThrows_RollsBackProcessStateAndProjectionAtomically()
    {
        await EnsureProjectionTableAsync();
        var failingWriter = new OrderProjectionWriter { ShouldThrow = true };
        var store = new PostgreSqlProcessStore<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            "process_instances",
            logger: null,
            projectionWriter: failingWriter);

        var id = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.proj.fail"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-proj-fail-{id.Value:N}"),
            new SampleOrderState("CUST-FAIL", 99.00m, false),
            now);

        Func<Task> act = async () => await store.SaveAsync(initial);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Simulated projection failure.");
        failingWriter.InvocationCount.Should().Be(1);

        // State must NOT have been committed when projection failed
        (await store.ExistsAsync(id)).Should().BeFalse();
    }

    [Fact]
    public async Task SaveAsync_WhenConcurrencyConflictOccursWithProjectionWriter_DoesNotInvokeProjectionAndRollsBack()
    {
        await EnsureProjectionTableAsync();
        var writer = new OrderProjectionWriter();
        var store = new PostgreSqlProcessStore<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            "process_instances",
            logger: null,
            projectionWriter: writer);

        var id = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.proj.conflict"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-proj-conf-{id.Value:N}"),
            new SampleOrderState("CUST-CONF", 10m, false),
            now);

        (await store.SaveAsync(initial)).Should().Be(ProcessSaveResult.Success);
        writer.InvocationCount.Should().Be(1);

        // Duplicate initial insert causes ConcurrencyConflict -> projection writer must NOT run again
        (await store.SaveAsync(initial)).Should().Be(ProcessSaveResult.ConcurrencyConflict);
        writer.InvocationCount.Should().Be(1);

        // Non-existent update causes NotFound -> projection writer must NOT run
        var missing = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.proj.missing"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-proj-miss-{Guid.NewGuid():N}"),
            new SampleOrderState("CUST-MISS", 10m, false),
            now).Advance(new SampleOrderState("CUST-MISS", 20m, false), ProcessStatus.Running, now.AddSeconds(1));

        (await store.SaveAsync(missing)).Should().Be(ProcessSaveResult.NotFound);
        writer.InvocationCount.Should().Be(1);
    }

    [Fact]
    public async Task SaveAsync_WithExternalTransactionScopeAndProjectionWriter_SharesSingleExternalTransaction()
    {
        await EnsureProjectionTableAsync();
        var writer = new OrderProjectionWriter();
        var store = new PostgreSqlProcessStore<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            "process_instances",
            logger: null,
            projectionWriter: writer);

        var id = ProcessId.NewId();
        var instance = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.proj.ext"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-proj-ext-{id.Value:N}"),
            new SampleOrderState("CUST-EXT", 555m, false),
            DateTimeOffset.UtcNow);

        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        using (store.BeginTransactionScope(conn, tx))
        {
            (await store.SaveAsync(instance)).Should().Be(ProcessSaveResult.Success);
            writer.InvocationCount.Should().Be(1);
        }

        // Rollback external transaction -> both process_instances and projection must roll back
        await tx.RollbackAsync();
        (await store.ExistsAsync(id)).Should().BeFalse();

        await using var verifyCmd = conn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(1) FROM order_process_projections WHERE process_id = $1;";
        verifyCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, id.Value);
        ((long)(await verifyCmd.ExecuteScalarAsync())!).Should().Be(0L);
    }

    [Fact]
    public void PostgreSqlProcessSweeperOptions_AndComputeAdvisoryLockKey_EnforceValidationInvariants()
    {
        var options = new PostgreSqlProcessSweeperOptions();
        options.TableName.Should().Be("process_instances");
        options.StaleThreshold.Should().Be(TimeSpan.FromMinutes(5));
        options.SweepInterval.Should().Be(TimeSpan.FromSeconds(30));
        options.BatchSize.Should().Be(100);
        options.AdvisoryLockKey.Should().BeNull();
        options.TargetStatuses.Should().BeEquivalentTo([
            ProcessStatus.Initialized,
            ProcessStatus.Running,
            ProcessStatus.Suspended,
            ProcessStatus.Compensating
        ]);

        ((Action)(() => options.TableName = null!)).Should().Throw<ArgumentNullException>();
        ((Action)(() => options.TableName = "bad;name")).Should().Throw<ArgumentException>();
        ((Action)(() => options.StaleThreshold = TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>()
            .Which.Message.Should().Contain("StaleThreshold");
        ((Action)(() => options.StaleThreshold = TimeSpan.FromSeconds(-1))).Should().Throw<ArgumentOutOfRangeException>()
            .Which.Message.Should().Contain("StaleThreshold");
        ((Action)(() => options.SweepInterval = TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>()
            .Which.Message.Should().Contain("SweepInterval");
        ((Action)(() => options.BatchSize = 0)).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => options.BatchSize = 10001)).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => options.TargetStatuses = null!)).Should().Throw<ArgumentNullException>();
        ((Action)(() => options.TargetStatuses = [])).Should().Throw<ArgumentException>()
            .Which.Message.Should().Contain("TargetStatuses");
        ((Action)(() => options.TargetStatuses = [ProcessStatus.Completed])).Should().Throw<ArgumentException>()
            .Which.Message.Should().Contain("terminal or undefined");
        ((Action)(() => options.TargetStatuses = [(ProcessStatus)99])).Should().Throw<ArgumentException>()
            .Which.Message.Should().Contain("terminal or undefined");

        options.TableName = "public.sagas";
        options.StaleThreshold = TimeSpan.FromMinutes(2);
        options.SweepInterval = TimeSpan.FromSeconds(5);
        options.BatchSize = 25;
        options.AdvisoryLockKey = 4242L;
        options.TargetStatuses = [ProcessStatus.Running, ProcessStatus.Compensating];

        var key1 = PostgreSqlProcessSweeper<SampleOrderState>.ComputeAdvisoryLockKey("process_instances");
        var key2 = PostgreSqlProcessSweeper<SampleOrderState>.ComputeAdvisoryLockKey("process_instances");
        var key3 = PostgreSqlProcessSweeper<SampleOrderState>.ComputeAdvisoryLockKey("other_table");
        key1.Should().Be(key2);
        key1.Should().NotBe(key3);

        ((Action)(() => _ = PostgreSqlProcessSweeper<SampleOrderState>.ComputeAdvisoryLockKey("bad-table")))
            .Should().Throw<ArgumentException>();
        ((Action)(() => _ = new PostgreSqlProcessSweeper<SampleOrderState>("  ", _serializer)))
            .Should().Throw<ArgumentException>();
        ((Action)(() => _ = new PostgreSqlProcessSweeper<SampleOrderState>(_fixture.ConnectionString, null!)))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task SweepOnceAsync_WithAdvisoryLockAndContention_RecoversOnlyStaleNonTerminalInstances()
    {
        const string tableName = "adr046_sweeper_sagas";
        await PostgreSqlProcessSchema.EnsureSchemaAsync(_fixture.ConnectionString, tableName);

        var t0 = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(t0);
        var store = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, tableName);

        // Seed 2 stale non-terminal instances, 1 fresh non-terminal, 1 stale terminal
        var stale1 = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.sweep"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-sw-1-{Guid.NewGuid():N}"),
            new SampleOrderState("STALE-1", 10m, false),
            t0.AddMinutes(-15));
        (await store.SaveAsync(stale1)).Should().Be(ProcessSaveResult.Success);

        var stale2Init = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.sweep"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-sw-2-{Guid.NewGuid():N}"),
            new SampleOrderState("STALE-2", 20m, false),
            t0.AddMinutes(-12));
        (await store.SaveAsync(stale2Init)).Should().Be(ProcessSaveResult.Success);
        var stale2Running = stale2Init.Advance(
            new SampleOrderState("STALE-2", 20m, false),
            ProcessStatus.Running,
            t0.AddMinutes(-10),
            newCompensations: [CompensationStep.Create("StepA", "payloadA", t0.AddMinutes(-10))]);
        (await store.SaveAsync(stale2Running)).Should().Be(ProcessSaveResult.Success);

        var fresh = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.sweep"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-sw-3-{Guid.NewGuid():N}"),
            new SampleOrderState("FRESH", 30m, false),
            t0.AddMinutes(-1));
        (await store.SaveAsync(fresh)).Should().Be(ProcessSaveResult.Success);

        var staleCompletedInit = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.sweep"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-sw-4-{Guid.NewGuid():N}"),
            new SampleOrderState("DONE", 40m, true),
            t0.AddMinutes(-20));
        (await store.SaveAsync(staleCompletedInit)).Should().Be(ProcessSaveResult.Success);
        var staleCompleted = staleCompletedInit.Advance(
            new SampleOrderState("DONE", 40m, true),
            ProcessStatus.Completed,
            t0.AddMinutes(-19));
        (await store.SaveAsync(staleCompleted)).Should().Be(ProcessSaveResult.Success);

        var logger = new TestLogger<PostgreSqlProcessSweeper<SampleOrderState>>();
        var sweeper = new PostgreSqlProcessSweeper<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            new PostgreSqlProcessSweeperOptions
            {
                TableName = tableName,
                StaleThreshold = TimeSpan.FromMinutes(5),
                BatchSize = 10
            },
            fakeTime,
            logger);

        sweeper.QuotedTableName.Should().Be($"\"{tableName}\"");

        await ((Func<Task>)(async () => await sweeper.SweepOnceAsync(null!))).Should().ThrowAsync<ArgumentNullException>();
        await ((Func<Task>)(async () => await sweeper.RunAsync(null!, CancellationToken.None))).Should().ThrowAsync<ArgumentNullException>();

        var recordedSpans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "EricksonLopez.Processes",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => recordedSpans.Add(a)
        };
        ActivitySource.AddActivityListener(listener);

        // 1. Contention: Hold pg_advisory_xact_lock on another PostgreSQL transaction
        await using (var competingConn = new NpgsqlConnection(_fixture.ConnectionString))
        {
            await competingConn.OpenAsync();
            await using var competingTx = await competingConn.BeginTransactionAsync();
            await using (var lockCmd = competingConn.CreateCommand())
            {
                lockCmd.Transaction = competingTx;
                lockCmd.CommandText = "SELECT pg_advisory_xact_lock($1);";
                lockCmd.Parameters.AddWithValue(NpgsqlDbType.Bigint, sweeper.AdvisoryLockKey);
                await lockCmd.ExecuteNonQueryAsync();
            }

            var contendedCallbackCount = 0;
            var contendedResult = await sweeper.SweepOnceAsync((_, _) =>
            {
                contendedCallbackCount++;
                return ValueTask.CompletedTask;
            });

            contendedResult.LockAcquired.Should().BeFalse();
            contendedResult.InspectedCount.Should().Be(0);
            contendedResult.RecoveredCount.Should().Be(0);
            contendedResult.SweptAt.Should().Be(t0);
            contendedCallbackCount.Should().Be(0);

            recordedSpans.Should().Contain(a =>
                a.OperationName == "db.sweep" &&
                a.Source.Version == "3.0.0" &&
                Equals(a.GetTagItem("db.system"), "postgresql") &&
                Equals(a.GetTagItem("db.collection.name"), tableName) &&
                Equals(a.GetTagItem("process.sweeper.lock_key"), sweeper.AdvisoryLockKey) &&
                Equals(a.GetTagItem("process.sweeper.lock_acquired"), false));

            await competingTx.RollbackAsync();
        }

        // 2. After competing lock releases, sweeper acquires pg_try_advisory_xact_lock and recovers stale1 then stale2Running
        var recoveredIds = new List<ProcessId>();
        var sweepResult = await sweeper.SweepOnceAsync(async (inst, ct) =>
        {
            recoveredIds.Add(inst.Id);
            if (inst.Id == stale2Running.Id)
            {
                inst.RecordedCompensations.Should().ContainSingle(c => c.StepName == "StepA");
            }

            var failed = inst.Advance(inst.State, ProcessStatus.Failed, fakeTime.GetUtcNow());
            (await store.SaveAsync(failed, ct)).Should().Be(ProcessSaveResult.Success);
        });

        sweepResult.LockAcquired.Should().BeTrue();
        sweepResult.InspectedCount.Should().Be(2);
        sweepResult.RecoveredCount.Should().Be(2);
        recoveredIds.Should().Equal(stale1.Id, stale2Running.Id);

        (await store.GetByIdAsync(stale1.Id))!.Status.Should().Be(ProcessStatus.Failed);
        (await store.GetByIdAsync(stale2Running.Id))!.Status.Should().Be(ProcessStatus.Failed);
        (await store.GetByIdAsync(fresh.Id))!.Status.Should().Be(ProcessStatus.Initialized);
        (await store.GetByIdAsync(staleCompleted.Id))!.Status.Should().Be(ProcessStatus.Completed);

        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("recovered 2"));
        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.sweep" &&
            Equals(a.GetTagItem("process.sweeper.lock_acquired"), true) &&
            Equals(a.GetTagItem("process.sweeper.inspected_count"), 2) &&
            Equals(a.GetTagItem("process.sweeper.recovered_count"), 2));
        recordedSpans.Should().Contain(a => a.OperationName == "db.save" && Equals(a.GetTagItem("db.system"), "postgresql"));
        recordedSpans.Should().Contain(a => a.OperationName == "db.get_by_id" && Equals(a.GetTagItem("db.system"), "postgresql"));

        // 2b. Empty sweep does not emit LogSweepCompleted
        var emptyLogger = new TestLogger<PostgreSqlProcessSweeper<SampleOrderState>>();
        var emptySweeper = new PostgreSqlProcessSweeper<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            new PostgreSqlProcessSweeperOptions { TableName = tableName, StaleThreshold = TimeSpan.FromMinutes(5) },
            fakeTime,
            emptyLogger);
        var emptySweep = await emptySweeper.SweepOnceAsync((_, _) => ValueTask.CompletedTask);
        emptySweep.InspectedCount.Should().Be(0);
        emptyLogger.Entries.Should().BeEmpty();

        // 3. Verify RunAsync resilience against callback exceptions & cancellation
        using var runCts = new CancellationTokenSource();
        var observedErrors = new ConcurrentBag<Exception>();
        var errorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runSweeper = new PostgreSqlProcessSweeper<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            new PostgreSqlProcessSweeperOptions
            {
                TableName = tableName,
                StaleThreshold = TimeSpan.FromSeconds(1),
                SweepInterval = TimeSpan.FromMilliseconds(20)
            },
            TimeProvider.System,
            logger);

        // Seed one more stale row to trigger callback error
        var errInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.sweep.err"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-sw-err-{Guid.NewGuid():N}"),
            new SampleOrderState("ERR", 5m, false),
            DateTimeOffset.UtcNow.AddMinutes(-5));
        (await store.SaveAsync(errInst)).Should().Be(ProcessSaveResult.Success);

        var runTask = runSweeper.RunAsync(
            (_, _) => ValueTask.FromException(new InvalidOperationException("Transient sweep error")),
            runCts.Token,
            ex =>
            {
                observedErrors.Add(ex);
                errorTcs.TrySetResult();
            });

        await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await runCts.CancelAsync();
        await runTask;

        observedErrors.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>();
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Error);
    }

    [Fact]
    public void AddPostgreSqlProcessProjectionWriter_AndSweeper_ResolveCorrectlyFromDI()
    {
        IServiceCollection? nullServices = null;
        ((Action)(() => nullServices!.AddPostgreSqlProcessProjectionWriter<SampleOrderState, OrderProjectionWriter>()))
            .Should().Throw<ArgumentNullException>();
        var configureInvokedOnNull = false;
        ((Action)(() => nullServices!.AddPostgreSqlProcessSweeper<SampleOrderState>(_fixture.ConnectionString, _ => configureInvokedOnNull = true)))
            .Should().Throw<ArgumentNullException>();
        configureInvokedOnNull.Should().BeFalse();

        var services = new ServiceCollection();
        ((Action)(() => services.AddPostgreSqlProcessSweeper<SampleOrderState>("   ")))
            .Should().Throw<ArgumentException>();

        services.AddSingleton<IProcessStateSerializer<SampleOrderState>>(_serializer);
        services.AddPostgreSqlProcessProjectionWriter<SampleOrderState, OrderProjectionWriter>();
        services.AddPostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString);
        services.AddPostgreSqlProcessSweeper<SampleOrderState>(_fixture.ConnectionString, opts =>
        {
            opts.BatchSize = 50;
            opts.AdvisoryLockKey = 777L;
        });

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IProcessProjectionWriter<SampleOrderState>>().Should().BeOfType<OrderProjectionWriter>();
        provider.GetRequiredService<IProcessStore<SampleOrderState>>().Should().BeOfType<PostgreSqlProcessStore<SampleOrderState>>();
        var sweeper = provider.GetRequiredService<PostgreSqlProcessSweeper<SampleOrderState>>();
        sweeper.AdvisoryLockKey.Should().Be(777L);
    }

    [Fact]
    public async Task StoreAndSweeper_EdgeCasesAndCancellation_KillMutationBranches()
    {
        // 1. AcquireConnectionAsync failure cleanup when host/port is unreachable
        var badStore = new PostgreSqlProcessStore<SampleOrderState>(
            "Host=127.0.0.1;Port=1;Database=none;Username=postgres;Password=x;Timeout=1;",
            _serializer);
        await ((Func<Task>)(async () => await badStore.GetByIdAsync(ProcessId.NewId())))
            .Should().ThrowAsync<Exception>();

        // 2. Null recorded_compensations and non-null completed_at hydration in Store and Sweeper
        const string nullCompTable = "adr046_null_comp_sagas";
        await PostgreSqlProcessSchema.EnsureSchemaAsync(_fixture.ConnectionString, nullCompTable);
        var rowId = ProcessId.NewId();
        var completedRowId = ProcessId.NewId();
        var utcBase = DateTimeOffset.UtcNow.AddHours(-1);
        var now = new DateTimeOffset(utcBase.Year, utcBase.Month, utcBase.Day, utcBase.Hour, utcBase.Minute, utcBase.Second, TimeSpan.Zero);
        await using (var conn = new NpgsqlConnection(_fixture.ConnectionString))
        {
            await conn.OpenAsync();
            await using (var alterCmd = conn.CreateCommand())
            {
                alterCmd.CommandText = $"ALTER TABLE {nullCompTable} ALTER COLUMN recorded_compensations DROP NOT NULL;";
                await alterCmd.ExecuteNonQueryAsync();
            }

            await using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.CommandText = $$"""
                    INSERT INTO {{nullCompTable}} (
                        process_id, process_type, version, status, revision, correlation_id,
                        state_payload, recorded_compensations, created_at, updated_at, completed_at
                    ) VALUES
                    ($1, 'order.null', 1, 1, 1, $2, '{"CustomerId":"NULLC","TotalAmount":1,"IsCompleted":false}'::jsonb, NULL, $3, $3, $6),
                    ($4, 'order.null', 1, 3, 2, $5, '{"CustomerId":"DONE2","TotalAmount":2,"IsCompleted":true}'::jsonb, NULL, $3, $3, $6);
                    """;
                insertCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, rowId.Value);
                insertCmd.Parameters.AddWithValue(NpgsqlDbType.Text, $"corr-null-1-{Guid.NewGuid():N}");
                insertCmd.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, now);
                insertCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, completedRowId.Value);
                insertCmd.Parameters.AddWithValue(NpgsqlDbType.Text, $"corr-null-2-{Guid.NewGuid():N}");
                insertCmd.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, now.AddMinutes(1));
                await insertCmd.ExecuteNonQueryAsync();
            }
        }

        var store = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, nullCompTable);
        var loaded1 = await store.GetByIdAsync(rowId);
        loaded1.Should().NotBeNull();
        loaded1!.RecordedCompensations.Should().BeEmpty();
        loaded1.CompletedAt.Should().Be(now.AddMinutes(1));

        var loaded2 = await store.GetByIdAsync(completedRowId);
        loaded2.Should().NotBeNull();
        loaded2!.RecordedCompensations.Should().BeEmpty();
        loaded2.CompletedAt.Should().Be(now.AddMinutes(1));

        // Sweeper hydration with NULL recorded_compensations and cancellation mid-batch
        var row2Id = ProcessId.NewId();
        var secondStale = ProcessInstance<SampleOrderState>.Create(
            row2Id, ProcessType.From("order.null"), ProcessVersion.Initial,
            CorrelationId.From($"corr-null-3-{Guid.NewGuid():N}"),
            new SampleOrderState("STALE-B", 3m, false), now);
        (await store.SaveAsync(secondStale)).Should().Be(ProcessSaveResult.Success);

        var fakeTime = new FakeTimeProvider(now.AddHours(1));
        var sweeper = new PostgreSqlProcessSweeper<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            new PostgreSqlProcessSweeperOptions
            {
                TableName = nullCompTable,
                StaleThreshold = TimeSpan.FromMinutes(5),
                SweepInterval = TimeSpan.FromMilliseconds(15)
            },
            fakeTime);

        using var midCts = new CancellationTokenSource();
        var sweepCallbacks = 0;
        await ((Func<Task>)(async () => await sweeper.SweepOnceAsync(
            (inst, _) =>
            {
                sweepCallbacks++;
                inst.RecordedCompensations.Should().BeEmpty();
                if (inst.Id == rowId)
                {
                    inst.CompletedAt.Should().Be(now.AddMinutes(1));
                }

                midCts.Cancel();
                return ValueTask.CompletedTask;
            },
            midCts.Token))).Should().ThrowAsync<OperationCanceledException>();
        sweepCallbacks.Should().Be(1);

        // 3. RunAsync loops multiple ticks, handles cancellation during SweepOnceAsync AND during timer wait
        var tickSweeper = new PostgreSqlProcessSweeper<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            new PostgreSqlProcessSweeperOptions
            {
                TableName = nullCompTable,
                StaleThreshold = TimeSpan.FromMinutes(5),
                SweepInterval = TimeSpan.FromMilliseconds(15)
            },
            TimeProvider.System);

        using var loopCts = new CancellationTokenSource();
        var tickCount = 0;
        await tickSweeper.RunAsync(
            (_, _) =>
            {
                if (Interlocked.Increment(ref tickCount) >= 2)
                {
                    loopCts.Cancel();
                }

                return ValueTask.CompletedTask;
            },
            loopCts.Token);
        tickCount.Should().BeGreaterThanOrEqualTo(2);

        using var waitCts = new CancellationTokenSource();
        var waitTickSweeper = new PostgreSqlProcessSweeper<SampleOrderState>(
            _fixture.ConnectionString,
            _serializer,
            new PostgreSqlProcessSweeperOptions
            {
                TableName = nullCompTable,
                StaleThreshold = TimeSpan.FromMinutes(5),
                SweepInterval = TimeSpan.FromSeconds(10)
            },
            TimeProvider.System);
        var waitDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitTask = waitTickSweeper.RunAsync(
            (_, _) =>
            {
                waitDone.TrySetResult();
                return ValueTask.CompletedTask;
            },
            waitCts.Token);
        await waitDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await waitCts.CancelAsync();
        await waitTask;
    }
}
