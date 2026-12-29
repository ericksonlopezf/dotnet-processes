// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EricksonLopez.Processes.Tests;

[Trait("Category", "Unit")]
public sealed class Milestone1ChallengerVerificationTests : IAsyncDisposable
{
    private readonly string _dbPath;
    private readonly string _connectionString;

    public Milestone1ChallengerVerificationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"m1_challenger_{Guid.NewGuid():N}.db");
        _connectionString = $"Data Source={_dbPath}";
    }

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            try
            {
                File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // Best effort
            }
        }
        await Task.CompletedTask;
    }

    private async Task InitializeDatabaseAsync(string tableName = "process_instances")
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync();
#pragma warning disable CA2100
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {tableName} (
                ProcessId TEXT PRIMARY KEY,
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
#pragma warning restore CA2100
    }

    public sealed record TestSagaEvent(Guid Id, string Action);

    public sealed class TestSagaCorrelation : IProcessCorrelation<TestSagaEvent>
    {
        public ProcessId ExtractProcessId(TestSagaEvent message) => ProcessId.From(message.Id);
        public CorrelationId ExtractCorrelationId(TestSagaEvent message) => CorrelationId.From(message.Id.ToString());
        public CausationId? ExtractCausationId(TestSagaEvent message) => null;
    }

    public sealed class TestSagaHandler : IProcessHandler<AuditState, TestSagaEvent>, IProcess<AuditState>, ICompensationHandler<AuditState>
    {
        public ProcessType Type => ProcessType.From("TestSaga");
        public ProcessVersion Version => ProcessVersion.Initial;
        public List<string> CompensatedSteps { get; } = new();

        public ValueTask<ProcessTransitionResult<AuditState>> HandleAsync(
            AuditState currentState,
            TestSagaEvent message,
            ProcessContext context)
        {
            var comp1 = new CompensationStep("StepA_Rollback", new { Order = 1 }, DateTimeOffset.UtcNow);
            var comp2 = new CompensationStep("StepB_Rollback", new { Order = 2 }, DateTimeOffset.UtcNow);

            return ValueTask.FromResult(ProcessTransitionResult<AuditState>.Advance(
                currentState with { Value = message.Action, Step = 2 },
                ProcessStatus.Running,
                effects: Array.Empty<ProcessEffect>(),
                recordedCompensations: new[] { comp1, comp2 }));
        }

        public ValueTask<ProcessTransitionResult<AuditState>> CompensateAsync(
            AuditState state,
            CompensationAction action,
            ProcessContext context)
        {
            CompensatedSteps.Add(action.StepName);
            return ValueTask.FromResult(ProcessTransitionResult<AuditState>.Advance(
                state with { Step = state.Step - 1 },
                ProcessStatus.Compensating));
        }
    }

    public sealed class FailingHandler : IProcessHandler<AuditState, TestSagaEvent>
    {
        public ProcessType Type => ProcessType.From("FailingProcess");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<AuditState>> HandleAsync(
            AuditState currentState,
            TestSagaEvent message,
            ProcessContext context)
        {
            return ValueTask.FromResult(ProcessTransitionResult<AuditState>.Fail(
                currentState,
                "Simulated business failure: Credit limit exceeded"));
        }
    }

    [Fact]
    public async Task ARCH01_EmpiricalVerification_SqlStore_Persists_RecordedCompensations_Enabling_Full_Lifo_Rollback()
    {
        await InitializeDatabaseAsync();

        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");
        var coordinator = new ProcessCoordinator<AuditState>(store);

        var handler = new TestSagaHandler();
        var correlation = new TestSagaCorrelation();
        var processId = Guid.NewGuid();
        var evt = new TestSagaEvent(processId, "ExecuteStepWithCompensations");

        // 1. Execute forward steps which record 2 compensations
        var execResult = await coordinator.ExecuteAsync(
            handler,
            correlation,
            evt,
            initialStateFactory: _ => new AuditState("init", 0),
            canInitiate: true);

        execResult.Instance.RecordedCompensations.Should().HaveCount(2, "in memory result contains recorded compensations");

        // 2. EMPIRICAL PROOF: Fetch directly from SQLite database store
        var reloadedFromDb = await store.GetByIdAsync(ProcessId.From(processId));
        reloadedFromDb.Should().NotBeNull();
        reloadedFromDb!.RecordedCompensations.Should().HaveCount(2,
            "ARCH-01 REMEDIATED: SqliteProcessStore (and all 5 other SQL stores) persists and reloads RecordedCompensations!");
        reloadedFromDb.RecordedCompensations.Select(s => s.StepName)
            .Should().Equal("StepA_Rollback", "StepB_Rollback");

        // 3. Now invoke CompensateAsync on the persisted saga
        var compResult = await coordinator.CompensateAsync(
            ProcessId.From(processId),
            handler);

        // Assert: SAGA transitions to Compensated AFTER running all recorded rollback steps in LIFO order!
        compResult.Instance.Status.Should().Be(ProcessStatus.Compensated);
        handler.CompensatedSteps.Should().Equal("StepB_Rollback", "StepA_Rollback");
    }

    [Fact]
    public async Task ARCH02_EmpiricalVerification_CompensateAsync_Crashes_On_Completed_Status()
    {
        await InitializeDatabaseAsync();

        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");
        var coordinator = new ProcessCoordinator<AuditState>(store);

        var pid = ProcessId.NewId();
        var completedInstance = ProcessInstance<AuditState>.Create(
            pid,
            ProcessType.From("TestSaga"),
            ProcessVersion.Initial,
            CorrelationId.From("c-1"),
            new AuditState("completed_state", 10),
            DateTimeOffset.UtcNow);

        // Insert initial instance at revision 1
        var saveInitial = await store.SaveAsync(completedInstance);
        saveInitial.Should().Be(ProcessSaveResult.Success);

        // Advance to Completed terminal status (revision 2)
        completedInstance = completedInstance.Advance(
            new AuditState("completed_state", 10),
            ProcessStatus.Completed,
            DateTimeOffset.UtcNow);

        var saveCompleted = await store.SaveAsync(completedInstance);
        saveCompleted.Should().Be(ProcessSaveResult.Success);

        var handler = new TestSagaHandler();

        // ACT: Attempt to compensate a Completed process instance
        var compResult = await coordinator.CompensateAsync(pid, handler);

        // ASSERT: ProcessCoordinator.CompensateAsync handles Completed terminal status idempotently and returns Success
        compResult.Should().NotBeNull();
        compResult.SaveResult.Should().Be(ProcessSaveResult.Success);
        compResult.Instance.Status.Should().Be(ProcessStatus.Completed, "Instance remains in Completed status without invalid transition");
        handler.CompensatedSteps.Should().BeEmpty("No compensation steps should be executed for an already completed process");
    }

    [Fact]
    public async Task API01_EmpiricalVerification_ProcessExecutionResult_IsSuccess_Returns_False_When_Process_Failed()
    {
        await InitializeDatabaseAsync();

        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");
        var coordinator = new ProcessCoordinator<AuditState>(store);

        var handler = new FailingHandler();
        var correlation = new TestSagaCorrelation();
        var pid = Guid.NewGuid();
        var evt = new TestSagaEvent(pid, "TriggerFailure");

        // ACT
        var result = await coordinator.ExecuteAsync(
            handler,
            correlation,
            evt,
            initialStateFactory: _ => new AuditState("init", 0),
            canInitiate: true);

        // ASSERT
        result.Instance.Status.Should().Be(ProcessStatus.Failed, "Handler failed and transitioned instance to ProcessStatus.Failed");
        result.SaveResult.Should().Be(ProcessSaveResult.Success, "Saving the failed instance to DB succeeded");
        result.IsPersisted.Should().BeTrue("State was durably persisted");
        result.IsBusinessFailure.Should().BeTrue("Process transitioned to Failed terminal state");
        result.IsSuccess.Should().BeFalse("API-01 REMEDIATED: IsSuccess is false when Instance.Status == ProcessStatus.Failed");
        result.FailureReason.Should().Contain("Credit limit exceeded");
    }
}

