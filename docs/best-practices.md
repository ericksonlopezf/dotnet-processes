<!-- Copyright © Erickson Lopez. MIT License. -->
# Best Practices — EricksonLopez.Processes

Architectural best practices, design invariants, and anti-patterns for production `.NET 10` deployments using `EricksonLopez.Processes`.

---

## 1. State Design

- **Use Immutable `sealed record` Types**: Always implement `IProcessState` on immutable records and transform state exclusively using non-destructive `with` expressions. Never use mutable property setters on domain states.
- **Keep Payloads Compact and Bounded**: `SystemTextJsonProcessStateSerializer<TState>` enforces `DefaultMaxPayloadSizeBytes` (`65,536` bytes) by default. Store IDs, amounts, and milestone flags rather than unbounded line-item object graphs.

---

## 2. Handler Purity & Side-Effect Idempotency

- **Zero I/O Inside `HandleAsync` and `CompensateAsync`**: Never perform HTTP calls, database writes, or queue publishes directly inside transition handlers. Because `ProcessCoordinator<TState>` retries `HandleAsync` automatically on `ConcurrencyConflict`, direct I/O causes duplicate side effects. Emit `ProcessEffect.Command`, `ProcessEffect.Event`, or `ProcessEffect.ScheduleTimeout` intents and dispatch them after persistence succeeds.
- **Prefer Transactional Outbox for Broker Messaging**: Pass an active `IOutboxTransactionContext` to `OutboxProcessDispatcher` (paired with `BeginTransactionScope` on relational stores) so durable state persistence and outbound messages commit atomically.

---

## 3. Correlation & Concurrency Safety

- **Derive Deterministic `CorrelationId` Keys**: Use `IProcessCorrelation<TEvent>` with `CompositeCorrelationKey.Create(...)` or stable domain IDs rather than non-deterministic `Guid.NewGuid()`.
- **Separate Initiation from Continuation**: Use `StartAsync` / `InitiateAsync` (`canInitiate: true`) exclusively on the first workflow event and `ResumeAsync` (`canInitiate: false`) for downstream events.
- **Scope Connections Across Retries**: Built-in relational stores implement `BeginConnectionScopeAsync()` so multi-attempt OCC retries reuse one pooled database connection instead of checking out `2N` connections.

---

## 4. Native AOT & Compile-Time Safety

- **Register Source-Generated DI Metadata**: Decorate concrete workflows with `[ProcessDefinition]` or `[SagaDefinition]` and `[ProcessHandler]` and call `services.AddGeneratedProcesses()` with `EricksonLopez.Processes.Analyzers` enabled (`PROC001`..`PROC003`).
- **Source-Generate Every Serialization Contract**: Pass `JsonTypeInfo<TState>` from a `JsonSerializerContext` into `SystemTextJsonProcessStateSerializer<TState>`, and include `[JsonSerializable]` attributes for all custom `CompensationStep` payload records.
- **Validate FSM Graphs and Schema Migrations**: Call `ProcessDefinitionBuilder<TState>.ValidateGraph()` during startup and evolve active workflows safely with `ProcessStateMigrationPipeline.Create<TInitial>(v1).AddStep(...).Build<TInitial>()`.
