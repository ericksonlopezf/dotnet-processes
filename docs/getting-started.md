# Getting Started — EricksonLopez.Processes

This comprehensive onboarding guide walks you through installing, configuring, and operating **EricksonLopez.Processes** in a production .NET 10 application. It covers core domain modeling, dependency injection, finite-state machine graph validation, optimistic concurrency control (OCC), saga compensation, and Native AOT serialization.

---

## 1. Prerequisites and Installation

Ensure you are targeting **.NET 10** (`net10.0`) with `<ImplicitUsings>disable</ImplicitUsings>` and `<Nullable>enable</Nullable>`.

Install the foundational packages required for your architecture:

```bash
# Core abstractions and execution engine
dotnet add package EricksonLopez.Processes.Abstractions
dotnet add package EricksonLopez.Processes

# Dependency Injection & Native AOT JSON serialization
dotnet add package EricksonLopez.Processes.DependencyInjection
dotnet add package EricksonLopez.Processes.SystemTextJson

# Optional: Choose your enterprise persistence engine (PostgreSQL/SQLite/MySQL/MariaDB: Full AOT; SqlServer: Partial; Oracle: JIT-only)
dotnet add package EricksonLopez.Processes.Storage.PostgreSql
dotnet add package EricksonLopez.Processes.Storage.SqlServer
dotnet add package EricksonLopez.Processes.Storage.Sqlite

# Optional: Ecosystem dispatchers
dotnet add package EricksonLopez.Processes.Outbox
dotnet add package EricksonLopez.Processes.Mediator
dotnet add package EricksonLopez.Processes.Events

# Optional: Deterministic test doubles and fault injection
dotnet add package EricksonLopez.Processes.Testing
```

---

## 2. Core Architectural Concepts

`EricksonLopez.Processes` enforces a strict separation between **pure state transition logic** and **infrastructure side effects**:

1. **Process State (`IProcessState`)**: An immutable C# `record` representing the business data of a long-running workflow.
2. **Process Instance (`ProcessInstance<TState>`)**: An envelope containing the `ProcessId`, `ProcessType`, `ProcessVersion`, lifecycle `ProcessStatus`, monotonic `Revision` token, `CorrelationId`, timestamps, and recorded `CompensationStep` milestones.
3. **Process Handler (`IProcessHandler<TState, TEvent>`)**: A pure function that receives `(TState, TEvent, ProcessContext)` and returns a `ProcessTransitionResult<TState>` containing the next state, next `ProcessStatus`, and a list of declarative `ProcessEffect` intents.
4. **Process Coordinator (`ProcessCoordinator<TState>`)**: Orchestrates connection scoping, state loading, handler invocation, optimistic concurrency compare-and-swap (`Revision`), jittered exponential backoff retries, and OpenTelemetry instrumentation (`ProcessDiagnostics`).

---

## 3. Step-by-Step Implementation

### Step 1: Model the Immutable Process State and Events

```csharp
using System;
using System.Text.Json.Serialization;
using EricksonLopez.Processes.Abstractions;

namespace MyCompany.Ordering.Processes;

public sealed record OrderFulfillmentState(
    string OrderId,
    decimal TotalAmount,
    bool PaymentCaptured,
    bool InventoryReserved) : IProcessState
{
    public static OrderFulfillmentState Initial(string orderId, decimal amount) =>
        new(orderId, amount, PaymentCaptured: false, InventoryReserved: false);
}

public sealed record OrderSubmittedEvent(Guid OrderId, decimal Amount);
public sealed record PaymentCapturedEvent(Guid OrderId, string TransactionReference);
public sealed record ReserveInventoryCommand(Guid OrderId);
public sealed record RefundPaymentCommand(Guid OrderId, string TransactionReference);

[JsonSerializable(typeof(OrderFulfillmentState))]
public sealed partial class OrderingJsonSerializerContext : JsonSerializerContext
{
}
```

### Step 2: Implement the Process Manager and Compensation Handler

```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

namespace MyCompany.Ordering.Processes;

[ProcessDefinition("ordering.fulfillment", 1)]
public sealed class OrderFulfillmentSaga :
    ISaga<OrderFulfillmentState>,
    IProcessHandler<OrderFulfillmentState, OrderSubmittedEvent>,
    IProcessHandler<OrderFulfillmentState, PaymentCapturedEvent>,
    ICompensationHandler<OrderFulfillmentState>
{
    public ProcessType Type => ProcessType.From("ordering.fulfillment");
    public ProcessVersion Version => ProcessVersion.Initial;

    public ValueTask<ProcessTransitionResult<OrderFulfillmentState>> HandleAsync(
        OrderFulfillmentState state,
        OrderSubmittedEvent eventMessage,
        ProcessContext context)
    {
        var updated = state with
        {
            OrderId = eventMessage.OrderId.ToString(),
            TotalAmount = eventMessage.Amount
        };

        return ValueTask.FromResult(ProcessTransitionResult<OrderFulfillmentState>.Advance(
            updated,
            ProcessStatus.Running));
    }

    public ValueTask<ProcessTransitionResult<OrderFulfillmentState>> HandleAsync(
        OrderFulfillmentState state,
        PaymentCapturedEvent eventMessage,
        ProcessContext context)
    {
        var updated = state with { PaymentCaptured = true, InventoryReserved = true };

        // Record a compensation milestone for reverse rollback if a subsequent step fails
        var compensationStep = CompensationStep.Create(
            stepName: "RefundPayment",
            payload: eventMessage.TransactionReference,
            recordedAt: context.Now);

        var commandEffect = ProcessEffect.CreateCommand(
            new ReserveInventoryCommand(eventMessage.OrderId));

        return ValueTask.FromResult(ProcessTransitionResult<OrderFulfillmentState>.Complete(
            updated,
            effects: [commandEffect],
            recordedCompensations: [compensationStep]));
    }

    public ValueTask<ProcessTransitionResult<OrderFulfillmentState>> CompensateAsync(
        OrderFulfillmentState state,
        CompensationAction action,
        ProcessContext context)
    {
        if (action.StepName == "RefundPayment")
        {
            var refundCommand = ProcessEffect.CreateCommand(
                new RefundPaymentCommand(Guid.Parse(state.OrderId), action.Payload.ToString()!));

            return ValueTask.FromResult(ProcessTransitionResult<OrderFulfillmentState>.Advance(
                state with { PaymentCaptured = false },
                ProcessStatus.Compensating,
                effects: [refundCommand]));
        }

        return ValueTask.FromResult(ProcessTransitionResult<OrderFulfillmentState>.Advance(
            state,
            ProcessStatus.Compensating));
    }
}
```

### Step 3: Define Event Correlation

```csharp
using System;
using EricksonLopez.Processes.Abstractions;

namespace MyCompany.Ordering.Processes;

public sealed class OrderEventCorrelation :
    IProcessCorrelation<OrderSubmittedEvent>,
    IProcessCorrelation<PaymentCapturedEvent>
{
    public ProcessId ExtractProcessId(OrderSubmittedEvent @event) => ProcessId.From(@event.OrderId);
    public CorrelationId ExtractCorrelationId(OrderSubmittedEvent @event) => CorrelationId.From(@event.OrderId.ToString());

    public ProcessId ExtractProcessId(PaymentCapturedEvent @event) => ProcessId.From(@event.OrderId);
    public CorrelationId ExtractCorrelationId(PaymentCapturedEvent @event) => CorrelationId.From(@event.OrderId.ToString());
}
```

### Step 4: Validate the Finite-State Machine Graph at Startup

Use `ProcessDefinitionBuilder<TState>` to verify at startup that all non-terminal states are reachable from `ProcessStatus.Initialized` and can reach a terminal status (`Completed`, `Compensated`, or `Failed`):

```csharp
var definition = new ProcessDefinitionBuilder<OrderFulfillmentState>(
        ProcessType.From("ordering.fulfillment"),
        ProcessVersion.Initial)
    .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "OrderSubmitted")
    .AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "PaymentCaptured")
    .AddTransition(ProcessStatus.Running, ProcessStatus.Compensating, "BeginCompensation")
    .AddTransition(ProcessStatus.Compensating, ProcessStatus.Compensated, "CompensationCompleted")
    .Build();

definition.ValidateGraph();
```

### Step 5: Wire Up Dependency Injection and Execute

```csharp
using System;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();

// 1. Register core process services
services.AddProcesses();

// 2. Register AOT-compliant state serializer
services.AddSingleton<IProcessStateSerializer<OrderFulfillmentState>>(
    new SystemTextJsonProcessStateSerializer<OrderFulfillmentState>(
        OrderingJsonSerializerContext.Default.OrderFulfillmentState));

// 3. Register persistent process store (e.g., SQLite, PostgreSQL, or SQL Server)
services.AddSqliteProcessStore<OrderFulfillmentState>(
    connectionString: "Data Source=ordering_processes.db",
    tableName: "ProcessInstances");

// 4. Register ProcessCoordinator with optimistic concurrency retry settings
services.AddProcessCoordinator<OrderFulfillmentState>(options =>
{
    options.MaxConcurrencyRetries = 5;
    options.InitialBackoffDelay = TimeSpan.FromMilliseconds(25);
    options.MaxCompensations = 100;
});

services.AddTransient<OrderFulfillmentSaga>();
services.AddTransient<OrderEventCorrelation>();

var provider = services.BuildServiceProvider();
var coordinator = provider.GetRequiredService<ProcessCoordinator<OrderFulfillmentState>>();
var saga = provider.GetRequiredService<OrderFulfillmentSaga>();
var correlation = provider.GetRequiredService<OrderEventCorrelation>();

var orderId = Guid.NewGuid();

// Start a new process instance
var initResult = await coordinator.StartAsync(
    handler: saga,
    correlation: correlation,
    eventMessage: new OrderSubmittedEvent(orderId, 249.00m),
    initialStateFactory: e => OrderFulfillmentState.Initial(e.OrderId.ToString(), e.Amount));

// Resume the persisted instance on subsequent domain events
var resumeResult = await coordinator.ResumeAsync(
    handler: saga,
    correlation: correlation,
    eventMessage: new PaymentCapturedEvent(orderId, "TXN-99812"));
```

---

## 4. Observability & OpenTelemetry Integration

`EricksonLopez.Processes` exposes built-in tracing and metrics via `ProcessDiagnostics`:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource(ProcessDiagnostics.SourceName))
    .WithMetrics(metrics => metrics.AddMeter(ProcessDiagnostics.SourceName));
```

All failure telemetry is automatically classified into bounded categories (`ProcessDiagnostics.ClassifyFailureReason`) and scrubbed of sensitive credentials (`ProcessDiagnostics.ScrubSensitiveData`) before recording to trace spans or metric tags.

---

## 5. Next Steps

- **[5-Minute Quick Start](quickstart.md)**: Minimal setup with DI and PostgreSQL.
- **[Building Sagas](guides/building-sagas.md)**: Deep dive into forward milestones and reverse compensation.
- **[Outbox & EventBus Integration](guides/outbox-eventbus-integration.md)**: Atomic persistence and effect dispatching.
- **[Best Practices](best-practices.md)**: Production guidelines for concurrency, idempotency, and schema versioning.
- **[Showcase Reference](showcase/index.md)**: Explore all 12 progressive executable Showcase levels.
