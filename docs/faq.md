<!-- Copyright © Erickson Lopez. MIT License. -->
# Frequently Asked Questions (FAQ) — EricksonLopez.Processes

Architectural clarifications, concurrency invariants, Native AOT guarantees, and operational guidelines for `EricksonLopez.Processes`.

---

## 1. Architectural Foundations

### How does `EricksonLopez.Processes` differ from Temporal or MassTransit Saga state?
`EricksonLopez.Processes` is an in-process, zero-reflection process manager and saga engine built for Clean Architecture in .NET 10. Unlike Temporal, it requires no separate orchestrator cluster or worker runtime. Unlike bus-coupled frameworks, handlers stay 100% pure (emitting `ProcessEffect` intents rather than executing network I/O directly) while `ProcessCoordinator<TState>` persists state and recorded compensations atomically via monotonic `Revision` Compare-And-Swap across PostgreSQL, SQL Server, SQLite, MySQL, MariaDB, Oracle, or in-memory stores.

### Why is saga compensation executed in LIFO (Last-In, First-Out) order?
Forward workflow steps build dependent preconditions sequentially. Rolling back in strict LIFO order unwinds the most recently acquired side effect first (e.g., refunding payment before releasing inventory reservations) while preserving domain invariants. `ProcessCoordinator<TState>.CompensateAsync` also persists an incremented `Revision` checkpoint after each individual rollback step (`WIN-07`), preventing duplicate rollbacks if a worker restarts mid-compensation.

### Why doesn't `ProcessCoordinator<TState>` dispatch commands or publish events automatically?
Because optimistic concurrency retries re-invoke `HandleAsync` when storage collisions occur. Separating pure state calculation (`ProcessTransitionResult<TState>`) from post-commit side-effect dispatching (`OutboxProcessDispatcher`, `MediatorProcessDispatcher`, `EventProcessDispatcher`) guarantees that failed or retried CAS attempts never leak phantom side effects.

---

## 2. Concurrency, Native AOT & Extensibility

### How are concurrent updates handled when multiple events arrive simultaneously?
Storage adapters execute conditional updates matching the expected monotonic `Revision` (`WHERE revision = @expectedRevision`). On collision, the store returns `ProcessSaveResult.ConcurrencyConflict` and `ProcessCoordinator<TState>` waits using jittered exponential backoff (`CreateExponentialBackoffStrategy`), reloads the latest state via `BeginConnectionScopeAsync`, and retries up to `ProcessCoordinatorOptions.MaxConcurrencyRetries` before raising `ConcurrencyConflictException`.

### Is `EricksonLopez.Processes` 100% compatible with Native AOT and Trimming?
Yes across 15 of 16 packages (`Abstractions`, core `Processes`, `DependencyInjection`, `SystemTextJson`, `Events`, `Mediator`, `Outbox`, `Testing`, and `Storage.{PostgreSql,Sqlite,SqlServer*,MySql,MariaDb}`). Compile-time `EricksonLopez.Processes.Generator` emits zero-reflection registry registration (`AddGeneratedProcesses()`), while `SystemTextJsonProcessStateSerializer<TState>` and `CompensationStepJsonSerializer` operate strictly on source-generated `JsonTypeInfo<T>` metadata. *(Note: `EricksonLopez.Processes.Storage.Oracle` is JIT-only due to `Oracle.ManagedDataAccess.Core` reflection, `BC-019`, and `SqlServer` has partial driver annotations `EX-AOT-PARTIAL`.)*

### Does `PostgreSqlProcessStore<TState>` support relational read-model projections or multi-pod recovery?
Yes. Registering `IProcessProjectionWriter<TState>` executes relational projection SQL inside the exact same `NpgsqlTransaction` as the process state CAS commit (`ADR-046`), and `PostgreSqlProcessSweeper<TState>` coordinates multi-replica stale-instance sweeps using PostgreSQL advisory locks (`pg_try_advisory_xact_lock`).
