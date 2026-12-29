# Architecture & Diagrams — EricksonLopez.Processes

Technical architecture and Mermaid 12 diagrams for **EricksonLopez.Processes** (Tier **L4**, Category **A**, **Archetype III — Async Messaging, Distributed Transactions & Sagas**), derived directly from the 16 `src/` projects in `docs/showcase/api-inventory.md`.

---

## 1. Package & Layer Topology (`flowchart TD`)

```mermaid
flowchart TD
    subgraph T0["Tier 0: Pure Contracts (Zero External Dependencies)"]
        ABS["EricksonLopez.Processes.Abstractions (net10.0)"]
    end

    subgraph T1["Tier 1: Core Engine & Roslyn Tooling"]
        CORE["EricksonLopez.Processes (net10.0)"]
        GEN["EricksonLopez.Processes.Generator (netstandard2.0)"]
        ANA["EricksonLopez.Processes.Analyzers (netstandard2.0)"]
    end

    subgraph T2["Tier 2: Host DI, Serialization & Testing"]
        DI["EricksonLopez.Processes.DependencyInjection"]
        STJ["EricksonLopez.Processes.SystemTextJson"]
        TST["EricksonLopez.Processes.Testing"]
    end

    subgraph T3["Tier 3: Effect Dispatch Bridges"]
        EVT["EricksonLopez.Processes.Events"]
        MED["EricksonLopez.Processes.Mediator"]
        OBX["EricksonLopez.Processes.Outbox"]
    end

    subgraph T4["Tier 4: Relational Persistence Providers"]
        PG["EricksonLopez.Processes.Storage.PostgreSql"]
        SS["EricksonLopez.Processes.Storage.SqlServer"]
        SL["EricksonLopez.Processes.Storage.Sqlite"]
        MY["EricksonLopez.Processes.Storage.MySql"]
        MA["EricksonLopez.Processes.Storage.MariaDb"]
        OR["EricksonLopez.Processes.Storage.Oracle"]
    end

    ABS --> CORE
    ABS --> DI
    ABS --> STJ
    ABS --> TST
    ABS --> EVT
    ABS --> MED
    ABS --> OBX
    ABS --> PG
    ABS --> SS
    ABS --> SL
    ABS --> MY
    ABS --> MA
    ABS --> OR
    CORE --> DI
    CORE --> EVT
    CORE --> MED
    CORE --> OBX
```

---

## 2. End-to-End Execution Flow (`flowchart LR`)

```mermaid
flowchart LR
    IN["Incoming Event"] --> CORR["IProcessCorrelation&lt;TEvent&gt;"]
    CORR --> COORD["ProcessCoordinator&lt;TState&gt;"]
    COORD --> STORE_READ["IProcessStore.GetByIdAsync()"]
    STORE_READ --> HANDLER["IProcessHandler&lt;TState, TEvent&gt;"]
    HANDLER --> TRANS["ProcessTransitionResult&lt;TState&gt;"]
    TRANS --> STORE_WRITE["IProcessStore.SaveAsync() (Revision CAS)"]
    STORE_WRITE --> PROJ["IProcessProjectionWriter&lt;TState&gt; (PostgreSQL Tx)"]
    STORE_WRITE --> OUT["ProcessExecutionResult&lt;TState&gt;"]
    OUT --> OBX["OutboxProcessDispatcher"]
    OUT --> MED["MediatorProcessDispatcher"]
    OUT --> EVT["EventProcessDispatcher"]
    COORD --> DIAG["ProcessDiagnostics (ActivitySource & Meter)"]
```

---

## 3. Runtime OCC CAS & Compensation Sequence (`sequenceDiagram`)

```mermaid
sequenceDiagram
    autonumber
    participant Host as "Host Application"
    participant Coord as "ProcessCoordinator<TState>"
    participant Store as "IProcessStore<TState>"
    participant Handler as "IProcessHandler / ICompensationHandler"
    participant Diag as "ProcessDiagnostics"

    Host->>Coord: "ExecuteAsync(handler, correlation, eventMessage, canInitiate)"
    Coord->>Store: "BeginConnectionScopeAsync(ct)"
    loop "OCC Retries (up to MaxConcurrencyRetries)"
        Coord->>Store: "GetByIdAsync(processId, ct)"
        Store-->>Coord: "ProcessInstance<TState>?"
        alt "Instance is terminal (Completed / Compensated / Failed)"
            Coord-->>Host: "ProcessExecutionResult<TState> (Idempotent No-Op)"
        else "Active or New Instance"
            Coord->>Handler: "HandleAsync(state, eventMessage, context)"
            Handler-->>Coord: "ProcessTransitionResult<TState>"
            Coord->>Store: "SaveAsync(updatedInstance, ct)"
            alt "ProcessSaveResult.Success"
                Store-->>Coord: "Success"
                Coord->>Diag: "RecordTransitionDuration()"
                Coord-->>Host: "ProcessExecutionResult<TState> (Effects)"
            else "ProcessSaveResult.ConcurrencyConflict"
                Store-->>Coord: "ConcurrencyConflict"
                Coord->>Diag: "RecordConcurrencyConflict()"
                Coord->>Coord: "Task.Delay(backoffStrategy(attempt))"
            else "ProcessSaveResult.NotFound or PersistenceError"
                Store-->>Coord: "NotFound / PersistenceError"
                Coord-->>Host: "ProcessExecutionResult<TState> (Empty Effects)"
            end
        end
    end
```

---

## 4. Process Lifecycle State Machine (`stateDiagram-v2`)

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

---

## 5. Core Contract Model (`classDiagram`)

```mermaid
classDiagram
    class "IProcess<TState>" {
        <<interface>>
        +ProcessType Type
        +ProcessVersion Version
    }
    class "ISaga<TState>" {
        <<interface>>
    }
    class "IProcessHandler<TState, TEvent>" {
        <<interface>>
        +HandleAsync(state, eventMessage, context) ValueTask~ProcessTransitionResult~
    }
    class "ICompensationHandler<TState>" {
        <<interface>>
        +CompensateAsync(state, action, context) ValueTask~ProcessTransitionResult~
    }
    class "IProcessCoordinator<TState>" {
        <<interface>>
        +ExecuteAsync(...)
        +StartAsync(...)
        +InitiateAsync(...)
        +ResumeAsync(...)
        +CompensateAsync(...)
    }
    class "ProcessCoordinator<TState>" {
        +DefaultBackoffStrategy(attempt)
        +CreateExponentialBackoffStrategy(initialDelay)
    }
    class "IProcessStore<TState>" {
        <<interface>>
        +GetByIdAsync(id, ct)
        +SaveAsync(instance, ct)
        +ExistsAsync(id, ct)
        +GetByCorrelationIdAsync(correlationId, ct)
        +BeginConnectionScopeAsync(ct)
    }

    "IProcess<TState>" <|-- "ISaga<TState>"
    "IProcess<TState>" <|-- "IProcessHandler<TState, TEvent>"
    "IProcessCoordinator<TState>" <|.. "ProcessCoordinator<TState>"
    "ProcessCoordinator<TState>" --> "IProcessStore<TState>"
    "ProcessCoordinator<TState>" --> "IProcessHandler<TState, TEvent>"
    "ProcessCoordinator<TState>" --> "ICompensationHandler<TState>"
```

---

## 6. Error Handling & Recovery Decision Tree (`flowchart TD`)

```mermaid
flowchart TD
    EXEC["ProcessCoordinator.ExecuteAsync()"] --> FOUND{"Instance Exists?"}
    FOUND -- "No & canInitiate=false" --> EX_NF["Throw ProcessNotFoundException"]
    FOUND -- "Yes or canInitiate=true" --> TERM{"Is Terminal Status?"}
    TERM -- "Yes" --> IDEM["Return Success (Idempotent No-Op, Empty Effects)"]
    TERM -- "No" --> SAVE["IProcessStore.SaveAsync()"]
    SAVE -- "Success & Status != Failed" --> OK["IsSuccess=true, IsPersisted=true, Emit Effects"]
    SAVE -- "Success & Status == Failed" --> BIZ_FAIL["IsBusinessFailure=true, IsPersisted=true, RecordProcessFailed()"]
    SAVE -- "ConcurrencyConflict" --> RETRY{"attempt <= MaxConcurrencyRetries?"}
    RETRY -- "Yes" --> BACKOFF["Jittered Exponential Backoff -> Reload & Retry"]
    RETRY -- "No" --> EX_CC["Throw ConcurrencyConflictException"]
    SAVE -- "PersistenceError / NotFound" --> ERR_NO_EFFECT["IsPersisted=false, Return Empty Effects (WIN-04)"]
```

---

## 7. Distributed Systems Invariants (`(a)`–`(e)`) & Scope Boundaries

`EricksonLopez.Processes` intentionally separates deterministic local state coordination from distributed transport delivery so every invariant can be verified without impossible distributed atomicity claims:

### (a) Caller Preconditions
- **Non-Empty Identity Contracts**: `ProcessId.Value != Guid.Empty` (enforced on relational persistence), and `CorrelationId`, `CausationId`, `MessageId`, and `ProcessType` reject null or whitespace inputs; relational stores enforce `MaxIdentifierLength = 128` (`BC-029`).
- **Initiation vs. Continuation Separation**: `StartAsync` / `InitiateAsync` (`canInitiate: true`) require a non-null `initialStateFactory`; `ResumeAsync` / `ExecuteAsync(..., canInitiate: false)` require an existing persisted instance or throw `ProcessNotFoundException`.
- **Mandatory Outbox Transaction**: `OutboxProcessDispatcher` requires a non-null `IOutboxTransactionContext` sharing the database transaction used by `IProcessStore<TState>`, throwing `InvalidOperationException` when omitted (`BC-016`).
- **Directed FSM & Compensation Ceiling**: `ProcessInstance<TState>.Advance` validates `IsValidTransition(Status, newStatus)`, prevents transitioning to `Compensated` while uncompensated steps remain (`BC-017`), and bounds recorded compensations via `MaxCompensations` (default `1000`).

### (b) Atomicity & Consistency Boundary
- **Local Atomic Persistence**: `IProcessStore<TState>.SaveAsync` commits `StatePayload` and `RecordedCompensationsPayload` in a single atomic SQL statement guarded by `WHERE revision = @ExpectedRevision`. In `PostgreSqlProcessStore<TState>`, `IProcessProjectionWriter<TState>` executes inside the exact same `NpgsqlTransaction` (`ADR-046`).
- **Transactional Outbox Enlistment (`Zero Dual-Write`)**: Calling `BeginTransactionScope(connection, transaction)` shares one ADO.NET transaction between `IProcessStore<TState>` and `OutboxProcessDispatcher`.
- **Distributed Honesty Boundary**: `EricksonLopez.Processes` does **not** implement distributed two-phase commit (2PC) across autonomous microservices or message brokers. Outbox enqueueing is atomic with local process state persistence, whereas downstream broker delivery (`Kafka`, `RabbitMQ`, HTTP) remains **at-least-once**; downstream consumers must remain idempotent.
- **No Phantom Effects on Failed Saves**: `ProcessCoordinator<TState>.ExecuteAsync` clears `Effects` whenever `SaveResult != ProcessSaveResult.Success` (`WIN-04`).

### (c) Failure Model (`Result` vs. Fatal Exceptions)
- **Expected Domain Failures (Non-Throwing)**: Returning `ProcessTransitionResult<TState>.Fail(...)` persists `ProcessStatus.Failed` atomically and yields `ProcessExecutionResult<TState>` with `IsPersisted == true`, `IsBusinessFailure == true`, and `IsSuccess == false` (`BC-015`).
- **Checkpointed Compensation Outcomes**: `ProcessCoordinator<TState>.CompensateAsync` persists `ProcessStatus.Failed` (recording `CompensationStep.WithFailure`) and returns `ProcessExecutionResult<TState>` instead of throwing `CompensationFailedException` (`ADR-041`).
- **Concurrency & Contract Exceptions**: Exhausted OCC retries throw `ConcurrencyConflictException`; missing continuation targets throw `ProcessNotFoundException`; illegal FSM transitions throw `InvalidProcessTransitionException`; invalid inputs throw `ArgumentException`.

### (d) Temporal, Lease, Timeout & Concurrency Semantics
- **Deterministic Clocks & Monotonic Revisions**: All timestamps derive from `TimeProvider`; `Revision` starts at `1` (`Initial`) and increments strictly by `+1` per committed write.
- **Jittered Exponential Backoff**: `ProcessCoordinator<TState>` clamps exponential backoff at `2^30` with `RandomNumberGenerator.GetInt32` jitter (`DefaultBackoffStrategy` / `CreateExponentialBackoffStrategy`).
- **Timeouts vs. Leases**: `ProcessEffect.ScheduleTimeout` is a declarative intent. `MediatorProcessDispatcher` and `EventProcessDispatcher` schedule delayed timeouts in non-blocking background `TimeProvider` tasks (`BC-031`, non-durable across process restarts), whereas durable long-horizon timeouts require `OutboxProcessDispatcher` (`deliverAt`) or an external scheduler.
- **Advisory-Locked Recovery**: `PostgreSqlProcessSweeper<TState>` uses transaction-scoped PostgreSQL advisory locks (`pg_try_advisory_xact_lock`) to coordinate multi-replica stale sweeps without distributed Redis/Redlock lease daemons.

### (e) Safety & Liveness Guarantees
- **Safety**: Single-writer linearizability per `ProcessId` via `Revision` CAS; terminal state idempotency (`Completed`, `Compensated`, `Failed` short-circuit with `Success` and empty effects); checkpointed LIFO compensation with `onStepCompensated` callbacks after each durable commit (`WIN-07`).
- **Liveness**: Bounded `MaxConcurrencyRetries` prevents infinite retry loops; `PostgreSqlProcessSweeper<TState>` recovers stalled non-terminal rows after `StaleThreshold`; broker partitioning by `CorrelationId` minimizes OCC contention.

---

## 8. Package TFM, Native AOT & Trimming Matrix

| Package | TFM | `IsAotCompatible` | `EnableTrimAnalyzer` | Native AOT Status |
|---|---|---:|---:|---|
| `EricksonLopez.Processes.Abstractions` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Generator` | `netstandard2.0` | `false` | `false` | **N/A** (Roslyn compiler host) |
| `EricksonLopez.Processes.Analyzers` | `netstandard2.0` | `false` | `false` | **N/A** (Roslyn compiler host) |
| `EricksonLopez.Processes.DependencyInjection` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.SystemTextJson` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Events` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Mediator` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Outbox` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Storage.PostgreSql` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Storage.Sqlite` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Storage.MySql` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Storage.MariaDb` | `net10.0` | `true` | `true` | **Full** |
| `EricksonLopez.Processes.Storage.SqlServer` | `net10.0` | `true` | `true` | **Partial** (`EX-AOT-PARTIAL`: `Microsoft.Data.SqlClient` driver reflection/SNI) |
| `EricksonLopez.Processes.Storage.Oracle` | `net10.0` | `false` | `false` | **Incompatible** (`BC-019`: `Oracle.ManagedDataAccess.Core` JIT-only) |
| `EricksonLopez.Processes.Testing` | `net10.0` | `true` | `true` | **Full** |
