<!-- Copyright © Erickson Lopez. MIT License. -->
# Quickstart — EricksonLopez.Processes

Get started with **EricksonLopez.Processes** in under 3 minutes. Build distributed sagas, orchestrate long-running workflows, and execute guaranteed LIFO compensations with optimistic concurrency control (CAS).

---

## 1. Installation

Install the core coordinator, dependency injection, Native AOT JSON serializer, and persistence adapter:

```bash
dotnet add package EricksonLopez.Processes
dotnet add package EricksonLopez.Processes.DependencyInjection
dotnet add package EricksonLopez.Processes.SystemTextJson
dotnet add package EricksonLopez.Processes.Storage.PostgreSql
```

For fast local tests and prototyping without an external database, also add:

```bash
dotnet add package EricksonLopez.Processes.Testing
```

---

## 2. Define Immutable State and Correlation

State models implement `IProcessState` as immutable `sealed record` types, and `IProcessCorrelation<TEvent>` extracts deterministic routing keys:

```csharp
using System;
using System.Text.Json.Serialization;
using EricksonLopez.Processes.Abstractions;

namespace InventoryApp.Orders;

public sealed record OrderFulfillmentState(
    string OrderId,
    string Status,
    decimal TotalAmount,
    bool InventoryReserved,
    bool PaymentCaptured) : IProcessState;

public sealed record OrderPlacedEvent(Guid OrderId, decimal TotalAmount);
public sealed record ReserveInventoryCommand(string OrderId);

public sealed class OrderCorrelation : IProcessCorrelation<OrderPlacedEvent>
{
    public ProcessId ExtractProcessId(OrderPlacedEvent @event) => ProcessId.From(@event.OrderId);
    public CorrelationId ExtractCorrelationId(OrderPlacedEvent @event) => CorrelationId.From(@event.OrderId);
}

[JsonSerializable(typeof(OrderFulfillmentState))]
[JsonSerializable(typeof(CompensationStep[]))]
internal sealed partial class OrderJsonContext : JsonSerializerContext;
```

---

## 3. Define a Process Manager or Saga

Implement `IProcess<TState>` (or `ISaga<TState>` + `ICompensationHandler<TState>`) and `IProcessHandler<TState, TEvent>`:

```csharp
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

namespace InventoryApp.Orders;

[ProcessDefinition("orders.fulfillment", version: 1)]
public sealed class OrderFulfillmentProcess :
    IProcess<OrderFulfillmentState>,
    IProcessHandler<OrderFulfillmentState, OrderPlacedEvent>
{
    public ProcessType Type => ProcessType.From("orders.fulfillment");
    public ProcessVersion Version => ProcessVersion.Initial;

    [ProcessHandler(canInitiate: true)]
    public ValueTask<ProcessTransitionResult<OrderFulfillmentState>> HandleAsync(
        OrderFulfillmentState state,
        OrderPlacedEvent eventMessage,
        ProcessContext context)
    {
        var updatedState = state with
        {
            Status = "InventoryRequested",
            InventoryReserved = true
        };

        var effects = new[]
        {
            ProcessEffect.CreateCommand(new ReserveInventoryCommand(state.OrderId), "ReserveInventory")
        };

        return ValueTask.FromResult(
            ProcessTransitionResult<OrderFulfillmentState>.Advance(
                updatedState,
                ProcessStatus.Running,
                effects: effects));
    }
}
```

---

## 4. Register Services in Dependency Injection

Configure core services, the Native AOT serializer, PostgreSQL store, and coordinator retry options:

```csharp
using System;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.SystemTextJson;
using InventoryApp.Orders;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();

services.AddProcesses();
services.AddSingleton<IProcessStateSerializer<OrderFulfillmentState>>(_ =>
    new SystemTextJsonProcessStateSerializer<OrderFulfillmentState>(
        OrderJsonContext.Default.OrderFulfillmentState));

services.AddPostgreSqlProcessStore<OrderFulfillmentState>(
    connectionString: "Host=localhost;Database=orders_db;Username=apiuser;Password=<configure-via-secret-store>;",
    tableName: "process_instances");

services.AddProcessCoordinator<OrderFulfillmentState>(options =>
{
    options.MaxConcurrencyRetries = 5;
    options.InitialBackoffDelay = TimeSpan.FromMilliseconds(25);
    options.MaxCompensations = 100;
});
```

---

## 5. Execute via `ProcessCoordinator<TState>`

Run transitions with atomic CAS verification and deterministic rollback safety:

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using InventoryApp.Orders;

public sealed class OrderService(IProcessCoordinator<OrderFulfillmentState> coordinator)
{
    public async Task<ProcessExecutionResult<OrderFulfillmentState>> PlaceOrderAsync(
        Guid orderId,
        decimal total,
        CancellationToken ct)
    {
        var process = new OrderFulfillmentProcess();
        var correlation = new OrderCorrelation();
        var evt = new OrderPlacedEvent(orderId, total);

        return await coordinator.StartAsync(
            process,
            correlation,
            evt,
            e => new OrderFulfillmentState(e.OrderId.ToString(), "Pending", e.TotalAmount, false, false),
            ct);
    }
}
```
