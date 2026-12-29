<!-- Copyright © Erickson Lopez. MIT License. -->
# Troubleshooting & Diagnostics — EricksonLopez.Processes

Roslyn analyzer rules, runtime exception remediation, and OpenTelemetry monitoring reference for `EricksonLopez.Processes`.

---

## 1. Roslyn Analyzer Rules Reference (`EricksonLopez.Processes.Analyzers`)

| Rule ID | Severity | Cause | Recommended Resolution |
| :--- | :---: | :--- | :--- |
| **`PROC001`** | `Warning` | `[ProcessDefinition]` or `[SagaDefinition]` class defines no `IProcessHandler<,>` or `[ProcessHandler(canInitiate: true)]` entry point. | Implement `IProcessHandler<TState, TInitialEvent>` and annotate the initiating handler method with `[ProcessHandler(canInitiate: true)]`. |
| **`PROC002`** | `Info` | `[SagaDefinition]` class does not implement `ICompensationHandler<TState>`. | Implement `ICompensationHandler<TState>` (or switch to `[ProcessDefinition]` if the workflow is forward-only). |
| **`PROC003`** | `Warning` | Non-terminal transitions (`Advance` / `Suspend`) lack any reachable terminal path (`Complete` / `Fail` / `Compensated`). | Add at least one terminal handler path or terminal edge so instances cannot stall indefinitely. |

---

## 2. Operational Exceptions & Remediation

### `ConcurrencyConflictException`
- **Cause**: Competing workers updated the same process instance concurrently, mismatching the monotonic `Revision` token beyond `ProcessCoordinatorOptions.MaxConcurrencyRetries`.
- **Remediation**:
  1. Increase `MaxConcurrencyRetries` (default `3`) and tune `InitialBackoffDelay` (default `50 ms`, jittered exponential backoff) in `ProcessCoordinatorOptions`.
  2. Partition message broker consumers by `CorrelationId` so sequential events for a process route to a single worker shard.

### `ProcessNotFoundException`
- **Cause**: `ExecuteAsync(..., canInitiate: false)`, `ResumeAsync`, or `CompensateAsync` targeted an absent `ProcessId` / `CorrelationId`.
- **Remediation**:
  1. Ensure the initiating event executed cleanly with `StartAsync` / `canInitiate: true` prior to continuation events.
  2. Configure broker retry/deferral policies for out-of-order message arrival.

### `InvalidProcessTransitionException`
- **Cause**: Code attempted an illegal FSM transition (such as mutating a terminal `Completed`, `Compensated`, or `Failed` instance).
- **Remediation**: Inspect `CurrentStatus` and `AttemptedStatus`; validate multi-branch workflows at startup with `ProcessDefinitionBuilder<TState>.ValidateGraph()`.

### `CompensationFailedException` / `ProcessStatus.Failed` in `CompensateAsync`
- **Cause**: A step in `ICompensationHandler<TState>.CompensateAsync` returned `ProcessTransitionResult<TState>.Fail(...)` or threw an unhandled exception.
- **Remediation**: `ProcessCoordinator<TState>.CompensateAsync` persists `ProcessStatus.Failed` and returns `ProcessExecutionResult<TState>` (`IsBusinessFailure == true`, `IsPersisted == true`) rather than throwing (`ADR-041`). Inspect `result.FailureReason`, route manually or to DLQ, and throw `CompensationFailedException` explicitly if your host requires an exception signal.

---

## 3. Native AOT & Storage Diagnostics

- **Trimming / AOT JSON Errors (`IL2026` / `IL3050`)**: Always supply a source-generated `JsonTypeInfo<TState>` from a `JsonSerializerContext` to `SystemTextJsonProcessStateSerializer<TState>` and include `[JsonSerializable]` attributes for every `CompensationStep` payload type.
- **SQL Server Cross-Platform TLS**: Call `SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(connectionString)` at startup on Linux containers to verify `Encrypt` / `TrustServerCertificate` flags.
- **SQLite Traversal Guard**: Supply `allowedRootDirectory` in `SqliteStorageOptions` / `SqliteProcessStore<TState>` to enforce `SqliteStorageSecurityValidator.SanitizeAndValidatePath`.

---

## 4. Observability & OpenTelemetry (`ProcessDiagnostics`)

- **Source & Meter Name**: `ProcessDiagnostics.SourceName` (`"EricksonLopez.Processes"`, version `"3.0.0"`).
- **Counters & Histogram**:
  - `processes.started` (`count`)
  - `processes.completed` (`count`)
  - `processes.failed` (`count`, tagged with bounded `ProcessFailureCategory`)
  - `processes.compensated` (`count`)
  - `processes.concurrency_conflicts` (`count`)
  - `processes.transition.duration` (`ms`)
- **Secret Scrubbing**: `ProcessDiagnostics.ScrubSensitiveData(...)` automatically redacts passwords, tokens, and API keys (`[REDACTED]`).
