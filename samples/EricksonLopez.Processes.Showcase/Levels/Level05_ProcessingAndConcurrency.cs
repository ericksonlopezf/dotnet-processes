// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level05_ProcessingAndConcurrency : ILevel
{
    public int LevelNumber => 5;
    public string Title => "Execution Mechanics, Composite Keys & Concurrency";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 05: EXECUTION MECHANICS, COMPOSITE KEYS & CONCURRENCY ===");

        // 1. OCC CAS Retry Loop with FaultInjectingProcessStore
        var faultStore = new FaultInjectingProcessStore<CounterState>();
        var coordinator = new ProcessCoordinator<CounterState>(
            faultStore,
            new ProcessCoordinatorOptions { MaxConcurrencyRetries = 3, InitialBackoffDelay = TimeSpan.FromMilliseconds(5) });

        var process = new CounterProcess();
        var correlation = new IncrementCorrelation();
        var counterId = Guid.NewGuid();

        using var cts = new CancellationTokenSource();
        await coordinator.ExecuteAsync(
            process,
            correlation,
            new IncrementCounterEvent(counterId),
            _ => new CounterState(0),
            canInitiate: true,
            cancellationToken: cts.Token);

        faultStore.ConcurrencyConflictsToSimulate = 2;
        var retryResult = await coordinator.ExecuteAsync(
            process,
            correlation,
            new IncrementCounterEvent(counterId),
            cancellationToken: cts.Token);

        Console.WriteLine($"  OCC Retry -> Success={retryResult.IsSuccess}, Counter={retryResult.Instance.State.Counter}, Revision={retryResult.Instance.Revision.Value}");

        // 2. CompositeCorrelationKey (2, 3, 4 parts, escaping, Parse/TryParse/TryFormat)
        var k2 = CompositeCorrelationKey.From("TENANT-99", "INV-001");
        var k3 = CompositeCorrelationKey.From("TENANT-99", 2026, "INV-001");
        var k4 = CompositeCorrelationKey.From("TENANT-99", 2026, "INV-001", "REGION-US");
        var c2 = CompositeCorrelationKey.Create("part:with:colon", "part\\slash");
        var c2Typed = CompositeCorrelationKey.Create("T1", 42);
        var c3Typed = CompositeCorrelationKey.Create("T1", 42, true);
        var c4Typed = CompositeCorrelationKey.Create("T1", 42, true, "R1");

        var corrId = k3.ToCorrelationId();
        var parsed = CompositeCorrelationKey.Parse(c2.Value, CultureInfo.InvariantCulture);
        _ = CompositeCorrelationKey.TryParse(c2.Value, CultureInfo.InvariantCulture, out var tryParsed);
        Span<char> formatBuf = stackalloc char[128];
        _ = parsed.TryFormat(formatBuf, out var written, default, null);

        Console.WriteLine($"  CompositeKeys -> 2={k2.Value}, 4={k4.Value}, Typed4={c4Typed.Value}, EscapedRoundTrip={parsed == tryParsed && written > 0}, CorrId={corrId}");
        _ = (c2Typed, c3Typed);

        // 3. All ProcessEffect variants & typed payload extraction
        var paymentStore = new InMemoryProcessStore<PaymentState>();
        var paymentCoordinator = new ProcessCoordinator<PaymentState>(paymentStore);
        var paymentId = Guid.NewGuid();

        var effectResult = await paymentCoordinator.ExecuteAsync(
            new PaymentProcess(),
            new PaymentCorrelation(),
            new PaymentInitiatedEvent(paymentId, 499.99m),
            e => new PaymentState(e.PaymentId.ToString(), e.Amount, "Initialized"),
            canInitiate: true);

        foreach (var effect in effectResult.Effects)
        {
            switch (effect)
            {
                case ProcessEffect.Command cmd:
                    _ = cmd.GetPayload<ChargeCardPayload>();
                    _ = cmd.TryGetPayload<ChargeCardPayload>(out _);
                    break;
                case ProcessEffect.Event evt:
                    _ = evt.GetPayload<PaymentInitiatedPayload>();
                    _ = evt.TryGetPayload<PaymentInitiatedPayload>(out _);
                    break;
                case ProcessEffect.ScheduleTimeout timeout:
                    _ = timeout.GetTrigger<PaymentExpiryTimeoutTrigger>();
                    _ = timeout.TryGetTrigger<PaymentExpiryTimeoutTrigger>(out _);
                    break;
                case ProcessEffect.Compensation comp:
                    _ = comp.Action.ExtractPayload<ChargeCompensationPayload>();
                    _ = comp.Action.TryExtractPayload<ChargeCompensationPayload>(out _);
                    break;
            }
        }

        var step = CompensationStep.Create("ChargeCard", new ChargeCompensationPayload(paymentId, 499.99m, "CHG-001"), DateTimeOffset.UtcNow);
        _ = step.ExtractPayload<ChargeCompensationPayload>();
        _ = step.TryExtractPayload<ChargeCompensationPayload>(out _);
        Console.WriteLine($"  Effects Verified={effectResult.Effects.Count}, ExistsInStore={await paymentStore.ExistsAsync(ProcessId.From(paymentId))}");
    }

    public sealed record CounterState(int Counter) : IProcessState;
    public sealed record IncrementCounterEvent(Guid CounterId);

    public sealed class CounterProcess :
        IProcess<CounterState>,
        IProcessHandler<CounterState, IncrementCounterEvent>
    {
        public ProcessType Type => ProcessType.From("counter.process");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<CounterState>> HandleAsync(
            CounterState state,
            IncrementCounterEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<CounterState>.Advance(state with { Counter = state.Counter + 1 }));
    }

    public sealed class IncrementCorrelation : IProcessCorrelation<IncrementCounterEvent>
    {
        public ProcessId ExtractProcessId(IncrementCounterEvent @event) => ProcessId.From(@event.CounterId);
        public CorrelationId ExtractCorrelationId(IncrementCounterEvent @event) => CorrelationId.From(@event.CounterId.ToString());
        public CausationId? ExtractCausationId(IncrementCounterEvent @event) => CausationId.From($"INC-{@event.CounterId}");
    }

    public sealed record PaymentState(string PaymentId, decimal Amount, string Status) : IProcessState;
    public sealed record PaymentInitiatedEvent(Guid PaymentId, decimal Amount);
    public sealed record ChargeCardPayload(Guid PaymentId, decimal Amount);
    public sealed record PaymentInitiatedPayload(Guid PaymentId);
    public sealed record PaymentExpiryTimeoutTrigger(Guid PaymentId);
    public sealed record ChargeCompensationPayload(Guid PaymentId, decimal Amount, string ChargeReference);

    public sealed class PaymentProcess :
        IProcess<PaymentState>,
        IProcessHandler<PaymentState, PaymentInitiatedEvent>
    {
        public ProcessType Type => ProcessType.From("payment.effects-showcase");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<PaymentState>> HandleAsync(
            PaymentState state,
            PaymentInitiatedEvent evt,
            ProcessContext context)
        {
            var payload = new ChargeCompensationPayload(evt.PaymentId, evt.Amount, "CHG-001");
            var effects = new ProcessEffect[]
            {
                ProcessEffect.CreateCommand(new ChargeCardPayload(evt.PaymentId, evt.Amount), "ChargeCardCommand"),
                ProcessEffect.CreateEvent(new PaymentInitiatedPayload(evt.PaymentId), "PaymentInitiatedEvent"),
                ProcessEffect.CreateTimeout(TimeSpan.FromMinutes(30), new PaymentExpiryTimeoutTrigger(evt.PaymentId), "PaymentExpiryTimeout"),
                ProcessEffect.CreateCompensation(CompensationAction.Create("ChargeCard", payload))
            };
            var step = CompensationStep.Create("ChargeCard", payload, context.Now);
            return ValueTask.FromResult(ProcessTransitionResult<PaymentState>.Advance(
                state with { Status = "Processing" },
                effects: effects,
                recordedCompensations: [step]));
        }
    }

    public sealed class PaymentCorrelation : IProcessCorrelation<PaymentInitiatedEvent>
    {
        public ProcessId ExtractProcessId(PaymentInitiatedEvent @event) => ProcessId.From(@event.PaymentId);
        public CorrelationId ExtractCorrelationId(PaymentInitiatedEvent @event) => CorrelationId.From(@event.PaymentId.ToString());
    }
}
