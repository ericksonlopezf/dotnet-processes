// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.Processes.Tests.Adversarial;

public sealed record ReproSagaState(string OrderId, int StepCount, bool IsCompensated = false) : IProcessState;
public sealed record ReproStartEvent(ProcessId Id, CorrelationId CorrelationId, string OrderId);
public sealed record StructuredRefundPayload(string CaptureReference, decimal Amount, string Currency);
public sealed record MigrationStateV1(string Code) : IProcessState;
public sealed record MigrationStateV2(string Code, int RevisionTag) : IProcessState;
public sealed record UnrelatedMigrationState(Guid SomethingElse) : IProcessState;

[JsonSerializable(typeof(ReproSagaState))]
[JsonSerializable(typeof(StructuredRefundPayload))]
internal sealed partial class ReproAuditJsonContext : JsonSerializerContext
{
}

public sealed class ForensicReproducerTests
{
    [Fact]
    public void REPRO_P0_CompositeCorrelationKey_DelimiterFramingCollision_ProducesDistinctKeysAndCorrelationIds()
    {
        var keyA = new CompositeCorrelationKey("tenant:a", "b");
        var keyB = new CompositeCorrelationKey("tenant", "a:b");

        keyA.Value.Should().NotBe(keyB.Value, "distinct multi-tenant tuples containing the separator must never collide");
        keyA.ToCorrelationId().Should().NotBe(keyB.ToCorrelationId(), "SHA-256 deterministic CorrelationId must prevent cross-tenant collision");
    }

    [Fact]
    public void REPRO_P1_StringIdentifiers_EqualityAndComparison_AreCultureInvariantAcrossTurkishAndGermanLocales()
    {
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            CorrelationId.From("ORDER-I").Equals(CorrelationId.From("order-i")).Should().BeFalse();
            CorrelationId.From("ß").CompareTo(CorrelationId.From("SS")).Should().NotBe(0);
            CausationId.From("ß").CompareTo(CausationId.From("SS")).Should().NotBe(0);
            MessageId.From("ß").CompareTo(MessageId.From("SS")).Should().NotBe(0);
            ProcessType.From("ß").CompareTo(ProcessType.From("SS")).Should().NotBe(0);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void REPRO_P1_Revision_And_ProcessVersion_Next_AtMaxValue_ThrowsOverflowException()
    {
        var maxRev = Revision.From(long.MaxValue);
        Action nextRev = () => _ = maxRev.Next();
        nextRev.Should().Throw<OverflowException>();

        var maxVer = ProcessVersion.From(int.MaxValue);
        Action nextVer = () => _ = maxVer.Next();
        nextVer.Should().Throw<OverflowException>();
    }

    [Fact]
    public void REPRO_P1_ProcessInstance_IsValidTransition_RejectsOutOfDomainValuesAndSelfInitialized()
    {
        ProcessInstance<ReproSagaState>.IsValidTransition(ProcessStatus.Initialized, (ProcessStatus)999).Should().BeFalse();
        ProcessInstance<ReproSagaState>.IsValidTransition(ProcessStatus.Running, (ProcessStatus)(-1)).Should().BeFalse();
        ProcessInstance<ReproSagaState>.IsValidTransition(ProcessStatus.Suspended, (ProcessStatus)42).Should().BeFalse();
        ProcessInstance<ReproSagaState>.IsValidTransition(ProcessStatus.Initialized, ProcessStatus.Initialized).Should().BeFalse();
    }

    [Fact]
    public void REPRO_P1_ProcessInstance_Advance_And_AdvanceCompensation_EnforceFsmAndS6CompensatedInvariant()
    {
        var now = DateTimeOffset.UtcNow;
        var created = ProcessInstance<ReproSagaState>.Create(
            ProcessId.NewId(),
            ProcessType.From("repro.fsm"),
            ProcessVersion.Initial,
            CorrelationId.NewId(),
            new ReproSagaState("ORD-1", 1),
            now);

        var withStep = created.Advance(
            created.State with { StepCount = 2 },
            ProcessStatus.Running,
            now.AddSeconds(1),
            newCompensations: [CompensationStep.Create("Step1", "payload-1", now.AddSeconds(1))]);

        // S6: Cannot mark Compensated while RecordedCompensations still has pending steps
        Action prematureCompensated = () => _ = withStep.Advance(
            withStep.State,
            ProcessStatus.Compensated,
            now.AddSeconds(2));
        prematureCompensated.Should().Throw<InvalidProcessTransitionException>();

        var compensating = withStep.Advance(withStep.State, ProcessStatus.Compensating, now.AddSeconds(2));

        // S5: AdvanceCompensation must reject transition from Compensating to Completed or Initialized
        Action illegalCompToCompleted = () => _ = compensating.AdvanceCompensation(
            compensating.State,
            ProcessStatus.Completed,
            now.AddSeconds(3));
        illegalCompToCompleted.Should().Throw<InvalidProcessTransitionException>();
    }

    [Fact]
    public async Task REPRO_P0_ProcessCoordinator_CompensateAsync_WithZeroSteps_WhenStoreReturnsPersistenceError_DoesNotReportSuccess()
    {
        var innerStore = new InMemoryProcessStore<ReproSagaState>();
        var id = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var runningNoSteps = ProcessInstance<ReproSagaState>.Create(
                id,
                ProcessType.From("repro.saga"),
                ProcessVersion.Initial,
                CorrelationId.NewId(),
                new ReproSagaState("ORD-0", 1),
                now)
            .Advance(new ReproSagaState("ORD-0", 2), ProcessStatus.Running, now.AddSeconds(1));

        (await innerStore.SaveAsync(ProcessInstance<ReproSagaState>.Create(
            id,
            ProcessType.From("repro.saga"),
            ProcessVersion.Initial,
            runningNoSteps.CorrelationId,
            new ReproSagaState("ORD-0", 1),
            now))).Should().Be(ProcessSaveResult.Success);
        (await innerStore.SaveAsync(runningNoSteps)).Should().Be(ProcessSaveResult.Success);

        var faultStore = new FaultInjectingProcessStore<ReproSagaState>(innerStore)
        {
            ForcedSaveResult = ProcessSaveResult.PersistenceError
        };
        var coordinator = new ProcessCoordinator<ReproSagaState>(faultStore);

        var result = await coordinator.CompensateAsync(id, new ReproSaga());

        result.SaveResult.Should().Be(ProcessSaveResult.PersistenceError);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task REPRO_P1_ProcessCoordinator_ExecuteAsync_WhenStoreReturnsPersistenceError_EmitsZeroPhantomEffects()
    {
        var innerStore = new InMemoryProcessStore<ReproSagaState>();
        var id = ProcessId.NewId();
        var corr = CorrelationId.NewId();
        var now = DateTimeOffset.UtcNow;

        var existing = ProcessInstance<ReproSagaState>.Create(
                id,
                ProcessType.From("repro.saga"),
                ProcessVersion.Initial,
                corr,
                new ReproSagaState("ORD-PHANTOM", 1),
                now)
            .Advance(new ReproSagaState("ORD-PHANTOM", 1), ProcessStatus.Running, now.AddSeconds(1));

        await innerStore.SaveAsync(ProcessInstance<ReproSagaState>.Create(
            id, ProcessType.From("repro.saga"), ProcessVersion.Initial, corr, new ReproSagaState("ORD-PHANTOM", 0), now));
        await innerStore.SaveAsync(existing);

        var faultStore = new FaultInjectingProcessStore<ReproSagaState>(innerStore)
        {
            ForcedSaveResult = ProcessSaveResult.PersistenceError
        };
        var coordinator = new ProcessCoordinator<ReproSagaState>(faultStore);

        var result = await coordinator.ResumeAsync(
            new ReproSaga(),
            new ReproCorrelation(),
            new ReproStartEvent(id, corr, "ORD-PHANTOM"));

        result.IsSuccess.Should().BeFalse();
        result.SaveResult.Should().Be(ProcessSaveResult.PersistenceError);
        result.Effects.Should().BeEmpty("unpersisted transitions must never expose phantom side-effects");
    }

    [Fact]
    public async Task REPRO_P1_ProcessCoordinator_HandleConcurrencyRetryAsync_HonorsFakeTimeProviderWithoutWallClockWait()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var faultStore = new FaultInjectingProcessStore<ReproSagaState>
        {
            ConcurrencyConflictsToSimulate = 1
        };

        // 1-hour virtual backoff: hangs if Task.Delay ignores _timeProvider!
        var coordinator = new ProcessCoordinator<ReproSagaState>(
            faultStore,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 2 },
            timeProvider: fakeTime,
            backoffStrategy: _ => TimeSpan.FromHours(1));

        var id = ProcessId.NewId();
        var corr = CorrelationId.NewId();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var execTask = coordinator.StartAsync(
            new ReproSaga(),
            new ReproCorrelation(),
            new ReproStartEvent(id, corr, "ORD-TIME"),
            e => new ReproSagaState(e.OrderId, 0),
            cts.Token).AsTask();

        // Yield briefly until the coordinator reaches the virtual delay, then advance virtual clock by 1 hour
        for (var i = 0; i < 20 && !execTask.IsCompleted; i++)
        {
            await Task.Delay(10);
            fakeTime.Advance(TimeSpan.FromHours(1));
        }

        var result = await execTask.WaitAsync(TimeSpan.FromSeconds(2));
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void REPRO_P2_ProcessCoordinator_CreateExponentialBackoffStrategy_IsContinuousAndRejectsNonPositiveDelay()
    {
        var at50 = ProcessCoordinator<ReproSagaState>.CreateExponentialBackoffStrategy(TimeSpan.FromMilliseconds(50))(1);
        at50.TotalMilliseconds.Should().BeGreaterThanOrEqualTo(100).And.BeLessThan(150);

        Action zeroDelay = () => _ = ProcessCoordinator<ReproSagaState>.CreateExponentialBackoffStrategy(TimeSpan.Zero);
        zeroDelay.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task REPRO_P1_ProcessCoordinator_CompensateAsync_FourArgOverload_HonorsExplicitRecordedStepsWhenInstanceListIsEmpty()
    {
        var store = new InMemoryProcessStore<ReproSagaState>();
        var id = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<ReproSagaState>.Create(
            id,
            ProcessType.From("repro.saga"),
            ProcessVersion.Initial,
            CorrelationId.NewId(),
            new ReproSagaState("ORD-4ARG", 1),
            now);
        await store.SaveAsync(initial);
        await store.SaveAsync(initial.Advance(initial.State, ProcessStatus.Compensating, now.AddSeconds(1)));

        var explicitSteps = new[]
        {
            CompensationStep.Create("ReserveStock", "stock-1", now),
            CompensationStep.Create("CaptureCard", "card-1", now.AddMilliseconds(10))
        };

        var saga = new ReproSaga();
        var coordinator = new ProcessCoordinator<ReproSagaState>(store);
        var result = await coordinator.CompensateAsync(id, explicitSteps, saga);

        result.IsSuccess.Should().BeTrue();
        result.Instance.Status.Should().Be(ProcessStatus.Compensated);
        saga.CompensatedStepNames.Should().Equal("CaptureCard", "ReserveStock");
    }

    [Fact]
    public async Task REPRO_P1_SagaCompensationEngine_WhenHandlerThrowsCompensationFailedException_MarksInstanceFailedInStore()
    {
        var store = new InMemoryProcessStore<ReproSagaState>();
        var id = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var initial = ProcessInstance<ReproSagaState>.Create(
            id,
            ProcessType.From("repro.throwing_comp"),
            ProcessVersion.Initial,
            CorrelationId.NewId(),
            new ReproSagaState("ORD-COMPEX", 1),
            now);
        await store.SaveAsync(initial);
        await store.SaveAsync(initial.Advance(
            initial.State,
            ProcessStatus.Running,
            now.AddSeconds(1),
            newCompensations: [CompensationStep.Create("StepBoom", "p1", now)]));

        var coordinator = new ProcessCoordinator<ReproSagaState>(store);
        var result = await coordinator.CompensateAsync(id, new ThrowingCompensationFailedSaga());

        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        result.Instance.RecordedCompensations.Should().ContainSingle();
        result.Instance.RecordedCompensations[0].HasFailed.Should().BeTrue();
    }

    [Fact]
    public async Task REPRO_P1_CompensationStepJsonSerializer_StructuredRecordPayload_RoundTripsThroughSqliteAndExtractsTypedRecord()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"repro_comp_{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={dbPath}";
            await using (var conn = new SqliteConnection(connStr))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE ProcessInstances (
                        ProcessId TEXT PRIMARY KEY NOT NULL,
                        ProcessType TEXT NOT NULL,
                        Version INTEGER NOT NULL,
                        Status INTEGER NOT NULL,
                        Revision INTEGER NOT NULL,
                        CorrelationId TEXT NOT NULL,
                        StatePayload TEXT NOT NULL,
                        RecordedCompensations TEXT NOT NULL DEFAULT '[]',
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL,
                        CompletedAt TEXT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var serializer = new SystemTextJsonProcessStateSerializer<ReproSagaState>(ReproAuditJsonContext.Default.ReproSagaState);
            var store = new SqliteProcessStore<ReproSagaState>(connStr, serializer);

            var id = ProcessId.NewId();
            var now = DateTimeOffset.UtcNow;
            var created = ProcessInstance<ReproSagaState>.Create(
                id,
                ProcessType.From("repro.typed_payload"),
                ProcessVersion.Initial,
                CorrelationId.NewId(),
                new ReproSagaState("ORD-SQL-TYPED", 1),
                now);
            (await store.SaveAsync(created)).Should().Be(ProcessSaveResult.Success);

            var typedPayload = new StructuredRefundPayload("CAP-777", 250.75m, "USD");
            var advanced = created.Advance(
                created.State with { StepCount = 2 },
                ProcessStatus.Running,
                now.AddSeconds(1),
                newCompensations: [CompensationStep.Create("RefundCard", typedPayload, now.AddSeconds(1))]);
            (await store.SaveAsync(advanced)).Should().Be(ProcessSaveResult.Success);

            var hydrated = await store.GetByIdAsync(id);
            hydrated.Should().NotBeNull();
            var extracted = hydrated!.RecordedCompensations[0].ExtractPayload<StructuredRefundPayload>();
            extracted.Should().Be(typedPayload);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task REPRO_P2_InMemoryProcessStore_DetachedRevisionGreaterThanOne_ReturnsNotFound_And_FaultStoreDelegatesConnectionScope()
    {
        var store = new InMemoryProcessStore<ReproSagaState>();
        var now = DateTimeOffset.UtcNow;
        var detachedRev2 = ProcessInstance<ReproSagaState>.Create(
                ProcessId.NewId(),
                ProcessType.From("repro.inmem"),
                ProcessVersion.Initial,
                CorrelationId.NewId(),
                new ReproSagaState("ORD-404", 1),
                now)
            .Advance(new ReproSagaState("ORD-404", 2), ProcessStatus.Running, now.AddSeconds(1));

        var saveResult = await store.SaveAsync(detachedRev2);
        saveResult.Should().Be(ProcessSaveResult.NotFound);

        var spyStore = new ScopeSpyProcessStore();
        var faultStore = new FaultInjectingProcessStore<ReproSagaState>(spyStore);
        IProcessStore<ReproSagaState> faultStoreAsInterface = faultStore;
        await using (await faultStoreAsInterface.BeginConnectionScopeAsync())
        {
        }

        spyStore.ScopeOpenedCount.Should().Be(1);
    }

    [Fact]
    public void REPRO_P2_ProcessStateMigrationPipelineBuilder_RejectsVersionRegressionAndMismatchedBuildType()
    {
        Action regression = () => ProcessStateMigrationPipeline
            .Create<MigrationStateV2>(ProcessVersion.From(2))
            .AddStep(ProcessVersion.From(1), s => new MigrationStateV1(s.Code));
        regression.Should().Throw<InvalidOperationException>();

        Action wrongInitialType = () => ProcessStateMigrationPipeline
            .Create<MigrationStateV1>(ProcessVersion.From(1))
            .AddStep(ProcessVersion.From(2), s => new MigrationStateV2(s.Code, 2))
            .Build<UnrelatedMigrationState>();
        wrongInitialType.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void REPRO_P1_ProcessDiagnostics_Version300_CompensationClassification_And_ComprehensiveSecretScrubbing()
    {
        ProcessDiagnostics.ActivitySource.Version.Should().Be("3.0.0");
        ProcessDiagnostics.Meter.Version.Should().Be("3.0.0");

        ProcessDiagnostics.ClassifyFailureReason("Compensation step 'Refund' encountered database timeout")
            .Should().Be(ProcessFailureCategory.CompensationFailure);

        var raw = """
            Conn: Password="MyQuoted;Secret!" SharedAccessKey=AzKey999== postgres://dbadmin:UriPass123!@pg.internal:5432/prod Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.secret {"password":"JsonPassword99!"}
            """;
        var scrubbed = ProcessDiagnostics.ScrubSensitiveData(raw);

        scrubbed.Should().NotContain("MyQuoted;Secret!");
        scrubbed.Should().NotContain("AzKey999==");
        scrubbed.Should().NotContain("UriPass123!");
        scrubbed.Should().NotContain("eyJhbGciOiJIUzI1NiJ9.secret");
        scrubbed.Should().NotContain("JsonPassword99!");
    }

    private sealed class ReproCorrelation : IProcessCorrelation<ReproStartEvent>
    {
        public ProcessId ExtractProcessId(ReproStartEvent message) => message.Id;
        public CorrelationId ExtractCorrelationId(ReproStartEvent message) => message.CorrelationId;
    }

    private sealed class ReproSaga :
        ISaga<ReproSagaState>,
        IProcessHandler<ReproSagaState, ReproStartEvent>,
        ICompensationHandler<ReproSagaState>
    {
        public List<string> CompensatedStepNames { get; } = [];
        public ProcessType Type => ProcessType.From("repro.saga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<ReproSagaState>> HandleAsync(
            ReproSagaState state,
            ReproStartEvent message,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<ReproSagaState>.Advance(
                state with { StepCount = state.StepCount + 1 },
                effects: [new ProcessEffect.Command(new ReproStartEvent(message.Id, message.CorrelationId, "CMD"), "ReproCommand")]));

        public ValueTask<ProcessTransitionResult<ReproSagaState>> CompensateAsync(
            ReproSagaState state,
            CompensationAction action,
            ProcessContext context)
        {
            CompensatedStepNames.Add(action.StepName);
            return ValueTask.FromResult(ProcessTransitionResult<ReproSagaState>.Compensated(
                state with { IsCompensated = true }));
        }
    }

    private sealed class ThrowingCompensationFailedSaga : ISaga<ReproSagaState>, ICompensationHandler<ReproSagaState>
    {
        public ProcessType Type => ProcessType.From("repro.throwing_comp");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<ReproSagaState>> CompensateAsync(
            ReproSagaState state,
            CompensationAction action,
            ProcessContext context) =>
            throw new CompensationFailedException(context.ProcessId, action.StepName, "Gateway refused refund");
    }

    private sealed class ScopeSpyProcessStore : IProcessStore<ReproSagaState>
    {
        private readonly InMemoryProcessStore<ReproSagaState> _inner = new();
        public int ScopeOpenedCount { get; private set; }

        public ValueTask<ProcessInstance<ReproSagaState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            _inner.GetByIdAsync(id, cancellationToken);

        public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<ReproSagaState> instance, CancellationToken cancellationToken = default) =>
            _inner.SaveAsync(instance, cancellationToken);

        public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            _inner.ExistsAsync(id, cancellationToken);

        public ValueTask<IAsyncDisposable?> BeginConnectionScopeAsync(CancellationToken cancellationToken = default)
        {
            ScopeOpenedCount++;
            return ValueTask.FromResult<IAsyncDisposable?>(DummyScope.Instance);
        }

        private sealed class DummyScope : IAsyncDisposable
        {
            public static readonly DummyScope Instance = new();
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
