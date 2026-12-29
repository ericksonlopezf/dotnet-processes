<!-- Copyright © Erickson Lopez. MIT License. -->
# Cookbook — EricksonLopez.Processes

Production recipes solving real-world distributed workflow, saga compensation, Native AOT, storage, and observability challenges using verified public APIs from `EricksonLopez.Processes` (`.NET 10` / C# 14).

---

## Table of Contents

1. [Recipe 1: Order Fulfillment Process Manager with Optimistic Concurrency](#recipe-1-order-fulfillment-process-manager-with-optimistic-concurrency)
2. [Recipe 2: Payment Saga with LIFO Checkpointed Compensation](#recipe-2-payment-saga-with-lifo-checkpointed-compensation)
3. [Recipe 3: Multi-Key Correlation with CompositeCorrelationKey](#recipe-3-multi-key-correlation-with-compositecorrelationkey)
4. [Recipe 4: Compile-Time Process Registration and Native AOT Serialization](#recipe-4-compile-time-process-registration-and-native-aot-serialization)
5. [Recipe 5: Routing Process Effects to Outbox, Mediator, and Domain Events](#recipe-5-routing-process-effects-to-outbox-mediator-and-domain-events)
6. [Recipe 6: Zero-Downtime State Schema Migration Pipeline](#recipe-6-zero-downtime-state-schema-migration-pipeline)
7. [Recipe 7: Chaos & OCC Conflict Testing with FaultInjectingProcessStore](#recipe-7-chaos--occ-conflict-testing-with-faultinjectingprocessstore)
8. [Recipe 8: Startup Finite State Machine Graph Validation](#recipe-8-startup-finite-state-machine-graph-validation)
9. [Recipe 9: PostgreSQL Persistence, Atomic Projections, and Advisory-Lock Sweeping](#recipe-9-postgresql-persistence-atomic-projections-and-advisory-lock-sweeping)
10. [Recipe 10: Native OpenTelemetry Tracing, Bounded Metrics, and Credential Scrubbing](#recipe-10-native-opentelemetry-tracing-bounded-metrics-and-credential-scrubbing)

---

## Recipe 1: Order Fulfillment Process Manager with Optimistic Concurrency

### Problem

Concurrent workers consuming message broker partitions can process events for the same order simultaneously. Without linearizable concurrency control, one worker overwrites another worker's state changes, losing payment authorizations or inventory reservations.

### Solution

Model the workflow as an immutable `sealed record` implementing `IProcessState`, implement `IProcess<TState>` and `IProcessHandler<TState, TEvent>` for each domain event, and orchestrate transitions through `ProcessCoordinator<TState>`. The coordinator loads the current snapshot, evaluates pure transition logic, and persists the incremented `Revision` via atomic Compare-And-Swap (CAS) with jittered retry backoff.

### Complete Code

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace Cookbook.Orders;

public sealed record OrderFulfillmentState(
    string OrderId,
    decimal Amount,
    bool PaymentCaptured,
    bool Shipped) : IProcessState;

public sealed record OrderPlacedEvent(Guid OrderId, decimal Amount);
public sealed record PaymentCapturedEvent(Guid OrderId);
public sealed record ReserveInventoryCommand(string OrderId);
public sealed record ShipOrderCommand(string OrderId);

public sealed class OrderCorrelation :
    IProcessCorrelation<OrderPlacedEvent>,
    IProcessCorrelation<PaymentCapturedEvent>
{
    public ProcessId ExtractProcessId(OrderPlacedEvent e) => ProcessId.From(e.OrderId);
    public CorrelationId ExtractCorrelationId(OrderPlacedEvent e) => CorrelationId.From(e.OrderId);

    public ProcessId ExtractProcessId(PaymentCapturedEvent e) => ProcessId.From(e.OrderId);
    public CorrelationId ExtractCorrelationId(PaymentCapturedEvent e) => CorrelationId.From(e.OrderId);
}

public sealed class OrderFulfillmentProcess :
    IProcess<OrderFulfillmentState>,
    IProcessHandler<OrderFulfillmentState, OrderPlacedEvent>,
    IProcessHandler<OrderFulfillmentState, PaymentCapturedEvent>
{
    public ProcessType Type => ProcessType.From("order.fulfillment");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<OrderFulfillmentState>> HandleAsync(
        OrderFulfillmentState state,
        OrderPlacedEvent @event,
        ProcessContext context)
    {
        var effects = new[]
        {
            ProcessEffect.CreateCommand(new ReserveInventoryCommand(state.OrderId), "ReserveInventory")
        };

        return ValueTask.FromResult(
            ProcessTransitionResult<OrderFulfillmentState>.Advance(
                state,
                ProcessStatus.Running,
                effects));
    }

    public ValueTask<ProcessTransitionResult<OrderFulfillmentState>> HandleAsync(
        OrderFulfillmentState state,
        PaymentCapturedEvent @event,
        ProcessContext context)
    {
        var updated = state with { PaymentCaptured = true, Shipped = true };
        var effects = new[]
        {
            ProcessEffect.CreateCommand(new ShipOrderCommand(state.OrderId), "ShipOrder")
        };

        return ValueTask.FromResult(
            ProcessTransitionResult<OrderFulfillmentState>.Complete(updated, effects));
    }
}

public static class OrderRunner
{
    public static async Task RunAsync(CancellationToken ct)
    {
        var store = new InMemoryProcessStore<OrderFulfillmentState>();
        var coordinator = new ProcessCoordinator<OrderFulfillmentState>(
            store,
            new ProcessCoordinatorOptions
            {
                MaxConcurrencyRetries = 5,
                InitialBackoffDelay = TimeSpan.FromMilliseconds(25)
            });

        var process = new OrderFulfillmentProcess();
        var correlation = new OrderCorrelation();
        var orderId = Guid.NewGuid();

        var startResult = await coordinator.ExecuteAsync(
            process,
            correlation,
            new OrderPlacedEvent(orderId, 149.99m),
            e => new OrderFulfillmentState(e.OrderId.ToString(), e.Amount, false, false),
            canInitiate: true,
            cancellationToken: ct);

        var completeResult = await coordinator.ExecuteAsync(
            process,
            correlation,
            new PaymentCapturedEvent(orderId),
            canInitiate: false,
            cancellationToken: ct);

        Console.WriteLine($"Final Status={completeResult.Instance.Status}, Revision={completeResult.Instance.Revision}");
    }
}
```

### Explanation

1. Calling `ExecuteAsync` with `canInitiate: true` instructs `ProcessCoordinator<TState>` to create an initial `ProcessInstance<OrderFulfillmentState>` if no instance exists for the `CorrelationId`.
2. Each `HandleAsync` method remains completely pure: it mutates state non-destructively via `with` and emits outbound commands as `ProcessEffect` intents rather than invoking I/O directly inside the OCC retry loop.
3. On persistence conflict (`ProcessSaveResult.ConcurrencyConflict`), the coordinator reloads the latest revision from storage and retries up to `MaxConcurrencyRetries` using jittered exponential backoff before throwing `ConcurrencyConflictException`.

### Best Practices

- Set `canInitiate: true` strictly on the workflow's initiating event so out-of-order late events fail loudly with `ProcessNotFoundException` or are safely routed to retry queues.
- Dispatch returned `ProcessExecutionResult<TState>.Effects` only after confirming `result.IsPersisted` is `true`.

### Common Pitfalls

- Performing external HTTP or database side effects directly inside `HandleAsync`; OCC retries re-execute `HandleAsync` on conflict and will duplicate side effects.
- Using non-deterministic `Guid.NewGuid()` inside `IProcessCorrelation<TEvent>.ExtractCorrelationId`; repeated deliveries must resolve to the same `CorrelationId`.

---

## Recipe 2: Payment Saga with LIFO Checkpointed Compensation

### Problem

When step 3 of a multi-service financial workflow fails (for example, shipping carrier rejection after inventory reservation and payment capture), earlier side effects must be reliably rolled back in reverse order even if a worker crashes mid-compensation.

### Solution

Implement `ISaga<TState>` and `ICompensationHandler<TState>`, record durable `CompensationStep` payloads during forward transitions via `ProcessTransitionResult<TState>.Advance(...)`, and invoke `ProcessCoordinator<TState>.CompensateAsync(...)` upon failure to execute recorded steps strictly in LIFO order with per-step revision checkpoints.

### Complete Code

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace Cookbook.Sagas;

public sealed record PaymentSagaState(string OrderId, decimal Amount, string? FailureReason) : IProcessState;
public sealed record ChargeCapturedEvent(Guid OrderId, decimal Amount, string TransactionRef);
public sealed record ShipmentRejectedEvent(Guid OrderId, string Reason);
public sealed record RefundPayload(string TransactionRef, decimal Amount);
public sealed record ReleaseStockPayload(string OrderId);

public sealed class PaymentSagaCorrelation :
    IProcessCorrelation<ChargeCapturedEvent>,
    IProcessCorrelation<ShipmentRejectedEvent>
{
    public ProcessId ExtractProcessId(ChargeCapturedEvent e) => ProcessId.From(e.OrderId);
    public CorrelationId ExtractCorrelationId(ChargeCapturedEvent e) => CorrelationId.From(e.OrderId);

    public ProcessId ExtractProcessId(ShipmentRejectedEvent e) => ProcessId.From(e.OrderId);
    public CorrelationId ExtractCorrelationId(ShipmentRejectedEvent e) => CorrelationId.From(e.OrderId);
}

public sealed class PaymentSaga :
    ISaga<PaymentSagaState>,
    IProcessHandler<PaymentSagaState, ChargeCapturedEvent>,
    IProcessHandler<PaymentSagaState, ShipmentRejectedEvent>,
    ICompensationHandler<PaymentSagaState>
{
    public ProcessType Type => ProcessType.From("payment.saga");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<PaymentSagaState>> HandleAsync(
        PaymentSagaState state,
        ChargeCapturedEvent @event,
        ProcessContext context)
    {
        var steps = new[]
        {
            CompensationStep.Create("ReleaseStock", new ReleaseStockPayload(state.OrderId), context.Now),
            CompensationStep.Create("RefundCharge", new RefundPayload(@event.TransactionRef, @event.Amount), context.Now)
        };

        return ValueTask.FromResult(
            ProcessTransitionResult<PaymentSagaState>.Advance(
                state,
                ProcessStatus.Running,
                recordedCompensations: steps));
    }

    public ValueTask<ProcessTransitionResult<PaymentSagaState>> HandleAsync(
        PaymentSagaState state,
        ShipmentRejectedEvent @event,
        ProcessContext context)
    {
        var updated = state with { FailureReason = @event.Reason };
        return ValueTask.FromResult(ProcessTransitionResult<PaymentSagaState>.Compensate(updated));
    }

    public ValueTask<ProcessTransitionResult<PaymentSagaState>> CompensateAsync(
        PaymentSagaState state,
        CompensationAction action,
        ProcessContext context)
    {
        switch (action.ActionName)
        {
            case "RefundCharge":
                var refund = action.ExtractPayload<RefundPayload>();
                return ValueTask.FromResult(ProcessTransitionResult<PaymentSagaState>.Advance(
                    state,
                    ProcessStatus.Compensating,
                    effects: [ProcessEffect.CreateCommand(refund, "ExecuteRefund")]));

            case "ReleaseStock":
                var release = action.ExtractPayload<ReleaseStockPayload>();
                return ValueTask.FromResult(ProcessTransitionResult<PaymentSagaState>.Advance(
                    state,
                    ProcessStatus.Compensating,
                    effects: [ProcessEffect.CreateCommand(release, "ExecuteStockRelease")]));

            default:
                return ValueTask.FromResult(
                    ProcessTransitionResult<PaymentSagaState>.Fail(state, $"Unknown compensation step '{action.ActionName}'"));
        }
    }
}

public static class PaymentSagaRunner
{
    public static async Task RunAsync(CancellationToken ct)
    {
        var store = new InMemoryProcessStore<PaymentSagaState>();
        var coordinator = new ProcessCoordinator<PaymentSagaState>(store);
        var saga = new PaymentSaga();
        var correlation = new PaymentSagaCorrelation();
        var orderId = Guid.NewGuid();

        await coordinator.ExecuteAsync(
            saga,
            correlation,
            new ChargeCapturedEvent(orderId, 250.00m, "TX-8841"),
            e => new PaymentSagaState(e.OrderId.ToString(), e.Amount, null),
            canInitiate: true,
            cancellationToken: ct);

        var rejectResult = await coordinator.ExecuteAsync(
            saga,
            correlation,
            new ShipmentRejectedEvent(orderId, "Carrier hub closed"),
            canInitiate: false,
            cancellationToken: ct);

        var compensatedResult = await coordinator.CompensateAsync(
            rejectResult.Instance.Id,
            saga,
            async (instance, effects, token) =>
            {
                await Task.CompletedTask;
                Console.WriteLine($"Checkpointed Revision={instance.Revision}, Emitted={effects.Count}");
            },
            ct);

        Console.WriteLine($"Saga Status={compensatedResult.Instance.Status}, Success={compensatedResult.IsSuccess}");
    }
}
```

### Explanation

1. Forward execution appends `ReleaseStock` followed by `RefundCharge` to the persistent `CompensationLog` stored on `ProcessInstance<PaymentSagaState>`.
2. Returning `ProcessTransitionResult<PaymentSagaState>.Compensate(updated)` transitions the instance to `ProcessStatus.Compensating`.
3. `CompensateAsync` reverses the stack (`RefundCharge` executes before `ReleaseStock`), saving an incremented `Revision` after every step and invoking the optional checkpoint callback so already-compensated steps are never re-run after crash recovery.

### Best Practices

- Keep compensation payload types small, immutable records registered in your AOT `JsonSerializerContext` and passed to `CompensationStepJsonSerializer` via `SystemTextJsonProcessStateSerializer<TState>`.
- Tune `ProcessCoordinatorOptions.MaxCompensations` defensively (default `100`) to prevent unbounded compensation chains.

### Common Pitfalls

- Expecting `CompensateAsync` to throw `CompensationFailedException`; it returns a `ProcessExecutionResult<TState>` with `IsSuccess == false`, `IsBusinessFailure == true`, and `Instance.Status == ProcessStatus.Failed` so audit trails remain intact.
- Returning `Completed` instead of `Advance(..., ProcessStatus.Compensating, ...)` inside intermediate `CompensateAsync` steps; the coordinator handles transition to `ProcessStatus.Compensated` automatically once the final step finishes.

---

## Recipe 3: Multi-Key Correlation with CompositeCorrelationKey

### Problem

Domain workflows frequently span multiple routing dimensions—such as `TenantId + InvoiceNumber`, or `TenantId + FiscalYear + Sequence + Region`. Naive string concatenation like `tenant + ":" + id` introduces hash/framing collisions (for example, `"a:b" + "c"` colliding with `"a" + "b:c"`).

### Solution

Construct a `CompositeCorrelationKey` using typed `Create` or `From` overloads (up to 4 strongly typed segments). It applies invertible backslash/colon escaping (`\` -> `\\`, `:` -> `\:`), renders a canonical `ToString()`, and hashes segments via little-endian SHA-256 into a deterministic 128-bit `CorrelationId`.

### Complete Code

```csharp
using System;
using EricksonLopez.Processes.Abstractions;

namespace Cookbook.Correlation;

public static class CompositeKeyDemo
{
    public static void Demonstrate()
    {
        var key2 = CompositeCorrelationKey.Create("TENANT-42", "INV-2026-0091");
        var key4 = CompositeCorrelationKey.From("TENANT-42", 2026, 91L, "US-EAST");

        var escapedInput = CompositeCorrelationKey.Create("tenant:alpha", "order\\99");
        var roundTripped = CompositeCorrelationKey.Parse(escapedInput.ToString());

        CorrelationId correlationA = key2.ToCorrelationId();
        CorrelationId correlationB = CompositeCorrelationKey.Create("TENANT-42", "INV-2026-0091").ToCorrelationId();

        Console.WriteLine($"Formatted 2-part key : {key2}");
        Console.WriteLine($"Formatted 4-part key : {key4}");
        Console.WriteLine($"Deterministic match  : {correlationA == correlationB}");
        Console.WriteLine($"Escaped round-trip   : {roundTripped.Segments.Count == 2 && roundTripped.Segments[0] == "tenant:alpha"}");
    }
}
```

### Explanation

1. `CompositeCorrelationKey` escapes delimiters inside individual segments before serialization so parsing via `Parse` / `TryParse` recovers exact segment boundaries losslessly.
2. `ToCorrelationId()` encodes segments using length-prefixed frames hashed with SHA-256, ensuring `"a:b"` + `"c"` can never collide with `"a"` + `"b:c"`.

### Best Practices

- Prefer `CompositeCorrelationKey.Create<T1, T2, ...>` or `From<T1, T2, ...>` inside `IProcessCorrelation<TEvent>.ExtractCorrelationId` for multi-tenant processes.
- Keep `ExtractProcessId` deterministic or aligned with your primary store lookup strategy.

### Common Pitfalls

- Mutating key segment casing inconsistently across producers (`"tenant-a"` vs `"TENANT-A"`); normalize inputs before creating the `CompositeCorrelationKey`.

---

## Recipe 4: Compile-Time Process Registration and Native AOT Serialization

### Problem

Scanning assemblies via `AppDomain.CurrentDomain.GetAssemblies()` or reflection-based `JsonSerializer.Serialize(state)` fails under .NET Native AOT (`IL2026`, `IL3050`), adds startup latency, and risks missing `[ProcessDefinition]` or `[SagaDefinition]` classes.

### Solution

Annotate definitions with `[ProcessDefinition]` or `[SagaDefinition]` and methods with `[ProcessHandler]`, invoke the `EricksonLopez.Processes.Generator` source-emitted `services.AddGeneratedProcesses()` extension, and configure `SystemTextJsonProcessStateSerializer<TState>` with a compile-time `JsonSerializerContext`.

### Complete Code

```csharp
using System;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Generated;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Extensions.DependencyInjection;

namespace Cookbook.NativeAot;

[ProcessType("billing.invoice")]
public sealed record InvoiceState(string InvoiceId, bool Certified) : IProcessState;
public sealed record CertifyInvoiceEvent(Guid InvoiceId);

[ProcessDefinition("billing.invoice", version: 1)]
public sealed class InvoiceProcess :
    IProcess<InvoiceState>,
    IProcessHandler<InvoiceState, CertifyInvoiceEvent>
{
    public ProcessType Type => ProcessType.From("billing.invoice");
    public ProcessVersion Version => ProcessVersion.Initial;

    [ProcessHandler(canInitiate: true)]
    public ValueTask<ProcessTransitionResult<InvoiceState>> HandleAsync(
        InvoiceState state,
        CertifyInvoiceEvent @event,
        ProcessContext context) =>
        ValueTask.FromResult(ProcessTransitionResult<InvoiceState>.Complete(state with { Certified = true }));
}

[JsonSerializable(typeof(InvoiceState))]
[JsonSerializable(typeof(CompensationStep[]))]
[JsonSerializable(typeof(CompensationAction[]))]
internal sealed partial class CookbookJsonContext : JsonSerializerContext;

public static class AotSetup
{
    public static ServiceProvider BuildContainer()
    {
        var services = new ServiceCollection();

        services.AddGeneratedProcesses();
        services.AddProcessCoordinator<InvoiceState>();
        services.AddSingleton<IProcessStateSerializer<InvoiceState>>(_ =>
            new SystemTextJsonProcessStateSerializer<InvoiceState>(
                CookbookJsonContext.Default.InvoiceState,
                maxPayloadSizeBytes: SystemTextJsonProcessStateSerializer<InvoiceState>.DefaultMaxPayloadSizeBytes));

        return services.BuildServiceProvider();
    }
}
```

### Explanation

1. `EricksonLopez.Processes.Generator` emits `GeneratedProcessRegistry` and `GeneratedProcessRegistryExtensions.AddGeneratedProcesses(IServiceCollection)` at compile time with zero runtime reflection.
2. `EricksonLopez.Processes.Analyzers` simultaneously validates at build time that `InvoiceProcess` declares an initiating handler (`PROC001`), valid terminal path (`PROC003`), and compensation handler if marked `[SagaDefinition]` (`PROC002`).
3. `SystemTextJsonProcessStateSerializer<InvoiceState>` captures `CookbookJsonContext.Default.InvoiceState`, enforces payload limits (default 64 KB), and registers the underlying `JsonSerializerOptions` into `CompensationStepJsonSerializer` for trim-safe step hydration.

### Best Practices

- Reference both `EricksonLopez.Processes.Generator` and `EricksonLopez.Processes.Analyzers` in application projects (`OutputItemType="Analyzer" ReferenceOutputAssembly="false"` for project references).
- Add `[JsonSerializable]` attributes for every state type AND every custom `CompensationStep` payload type on your `JsonSerializerContext`.

### Common Pitfalls

- Calling `services.AddProcesses()` expecting automatic discovery of `[ProcessDefinition]` classes; `AddProcesses()` registers core `IProcessRegistry` and `TimeProvider.System`, while `AddGeneratedProcesses()` populates generated process metadata.

---

## Recipe 5: Routing Process Effects to Outbox, Mediator, and Domain Events

### Problem

A process transition returns declarative `ProcessEffect` items (commands, events, timeouts) instead of executing infrastructure directly. Applications must route those intents safely across transactional outboxes, in-process CQRS mediators, or domain event buses without violating Clean Architecture.

### Solution

Inspect `result.Effects` after `ProcessCoordinator<TState>` persists the state transition, and pass them to `OutboxProcessDispatcher`, `MediatorProcessDispatcher`, or `EventProcessDispatcher`.

### Complete Code

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Mediator;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Events;
using EricksonLopez.Processes.Mediator;
using EricksonLopez.Processes.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace Cookbook.Dispatchers;

public sealed record SendInvoiceEmailCommand(string InvoiceId) : ICommand<bool>;
public sealed record ExternalNotice(string Target, string Text);

public sealed class CustomNoticeCommand : ICommand<bool>
{
    public CustomNoticeCommand(string text) => Text = text;
    public string Text { get; }
}

public static class DispatcherComposition
{
    public static ServiceProvider ConfigureDispatchers(IOutbox outbox, IMediator mediator, IEventPublisher publisher)
    {
        var services = new ServiceCollection();
        services.AddSingleton(outbox);
        services.AddSingleton(mediator);
        services.AddSingleton(publisher);

        services.AddProcessesOutbox();
        services.AddProcessesMediator(opts =>
            opts.MapCommand<ExternalNotice>(n => new CustomNoticeCommand(n.Text)));
        services.AddProcessEventsDispatcher();

        return services.BuildServiceProvider();
    }

    public static async Task DispatchSampleAsync(
        IProcessOutboxDispatcher outboxDispatcher,
        IMediatorProcessDispatcher mediatorDispatcher,
        IOutboxTransactionContext tx,
        CancellationToken ct)
    {
        var processId = ProcessId.NewId();
        var corrId = CorrelationId.NewId();
        var causeId = CausationId.NewId();

        IReadOnlyList<ProcessEffect> effects =
        [
            ProcessEffect.CreateCommand(new SendInvoiceEmailCommand("INV-100"), "SendEmail"),
            ProcessEffect.CreateCommand(new ExternalNotice("ops@example.com", "Ready"), "NotifyOps")
        ];

        await outboxDispatcher.DispatchBatchAsync(effects, processId, corrId, causeId, tx, ct);
        await mediatorDispatcher.DispatchEffectsAsync(effects, processId, ct);
    }
}
```

### Explanation

1. `OutboxProcessDispatcher` enforces that `IOutboxTransactionContext` is non-null (throwing `InvalidOperationException` otherwise), eliminating dual-write drift between process persistence and outbox messages.
2. `MediatorProcessDispatcher` routes `ICommand<T>`, `INotification`, or decoupled domain payloads adapted via `MediatorProcessDispatcherOptions.MapCommand<T>`, `MapNotification<T>`, and `RegisterHandler<T>`.
3. `EventProcessDispatcher` publishes `IEvent` payloads through `IEventPublisher` and maps `ProcessEffect.ScheduleTimeout` delays via `TimeProvider`.

### Best Practices

- Use `OutboxProcessDispatcher.DispatchBatchAsync` inside a database transaction (`BeginTransactionScope` / `IOutboxTransactionContext`) when atomic persistence of process state and outbound broker messages is mandatory.
- Hook `OnUnrecognizedPayload` and `OnBackgroundDispatchError` on `MediatorProcessDispatcher` and `EventProcessDispatcher` so misrouted payloads or delayed timer failures are never silently dropped.

### Common Pitfalls

- Passing `null!` as the `IOutboxTransactionContext` to `OutboxProcessDispatcher`; it intentionally rejects non-transactional outbox writes.
- Ignoring delayed timeout cancellation semantics; in-process `ScheduleTimeout` tasks cannot survive process restarts—use `OutboxProcessDispatcher` or durable external schedulers for long-lived timers.

---

## Recipe 6: Zero-Downtime State Schema Migration Pipeline

### Problem

Long-running workflows stored in databases as `v1` JSON snapshots may still be in flight when `v2` or `v3` of the application deploys. Deploying breaking schema changes without migration support breaks deserialization or corrupts defaults.

### Solution

Implement `IProcessStateMigrator<TFrom, TTo>` steps (or inline transforms) and compose them in strictly monotonic version order with `ProcessStateMigrationPipeline.Create<TInitial>(v1).AddStep(...).Build<TInitial>()`.

### Complete Code

```csharp
using System;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

namespace Cookbook.Migration;

public sealed record OrderStateV1(string OrderId, decimal Amount) : IProcessState;
public sealed record OrderStateV2(string OrderId, decimal Amount, string Currency) : IProcessState;
public sealed record OrderStateV3(string OrderId, decimal Amount, string Currency, decimal TaxAmount) : IProcessState;

public sealed class OrderV1ToV2Migrator : IProcessStateMigrator<OrderStateV1, OrderStateV2>
{
    public ProcessVersion FromVersion => ProcessVersion.From(1);
    public ProcessVersion ToVersion => ProcessVersion.From(2);

    public OrderStateV2 Migrate(OrderStateV1 oldState) =>
        new(oldState.OrderId, oldState.Amount, "USD");
}

public static class SchemaUpgradeDemo
{
    public static OrderStateV3 UpgradeFromV1()
    {
        var migrateToV3 = ProcessStateMigrationPipeline
            .Create<OrderStateV1>(ProcessVersion.From(1))
            .AddStep(new OrderV1ToV2Migrator())
            .AddStep(
                ProcessVersion.From(3),
                v2 => new OrderStateV3(v2.OrderId, v2.Amount, v2.Currency, Math.Round(v2.Amount * 0.18m, 2)))
            .Build<OrderStateV1>();

        var legacySnapshot = new OrderStateV1("ORD-2024-77", 1000.00m);
        return migrateToV3(legacySnapshot);
    }
}
```

### Explanation

1. `ProcessStateMigrationPipelineBuilder<TCurrentState>` validates at construction time that every added step specifies a `TargetVersion` strictly greater than the previous `CurrentVersion`.
2. Calling `.Build<OrderStateV1>()` compiles a single delegate `Func<OrderStateV1, OrderStateV3>` that sequentially chains each transformation step with zero reflection.

### Best Practices

- Keep historical `TState` records (`OrderStateV1`, `OrderStateV2`) and their `[JsonSerializable]` entries registered alongside the latest version until telemetry confirms zero `v1`/`v2` instances remain active.
- Keep `Migrate` functions deterministic and side-effect free.

### Common Pitfalls

- Calling `.Build()` without specifying the initial type argument (`Build<TFrom>()`); `ProcessStateMigrationPipelineBuilder<TCurrentState>.Build<TFrom>()` requires `TFrom` explicitly so the root delegate type is strongly typed.

---

## Recipe 7: Chaos & OCC Conflict Testing with FaultInjectingProcessStore

### Problem

Unit tests using happy-path stores miss race conditions, transient storage exceptions, `ProcessSaveResult.NotFound`, and OCC conflict retry exhaustion until production load triggers failures.

### Solution

Wrap `InMemoryProcessStore<TState>` inside `FaultInjectingProcessStore<TState>` and configure deterministic conflict counts, forced save outcomes, or storage exceptions to prove coordinator retry and error handling contracts.

### Complete Code

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace Cookbook.Testing;

public sealed record CounterState(int Value) : IProcessState;
public sealed record IncrementEvent(Guid Id);

public sealed class CounterCorrelation : IProcessCorrelation<IncrementEvent>
{
    public ProcessId ExtractProcessId(IncrementEvent e) => ProcessId.From(e.Id);
    public CorrelationId ExtractCorrelationId(IncrementEvent e) => CorrelationId.From(e.Id);
}

public sealed class CounterProcess : IProcess<CounterState>, IProcessHandler<CounterState, IncrementEvent>
{
    public ProcessType Type => ProcessType.From("cookbook.counter");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<CounterState>> HandleAsync(
        CounterState state,
        IncrementEvent @event,
        ProcessContext context) =>
        ValueTask.FromResult(ProcessTransitionResult<CounterState>.Advance(
            state with { Value = state.Value + 1 },
            ProcessStatus.Running));
}

public static class ChaosVerification
{
    public static async Task VerifyRetryAndExhaustionAsync(CancellationToken ct)
    {
        var faultStore = new FaultInjectingProcessStore<CounterState>
        {
            ConcurrencyConflictsToSimulate = 2
        };

        var coordinator = new ProcessCoordinator<CounterState>(
            faultStore,
            new ProcessCoordinatorOptions
            {
                MaxConcurrencyRetries = 3,
                InitialBackoffDelay = TimeSpan.FromMilliseconds(2)
            });

        var id = Guid.NewGuid();
        var process = new CounterProcess();
        var correlation = new CounterCorrelation();

        var recovered = await coordinator.ExecuteAsync(
            process,
            correlation,
            new IncrementEvent(id),
            _ => new CounterState(0),
            canInitiate: true,
            cancellationToken: ct);

        Console.WriteLine($"Recovered after 2 injected conflicts: Value={recovered.Instance.State.Value}, Revision={recovered.Instance.Revision}");
    }
}
```

### Explanation

1. `FaultInjectingProcessStore<CounterState>` fails the first `ConcurrencyConflictsToSimulate` calls to `SaveAsync` with `ProcessSaveResult.ConcurrencyConflict` while forwarding subsequent attempts to `InnerStore`.
2. Setting `MaxConcurrencyRetries = 3` proves that `ProcessCoordinator<CounterState>` executes the initial attempt plus 2 retries cleanly and commits the updated state on the third attempt.

### Best Practices

- Also test `ConcurrencyConflictsToSimulate > MaxConcurrencyRetries` in unit suites to verify `ConcurrencyConflictException` propagation.
- Test `ForcedSaveResult = ProcessSaveResult.PersistenceError` and `ExceptionToThrowOnGetById` for full fault-model parity.

### Common Pitfalls

- Assuming `FaultInjectingProcessStore` automatically resets `ForcedSaveResult` after one call; `ForcedSaveResult` remains active until explicitly cleared (`faultStore.ForcedSaveResult = null`), unlike `ConcurrencyConflictsToSimulate` which decrements on each conflict.

---

## Recipe 8: Startup Finite State Machine Graph Validation

### Problem

Complex enterprise workflows can accidentally introduce unreachable workflow states or non-terminal dead-end loops where instances stall forever with no transition path to `Completed`, `Compensated`, or `Failed`.

### Solution

Model explicit FSM edges using `ProcessDefinitionBuilder<TState>` during application startup and invoke `ValidateGraph()` / `Build()`. Forward BFS from `ProcessStatus.Initialized` and backward BFS from terminal statuses immediately surface unreachable or dead-end nodes.

### Complete Code

```csharp
using System;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

namespace Cookbook.Fsm;

public sealed record OnboardingState(string CustomerId) : IProcessState;

public static class FsmStartupCheck
{
    public static ProcessDefinition<OnboardingState> ValidateOnboardingWorkflow()
    {
        var builder = new ProcessDefinitionBuilder<OnboardingState>(
                ProcessType.From("customer.onboarding"),
                ProcessVersion.Initial)
            .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "VerifyIdentity")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Suspended, "AwaitManualReview")
            .AddTransition(ProcessStatus.Suspended, ProcessStatus.Running, "ResumeReview")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "ActivateAccount")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Failed, "RejectOnboarding");

        builder.ValidateGraph();
        var definition = builder.Build();
        definition.ValidateGraph();

        Console.WriteLine($"Validated FSM '{definition.Type}' with {definition.Transitions.Count} edges.");
        return definition;
    }
}
```

### Explanation

1. `AddTransition` registers directed `ProcessTransitionEdge(From, To, StepName)` entries.
2. `ValidateGraph()` ensures at least one transition exists, `Initialized` is connected to at least one outgoing edge, every active state is reachable from `Initialized`, and every reachable non-terminal state has a path to a terminal status (`Completed`, `Compensated`, or `Failed`).

### Best Practices

- Run `ValidateGraph()` in a hosted startup check or unit architecture test whenever workflow definitions change.
- Combine runtime `ProcessDefinitionBuilder<TState>` checks with compile-time Roslyn diagnostics (`PROC001`..`PROC003`) from `EricksonLopez.Processes.Analyzers`.

### Common Pitfalls

- Defining a `Suspended -> Suspended` or `Running -> Suspended` edge without adding a transition out of `Suspended` back to `Running`, `Completed`, `Compensated`, or `Failed`; `ValidateGraph()` rejects dead-end non-terminal states with `InvalidOperationException`.

---

## Recipe 9: PostgreSQL Persistence, Atomic Projections, and Advisory-Lock Sweeping

### Problem

Reporting dashboards and operations consoles require queryable SQL read models synchronized atomically with JSONB process state, plus multi-replica stalled-instance sweeping that never executes concurrently across competing worker pods.

### Solution

Use `EricksonLopez.Processes.Storage.PostgreSql` with `IProcessProjectionWriter<TState>` (which receives the active `NpgsqlConnection` and `NpgsqlTransaction` inside the `SaveAsync` transaction), inspect generated schema/GIN DDL via `PostgreSqlProcessSchema`, and coordinate distributed sweeps via `PostgreSqlProcessSweeper<TState>` using `pg_try_advisory_xact_lock`.

### Complete Code

```csharp
using System;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cookbook.PostgreSql;

public sealed record SettlementState(string BatchId, decimal TotalAmount, string Status) : IProcessState;

[JsonSerializable(typeof(SettlementState))]
internal sealed partial class SettlementJsonContext : JsonSerializerContext;

public sealed class SettlementProjectionWriter : IProcessProjectionWriter<SettlementState>
{
    public async ValueTask ProjectAsync(
        ProcessInstance<SettlementState> instance,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO settlement_projections (process_id, batch_id, total_amount, status, revision)
            VALUES (@id, @batchId, @amount, @status, @rev)
            ON CONFLICT (process_id) DO UPDATE
            SET status = EXCLUDED.status, total_amount = EXCLUDED.total_amount, revision = EXCLUDED.revision;
            """;
        cmd.Parameters.AddWithValue("id", instance.Id.Value);
        cmd.Parameters.AddWithValue("batchId", instance.State.BatchId);
        cmd.Parameters.AddWithValue("amount", instance.State.TotalAmount);
        cmd.Parameters.AddWithValue("status", instance.Status.ToString());
        cmd.Parameters.AddWithValue("rev", instance.Revision.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}

public static class PostgreSqlSetup
{
    public static ServiceProvider ConfigureServices(string connectionString)
    {
        var tableDdl = PostgreSqlProcessSchema.GenerateSchemaDdl("process_instances", useJsonbPathOps: true);
        var ginDdl = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl("process_instances", useJsonbPathOps: true);
        var lockKey = PostgreSqlProcessSweeper<SettlementState>.ComputeAdvisoryLockKey("process_instances");
        Console.WriteLine($"DDL lengths: schema={tableDdl.Length}, gin={ginDdl.Length}, lockKey={lockKey}");

        var services = new ServiceCollection();
        services.AddProcesses();
        services.AddSingleton<IProcessStateSerializer<SettlementState>>(_ =>
            new SystemTextJsonProcessStateSerializer<SettlementState>(SettlementJsonContext.Default.SettlementState));

        services.AddPostgreSqlProcessStore<SettlementState>(connectionString, tableName: "process_instances");
        services.AddPostgreSqlProcessProjectionWriter<SettlementState, SettlementProjectionWriter>();
        services.AddPostgreSqlProcessSweeper<SettlementState>(
            connectionString,
            opts =>
            {
                opts.StaleThreshold = TimeSpan.FromMinutes(10);
                opts.SweepInterval = TimeSpan.FromSeconds(30);
                opts.BatchSize = 100;
            });

        return services.BuildServiceProvider();
    }
}
```

### Explanation

1. `PostgreSqlProcessStore<TState>` automatically invokes any registered `IProcessProjectionWriter<TState>` inside the same `NpgsqlTransaction` that commits the optimistic CAS revision update, guaranteeing zero split-brain between state and read models.
2. `PostgreSqlProcessSchema` generates quoted SQL DDL for the main table, unique correlation index, sweeper index, and optional JSONB GIN index (`GenerateStatePayloadGinIndexDdl`).
3. `PostgreSqlProcessSweeper<TState>` computes a stable signed 64-bit FNV-1a advisory lock key per `(schema, tableName)` via `ComputeAdvisoryLockKey` so multiple worker replicas safely attempt `SweepOnceAsync` without double-processing stale processes.

### Best Practices

- Provision DDL through database migration pipelines using `GenerateSchemaDdl` and `GenerateStatePayloadGinIndexDdl` in production rather than relying on `EnsureSchemaAsync` on every app restart.
- Set explicit `TimeProvider` and appropriate `StaleThreshold` / `SweepInterval` windows in `PostgreSqlProcessSweeperOptions`.

### Common Pitfalls

- Opening a separate database connection inside `IProcessProjectionWriter<TState>.ProjectAsync`; always execute projection SQL on the passed `connection` and `transaction` arguments so projection writes roll back automatically on CAS conflict.

---

## Recipe 10: Native OpenTelemetry Tracing, Bounded Metrics, and Credential Scrubbing

### Problem

High-throughput process engines need distributed spans and latency histograms for observability dashboards, yet unbounded failure reason strings cause Prometheus/OTel metric cardinality explosions and risk leaking connection strings or tokens into logs.

### Solution

Subscribe to `ProcessDiagnostics.ActivitySource` (`"EricksonLopez.Processes"`) and `ProcessDiagnostics.Meter`, and emit telemetry through `ProcessDiagnostics` methods which enforce bounded `ProcessFailureCategory` metric tags and scrub credentials using regex redaction.

### Complete Code

```csharp
using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

namespace Cookbook.Observability;

public static class TelemetryWiring
{
    public static void DemonstrateDiagnostics()
    {
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ProcessDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == ProcessDiagnostics.SourceName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        meterListener.Start();

        var typeName = "payment.capture";
        var rawFailure = "Database connection failed: Password=SuperSecret123;Token=eyJhbGci;ApiKey=key_99";
        var category = ProcessDiagnostics.ClassifyFailureReason(rawFailure);
        var scrubbed = ProcessDiagnostics.ScrubSensitiveData(rawFailure);

        ProcessDiagnostics.RecordProcessStarted(typeName, version: 1);
        ProcessDiagnostics.RecordTransitionDuration(typeName, durationMs: 4.25);
        ProcessDiagnostics.RecordConcurrencyConflict(typeName, version: 1);
        ProcessDiagnostics.RecordProcessFailed(typeName, version: 1, category);
        ProcessDiagnostics.RecordProcessCompensated(typeName, version: 1);
        ProcessDiagnostics.RecordProcessCompleted(typeName, version: 1);

        Console.WriteLine($"Instrumentation={ProcessDiagnostics.InstrumentationVersion}, Category={category}, Scrubbed='{scrubbed}'");
    }
}
```

### Explanation

1. `ProcessDiagnostics` exposes `SourceName` (`"EricksonLopez.Processes"`), `InstrumentationVersion` (`"3.0.0"`), `ActivitySource`, and `Meter` backed strictly by BCL `System.Diagnostics` types with zero third-party telemetry dependencies.
2. `ClassifyFailureReason` maps arbitrary error text into one of 8 bounded `ProcessFailureCategory` enum values so metric tags stay strictly low-cardinality.
3. `ScrubSensitiveData` redacts credentials, passwords, bearer/JWT tokens, API keys, and connection secrets (`[REDACTED]`) before tags or logs leave the host.

### Best Practices

- In ASP.NET Core / Worker Services using an OpenTelemetry SDK exporter, call `.AddSource(ProcessDiagnostics.SourceName)` and `.AddMeter(ProcessDiagnostics.SourceName)` using the `ProcessDiagnostics.SourceName` constant.
- Prefer the `RecordProcessFailed(string, int, ProcessFailureCategory)` overload when recording known failure domains so classification cost is zero.

### Common Pitfalls

- Emitting raw exception messages directly as custom metric tag values instead of passing them through `ProcessDiagnostics.ClassifyFailureReason` / `ScrubSensitiveData`, which risks metric cardinality explosion and credential leakage.
