// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.IntegrationTests.Fixtures;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.Storage.MySql;
using EricksonLopez.Processes.Storage.Oracle;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.Storage.SqlServer;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.Storage.IntegrationTests.ContractVerification;

public sealed record ContractSagaState(
    string OrderCode,
    decimal TotalAmount,
    string UnicodeNote,
    bool IsSettled) : IProcessState;

public sealed record RefundMilestonePayload(
    string CaptureReference,
    decimal CapturedAmount,
    string IsoCurrency);

[JsonSerializable(typeof(ContractSagaState))]
[JsonSerializable(typeof(RefundMilestonePayload))]
internal sealed partial class ContractSuiteJsonContext : JsonSerializerContext
{
}

public abstract class ProcessStoreContractSuiteBase
{
    static ProcessStoreContractSuiteBase()
    {
        CompensationStepJsonSerializer.RegisterSerializerOptions(ContractSuiteJsonContext.Default.Options);
    }

    protected abstract IProcessStore<ContractSagaState> CreateStore();

    [Fact]
    public async Task SaveAsync_ConcurrentInitialInsert16Threads_AllowsExactlyOneWinnerAnd15Conflicts()
    {
        var store = CreateStore();
        var id = ProcessId.NewId();
        var corr = CorrelationId.From($"corr-{id}");
        var now = new DateTimeOffset(2026, 12, 13, 2, 30, 0, TimeSpan.Zero);

        using var startGate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 16).Select(async workerIdx =>
        {
            await Task.Yield();
            startGate.Wait();
            var candidate = ProcessInstance<ContractSagaState>.Create(
                id: id,
                type: ProcessType.From("audit.contract"),
                version: ProcessVersion.Initial,
                correlationId: corr,
                initialState: new ContractSagaState($"ORD-{workerIdx}", 100m + workerIdx, "Café 🚀", false),
                now: now);

            return await store.SaveAsync(candidate);
        }).ToArray();

        startGate.Set();
        var outcomes = await Task.WhenAll(tasks);

        outcomes.Count(r => r == ProcessSaveResult.Success).Should().Be(1);
        outcomes.Count(r => r == ProcessSaveResult.ConcurrencyConflict).Should().Be(15);
    }

    [Fact]
    public async Task SaveAsync_NonExistentInstanceWithRevisionGreaterThanOne_ReturnsNotFoundUniformly()
    {
        var store = CreateStore();
        var now = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<ContractSagaState>.Create(
            id: ProcessId.NewId(),
            type: ProcessType.From("audit.contract"),
            version: ProcessVersion.Initial,
            correlationId: CorrelationId.From($"missing-{Guid.NewGuid():N}"),
            initialState: new ContractSagaState("ORD-404", 50m, "missing", false),
            now: now);

        var detachedRev2 = initial.Advance(
            initial.State with { IsSettled = true },
            ProcessStatus.Running,
            now.AddSeconds(1));

        var result = await store.SaveAsync(detachedRev2);
        result.Should().Be(ProcessSaveResult.NotFound);
    }

    [Fact]
    public async Task BeginConnectionScopeAsync_WhenParallelTasksInheritExecutionContext_DoesNotCorruptConnections()
    {
        var store = CreateStore();
        var baseTime = new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.FromHours(-4));

        await using var outerScope = await store.BeginConnectionScopeAsync();

        var parallelOps = Enumerable.Range(0, 8).Select(async i =>
        {
            var id = ProcessId.NewId();
            var instance = ProcessInstance<ContractSagaState>.Create(
                id: id,
                type: ProcessType.From("audit.parallel_scope"),
                version: ProcessVersion.Initial,
                correlationId: CorrelationId.From($"scope-{id}"),
                initialState: new ContractSagaState($"ORD-{i}", 10m * i, "parallel", false),
                now: baseTime);

            var save1 = await store.SaveAsync(instance);
            save1.Should().Be(ProcessSaveResult.Success);

            var loaded = await store.GetByIdAsync(id);
            loaded.Should().NotBeNull();
            loaded!.CreatedAt.ToUniversalTime().Should().BeCloseTo(
                baseTime.ToUniversalTime(),
                TimeSpan.FromMilliseconds(1));
        });

        await Task.WhenAll(parallelOps);
    }

    [Fact]
    public async Task SaveAndLoad_WithTypedRecordCompensationStepPayload_PreservesDataAndExtractsTypedRecordAcrossAllStores()
    {
        var store = CreateStore();
        var id = ProcessId.NewId();
        var now = new DateTimeOffset(2026, 12, 13, 4, 0, 0, TimeSpan.Zero);

        var created = ProcessInstance<ContractSagaState>.Create(
            id: id,
            type: ProcessType.From("audit.compensation_payload"),
            version: ProcessVersion.Initial,
            correlationId: CorrelationId.From($"comp-{id}"),
            initialState: new ContractSagaState("ORD-COMP", 499.95m, "UTF-8 ñáéíóú", false),
            now: now);

        (await store.SaveAsync(created)).Should().Be(ProcessSaveResult.Success);

        var step = CompensationStep.Create(
            "CapturePayment",
            new RefundMilestonePayload("CAP-998877", 499.95m, "USD"),
            now.AddSeconds(2));

        var advanced = created.Advance(
            created.State with { IsSettled = true },
            ProcessStatus.Running,
            now.AddSeconds(2),
            newCompensations: [step]);

        (await store.SaveAsync(advanced)).Should().Be(ProcessSaveResult.Success);

        var hydrated = await store.GetByIdAsync(id);
        hydrated.Should().NotBeNull();
        hydrated!.RecordedCompensations.Should().ContainSingle();
        hydrated.RecordedCompensations[0].StepName.Should().Be("CapturePayment");

        var extracted = hydrated.RecordedCompensations[0].ExtractPayload<RefundMilestonePayload>();
        extracted.CaptureReference.Should().Be("CAP-998877");
        extracted.CapturedAmount.Should().Be(499.95m);
        extracted.IsoCurrency.Should().Be("USD");
    }

    [Fact]
    public async Task SaveAsync_WhenCorrelationIdExceeds128CharsOnRelationalStores_FailsExplicitlyWithoutSilentPrefixCollision()
    {
        var store = CreateStore();
        if (store is InMemoryProcessStore<ContractSagaState>)
        {
            return;
        }

        var overlongCorrelation = CorrelationId.From(new string('C', 150));
        var instance = ProcessInstance<ContractSagaState>.Create(
            ProcessId.NewId(),
            ProcessType.From("audit.max_length"),
            ProcessVersion.Initial,
            overlongCorrelation,
            new ContractSagaState("ORD-LEN", 10m, "len", false),
            DateTimeOffset.UtcNow);

        Func<Task> act = async () => await store.SaveAsync(instance);
        await act.Should().ThrowAsync<ArgumentException>(
            "relational stores must reject >128-character correlation IDs rather than silently truncating ADO.NET parameters");
    }

    [Fact]
    public async Task Challenger_CrossProcessTypeSharedCorrelationId_DemonstratesFixtureGlobalUniqueIndexVsInMemoryAsymmetry()
    {
        var store = CreateStore();
        var sharedCorrelation = CorrelationId.From($"challenger-shared-{Guid.NewGuid():N}");
        var now = DateTimeOffset.UtcNow;

        var orderSaga = ProcessInstance<ContractSagaState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.saga"),
            ProcessVersion.Initial,
            sharedCorrelation,
            new ContractSagaState("ORD-CHAL-1", 100m, "init", false),
            now);

        var invoiceProcess = ProcessInstance<ContractSagaState>.Create(
            ProcessId.NewId(),
            ProcessType.From("invoice.process"),
            ProcessVersion.Initial,
            sharedCorrelation,
            new ContractSagaState("INV-CHAL-1", 100m, "init", false),
            now);

        (await store.SaveAsync(orderSaga)).Should().Be(ProcessSaveResult.Success);

        if (store is InMemoryProcessStore<ContractSagaState>)
        {
            // InMemoryProcessStore enforces uniqueness only on ProcessId, allowing cross-process correlation coexistence.
            (await store.SaveAsync(invoiceProcess)).Should().Be(ProcessSaveResult.Success);
            return;
        }

        // All 6 relational test fixtures define a global UNIQUE INDEX on (correlation_id):
        // - PostgreSQL & SQLite (ON CONFLICT (process_id) DO NOTHING) throw DbException on non-PK unique index collision.
        // - SQL Server (2601), MySQL (1062), MariaDB (1062), & Oracle (ORA-00001) map unique index collision to ConcurrencyConflict.
        try
        {
            var secondSave = await store.SaveAsync(invoiceProcess);
            secondSave.Should().Be(
                ProcessSaveResult.ConcurrencyConflict,
                "relational fixture tables with global UNIQUE INDEX(correlation_id) reject a second ProcessType sharing the same CorrelationId");
        }
        catch (System.Data.Common.DbException)
        {
            // Expected on PostgreSQL (23505) and SQLite (SQLITE_CONSTRAINT_UNIQUE) where ON CONFLICT targets only (process_id).
        }
    }
}

[Trait("Category", "Unit")]
public sealed class InMemoryProcessStoreContractTests : ProcessStoreContractSuiteBase
{
    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new InMemoryProcessStore<ContractSagaState>();
}

[Trait("Category", "Integration")]
public sealed class SqliteProcessStoreContractTests : ProcessStoreContractSuiteBase, IClassFixture<SqliteFixture>
{
    private readonly SqliteFixture _fixture;
    public SqliteProcessStoreContractTests(SqliteFixture fixture) => _fixture = fixture;

    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new SqliteProcessStore<ContractSagaState>(
            _fixture.ConnectionString,
            new SystemTextJsonProcessStateSerializer<ContractSagaState>(ContractSuiteJsonContext.Default.ContractSagaState));
}

[Trait("Category", "Integration")]
public sealed class PostgreSqlProcessStoreContractTests : ProcessStoreContractSuiteBase, IClassFixture<PostgreSqlFixture>
{
    private readonly PostgreSqlFixture _fixture;
    public PostgreSqlProcessStoreContractTests(PostgreSqlFixture fixture) => _fixture = fixture;

    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new PostgreSqlProcessStore<ContractSagaState>(
            _fixture.ConnectionString,
            new SystemTextJsonProcessStateSerializer<ContractSagaState>(ContractSuiteJsonContext.Default.ContractSagaState));
}

[Trait("Category", "Integration")]
public sealed class SqlServerProcessStoreContractTests : ProcessStoreContractSuiteBase, IClassFixture<MsSqlFixture>
{
    private readonly MsSqlFixture _fixture;
    public SqlServerProcessStoreContractTests(MsSqlFixture fixture) => _fixture = fixture;

    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new SqlServerProcessStore<ContractSagaState>(
            _fixture.ConnectionString,
            new SystemTextJsonProcessStateSerializer<ContractSagaState>(ContractSuiteJsonContext.Default.ContractSagaState));
}

[Trait("Category", "Integration")]
public sealed class MySqlProcessStoreContractTests : ProcessStoreContractSuiteBase, IClassFixture<MySqlFixture>
{
    private readonly MySqlFixture _fixture;
    public MySqlProcessStoreContractTests(MySqlFixture fixture) => _fixture = fixture;

    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new MySqlProcessStore<ContractSagaState>(
            _fixture.ConnectionString,
            new SystemTextJsonProcessStateSerializer<ContractSagaState>(ContractSuiteJsonContext.Default.ContractSagaState));
}

[Trait("Category", "Integration")]
public sealed class MariaDbProcessStoreContractTests : ProcessStoreContractSuiteBase, IClassFixture<MariaDbFixture>
{
    private readonly MariaDbFixture _fixture;
    public MariaDbProcessStoreContractTests(MariaDbFixture fixture) => _fixture = fixture;

    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new MariaDbProcessStore<ContractSagaState>(
            _fixture.ConnectionString,
            new SystemTextJsonProcessStateSerializer<ContractSagaState>(ContractSuiteJsonContext.Default.ContractSagaState));
}

[Trait("Category", "Integration")]
public sealed class OracleProcessStoreContractTests : ProcessStoreContractSuiteBase, IClassFixture<OracleFixture>
{
    private readonly OracleFixture _fixture;
    public OracleProcessStoreContractTests(OracleFixture fixture) => _fixture = fixture;

    protected override IProcessStore<ContractSagaState> CreateStore() =>
        new OracleProcessStore<ContractSagaState>(
            _fixture.ConnectionString,
            new SystemTextJsonProcessStateSerializer<ContractSagaState>(ContractSuiteJsonContext.Default.ContractSagaState));
}
