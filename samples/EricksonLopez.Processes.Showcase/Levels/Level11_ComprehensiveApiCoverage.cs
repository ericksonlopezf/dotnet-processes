// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Mediator;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Events;
using EricksonLopez.Processes.Mediator;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.Storage.MySql;
using EricksonLopez.Processes.Storage.Oracle;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.Storage.SqlServer;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using EricksonLopez.Processes.Testing.Doubles;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed partial class Level11_ComprehensiveApiCoverage : ILevel
{
    public int LevelNumber => 11;
    public string Title => "Comprehensive Public API Coverage Gate";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 11: COMPREHENSIVE PUBLIC API COVERAGE GATE ===");

        // 1. CompensationStepJsonSerializer AOT registration, resolution, conversion & round-trip
        CompensationStepJsonSerializer.RegisterPayloadTypeInfo(Level11JsonContext.Default.StructuredCompensationPayload);
        CompensationStepJsonSerializer.RegisterSerializerOptions(Level11JsonContext.Default.Options);
        var resolved = CompensationStepJsonSerializer.TryResolveTypeInfo(typeof(StructuredCompensationPayload), out _);

        var structuredPayload = new StructuredCompensationPayload("TX-100", 250.00m);
        var typedStep = CompensationStep.Create(
            "RefundInvoice",
            structuredPayload,
            Level11JsonContext.Default.StructuredCompensationPayload,
            DateTimeOffset.UtcNow);
        var jsonSteps = CompensationStepJsonSerializer.Serialize([typedStep]);
        var hydratedSteps = CompensationStepJsonSerializer.Deserialize(jsonSteps);
        var convertedOk = CompensationStepJsonSerializer.TryConvertPayload(
            hydratedSteps[0].Payload,
            out StructuredCompensationPayload? hydratedPayload,
            Level11JsonContext.Default.StructuredCompensationPayload);
        _ = typedStep.ExtractPayload(Level11JsonContext.Default.StructuredCompensationPayload);
        _ = new CompensationAction("RefundInvoice", structuredPayload)
            .ExtractPayload(Level11JsonContext.Default.StructuredCompensationPayload);
        Console.WriteLine($"  CompensationStepJsonSerializer -> TypeInfoResolved={resolved}, PayloadConverted={convertedOk}, Ref='{hydratedPayload?.Reference}'");

        // 2. ProcessCoordinator.CompensateAsync with onStepCompensated checkpoint callback
        var checkpointStore = new InMemoryProcessStore<CheckpointSagaState>();
        var checkpointCoordinator = new ProcessCoordinator<CheckpointSagaState>(checkpointStore);
        var checkpointSaga = new CheckpointSaga();
        var sagaId = Guid.NewGuid();
        await checkpointCoordinator.StartAsync(
            checkpointSaga,
            new CheckpointCorrelation(),
            new CheckpointStartEvent(sagaId),
            e => new CheckpointSagaState(e.Id.ToString(), 1));

        var checkpointsObserved = 0;
        var compCheckResult = await checkpointCoordinator.CompensateAsync(
            ProcessId.From(sagaId),
            checkpointSaga,
            (instance, effects, _) =>
            {
                checkpointsObserved++;
                return ValueTask.CompletedTask;
            });
        Console.WriteLine($"  CompensateAsync(onStepCompensated) -> Status={compCheckResult.Instance.Status}, Checkpoints={checkpointsObserved}");

        // 3. MediatorProcessDispatcherOptions.MapCommand<TCommand, TResponse> & CommandWrapper + EventProcessDispatcher callback
        var mediator = new Level04_AdvancedIntegration.InMemoryMediator();
        var medOptions = new MediatorProcessDispatcherOptions
        {
            CommandWrapper = payload => payload
        };
        medOptions.MapCommand<CustomNumericCommand, int>(c => new WrappedIntCommand(c.Value));
        var medDispatcher = new MediatorProcessDispatcher(mediator, options: medOptions)
        {
            CommandWrapper = payload => payload,
            OnBackgroundDispatchError = (_, _, _) => { }
        };
        await medDispatcher.DispatchEffectAsync(ProcessEffect.CreateCommand(new CustomNumericCommand(7)), ProcessId.NewId());

        var evtDispatcher = new EventProcessDispatcher(new Level04_AdvancedIntegration.InMemoryEventPublisher())
        {
            OnBackgroundDispatchError = (_, _, _) => { }
        };
        _ = evtDispatcher;

        // 4. FaultInjectingProcessStore remaining diagnostic fault properties
        var faultStore = new FaultInjectingProcessStore<TestCounterState>();
        faultStore.ForcedGetByCorrelationIdResult = ProcessInstance<TestCounterState>.Create(
            ProcessId.NewId(),
            ProcessType.From("test.counter"),
            ProcessVersion.Initial,
            CorrelationId.From("FORCED-CORR"),
            new TestCounterState(99),
            DateTimeOffset.UtcNow);
        var forcedCorr = await faultStore.GetByCorrelationIdAsync(CorrelationId.From("ANY"));
        faultStore.ForcedGetByCorrelationIdResult = null;
        faultStore.ExceptionToThrowOnGet = null;
        faultStore.ExceptionToThrowOnExists = null;
        faultStore.ExceptionToThrowOnGetByCorrelationId = null;
        Console.WriteLine($"  FaultInjectingStore ForcedCorrelation Count={forcedCorr?.State.Count}");

        // 5. Testing.Doubles models & SharedStorageTestJsonContext
        var sampleOrder = new SampleOrderState("CUST-1", 100m, false);
        var complexOrder = new ComplexOrderState(
            "CUST-1",
            new Address("123 Main", "Austin", "US"),
            new Address("456 Oak", "Austin", "US"),
            new Dictionary<string, string> { ["tier"] = "gold" },
            [new OrderItem("SKU-01", 2, 50m)]);
        var testOrder = new TestOrderState("ORD-1", 100m, true, true);
        var incCorr = new TestIncrementCorrelation();
        var incEvt = new TestIncrementEvent(ProcessId.NewId(), 2);
        _ = incCorr.ExtractProcessId(incEvt);
        _ = incCorr.ExtractCorrelationId(incEvt);
        var ordCorr = new TestOrderCreatedCorrelation();
        var ordEvt = new TestOrderCreatedEvent(Guid.NewGuid(), 100m);
        _ = ordCorr.ExtractProcessId(ordEvt);
        _ = ordCorr.ExtractCorrelationId(ordEvt);
        _ = new TestOrderPaidEvent(ordEvt.OrderId);
        var storageSerializer = new SystemTextJsonProcessStateSerializer<SampleOrderState>(SharedStorageTestJsonContext.Default.SampleOrderState);
        _ = storageSerializer.Deserialize(storageSerializer.Serialize(sampleOrder));
        _ = (complexOrder, testOrder);

        // 6. All 6 relational store metadata properties & pre-canceled PostgreSql EnsureSchemaAsync / Sweeper APIs
        var stateSerializer = new SystemTextJsonProcessStateSerializer<CheckpointSagaState>(Level11JsonContext.Default.CheckpointSagaState);
        var pgStore = new PostgreSqlProcessStore<CheckpointSagaState>("Host=localhost;Database=processes_pg", stateSerializer);
        var sqlServerStore = new SqlServerProcessStore<CheckpointSagaState>("Server=localhost,1433;Database=processes_sql;TrustServerCertificate=True", stateSerializer);
        var sqliteStore = new SqliteProcessStore<CheckpointSagaState>("Data Source=:memory:", stateSerializer);
        var mySqlStore = new MySqlProcessStore<CheckpointSagaState>("Server=localhost;Database=processes_mysql", stateSerializer);
        var mariaStore = new MariaDbProcessStore<CheckpointSagaState>("Server=localhost;Database=processes_mariadb", stateSerializer);
        var oracleStore = new OracleProcessStore<CheckpointSagaState>("Data Source=localhost:1521/XEPDB1;User Id=app;", stateSerializer);
        Console.WriteLine($"  Stores QuotedTables -> PG={pgStore.QuotedTableName}, MSSQL={sqlServerStore.QuotedTableName}, SQLite={sqliteStore.QuotedTableName}, MySQL={mySqlStore.QuotedTableName}, MariaDB={mariaStore.QuotedTableName}, Oracle={oracleStore.QuotedTableName}");

        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();

        try
        {
            await PostgreSqlProcessSchema.EnsureSchemaAsync("Host=localhost;Database=processes_pg", cancellationToken: canceledCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected fast-cancel without network socket wait
        }

        try
        {
            await pgStore.EnsureSchemaAsync(useJsonbPathOps: true, cancellationToken: canceledCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected fast-cancel without network socket wait
        }

        var sweeper = new PostgreSqlProcessSweeper<CheckpointSagaState>("Host=localhost;Database=processes_pg", stateSerializer);
        try
        {
            _ = await sweeper.SweepOnceAsync((_, _) => ValueTask.CompletedTask, canceledCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected fast-cancel without network socket wait
        }

        var sweepResult = new PostgreSqlProcessSweepResult(LockAcquired: true, InspectedCount: 0, RecoveredCount: 0, SweptAt: DateTimeOffset.UtcNow);
        Console.WriteLine($"  Sweeper LockKey={sweeper.AdvisoryLockKey}, SampleSweepResult.LockAcquired={sweepResult.LockAcquired}");
    }

    public sealed record StructuredCompensationPayload(string Reference, decimal Amount);
    public sealed record CheckpointSagaState(string Id, int StepCount) : IProcessState;
    public sealed record CheckpointStartEvent(Guid Id);
    public sealed record CustomNumericCommand(int Value);
    public sealed record WrappedIntCommand(int Value) : ICommand<int>;

    [JsonSerializable(typeof(StructuredCompensationPayload))]
    [JsonSerializable(typeof(CheckpointSagaState))]
    internal sealed partial class Level11JsonContext : JsonSerializerContext
    {
    }

    [SagaDefinition("showcase.checkpoint", 1)]
    public sealed class CheckpointSaga :
        ISaga<CheckpointSagaState>,
        IProcessHandler<CheckpointSagaState, CheckpointStartEvent>,
        ICompensationHandler<CheckpointSagaState>
    {
        public ProcessType Type => ProcessType.From("showcase.checkpoint");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<CheckpointSagaState>> HandleAsync(
            CheckpointSagaState state,
            CheckpointStartEvent eventMessage,
            ProcessContext context)
        {
            var step = CompensationStep.Create("Step1", new StructuredCompensationPayload("STEP-1", 10m), context.Now);
            return ValueTask.FromResult(ProcessTransitionResult<CheckpointSagaState>.Advance(
                state with { StepCount = 2 },
                ProcessStatus.Running,
                recordedCompensations: [step]));
        }

        public ValueTask<ProcessTransitionResult<CheckpointSagaState>> CompensateAsync(
            CheckpointSagaState state,
            CompensationAction action,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<CheckpointSagaState>.Compensated(state with { StepCount = 0 }));
    }

    public sealed class CheckpointCorrelation : IProcessCorrelation<CheckpointStartEvent>
    {
        public ProcessId ExtractProcessId(CheckpointStartEvent @event) => ProcessId.From(@event.Id);
        public CorrelationId ExtractCorrelationId(CheckpointStartEvent @event) => CorrelationId.From(@event.Id.ToString());
    }
}
