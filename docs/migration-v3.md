# Migration Guide: v2.0.0 to v3.0.0 (`EricksonLopez.Processes`)

This guide consolidates all breaking changes (`BC-015` through `BC-036`), dependency upgrades, and new production capabilities introduced between the published **`2.0.0`** baseline (`e4e4d3c`) and **`3.0.0`** (`2026-12-29`).

---

## Summary of Breaking Changes (`v2.0.0` -> `v3.0.0`)

| ID | Category | Component | Summary |
|---|---|---|---|
| **BC-015** | Behavioral | `ProcessExecutionResult<TState>.IsSuccess` | Returns `false` when persisted `Instance.Status == ProcessStatus.Failed`; added `IsPersisted` and `IsBusinessFailure`. |
| **BC-016** | Security / Runtime | `OutboxProcessDispatcher` | Throws `InvalidOperationException` when `IOutboxTransactionContext` (`transaction`) is `null`. |
| **BC-017** | Behavioral / FSM | `ProcessInstance<TState>` | Validates full directed lifecycle graph (`IsValidTransition`), uncompensated `Compensated` guard, and constructor `ProcessStatus` domain (`0..6`). |
| **BC-018** | Telemetry | `ProcessDiagnostics` | Replaces `"error.reason"` metric tag with bounded `ProcessFailureCategory` (`"error.category"` / `"error.type"`), scrubs active `Activity` events, and sets `InstrumentationVersion = "3.0.0"`. |
| **BC-019** | Compatibility / AOT | `EricksonLopez.Processes.Storage.Oracle` | Sets `IsTrimmable=false` and `IsAotCompatible=false` due to `Oracle.ManagedDataAccess.Core` reflection (`EX-AOT-PARTIAL`). |
| **BC-020** | Compile-Time / Binary | `EricksonLopez.Processes` -> `Abstractions` | Relocated seven core contracts (`IProcess<T>`, `IProcessHandler<T,TEvent>`, `ISaga<T>`, `ICompensationHandler<T>`, `ProcessContext`, `ProcessTransitionResult<T>`, `ProcessExecutionResult<T>`) to `EricksonLopez.Processes.Abstractions`. |
| **BC-021** | Binary ABI (`CP0002`) | `CompensationStep`, `AdvanceCompensation` | Added optional parameters (`failureReason`/`failedAt` and `updatedCompensations`) without preserving narrower binary overloads. |
| **BC-022** | Binary ABI (`CP0002`) | `MediatorProcessDispatcher` | Expanded constructor to 3 parameters adding `MediatorProcessDispatcherOptions? options = null`. |
| **BC-023** | Compile-Time (`CS0535`) | `IProcessOutboxDispatcher` | Added `DispatchBatchAsync(IEnumerable<ProcessEffect>, ProcessId, IOutboxTransactionContext, CancellationToken)` without a default interface implementation. |
| **BC-024** | Analyzers / Packaging | `ProcessTransitionAnalyzer` (`PROC003`) | Added default-enabled `Warning` rule `PROC003` for non-terminating processes and packed exclusively under `analyzers/dotnet/cs`. |
| **BC-025** | Source Generator | `ProcessSourceGenerator` | Bound strictly to `EricksonLopez.Processes.Abstractions` attributes, skipped `abstract`/generic classes, and suppressed `AddGeneratedProcesses()` when `IServiceCollection` is unreferenced. |
| **BC-026** | Serialization / Limits | `SystemTextJsonProcessStateSerializer<TState>` | 1-parameter constructor now enforces `DefaultMaxPayloadSizeBytes` (`65_536` bytes / 64 KB) instead of unlimited (`null`). |
| **BC-027** | Serialization / Validation | System.Text.Json Converters | `CausationIdJsonConverter`, `CorrelationIdJsonConverter`, `MessageIdJsonConverter`, and `ProcessTypeJsonConverter` throw `JsonException` on empty/whitespace JSON strings. |
| **BC-028** | Storage / Schema | Relational SQL Stores | PostgreSQL, SQL Server, MySQL, MariaDB, and Oracle queries require the `recorded_compensations` / `RecordedCompensations` / `RECORDED_COMPENSATIONS` column. |
| **BC-029** | Storage / Validation | All 6 Relational Stores | Enforces `ProcessId != Guid.Empty` and `MaxIdentifierLength = 128` on `ProcessType` and `CorrelationId` (`ArgumentException`). |
| **BC-030** | Storage / Security | `SqliteProcessStore<TState>` | Expanded constructor to 5 parameters (`allowedRootDirectory = null`) and validates connection string paths via `SqliteStorageSecurityValidator`. |
| **BC-031** | Behavioral / Dispatch | `MediatorProcessDispatcher`, `EventProcessDispatcher` | Batch `DispatchEffectsAsync` executes delayed `ScheduleTimeout` effects asynchronously in background tasks rather than blocking inline. |
| **BC-032** | Behavioral / Engine | `ProcessCoordinator<TState>` | Suppresses phantom effects when persistence fails (`WIN-04`), short-circuits `Completed` in `CompensateAsync`, and honors `explicitSteps` fallback when storage has no steps. |
| **BC-033** | Engine / Validation | `ProcessStateMigrationPipeline` | Enforces `initialVersion >= 1`, strictly increasing step versions, and exact `Build<TFrom>()` initial-state type matching. |
| **BC-034** | Behavioral / Hashing | `CompositeCorrelationKey` | Escapes `\` and `:` characters in key parts, changing `Value` and `ToCorrelationId()` GUIDs for parts containing `:` or `\`. |
| **BC-035** | Testing / CAS Parity | `InMemoryProcessStore<TState>` | Returns `NotFound` when saving non-existent instances with `Revision != 1`, and `ConcurrencyConflict` when updating existing instances with `Revision == 1`. |
| **BC-036** | Dependencies | Upstream `EricksonLopez.*` | Upgraded `Events.Contracts` (`3.0.0`), `Mediator` (`3.0.0`), `Outbox` (`4.0.0`), and `Outbox.Testing` (`4.0.0`). |

---

## 1. Core Contracts & Binary ABI (`BC-020`, `BC-021`, `BC-022`, `BC-030`)

1. Add `using EricksonLopez.Processes.Abstractions;` wherever `IProcess<TState>`, `IProcessHandler<TState, TEvent>`, `ISaga<TState>`, `ICompensationHandler<TState>`, `ProcessContext`, `ProcessTransitionResult<TState>`, or `ProcessExecutionResult<TState>` are referenced.
2. Recompile all downstream libraries and host applications against `3.0.0` so CLR binary calls bind to the expanded `CompensationStep`, `AdvanceCompensation`, `MediatorProcessDispatcher`, and `SqliteProcessStore<TState>` signatures.

---

## 2. Result Semantics, Coordinator & FSM Invariants (`BC-015`, `BC-017`, `BC-032`, `BC-033`, `BC-034`, `BC-035`)

```csharp
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

var result = await coordinator.ExecuteAsync(handler, correlation, @event, ct: cancellationToken);

if (result.IsBusinessFailure)
{
    logger.LogWarning("Process failed cleanly (persisted={Persisted}): {Reason}", result.IsPersisted, result.FailureReason);
}

if (result.IsPersisted && result.Effects.Count > 0)
{
    await dispatcher.DispatchEffectsAsync(result.Effects, result.Instance.Id, outboxTxContext, cancellationToken);
}
```

- **FSM Transitions (`BC-017`)**: Model iterative steps within `ProcessStatus.Running` (or `Suspended -> Running`) rather than backward transitions to `Initialized`.
- **Migration Pipelines (`BC-033`)**: Start at `ProcessVersion.From(1)`, use strictly increasing target versions in `AddStep`, and invoke `Build<TInitialState>()` with the exact initial state type.
- **Composite Keys (`BC-034`)**: Drain or migrate in-flight process keys containing `:` or `\` before upgrading, as canonical escaping changes `CompositeCorrelationKey.Value` and `ToCorrelationId()` hashes.
- **In-Memory Tests (`BC-035`)**: Seed new test instances at `Revision.Initial` (`1`) via `ProcessInstance<TState>.Create(...)`.

---

## 3. Outbox, Mediator, Events & Dependency Upgrades (`BC-016`, `BC-023`, `BC-031`, `BC-036`)

- Always pass an active non-null `IOutboxTransactionContext` to `OutboxProcessDispatcher` (`BC-016`), and implement `DispatchBatchAsync` on custom `IProcessOutboxDispatcher` implementations (`BC-023`).
- In batch `DispatchEffectsAsync`, delayed `ScheduleTimeout` effects run via background `TimeProvider` tasks; subscribe to `OnBackgroundDispatchError` on `MediatorProcessDispatcher` / `EventProcessDispatcher` (`BC-031`).
- Upgrade `EricksonLopez.Events.Contracts` (`3.0.0`), `EricksonLopez.Mediator` (`3.0.0`), `EricksonLopez.Outbox` (`4.0.0`), and `EricksonLopez.Outbox.Testing` (`4.0.0`) (`BC-036`).

---

## 4. Serialization, Analyzers, Telemetry & Relational Storage (`BC-018`, `BC-019`, `BC-024`–`BC-030`)

- **Payload Size Limit (`BC-026`)**: Pass an explicit `maxPayloadSizeBytes` to `SystemTextJsonProcessStateSerializer<TState>` if state payloads exceed `65_536` bytes (64 KB), and catch `JsonException` for malformed identifier tokens (`BC-027`).
- **Analyzers & Generator (`BC-024`, `BC-025`)**: Ensure all `[ProcessDefinition]`/`[SagaDefinition]` types have a reachable terminal transition (`Complete`, `Fail`, or `Compensated`) to satisfy `PROC003`, and reference `Microsoft.Extensions.DependencyInjection.Abstractions` where `AddGeneratedProcesses()` is consumed.
- **Database Schema & Security (`BC-028`, `BC-029`, `BC-030`)**: Add `recorded_compensations` / `RecordedCompensations` / `RECORDED_COMPENSATIONS` to existing relational tables, ensure `ProcessType`/`CorrelationId` fit within `128` characters, supply `allowedRootDirectory` for file-based SQLite databases, and select PostgreSQL/SQL Server/SQLite/MySQL/MariaDB instead of Oracle (`BC-019`) for Native AOT hosts.
- **Telemetry (`BC-018`)**: Migrate `processes.failed` metric queries from `"error.reason"` to `"error.category"` / `"error.type"`.

---

## 5. New in `v3.0.0`: PostgreSQL Relational Projections, GIN Index & Advisory Sweeper (`ADR-046`)

`EricksonLopez.Processes.Storage.PostgreSql` adds:
- `IProcessProjectionWriter<TState>` — executes custom relational projection SQL inside the exact same PostgreSQL transaction as `PostgreSqlProcessStore<TState>` (`AddPostgreSqlProcessProjectionWriter<TState, TWriter>()`).
- `PostgreSqlProcessSchema.GenerateSchemaDdl(...)` / `EnsureSchemaAsync(...)` — includes `USING GIN (state_payload)` (`idx_*_state_payload_gin`) alongside correlation and status indexes.
- `PostgreSqlProcessSweeper<TState>` — uses `pg_try_advisory_xact_lock` to coordinate multi-replica recovery of stale non-terminal instances (`AddPostgreSqlProcessSweeper<TState>()`).
