<!-- Copyright © Erickson Lopez. MIT License. -->
# API Reference — EricksonLopez.Processes

Authoritative Microsoft Learn-grade reference for the public API surface across all 16 packages of `EricksonLopez.Processes` (`.NET 10` / C# 14). Every signature and contract documented here matches the verified AST inventory in [`docs/showcase/api-inventory.md`](showcase/api-inventory.md).

---

## `EricksonLopez.Processes.Abstractions.IProcess<TState>`

### 1. Signature
```csharp
public interface IProcess<TState>
    where TState : notnull
{
    ProcessType Type { get; }
    ProcessVersion Version { get; }
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `TState` | `notnull` | Domain state type persisted alongside workflow metadata; typically an immutable `sealed record` implementing `IProcessState`. | `where TState : notnull`. | Required |

### 3. Returns
`Type` returns the logical `ProcessType` identifier stored with each persisted instance; `Version` returns the positive `ProcessVersion` bound to this handler class.

### 4. Exceptions & Failure Contracts
No runtime exceptions on metadata access; `ProcessType` and `ProcessVersion` constructors reject whitespace or non-positive values via `ArgumentException` / `ArgumentOutOfRangeException`.

### 5. Remarks
Defines the immutable identity (`Type`, `Version`) of a forward-only Process Manager. `Type` must remain stable across deployments while `Version` increments strictly monotonically during breaking schema migrations. Thread-safe when implemented as stateless singletons or transients.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;

public sealed record OrderState(string OrderId) : IProcessState;

public sealed class OrderProcess : IProcess<OrderState>
{
    public ProcessType Type => ProcessType.From("order.fulfillment");
    public ProcessVersion Version => ProcessVersion.Initial;
}
```

### 7. Advanced Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

[ProcessDefinition("order.fulfillment", 2)]
public sealed class OrderProcessV2 :
    IProcess<OrderState>,
    IProcessHandler<OrderState, string>
{
    public ProcessType Type => ProcessType.From("order.fulfillment");
    public ProcessVersion Version => ProcessVersion.From(2);

    [ProcessHandler(canInitiate: true)]
    public ValueTask<ProcessTransitionResult<OrderState>> HandleAsync(
        OrderState state, string evt, ProcessContext context) =>
        ValueTask.FromResult(ProcessTransitionResult<OrderState>.Complete(state));
}
```

### 8. Best Practices
- Use lowercase dot-delimited names such as `"order.fulfillment"` for `Type`.
- Decorate concrete definitions with `[ProcessDefinition(type, version)]` so Roslyn `ProcessSourceGenerator` registers them without reflection.

### 9. Performance Profile
Zero heap allocations when exposing static or cached `ProcessType` and `ProcessVersion` values.

### 10. Common Errors
- Returning `Guid.NewGuid().ToString()` from `Type`; causes storage correlation lookups to fail across restarts. Always use a constant `ProcessType`.

### 11. When to Use
Use `IProcess<TState>` for stateless/stateful Process Managers that emit outbound intents without requiring rollback semantics.

### 12. When NOT to Use
Do not use raw `IProcess<TState>` when the workflow needs multi-step LIFO compensation; implement `ISaga<TState>` and `ICompensationHandler<TState>` instead.

---

## `EricksonLopez.Processes.Abstractions.ISaga<TState>`

### 1. Signature
```csharp
public interface ISaga<TState> : IProcess<TState>
    where TState : notnull
{
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `TState` | `notnull` | Domain state type tracking saga progress and failure metadata. | `where TState : notnull`. | Required |

### 3. Returns
Marker contract extending `IProcess<TState>`.

### 4. Exceptions & Failure Contracts
No runtime exceptions; pairs with Roslyn diagnostic `PROC002` when a `[SagaDefinition]`-decorated class fails to implement `ICompensationHandler<TState>`.

### 5. Remarks
Distinguishes compensatable Sagas from forward-only Process Managers in Clean Architecture models. Enables static analyzer validation and signals that forward handlers record `CompensationStep` milestones.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;

public sealed record BillingSagaState(string Id) : IProcessState;

public sealed class BillingSaga : ISaga<BillingSagaState>
{
    public ProcessType Type => ProcessType.From("billing.saga");
    public ProcessVersion Version => ProcessVersion.Initial;
}
```

### 7. Advanced Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

[SagaDefinition("billing.saga", 1)]
public sealed class CompleteBillingSaga :
    ISaga<BillingSagaState>,
    ICompensationHandler<BillingSagaState>
{
    public ProcessType Type => ProcessType.From("billing.saga");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<BillingSagaState>> CompensateAsync(
        BillingSagaState state, CompensationAction action, ProcessContext context) =>
        ValueTask.FromResult(ProcessTransitionResult<BillingSagaState>.Advance(state, ProcessStatus.Compensating));
}
```

### 8. Best Practices
- Always pair `ISaga<TState>` with `[SagaDefinition]` and `ICompensationHandler<TState>`.

### 9. Performance Profile
Zero runtime overhead; interface marker only.

### 10. Common Errors
- Decorating a class with `[SagaDefinition]` without implementing `ICompensationHandler<TState>` triggers `PROC002`.

### 11. When to Use
Use whenever a distributed workflow requires explicit compensating transactions on partial failure.

### 12. When NOT to Use
Do not use for single-step or irreversible notifications where compensation makes no sense; use `IProcess<TState>`.

---

## `EricksonLopez.Processes.Abstractions.IProcessHandler<TState, TEvent>.HandleAsync`

### 1. Signature
```csharp
public interface IProcessHandler<TState, in TEvent> : IProcess<TState>
    where TState : notnull
{
    ValueTask<ProcessTransitionResult<TState>> HandleAsync(
        TState state,
        TEvent eventMessage,
        ProcessContext context);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `state` | `TState` | Current persisted domain state snapshot hydrated prior to this transition. | Non-null (`TState : notnull`). | Required |
| `eventMessage` | `TEvent` | Contravariant incoming domain event or command triggering this step. | Handled purely without I/O side effects. | Required |
| `context` | `ProcessContext` | Immutable runtime context carrying `Now`, identifiers, `Items`, and `CancellationToken`. | Non-null. | Required |

### 3. Returns
A `ValueTask<ProcessTransitionResult<TState>>` declaring the next immutable state, target `ProcessStatus`, outbound `ProcessEffect` intents, and newly recorded `CompensationStep` milestones.

### 4. Exceptions & Failure Contracts
Handlers must represent business rejections via `ProcessTransitionResult<TState>.Fail(state, reason)` or `.Compensate(state)`, never by throwing exceptions for expected business rules. Unexpected exceptions thrown inside `HandleAsync` bubble out of `ProcessCoordinator<TState>.ExecuteAsync` without committing storage changes.

### 5. Remarks
Because `ProcessCoordinator<TState>` automatically re-invokes `HandleAsync` against reloaded state when optimistic concurrency conflicts occur, implementations must remain 100% pure and free of external network/DB side effects.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

public sealed record JobState(bool Done) : IProcessState;
public sealed record FinishJobEvent;

public sealed class FinishHandler : IProcessHandler<JobState, FinishJobEvent>
{
    public ProcessType Type => ProcessType.From("job.runner");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<JobState>> HandleAsync(
        JobState state, FinishJobEvent eventMessage, ProcessContext context) =>
        ValueTask.FromResult(ProcessTransitionResult<JobState>.Complete(state with { Done = true }));
}
```

### 7. Advanced Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

public sealed record ChargeState(string Id) : IProcessState;
public sealed record CaptureEvent(decimal Amount);
public sealed record RefundPayload(decimal Amount);

public sealed class ChargeHandler : IProcessHandler<ChargeState, CaptureEvent>
{
    public ProcessType Type => ProcessType.From("charge.flow");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<ChargeState>> HandleAsync(
        ChargeState state, CaptureEvent eventMessage, ProcessContext context)
    {
        if (eventMessage.Amount <= 0)
            return ValueTask.FromResult(ProcessTransitionResult<ChargeState>.Fail(state, "Amount must be positive."));

        var step = CompensationStep.Create("RefundCapture", new RefundPayload(eventMessage.Amount), context.Now);
        var effect = ProcessEffect.CreateTimeout(TimeSpan.FromMinutes(15), state.Id, "CaptureTimeout");
        return ValueTask.FromResult(ProcessTransitionResult<ChargeState>.Advance(
            state, ProcessStatus.Running, [effect], [step]));
    }
}
```

### 8. Best Practices
- Read current time exclusively from `context.Now` instead of `DateTimeOffset.UtcNow` so unit tests stay deterministic.
- Observe `context.CancellationToken` for any CPU/async work inside pure transformations.

### 9. Performance Profile
Zero `Task` heap allocation on synchronous transitions when returning `ValueTask.FromResult(...)`.

### 10. Common Errors
- Performing SQL inserts or HTTP calls inside `HandleAsync`; OCC retry conflicts cause duplicate side effects. Emit `ProcessEffect` instead.

### 11. When to Use
Implement one `IProcessHandler<TState, TEvent>` interface per event type accepted by your Process Manager or Saga.

### 12. When NOT to Use
Do not use `HandleAsync` for compensating rollback steps; implement `ICompensationHandler<TState>.CompensateAsync`.

---

## `EricksonLopez.Processes.Abstractions.ICompensationHandler<TState>.CompensateAsync`

### 1. Signature
```csharp
public interface ICompensationHandler<TState>
    where TState : notnull
{
    ValueTask<ProcessTransitionResult<TState>> CompensateAsync(
        TState state,
        CompensationAction action,
        ProcessContext context);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `state` | `TState` | Latest persisted domain state during compensation replay. | Non-null (`TState : notnull`). | Required |
| `action` | `CompensationAction` | Next reverse-order step name and serialized/typed payload to compensate. | Non-null; `ActionName` must be matched cleanly. | Required |
| `context` | `ProcessContext` | Immutable execution context with timestamps, identifiers, and `CancellationToken`. | Non-null. | Required |

### 3. Returns
A `ValueTask<ProcessTransitionResult<TState>>` indicating intermediate rollback progress (`Advance(..., ProcessStatus.Compensating, effects)`) or failure (`Fail(state, reason)`).

### 4. Exceptions & Failure Contracts
Expected rollback failures should return `ProcessTransitionResult<TState>.Fail(state, reason)`. Both returned `Fail` results and unhandled exceptions thrown by `CompensateAsync` transition the persisted saga cleanly to `ProcessStatus.Failed` with `FailureReason` captured on `ProcessExecutionResult<TState>`.

### 5. Remarks
Invoked strictly in LIFO order by `ProcessCoordinator<TState>.CompensateAsync` one step at a time, persisting an incremented `Revision` checkpoint after every step (`WIN-07` safety).

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

public sealed record OrderSagaState(string Id) : IProcessState;

public sealed class SimpleCompensator : ICompensationHandler<OrderSagaState>
{
    public ValueTask<ProcessTransitionResult<OrderSagaState>> CompensateAsync(
        OrderSagaState state, CompensationAction action, ProcessContext context) =>
        ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Advance(state, ProcessStatus.Compensating));
}
```

### 7. Advanced Example
```csharp
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

public sealed record RefundData(string TxId, decimal Amount);

[JsonSerializable(typeof(RefundData))]
internal sealed partial class CompJsonCtx : JsonSerializerContext;

public sealed class PaymentCompensator : ICompensationHandler<OrderSagaState>
{
    public ValueTask<ProcessTransitionResult<OrderSagaState>> CompensateAsync(
        OrderSagaState state, CompensationAction action, ProcessContext context)
    {
        if (action.ActionName == "RefundPayment")
        {
            var payload = action.ExtractPayload(CompJsonCtx.Default.RefundData);
            var cmd = ProcessEffect.CreateCommand(payload, "RefundGatewayCommand");
            return ValueTask.FromResult(
                ProcessTransitionResult<OrderSagaState>.Advance(state, ProcessStatus.Compensating, [cmd]));
        }

        return ValueTask.FromResult(
            ProcessTransitionResult<OrderSagaState>.Fail(state, $"Unhandled step: {action.ActionName}"));
    }
}
```

### 8. Best Practices
- Use `action.ExtractPayload(MyJsonContext.Default.MyPayload)` for zero-reflection Native AOT payload extraction.

### 9. Performance Profile
Single `ValueTask` state-machine invocation per recorded compensation step; payload hydration uses cached `JsonTypeInfo<T>`.

### 10. Common Errors
- Neglecting a `default` branch in `switch (action.ActionName)`; unknown steps from older schema versions should return `Fail` explicitly.

### 11. When to Use
Implement on every `ISaga<TState>` requiring reverse rollback orchestration.

### 12. When NOT to Use
Do not invoke `CompensateAsync` directly from host code; always invoke through `ProcessCoordinator<TState>.CompensateAsync`.

---

## `EricksonLopez.Processes.Abstractions.IProcessCorrelation<TEvent>`

### 1. Signature
```csharp
public interface IProcessCorrelation<in TEvent>
{
    ProcessId ExtractProcessId(TEvent @event);
    CorrelationId ExtractCorrelationId(TEvent @event);
    CausationId? ExtractCausationId(TEvent @event) => null;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `@event` | `TEvent` | Contravariant event payload entering `ProcessCoordinator<TState>`. | Must yield deterministic non-empty `ProcessId` and `CorrelationId`. | Required |

### 3. Returns
`ExtractProcessId` returns the primary `ProcessId` used when creating new instances; `ExtractCorrelationId` returns the stable `CorrelationId` used to look up existing instances; `ExtractCausationId` optionally returns causal tracking metadata.

### 4. Exceptions & Failure Contracts
Must not return empty/default `CorrelationId`; invalid event shapes should throw `ArgumentNullException` or `ArgumentException` before persistence lookup.

### 5. Remarks
Default interface implementation of `ExtractCausationId` returns `null` when causal tracking is not provided by the event schema.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

public sealed record OrderCreated(Guid OrderId);

public sealed class OrderCreatedCorrelation : IProcessCorrelation<OrderCreated>
{
    public ProcessId ExtractProcessId(OrderCreated @event) => ProcessId.From(@event.OrderId);
    public CorrelationId ExtractCorrelationId(OrderCreated @event) => CorrelationId.From(@event.OrderId);
}
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

public sealed record MultiTenantOrderEvent(string TenantId, string OrderNo, Guid? CommandId);

public sealed class MultiTenantCorrelation : IProcessCorrelation<MultiTenantOrderEvent>
{
    public ProcessId ExtractProcessId(MultiTenantOrderEvent @event) => ProcessId.NewId();
    public CorrelationId ExtractCorrelationId(MultiTenantOrderEvent @event) =>
        CompositeCorrelationKey.Create(@event.TenantId, @event.OrderNo).ToCorrelationId();
    public CausationId? ExtractCausationId(MultiTenantOrderEvent @event) =>
        @event.CommandId.HasValue ? CausationId.FromGuid(@event.CommandId.Value) : null;
}
```

### 8. Best Practices
- Ensure every event belonging to the same logical workflow extracts the exact same `CorrelationId`, even across different event schemas.

### 9. Performance Profile
Allocation-free when mapping directly from `Guid` (`ProcessId.From`) or pre-formatted strings (`CorrelationId.From`).

### 10. Common Errors
- Returning `ProcessId.NewId()` from `ExtractCorrelationId` on every call; continuation events will never find the persisted instance.

### 11. When to Use
Required parameter for `ProcessCoordinator<TState>.ExecuteAsync`, `StartAsync`, `InitiateAsync`, and `ResumeAsync`.

### 12. When NOT to Use
Do not use `IProcessCorrelation` inside `CompensateAsync`, which routes directly by `ProcessId`.

---

## `EricksonLopez.Processes.Abstractions.CompositeCorrelationKey`

### 1. Signature
```csharp
public readonly record struct CompositeCorrelationKey :
    ISpanFormattable, ISpanParsable<CompositeCorrelationKey>, IUtf8SpanParsable<CompositeCorrelationKey>
{
    public string Value { get; }
    public CompositeCorrelationKey(params string[] parts);
    public static CompositeCorrelationKey Create(params string[] parts);
    public static CompositeCorrelationKey Create<T1, T2>(T1 part1, T2 part2);
    public static CompositeCorrelationKey Create<T1, T2, T3>(T1 part1, T2 part2, T3 part3);
    public static CompositeCorrelationKey Create<T1, T2, T3, T4>(T1 part1, T2 part2, T3 part3, T4 part4);
    public static CompositeCorrelationKey From<T1, T2>(T1 part1, T2 part2);
    public static CompositeCorrelationKey From<T1, T2, T3>(T1 part1, T2 part2, T3 part3);
    public static CompositeCorrelationKey From<T1, T2, T3, T4>(T1 part1, T2 part2, T3 part3, T4 part4);
    public CorrelationId ToCorrelationId();
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `parts` / `part1..part4` | `string[]` / `T1..T4` | Segments defining the composite key (`\` and `:` characters are escaped invertibly). | Non-null, non-whitespace segments (`ArgumentException`); array non-empty. | Required |

### 3. Returns
A `readonly record struct` encapsulating escaped segments (`Value`) and `ToCorrelationId()` yielding a deterministic SHA-256 `CorrelationId`.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` or `ArgumentException` on null/empty segments or empty segment arrays; throws `FormatException` on malformed `Parse` inputs (such as trailing unescaped `\`).

### 5. Remarks
Guarantees framing collision immunity (`["a:b", "c"]` never collides with `["a", "b:c"]`) through backslash escaping and length-prefixed SHA-256 hashing into little-endian `Guid` bytes.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;

var key = CompositeCorrelationKey.Create("TENANT-1", "INV-9001");
CorrelationId corrId = key.ToCorrelationId();
```

### 7. Advanced Example
```csharp
using System.Globalization;
using System.Text;
using EricksonLopez.Processes.Abstractions;

var key = CompositeCorrelationKey.From("tenant:01", 2026, true, "EU\\WEST");
var parsed = CompositeCorrelationKey.Parse(key.ToString(), CultureInfo.InvariantCulture);
var utf8Parsed = CompositeCorrelationKey.Parse(Encoding.UTF8.GetBytes(key.Value), null);
```

### 8. Best Practices
- Prefer typed generic `Create<T1, T2, ...>` or `From<T1, T2, ...>` overloads to avoid manual `.ToString()` formatting at call sites.

### 9. Performance Profile
Stack-friendly `readonly record struct`; `ToCorrelationId()` hashes UTF-8 segment frames via `SHA256.HashData` without regex allocations.

### 10. Common Errors
- Passing non-canonical casing across services (`"us-east"` vs `"US-EAST"`) yields distinct `CorrelationId` hashes.

### 11. When to Use
Use whenever a process instance is correlated by two to four business keys (e.g., `TenantId + DocumentNumber`).

### 12. When NOT to Use
Do not use when a single `Guid` or unique string already identifies the workflow; use `CorrelationId.From(...)` directly.

---

## `EricksonLopez.Processes.Abstractions.ProcessId`

### 1. Signature
```csharp
public readonly record struct ProcessId :
    IComparable<ProcessId>, IComparable, ISpanFormattable, ISpanParsable<ProcessId>, IUtf8SpanParsable<ProcessId>
{
    public Guid Value { get; }
    public ProcessId(Guid value);
    public static ProcessId Empty { get; }
    public static ProcessId NewId();
    public static ProcessId From(Guid value);
    public static ProcessId FromGuid(Guid value);
    public Guid ToGuid();
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `value` | `Guid` | Underlying UUID backing the strong identifier (`ProcessId.Empty` wraps `Guid.Empty`). | `NewId()` produces RFC 9562 UUIDv7. | Required |

### 3. Returns
Value-semantic `ProcessId` struct with zero-allocation `ISpanParsable<ProcessId>`, `IUtf8SpanParsable<ProcessId>`, `ISpanFormattable`, comparison operators, and `implicit`/`explicit` `Guid` conversions.

### 4. Exceptions & Failure Contracts
`Parse` throws `FormatException` for invalid UUID strings/spans; `TryParse` returns `false` without throwing.

### 5. Remarks
`NewId()` generates sequential UUIDv7 identifiers (`Guid.CreateVersion7()`) minimizing B-tree page splits in PostgreSQL/SQL Server clustered/unique indexes.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;

var id = ProcessId.NewId();
Guid raw = id;
var roundTrip = ProcessId.From(raw);
```

### 7. Advanced Example
```csharp
using System;
using System.Text;
using EricksonLopez.Processes.Abstractions;

var id = ProcessId.NewId();
Span<char> charBuf = stackalloc char[36];
id.TryFormat(charBuf, out int written, default, null);
var parsedUtf8 = ProcessId.Parse(Encoding.UTF8.GetBytes(charBuf[..written]));
```

### 8. Best Practices
- Always prefer `ProcessId.NewId()` over `Guid.NewGuid()` for database locality.

### 9. Performance Profile
`16 bytes` stack value type passed in registers with `0 B` heap allocation on creation or span formatting.

### 10. Common Errors
- Storing `ProcessId.Empty` intentionally for active workflow instances.

### 11. When to Use
Canonical primary key for every `ProcessInstance<TState>` and `IProcessStore<TState>` lookup.

### 12. When NOT to Use
Do not substitute `ProcessId` for business correlation keys; use `CorrelationId` when correlating external events.

---

## `EricksonLopez.Processes.Abstractions.ProcessInstance<TState>`

### 1. Signature
```csharp
public sealed record ProcessInstance<TState>
    where TState : notnull
{
    public ProcessId Id { get; init; }
    public ProcessType Type { get; init; }
    public ProcessVersion Version { get; init; }
    public ProcessStatus Status { get; init; }
    public Revision Revision { get; init; }
    public CorrelationId CorrelationId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public TState State { get; init; }
    public IReadOnlyList<CompensationStep> RecordedCompensations { get; init; }

    public static ProcessInstance<TState> Create(
        ProcessId id, ProcessType type, ProcessVersion version,
        CorrelationId correlationId, TState initialState, DateTimeOffset now);

    public ProcessInstance<TState> Advance(
        TState newState, ProcessStatus newStatus, DateTimeOffset now,
        IEnumerable<CompensationStep>? additionalCompensations = null,
        int maxCompensations = 100);

    public static bool IsValidTransition(ProcessStatus current, ProcessStatus next);

    public ProcessInstance<TState> AdvanceCompensation(
        TState newState, ProcessStatus newStatus, DateTimeOffset now,
        CompensationStep? updatedStep = null);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `id` | `ProcessId` | Unique identifier for the instance. | Non-empty for persisted workflows. | Required |
| `type` / `version` | `ProcessType` / `ProcessVersion` | Definition type and schema version. | Valid non-empty `ProcessType` and `ProcessVersion >= 1`. | Required |
| `correlationId` | `CorrelationId` | Business correlation token. | Unique per active logical workflow. | Required |
| `initialState` / `newState` | `TState` | Domain state snapshot. | Non-null (`ArgumentNullException`). | Required |
| `now` | `DateTimeOffset` | Deterministic UTC timestamp from `TimeProvider`. | Recorded as `CreatedAt` / `UpdatedAt` / `CompletedAt`. | Required |

### 3. Returns
Immutable `ProcessInstance<TState>` snapshot with updated `Revision` (`+1` per transition), `UpdatedAt`, `CompletedAt` (populated on terminal states), and bounded `RecordedCompensations`.

### 4. Exceptions & Failure Contracts
`Advance` and `AdvanceCompensation` enforce finite state machine rules and compensation caps (`maxCompensations`), throwing `InvalidProcessTransitionException` on terminal immutability violations (such as leaving `Completed`, `Compensated`, or `Failed`).

### 5. Remarks
Aggregate root envelope persisted by all `IProcessStore<TState>` adapters. `Revision.Initial` (`1`) marks newly created instances prior to their first persisted mutation.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

var instance = ProcessInstance<FlowState>.Create(
    ProcessId.NewId(), ProcessType.From("flow"), ProcessVersion.Initial,
    CorrelationId.NewId(), new FlowState(1), DateTimeOffset.UtcNow);
var next = instance.Advance(new FlowState(2), ProcessStatus.Completed, DateTimeOffset.UtcNow);

public sealed record FlowState(int Step) : IProcessState;
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

bool canComplete = ProcessInstance<FlowState>.IsValidTransition(ProcessStatus.Running, ProcessStatus.Completed);
bool canReopen = ProcessInstance<FlowState>.IsValidTransition(ProcessStatus.Completed, ProcessStatus.Running);
```

### 8. Best Practices
- Inspect `IsValidTransition` in custom `IProcessStore<TState>` adapters if extra persistence guards are desired.

### 9. Performance Profile
Single immutable record copy per transition; compensation lists stay bounded by `maxCompensations`.

### 10. Common Errors
- Trying to mutate `instance.Advance(...)` on an instance already in `Completed`, `Compensated`, or `Failed`.

### 11. When to Use
Direct inspection of returned `ProcessExecutionResult<TState>.Instance`, or constructing fixtures in custom `IProcessStore<TState>` implementations.

### 12. When NOT to Use
Application handlers should return `ProcessTransitionResult<TState>`, not manually construct `ProcessInstance<TState>` instances.

---

## `EricksonLopez.Processes.Abstractions.ProcessTransitionResult<TState>`

### 1. Signature
```csharp
public sealed record ProcessTransitionResult<TState>
    where TState : notnull
{
    public static ProcessTransitionResult<TState> Advance(
        TState state, ProcessStatus status = ProcessStatus.Running,
        IEnumerable<ProcessEffect>? effects = null,
        IEnumerable<CompensationStep>? recordedCompensations = null);

    public static ProcessTransitionResult<TState> Complete(
        TState state, IEnumerable<ProcessEffect>? effects = null,
        IEnumerable<CompensationStep>? recordedCompensations = null);

    public static ProcessTransitionResult<TState> Suspend(
        TState state, IEnumerable<ProcessEffect>? effects = null);

    public static ProcessTransitionResult<TState> Compensate(
        TState state, IEnumerable<CompensationAction>? compensationActions = null);

    public static ProcessTransitionResult<TState> Compensated(
        TState state, IEnumerable<ProcessEffect>? effects = null);

    public static ProcessTransitionResult<TState> Fail(
        TState state, string reason, IEnumerable<ProcessEffect>? effects = null);

    public static ProcessTransitionResult<TState> Unchanged(
        TState state, ProcessStatus currentStatus = ProcessStatus.Running);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `state` | `TState` | Resulting domain state. | Non-null (`TState : notnull`). | Required |
| `status` / `currentStatus` | `ProcessStatus` | Target workflow status. | Must satisfy `ProcessInstance<TState>.IsValidTransition`. | `ProcessStatus.Running` |
| `effects` | `IEnumerable<ProcessEffect>?` | Optional outbound side-effect intents. | Materialized safely; empty singleton when `null`. | `null` |
| `recordedCompensations` | `IEnumerable<CompensationStep>?` | Forward compensation steps pushed onto the LIFO stack. | Appended in execution order. | `null` |
| `reason` | `string` | Failure reason recorded when calling `Fail`. | Non-null, non-whitespace (`ArgumentException`). | Required |

### 3. Returns
Immutable transition outcome consumed by `ProcessCoordinator<TState>`.

### 4. Exceptions & Failure Contracts
`Fail` throws `ArgumentException` if `reason` is null or whitespace.

### 5. Remarks
Enforces clean separation between pure state calculation inside `HandleAsync` and durable persistence / effect dispatch outside the transaction loop.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;

var completed = ProcessTransitionResult<string>.Complete("ok");
var suspended = ProcessTransitionResult<string>.Suspend("waiting");
var failed = ProcessTransitionResult<string>.Fail("err", "Validation rejected");
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

var step = CompensationStep.Create("ReleaseSeat", "SEAT-12A", DateTimeOffset.UtcNow);
var eff = ProcessEffect.CreateCommand("IssueTicket", "IssueTicketCommand");
var res = ProcessTransitionResult<string>.Advance("reserved", ProcessStatus.Running, [eff], [step]);
```

### 8. Best Practices
- Prefer `Complete`, `Suspend`, `Compensate`, `Fail`, and `Unchanged` factories over the raw constructor for readability and invariant guarantees.

### 9. Performance Profile
Zero collection allocation when `effects` and `recordedCompensations` are omitted (reuses static empty singletons).

### 10. Common Errors
- Passing `compensationSteps:` instead of `recordedCompensations:` on `Advance(...)`.

### 11. When to Use
Every return path from `IProcessHandler<TState, TEvent>.HandleAsync` and `ICompensationHandler<TState>.CompensateAsync`.

### 12. When NOT to Use
Do not return `ProcessTransitionResult<TState>` from outer application controllers; inspect `ProcessExecutionResult<TState>` instead.

---

## `EricksonLopez.Processes.Abstractions.ProcessExecutionResult<TState>`

### 1. Signature
```csharp
public sealed record ProcessExecutionResult<TState>
    where TState : notnull
{
    public ProcessInstance<TState> Instance { get; init; }
    public IReadOnlyList<ProcessEffect> Effects { get; init; }
    public ProcessSaveResult SaveResult { get; init; }
    public IReadOnlyList<CompensationStep> RecordedCompensations { get; init; }
    public string? FailureReason { get; init; }
    public bool IsPersisted { get; }
    public bool IsSuccess { get; }
    public bool IsBusinessFailure { get; }
    public bool IsConcurrencyConflict { get; }
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `TState` | `notnull` | Domain state type. | `where TState : notnull`. | Required |

### 3. Returns
Outcome envelope returned by `IProcessCoordinator<TState>` operations.

### 4. Exceptions & Failure Contracts
Separates storage durability (`IsPersisted = SaveResult == ProcessSaveResult.Success`) from domain failure (`IsBusinessFailure = IsPersisted && Instance.Status == ProcessStatus.Failed`, `IsSuccess = IsPersisted && Instance.Status != ProcessStatus.Failed`).

### 5. Remarks
When `CompensateAsync` encounters a business failure (`Fail`) or an unhandled exception in a compensation step, the coordinator persists `ProcessStatus.Failed` and returns `ProcessExecutionResult<TState>` (`IsPersisted == true`, `IsBusinessFailure == true`) rather than throwing, preserving full auditability.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

void Inspect(ProcessExecutionResult<string> result)
{
    if (result.IsSuccess)
        Console.WriteLine($"Persisted Rev={result.Instance.Revision}, Effects={result.Effects.Count}");
    else if (result.IsBusinessFailure)
        Console.WriteLine($"Domain failure: {result.FailureReason}");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Abstractions;

void GuardAndRoute(ProcessExecutionResult<string> result)
{
    if (result.IsPersisted && result.IsBusinessFailure)
    {
        throw new CompensationFailedException(
            result.Instance.Id, "SagaStep", result.FailureReason ?? "Failed", null);
    }
}
```

### 8. Best Practices
- Always check `result.IsSuccess` or `result.IsPersisted` before dispatching `result.Effects`.

### 9. Performance Profile
Single immutable record allocation per coordinator execution.

### 10. Common Errors
- Assuming `IsPersisted == true` always implies `Instance.Status != Failed`; check `IsSuccess` vs `IsBusinessFailure` explicitly.

### 11. When to Use
Returned by every `IProcessCoordinator<TState>` method.

### 12. When NOT to Use
Never serialize `ProcessExecutionResult<TState>` as durable state; persist `ProcessInstance<TState>` via `IProcessStore<TState>`.

---

## `EricksonLopez.Processes.Abstractions.ProcessEffect`

### 1. Signature
```csharp
public abstract record ProcessEffect
{
    public sealed record Command(object CommandPayload, string? CommandType = null) : ProcessEffect
    {
        public T GetPayload<T>();
        public bool TryGetPayload<T>(out T? payload);
    }
    public sealed record Event(object EventPayload, string? EventType = null) : ProcessEffect
    {
        public T GetPayload<T>();
        public bool TryGetPayload<T>(out T? payload);
    }
    public sealed record ScheduleTimeout(TimeSpan Delay, object TimeoutTrigger, string? TriggerType = null) : ProcessEffect
    {
        public T GetTrigger<T>();
        public bool TryGetTrigger<T>(out T? trigger);
    }
    public sealed record Compensation(CompensationAction Action) : ProcessEffect;

    public static Command CreateCommand<T>(T payload, string? commandType = null) where T : notnull;
    public static Event CreateEvent<T>(T payload, string? eventType = null) where T : notnull;
    public static ScheduleTimeout CreateTimeout<T>(TimeSpan delay, T trigger, string? triggerType = null) where T : notnull;
    public static Compensation CreateCompensation(CompensationAction action);
    public static Compensation CreateCompensation<T>(string stepName, T payload) where T : notnull;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `payload` / `trigger` | `T : notnull` | Command, event, timeout trigger, or compensation data payload. | Non-null (`ArgumentNullException`). | Required |
| `delay` | `TimeSpan` | Scheduling delay for `ScheduleTimeout`. | Must be `>= TimeSpan.Zero`. | Required |

### 3. Returns
Closed discriminated union record (`Command`, `Event`, `ScheduleTimeout`, `Compensation`).

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` if payload/trigger/action is null; `GetPayload<T>()` throws `InvalidCastException` on type mismatch (`TryGetPayload<T>` returns `false` cleanly).

### 5. Remarks
Side-effect intents allow coordinators to remain 100% pure and transport-agnostic. Dispatchers (`OutboxProcessDispatcher`, `MediatorProcessDispatcher`, `EventProcessDispatcher`) switch exhaustively over these subtypes.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

var cmd = ProcessEffect.CreateCommand("ShipOrder", "ShipOrderCommand");
var evt = ProcessEffect.CreateEvent("OrderShipped", "OrderShippedEvent");
var timeout = ProcessEffect.CreateTimeout(TimeSpan.FromHours(1), "OrderTimeout");
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

void HandleEffect(ProcessEffect effect)
{
    if (effect is ProcessEffect.Command cmd && cmd.TryGetPayload<string>(out var name))
        Console.WriteLine($"Command={name}");
    else if (effect is ProcessEffect.ScheduleTimeout t && t.TryGetTrigger<string>(out var trg))
        Console.WriteLine($"Timeout in {t.Delay}: {trg}");
}
```

### 8. Best Practices
- Always pass an explicit symbolic `commandType` / `eventType` / `triggerType` string for clean telemetry and outbox routing headers.

### 9. Performance Profile
Single record allocation per emitted intent.

### 10. Common Errors
- Expecting `ProcessCoordinator<TState>` to automatically run emitted `ProcessEffect` items; you must invoke a dispatcher after saving.

### 11. When to Use
Use to decouple domain transition handlers from messaging buses, outboxes, mediators, and timers.

### 12. When NOT to Use
Do not store `ProcessEffect` inside `IProcessState`; effects are transient execution intents returned immediately to the caller.

---

## `EricksonLopez.Processes.Abstractions.CompensationStep`

### 1. Signature
```csharp
public sealed record CompensationStep
{
    public string StepName { get; init; }
    public object Payload { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public string? FailureReason { get; init; }
    public DateTimeOffset? FailedAt { get; init; }
    public bool HasFailed { get; }

    public CompensationStep WithFailure(string failureReason, DateTimeOffset failedAt);
    public static CompensationStep Create<TPayload>(string stepName, TPayload payload, DateTimeOffset recordedAt) where TPayload : notnull;
    public static CompensationStep Create<TPayload>(string stepName, TPayload payload, DateTimeOffset recordedAt, string failureReason, DateTimeOffset failedAt) where TPayload : notnull;
    public T ExtractPayload<T>();
    public T ExtractPayload<T>(JsonTypeInfo<T> jsonTypeInfo);
    public bool TryExtractPayload<T>(out T? payload);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `stepName` | `string` | Identifier matched in `ICompensationHandler<TState>.CompensateAsync`. | Non-null, non-whitespace (`ArgumentException`). | Required |
| `payload` | `TPayload : notnull` | Strongly typed compensation rollback data. | Non-null (`ArgumentNullException`); serializable via `JsonTypeInfo<TPayload>`. | Required |
| `recordedAt` | `DateTimeOffset` | UTC timestamp when forward step completed. | Typically sourced from `ProcessContext.Now`. | Required |

### 3. Returns
Durable milestone record persisted inside `ProcessInstance<TState>.RecordedCompensations`.

### 4. Exceptions & Failure Contracts
`ExtractPayload<T>()` throws `InvalidOperationException` / `InvalidCastException` if payload cannot convert to `T`.

### 5. Remarks
When persisted to SQL stores as `JsonElement` via `CompensationStepJsonSerializer`, calling `ExtractPayload<T>(JsonTypeInfo<T>)` performs trim-safe, Native AOT-compatible deserialization without runtime reflection.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

var step = CompensationStep.Create("ReleaseInventory", new ReleaseInventory("SKU-1", 5), DateTimeOffset.UtcNow);
var failed = step.WithFailure("Warehouse offline", DateTimeOffset.UtcNow);

public sealed record ReleaseInventory(string Sku, int Qty);
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;

var step = CompensationStep.Create("ReleaseInventory", new ReleaseInventory("SKU-1", 5), DateTimeOffset.UtcNow);
if (step.TryExtractPayload<ReleaseInventory>(out var payload))
    Console.WriteLine($"Releasing {payload?.Qty} of {payload?.Sku}");
```

### 8. Best Practices
- Record `CompensationStep` in exact execution order during `Advance`; the coordinator pops them in strict LIFO order.

### 9. Performance Profile
Zero reflection when hydrated with an explicit `JsonTypeInfo<T>` or pre-registered `JsonSerializerContext` options.

### 10. Common Errors
- Recording large entity aggregates instead of minimal rollback IDs/amounts inflates persisted JSON rows.

### 11. When to Use
Every reversible forward action inside an `ISaga<TState>`.

### 12. When NOT to Use
Do not store `CompensationStep` for read-only validations that require no rollback.

---

## `EricksonLopez.Processes.Abstractions.CompensationStepJsonSerializer`

### 1. Signature
```csharp
public static class CompensationStepJsonSerializer
{
    public static void RegisterPayloadTypeInfo<TPayload>(JsonTypeInfo<TPayload> jsonTypeInfo);
    public static void RegisterSerializerOptions(JsonSerializerOptions options);
    public static bool TryResolveTypeInfo(Type payloadType, out JsonTypeInfo? jsonTypeInfo);
    public static bool TryConvertPayload<T>(object? payload, out T? converted);
    public static string Serialize(IReadOnlyList<CompensationStep>? steps);
    public static IReadOnlyList<CompensationStep> Deserialize(string? json);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `jsonTypeInfo` | `JsonTypeInfo<TPayload>` | Source-generated type metadata registered for Native AOT payload serialization/deserialization. | Non-null (`ArgumentNullException`). | Required |
| `options` | `JsonSerializerOptions` | AOT options carrying a `TypeInfoResolver` such as `JsonSerializerContext`. | Non-null (`ArgumentNullException`); `MaxPayloadDepth = 16`. | Required |
| `steps` / `json` | `IReadOnlyList<CompensationStep>?` / `string?` | Collection of steps or serialized JSON string. | Null/empty JSON returns empty list; `Serialize(null)` returns `"[]"`. | Required |

### 3. Returns
Deterministic JSON string or deserialized `IReadOnlyList<CompensationStep>`.

### 4. Exceptions & Failure Contracts
Rejects circular references and payloads exceeding `MaxPayloadDepth = 16` or invalid JSON payloads cleanly via `JsonException` / `InvalidOperationException`.

### 5. Remarks
Called automatically by all SQL storage adapters (`PostgreSql`, `Sqlite`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`) and automatically populated by `SystemTextJsonProcessStateSerializer<TState>` during construction.

### 6. Basic Example
```csharp
using System;
using System.Text.Json.Serialization;
using EricksonLopez.Processes.Abstractions;

CompensationStepJsonSerializer.RegisterPayloadTypeInfo(StepJsonCtx.Default.CompPayload);
var json = CompensationStepJsonSerializer.Serialize([CompensationStep.Create("StepA", new CompPayload("R1"), DateTimeOffset.UtcNow)]);
var roundTrip = CompensationStepJsonSerializer.Deserialize(json);

public sealed record CompPayload(string Ref);

[JsonSerializable(typeof(CompPayload))]
internal sealed partial class StepJsonCtx : JsonSerializerContext;
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Abstractions;

CompensationStepJsonSerializer.RegisterSerializerOptions(StepJsonCtx.Default.Options);
if (CompensationStepJsonSerializer.TryResolveTypeInfo(typeof(CompPayload), out var info) &&
    CompensationStepJsonSerializer.TryConvertPayload<CompPayload>(new CompPayload("TX"), out var typed))
{
    _ = (info, typed);
}
```

### 8. Best Practices
- Call `RegisterPayloadTypeInfo` or `RegisterSerializerOptions` once during composition root startup if custom `IProcessStateSerializer<TState>` implementations are used instead of `SystemTextJsonProcessStateSerializer<TState>`.

### 9. Performance Profile
Zero reflection in Native AOT builds when `JsonTypeInfo<T>` metadata is registered.

### 10. Common Errors
- Neglecting `[JsonSerializable(typeof(MyPayload))]` on the application `JsonSerializerContext` causes AOT deserialization failures when reading compensation steps back from SQL storage.

### 11. When to Use
Registering payload metadata or implementing custom `IProcessStore<TState>` adapters.

### 12. When NOT to Use
Application code using `SystemTextJsonProcessStateSerializer<TState>` with state-only payloads does not need manual `Serialize`/`Deserialize` calls.

---

## `EricksonLopez.Processes.Abstractions.IProcessStore<TState>`

### 1. Signature
```csharp
public interface IProcessStore<TState>
    where TState : notnull
{
    ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default);
    ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default);
    ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default);
    ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default);
    ValueTask<IAsyncDisposable?> BeginConnectionScopeAsync(CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `id` / `correlationId` | `ProcessId` / `CorrelationId` | Lookup key for loading or checking existence. | Valid identifier. | Required |
| `instance` | `ProcessInstance<TState>` | Instance snapshot whose `Revision` is checked atomically on `SaveAsync`. | Non-null (`ArgumentNullException`). | Required |

### 3. Returns
`GetBy*Async` returns the stored snapshot or `null`; `SaveAsync` returns `ProcessSaveResult` (`Success`, `ConcurrencyConflict`, `NotFound`, `PersistenceError`); `BeginConnectionScopeAsync` returns an optional `IAsyncDisposable` connection lease.

### 4. Exceptions & Failure Contracts
Expected concurrency conflicts MUST return `ProcessSaveResult.ConcurrencyConflict` rather than throwing exceptions so `ProcessCoordinator<TState>` can drive its CAS retry loop cleanly.

### 5. Remarks
Default interface methods preserve backwards compatibility while supporting `GetByCorrelationIdAsync` and single-connection retry scoping (`BeginConnectionScopeAsync`).

### 6. Basic Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

public static async Task UseStoreAsync()
{
    IProcessStore<string> store = new InMemoryProcessStore<string>();
    var inst = ProcessInstance<string>.Create(ProcessId.NewId(), ProcessType.From("demo"), ProcessVersion.Initial, CorrelationId.NewId(), "init", DateTimeOffset.UtcNow);
    var saved = await store.SaveAsync(inst);
    bool exists = await store.ExistsAsync(inst.Id);
}
```

### 7. Advanced Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

public static async Task ScopeReadsAndWritesAsync(IProcessStore<string> store, ProcessId id)
{
    await using var scope = await store.BeginConnectionScopeAsync();
    var existing = await store.GetByIdAsync(id);
    if (existing is not null)
        await store.SaveAsync(existing.Advance("next", ProcessStatus.Running, DateTimeOffset.UtcNow));
}
```

### 8. Best Practices
- Always override `GetByCorrelationIdAsync` and `BeginConnectionScopeAsync` when implementing custom relational stores.

### 9. Performance Profile
`BeginConnectionScopeAsync` reduces pool checkout overhead during multi-attempt OCC retry loops from `2N` opens to `1`.

### 10. Common Errors
- Returning `Success` when `WHERE revision = @expectedRevision` matched `0` rows; breaks linearizability.

### 11. When to Use
Persistence abstraction consumed by `ProcessCoordinator<TState>`.

### 12. When NOT to Use
Do not bypass `IProcessCoordinator<TState>` and call `IProcessStore<TState>.SaveAsync` directly in application endpoints unless bootstrapping administrative tooling.

---

## `EricksonLopez.Processes.ProcessCoordinator<TState>`

### 1. Signature
```csharp
public sealed class ProcessCoordinator<TState> : IProcessCoordinator<TState>
    where TState : notnull
{
    public ProcessCoordinator(
        IProcessStore<TState> store,
        ProcessCoordinatorOptions? options = null,
        TimeProvider? timeProvider = null,
        Func<int, TimeSpan>? backoffStrategy = null);

    public static Func<int, TimeSpan> CreateExponentialBackoffStrategy(TimeSpan initialDelay);
    public static TimeSpan DefaultBackoffStrategy(int attempt);

    public ValueTask<ProcessExecutionResult<TState>> StartAsync<TEvent>(IProcessHandler<TState, TEvent> handler, IProcessCorrelation<TEvent> correlation, TEvent eventMessage, Func<TEvent, TState> initialStateFactory, CancellationToken cancellationToken = default);
    public ValueTask<ProcessExecutionResult<TState>> InitiateAsync<TEvent>(IProcessHandler<TState, TEvent> handler, IProcessCorrelation<TEvent> correlation, TEvent eventMessage, Func<TEvent, TState> initialStateFactory, CancellationToken cancellationToken = default);
    public ValueTask<ProcessExecutionResult<TState>> ResumeAsync<TEvent>(IProcessHandler<TState, TEvent> handler, IProcessCorrelation<TEvent> correlation, TEvent eventMessage, CancellationToken cancellationToken = default);
    public ValueTask<ProcessExecutionResult<TState>> ExecuteAsync<TEvent>(IProcessHandler<TState, TEvent> handler, IProcessCorrelation<TEvent> correlation, TEvent eventMessage, Func<TEvent, TState>? initialStateFactory = null, bool canInitiate = true, CancellationToken cancellationToken = default);
    public ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(ProcessId processId, TSaga saga, CancellationToken cancellationToken = default) where TSaga : IProcess<TState>, ICompensationHandler<TState>;
    public ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(ProcessId processId, TSaga saga, Func<ProcessInstance<TState>, IReadOnlyList<ProcessEffect>, CancellationToken, ValueTask>? onStepCompensated, CancellationToken cancellationToken = default) where TSaga : IProcess<TState>, ICompensationHandler<TState>;
    public ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(ProcessId processId, IReadOnlyList<CompensationStep> recordedSteps, TSaga saga, CancellationToken cancellationToken = default) where TSaga : IProcess<TState>, ICompensationHandler<TState>;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `store` | `IProcessStore<TState>` | Durable process instance store. | Non-null (`ArgumentNullException`). | Required |
| `options` | `ProcessCoordinatorOptions?` | Configures `MaxConcurrencyRetries`, `InitialBackoffDelay`, `MaxCompensations`. | Falls back to default `ProcessCoordinatorOptions` when `null`. | `null` |
| `timeProvider` | `TimeProvider?` | Deterministic clock. | Falls back to `TimeProvider.System` when `null`. | `null` |
| `backoffStrategy` | `Func<int, TimeSpan>?` | Optional delay policy. | Defaults to jittered exponential backoff from `InitialBackoffDelay`. | `null` |

### 3. Returns
`ProcessExecutionResult<TState>` summarizing persisted state, emitted `ProcessEffect` items, and business outcome.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` for null contracts, `ProcessNotFoundException` when resuming/compensating an absent process (`canInitiate: false`), `ConcurrencyConflictException` when OCC retries exceed `MaxConcurrencyRetries`, `InvalidProcessTransitionException` on FSM violations, and `InvalidOperationException` on unexpected `PersistenceError`. Business failures via `.Fail(...)` do not throw.

### 5. Remarks
Wraps every load-evaluate-save cycle inside `IProcessStore<TState>.BeginConnectionScopeAsync` and emits OpenTelemetry metrics/spans via `ProcessDiagnostics`.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Testing;

var store = new InMemoryProcessStore<string>();
var coordinator = new ProcessCoordinator<string>(store);
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Testing;

var options = new ProcessCoordinatorOptions
{
    MaxConcurrencyRetries = 8,
    InitialBackoffDelay = TimeSpan.FromMilliseconds(25),
    MaxCompensations = 50
};
var coordinator = new ProcessCoordinator<string>(
    new InMemoryProcessStore<string>(),
    options,
    TimeProvider.System,
    ProcessCoordinator<string>.CreateExponentialBackoffStrategy(TimeSpan.FromMilliseconds(20)));
```

### 8. Best Practices
- Prefer explicit `StartAsync` / `ResumeAsync` when initiation vs continuation semantics are fixed at the call site.
- Supply the `onStepCompensated` checkpoint callback in `CompensateAsync` when dispatching each rollback effect to durable transport immediately per step (`WIN-07`).

### 9. Performance Profile
Lock-free CAS execution with jittered backoff (`RandomNumberGenerator`); zero allocations on happy path except state/result records.

### 10. Common Errors
- Passing `canInitiate: true` for continuation events creates split-brain duplicate instances if the initiating message has not settled yet.

### 11. When to Use
Always use `ProcessCoordinator<TState>` (via `IProcessCoordinator<TState>`) to drive forward transitions and LIFO saga compensation.

### 12. When NOT to Use
Do not register `ProcessCoordinator<TState>` as a singleton if its injected `IProcessStore<TState>` is scoped; `AddProcessCoordinator<TState>` registers it as transient cleanly.

---

## `EricksonLopez.Processes.ProcessCoordinatorOptions`

### 1. Signature
```csharp
public sealed class ProcessCoordinatorOptions
{
    public int MaxConcurrencyRetries { get; set; } = 3;
    public TimeSpan InitialBackoffDelay { get; set; } = TimeSpan.FromMilliseconds(50);
    public int MaxCompensations { get; set; } = 100;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `MaxConcurrencyRetries` | `int` | Retry cap beyond the first attempt. | Must be `>= 0` (`ArgumentOutOfRangeException`). | `3` |
| `InitialBackoffDelay` | `TimeSpan` | Base retry delay before exponential growth and jitter. | Must be `> TimeSpan.Zero` (`ArgumentOutOfRangeException`). | `50ms` |
| `MaxCompensations` | `int` | Maximum compensation stack depth. | Must be `>= 1` (`ArgumentOutOfRangeException`). | `100` |

### 3. Returns
Configured options instance.

### 4. Exceptions & Failure Contracts
Property setters validate bounds eagerly and throw `ArgumentOutOfRangeException` on invalid values.

### 5. Remarks
Used both directly via `ProcessCoordinator<TState>` constructor and via `services.AddProcessCoordinator<TState>(opts => ...)`.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes;

var opts = new ProcessCoordinatorOptions { MaxConcurrencyRetries = 5 };
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes;

var opts = new ProcessCoordinatorOptions
{
    MaxConcurrencyRetries = 10,
    InitialBackoffDelay = TimeSpan.FromMilliseconds(15),
    MaxCompensations = 25
};
```

### 8. Best Practices
- Keep `InitialBackoffDelay` between `10 ms` and `100 ms` under contention so exponential growth with jitter resolves collisions quickly.

### 9. Performance Profile
Single configuration POCO allocated once during setup.

### 10. Common Errors
- Setting `InitialBackoffDelay = TimeSpan.Zero` throws `ArgumentOutOfRangeException` immediately.

### 11. When to Use
Tuning retry budgets and safety caps for `ProcessCoordinator<TState>`.

### 12. When NOT to Use
Do not use `ProcessCoordinatorOptions` for database connection timeouts; configure those on storage options / connection strings.

---

## `EricksonLopez.Processes.ProcessDefinitionBuilder<TState>`

### 1. Signature
```csharp
public sealed class ProcessDefinitionBuilder<TState>
    where TState : notnull
{
    public ProcessDefinitionBuilder(ProcessType type, ProcessVersion version);
    public ProcessDefinitionBuilder<TState> AddTransition(ProcessStatus from, ProcessStatus to, string? stepName = null);
    public void ValidateGraph();
    public ProcessDefinition<TState> Build();
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `type` / `version` | `ProcessType` / `ProcessVersion` | Definition metadata. | Valid non-empty `ProcessType` and `ProcessVersion >= 1`. | Required |
| `from` / `to` | `ProcessStatus` | Directed FSM edge statuses. | Must obey `ProcessInstance<TState>.IsValidTransition`. | Required |
| `stepName` | `string?` | Optional symbolic transition step label. | Used for diagnostic graph output when supplied. | `null` |

### 3. Returns
`AddTransition` returns the builder for chaining; `Build()` validates and returns an immutable `ProcessDefinition<TState>`.

### 4. Exceptions & Failure Contracts
`ValidateGraph()` / `Build()` throw `InvalidOperationException` if the transition graph is empty, disconnects `Initialized`, contains unreachable states, or contains non-terminal dead ends that cannot reach `Completed`, `Compensated`, or `Failed`.

### 5. Remarks
Complements compile-time `ProcessTransitionAnalyzer` diagnostics with runtime BFS verification across both forward reachability and terminal reachability.

### 6. Basic Example
```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

var def = new ProcessDefinitionBuilder<string>(ProcessType.From("order"), ProcessVersion.Initial)
    .AddTransition(ProcessStatus.Initialized, ProcessStatus.Completed, "CompleteImmediately")
    .Build();
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

var builder = new ProcessDefinitionBuilder<string>(ProcessType.From("kyc"), ProcessVersion.Initial)
    .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "StartKyc")
    .AddTransition(ProcessStatus.Running, ProcessStatus.Suspended, "ManualHold")
    .AddTransition(ProcessStatus.Suspended, ProcessStatus.Running, "ApproveManual")
    .AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "ApproveKyc")
    .AddTransition(ProcessStatus.Running, ProcessStatus.Failed, "RejectKyc");

builder.ValidateGraph();
var validated = builder.Build();
```

### 8. Best Practices
- Invoke `Build()` in startup initialization or architecture unit tests to fail fast on broken FSM definitions.

### 9. Performance Profile
O(V + E) breadth-first traversal over <= 7 enum statuses; executed once at startup.

### 10. Common Errors
- Adding transitions from `Completed` -> `Running`; `ProcessInstance.IsValidTransition` blocks terminal mutations at runtime.

### 11. When to Use
Validating multi-branch workflow topologies programmatically at startup.

### 12. When NOT to Use
Do not call `ValidateGraph()` inside hot message-handling loops.

---

## `EricksonLopez.Processes.ProcessStateMigrationPipeline`

### 1. Signature
```csharp
public static class ProcessStateMigrationPipeline
{
    public static ProcessStateMigrationPipelineBuilder<TInitialState> Create<TInitialState>(ProcessVersion initialVersion)
        where TInitialState : notnull;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `initialVersion` | `ProcessVersion` | Starting schema version. | Must be `>= 1`; subsequent `AddStep` versions must increase strictly monotonically. | Required |

### 3. Returns
Fluent `ProcessStateMigrationPipelineBuilder<TInitialState>` supporting `.AddStep(IProcessStateMigrator<TCurrent, TNext>)`, `.AddStep(ProcessVersion, Func<TCurrent, TNext>)`, and `.Build<TFrom>()`.

### 4. Exceptions & Failure Contracts
Throws `ArgumentException` when any `AddStep` target version is less than or equal to the current pipeline version, or when `TFrom` mismatch occurs in `Build<TFrom>()`.

### 5. Remarks
Enforces strict monotonic schema progression (`v1 -> v2 -> v3`) without runtime reflection.

### 6. Basic Example
```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

var migrator = ProcessStateMigrationPipeline
    .Create<int>(ProcessVersion.From(1))
    .AddStep(ProcessVersion.From(2), v => v.ToString())
    .Build<int>();
string upgraded = migrator.Migrate(42);
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

var pipeline = ProcessStateMigrationPipeline
    .Create<S1>(ProcessVersion.From(1))
    .AddStep(new S1ToS2())
    .AddStep(ProcessVersion.From(3), s2 => new S3(s2.Id, s2.Currency, 0m))
    .Build<S1>();

public sealed record S1(string Id);
public sealed record S2(string Id, string Currency);
public sealed record S3(string Id, string Currency, decimal Tax);

public sealed class S1ToS2 : IProcessStateMigrator<S1, S2>
{
    public ProcessVersion FromVersion => ProcessVersion.From(1);
    public ProcessVersion ToVersion => ProcessVersion.From(2);
    public S2 Migrate(S1 oldState) => new(oldState.Id, "USD");
}
```

### 8. Best Practices
- Build the composed `IProcessStateMigrator<TFrom, TCurrent>` once as a singleton and reuse across deserialized legacy instances.

### 9. Performance Profile
Zero reflection; compiles to a direct nested `Func<TFrom, TTo>` invocation chain (`ComposedProcessStateMigrator`).

### 10. Common Errors
- Omitting the generic parameter on `.Build<TInitial>()` (`Build()` without `<TFrom>` does not exist).

### 11. When to Use
Upgrading active long-running process states across major schema releases without downtime.

### 12. When NOT to Use
Do not use for cosmetic JSON property formatting; handle additive defaults in constructors instead.

---

## `EricksonLopez.Processes.ProcessDiagnostics`

### 1. Signature
```csharp
public static partial class ProcessDiagnostics
{
    public const string SourceName = "EricksonLopez.Processes";
    public const string InstrumentationVersion = "3.0.0";
    public static readonly ActivitySource ActivitySource;
    public static readonly Meter Meter;

    public static void RecordProcessStarted(string processType, int version);
    public static void RecordProcessCompleted(string processType, int version);
    public static void RecordProcessFailed(string processType, int version, string? reason);
    public static void RecordProcessFailed(string processType, int version, ProcessFailureCategory category);
    public static ProcessFailureCategory ClassifyFailureReason(string? reason);
    public static string ScrubSensitiveData(string? input);
    public static void RecordProcessCompensated(string processType, int version);
    public static void RecordConcurrencyConflict(string processType, int version);
    public static void RecordTransitionDuration(string processType, double durationMs);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `processType` | `string` | Logical process name tag. | Non-null; emits bounded telemetry tag. | Required |
| `version` | `int` | Numeric process version tag. | Positive integer matching `ProcessVersion.Value`. | Required |
| `reason` / `category` | `string?` / `ProcessFailureCategory` | Raw failure detail (auto-classified) or bounded enum category. | `ClassifyFailureReason` maps raw text to 8 bounded enum categories. | Required |
| `durationMs` | `double` | Transition duration in milliseconds recorded in histogram. | Recorded on `processes.transition.duration`. | Required |

### 3. Returns
`ClassifyFailureReason` returns one of 8 bounded `ProcessFailureCategory` values; `ScrubSensitiveData` returns a redacted string; `Record*` methods return `void`.

### 4. Exceptions & Failure Contracts
Never throws on null/empty diagnostic strings; `ScrubSensitiveData(null)` returns `string.Empty`.

### 5. Remarks
Uses source-generated regexes (`[GeneratedRegex]`) for Native AOT-compatible scrubbing of passwords, tokens, API keys, and secrets. Emits instruments `processes.started`, `processes.completed`, `processes.failed`, `processes.compensated`, `processes.concurrency_conflicts`, and `processes.transition.duration`.

### 6. Basic Example
```csharp
using EricksonLopez.Processes;

ProcessDiagnostics.RecordProcessStarted("order.flow", 1);
ProcessDiagnostics.RecordTransitionDuration("order.flow", 1.85);
ProcessDiagnostics.RecordProcessCompleted("order.flow", 1);
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes;

string sanitized = ProcessDiagnostics.ScrubSensitiveData("Timeout connecting with password=secret;token=abc");
ProcessFailureCategory category = ProcessDiagnostics.ClassifyFailureReason("PostgreSQL timeout exceeded");
ProcessDiagnostics.RecordProcessFailed("order.flow", 1, category);
Console.WriteLine($"{category}: {sanitized}");
```

### 8. Best Practices
- Register `ProcessDiagnostics.SourceName` with `.AddSource(...)` and `.AddMeter(...)` in OpenTelemetry setups.

### 9. Performance Profile
`ActivitySource.HasListeners()` short-circuits span creation and tag allocation when no listener is attached; regexes compile statically via `[GeneratedRegex]`.

### 10. Common Errors
- Passing raw exception messages into custom metric dimensions instead of `ClassifyFailureReason`, creating high-cardinality time series.

### 11. When to Use
Subscribing OpenTelemetry collectors or emitting sanitized process metrics from custom stores/dispatchers.

### 12. When NOT to Use
Do not use `ScrubSensitiveData` as a substitute for cryptographic key protection in transit/at rest; it is telemetry hygiene.

---

## `EricksonLopez.Processes.DependencyInjection.ServiceCollectionExtensions`

### 1. Signature
```csharp
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddProcesses(this IServiceCollection services);
    public static IServiceCollection AddProcessCoordinator<TState>(
        this IServiceCollection services,
        Action<ProcessCoordinatorOptions>? configureOptions = null)
        where TState : notnull;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `services` | `IServiceCollection` | DI container builder. | Non-null (`ArgumentNullException`). | Required |
| `configureOptions` | `Action<ProcessCoordinatorOptions>?` | Optional callback configuring retry/compensation caps. | Must satisfy `ProcessCoordinatorOptions` bounds if provided. | `null` |

### 3. Returns
`IServiceCollection` for fluent chaining.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` if `services` is null; coordinator resolution throws `InvalidOperationException` if no `IProcessStore<TState>` is registered.

### 5. Remarks
`AddProcesses()` registers `ProcessRegistry`, `IProcessRegistry`, and `TimeProvider.System` as singletons via `TryAddSingleton`. `AddProcessCoordinator<TState>()` registers both `ProcessCoordinator<TState>` and `IProcessCoordinator<TState>` as transient services.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Testing;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddProcesses();
services.AddSingleton<IProcessStore<string>, InMemoryProcessStore<string>>();
services.AddProcessCoordinator<string>();
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Testing;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddProcesses();
services.AddSingleton<IProcessStore<string>, InMemoryProcessStore<string>>();
services.AddProcessCoordinator<string>(opts =>
{
    opts.MaxConcurrencyRetries = 6;
    opts.InitialBackoffDelay = TimeSpan.FromMilliseconds(30);
});
```

### 8. Best Practices
- Call `AddGeneratedProcesses()` alongside `AddProcesses()` to populate `[ProcessDefinition]` / `[SagaDefinition]` metadata into `IProcessRegistry` at startup.

### 9. Performance Profile
Zero assembly scanning; O(1) deterministic `TryAdd*` service registrations.

### 10. Common Errors
- Registering `AddProcessCoordinator<TState>` without registering `IProcessStore<TState>` causes `GetRequiredService<IProcessStore<TState>>()` failure on first resolve.

### 11. When to Use
Every host composition root consuming `EricksonLopez.Processes`.

### 12. When NOT to Use
Not required in pure unit tests instantiating `new ProcessCoordinator<TState>(new InMemoryProcessStore<TState>())` directly.

---

## `EricksonLopez.Processes.SystemTextJson.SystemTextJsonProcessStateSerializer<TState>`

### 1. Signature
```csharp
public sealed class SystemTextJsonProcessStateSerializer<TState> : IProcessStateSerializer<TState>
    where TState : notnull
{
    public const int DefaultMaxPayloadSizeBytes = 65_536;
    public int? MaxPayloadSizeBytes { get; }

    public SystemTextJsonProcessStateSerializer(JsonTypeInfo<TState> jsonTypeInfo);
    public SystemTextJsonProcessStateSerializer(JsonTypeInfo<TState> jsonTypeInfo, int? maxPayloadSizeBytes);
    public byte[] Serialize(TState state);
    public TState Deserialize(ReadOnlySpan<byte> data);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `jsonTypeInfo` | `JsonTypeInfo<TState>` | Source-generated metadata (`MyJsonContext.Default.MyState`). | Non-null (`ArgumentNullException`). | Required |
| `maxPayloadSizeBytes` | `int?` | Maximum byte length (`null` disables limit). | Must be `> 0` when non-null (`ArgumentOutOfRangeException`). | `65_536` |

### 3. Returns
UTF-8 JSON `byte[]` from `Serialize`; deserialized non-null `TState` from `Deserialize`.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` if `jsonTypeInfo` or `state` is null; `InvalidOperationException` when serialized or input payload size exceeds `MaxPayloadSizeBytes` (DoS guard) or JSON deserializes to `null`; `ArgumentOutOfRangeException` if `maxPayloadSizeBytes <= 0`.

### 5. Remarks
Constructor automatically calls `CompensationStepJsonSerializer.RegisterSerializerOptions(jsonTypeInfo.Options)` when `jsonTypeInfo.Options` is non-null, enabling Native AOT compensation step deserialization without manual registration.

### 6. Basic Example
```csharp
using System.Text.Json.Serialization;
using EricksonLopez.Processes.SystemTextJson;

var serializer = new SystemTextJsonProcessStateSerializer<SvcState>(SvcJsonCtx.Default.SvcState);
byte[] bytes = serializer.Serialize(new SvcState("S-1"));
SvcState restored = serializer.Deserialize(bytes);

public sealed record SvcState(string Id);

[JsonSerializable(typeof(SvcState))]
internal sealed partial class SvcJsonCtx : JsonSerializerContext;
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.SystemTextJson;

var unlimited = new SystemTextJsonProcessStateSerializer<SvcState>(SvcJsonCtx.Default.SvcState, maxPayloadSizeBytes: null);
var capped128Kb = new SystemTextJsonProcessStateSerializer<SvcState>(
    SvcJsonCtx.Default.SvcState,
    SystemTextJsonProcessStateSerializer<SvcState>.DefaultMaxPayloadSizeBytes * 2);
```

### 8. Best Practices
- Keep the default 64 KB cap enabled in multi-tenant APIs to bound database row bloat and allocation spikes.

### 9. Performance Profile
Reflection-free, Native AOT-safe source-generated JSON serialization/deserialization over `ReadOnlySpan<byte>`.

### 10. Common Errors
- Using `new JsonSerializerOptions()` without `[JsonSerializable]` context triggers trimming warnings (`IL2026`/`IL3050`). Pass `JsonTypeInfo<TState>` from a `JsonSerializerContext`.

### 11. When to Use
Canonical serializer for all relational storage providers (`PostgreSql`, `Sqlite`, `SqlServer`, `MySql`, `MariaDb`).

### 12. When NOT to Use
Do not disable `MaxPayloadSizeBytes` (`null`) for untrusted user-supplied payloads.

---

## `EricksonLopez.Processes.SystemTextJson.ProcessJsonSerializerOptions`

### 1. Signature
```csharp
public static class ProcessJsonSerializerOptions
{
    public static JsonSerializerOptions Configure(JsonSerializerOptions options);
    public static JsonSerializerOptions Create(IJsonTypeInfoResolver? typeInfoResolver = null);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `options` | `JsonSerializerOptions` | Existing options instance mutated with all 7 strong-ID converters. | Non-null (`ArgumentNullException`); sets `MaxDepth = 64`. | Required |
| `typeInfoResolver` | `IJsonTypeInfoResolver?` | Optional source-generated resolver (e.g., `MyJsonContext.Default`). | Assigned to `TypeInfoResolver` when non-null. | `null` |

### 3. Returns
Configured `JsonSerializerOptions` containing `ProcessIdJsonConverter`, `ProcessTypeJsonConverter`, `ProcessVersionJsonConverter`, `RevisionJsonConverter`, `CorrelationIdJsonConverter`, `CausationIdJsonConverter`, and `MessageIdJsonConverter`, with `MaxDepth = 64`.

### 4. Exceptions & Failure Contracts
`Configure` throws `ArgumentNullException` when `options` is null; individual converters throw `JsonException` on malformed primitives.

### 5. Remarks
Prevents silent duplicate converter additions by checking existing converter types before adding.

### 6. Basic Example
```csharp
using System.Text.Json;
using EricksonLopez.Processes.SystemTextJson;

var opts = ProcessJsonSerializerOptions.Create();
```

### 7. Advanced Example
```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;

var aotOpts = ProcessJsonSerializerOptions.Configure(new JsonSerializerOptions
{
    TypeInfoResolver = ApiDtoCtx.Default,
    WriteIndented = false
});

public sealed record ApiDto(ProcessId Id, CorrelationId CorrId);

[JsonSerializable(typeof(ApiDto))]
internal sealed partial class ApiDtoCtx : JsonSerializerContext;
```

### 8. Best Practices
- Supply your application `JsonSerializerContext` via `Create(MyJsonContext.Default)` for Native AOT endpoints.

### 9. Performance Profile
Zero-reflection when paired with `IJsonTypeInfoResolver`; converters write/read primitive values directly via `Utf8JsonWriter`/`Utf8JsonReader`.

### 10. Common Errors
- Assuming a `ProcessJsonSerializerOptions.Default` property exists; always invoke `Create(...)` or `Configure(...)`.

### 11. When to Use
Serializing DTOs containing strongly typed process identifiers (`ProcessId`, `Revision`, `CorrelationId`, etc.).

### 12. When NOT to Use
Not needed if `TState` only uses primitive BCL types and already uses a dedicated `JsonSerializerContext`.

---

## `EricksonLopez.Processes.Generator.ProcessSourceGenerator`

### 1. Signature
```csharp
// Consumed as Roslyn Incremental Source Generator (EricksonLopez.Processes.Generator)
// Emits in namespace EricksonLopez.Processes.Generated:
public static class GeneratedProcessRegistry
{
    public static void RegisterDiscoveredProcesses(IProcessRegistry registry);
    public static IProcessRegistry CreateRegistry();
}

public static class GeneratedProcessRegistryExtensions
{
    public static IServiceCollection AddGeneratedProcesses(this IServiceCollection services);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `registry` | `IProcessRegistry` | Registry instance populated with discovered `[ProcessDefinition]` and `[SagaDefinition]` classes. | Non-null (`ArgumentNullException`). | Required |
| `services` | `IServiceCollection` | DI container registered with discovered types and `AddProcesses()` core services. | Non-null (`ArgumentNullException`). | Required |

### 3. Returns
`CreateRegistry()` returns an `IProcessRegistry`; `AddGeneratedProcesses()` returns `IServiceCollection`.

### 4. Exceptions & Failure Contracts
Compile-time discovery emits zero runtime exceptions and ignores abstract or open generic classes cleanly.

### 5. Remarks
Scans concrete classes annotated with `[ProcessDefinition(type, version)]` or `[SagaDefinition(type, version)]` across the consuming assembly at compile time, emitting formatted C# with `#nullable enable` and explicit imports—zero runtime `Assembly.GetTypes()`.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Generated;
using Microsoft.Extensions.DependencyInjection;

var registry = GeneratedProcessRegistry.CreateRegistry();
var services = new ServiceCollection();
services.AddGeneratedProcesses();
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Generated;

var customRegistry = new ProcessRegistry();
GeneratedProcessRegistry.RegisterDiscoveredProcesses(customRegistry);
```

### 8. Best Practices
- Wire `EricksonLopez.Processes.Generator` as an analyzer reference (`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`) when consuming via project references.

### 9. Performance Profile
O(1) compile-time constant registration at startup; 0 B assembly-scanning overhead.

### 10. Common Errors
- Leaving `[ProcessDefinition]` missing on new concrete process classes causes `GeneratedProcessRegistry` to omit them; combine with `EricksonLopez.Processes.Analyzers` in CI.

### 11. When to Use
All Native AOT and production hosts requiring deterministic, reflection-free process discovery.

### 12. When NOT to Use
Cannot discover types loaded dynamically from external plugin DLLs at runtime; register plugin processes explicitly via `IProcessRegistry.Register`.

---

## `EricksonLopez.Processes.Analyzers.ProcessTransitionAnalyzer`

### 1. Signature
```csharp
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProcessTransitionAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticIdMissingInitialState = "PROC001";
    public const string DiagnosticIdMissingCompensation = "PROC002";
    public const string DiagnosticIdDeadEndState = "PROC003";
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| Roslyn Compilation | `AnalysisContext` | Executed automatically by compiler/IDE against classes decorated with `[ProcessDefinition]` or `[SagaDefinition]`. | Skips generated code; evaluates `PROC001`–`PROC003`. | Compiler-supplied |

### 3. Returns
Emits compiler diagnostics `PROC001` (Warning: missing `IProcessHandler<,>` / `[ProcessHandler(canInitiate: true)]`), `PROC002` (Info: `[SagaDefinition]` missing `ICompensationHandler<TState>`), and `PROC003` (Warning: non-terminal `Advance`/`Suspend` transitions without any terminal `Complete`/`Fail`/`Compensated` path).

### 4. Exceptions & Failure Contracts
Never throws during Roslyn syntactic/semantic analysis.

### 5. Remarks
Runs concurrently across compilation syntax trees with generated code analysis excluded.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

public sealed record OrderFlowState(string Id) : IProcessState;
public sealed record StartOrderEvent;

[ProcessDefinition("order.flow", 1)]
public sealed class ValidOrderProcess : IProcess<OrderFlowState>, IProcessHandler<OrderFlowState, StartOrderEvent>
{
    public ProcessType Type => ProcessType.From("order.flow");
    public ProcessVersion Version => ProcessVersion.Initial;

    [ProcessHandler(canInitiate: true)]
    public ValueTask<ProcessTransitionResult<OrderFlowState>> HandleAsync(
        OrderFlowState s, StartOrderEvent e, ProcessContext c) =>
        ValueTask.FromResult(ProcessTransitionResult<OrderFlowState>.Complete(s));
}
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Analyzers;

string missingInitId = ProcessTransitionAnalyzer.DiagnosticIdMissingInitialState;
string missingCompId = ProcessTransitionAnalyzer.DiagnosticIdMissingCompensation;
string deadEndId = ProcessTransitionAnalyzer.DiagnosticIdDeadEndState;
```

### 8. Best Practices
- Enable `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` so `PROC001` and `PROC003` fail CI builds automatically.

### 9. Performance Profile
Runs exclusively during compilation/IDE analysis; zero runtime cost.

### 10. Common Errors
- Returning only `.Advance(...)` inside every `HandleAsync` method of a `[ProcessDefinition]` class without a `.Complete(...)` or `.Fail(...)` method triggers `PROC003`.

### 11. When to Use
Automatically active whenever `EricksonLopez.Processes.Analyzers` is referenced.

### 12. When NOT to Use
Do not disable `PROC001`–`PROC003` globally in `src/`; fix incomplete workflow definitions instead.

---

## `EricksonLopez.Processes.Outbox.OutboxProcessDispatcher`

### 1. Signature
```csharp
public sealed class OutboxProcessDispatcher : IProcessOutboxDispatcher
{
    public OutboxProcessDispatcher(IOutbox outbox, TimeProvider? timeProvider = null);
    public ValueTask DispatchEffectsAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, IOutboxTransactionContext? transaction = null, CancellationToken cancellationToken = default);
    public ValueTask DispatchEffectsAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, CorrelationId correlationId, CausationId? causationId, IOutboxTransactionContext? transaction = null, CancellationToken cancellationToken = default);
    public ValueTask DispatchEffectAsync(ProcessEffect effect, ProcessId processId, IOutboxTransactionContext? transaction = null, CancellationToken cancellationToken = default);
    public ValueTask DispatchEffectAsync(ProcessEffect effect, ProcessId processId, CorrelationId correlationId, CausationId? causationId, IOutboxTransactionContext? transaction = null, CancellationToken cancellationToken = default);
    public ValueTask DispatchBatchAsync(IReadOnlyCollection<ProcessEffect> effects, ProcessId processId, IOutboxTransactionContext? transaction = null, CancellationToken cancellationToken = default);
    public ValueTask DispatchBatchAsync(IReadOnlyCollection<ProcessEffect> effects, ProcessId processId, CorrelationId correlationId, CausationId? causationId, IOutboxTransactionContext? transaction = null, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `effects` / `effect` | `IEnumerable<ProcessEffect>` / `ProcessEffect` | Emitted side-effect intents. | Non-null (`ArgumentNullException`). | Required |
| `processId` / `correlationId` / `causationId` | Process identifiers | Propagated into `OutboxMessageMetadata`. | Valid process/correlation identifiers. | Required |
| `transaction` | `IOutboxTransactionContext?` | Active outbox transaction context enforcing atomic persistence. | Must be non-null (`InvalidOperationException` if `null`). | `null` (must supply) |

### 3. Returns
`ValueTask` completed once intents are written to `IOutbox`.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` on null arguments; throws `InvalidOperationException` immediately when `transaction` is `null` (guards against dual-write inconsistencies).

### 5. Remarks
Maps `ProcessEffect.ScheduleTimeout` delays into durable outbox `deliverAt` timestamps (`_timeProvider.GetUtcNow().Add(delay)`), enabling crash-safe long-horizon timers.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Outbox;

async Task FlushAsync(IProcessOutboxDispatcher dispatcher, IOutboxTransactionContext tx, ProcessExecutionResult<string> res)
{
    await dispatcher.DispatchEffectsAsync(res.Effects, res.Instance.Id, tx);
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Outbox;

async Task FlushWithCausationAsync(
    IProcessOutboxDispatcher dispatcher,
    IOutboxTransactionContext tx,
    ProcessExecutionResult<string> res,
    CausationId causationId,
    CancellationToken ct)
{
    await dispatcher.DispatchBatchAsync(
        res.Effects,
        res.Instance.Id,
        res.Instance.CorrelationId,
        causationId,
        tx,
        ct);
}
```

### 8. Best Practices
- Use `DispatchBatchAsync` with shared database transactions (`PostgreSqlProcessStore.BeginTransactionScope`) for atomic outbox persistence.

### 9. Performance Profile
Zero reflection; `DispatchBatchAsync` batches homogeneous payload types with `ReadOnlyMemory<T>` when applicable.

### 10. Common Errors
- Omitting the `transaction` parameter throws `InvalidOperationException` unconditionally.

### 11. When to Use
Cross-service messaging, durable broker publishing, and crash-resilient scheduled timeouts.

### 12. When NOT to Use
Do not use for synchronous in-process CQRS commands; use `MediatorProcessDispatcher`.

---

## `EricksonLopez.Processes.Mediator.MediatorProcessDispatcher`

### 1. Signature
```csharp
public sealed class MediatorProcessDispatcher : IMediatorProcessDispatcher
{
    public MediatorProcessDispatcher(
        IMediator mediator,
        TimeProvider? timeProvider = null,
        MediatorProcessDispatcherOptions? options = null);

    public Action<ProcessId, ProcessEffect, object?>? OnUnrecognizedPayload { get; set; }
    public Action<ProcessId, ProcessEffect.ScheduleTimeout, Exception>? OnBackgroundDispatchError { get; set; }
    public Func<object, object?>? CommandWrapper { get; set; }

    public ValueTask DispatchEffectsAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, CancellationToken cancellationToken = default);
    public ValueTask DispatchEffectAsync(ProcessEffect effect, ProcessId processId, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `mediator` | `IMediator` | Mediator instance dispatching in-process commands and notifications. | Non-null (`ArgumentNullException`). | Required |
| `timeProvider` | `TimeProvider?` | Optional clock controlling delayed timeout scheduling. | Falls back to `TimeProvider.System` when `null`. | `null` |
| `options` | `MediatorProcessDispatcherOptions?` | Decoupled `MapCommand`, `MapNotification`, and `RegisterHandler` mappings. | Falls back to empty mappings when `null`. | `null` |

### 3. Returns
`ValueTask` completed after dispatching synchronous effects and scheduling delayed timers.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` for null mediator/effects; invokes `OnUnrecognizedPayload` when an effect cannot adapt to `ICommand<bool>` / `INotification`; invokes `OnBackgroundDispatchError` if an async timer callback faults.

### 5. Remarks
Decouples domain state assemblies from `EricksonLopez.Mediator` marker interfaces via `MediatorProcessDispatcherOptions` adapters.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Mediator;

async Task RouteAsync(IMediator mediator, ProcessExecutionResult<string> res)
{
    var dispatcher = new MediatorProcessDispatcher(mediator);
    await dispatcher.DispatchEffectsAsync(res.Effects, res.Instance.Id);
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Mediator;

var opts = new MediatorProcessDispatcherOptions()
    .MapCommand<RawCmd>(r => new AdaptedCmd(r.Name));

public sealed record RawCmd(string Name);
public sealed record AdaptedCmd(string Name) : ICommand<bool>;
```

### 8. Best Practices
- Always wire `OnUnrecognizedPayload` and `OnBackgroundDispatchError` to structured logging in production hosts.

### 9. Performance Profile
Zero reflection via typed delegate maps registered in `ConcurrentDictionary<Type, ...>`.

### 10. Common Errors
- Relying on in-memory `ScheduleTimeout` tasks for multi-hour deadlines; process restarts cancel in-memory delays.

### 11. When to Use
In-process command execution (`ICommand<T>`) and notification publishing (`INotification`) within a modular monolith.

### 12. When NOT to Use
Do not use when side effects must survive process crashes after commit; use `OutboxProcessDispatcher`.

---

## `EricksonLopez.Processes.Events.EventProcessDispatcher`

### 1. Signature
```csharp
public sealed class EventProcessDispatcher : IEventProcessDispatcher
{
    public EventProcessDispatcher(IEventPublisher eventPublisher, TimeProvider? timeProvider = null);
    public Action<ProcessId, ProcessEffect.ScheduleTimeout, Exception>? OnBackgroundDispatchError { get; set; }
    public ValueTask DispatchEffectsAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, CancellationToken cancellationToken = default);
    public ValueTask DispatchEffectAsync(ProcessEffect effect, ProcessId processId, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `eventPublisher` | `IEventPublisher` | Publisher from `EricksonLopez.Events`. | Non-null (`ArgumentNullException`). | Required |
| `timeProvider` | `TimeProvider?` | Optional clock controlling delayed timeout dispatch. | Falls back to `TimeProvider.System` when `null`. | `null` |

### 3. Returns
`ValueTask` completed upon event publication and background timer registration.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` if `eventPublisher` or `effect` is null; routes delayed timeout exceptions to `OnBackgroundDispatchError`.

### 5. Remarks
Pairs with `ProcessEventsIdentifierExtensions` (`ToEventsCorrelationId`, `ToProcessesCorrelationId`, `ToEventsCausationId`, `ToProcessesCausationId`) to bridge identifiers cleanly between `Processes` and `Events`.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Events;

async Task PublishAsync(IEventPublisher pub, ProcessExecutionResult<string> res)
{
    var dispatcher = new EventProcessDispatcher(pub);
    await dispatcher.DispatchEffectsAsync(res.Effects, res.Instance.Id);
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Events;

var pCorr = CorrelationId.NewId();
var eCorr = pCorr.ToEventsCorrelationId();
var back = eCorr.ToProcessesCorrelationId();
```

### 8. Best Practices
- Use `DispatchEffectsAsync` rather than calling `DispatchEffectAsync` in a manual loop so delayed `ScheduleTimeout` effects run safely after immediate events.

### 9. Performance Profile
Lightweight `ValueTask` path; zero allocations when `effects` yields no delayed timeouts.

### 10. Common Errors
- Emitting non-`IEvent` payloads inside `ProcessEffect.Event` when targeting `EventProcessDispatcher` (non-`IEvent` payloads are skipped).

### 11. When to Use
Publishing `EricksonLopez.Events` domain/integration events emitted from workflow transitions.

### 12. When NOT to Use
Do not use without an outbox when database commit and broker publish require atomic all-or-nothing durability; use `OutboxProcessDispatcher`.

---

## `EricksonLopez.Processes.Storage.PostgreSql.PostgreSqlProcessStore<TState>`

### 1. Signature
```csharp
public sealed class PostgreSqlProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public int ConnectionOpenCount { get; }

    public PostgreSqlProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "process_instances",
        ILogger<PostgreSqlProcessStore<TState>>? logger = null,
        IProcessProjectionWriter<TState>? projectionWriter = null);

    public ValueTask EnsureSchemaAsync(bool useJsonbPathOps = false, CancellationToken cancellationToken = default);
    public IDisposable BeginTransactionScope(NpgsqlConnection connection, NpgsqlTransaction transaction);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | Npgsql connection string. | Non-null, non-whitespace (`ArgumentException`). | Required |
| `serializer` | `IProcessStateSerializer<TState>` | Native AOT state serializer. | Non-null (`ArgumentNullException`). | Required |
| `tableName` | `string` | SQL identifier quoted safely. | Valid SQL identifier; unsafe characters rejected (`ArgumentException`). | `"process_instances"` |
| `projectionWriter` | `IProcessProjectionWriter<TState>?` | Optional hook executed inside the same SQL transaction on `SaveAsync`. | Enlisted atomically inside the `NpgsqlTransaction`. | `null` |

### 3. Returns
Store instance implementing `IProcessStore<TState>` with PostgreSQL `JSONB` persistence and monotonic `Revision` CAS (`WHERE revision = @expectedRevision`).

### 4. Exceptions & Failure Contracts
Rejects invalid SQL table names (`ArgumentException`); translates unique constraint `23505` / CAS row-count `0` into `ProcessSaveResult.ConcurrencyConflict` cleanly.

### 5. Remarks
Full Native AOT compatibility; supports external transaction enlistment via `BeginTransactionScope` and queryable relational read-model projection via `IProcessProjectionWriter<TState>` inside one atomic transaction.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.PostgreSql;
using Microsoft.Extensions.DependencyInjection;

void RegisterPg(IServiceCollection services, string connStr)
{
    services.AddPostgreSqlProcessStore<string>(connStr, tableName: "process_instances");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Storage.PostgreSql;

string schemaSql = PostgreSqlProcessSchema.GenerateSchemaDdl("process_instances", useJsonbPathOps: true);
string ginSql = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl("process_instances", useJsonbPathOps: true);
```

### 8. Best Practices
- Apply `PostgreSqlProcessSchema.GenerateSchemaDdl` in deployment migrations rather than running `EnsureSchemaAsync` per replica startup.

### 9. Performance Profile
`JSONB` storage + optional `jsonb_path_ops` GIN indexing + `BeginConnectionScopeAsync` connection reuse across CAS retries.

### 10. Common Errors
- Using unsanitized schema names inside `tableName`; only valid SQL identifiers are allowed.

### 11. When to Use
Primary production relational persistence engine for `EricksonLopez.Processes` on PostgreSQL.

### 12. When NOT to Use
Do not use in lightweight unit tests or embedded desktop apps where `InMemoryProcessStore<TState>` or `SqliteProcessStore<TState>` fits better.

---

## `EricksonLopez.Processes.Storage.PostgreSql.PostgreSqlProcessSweeper<TState>`

### 1. Signature
```csharp
public sealed partial class PostgreSqlProcessSweeper<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public long AdvisoryLockKey { get; }

    public PostgreSqlProcessSweeper(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        PostgreSqlProcessSweeperOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<PostgreSqlProcessSweeper<TState>>? logger = null);

    public static long ComputeAdvisoryLockKey(string tableName);
    public ValueTask<PostgreSqlProcessSweepResult> SweepOnceAsync(
        Func<ProcessInstance<TState>, CancellationToken, ValueTask> onStaleInstance,
        CancellationToken cancellationToken = default);
    public Task RunAsync(
        Func<ProcessInstance<TState>, CancellationToken, ValueTask> onStaleInstance,
        CancellationToken cancellationToken);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | Npgsql connection string. | Non-null, non-whitespace (`ArgumentException`). | Required |
| `options` | `PostgreSqlProcessSweeperOptions?` | Configures `TableName`, `StaleThreshold`, `SweepInterval`, `BatchSize`, `AdvisoryLockKey`, `TargetStatuses`. | Falls back to default options when `null`. | `null` |
| `onStaleInstance` | `Func<ProcessInstance<TState>, CancellationToken, ValueTask>` | Callback processing each stale instance recovered in batch. | Non-null (`ArgumentNullException`). | Required |

### 3. Returns
`SweepOnceAsync` returns `PostgreSqlProcessSweepResult(bool LockAcquired, int ScannedCount, int DispatchedCount, DateTimeOffset SweptAtUtc)`.

### 4. Exceptions & Failure Contracts
Throws `ArgumentNullException` / `ArgumentException` on invalid arguments; exits `RunAsync` gracefully on cancellation.

### 5. Remarks
Acquires transaction-scoped advisory lock (`pg_try_advisory_xact_lock(@lockKey)`) so multi-replica Kubernetes deployments never execute overlapping stale sweeps.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Storage.PostgreSql;

long lockKey = PostgreSqlProcessSweeper<string>.ComputeAdvisoryLockKey("process_instances");
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Storage.PostgreSql;
using Microsoft.Extensions.DependencyInjection;

void AddSweeper(IServiceCollection services, string connStr)
{
    services.AddPostgreSqlProcessSweeper<string>(connStr, opts =>
    {
        opts.StaleThreshold = TimeSpan.FromMinutes(15);
        opts.SweepInterval = TimeSpan.FromSeconds(30);
        opts.BatchSize = 200;
    });
}
```

### 8. Best Practices
- Share deterministic `AdvisoryLockKey` derivation via `ComputeAdvisoryLockKey(tableName)` unless coordinating distinct logical partitions.

### 9. Performance Profile
Single indexed batch query bounded by `BatchSize` + non-blocking `pg_try_advisory_xact_lock`.

### 10. Common Errors
- Setting `StaleThreshold` shorter than legitimate downstream API timeouts causes premature recovery callbacks on in-flight work.

### 11. When to Use
Multi-instance background workers recovering stalled `Running` / `Suspended` / `Compensating` processes in PostgreSQL.

### 12. When NOT to Use
Do not use on non-PostgreSQL storage backends (`SqlServer`, `Sqlite`, `MySql`, `MariaDb`, `Oracle`).

---

## `EricksonLopez.Processes.Storage.Sqlite.SqliteProcessStore<TState>`

### 1. Signature
```csharp
public sealed partial class SqliteProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public int ConnectionOpenCount { get; }
    public SqliteProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "ProcessInstances",
        ILogger<SqliteProcessStore<TState>>? logger = null,
        string? allowedRootDirectory = null);
    public IDisposable BeginTransactionScope(SqliteConnection connection, SqliteTransaction transaction);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | SQLite connection string (`:memory:` or `Data Source=...`). | Validated by `SqliteStorageSecurityValidator`. | Required |
| `allowedRootDirectory` | `string?` | Optional directory jail guarding against CWE-22 path traversal attacks. | Rejects `../` paths escaping jail (`ArgumentException` / `UnauthorizedAccessException`). | `null` |

### 3. Returns
Native AOT-compatible embedded store implementing `IProcessStore<TState>` with automatic schema creation/upgrade.

### 4. Exceptions & Failure Contracts
`SqliteStorageSecurityValidator.SanitizeAndValidatePath` rejects unsafe `../` traversal paths escaping `allowedRootDirectory` (`ArgumentException` / `UnauthorizedAccessException`); CAS mismatches return `ProcessSaveResult.ConcurrencyConflict`.

### 5. Remarks
Validates schema upgrades safely (`recorded_compensations_payload`) and supports shared in-memory SQLite databases (`Data Source=file:name?mode=memory&cache=shared`).

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Processes.Storage.Sqlite;

var opts = new SqliteStorageOptions { ConnectionString = "Data Source=:memory:", TableName = "ProcessInstances" };
string validatedConn = opts.Validate();
```

### 7. Advanced Example
```csharp
using System;
using System.IO;
using EricksonLopez.Processes.Storage.Sqlite;

string root = Path.GetTempPath();
string safe = SqliteStorageSecurityValidator.SanitizeAndValidatePath($"Data Source={Path.Combine(root, "proc.db")}", root);
```

### 8. Best Practices
- Always set `allowedRootDirectory` when accepting SQLite file paths from configuration in server/CLI hosts.

### 9. Performance Profile
Zero external network hops; `ON CONFLICT` CAS updates with single-connection `BeginConnectionScopeAsync` reuse.

### 10. Common Errors
- Using plain `"Data Source=:memory:"` without `cache=shared` across multiple connections loses ephemeral tables; either keep one open connection via `BeginTransactionScope` / `BeginConnectionScopeAsync` or use `mode=memory&cache=shared`.

### 11. When to Use
Embedded single-node apps, local edge services, CLI tools, and deterministic integration tests.

### 12. When NOT to Use
Do not use SQLite across distributed multi-pod Kubernetes replicas; use PostgreSQL or SQL Server.

---

## `EricksonLopez.Processes.Storage.SqlServer.SqlServerProcessStore<TState>`

### 1. Signature
```csharp
public sealed partial class SqlServerProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public int ConnectionOpenCount { get; }
    public SqlServerProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "ProcessInstances",
        ILogger<SqlServerProcessStore<TState>>? logger = null);
    public IDisposable BeginTransactionScope(SqlConnection connection, SqlTransaction transaction);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | `Microsoft.Data.SqlClient` connection string. | Non-null, non-whitespace (`ArgumentException`). | Required |
| `tableName` | `string` | SQL Server identifier bracket-quoted as `[TableName]`. | Valid SQL identifier; unsafe characters rejected (`ArgumentException`). | `"ProcessInstances"` |

### 3. Returns
`IProcessStore<TState>` implementation using `UPDLOCK, HOLDLOCK` initial insert guards and monotonic `Revision` CAS updates.

### 4. Exceptions & Failure Contracts
Captures duplicate-key `2627`/`2601` errors as `ProcessSaveResult.ConcurrencyConflict`; `SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration` audits non-Windows SNI `TrustServerCertificate` / `Encrypt` settings.

### 5. Remarks
Pairs with `ProcessSqlServerServiceCollectionExtensions.AddSqlServerProcessStore<TState>`. Note `Microsoft.Data.SqlClient` partial AOT annotations (`EX-AOT-PARTIAL`).

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Storage.SqlServer;
using Microsoft.Extensions.DependencyInjection;

void AddSqlServer(IServiceCollection services, string conn)
{
    services.AddSqlServerProcessStore<string>(conn, "ProcessInstances");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Storage.SqlServer;

bool tlsSafe = SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
    "Server=db;Database=App;Encrypt=True;TrustServerCertificate=False;");
```

### 8. Best Practices
- Call `SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration` during startup health verification on Linux containers.

### 9. Performance Profile
Single-statement `Revision` CAS update; uses `[TableName]` identifier caching.

### 10. Common Errors
- Omitting `Encrypt` / valid certificate chains on Linux containers using `Microsoft.Data.SqlClient` 6.x+.

### 11. When to Use
Enterprise workloads standardized on Microsoft SQL Server or Azure SQL Database.

### 12. When NOT to Use
Do not choose when requiring pure 100% Native AOT without any driver partial-trimming caveats (`EX-AOT-PARTIAL`); prefer PostgreSQL or SQLite.

---

## `EricksonLopez.Processes.Storage.MySql.MySqlProcessStore<TState>`

### 1. Signature
```csharp
public sealed partial class MySqlProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public int ConnectionOpenCount { get; }
    public MySqlProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "process_instances",
        ILogger<MySqlProcessStore<TState>>? logger = null);
    public IDisposable BeginTransactionScope(MySqlConnection connection, MySqlTransaction transaction);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | MySQL connection string (`MySqlConnector`). | Non-null, non-whitespace (`ArgumentException`). | Required |
| `tableName` | `string` | Identifier backtick-quoted as `` `tableName` ``. | Valid SQL identifier; unsafe characters rejected (`ArgumentException`). | `"process_instances"` |

### 3. Returns
Native AOT-compatible MySQL store implementing `IProcessStore<TState>`.

### 4. Exceptions & Failure Contracts
Maps MySQL duplicate-entry error `1062` and zero-affected-row updates cleanly to `ProcessSaveResult.ConcurrencyConflict`.

### 5. Remarks
Uses `MySqlConnector` async I/O and supports `AddMySqlProcessStore<TState>`.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Storage.MySql;
using Microsoft.Extensions.DependencyInjection;

void AddMySql(IServiceCollection services, string conn)
{
    services.AddMySqlProcessStore<string>(conn, "process_instances");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Storage.MySql;

var store = new MySqlProcessStore<string>("Server=localhost;Database=app;", mySerializer, "process_instances");
string quoted = store.QuotedTableName;
```

### 8. Best Practices
- Ensure database schema defines a `UNIQUE` index on `correlation_id` and `process_id`.

### 9. Performance Profile
Full Native AOT compatibility via `MySqlConnector` with buffered async commands and connection leasing.

### 10. Common Errors
- Treating MariaDB and MySQL connection parameters identically when using MariaDB-specific JSON `LONGTEXT` constraints.

### 11. When to Use
Production MySQL 8.x environments requiring Native AOT compatibility.

### 12. When NOT to Use
Do not use when targeting MariaDB servers; use `EricksonLopez.Processes.Storage.MariaDb`.

---

## `EricksonLopez.Processes.Storage.MariaDb.MariaDbProcessStore<TState>`

### 1. Signature
```csharp
public sealed partial class MariaDbProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public int ConnectionOpenCount { get; }
    public MariaDbProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "process_instances",
        ILogger<MariaDbProcessStore<TState>>? logger = null);
    public IDisposable BeginTransactionScope(MySqlConnection connection, MySqlTransaction transaction);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | MariaDB connection string (`MySqlConnector`). | Non-null, non-whitespace (`ArgumentException`). | Required |
| `tableName` | `string` | Identifier backtick-quoted as `` `tableName` ``. | Valid SQL identifier; unsafe characters rejected (`ArgumentException`). | `"process_instances"` |

### 3. Returns
Native AOT-compatible MariaDB `IProcessStore<TState>` adapter.

### 4. Exceptions & Failure Contracts
Handles duplicate-entry conflicts (`1062`) and revision mismatches cleanly as `ProcessSaveResult.ConcurrencyConflict`.

### 5. Remarks
Isolated into its own NuGet package from MySQL for independent schema conventions and bug fixes (`ADR-040`).

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Storage.MariaDb;
using Microsoft.Extensions.DependencyInjection;

void AddMariaDb(IServiceCollection services, string conn)
{
    services.AddMariaDbProcessStore<string>(conn, "process_instances");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Storage.MariaDb;

var store = new MariaDbProcessStore<string>("Server=localhost;Database=app;", mySerializer, "process_instances");
```

### 8. Best Practices
- Pair with `BeginConnectionScopeAsync` during retry-heavy workflows to minimize connection churn.

### 9. Performance Profile
Full Native AOT compatibility via `MySqlConnector`.

### 10. Common Errors
- Using `PostgreSqlProcessSchema` DDL directly against MariaDB instead of MariaDB table definitions.

### 11. When to Use
Workloads hosted on MariaDB clusters.

### 12. When NOT to Use
Do not use for PostgreSQL or Oracle deployments.

---

## `EricksonLopez.Processes.Storage.Oracle.OracleProcessStore<TState>`

### 1. Signature
```csharp
public sealed partial class OracleProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public string QuotedTableName { get; }
    public int ConnectionOpenCount { get; }
    public OracleProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "PROCESS_INSTANCES",
        ILogger<OracleProcessStore<TState>>? logger = null);
    public IDisposable BeginTransactionScope(OracleConnection connection, OracleTransaction transaction);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionString` | `string` | Oracle connection string (`Oracle.ManagedDataAccess.Core`). | Non-null, non-whitespace (`ArgumentException`). | Required |
| `tableName` | `string` | Uppercase-quoted identifier. | Valid SQL identifier; unsafe characters rejected (`ArgumentException`). | `"PROCESS_INSTANCES"` |

### 3. Returns
`IProcessStore<TState>` implementation using Oracle `CLOB` payloads and `FETCH FIRST 1 ROWS ONLY`.

### 4. Exceptions & Failure Contracts
Maps `ORA-00001` unique constraint violations and CAS mismatches cleanly to `ProcessSaveResult.ConcurrencyConflict`.

### 5. Remarks
JIT-only package (`IsAotCompatible=false`, `IsTrimmable=false`, exception `BC-019`) due to `Oracle.ManagedDataAccess.Core` reflection dependencies.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Storage.Oracle;
using Microsoft.Extensions.DependencyInjection;

void AddOracle(IServiceCollection services, string conn)
{
    services.AddOracleProcessStore<string>(conn, "PROCESS_INSTANCES");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.Processes.Storage.Oracle;

var store = new OracleProcessStore<string>("User Id=app;Password=***;Data Source=orcl;", mySerializer, "PROCESS_INSTANCES");
```

### 8. Best Practices
- Use uppercase unspaced table names matching Oracle dictionary casing conventions.

### 9. Performance Profile
Single-roundtrip `Revision` CAS updates; JIT-only host execution required.

### 10. Common Errors
- Attempting `<PublishAot>true</PublishAot>` on a project referencing `EricksonLopez.Processes.Storage.Oracle`.

### 11. When to Use
Legacy or enterprise Oracle Database deployments running standard .NET 10 JIT.

### 12. When NOT to Use
Never reference in Native AOT microservices (`PublishAot=true`); use PostgreSQL or SQLite instead.

---

## `EricksonLopez.Processes.Testing.InMemoryProcessStore<TState>`

### 1. Signature
```csharp
public sealed class InMemoryProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default);
    public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default);
    public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default);
    public ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `TState` | `notnull` | Domain state type. | `where TState : notnull`. | Required |

### 3. Returns
Thread-safe in-memory store strictly enforcing `Revision` CAS and unique `CorrelationId` semantics matching production SQL backends.

### 4. Exceptions & Failure Contracts
Respects `CancellationToken`; returns `ProcessSaveResult.ConcurrencyConflict` on expected-revision mismatches.

### 5. Remarks
Ships inside the publishable `EricksonLopez.Processes.Testing` NuGet package together with `Doubles` (`TestCounterState`, `SampleOrderState`, `SharedStorageTestJsonContext`, etc.).

### 6. Basic Example
```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Testing;

var store = new InMemoryProcessStore<string>();
var coordinator = new ProcessCoordinator<string>(store);
```

### 7. Advanced Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Testing;
using EricksonLopez.Processes.Testing.Doubles;

var store = new InMemoryProcessStore<TestCounterState>();
var coordinator = new ProcessCoordinator<TestCounterState>(store);
```

### 8. Best Practices
- Share deterministic `InMemoryProcessStore<TState>` assertions across fast unit tests before running containerized SQL integration suites.

### 9. Performance Profile
`ConcurrentDictionary`-backed CAS synchronization; sub-microsecond operations with zero external I/O.

### 10. Common Errors
- Using `InMemoryProcessStore<TState>` in production APIs expecting durable persistence across restarts.

### 11. When to Use
Fast unit testing, interactive showcases, and local prototyping.

### 12. When NOT to Use
Production environments requiring crash durability across host restarts.

---

## `EricksonLopez.Processes.Testing.FaultInjectingProcessStore<TState>`

### 1. Signature
```csharp
public sealed class FaultInjectingProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    public FaultInjectingProcessStore(IProcessStore<TState>? innerStore = null);
    public IProcessStore<TState> InnerStore { get; }
    public int ConcurrencyConflictsToSimulate { get; set; }
    public ProcessSaveResult? ForcedSaveResult { get; set; }
    public Exception? ExceptionToThrowOnGetById { get; set; }
    public Exception? ExceptionToThrowOnGetByCorrelationId { get; set; }
    public Exception? ExceptionToThrowOnSave { get; set; }
    public Exception? ExceptionToThrowOnExists { get; set; }
    public bool? ForcedExistsResult { get; set; }
    public ProcessInstance<TState>? ForcedGetByCorrelationIdResult { get; set; }
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `innerStore` | `IProcessStore<TState>?` | Decorated store wrapped by fault injection controls. | Falls back to `new InMemoryProcessStore<TState>()` when `null`. | `null` |

### 3. Returns
Deterministic fault-injecting decorator implementing `IProcessStore<TState>`.

### 4. Exceptions & Failure Contracts
Throws configured `ExceptionToThrowOn*` properties cleanly when invoked, decrements `ConcurrencyConflictsToSimulate` atomically (`Interlocked`), or returns `ForcedSaveResult` on `SaveAsync`.

### 5. Remarks
Enables systematic verification of `MaxConcurrencyRetries`, retry exhaustion (`ConcurrencyConflictException`), `ProcessSaveResult.NotFound`, and `PersistenceError` paths without network/database flakiness.

### 6. Basic Example
```csharp
using EricksonLopez.Processes.Testing;

var faultStore = new FaultInjectingProcessStore<string>
{
    ConcurrencyConflictsToSimulate = 2
};
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

var chaos = new FaultInjectingProcessStore<string>(new InMemoryProcessStore<string>())
{
    ForcedSaveResult = ProcessSaveResult.PersistenceError,
    ForcedExistsResult = false,
    ExceptionToThrowOnGetById = new TimeoutException("Simulated DB timeout")
};
```

### 8. Best Practices
- Reset `ForcedSaveResult = null` and `ExceptionToThrowOn* = null` cleanly between arrangement steps in a single test.

### 9. Performance Profile
Negligible wrapper overhead over `InnerStore`.

### 10. Common Errors
- Forgetting that `ForcedSaveResult` does not auto-reset after one call (unlike `ConcurrencyConflictsToSimulate`).

### 11. When to Use
Resilience, chaos, concurrency conflict retry, and storage error-handling test suites.

### 12. When NOT to Use
Never register `FaultInjectingProcessStore<TState>` in production DI containers.

---

## Additional Attributes, Storage Records, Exceptions, DI Extensions & Test Doubles

The remaining public contracts across the 16 `EricksonLopez.Processes.*` assemblies are summarized below (with exhaustive signature rows in [`docs/showcase/api-inventory.md`](showcase/api-inventory.md)):

- **Source-Generator & Contract Attributes (`EricksonLopez.Processes.Abstractions`)**: `ProcessDefinitionAttribute`, `SagaDefinitionAttribute`, `ProcessHandlerAttribute`, `ProcessTypeAttribute`.
- **Exception Hierarchy (`EricksonLopez.Processes.Abstractions`)**: `ProcessException` (base exception for `ConcurrencyConflictException`, `ProcessNotFoundException`, `InvalidProcessTransitionException`, and `CompensationFailedException`).
- **Storage & Snapshot Contracts (`EricksonLopez.Processes.Abstractions`)**: `ISagaSnapshotRepository`, `ProcessStateRecord`, `PersistedCompensationStepRecord`.
- **Dispatcher & Storage DI Extensions**: `ProcessEventsServiceCollectionExtensions`, `ProcessMediatorServiceCollectionExtensions`, `ProcessOutboxServiceCollectionExtensions`, `ProcessPostgreSqlServiceCollectionExtensions`, `ProcessSqliteServiceCollectionExtensions`, `ProcessSqlServerServiceCollectionExtensions`, `ProcessMySqlServiceCollectionExtensions`, `ProcessMariaDbServiceCollectionExtensions`, `ProcessOracleServiceCollectionExtensions`.
- **Testing Doubles (`EricksonLopez.Processes.Testing.Doubles`)**: `Address`, `OrderItem`, `ComplexOrderState`, `TestOrderState`, `TestOrderCreatedEvent`, `TestOrderPaidEvent`, `TestOrderCreatedCorrelation`, `TestIncrementEvent`, `TestIncrementCorrelation`.
