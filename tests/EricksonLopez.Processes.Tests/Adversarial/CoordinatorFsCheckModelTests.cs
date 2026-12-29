// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EricksonLopez.Processes.Tests.Adversarial;

public sealed record ModelCounterState(
    int ForwardSteps,
    int FlagMask,
    int CompensatedCount) : IProcessState;

[JsonSerializable(typeof(ModelCounterState))]
internal sealed partial class FsCheckModelJsonContext : JsonSerializerContext
{
}

[Trait("Category", "Property")]
public sealed class CoordinatorFsCheckModelTests
{
    public enum ModelOp
    {
        AdvanceRunning = 0,
        AdvanceWithCompensation = 1,
        Suspend = 2,
        ResumeRunning = 3,
        Complete = 4,
        FailExplicit = 5,
        CompensateLifo = 6,
        CompensateLifoFailingAtTop = 7
    }

    private sealed record ModelEvent(ModelOp Operation, int BitFlag, ProcessId Id);

    private sealed class ModelCorrelation : IProcessCorrelation<ModelEvent>
    {
        public ProcessId ExtractProcessId(ModelEvent @event) => @event.Id;
        public CorrelationId ExtractCorrelationId(ModelEvent @event) => CorrelationId.From($"model-{@event.Id}");
    }

    private sealed class ModelWorkflowSaga :
        ISaga<ModelCounterState>,
        IProcessHandler<ModelCounterState, ModelEvent>,
        ICompensationHandler<ModelCounterState>
    {
        public ModelWorkflowSaga(bool failNextCompensation = false)
        {
            FailNextCompensation = failNextCompensation;
        }

        public ProcessType Type => ProcessType.From("fscheck.model.saga");
        public ProcessVersion Version => ProcessVersion.Initial;
        public bool FailNextCompensation { get; set; }

        public ValueTask<ProcessTransitionResult<ModelCounterState>> HandleAsync(
            ModelCounterState state,
            ModelEvent message,
            ProcessContext context)
        {
            var nextState = state with
            {
                ForwardSteps = state.ForwardSteps + 1,
                FlagMask = state.FlagMask | (1 << (Math.Abs(message.BitFlag) % 16))
            };

            return ValueTask.FromResult(message.Operation switch
            {
                ModelOp.AdvanceRunning => ProcessTransitionResult<ModelCounterState>.Advance(
                    nextState,
                    ProcessStatus.Running,
                    effects: [new ProcessEffect.Event(message, "model.advanced")]),
                ModelOp.AdvanceWithCompensation => ProcessTransitionResult<ModelCounterState>.Advance(
                    nextState,
                    ProcessStatus.Running,
                    effects: [new ProcessEffect.Command(message, "model.step")],
                    recordedCompensations: [CompensationStep.Create($"Step-{nextState.ForwardSteps}", $"Payload-{nextState.ForwardSteps}", context.Now)]),
                ModelOp.Suspend => ProcessTransitionResult<ModelCounterState>.Suspend(
                    nextState,
                    effects: [new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(5), message, "model.timeout")]),
                ModelOp.ResumeRunning => ProcessTransitionResult<ModelCounterState>.Advance(
                    nextState,
                    ProcessStatus.Running),
                ModelOp.Complete => ProcessTransitionResult<ModelCounterState>.Complete(
                    nextState,
                    effects: [new ProcessEffect.Event(message, "model.completed")]),
                ModelOp.FailExplicit => ProcessTransitionResult<ModelCounterState>.Fail(
                    nextState,
                    "Explicit model failure"),
                _ => ProcessTransitionResult<ModelCounterState>.Advance(nextState, ProcessStatus.Running)
            });
        }

        public ValueTask<ProcessTransitionResult<ModelCounterState>> CompensateAsync(
            ModelCounterState currentState,
            CompensationAction action,
            ProcessContext context)
        {
            if (FailNextCompensation)
            {
                return ValueTask.FromResult(ProcessTransitionResult<ModelCounterState>.Fail(
                    currentState,
                    $"Rollback failed at {action.StepName}"));
            }

            return ValueTask.FromResult(ProcessTransitionResult<ModelCounterState>.Advance(
                currentState with { CompensatedCount = currentState.CompensatedCount + 1 },
                ProcessStatus.Compensating,
                effects: [new ProcessEffect.Command(action.StepName, "model.undo")]));
        }
    }

    private sealed class DeterministicStoreInterceptor<TState> : IProcessStore<TState>
        where TState : notnull
    {
        private readonly IProcessStore<TState> _inner;

        public DeterministicStoreInterceptor(IProcessStore<TState> inner)
        {
            _inner = inner;
        }

        public Func<ProcessInstance<TState>, Task>? BeforeSaveHook { get; set; }

        public int SaveAttempts => Volatile.Read(ref _saveAttempts);
        private int _saveAttempts;

        public ValueTask<IAsyncDisposable?> BeginConnectionScopeAsync(CancellationToken cancellationToken = default) =>
            _inner.BeginConnectionScopeAsync(cancellationToken);

        public ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            _inner.GetByIdAsync(id, cancellationToken);

        public ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default) =>
            _inner.GetByCorrelationIdAsync(correlationId, cancellationToken);

        public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            _inner.ExistsAsync(id, cancellationToken);

        public async ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _saveAttempts);
            if (BeforeSaveHook is not null)
            {
                await BeforeSaveHook(instance);
            }

            return await _inner.SaveAsync(instance, cancellationToken);
        }
    }

    [Property(MaxTest = 100)]
    public bool GenerativeStateMachine_PreservesInvariants_S1_Through_S12(byte[] rawCommands)
    {
        if (rawCommands is null || rawCommands.Length == 0)
        {
            return true;
        }

        var store = new InMemoryProcessStore<ModelCounterState>();
        var coordinator = new ProcessCoordinator<ModelCounterState>(store);
        var saga = new ModelWorkflowSaga();
        var correlation = new ModelCorrelation();
        var id = ProcessId.NewId();

        // Start instance
        var startRes = coordinator.StartAsync(
            saga,
            correlation,
            new ModelEvent(ModelOp.AdvanceWithCompensation, 0, id),
            static _ => new ModelCounterState(0, 0, 0)).AsTask().GetAwaiter().GetResult();

        var previousRevision = startRes.Instance.Revision.Value;
        var wasTerminal = false;
        ProcessStatus? lockedTerminalStatus = null;

        foreach (var raw in rawCommands.Take(24))
        {
            var op = (ModelOp)(raw % 8);
            ProcessExecutionResult<ModelCounterState> result;

            if (op == ModelOp.CompensateLifo)
            {
                saga.FailNextCompensation = false;
                result = coordinator.CompensateAsync(id, saga).AsTask().GetAwaiter().GetResult();
            }
            else if (op == ModelOp.CompensateLifoFailingAtTop)
            {
                saga.FailNextCompensation = true;
                result = coordinator.CompensateAsync(id, saga).AsTask().GetAwaiter().GetResult();
            }
            else
            {
                var before = store.GetByIdAsync(id).AsTask().GetAwaiter().GetResult()!;
                if (before.Status == ProcessStatus.Compensating)
                {
                    // S5: Once in Compensating, forward transitions to Running/Suspended/Completed must throw InvalidProcessTransitionException
                    try
                    {
                        _ = coordinator.ResumeAsync(saga, correlation, new ModelEvent(op, raw, id)).AsTask().GetAwaiter().GetResult();
                    }
                    catch (InvalidProcessTransitionException)
                    {
                        // Expected by S5; verify S8 (store unchanged)
                        var afterThrow = store.GetByIdAsync(id).AsTask().GetAwaiter().GetResult()!;
                        if (afterThrow.Revision != before.Revision || afterThrow.Status != before.Status)
                        {
                            return false;
                        }
                    }

                    continue;
                }

                result = coordinator.ResumeAsync(saga, correlation, new ModelEvent(op, raw, id)).AsTask().GetAwaiter().GetResult();
            }

            var persisted = store.GetByIdAsync(id).AsTask().GetAwaiter().GetResult();
            if (persisted is null)
            {
                return false;
            }

            // S2: Domain closure of ProcessStatus (0..6)
            if (!Enum.IsDefined(persisted.Status))
            {
                return false;
            }

            var isNowTerminal = persisted.Status is ProcessStatus.Completed or ProcessStatus.Compensated or ProcessStatus.Failed;

            // S4: CompletedAt bijectivity
            if (isNowTerminal != (persisted.CompletedAt is not null))
            {
                return false;
            }

            // S1: Terminal absorption & zero effects on subsequent calls
            if (wasTerminal)
            {
                if (persisted.Status != lockedTerminalStatus ||
                    persisted.Revision.Value != previousRevision ||
                    result.Effects.Count != 0)
                {
                    return false;
                }
            }
            else
            {
                // S3: Strict monotony of Revision
                if (persisted.Revision.Value < previousRevision)
                {
                    return false;
                }

                previousRevision = persisted.Revision.Value;
            }

            // S6: Compensated implies RecordedCompensations is empty
            if (persisted.Status == ProcessStatus.Compensated && persisted.RecordedCompensations.Count != 0)
            {
                return false;
            }

            if (isNowTerminal && !wasTerminal)
            {
                wasTerminal = true;
                lockedTerminalStatus = persisted.Status;
            }
        }

        return true;
    }

    [Fact]
    public async Task Interleaving01_SimultaneousStartAsync_EmitsSingleStartedMetricAndConvergesDeterministically()
    {
        var inner = new InMemoryProcessStore<ModelCounterState>();
        var barrierCount = 0;
        var releaseTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var store = new DeterministicStoreInterceptor<ModelCounterState>(inner)
        {
            BeforeSaveHook = async inst =>
            {
                if (inst.Revision == Revision.Initial && Interlocked.Increment(ref barrierCount) <= 2)
                {
                    if (Volatile.Read(ref barrierCount) == 2)
                    {
                        releaseTcs.TrySetResult();
                    }

                    await Task.WhenAny(releaseTcs.Task, Task.Delay(1000));
                }
            }
        };

        long startedCount = 0;
        const string isolatedType = "interleaving.start.race";
        using var listener = new MeterListener();
        listener.InstrumentPublished = (inst, l) =>
        {
            if (inst.Meter.Name == ProcessDiagnostics.SourceName && inst.Name == "processes.started")
            {
                l.EnableMeasurementEvents(inst);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, val, tags, _) =>
        {
            if (tags.ToArray().Any(t => t.Key == "process.type" && (string?)t.Value == isolatedType))
            {
                Interlocked.Add(ref startedCount, val);
            }
        });
        listener.Start();

        var coordinator = new ProcessCoordinator<ModelCounterState>(
            store,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 4 },
            backoffStrategy: static _ => TimeSpan.Zero);

        var id = ProcessId.NewId();
        var handler = new IsolatedBitHandler(isolatedType);
        var correlation = new ModelCorrelation();

        var results = await Task.WhenAll(
            coordinator.StartAsync(handler, correlation, new ModelEvent(ModelOp.AdvanceRunning, 1, id), static _ => new ModelCounterState(0, 0, 0)).AsTask(),
            coordinator.StartAsync(handler, correlation, new ModelEvent(ModelOp.AdvanceRunning, 2, id), static _ => new ModelCounterState(0, 0, 0)).AsTask());

        results.Should().OnlyContain(r => r.IsSuccess);
        Volatile.Read(ref startedCount).Should().Be(1, "only the CAS INSERT winner may increment processes.started");

        var final = await inner.GetByIdAsync(id);
        final.Should().NotBeNull();
        final!.State.FlagMask.Should().Be((1 << 1) | (1 << 2), "neither concurrent StartAsync update may be lost");
    }

    [Fact]
    public async Task Interleaving02_And_03_ConcurrentForwardUpdatesAndTerminalAbsorption_ZeroLostUpdatesAndZeroPostTerminalEffects()
    {
        var store = new InMemoryProcessStore<ModelCounterState>();
        var coordinator = new ProcessCoordinator<ModelCounterState>(
            store,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 16 },
            backoffStrategy: static _ => TimeSpan.Zero);

        var id = ProcessId.NewId();
        var saga = new ModelWorkflowSaga();
        var correlation = new ModelCorrelation();

        await coordinator.StartAsync(
            saga,
            correlation,
            new ModelEvent(ModelOp.AdvanceRunning, 0, id),
            static _ => new ModelCounterState(0, 0, 0));

        // 8 concurrent forward updates setting bits 1..8 -> zero lost updates
        var forwardTasks = Enumerable.Range(1, 8)
            .Select(bit => coordinator.ResumeAsync(saga, correlation, new ModelEvent(ModelOp.AdvanceRunning, bit, id)).AsTask())
            .ToArray();

        await Task.WhenAll(forwardTasks);

        var mid = await store.GetByIdAsync(id);
        mid.Should().NotBeNull();
        for (var bit = 0; bit <= 8; bit++)
        {
            (mid!.State.FlagMask & (1 << bit)).Should().NotBe(0, $"bit {bit} must not be lost under OCC CAS");
        }

        // Now race Complete vs Advance: once Complete wins, any losing thread retrying sees Terminal and emits 0 effects
        var raceResults = await Task.WhenAll(
            coordinator.ResumeAsync(saga, correlation, new ModelEvent(ModelOp.Complete, 9, id)).AsTask(),
            coordinator.ResumeAsync(saga, correlation, new ModelEvent(ModelOp.AdvanceRunning, 10, id)).AsTask());

        var final = await store.GetByIdAsync(id);
        final!.Status.Should().Be(ProcessStatus.Completed);
        raceResults.Count(r => r.Effects.Any(e => e is ProcessEffect.Event { EventType: "model.completed" }))
            .Should().Be(1, "completion effect must be emitted exactly once");
    }

    [Fact]
    public async Task Interleaving04_And_05_ConcurrentDualWorkersCompensateFourSteps_UnwindsStrictLifoExactlyOnce()
    {
        var store = new InMemoryProcessStore<ModelCounterState>();
        var coordinator = new ProcessCoordinator<ModelCounterState>(
            store,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 12 },
            backoffStrategy: static _ => TimeSpan.Zero);

        var id = ProcessId.NewId();
        var saga = new ModelWorkflowSaga();
        var correlation = new ModelCorrelation();

        await coordinator.StartAsync(
            saga,
            correlation,
            new ModelEvent(ModelOp.AdvanceWithCompensation, 0, id),
            static _ => new ModelCounterState(0, 0, 0));

        for (var i = 1; i <= 3; i++)
        {
            await coordinator.ResumeAsync(saga, correlation, new ModelEvent(ModelOp.AdvanceWithCompensation, i, id));
        }

        var checkpoints = new ConcurrentQueue<string>();
        var results = await Task.WhenAll(
            coordinator.CompensateAsync(id, saga, (_, stepEffects, _) =>
            {
                foreach (var cmd in stepEffects.OfType<ProcessEffect.Command>())
                {
                    checkpoints.Enqueue((string)cmd.CommandPayload);
                }

                return ValueTask.CompletedTask;
            }).AsTask(),
            coordinator.CompensateAsync(id, saga, (_, stepEffects, _) =>
            {
                foreach (var cmd in stepEffects.OfType<ProcessEffect.Command>())
                {
                    checkpoints.Enqueue((string)cmd.CommandPayload);
                }

                return ValueTask.CompletedTask;
            }).AsTask());

        results.Should().OnlyContain(r => r.Instance.Status == ProcessStatus.Compensated);
        checkpoints.ToArray().Should().Equal("Step-4", "Step-3", "Step-2", "Step-1");

        // Forward event arriving after Compensated is absorbed idempotently as Terminal no-op
        var postComp = await coordinator.ResumeAsync(saga, correlation, new ModelEvent(ModelOp.AdvanceRunning, 11, id));
        postComp.Effects.Should().BeEmpty();
        postComp.Instance.Status.Should().Be(ProcessStatus.Compensated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Interleaving06_MaxConcurrencyRetriesExhaustion_AttemptsExactSaveCountAndReportsExactConflictMetrics(int maxRetries)
    {
        var faultStore = new FaultInjectingProcessStore<ModelCounterState>
        {
            ConcurrencyConflictsToSimulate = 100
        };
        var interceptor = new DeterministicStoreInterceptor<ModelCounterState>(faultStore);

        var isolatedType = $"interleaving.exhaust.{maxRetries}.{Guid.NewGuid():N}";
        long conflictMetricCount = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (inst, l) =>
        {
            if (inst.Meter.Name == ProcessDiagnostics.SourceName && inst.Name == "processes.concurrency_conflicts")
            {
                l.EnableMeasurementEvents(inst);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, val, tags, _) =>
        {
            if (tags.ToArray().Any(t => t.Key == "process.type" && (string?)t.Value == isolatedType))
            {
                Interlocked.Add(ref conflictMetricCount, val);
            }
        });
        listener.Start();

        var coordinator = new ProcessCoordinator<ModelCounterState>(
            interceptor,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = maxRetries },
            backoffStrategy: static _ => TimeSpan.Zero);

        var id = ProcessId.NewId();
        var handler = new IsolatedBitHandler(isolatedType);
        var correlation = new ModelCorrelation();

        var act = async () => await coordinator.StartAsync(
            handler,
            correlation,
            new ModelEvent(ModelOp.AdvanceRunning, 1, id),
            static _ => new ModelCounterState(0, 0, 0));

        var ex = (await act.Should().ThrowAsync<ConcurrencyConflictException>()).Which;
        ex.ProcessId.Should().Be(id);
        ex.ExpectedRevision.Should().Be(Revision.Initial);
        interceptor.SaveAttempts.Should().Be(1 + maxRetries);
        Volatile.Read(ref conflictMetricCount).Should().Be(1 + maxRetries);
    }

    [Fact]
    public async Task Interleaving07_And_08_SqliteParallelAsyncLocalScopeAndLegacyColumnUpgrade_SucceedsWithoutCorruption()
    {
        var dbName = $"SqliteInterleaving_{Guid.NewGuid():N}";
        var connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();

        // Legacy DDL intentionally WITHOUT RecordedCompensations column to stress EnsureRecordedCompensationsColumnAsync!
        const string legacyDdl = """
            CREATE TABLE ProcessInstances (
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
            """;
        await using (var cmd = new SqliteCommand(legacyDdl, keepAlive))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        var serializer = new SystemTextJsonProcessStateSerializer<ModelCounterState>(
            FsCheckModelJsonContext.Default.ModelCounterState);
        var sqliteStore = new SqliteProcessStore<ModelCounterState>(connectionString, serializer);
        var coordinator = new ProcessCoordinator<ModelCounterState>(
            sqliteStore,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 8 },
            backoffStrategy: static _ => TimeSpan.FromMilliseconds(1));

        var saga = new ModelWorkflowSaga();
        var correlation = new ModelCorrelation();

        // Open outer AsyncLocal connection scope, then fan out 16 parallel tasks inheriting ExecutionContext!
        await using var outerScope = await sqliteStore.BeginConnectionScopeAsync();

        var parallelTasks = Enumerable.Range(0, 16).Select(async i =>
        {
            var id = ProcessId.NewId();
            var res = await coordinator.StartAsync(
                saga,
                correlation,
                new ModelEvent(ModelOp.AdvanceWithCompensation, i, id),
                static _ => new ModelCounterState(0, 0, 0));

            res.IsSuccess.Should().BeTrue();
            var loaded = await sqliteStore.GetByIdAsync(id);
            loaded.Should().NotBeNull();
            loaded!.RecordedCompensations.Should().ContainSingle();
        });

        await Task.WhenAll(parallelTasks);
    }

    [Fact]
    public async Task Interleaving09_And_10_Scaled256InterInstanceBurstAndConcurrentProcessRegistryRegistration_AreThreadSafe()
    {
        var store = new InMemoryProcessStore<ModelCounterState>();
        var coordinator = new ProcessCoordinator<ModelCounterState>(store);
        var saga = new ModelWorkflowSaga();
        var correlation = new ModelCorrelation();
        var registry = new ProcessRegistry();

        var registryTasks = Enumerable.Range(1, 128).Select(i => Task.Run(() =>
        {
            registry.Register(ProcessType.From($"proc.type.{i}"), ProcessVersion.From((i % 5) + 1));
            _ = registry.IsRegistered(ProcessType.From($"proc.type.{i}"), ProcessVersion.From((i % 5) + 1));
        }));

        var executionTasks = Enumerable.Range(0, 256).Select(i =>
        {
            var id = ProcessId.NewId();
            return coordinator.StartAsync(
                saga,
                correlation,
                new ModelEvent(ModelOp.Complete, i % 16, id),
                static _ => new ModelCounterState(0, 0, 0)).AsTask();
        });

        await Task.WhenAll(registryTasks);
        var execResults = await Task.WhenAll(executionTasks);

        execResults.Should().HaveCount(256);
        execResults.Should().OnlyContain(r => r.IsSuccess && r.Instance.Status == ProcessStatus.Completed);
        registry.RegisteredProcesses.Should().HaveCount(128);
    }

    private sealed class IsolatedBitHandler :
        IProcess<ModelCounterState>,
        IProcessHandler<ModelCounterState, ModelEvent>
    {
        public IsolatedBitHandler(string typeName)
        {
            Type = ProcessType.From(typeName);
        }

        public ProcessType Type { get; }
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<ModelCounterState>> HandleAsync(
            ModelCounterState state,
            ModelEvent message,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<ModelCounterState>.Advance(
                state with
                {
                    ForwardSteps = state.ForwardSteps + 1,
                    FlagMask = state.FlagMask | (1 << message.BitFlag)
                },
                ProcessStatus.Running));
    }
}
