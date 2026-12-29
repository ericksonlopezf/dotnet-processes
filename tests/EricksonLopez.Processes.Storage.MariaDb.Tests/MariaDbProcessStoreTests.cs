// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace EricksonLopez.Processes.Storage.MariaDb.Tests;

public sealed record SampleOrderState(string CustomerId, decimal TotalAmount, bool IsDelivered) : IProcessState;

public sealed record Address(string Street, string City, string Country);
public sealed record OrderItem(string Sku, int Quantity, decimal UnitPrice);

public sealed record ComplexOrderState(
    string CustomerId,
    Address BillingAddress,
    Address ShippingAddress,
    Dictionary<string, string> Metadata,
    List<OrderItem> Items
) : IProcessState;

[JsonSerializable(typeof(SampleOrderState))]
[JsonSerializable(typeof(Address))]
[JsonSerializable(typeof(OrderItem))]
[JsonSerializable(typeof(ComplexOrderState))]
[JsonSerializable(typeof(ProcessId))]
[JsonSerializable(typeof(CorrelationId))]
[JsonSerializable(typeof(ProcessVersion))]
[JsonSerializable(typeof(Revision))]
internal sealed partial class MariaDbTestJsonContext : JsonSerializerContext
{
}

[Trait("Category", "Integration")]
public sealed class MariaDbProcessStoreTests : IClassFixture<MariaDbFixture>
{
    private readonly MariaDbProcessStore<SampleOrderState> _store;
    private readonly SystemTextJsonProcessStateSerializer<SampleOrderState> _serializer;
    private readonly MariaDbFixture _fixture;

    public MariaDbProcessStoreTests(MariaDbFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        _fixture = fixture;
        _serializer = new SystemTextJsonProcessStateSerializer<SampleOrderState>(
            MariaDbTestJsonContext.Default.SampleOrderState);
        _store = new MariaDbProcessStore<SampleOrderState>(fixture.ConnectionString, _serializer);
    }

    [Fact]
    public async Task SaveAsync_InitialInsert_ShouldPersistInMariaDbAndReturnSuccess()
    {
        var id = ProcessId.NewId();
        var correlationId = CorrelationId.From("corr-mariadb-1");
        var state = new SampleOrderState("cust-mariadb-1", 149.99m, false);
        var now = DateTimeOffset.UtcNow;

        var instance = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb"),
            ProcessVersion.Initial,
            correlationId,
            state,
            now);

        var saveResult = await _store.SaveAsync(instance);

        saveResult.Should().Be(ProcessSaveResult.Success);

        var exists = await _store.ExistsAsync(id);
        exists.Should().BeTrue();

        var loaded = await _store.GetByIdAsync(id);
        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(id);
        loaded.Type.Value.Should().Be("order.mariadb");
        loaded.Version.Value.Should().Be(1);
        loaded.Status.Should().Be(ProcessStatus.Initialized);
        loaded.Revision.Should().Be(Revision.Initial);
        loaded.CorrelationId.Should().Be(correlationId);
        loaded.CreatedAt.ToUniversalTime().Should().BeCloseTo(now.ToUniversalTime(), TimeSpan.FromMilliseconds(10));
        loaded.UpdatedAt.ToUniversalTime().Should().BeCloseTo(now.ToUniversalTime(), TimeSpan.FromMilliseconds(10));
        loaded.State.CustomerId.Should().Be("cust-mariadb-1");
        loaded.State.TotalAmount.Should().Be(149.99m);
        loaded.State.IsDelivered.Should().BeFalse();
        loaded.CompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task GetByCorrelationIdAsync_ShouldRetrieveMatchingInstanceFromMariaDb()
    {
        var id = ProcessId.NewId();
        var correlationId = CorrelationId.From($"corr-mariadb-{Guid.NewGuid()}");
        var state = new SampleOrderState("cust-mariadb-lookup", 89.50m, false);
        var now = DateTimeOffset.UtcNow;

        var instance = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb.lookup"),
            ProcessVersion.Initial,
            correlationId,
            state,
            now);

        await _store.SaveAsync(instance);

        var loaded = await _store.GetByCorrelationIdAsync(correlationId);

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(id);
        loaded.CreatedAt.ToUniversalTime().Should().BeCloseTo(now.ToUniversalTime(), TimeSpan.FromMilliseconds(10));
        loaded.UpdatedAt.ToUniversalTime().Should().BeCloseTo(now.ToUniversalTime(), TimeSpan.FromMilliseconds(10));
        loaded.State.CustomerId.Should().Be("cust-mariadb-lookup");
    }

    [Fact]
    public async Task SaveAsync_SequentialAdvances_ShouldUpdateRevisionAndStateInMariaDb()
    {
        var id = ProcessId.NewId();
        var correlationId = CorrelationId.From("corr-mariadb-seq");
        var initialTime = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb"),
            ProcessVersion.Initial,
            correlationId,
            new SampleOrderState("cust-mariadb-2", 60m, false),
            initialTime);

        await _store.SaveAsync(initial);

        // Advance to Rev 2 (Running)
        var runningTime = initialTime.AddSeconds(5);
        var advanced1 = initial.Advance(
            new SampleOrderState("cust-mariadb-2", 60m, false),
            ProcessStatus.Running,
            runningTime);

        var result1 = await _store.SaveAsync(advanced1);
        result1.Should().Be(ProcessSaveResult.Success);

        // Advance to Rev 3 (Completed)
        var completedTime = initialTime.AddSeconds(10);
        var advanced2 = advanced1.Advance(
            new SampleOrderState("cust-mariadb-2", 60m, true),
            ProcessStatus.Completed,
            completedTime);

        var result2 = await _store.SaveAsync(advanced2);
        result2.Should().Be(ProcessSaveResult.Success);

        var finalLoaded = await _store.GetByIdAsync(id);
        finalLoaded.Should().NotBeNull();
        finalLoaded!.Revision.Value.Should().Be(3);
        finalLoaded.Status.Should().Be(ProcessStatus.Completed);
        finalLoaded.State.IsDelivered.Should().BeTrue();
        finalLoaded.CreatedAt.ToUniversalTime().Should().BeCloseTo(initialTime.ToUniversalTime(), TimeSpan.FromMilliseconds(10));
        finalLoaded.UpdatedAt.ToUniversalTime().Should().BeCloseTo(completedTime.ToUniversalTime(), TimeSpan.FromMilliseconds(10));
        finalLoaded.CompletedAt.Should().NotBeNull();
        finalLoaded.CompletedAt!.Value.ToUniversalTime().Should().BeCloseTo(completedTime.ToUniversalTime(), TimeSpan.FromMilliseconds(10));

        var loadedByCorr = await _store.GetByCorrelationIdAsync(correlationId);
        loadedByCorr.Should().NotBeNull();
        loadedByCorr!.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task SaveAsync_ConcurrentStaleRevision_ShouldReturnConcurrencyConflictInMariaDb()
    {
        var id = ProcessId.NewId();
        var initial = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb"),
            ProcessVersion.Initial,
            CorrelationId.From("corr-mariadb-conflict"),
            new SampleOrderState("cust-mariadb-3", 100m, false),
            DateTimeOffset.UtcNow);

        await _store.SaveAsync(initial);

        // Competitor 1 advances to Rev 2 and commits
        var advanced1 = initial.Advance(
            new SampleOrderState("cust-mariadb-3", 250m, false),
            ProcessStatus.Running,
            DateTimeOffset.UtcNow);
        var result1 = await _store.SaveAsync(advanced1);
        result1.Should().Be(ProcessSaveResult.Success);

        // Competitor 2 tries to advance from Rev 1 to Rev 2 (stale base revision)
        var staleAdvance = initial.Advance(
            new SampleOrderState("cust-mariadb-3", 300m, false),
            ProcessStatus.Running,
            DateTimeOffset.UtcNow);
        var conflictResult = await _store.SaveAsync(staleAdvance);

        conflictResult.Should().Be(ProcessSaveResult.ConcurrencyConflict);

        // Store state should retain competitor 1's commit (Amount == 250)
        var current = await _store.GetByIdAsync(id);
        current!.State.TotalAmount.Should().Be(250m);
        current.Revision.Value.Should().Be(2);
    }

    [Fact]
    public async Task SaveAsync_NonExistentUpdate_ShouldReturnNotFoundInMariaDb()
    {
        var id = ProcessId.NewId();
        var initial = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb"),
            ProcessVersion.Initial,
            CorrelationId.From("corr-mariadb-notfound"),
            new SampleOrderState("cust-mariadb-4", 100m, false),
            DateTimeOffset.UtcNow);

        // Advance to Rev 2 without having saved Rev 1
        var unseededAdvance = initial.Advance(
            new SampleOrderState("cust-mariadb-4", 100m, false),
            ProcessStatus.Running,
            DateTimeOffset.UtcNow);

        var result = await _store.SaveAsync(unseededAdvance);

        result.Should().Be(ProcessSaveResult.NotFound);
    }

    [Fact]
    public async Task SaveAsync_WithComplexNestedState_ShouldPersistAndRetrieveCorrectly()
    {
        var complexSerializer = new SystemTextJsonProcessStateSerializer<ComplexOrderState>(
            MariaDbTestJsonContext.Default.ComplexOrderState);
        var store = new MariaDbProcessStore<ComplexOrderState>(_fixture.ConnectionString, complexSerializer);

        var id = ProcessId.NewId();
        var correlationId = CorrelationId.From("corr-mariadb-complex");

        var state = new ComplexOrderState(
            "complex-cust-mariadb-1",
            new Address("123 Main St", "Metropolis", "USA"),
            new Address("456 Delivery Ave", "Gotham", "USA"),
            new Dictionary<string, string> { { "Priority", "High" }, { "Campaign", "SummerSale" } },
            new List<OrderItem>
            {
                new OrderItem("SKU-MARIADB-1", 2, 99.99m),
                new OrderItem("SKU-MARIADB-2", 1, 149.50m)
            });

        var instance = ProcessInstance<ComplexOrderState>.Create(
            id,
            ProcessType.From("order.mariadb.complex"),
            ProcessVersion.Initial,
            correlationId,
            state,
            DateTimeOffset.UtcNow);

        var saveResult = await store.SaveAsync(instance);
        saveResult.Should().Be(ProcessSaveResult.Success);

        var loaded = await store.GetByIdAsync(id);
        loaded.Should().NotBeNull();

        loaded!.State.CustomerId.Should().Be("complex-cust-mariadb-1");
        loaded.State.BillingAddress.City.Should().Be("Metropolis");
        loaded.State.ShippingAddress.City.Should().Be("Gotham");
        loaded.State.Metadata.Should().ContainKey("Priority").WhoseValue.Should().Be("High");
        loaded.State.Items.Should().HaveCount(2);
        loaded.State.Items[1].Sku.Should().Be("SKU-MARIADB-2");
    }

    [Fact]
    public void Constructor_InvalidArguments_ShouldThrowExpectedExceptions()
    {
        var actNullConn = () => new MariaDbProcessStore<SampleOrderState>(null!, _serializer);
        actNullConn.Should().ThrowExactly<ArgumentNullException>().WithParameterName("connectionString");

        var actEmptyConn = () => new MariaDbProcessStore<SampleOrderState>("   ", _serializer);
        actEmptyConn.Should().ThrowExactly<ArgumentException>().WithParameterName("connectionString");

        var actNullTable = () => new MariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, tableName: null!);
        actNullTable.Should().ThrowExactly<ArgumentNullException>().WithParameterName("tableName");

        var actEmptyTable = () => new MariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, tableName: "  ");
        actEmptyTable.Should().ThrowExactly<ArgumentException>().WithParameterName("tableName");

        var actInvalidTable = () => new MariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, tableName: "123_invalid!");
        actInvalidTable.Should().ThrowExactly<ArgumentException>()
            .WithParameterName("tableName")
            .WithMessage("Invalid table name '123_invalid!'. Table names must match ^[a-zA-Z_][a-zA-Z0-9_]*$*");

        var actNullSerializer = () => new MariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, null!);
        actNullSerializer.Should().ThrowExactly<ArgumentNullException>().WithParameterName("serializer");

        var customLogger = NullLogger<MariaDbProcessStore<SampleOrderState>>.Instance;
        var storeWithLogger = new MariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "process_instances", customLogger);
        storeWithLogger.Should().NotBeNull();
    }

    [Fact]
    public async Task SaveAsync_NullInstance_ShouldThrowArgumentNullException()
    {
        var act = async () => await _store.SaveAsync(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task SaveAsync_DuplicateInitialInsert_ShouldReturnConcurrencyConflict()
    {
        var id = ProcessId.NewId();
        var correlationId = CorrelationId.From("corr-mariadb-dup-initial");
        var instance = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb.dup"),
            ProcessVersion.Initial,
            correlationId,
            new SampleOrderState("cust-mariadb-dup", 50m, false),
            DateTimeOffset.UtcNow);

        var firstResult = await _store.SaveAsync(instance);
        firstResult.Should().Be(ProcessSaveResult.Success);

        var duplicateResult = await _store.SaveAsync(instance);
        duplicateResult.Should().Be(ProcessSaveResult.ConcurrencyConflict);
    }

    [Fact]
    public async Task GetByIdAsync_WhenNonExistent_ShouldReturnNull()
    {
        var nonExistentId = ProcessId.NewId();
        var result = await _store.GetByIdAsync(nonExistentId);
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByCorrelationIdAsync_WhenNonExistent_ShouldReturnNull()
    {
        var nonExistentCorr = CorrelationId.From($"corr-mariadb-none-{Guid.NewGuid():N}");
        var result = await _store.GetByCorrelationIdAsync(nonExistentCorr);
        result.Should().BeNull();
    }

    [Fact]
    public async Task ExistsAsync_WhenNonExistent_ShouldReturnFalse()
    {
        var nonExistentId = ProcessId.NewId();
        var exists = await _store.ExistsAsync(nonExistentId);
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task SaveAsync_WithCustomTableName_ShouldPersistAndQueryCorrectly()
    {
        const string customTable = "custom_mariadb_process_instances";
        await using (var conn = new MySqlConnection(_fixture.ConnectionString))
        {
            await conn.OpenAsync();
            var ddl = $"""
                CREATE TABLE IF NOT EXISTS {customTable} (
                    process_id VARCHAR(36) PRIMARY KEY,
                    process_type VARCHAR(128) NOT NULL,
                    version INT NOT NULL,
                    status INT NOT NULL,
                    revision BIGINT NOT NULL,
                    correlation_id VARCHAR(128) NOT NULL,
                    state_payload LONGTEXT NOT NULL,
                    recorded_compensations LONGTEXT NOT NULL,
                    created_at VARCHAR(35) NOT NULL,
                    updated_at VARCHAR(35) NOT NULL,
                    completed_at VARCHAR(35) NULL,
                    UNIQUE INDEX idx_{customTable}_correlation_id (correlation_id)
                );
                """;
            await using var cmd = new MySqlCommand(ddl, conn);
            await cmd.ExecuteNonQueryAsync();
        }

        var customStore = new MariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, tableName: customTable);
        var id = ProcessId.NewId();
        var corr = CorrelationId.From("corr-mariadb-custom-table");
        var instance = ProcessInstance<SampleOrderState>.Create(
            id,
            ProcessType.From("order.mariadb.custom"),
            ProcessVersion.Initial,
            corr,
            new SampleOrderState("cust-mariadb-custom", 99m, false),
            DateTimeOffset.UtcNow);

        var saveResult = await customStore.SaveAsync(instance);
        saveResult.Should().Be(ProcessSaveResult.Success);

        var loaded = await customStore.GetByIdAsync(id);
        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(id);

        var loadedCorr = await customStore.GetByCorrelationIdAsync(corr);
        loadedCorr.Should().NotBeNull();
        loadedCorr!.Id.Should().Be(id);

        var exists = await customStore.ExistsAsync(id);
        exists.Should().BeTrue();
    }

    [Fact]
    public void AddMariaDbProcessStore_DI_Registration_ShouldResolveStoreSuccessfully()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProcessStateSerializer<SampleOrderState>>(_serializer);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        services.AddMariaDbProcessStore<SampleOrderState>(_fixture.ConnectionString, "process_instances");

        var provider = services.BuildServiceProvider();
        var resolvedStore = provider.GetService<IProcessStore<SampleOrderState>>();

        resolvedStore.Should().NotBeNull();
        resolvedStore.Should().BeOfType<MariaDbProcessStore<SampleOrderState>>();
    }

    [Fact]
    public void AddMariaDbProcessStore_InvalidArguments_ShouldThrowExpectedExceptions()
    {
        var services = new ServiceCollection();

        var actNullServices = () => ProcessMariaDbServiceCollectionExtensions.AddMariaDbProcessStore<SampleOrderState>(null!, _fixture.ConnectionString);
        actNullServices.Should().Throw<ArgumentNullException>().WithParameterName("services");

        var actNullConn = () => services.AddMariaDbProcessStore<SampleOrderState>(null!);
        actNullConn.Should().Throw<ArgumentException>().WithParameterName("connectionString");

        var actEmptyConn = () => services.AddMariaDbProcessStore<SampleOrderState>("   ");
        actEmptyConn.Should().Throw<ArgumentException>().WithParameterName("connectionString");
    }

    [Fact]
    public async Task BeginTransactionScope_ConnectionScope_ActiveTracing_AndLengthGuards_AreVerified()
    {
        _store.QuotedTableName.Should().Be("`process_instances`");

        var recordedSpans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "EricksonLopez.Processes",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => recordedSpans.Add(a)
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        await using var closedConn = new MySqlConnection(_fixture.ConnectionString);
        await using var openConn = new MySqlConnection(_fixture.ConnectionString);
        await openConn.OpenAsync();
        await using var txRollback = await openConn.BeginTransactionAsync();

        Action closedAct = () => _store.BeginTransactionScope(closedConn, txRollback);
        closedAct.Should().Throw<ArgumentException>();

        var rbId = ProcessId.NewId();
        var rbInstance = ProcessInstance<SampleOrderState>.Create(
            rbId,
            ProcessType.From("order.mariadb.tx"),
            ProcessVersion.Initial,
            CorrelationId.From($"corr-rb-{rbId.Value:N}"),
            new SampleOrderState("cust-rb", 10m, false),
            DateTimeOffset.UtcNow);

        using (_store.BeginTransactionScope(openConn, txRollback))
        {
            (await _store.SaveAsync(rbInstance)).Should().Be(ProcessSaveResult.Success);
            (await _store.GetByIdAsync(rbId)).Should().NotBeNull();
        }
        await txRollback.RollbackAsync();
        (await _store.GetByIdAsync(rbId)).Should().BeNull();

        await using var txCommit = await openConn.BeginTransactionAsync();
        var cmId = ProcessId.NewId();
        var cmCorr = CorrelationId.From($"corr-cm-{cmId.Value:N}");
        var cmInstance = ProcessInstance<SampleOrderState>.Create(
            cmId,
            ProcessType.From("order.mariadb.tx"),
            ProcessVersion.Initial,
            cmCorr,
            new SampleOrderState("cust-cm", 20m, true),
            DateTimeOffset.UtcNow);

        using (_store.BeginTransactionScope(openConn, txCommit))
        {
            (await _store.SaveAsync(cmInstance)).Should().Be(ProcessSaveResult.Success);
        }
        await txCommit.CommitAsync();
        (await _store.GetByCorrelationIdAsync(cmCorr)).Should().NotBeNull();

        var beforeOpens = _store.ConnectionOpenCount;
        await using (var outerScope = await _store.BeginConnectionScopeAsync())
        {
            outerScope.Should().NotBeNull();
            await using var innerScope = await _store.BeginConnectionScopeAsync();
            innerScope.Should().NotBeNull();

            var parallelReads = await Task.WhenAll(
                _store.GetByIdAsync(cmId).AsTask(),
                _store.GetByIdAsync(cmId).AsTask(),
                _store.GetByCorrelationIdAsync(cmCorr).AsTask());
            parallelReads[0].Should().NotBeNull();
        }
        _store.ConnectionOpenCount.Should().BeGreaterThan(beforeOpens);

        var overlongCorr = CorrelationId.From(new string('c', 129));
        var overlongInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.mariadb"),
            ProcessVersion.Initial,
            overlongCorr,
            new SampleOrderState("cust", 1m, false),
            DateTimeOffset.UtcNow);
        Func<Task> actLongSave = async () => await _store.SaveAsync(overlongInst);
        await actLongSave.Should().ThrowAsync<ArgumentException>();
        Func<Task> actLongLookup = async () => await _store.GetByCorrelationIdAsync(overlongCorr);
        await actLongLookup.Should().ThrowAsync<ArgumentException>();

        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.save" &&
            Equals(a.GetTagItem("db.system"), "mariadb") &&
            Equals(a.GetTagItem("db.collection.name"), "process_instances") &&
            Equals(a.GetTagItem("process.id"), cmId.Value.ToString()) &&
            Equals(a.GetTagItem("process.revision"), 1L));
        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.get_by_id" &&
            Equals(a.GetTagItem("db.system"), "mariadb") &&
            Equals(a.GetTagItem("db.collection.name"), "process_instances") &&
            Equals(a.GetTagItem("process.id"), cmId.Value.ToString()));
    }
}
