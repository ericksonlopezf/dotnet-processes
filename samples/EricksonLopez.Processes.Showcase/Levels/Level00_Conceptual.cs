// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level00_Conceptual : ILevel
{
    public int LevelNumber => 0;
    public string Title => "Conceptual & Invariant Foundation";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 00: CONCEPTUAL & INVARIANT FOUNDATION ===");
        Console.WriteLine("""
            1. WHY ERICKSONLOPEZ.PROCESSES EXISTS
               Distributed workflows fail when orchestration state is pinned in memory or guarded by
               cluster-wide distributed locks. EricksonLopez.Processes models workflows as pure
               state transitions persisted with atomic Revision CAS tokens and declarative effects.

            2. FIVE FORMAL INVARIANT AXES
               (a) Caller Preconditions : Non-empty strongly typed IDs, initiation vs continuation separation.
               (b) Atomicity Boundary   : State + CompensationSteps committed atomically via Revision CAS.
               (c) Failure Model        : Expected domain failures via ProcessTransitionResult.Fail; contract guards via ProcessException.
               (d) Temporal Semantics   : Deterministic TimeProvider injection, jittered exponential backoff, advisory-locked sweeping.
               (e) Safety & Liveness    : Single-writer CAS linearizability, terminal idempotency, checkpointed LIFO rollback.

            3. PROCESS MANAGER vs. SAGA vs. ALTERNATIVES
               | Dimension             | EricksonLopez.Processes | Heavyweight Orchestrators | Monolithic Bus Sagas |
               |-----------------------|-------------------------|---------------------------|----------------------|
               | Reflection / AOT      | 100% Zero-Reflection    | Dynamic / Proxy-based     | Reflection-heavy     |
               | Concurrency Model     | Lock-free Revision CAS  | External Cluster / Locks  | Row / Bus Locks      |
               | Side-Effect Boundary  | Pure ProcessEffect      | Impure Activity Proxies   | Broker-Coupled       |
               | Rollback Semantics    | Checkpointed LIFO Saga  | Custom Compensation       | Manual Handlers      |
            """);

        // Minimal executable contrast: pure state transition emits declarative intent without I/O
        var store = new InMemoryProcessStore<ConceptualState>();
        var coordinator = new ProcessCoordinator<ConceptualState>(store);
        var processId = ProcessId.NewId();
        var result = await coordinator.StartAsync(
            new ConceptualProcess(),
            new ConceptualCorrelation(),
            new ConceptualStartedEvent(processId.Value),
            e => new ConceptualState(e.Id.ToString(), StepCount: 0));

        Console.WriteLine($"  Executable Contrast -> Status={result.Instance.Status}, Revision={result.Instance.Revision.Value}, Effects={result.Effects.Count}");
    }

    public sealed record ConceptualState(string Id, int StepCount) : IProcessState;
    public sealed record ConceptualStartedEvent(Guid Id);

    [ProcessDefinition("showcase.conceptual", 1)]
    public sealed class ConceptualProcess :
        IProcess<ConceptualState>,
        IProcessHandler<ConceptualState, ConceptualStartedEvent>
    {
        public ProcessType Type => ProcessType.From("showcase.conceptual");
        public ProcessVersion Version => ProcessVersion.Initial;

        [ProcessHandler(canInitiate: true)]
        public ValueTask<ProcessTransitionResult<ConceptualState>> HandleAsync(
            ConceptualState state,
            ConceptualStartedEvent eventMessage,
            ProcessContext context)
        {
            var next = state with { StepCount = state.StepCount + 1 };
            var intent = ProcessEffect.CreateEvent(new { eventMessage.Id, CompletedAt = context.Now }, "ConceptualCompleted");
            return ValueTask.FromResult(ProcessTransitionResult<ConceptualState>.Complete(next, effects: [intent]));
        }
    }

    public sealed class ConceptualCorrelation : IProcessCorrelation<ConceptualStartedEvent>
    {
        public ProcessId ExtractProcessId(ConceptualStartedEvent @event) => ProcessId.From(@event.Id);
        public CorrelationId ExtractCorrelationId(ConceptualStartedEvent @event) => CorrelationId.From(@event.Id.ToString());
    }
}
