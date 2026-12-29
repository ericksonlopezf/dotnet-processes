# Invariant-Driven Functional Map — EricksonLopez.Processes

This document models the end-to-end execution lifecycle of **EricksonLopez.Processes** (Tier **L4**, Category **A**, **Archetype III — Async Messaging, Distributed Transactions & Sagas**) grounded strictly in the verified AST inventory in [`api-inventory.md`](api-inventory.md).

---

## 1. The 5 Formal Invariant Axes

### (a) Caller Preconditions
- **Non-Null & Non-Empty Identity Contracts**: `ProcessId.Value != Guid.Empty` (on relational persistence), `CorrelationId`, `CausationId`, `MessageId`, and `ProcessType` reject null or whitespace inputs at construction (`ArgumentException` / `ArgumentNullException`).
- **Initiation vs. Continuation Separation**: Calling `ExecuteAsync(..., canInitiate: true)` requires a non-null `initialStateFactory`; calling `ResumeAsync` or `ExecuteAsync(..., canInitiate: false)` requires an existing persisted instance or throws `ProcessNotFoundException`.
- **Transactional Outbox Mandate**: `OutboxProcessDispatcher` requires a non-null `IOutboxTransactionContext` sharing the database transaction used by `IProcessStore<TState>`, throwing `InvalidOperationException` if omitted (`SEC-02`).
- **Directed FSM & Compensation Limits**: `ProcessInstance<TState>.Advance` enforces `IsValidTransition(Status, newStatus)` and `maxCompensations` (default `1000`), and forbids transitioning to `ProcessStatus.Compensated` while uncompensated steps remain (`InvalidProcessTransitionException`).

### (b) Atomicity & Consistency Boundary
- **State + Compensation Log Atomicity**: `IProcessStore<TState>.SaveAsync` commits `StatePayload` and `RecordedCompensationsPayload` in a single atomic SQL statement guarded by `WHERE revision = @ExpectedRevision` (`Revision` CAS).
- **In-Transaction Relational Projections**: `PostgreSqlProcessStore<TState>` executes `IProcessProjectionWriter<TState>.ProjectAsync` inside the exact same `NpgsqlTransaction` as the process state insert/update.
- **External Transaction Enlistment**: Calling `BeginTransactionScope(connection, transaction)` on any relational `IProcessStore<TState>` shares the exact same ADO.NET transaction with `OutboxProcessDispatcher`, guaranteeing zero dual-write between workflow state and outbound `ProcessEffect` messages.
- **No Phantom Effects on Failed Saves**: `ProcessCoordinator<TState>.ExecuteAsync` returns empty `Effects` whenever `SaveResult != ProcessSaveResult.Success` (`WIN-04`).

### (c) Failure Model
- **Expected Domain Failures (Non-Throwing)**: Handlers return `ProcessTransitionResult<TState>.Fail(state, reason, effects)` which transitions `ProcessStatus` to `Failed` and persists it atomically. Callers inspect `ProcessExecutionResult<TState>.IsSuccess` (`SaveResult == Success && Status != Failed`), `IsPersisted`, and `IsBusinessFailure`.
- **Storage Concurrency & Infrastructure Outcomes**: `IProcessStore<TState>.SaveAsync` returns `ProcessSaveResult` (`Success`, `ConcurrencyConflict`, `NotFound`, `PersistenceError`). Transient `ConcurrencyConflict` triggers coordinator retries; exhausted retries throw `ConcurrencyConflictException`.
- **Guard & Contract Violation Exceptions**: `ProcessNotFoundException`, `InvalidProcessTransitionException`, `CompensationFailedException`, and `ArgumentException` signal caller contract violations or unrecoverable infrastructure breaks.
- **Bounded Telemetry & Secret Scrubbing**: `ProcessDiagnostics.RecordProcessFailed` classifies failure reasons into bounded `ProcessFailureCategory` tags and scrubs credentials via `ScrubSensitiveData`.

### (d) Temporal Semantics
- **Deterministic Clock Injection**: All timestamps (`ProcessContext.Now`, `CreatedAt`, `UpdatedAt`, `CompletedAt`, `OutboxMessageMetadata` `deliverAt`) derive from `TimeProvider`, enabling deterministic time-travel testing.
- **Monotonic Revision CAS Tokens**: `Revision` starts at `0` (`None`), inserts at `1` (`Initial`), and increments strictly by `+1` (`Revision.Next()`) on each persisted transition.
- **Jittered Exponential Backoff**: `ProcessCoordinator<TState>.CreateExponentialBackoffStrategy` and `DefaultBackoffStrategy` compute exponential backoff clamped at `2^30` with `RandomNumberGenerator.GetInt32` jitter to avoid thundering-herd retries.
- **Advisory-Locked Stale Sweeping**: `PostgreSqlProcessSweeper<TState>` acquires a transaction-scoped advisory lock (`pg_try_advisory_xact_lock(ComputeAdvisoryLockKey(tableName))`) and queries non-terminal rows where `updated_at <= now - StaleThreshold`, automatically releasing the lock on commit/rollback without lease-expiry races.

### (e) Safety & Liveness Guarantees Under Concurrency & Partial Partitions
- **Safety (Single-Writer Linearizability per Instance)**: Two concurrent workers handling events for the same `ProcessId` cannot both advance from `Revision = N` to `N + 1`; the relational primary key + `Revision` CAS predicate guarantees exactly one writer commits while the loser reloads fresh state and retries.
- **Terminal Idempotency**: Re-delivering an event to an instance in `Completed`, `Compensated`, or `Failed` short-circuits in `ExecuteAsync`/`CompensateAsync` without invoking the handler or mutating state, returning `ProcessSaveResult.Success` with empty effects.
- **Crash Recovery & Checkpointed LIFO Rollback**: Forward transitions persist `CompensationStep` records durably. During `CompensateAsync`, each step executes in strict LIFO order and checkpoints `Compensating` -> `Compensated` (or `Failed` with `CompensationStep.WithFailure`) after each step, invoking optional `onStepCompensated` callbacks immediately after each durable checkpoint (`WIN-07`).
- **Liveness**: Bounded `MaxConcurrencyRetries` prevents infinite retry loops; `PostgreSqlProcessSweeper<TState>` detects stalled `Initialized`, `Running`, `Suspended`, or `Compensating` instances across crashed workers.

---

## 2. Archetype III End-to-End Flow & Per-Transition Contracts

```mermaid
flowchart LR
    S1["1. Event Entry (IProcessCorrelation&lt;TEvent&gt;)"] --> S2["2. Domain Processing (IProcessHandler / ISaga)"]
    S2 --> S3["3. Atomic Persistence (IProcessStore.SaveAsync CAS)"]
    S3 --> S4["4. Sweeper & Scope (BeginConnectionScopeAsync / Sweeper)"]
    S4 --> S5["5. Effect Dispatch (Outbox / Mediator / Events)"]
    S5 --> S6["6. Consumer Ingestion & Terminal Deduplication"]
    S6 --> S7["7. Saga Compensation (CompensateAsync LIFO)"]
    S7 --> S8["8. Terminal Archival & Sweeper Exclusion"]
```

| Stage | Input Type | Responsible Component | Observable Mutation / Effect | Output Type |
|---|---|---|---|---|
| **1. Command/Event Entry** | `TEvent` | `IProcessCorrelation<TEvent>` | Extracts `ProcessId`, `CorrelationId`, and optional `CausationId`; validates non-empty identity. | `(ProcessId, CorrelationId, CausationId?)` |
| **2. Domain Processing** | `(TState, TEvent, ProcessContext)` | `IProcessHandler<TState, TEvent>` | Evaluates pure transition logic without network I/O; produces updated `TState`, next `ProcessStatus`, `ProcessEffect` intents, and `CompensationStep` milestones. | `ProcessTransitionResult<TState>` |
| **3. Atomic Local Persistence** | `ProcessInstance<TState>` | `IProcessStore<TState>` (`PostgreSql`, `SqlServer`, `Sqlite`, `MySql`, `MariaDb`, `Oracle`, `InMemory`) | Executes `INSERT` (`Revision = 1`) or `UPDATE ... WHERE revision = @ExpectedRevision`; runs optional `IProcessProjectionWriter<TState>` in the same transaction. | `ProcessSaveResult` |
| **4. Background Polling / Partitioned Dispatch** | `(TimeProvider, PostgreSqlProcessSweeperOptions)` | `PostgreSqlProcessSweeper<TState>` & `ProcessCoordinator<TState>` | Acquires `pg_try_advisory_xact_lock`, scans stale non-terminal rows (`BatchSize`), or opens a connection lease via `BeginConnectionScopeAsync`. | `PostgreSqlProcessSweepResult` / `IAsyncDisposable` |
| **5. Dispatcher / Outbox Delivery** | `IReadOnlyList<ProcessEffect>` | `OutboxProcessDispatcher`, `MediatorProcessDispatcher`, `EventProcessDispatcher` | Persists effects into `IOutbox` within `IOutboxTransactionContext` (with `deliverAt` for timeouts) or dispatches commands/events in-process. | `ValueTask` |
| **6. Consumer Ingestion & Deduplication** | `TEvent` targeting existing `ProcessId` | `ProcessCoordinator<TState>.ExecuteAsync` | Loads persisted `ProcessInstance<TState>`; short-circuits as idempotent no-op if `Status` is `Completed`, `Compensated`, or `Failed`. | `ProcessExecutionResult<TState>` |
| **7. Saga State Transition / Compensation** | `(ProcessId, TSaga, IReadOnlyList<CompensationStep>?)` | `ProcessCoordinator<TState>.CompensateAsync` & `ICompensationHandler<TState>` | Pops `RecordedCompensations` in reverse LIFO order, checkpoints each step as `Compensating`, invokes `onStepCompensated`, and finalizes as `Compensated` or `Failed`. | `ProcessExecutionResult<TState>` |
| **8. Retention, Dead-Letter & Archival Boundary** | Terminal `ProcessInstance<TState>` | Host Application / `PostgreSqlProcessSchema` | Terminal rows (`Completed`, `Compensated`, `Failed`) carry `CompletedAt != null` and are excluded from sweeper scans. **Scope Boundary**: physical row purge/TTL archival is owned by the host database policy. | Durable terminal record |

---

## 3. Runtime Sequence & State Lifecycle Diagrams

```mermaid
sequenceDiagram
    participant Host as "Host / Consumer"
    participant Coord as "ProcessCoordinator<TState>"
    participant Store as "IProcessStore<TState>"
    participant Handler as "IProcessHandler<TState, TEvent>"
    participant Outbox as "IProcessOutboxDispatcher"

    Host->>Coord: "ExecuteAsync(handler, correlation, evt, canInitiate)"
    Coord->>Store: "BeginConnectionScopeAsync(ct)"
    loop "OCC CAS Retry (MaxConcurrencyRetries)"
        Coord->>Store: "GetByIdAsync(processId, ct)"
        Store-->>Coord: "ProcessInstance<TState>?"
        Coord->>Handler: "HandleAsync(state, evt, context)"
        Handler-->>Coord: "ProcessTransitionResult<TState>"
        Coord->>Store: "SaveAsync(updatedInstance, ct)"
        alt "SaveResult == Success"
            Store-->>Coord: "ProcessSaveResult.Success"
            Coord-->>Host: "ProcessExecutionResult<TState> (Effects)"
        else "SaveResult == ConcurrencyConflict"
            Store-->>Coord: "ProcessSaveResult.ConcurrencyConflict"
            Coord->>Coord: "Delay(backoffStrategy(attempt))"
        end
    end
    Host->>Outbox: "DispatchEffectsAsync(result.Effects, processId, correlationId, causationId, tx, ct)"
```

```mermaid
stateDiagram-v2
    [*] --> Initialized : "ProcessInstance.Create() (Revision = 1)"
    Initialized --> Running : "Advance(Running)"
    Initialized --> Suspended : "Suspend()"
    Initialized --> Completed : "Complete()"
    Initialized --> Compensating : "Compensate()"
    Initialized --> Failed : "Fail()"
    Running --> Running : "Advance(Running)"
    Running --> Suspended : "Suspend()"
    Running --> Completed : "Complete()"
    Running --> Compensating : "Compensate()"
    Running --> Failed : "Fail()"
    Suspended --> Running : "ResumeAsync() -> Advance(Running)"
    Suspended --> Completed : "Complete()"
    Suspended --> Compensating : "Compensate()"
    Suspended --> Failed : "Fail()"
    Compensating --> Compensating : "AdvanceCompensation(Compensating)"
    Compensating --> Compensated : "AdvanceCompensation(Compensated)"
    Compensating --> Failed : "CompensationFailedException / Fail()"
    Completed --> [*]
    Compensated --> [*]
    Failed --> [*]
```
