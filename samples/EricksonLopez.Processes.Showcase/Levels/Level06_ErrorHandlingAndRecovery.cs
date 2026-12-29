// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level06_ErrorHandlingAndRecovery : ILevel
{
    public int LevelNumber => 6;
    public string Title => "Fault Models, Error Handling & Recovery";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 06: FAULT MODELS, ERROR HANDLING & RECOVERY ===");

        // 1. Compensation failure & ProcessExecutionResult properties
        var riskyStore = new InMemoryProcessStore<RiskySagaState>();
        var riskyCoordinator = new ProcessCoordinator<RiskySagaState>(riskyStore);
        var riskySaga = new RiskySaga();
        var sagaId = ProcessId.NewId();

        var initialInstance = ProcessInstance<RiskySagaState>.Create(
            sagaId,
            riskySaga.Type,
            riskySaga.Version,
            CorrelationId.From(sagaId.Value),
            new RiskySagaState(sagaId.Value.ToString(), false),
            DateTimeOffset.UtcNow);
        await riskyStore.SaveAsync(initialInstance);

        var step = CompensationStep.Create("ExternalBankingRefund", new RefundPayload(500.00m), DateTimeOffset.UtcNow);
        var compResult = await riskyCoordinator.CompensateAsync(sagaId, [step], riskySaga);
        Console.WriteLine($"  Compensation Failure -> IsPersisted={compResult.IsPersisted}, IsBusinessFailure={compResult.IsBusinessFailure}, IsSuccess={compResult.IsSuccess}, Reason='{compResult.FailureReason}'");

        var annotatedStep = step.WithFailure("Bank API unavailable", DateTimeOffset.UtcNow);
        Console.WriteLine($"  CompensationStep.HasFailed={annotatedStep.HasFailed}");

        _ = ProcessTransitionResult<RiskySagaState>.Compensated(compResult.Instance.State);
        _ = ProcessTransitionResult<RiskySagaState>.Unchanged(initialInstance.State, ProcessStatus.Running);
        _ = initialInstance.AdvanceCompensation(compResult.Instance.State, ProcessStatus.Compensated, DateTimeOffset.UtcNow);

        // 2. Exception Taxonomy
        var strictStore = new InMemoryProcessStore<StrictState>();
        var strictCoordinator = new ProcessCoordinator<StrictState>(strictStore);
        var strictProcess = new StrictProcess();
        var strictCorrelation = new StrictCorrelation();

        try
        {
            await strictCoordinator.ExecuteAsync(strictProcess, strictCorrelation, new NonInitiatingEvent(Guid.NewGuid()), canInitiate: false);
        }
        catch (ProcessNotFoundException ex)
        {
            Console.WriteLine($"  [Expected] ProcessNotFoundException: {ex.ProcessId}");
        }

        var faultStore = new FaultInjectingProcessStore<StrictState> { ConcurrencyConflictsToSimulate = 10 };
        var retryCoordinator = new ProcessCoordinator<StrictState>(
            faultStore,
            new ProcessCoordinatorOptions { MaxConcurrencyRetries = 2, InitialBackoffDelay = TimeSpan.FromMilliseconds(5) });
        var conflictId = Guid.NewGuid();
        await faultStore.InnerStore.SaveAsync(ProcessInstance<StrictState>.Create(
            ProcessId.From(conflictId),
            strictProcess.Type,
            strictProcess.Version,
            CorrelationId.From(conflictId),
            new StrictState("Initialized"),
            DateTimeOffset.UtcNow));

        try
        {
            await retryCoordinator.ExecuteAsync(strictProcess, strictCorrelation, new NonInitiatingEvent(conflictId), canInitiate: false);
        }
        catch (ConcurrencyConflictException ex)
        {
            Console.WriteLine($"  [Expected] ConcurrencyConflictException: ExpectedRevision={ex.ExpectedRevision.Value}");
        }

        // 3. ProcessDefinitionBuilder & FSM Transition Guard
        var definitionBuilder = new ProcessDefinitionBuilder<StrictState>(strictProcess.Type, strictProcess.Version)
            .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "StartStrict")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "CompleteStrict");
        definitionBuilder.ValidateGraph();
        var definition = definitionBuilder.Build();
        definition.ValidateGraph();

        var validEdge = ProcessInstance<StrictState>.IsValidTransition(ProcessStatus.Running, ProcessStatus.Completed);
        var invalidEdge = ProcessInstance<StrictState>.IsValidTransition(ProcessStatus.Completed, ProcessStatus.Running);
        _ = new InvalidProcessTransitionException(ProcessId.From(conflictId), ProcessStatus.Completed, ProcessStatus.Running, "Terminal immutability");
        _ = new CompensationFailedException(sagaId, "ExternalBankingRefund", "Gateway timeout");
        _ = new ProcessException("Generic process error", sagaId);
        Console.WriteLine($"  FSM Guard -> Valid(Running->Completed)={validEdge}, Invalid(Completed->Running)={invalidEdge}, Edges={definition.Transitions.Count}");

        // 4. All ProcessSaveResult outcomes
        var strictInstance = ProcessInstance<StrictState>.Create(
            ProcessId.NewId(),
            strictProcess.Type,
            strictProcess.Version,
            CorrelationId.From(Guid.NewGuid()),
            new StrictState("Initialized"),
            DateTimeOffset.UtcNow);
        faultStore.ConcurrencyConflictsToSimulate = 0;
        faultStore.ForcedSaveResult = ProcessSaveResult.NotFound;
        var notFoundSave = await faultStore.SaveAsync(strictInstance.Advance(strictInstance.State, ProcessStatus.Running, DateTimeOffset.UtcNow));
        faultStore.ForcedSaveResult = ProcessSaveResult.PersistenceError;
        var persistErrSave = await faultStore.SaveAsync(strictInstance.Advance(strictInstance.State, ProcessStatus.Running, DateTimeOffset.UtcNow));
        faultStore.ForcedSaveResult = null;
        Console.WriteLine($"  SaveResults -> {notFoundSave}, {persistErrSave}");
    }

    public sealed record RiskySagaState(string SagaId, bool CompensationAttempted) : IProcessState;
    public sealed record RefundPayload(decimal Amount);
    public sealed record StrictState(string Status) : IProcessState;
    public sealed record NonInitiatingEvent(Guid ProcessId);

    public sealed class RiskySaga : ISaga<RiskySagaState>, ICompensationHandler<RiskySagaState>
    {
        public ProcessType Type => ProcessType.From("risky.saga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<RiskySagaState>> CompensateAsync(
            RiskySagaState state,
            CompensationAction action,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<RiskySagaState>.Fail(
                state with { CompensationAttempted = true },
                "Third-party bank API unavailable for refund compensation"));
    }

    public sealed class StrictProcess : IProcess<StrictState>, IProcessHandler<StrictState, NonInitiatingEvent>
    {
        public ProcessType Type => ProcessType.From("strict.process");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<StrictState>> HandleAsync(
            StrictState state,
            NonInitiatingEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<StrictState>.Advance(state));
    }

    public sealed class StrictCorrelation : IProcessCorrelation<NonInitiatingEvent>
    {
        public ProcessId ExtractProcessId(NonInitiatingEvent @event) => ProcessId.From(@event.ProcessId);
        public CorrelationId ExtractCorrelationId(NonInitiatingEvent @event) => CorrelationId.From(@event.ProcessId.ToString());
    }
}
