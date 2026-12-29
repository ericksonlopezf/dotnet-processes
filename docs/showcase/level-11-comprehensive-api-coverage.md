<!-- Copyright © Erickson Lopez. MIT License. -->
# Showcase — Level 11: Comprehensive Public API Coverage Gate

**Level 11** closes every remaining semantic gap across the 16 packages of `EricksonLopez.Processes`, exercising secondary overloads, serialization hooks, storage transaction/connection scope contracts, advisory-lock sweeping options, and shared testing doubles while preserving clean pedagogical focus in Levels 00–10.

---

## Covered Components

1. **AOT Compensation Serialization (`CompensationStepJsonSerializer`)**:
   - `RegisterPayloadTypeInfo<TPayload>(JsonTypeInfo<TPayload>)`
   - `RegisterSerializerOptions(JsonSerializerOptions)`
   - `TryResolveTypeInfo(Type, out JsonTypeInfo?)`
   - `TryConvertPayload<T>(object?, out T?)`
2. **Checkpointed Saga Compensation & Coordinator Lifecycles**:
   - `ProcessCoordinator<TState>.CompensateAsync(ProcessId, TSaga, Func<ProcessInstance<TState>, IReadOnlyList<ProcessEffect>, CancellationToken, ValueTask>?, CancellationToken)` (`WIN-07` checkpointed effect callback).
   - Explicit `StartAsync`, `InitiateAsync`, and `ResumeAsync` semantic paths on `IProcessCoordinator<TState>`.
3. **Fault Injection & Testing Doubles (`EricksonLopez.Processes.Testing`)**:
   - `FaultInjectingProcessStore<TState>` (`ForcedGetByCorrelationIdResult`, `ForcedExistsResult`, `ExceptionToThrowOn*`).
   - Built-in test doubles (`TestCounterState`, `TestIncrementEvent`, `TestIncrementCorrelation`, `SharedStorageTestJsonContext`).
4. **Storage Dialects, Schema Provisioning & PostgreSQL Sweeper**:
   - Quoted table name checks across PostgreSQL, SQL Server, SQLite, MySQL, MariaDB, and Oracle stores.
   - `BeginTransactionScope(...)` and `BeginConnectionScopeAsync(...)` contract verification.
   - `PostgreSqlProcessSchema.GenerateSchemaDdl(...)`, `GenerateStatePayloadGinIndexDdl(...)`, `PostgreSqlProcessSweeperOptions`, `PostgreSqlProcessSweeper<TState>.ComputeAdvisoryLockKey(...)`, and `PostgreSqlProcessSweepResult`.

---

## Coverage Completeness Flow

```mermaid
flowchart LR
    INV["API Inventory (16 Packages)"] -->|"Pedagogical Core"| L00["Levels 00 - 10"]
    INV -->|"Overloads & Storage Hooks"| L11["Level 11 Coverage Gate"]
    L00 --> SCAN["ShowcaseCoverageScanner (100.00%)"]
    L11 --> SCAN
```

---

## Showcase Execution

Executable code: `samples/EricksonLopez.Processes.Showcase/Levels/Level11_ComprehensiveApiCoverage.cs`

```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase -- --level=11
```
