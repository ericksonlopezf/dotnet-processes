# Changelog

All notable changes to the `EricksonLopez.Processes` project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [3.0.0] - 2026-12-29
### Breaking Changes

- **BC-015: `ProcessExecutionResult<TState>.IsSuccess` Rejects Persisted `ProcessStatus.Failed`**:
  - **Component**: `ProcessExecutionResult<TState>.IsSuccess` (`src/EricksonLopez.Processes.Abstractions/Results/ProcessExecutionResult.cs:43-54`)
  - **Previous State**: `IsSuccess` evaluated `SaveResult == ProcessSaveResult.Success`, returning `true` even when the domain workflow transitioned to `ProcessStatus.Failed` (`ProcessTransitionResult<TState>.Fail(...)`).
  - **Current State**: `IsSuccess` evaluates `SaveResult == ProcessSaveResult.Success && Instance.Status != ProcessStatus.Failed`; added `IsPersisted` (`SaveResult == ProcessSaveResult.Success`) and `IsBusinessFailure` (`SaveResult == ProcessSaveResult.Success && Instance.Status == ProcessStatus.Failed`).
  - **Impact**: Callers checking `result.IsSuccess` to verify storage persistence of failed transitions now receive `false` when `Instance.Status == ProcessStatus.Failed`.
  - **Migration**: Inspect `result.IsPersisted` when verifying storage persistence regardless of business outcome, and inspect `result.IsBusinessFailure` / `result.FailureReason` for persisted domain failures.
    ```csharp
    // Before
    using EricksonLopez.Processes;
    if (result.IsSuccess && result.Instance.Status == ProcessStatus.Failed)
    {
        logger.LogWarning("Failed: {Reason}", result.FailureReason);
    }

    // After
    using EricksonLopez.Processes.Abstractions;
    if (result.IsBusinessFailure)
    {
        logger.LogWarning("Failed (persisted={Persisted}): {Reason}", result.IsPersisted, result.FailureReason);
    }
    ```

- **BC-016: Mandatory Non-Null `IOutboxTransactionContext` Guard in `OutboxProcessDispatcher`**:
  - **Component**: `OutboxProcessDispatcher` (`src/EricksonLopez.Processes.Outbox/OutboxProcessDispatcher.cs:68-73,114-119,175-180`)
  - **Previous State**: Calling `DispatchEffectsAsync`, `DispatchEffectAsync`, or `DispatchBatchAsync` with `transaction: null` was permitted and wrote outbox messages outside an ambient database transaction.
  - **Current State**: Throws `InvalidOperationException` whenever `transaction is null`, enforcing atomic persistence between process state and outbox effects.
  - **Impact**: Callers invoking `OutboxProcessDispatcher` without supplying a non-null `IOutboxTransactionContext` fail at runtime with `InvalidOperationException`.
  - **Migration**: Always pass the active `IOutboxTransactionContext` sharing the database transaction used to persist `ProcessInstance<TState>`.
    ```csharp
    // Before
    using EricksonLopez.Processes.Outbox;
    await dispatcher.DispatchEffectsAsync(result.Effects, result.Instance.Id, transaction: null, ct);

    // After
    using EricksonLopez.Outbox.Persistence;
    using EricksonLopez.Processes.Outbox;
    await dispatcher.DispatchEffectsAsync(result.Effects, result.Instance.Id, outboxTxContext, ct);
    ```

- **BC-017: Directed FSM Lifecycle Transition Validation and Enum Domain Guard in `ProcessInstance<TState>`**:
  - **Component**: `ProcessInstance<TState>.Advance`, `IsValidTransition`, and constructor (`src/EricksonLopez.Processes.Abstractions/State/ProcessInstance.cs:100-103,178-239`)
  - **Previous State**: `Advance` only blocked transitions out of terminal states (`BC-002`), permitting backward or invalid non-terminal transitions such as `Running -> Initialized` or `Compensating -> Running`, and the constructor did not reject undefined `ProcessStatus` values.
  - **Current State**: Enforces `IsValidTransition(Status, newStatus)` across the entire directed lifecycle graph, blocks transitioning to `ProcessStatus.Compensated` while uncompensated steps remain (`InvalidProcessTransitionException`), and throws `ArgumentOutOfRangeException` for undefined `ProcessStatus` enum values in the constructor.
  - **Impact**: Workflows executing backward status transitions (such as `Running -> Initialized` or `Compensating -> Running`) or passing unvalidated integer casts to `ProcessInstance<TState>` throw `InvalidProcessTransitionException` or `ArgumentOutOfRangeException`.
  - **Migration**: Model iterative steps within `ProcessStatus.Running` (or `Suspended -> Running`) and pass defined `ProcessStatus` values.
    ```csharp
    // Before
    using EricksonLopez.Processes.Abstractions;
    ProcessInstance<OrderState> next = instance.Advance(nextState, ProcessStatus.Initialized, now);

    // After
    using EricksonLopez.Processes.Abstractions;
    ProcessInstance<OrderState> next = instance.Advance(nextState, ProcessStatus.Running, now);
    ```

- **BC-018: Bounded `ProcessFailureCategory` Metric Tags, Scrubbed Trace Events, and `3.0.0` Instrumentation Version**:
  - **Component**: `ProcessDiagnostics.RecordProcessFailed` and `ProcessFailureCategory` (`src/EricksonLopez.Processes/Diagnostics/ProcessDiagnostics.cs:22-135`)
  - **Previous State**: `ProcessesFailedCounter` attached the raw `reason` string directly under an unbounded `"error.reason"` metric tag and emitted `ActivitySource` / `Meter` version `"2.0.0"`.
  - **Current State**: Classifies failure reasons into a bounded `ProcessFailureCategory` enum emitted under `"error.category"` and `"error.type"` metric tags, scrubs credentials in active `Activity` events, and sets `InstrumentationVersion` to `"3.0.0"`.
  - **Impact**: OpenTelemetry/Prometheus dashboards and alert queries filtering `processes.failed` by `"error.reason"` or `meter.Version == "2.0.0"` no longer match.
  - **Migration**: Update metric queries and alert rules to filter by `"error.category"` / `"error.type"` and pass `ProcessFailureCategory` directly when recording failures.
    ```csharp
    // Before
    using EricksonLopez.Processes;
    ProcessDiagnostics.RecordProcessFailed("order.fulfillment", 1, "Timeout waiting for payment");

    // After
    using EricksonLopez.Processes;
    ProcessDiagnostics.RecordProcessFailed("order.fulfillment", 1, ProcessFailureCategory.Timeout);
    ```

- **BC-019: Disabled Native AOT and Trimming Metadata on `EricksonLopez.Processes.Storage.Oracle`**:
  - **Component**: `EricksonLopez.Processes.Storage.Oracle` (`src/EricksonLopez.Processes.Storage.Oracle/EricksonLopez.Processes.Storage.Oracle.csproj:4-8`)
  - **Previous State**: Inherited `<IsTrimmable>true</IsTrimmable>` and `<IsAotCompatible>true</IsAotCompatible>` from `Directory.Build.props` despite `Oracle.ManagedDataAccess.Core` relying on reflection-heavy internal marshaling.
  - **Current State**: Explicitly sets `<IsTrimmable>false</IsTrimmable>`, `<IsAotCompatible>false</IsAotCompatible>`, `<EnableTrimAnalyzer>false</EnableTrimAnalyzer>`, and `<EnableAotAnalyzer>false</EnableAotAnalyzer>`.
  - **Impact**: Native AOT hosts (`<PublishAot>true</PublishAot>`) referencing `EricksonLopez.Processes.Storage.Oracle` emit AOT/trimming incompatibility diagnostics.
  - **Migration**: Use PostgreSQL, SQL Server, SQLite, MySQL, or MariaDB process stores for Native AOT deployments, or run Oracle workloads on standard JIT hosts.
    ```csharp
    // Before
    using EricksonLopez.Processes.Storage.Oracle;
    services.AddOracleProcessStore<OrderState>(connectionString); // In PublishAot=true host

    // After
    using EricksonLopez.Processes.Storage.PostgreSql;
    services.AddPostgreSqlProcessStore<OrderState>(connectionString);
    ```

- **BC-020: Relocation and Namespace Consolidation of Seven Core Contracts to `EricksonLopez.Processes.Abstractions`**:
  - **Component**: `EricksonLopez.Processes` and `EricksonLopez.Processes.Abstractions` (`src/EricksonLopez.Processes/EricksonLopez.Processes.csproj:14-45`)
  - **Previous State**: `IProcess<TState>`, `IProcessHandler<TState, TEvent>`, `ISaga<TState>`, `ICompensationHandler<TState>`, `ProcessContext`, `ProcessTransitionResult<TState>`, and `ProcessExecutionResult<TState>` were defined in `EricksonLopez.Processes.dll` under namespace `EricksonLopez.Processes`.
  - **Current State**: Moved all seven contracts into `EricksonLopez.Processes.Abstractions.dll` under namespace `EricksonLopez.Processes.Abstractions` (with `[TypeForwardedTo]` pointing to `EricksonLopez.Processes.Abstractions.*`).
  - **Impact**: Precompiled binaries referencing those types in `EricksonLopez.Processes` fail with `TypeLoadException` / `MissingMethodException`, and source files omitting `using EricksonLopez.Processes.Abstractions;` fail compilation (`CS0246`).
  - **Migration**: Add `using EricksonLopez.Processes.Abstractions;` to workflow and handler files and recompile all downstream assemblies against `3.0.0`.
    ```csharp
    // Before
    using EricksonLopez.Processes;
    public sealed class OrderHandler : IProcessHandler<OrderState, OrderPlaced>
    {
        public ValueTask<ProcessTransitionResult<OrderState>> HandleAsync(
            OrderState state, OrderPlaced @event, ProcessContext context) => default;
    }

    // After
    using EricksonLopez.Processes.Abstractions;
    public sealed class OrderHandler : IProcessHandler<OrderState, OrderPlaced>
    {
        public ValueTask<ProcessTransitionResult<OrderState>> HandleAsync(
            OrderState state, OrderPlaced @event, ProcessContext context) => default;
    }
    ```

- **BC-021: Binary ABI Signature Expansions on `CompensationStep` Constructor and `ProcessInstance<TState>.AdvanceCompensation`**:
  - **Component**: `CompensationStep` (`src/EricksonLopez.Processes.Abstractions/Compensation/CompensationStep.cs:52-65`) and `ProcessInstance<TState>.AdvanceCompensation` (`src/EricksonLopez.Processes.Abstractions/State/ProcessInstance.cs:251-255`)
  - **Previous State**: `CompensationStep` exposed a 3-parameter constructor and `AdvanceCompensation` exposed a 3-parameter method without optional failure/compensation arguments.
  - **Current State**: Replaced `CompensationStep..ctor` with a 5-parameter signature adding `string? failureReason = null, DateTimeOffset? failedAt = null`, and replaced `AdvanceCompensation` with a 4-parameter signature adding `IReadOnlyList<CompensationStep>? updatedCompensations = null`.
  - **Impact**: Precompiled consumers calling the 3-parameter constructor or method signatures throw `MissingMethodException` at runtime until recompiled against `3.0.0`.
  - **Migration**: Recompile all assemblies referencing `EricksonLopez.Processes.Abstractions` against `3.0.0`, or supply the new optional parameters explicitly.
    ```csharp
    // Before
    using EricksonLopez.Processes.Abstractions;
    var step = new CompensationStep("ChargePayment", payload, now);
    var next = instance.AdvanceCompensation(state, ProcessStatus.Compensated, now);

    // After
    using EricksonLopez.Processes.Abstractions;
    var step = new CompensationStep("ChargePayment", payload, now, failureReason: null, failedAt: null);
    var next = instance.AdvanceCompensation(state, ProcessStatus.Compensated, now, updatedCompensations: null);
    ```

- **BC-022: Binary ABI Constructor Signature Expansion on `MediatorProcessDispatcher`**:
  - **Component**: `MediatorProcessDispatcher` (`src/EricksonLopez.Processes.Mediator/MediatorProcessDispatcher.cs:31-42`)
  - **Previous State**: `MediatorProcessDispatcher` exposed a 2-parameter constructor `(IMediator mediator, TimeProvider? timeProvider = null)`.
  - **Current State**: Replaced with a 3-parameter constructor `(IMediator mediator, TimeProvider? timeProvider = null, MediatorProcessDispatcherOptions? options = null)`.
  - **Impact**: Precompiled callers directly instantiating `MediatorProcessDispatcher` throw `MissingMethodException` until recompiled against `3.0.0`.
  - **Migration**: Recompile callers against `3.0.0` or pass `MediatorProcessDispatcherOptions` (or `null`) explicitly.
    ```csharp
    // Before
    using EricksonLopez.Mediator;
    using EricksonLopez.Processes.Mediator;
    var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);

    // After
    using EricksonLopez.Mediator;
    using EricksonLopez.Processes.Mediator;
    var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System, new MediatorProcessDispatcherOptions());
    ```

- **BC-023: `IProcessOutboxDispatcher.DispatchBatchAsync` Interface Addition Without Default Implementation**:
  - **Component**: `IProcessOutboxDispatcher` (`src/EricksonLopez.Processes.Outbox/IProcessOutboxDispatcher.cs:90-94`)
  - **Previous State**: `IProcessOutboxDispatcher` declared only single-effect `DispatchEffectAsync` and list-based `DispatchEffectsAsync` without `DispatchBatchAsync`.
  - **Current State**: Added `DispatchBatchAsync(IEnumerable<ProcessEffect>, ProcessId, IOutboxTransactionContext, CancellationToken)` to the interface without a default interface implementation.
  - **Impact**: Compile-time breaking change (`CS0535`) for custom implementations and hand-written test doubles of `IProcessOutboxDispatcher`.
  - **Migration**: Implement `DispatchBatchAsync` on all custom `IProcessOutboxDispatcher` implementations.
    ```csharp
    // Before
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using EricksonLopez.Outbox.Persistence;
    using EricksonLopez.Processes.Abstractions;
    using EricksonLopez.Processes.Outbox;
    public sealed class CustomOutboxDispatcher : IProcessOutboxDispatcher
    {
        public ValueTask DispatchEffectsAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, IOutboxTransactionContext? tx = null, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DispatchEffectAsync(ProcessEffect effect, ProcessId processId, IOutboxTransactionContext? tx = null, CancellationToken ct = default) => ValueTask.CompletedTask;
    }

    // After
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using EricksonLopez.Outbox.Persistence;
    using EricksonLopez.Processes.Abstractions;
    using EricksonLopez.Processes.Outbox;
    public sealed class CustomOutboxDispatcher : IProcessOutboxDispatcher
    {
        public ValueTask DispatchEffectsAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, IOutboxTransactionContext? tx = null, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DispatchEffectAsync(ProcessEffect effect, ProcessId processId, IOutboxTransactionContext? tx = null, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DispatchBatchAsync(IEnumerable<ProcessEffect> effects, ProcessId processId, IOutboxTransactionContext tx, CancellationToken ct = default) => ValueTask.CompletedTask;
    }
    ```

- **BC-024: Roslyn Analyzer `PROC003` Dead-End State Diagnostic and Analyzer-Only NuGet Packaging**:
  - **Component**: `ProcessTransitionAnalyzer` (`src/EricksonLopez.Processes.Analyzers/ProcessTransitionAnalyzer.cs:35-66,140-180`) and `EricksonLopez.Processes.Analyzers.csproj` (`src/EricksonLopez.Processes.Analyzers/EricksonLopez.Processes.Analyzers.csproj:13-22`)
  - **Previous State**: Only `PROC001` and `PROC002` were evaluated, and `EricksonLopez.Processes.Analyzers` packed build output in `lib/netstandard2.0` instead of `analyzers/dotnet/cs`.
  - **Current State**: Added `PROC003` (`DiagnosticSeverity.Warning`, enabled by default) flagging `[ProcessDefinition]` / `[SagaDefinition]` classes with non-terminal transitions lacking any reachable terminal transition (`Complete`, `Fail`, or `Compensated`), and configured `IncludeBuildOutput=false` packing exclusively under `analyzers/dotnet/cs`.
  - **Impact**: Projects compiling with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` fail compilation with `PROC003` on non-terminating process definitions, and runtime references to `EricksonLopez.Processes.Analyzers.dll` in `lib/` no longer exist.
  - **Migration**: Ensure every `[ProcessDefinition]` / `[SagaDefinition]` includes at least one reachable terminal transition (`Complete`, `Fail`, or `Compensated`), and reference the package with `PrivateAssets="all"`.
    ```csharp
    // Before
    using System.Threading.Tasks;
    using EricksonLopez.Processes.Abstractions;
    [ProcessDefinition("demo", 1)]
    public sealed class LoopingProcess : IProcessHandler<OrderState, OrderPlaced>
    {
        public ProcessType Type => ProcessType.From("demo");
        public ProcessVersion Version => ProcessVersion.Initial;
        public ValueTask<ProcessTransitionResult<OrderState>> HandleAsync(OrderState s, OrderPlaced e, ProcessContext c) =>
            ValueTask.FromResult(ProcessTransitionResult<OrderState>.Advance(s, ProcessStatus.Running));
    }

    // After
    using System.Threading.Tasks;
    using EricksonLopez.Processes.Abstractions;
    [ProcessDefinition("demo", 1)]
    public sealed class TerminatingProcess : IProcessHandler<OrderState, OrderPlaced>
    {
        public ProcessType Type => ProcessType.From("demo");
        public ProcessVersion Version => ProcessVersion.Initial;
        public ValueTask<ProcessTransitionResult<OrderState>> HandleAsync(OrderState s, OrderPlaced e, ProcessContext c) =>
            ValueTask.FromResult(e.ShouldComplete
                ? ProcessTransitionResult<OrderState>.Complete(s)
                : ProcessTransitionResult<OrderState>.Advance(s, ProcessStatus.Running));
    }
    ```

- **BC-025: Conditional `IServiceCollection` Emission and Strict Attribute Filtering in `ProcessSourceGenerator`**:
  - **Component**: `ProcessSourceGenerator` (`src/EricksonLopez.Processes.Generator/ProcessSourceGenerator.cs:31-99`)
  - **Previous State**: Matched attributes by simple name and unconditionally emitted `GeneratedProcessRegistryExtensions.AddGeneratedProcesses()` regardless of `IServiceCollection` availability or `abstract`/generic class modifiers.
  - **Current State**: Uses `ForAttributeWithMetadataName` bound strictly to `EricksonLopez.Processes.Abstractions.{ProcessDefinitionAttribute,SagaDefinitionAttribute}`, skips `abstract` and generic classes, and suppresses generating `GeneratedProcessRegistryExtensions` when `Microsoft.Extensions.DependencyInjection.IServiceCollection` is absent from the compilation.
  - **Impact**: Domain-only projects without a reference to `Microsoft.Extensions.DependencyInjection.Abstractions` no longer receive `GeneratedProcessRegistryExtensions` (`CS0103`), and `abstract`/generic classes or custom lookalike attributes are no longer registered.
  - **Migration**: Reference `Microsoft.Extensions.DependencyInjection.Abstractions` in projects calling `AddGeneratedProcesses()`, and use `GeneratedProcessRegistry.CreateRegistry()` in DI-free assemblies.
    ```csharp
    // Before (in a domain assembly without Microsoft.Extensions.DependencyInjection.Abstractions)
    using EricksonLopez.Processes.Generated;
    services.AddGeneratedProcesses(); // Fails CS0103 unless DI Abstractions is referenced

    // After (in a DI-free assembly, or add Microsoft.Extensions.DependencyInjection.Abstractions)
    using EricksonLopez.Processes;
    using EricksonLopez.Processes.Generated;
    ProcessRegistry registry = GeneratedProcessRegistry.CreateRegistry();
    ```

- **BC-026: Default 64 KB Payload Limit in `SystemTextJsonProcessStateSerializer<TState>` Single-Parameter Constructor**:
  - **Component**: `SystemTextJsonProcessStateSerializer<TState>` (`src/EricksonLopez.Processes.SystemTextJson/SystemTextJsonProcessStateSerializer.cs:28-46`)
  - **Previous State**: Calling `new SystemTextJsonProcessStateSerializer<TState>(jsonTypeInfo)` initialized `maxPayloadSizeBytes` to `null` (unlimited payload size).
  - **Current State**: Single-parameter constructor now defaults `maxPayloadSizeBytes` to `DefaultMaxPayloadSizeBytes` (`65_536` bytes / 64 KB), throwing `InvalidOperationException` when serialized or incoming state payloads exceed 64 KB.
  - **Impact**: Workflows persisting or hydrating state payloads larger than 64 KB with the 1-parameter constructor throw `InvalidOperationException` at runtime.
  - **Migration**: Use the 2-parameter constructor with an explicit ceiling or `null` when workflows legitimately require payloads exceeding 64 KB.
    ```csharp
    // Before
    using EricksonLopez.Processes.SystemTextJson;
    var serializer = new SystemTextJsonProcessStateSerializer<LargeState>(AppJsonContext.Default.LargeState);

    // After
    using EricksonLopez.Processes.SystemTextJson;
    var serializer = new SystemTextJsonProcessStateSerializer<LargeState>(
        AppJsonContext.Default.LargeState,
        maxPayloadSizeBytes: 262_144);
    ```

- **BC-027: Fail-Closed `JsonException` Validation on Empty or Whitespace Identifier Tokens in JSON Converters**:
  - **Component**: `CausationIdJsonConverter`, `CorrelationIdJsonConverter`, `MessageIdJsonConverter`, and `ProcessTypeJsonConverter` (`src/EricksonLopez.Processes.SystemTextJson/Converters/CausationIdJsonConverter.cs:23-36`)
  - **Previous State**: `Read(...)` passed `reader.GetString()!` directly into identifier constructors, throwing `ArgumentException` instead of `JsonException` on empty/whitespace JSON strings.
  - **Current State**: Validates `!string.IsNullOrWhiteSpace(value)` in `Read(...)` and throws `JsonException` for empty or whitespace JSON identifier tokens across all four string-backed identifier converters.
  - **Impact**: Deserialization error handlers catching `ArgumentException` instead of `JsonException` for malformed JSON identifier payloads observe `JsonException`.
  - **Migration**: Catch `JsonException` at JSON deserialization boundaries when handling malformed identifier payloads.
    ```csharp
    // Before
    using System;
    using System.Text.Json;
    try { JsonSerializer.Deserialize<CorrelationId>("\"   \"", options); }
    catch (ArgumentException) { /* handled empty ID */ }

    // After
    using System.Text.Json;
    using EricksonLopez.Processes.Abstractions;
    try { JsonSerializer.Deserialize<CorrelationId>("\"   \"", options); }
    catch (JsonException) { /* handled invalid JSON identifier token */ }
    ```

- **BC-028: Mandatory `recorded_compensations` Schema Column Across Relational SQL Stores**:
  - **Component**: `PostgreSqlProcessStore<TState>` (`src/EricksonLopez.Processes.Storage.PostgreSql/PostgreSqlProcessStore.cs:97-134`), `SqlServerProcessStore<TState>`, `MySqlProcessStore<TState>`, `MariaDbProcessStore<TState>`, and `OracleProcessStore<TState>`
  - **Previous State**: Relational store `SELECT`, `INSERT`, and `UPDATE` statements persisted only `state_payload` without a compensation column.
  - **Current State**: All five non-SQLite relational providers include `recorded_compensations` / `RecordedCompensations` / `RECORDED_COMPENSATIONS` directly in `SELECT`, `INSERT`, and `UPDATE` statements (SQLite auto-alters the column if absent).
  - **Impact**: Existing PostgreSQL, SQL Server, MySQL, MariaDB, and Oracle tables provisioned under `2.0.0` fail at runtime with missing-column SQL errors until migrated.
  - **Migration**: Execute `EnsureSchemaAsync` (PostgreSQL) or apply `ALTER TABLE` to add the `recorded_compensations` (`JSONB` / `NVARCHAR(MAX)` / `LONGTEXT` / `CLOB`) column with `'[]'` default.
    ```csharp
    // Before
    using EricksonLopez.Processes.Storage.PostgreSql;
    var store = new PostgreSqlProcessStore<OrderState>(connectionString, serializer);
    await store.GetByIdAsync(processId, ct); // Fails on v2.0.0 schema missing recorded_compensations

    // After
    using EricksonLopez.Processes.Storage.PostgreSql;
    var store = new PostgreSqlProcessStore<OrderState>(connectionString, serializer);
    await PostgreSqlProcessSchema.EnsureSchemaAsync(connectionString, "process_instances", cancellationToken: ct);
    // For existing tables, apply: ALTER TABLE "process_instances" ADD COLUMN IF NOT EXISTS recorded_compensations JSONB NOT NULL DEFAULT '[]'::jsonb;
    await store.GetByIdAsync(processId, ct);
    ```

- **BC-029: Strict 128-Character Identifier Length and Non-Empty `ProcessId` Guards Across All Relational Stores**:
  - **Component**: `PostgreSqlProcessStore<TState>` (`src/EricksonLopez.Processes.Storage.PostgreSql/PostgreSqlProcessStore.cs:483-504`), `SqlServerProcessStore<TState>`, `SqliteProcessStore<TState>`, `MySqlProcessStore<TState>`, `MariaDbProcessStore<TState>`, and `OracleProcessStore<TState>`
  - **Previous State**: `SaveAsync` and `GetByCorrelationIdAsync` did not validate `Guid.Empty` on `ProcessId` or enforce a uniform `128`-character limit across providers before executing SQL commands.
  - **Current State**: All six relational stores validate `instance.Id.Value != Guid.Empty` and enforce `MaxIdentifierLength = 128` on `ProcessType` and `CorrelationId`, throwing `ArgumentException` before opening a connection.
  - **Impact**: Callers passing `ProcessId.Empty` (`Guid.Empty`) or `CorrelationId` / `ProcessType` strings longer than 128 characters fail immediately with `ArgumentException`.
  - **Migration**: Use non-empty `ProcessId.NewId()` values and keep `ProcessType` / `CorrelationId` within 128 characters (for long composite keys, call `CompositeCorrelationKey.ToCorrelationId()`).
    ```csharp
    // Before
    using EricksonLopez.Processes.Abstractions;
    var cid = CorrelationId.From(new string('a', 200));

    // After
    using EricksonLopez.Processes.Abstractions;
    var cid = CompositeCorrelationKey.Create(new string('a', 200)).ToCorrelationId();
    ```

- **BC-030: SQLite Path-Traversal Security Validation and `SqliteProcessStore<TState>` Constructor Expansion**:
  - **Component**: `SqliteProcessStore<TState>` (`src/EricksonLopez.Processes.Storage.Sqlite/SqliteProcessStore.cs:72-95`) and `SqliteStorageSecurityValidator` (`src/EricksonLopez.Processes.Storage.Sqlite/SqliteStorageSecurityValidator.cs:22-119`)
  - **Previous State**: `SqliteProcessStore<TState>` exposed a 4-parameter constructor and accepted arbitrary `Data Source` paths without checking `..` traversal or remote file URI authorities.
  - **Current State**: Expanded the constructor to 5 parameters (`string? allowedRootDirectory = null`, binary ABI break) and enforces `SqliteStorageSecurityValidator.SanitizeAndValidatePath(...)`, throwing `UnauthorizedAccessException` on traversal outside `allowedRootDirectory` or remote host URIs, and `ArgumentException` on null bytes or malformed connection strings.
  - **Impact**: Precompiled callers throw `MissingMethodException`, and file-based SQLite connection strings using `..` traversal outside the working/root directory or remote URI authorities throw `UnauthorizedAccessException`.
  - **Migration**: Recompile against `3.0.0`, supply `allowedRootDirectory` explicitly for file-based SQLite stores, and pass canonical paths without escaping the allowed root.
    ```csharp
    // Before
    using EricksonLopez.Processes.Storage.Sqlite;
    var store = new SqliteProcessStore<OrderState>("Data Source=../outside/proc.db", serializer);

    // After
    using EricksonLopez.Processes.Storage.Sqlite;
    var store = new SqliteProcessStore<OrderState>(
        connectionString: "Data Source=data/proc.db",
        serializer: serializer,
        tableName: "ProcessInstances",
        logger: null,
        allowedRootDirectory: AppContext.BaseDirectory);
    ```

- **BC-031: Non-Blocking Background Execution for Delayed `ScheduleTimeout` Effects in `DispatchEffectsAsync`**:
  - **Component**: `MediatorProcessDispatcher.DispatchEffectsAsync` (`src/EricksonLopez.Processes.Mediator/MediatorProcessDispatcher.cs:67-146`) and `EventProcessDispatcher.DispatchEffectsAsync` (`src/EricksonLopez.Processes.Events/EventProcessDispatcher.cs:47-118`)
  - **Previous State**: `DispatchEffectsAsync` awaited `Task.Delay(timeout.Delay)` synchronously inline (`BC-012`), blocking the caller for the timeout duration and propagating downstream handler exceptions to the caller.
  - **Current State**: Batch `DispatchEffectsAsync` dispatches immediate effects first and schedules `ScheduleTimeout` effects with `Delay > TimeSpan.Zero` in non-blocking background tasks (`ScheduleDelayedTimeoutBackgroundTaskAsync`), routing background failures to `OnBackgroundDispatchError` (single-effect `DispatchEffectAsync` still awaits inline).
  - **Impact**: Tests or hosts expecting `DispatchEffectsAsync` to block until timeout delivery or rethrow delayed handler exceptions return immediately and observe faults asynchronously via `OnBackgroundDispatchError`.
  - **Migration**: Subscribe to `OnBackgroundDispatchError` for delayed timeout errors, use `TimeProvider` (`FakeTimeProvider`) in tests, or invoke `DispatchEffectAsync` / `OutboxProcessDispatcher` when inline or durable scheduling is required.
    ```csharp
    // Before
    using EricksonLopez.Processes.Events;
    await dispatcher.DispatchEffectsAsync(effects, processId, ct); // Blocked for timeout.Delay

    // After
    using EricksonLopez.Processes.Events;
    dispatcher.OnBackgroundDispatchError = (id, timeout, ex) => logger.LogError(ex, "Timeout failed for {Id}", id);
    await dispatcher.DispatchEffectsAsync(effects, processId, ct); // Returns immediately; timeout runs on TimeProvider delay
    ```

- **BC-032: Persistence-Failure Side-Effect Suppression (`WIN-04`), `Completed` Idempotency, and Explicit-Steps Fallback in `ProcessCoordinator<TState>`**:
  - **Component**: `ProcessCoordinator<TState>` (`src/EricksonLopez.Processes/Execution/ProcessCoordinator.cs:288-295,517-531`)
  - **Previous State**: When `SaveAsync` returned non-conflict failures (`NotFound`), `ExecuteAsync` still returned `transitionResult.Effects`; `CompensateAsync` threw `InvalidProcessTransitionException` for `ProcessStatus.Completed`; and `CompensateAsync(processId, recordedSteps, saga)` ignored `recordedSteps`.
  - **Current State**: `ExecuteAsync` suppresses effects (`Array.Empty<ProcessEffect>()`) on any non-`Success` persistence outcome (`WIN-04`), `CompensateAsync` treats `ProcessStatus.Completed` as an idempotent `ProcessSaveResult.Success` no-op, and `CompensateAsync(processId, recordedSteps, saga)` uses `recordedSteps` when persisted `RecordedCompensations` is empty.
  - **Impact**: Callers no longer receive phantom side effects on failed saves, `CompensateAsync` on `Completed` sagas no longer throws, and explicit fallback steps execute when storage has none recorded.
  - **Migration**: Check `result.IsPersisted` before dispatching effects and pass `Array.Empty<CompensationStep>()` if explicit fallback compensation steps are undesired.
    ```csharp
    // Before
    using EricksonLopez.Processes;
    var result = await coordinator.ExecuteAsync(handler, correlation, @event, ct: ct);
    await dispatcher.DispatchEffectsAsync(result.Effects, result.Instance.Id, tx, ct); // Could emit phantom effects if save failed

    // After
    using EricksonLopez.Processes;
    var result = await coordinator.ExecuteAsync(handler, correlation, @event, ct: ct);
    if (result.IsPersisted && result.Effects.Count > 0)
    {
        await dispatcher.DispatchEffectsAsync(result.Effects, result.Instance.Id, tx, ct);
    }
    ```

- **BC-033: Strict Monotonic Version Ordering and Initial-State Type Validation in `ProcessStateMigrationPipeline`**:
  - **Component**: `ProcessStateMigrationPipeline.Create` (`src/EricksonLopez.Processes/Migration/ProcessStateMigrationPipeline.cs:19-28`) and `ProcessStateMigrationPipelineBuilder<TCurrentState>` (`src/EricksonLopez.Processes/Migration/ProcessStateMigrationPipelineBuilder.cs:59-123`)
  - **Previous State**: `Create` accepted `default(ProcessVersion)` (`0`), `AddStep` allowed equal or decreasing versions, and `Build<TFrom>()` allowed `TFrom` differing from `TInitialState`.
  - **Current State**: `Create` throws `ArgumentOutOfRangeException` for `initialVersion.Value < 1`, `AddStep` throws `InvalidOperationException` unless target version is strictly greater than current version, and `Build<TFrom>()` throws `InvalidOperationException` if `typeof(TFrom) != _initialStateType`.
  - **Impact**: Misconfigured migration pipelines that previously failed later with `InvalidCastException` or silent no-ops now fail eagerly at pipeline construction time.
  - **Migration**: Start pipelines with `ProcessVersion.From(1)` (or `>= 1`), supply strictly increasing `ProcessVersion` steps, and pass the exact initial state type to `Build<TInitialState>()`.
    ```csharp
    // Before
    using EricksonLopez.Processes;
    using EricksonLopez.Processes.Abstractions;
    var migrator = ProcessStateMigrationPipeline.Create<StateV1>(ProcessVersion.From(1))
        .AddStep(ProcessVersion.From(1), s => new StateV2(s.Id))
        .Build<WrongState>();

    // After
    using EricksonLopez.Processes;
    using EricksonLopez.Processes.Abstractions;
    var migrator = ProcessStateMigrationPipeline.Create<StateV1>(ProcessVersion.From(1))
        .AddStep(ProcessVersion.From(2), s => new StateV2(s.Id))
        .Build<StateV1>();
    ```

- **BC-034: Canonical Backslash Escaping in `CompositeCorrelationKey` Altering `Value` and `ToCorrelationId()` Hashes**:
  - **Component**: `CompositeCorrelationKey` (`src/EricksonLopez.Processes.Abstractions/Correlation/CompositeCorrelationKey.cs:50-98,233-286`)
  - **Previous State**: `CompositeCorrelationKey` joined parts directly with `:` without escaping `\` or `:` characters inside individual parts.
  - **Current State**: Escapes `\` as `\\` and `:` as `\:` in parts and implements `ISpanFormattable` / `ISpanParsable<CompositeCorrelationKey>`, changing `Value` and `ToCorrelationId()` SHA-256 GUIDs whenever any part contains `:` or `\`.
  - **Impact**: In-flight process instances keyed by `CompositeCorrelationKey` whose parts contain `:` or `\` produce different `Value` strings and `CorrelationId` GUIDs after upgrading to `3.0.0`.
  - **Migration**: Drain or migrate in-flight composite keys containing `:` or `\` prior to upgrading, and use `CompositeCorrelationKey.Parse` when round-tripping canonical escaped keys.
    ```csharp
    // Before (produced colliding "a:b:c")
    using EricksonLopez.Processes.Abstractions;
    var key = new CompositeCorrelationKey("a:b", "c"); // key.Value == "a:b:c"

    // After (canonical escaping produces "a\:b:c")
    using EricksonLopez.Processes.Abstractions;
    var key = CompositeCorrelationKey.Create("a:b", "c"); // key.Value == "a\\:b:c"
    ```

- **BC-035: Strict Relational CAS Revision Parity in `InMemoryProcessStore<TState>.SaveAsync`**:
  - **Component**: `InMemoryProcessStore<TState>.SaveAsync` (`src/EricksonLopez.Processes.Testing/InMemoryProcessStore.cs:41-55`)
  - **Previous State**: Saving a non-existent instance with `Revision != Revision.Initial` succeeded and inserted the instance, and updating an existing instance only checked `existing.Revision.Value != instance.Revision.Value - 1`.
  - **Current State**: Saving a non-existent instance with `Revision != Revision.Initial` returns `ProcessSaveResult.NotFound`, and saving an existing instance with `instance.Revision == Revision.Initial` returns `ProcessSaveResult.ConcurrencyConflict`.
  - **Impact**: Tests seeding `InMemoryProcessStore<TState>` directly via `SaveAsync` with pre-advanced revisions (`Revision > 1`) receive `ProcessSaveResult.NotFound` instead of `Success`.
  - **Migration**: Seed new test instances at `Revision.Initial` (`1`) via `ProcessInstance<TState>.Create(...)` before calling `SaveAsync` with subsequent revisions.
    ```csharp
    // Before
    using EricksonLopez.Processes.Abstractions;
    using EricksonLopez.Processes.Testing;
    var store = new InMemoryProcessStore<OrderState>();
    await store.SaveAsync(new ProcessInstance<OrderState>(
        id, type, version, ProcessStatus.Running, Revision.From(2), cid, now, now, null, state));

    // After
    using EricksonLopez.Processes.Abstractions;
    using EricksonLopez.Processes.Testing;
    var store = new InMemoryProcessStore<OrderState>();
    var initial = ProcessInstance<OrderState>.Create(id, type, version, cid, state, now);
    await store.SaveAsync(initial);
    await store.SaveAsync(initial.Advance(state, ProcessStatus.Running, now));
    ```

- **BC-036: Transitive `MAJOR` Dependency Propagation Across Integration and Testing Packages**:
  - **Component**: `Directory.Packages.props` (`Directory.Packages.props:18-21`), `EricksonLopez.Processes.Events.csproj`, `EricksonLopez.Processes.Mediator.csproj`, `EricksonLopez.Processes.Outbox.csproj`
  - **Previous State**: `2.0.0` packages referenced `EricksonLopez.Events.Contracts` (`2.0.0`), `EricksonLopez.Mediator` (`2.0.0`), and `EricksonLopez.Outbox` (`3.0.0`).
  - **Current State**: Upgraded upstream package contracts to `EricksonLopez.Events.Contracts` (`3.0.0`), `EricksonLopez.Mediator` (`3.0.0`), `EricksonLopez.Outbox` (`4.0.0`), and `EricksonLopez.Outbox.Testing` (`4.0.0`) in tests, propagating `MAJOR` breaking changes across `IProcessOutboxDispatcher` (`IOutboxTransactionContext`) and dispatcher bridges.
  - **Impact**: Solutions pinning `2.0.0`/`3.0.0` upstream packages experience NuGet downgrade errors (`NU1605`) or binary mismatches (`MissingMethodException`) until upgraded together.
  - **Migration**: Upgrade `EricksonLopez.Events.Contracts` (`3.0.0`), `EricksonLopez.Mediator` (`3.0.0`), `EricksonLopez.Outbox` (`4.0.0`), and `EricksonLopez.Outbox.Testing` (`4.0.0`) alongside `EricksonLopez.Processes.*` `3.0.0`.
    ```csharp
    // Before (Directory.Packages.props with v2.0.0/v3.0.0 upstream packages)
    // <PackageVersion Include="EricksonLopez.Events.Contracts" Version="2.0.0" />
    // <PackageVersion Include="EricksonLopez.Mediator" Version="2.0.0" />
    // <PackageVersion Include="EricksonLopez.Outbox" Version="3.0.0" />

    // After (Directory.Packages.props aligned to v3.0.0/v4.0.0 upstream packages)
    // <PackageVersion Include="EricksonLopez.Events.Contracts" Version="3.0.0" />
    // <PackageVersion Include="EricksonLopez.Mediator" Version="3.0.0" />
    // <PackageVersion Include="EricksonLopez.Outbox" Version="4.0.0" />
    // <PackageVersion Include="EricksonLopez.Outbox.Testing" Version="4.0.0" />
    ```

### Added
- `IProcessCoordinator<TState>` interface (`src/EricksonLopez.Processes.Abstractions/Execution/IProcessCoordinator.cs`) implemented by `ProcessCoordinator<TState>`, with `StartAsync`, `InitiateAsync`, `ResumeAsync`, and checkpointed `CompensateAsync` (`onStepCompensated`) support.
- `ProcessDefinition<TState>`, `ProcessDefinitionBuilder<TState>`, and `ProcessTransitionEdge` (`src/EricksonLopez.Processes/Definitions/`) for declarative FSM graph validation.
- `CompensationStepJsonSerializer` and `PersistedCompensationStepRecord` (`src/EricksonLopez.Processes.Abstractions/Storage/`) enabling Native AOT lossless serialization and hydration of `CompensationStep` payloads via `JsonTypeInfo<TPayload>`.
- `IUtf8SpanParsable<TSelf>` support across all value-object identifiers (`ProcessId`, `CorrelationId`, `CausationId`, `MessageId`, `ProcessType`, `ProcessVersion`, `Revision`) and `ISpanFormattable` / `ISpanParsable<CompositeCorrelationKey>` on `CompositeCorrelationKey`.
- **PostgreSQL ADR-046 Relational Projections, GIN Index, and Advisory-Locked Recovery (`EricksonLopez.Processes.Storage.PostgreSql`)**:
  - `IProcessProjectionWriter<TState>` hook executed inside the same PostgreSQL transaction as `PostgreSqlProcessStore<TState>` optimistic CAS persistence (`AddPostgreSqlProcessProjectionWriter<TState, TWriter>`).
  - `PostgreSqlProcessSweeper<TState>`, `PostgreSqlProcessSweeperOptions`, and `PostgreSqlProcessSweepResult` using transaction-scoped advisory locks (`pg_try_advisory_xact_lock`) for multi-replica stale-instance recovery (`AddPostgreSqlProcessSweeper<TState>`).
  - `PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl`, `GenerateSchemaDdl`, and `EnsureSchemaAsync` creating `idx_*_state_payload_gin USING GIN (state_payload)`.
- `BeginTransactionScope` and `BeginConnectionScopeAsync` ambient connection leasing across all six relational process stores (`PostgreSql`, `SqlServer`, `Sqlite`, `MySql`, `MariaDb`, `Oracle`) plus `SqlServerStorageOptions` cross-platform TLS diagnostic warnings and `SqliteStorageOptions`.
- `MediatorProcessDispatcherOptions` (`src/EricksonLopez.Processes.Mediator/MediatorProcessDispatcherOptions.cs`) supporting decoupled payload adaptation, `CommandWrapper`, and `ICommand<Unit>`/`Guid`/`int`/`long`/`string`/`object` dispatch, plus explicit `(CorrelationId, CausationId?)` overloads on `IProcessOutboxDispatcher`.

### Changed
- Adopted `System.Threading.Lock` synchronization across `CompensationStepJsonSerializer`, `InMemoryProcessStore<TState>`, and `FaultInjectingProcessStore<TState>` with thread-safe `FaultInjectingProcessStore<TState>` conflict counters.
- Updated `ProcessCoordinator<TState>.CreateExponentialBackoffStrategy` and `DefaultBackoffStrategy` with exponent clamping (`MaxExponentClamp = 30`) and cryptographic PRNG jitter (`RandomNumberGenerator.GetInt32`).
- Replaced `NetArchTest.Rules` in `EricksonLopez.Processes.ArchitectureTests` with deterministic BCL `System.Reflection` architecture boundary verification, and standardized all `src/` libraries on `.ConfigureAwait(false)` (`CA2007`), `<LangVersion>14.0</LangVersion>`, `<AnalysisLevel>10.0-recommended</AnalysisLevel>`, and MSBuild `<AssemblyAttribute>` type forwarding.
- Consolidated `docs/migration-v3.md` and retired legacy `ROADMAP.md` / `docs/roadmap.md`.

### Security
- Promoted `System.Security.Cryptography.Pkcs` (`>= 10.0.16`) directly into `EricksonLopez.Processes.Storage.SqlServer` and `EricksonLopez.Processes.Storage.Oracle` to remediate transitive vulnerabilities (`GHSA-846f-f764-76mx`, `GHSA-2fmv-rv2c-59x7`).
- Enabled `MaxDepth = 64` default JSON recursion hardening in `ProcessJsonSerializerOptions` and nesting depth limit (`16`) plus circular-reference detection in `CompensationStepJsonSerializer`.

## [2.0.0] - 2026-09-25

### Breaking Changes

- **BC-001 (Core / ABI): `ProcessInstance<TState>.Advance` Parameter Addition**:
  - **Component**: `ProcessInstance<TState>.Advance` (`src/EricksonLopez.Processes.Abstractions/State/ProcessInstance.cs:158-163`)
  - **Previous State**: 3-parameter overload `Advance(newState, newStatus, now)` existed in compiled metadata.
  - **Current State**: Updated to a 5-parameter signature accepting optional `newCompensations` and `maxCompensations = 1000`; the 3-parameter symbol was removed from compiled assembly metadata.
  - **Impact**: Precompiled assemblies calling the 3-parameter method without recompilation throw `System.MissingMethodException` at runtime.
  - **Migration**: Recompile consumer assemblies against `2.0.0`, or supply the optional arguments explicitly.

- **BC-002 (Core / Lifecycle): Terminal Process State Immutability**:
  - **Component**: `ProcessInstance<TState>.Advance` (`src/EricksonLopez.Processes.Abstractions/State/ProcessInstance.cs:165-169`)
  - **Previous State**: Terminal instances could have `Advance` invoked without transition guard checks.
  - **Current State**: Invoking `Advance` on an instance in a terminal status (`Completed`, `Compensated`, or `Failed`) throws `InvalidProcessTransitionException`.
  - **Impact**: Workflows attempting to reactivate or advance completed/failed process instances fail with `InvalidProcessTransitionException`.
  - **Migration**: Guard transitions by verifying `!instance.Status.IsTerminal()`, and start a new process instance with a new `ProcessId` when a fresh cycle is required.

- **BC-003 (Core / Safety Guardrail): Maximum Compensation Step Boundary**:
  - **Component**: `ProcessInstance<TState>.Advance` (`src/EricksonLopez.Processes.Abstractions/State/ProcessInstance.cs:185-189`)
  - **Previous State**: Compensation steps could accumulate unconstrained on `ProcessInstance<TState>`.
  - **Current State**: Enforces a maximum compensation step ceiling (default `1000`) to prevent unbounded memory growth, throwing `InvalidOperationException` when exceeded.
  - **Impact**: Long-running processes recording more than `1000` cumulative compensation steps throw `InvalidOperationException` during state advance.
  - **Migration**: Pass `maxCompensations` explicitly to `Advance` or configure `ProcessCoordinatorOptions.MaxCompensations` for workflows requiring larger compensation stacks.

- **BC-004 (Core / ABI): `ProcessInstance<TState>` 11-Parameter Constructor**:
  - **Component**: `ProcessInstance<TState>` (`src/EricksonLopez.Processes.Abstractions/State/ProcessInstance.cs:105-138`)
  - **Previous State**: Public 10-parameter constructor existed in assembly metadata.
  - **Current State**: Replaced with an 11-parameter constructor accepting `IReadOnlyList<CompensationStep>? recordedCompensations = null`.
  - **Impact**: Custom storage implementations, serializers, and external assemblies constructing `ProcessInstance<TState>` directly fail compilation or throw `MissingMethodException`.
  - **Migration**: Recompile calling code against `2.0.0`, passing `recordedCompensations` (or `null`) to the constructor.

- **BC-005 (Core / ABI): `ProcessExecutionResult<TState>` 5-Parameter Constructor**:
  - **Component**: `ProcessExecutionResult<TState>` (`src/EricksonLopez.Processes.Abstractions/Results/ProcessExecutionResult.cs:69-81`)
  - **Previous State**: Public 3-parameter constructor `.ctor(instance, effects, saveResult)` existed in assembly metadata.
  - **Current State**: Replaced with a 5-parameter constructor `.ctor(instance, effects, saveResult, recordedCompensations = null, failureReason = null)` exposing `RecordedCompensations` and `FailureReason`.
  - **Impact**: Precompiled test doubles and callers manually instantiating `ProcessExecutionResult<TState>` encounter missing constructor symbols (`MissingMethodException`) until recompiled.
  - **Migration**: Recompile test suites and callers against `2.0.0`, supplying optional `recordedCompensations` / `failureReason` or factory helpers.

- **BC-006 (Engine / Configuration): Strict `InitialBackoffDelay` Validation**:
  - **Component**: `ProcessCoordinatorOptions` / `ProcessCoordinator<TState>` (`src/EricksonLopez.Processes/Execution/ProcessCoordinator.cs:45-70`)
  - **Previous State**: `InitialBackoffDelay` accepted zero or negative durations.
  - **Current State**: Setting `InitialBackoffDelay <= TimeSpan.Zero` throws `ArgumentOutOfRangeException`.
  - **Impact**: Unit tests or configurations passing `TimeSpan.Zero` as `InitialBackoffDelay` throw `ArgumentOutOfRangeException` at initialization.
  - **Migration**: Supply a positive delay such as `TimeSpan.FromMilliseconds(1)` or inject a custom `backoffStrategy` delegate (`_ => TimeSpan.Zero`).

- **BC-007 (Storage / Security): Strict Table Name Regex Validation**:
  - **Component**: Relational `ProcessStore` providers (`src/EricksonLopez.Processes.Storage.PostgreSql/PostgreSqlProcessStore.cs:41-55`, SQL Server, SQLite, MySQL, MariaDB, Oracle)
  - **Previous State**: Schema-qualified table names or arbitrary characters were accepted in storage options.
  - **Current State**: All relational storage providers validate `tableName` against `^[a-zA-Z_][a-zA-Z0-9_]*$`, rejecting schema-qualified names (`dbo.processes`), dashes, brackets, and quotes with `ArgumentException`.
  - **Impact**: Deployments configuring schema-qualified or punctuated table names throw `ArgumentException` at store initialization.
  - **Migration**: Pass bare SQL identifier table names (e.g., `"processes"`) and configure schemas via connection string search paths or dedicated schema options.

- **BC-008 (Storage / Oracle): Case-Sensitive Quoted Identifiers in `OracleProcessStore`**:
  - **Component**: `OracleProcessStore<TState>` (`src/EricksonLopez.Processes.Storage.Oracle/OracleProcessStore.cs:60-140`)
  - **Previous State**: Table names were interpolated into Oracle SQL statements without enclosing double quotes.
  - **Current State**: Encloses table identifiers in double quotes (`"{_tableName}"`), enforcing case-sensitive identifier resolution in Oracle Database.
  - **Impact**: Oracle deployments with uppercase unquoted physical tables configured via lowercase `tableName` options fail with `ORA-00942: table or view does not exist`.
  - **Migration**: Match the configured `tableName` casing to the exact physical Oracle table identifier (typically uppercase `"PROCESS_INSTANCES"`).

- **BC-009 (Engine / Validation): Eager Null Validation on `initialStateFactory`**:
  - **Component**: `ProcessCoordinator<TState>.ExecuteAsync` (`src/EricksonLopez.Processes/Execution/ProcessCoordinator.cs:115-135`)
  - **Previous State**: `initialStateFactory` was only checked for `null` when the target process instance was not found in storage.
  - **Current State**: Passing `canInitiate: true` alongside `initialStateFactory: null` immediately throws `ArgumentNullException(nameof(initialStateFactory))` at method entry.
  - **Impact**: Callers passing `canInitiate: true` with a `null` factory against pre-existing instances now fail synchronously with `ArgumentNullException`.
  - **Migration**: Pass `canInitiate: false` when dispatching to existing instances without an initial state factory, or use `InitiateAsync` with a non-null factory when initiating new instances.

- **BC-010 (Engine / Saga): Direct Database Compensation Loading**:
  - **Component**: `ProcessCoordinator<TState>.CompensateAsync` (`src/EricksonLopez.Processes/Execution/ProcessCoordinator.cs:255-330`)
  - **Previous State**: Executed caller-supplied `recordedSteps` passed into `CompensateAsync`.
  - **Current State**: Ignores caller-supplied `recordedSteps` and loads persisted `instance.RecordedCompensations` directly from storage, executing compensation steps in reverse order with intermediate `Compensating` status writes.
  - **Impact**: Ad-hoc in-memory compensation lists passed directly to `CompensateAsync` are no longer executed unless persisted on the instance.
  - **Migration**: Record compensation steps during forward transitions via `ProcessTransitionResult<TState>.Advance(..., recordedCompensations)` and invoke `CompensateAsync(processId, saga)`.

- **BC-011 (Engine / Persistence): Initial State Materialization at `Revision = 2`**:
  - **Component**: `ProcessCoordinator<TState>` (`src/EricksonLopez.Processes/Execution/ProcessCoordinator.cs:150-210`)
  - **Previous State**: Initiating a new process instance performed a single `SaveAsync`, persisting the initial transitioned state at `Revision = 1`.
  - **Current State**: Persists the initial `Initialized` state first (`Revision = 1`) and then persists the first transition (`Revision = 2`).
  - **Impact**: Database triggers, CDC consumers, and test assertions expecting newly initiated instances to finish their initiating transition at `Revision = 1` observe `Revision = 2`.
  - **Migration**: Update test assertions and downstream CDC consumers to expect `Revision = 2` after initial event execution.

- **BC-012 (Integration / Dispatchers): Asynchronous Wait on `ScheduleTimeout`**:
  - **Component**: `EventProcessDispatcher` (`src/EricksonLopez.Processes.Events/EventProcessDispatcher.cs:50-75`), `MediatorProcessDispatcher` (`src/EricksonLopez.Processes.Mediator/MediatorProcessDispatcher.cs:50-75`)
  - **Previous State**: Dispatched `ProcessEffect.ScheduleTimeout` payloads immediately without awaiting `timeout.Delay`.
  - **Current State**: Awaits `Task.Delay(timeout.Delay, cancellationToken)` before publishing scheduled timeout effects in in-process dispatchers.
  - **Impact**: In-process dispatchers hold the dispatch task open for `timeout.Delay`.
  - **Migration**: Use `EricksonLopez.Processes.Outbox` (`OutboxProcessDispatcher`) paired with a durable external scheduler for non-trivial timeout durations.

- **BC-013 (Analyzers / Diagnostics): Mandatory Saga Compensation Handler Enforcement (`PROC002`)**:
  - **Component**: `ProcessTransitionAnalyzer` (`src/EricksonLopez.Processes.Analyzers/ProcessTransitionAnalyzer.cs:25-48`)
  - **Previous State**: Classes annotated with `[SagaDefinition]` without implementing `ICompensationHandler<TState>` compiled without `PROC002` diagnostics.
  - **Current State**: Emits diagnostic `PROC002` (*"Saga definition missing compensation logic"*) on any `[SagaDefinition]` class that does not implement `ICompensationHandler<TState>`.
  - **Impact**: Projects building with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` fail compilation if a `[SagaDefinition]` omits `ICompensationHandler<TState>`.
  - **Migration**: Implement `ICompensationHandler<TState>` on all `[SagaDefinition]` classes, or use `[ProcessDefinition]` for workflows without saga compensation.

- **BC-014 (Storage / Schema): `Version` Column Persistence on Relational Stores**:
  - **Component**: Relational `ProcessStore` `UpdateExistingAsync` queries (`src/EricksonLopez.Processes.Storage.PostgreSql/PostgreSqlProcessStore.cs:145-190`)
  - **Previous State**: Relational `UPDATE` statements omitted the `version` column during `UpdateExistingAsync`.
  - **Current State**: Relational `UPDATE` statements persist `version = @Version` alongside state and revision updates.
  - **Impact**: Schemas missing the `version` column fail on `UPDATE`, and CDC streams now observe `version` updates during schema migrations.
  - **Migration**: Ensure relational process tables include the `version` integer column per the provider DDL scripts.

### Added
- Defense-in-depth payload sizing guard (`MaxPayloadSizeBytes`) in `SystemTextJsonProcessStateSerializer<TState>` to prevent LOH exhaustion and DoS attacks.
- Strong-naming key configuration (`SignAssembly`) with embedded public key infrastructure (`EricksonLopez.snk`).
- Sigstore Provenance Attestations in publishing pipeline (`actions/attest-build-provenance@v2`).

### Changed
- Standardized all repository technical documentation, architectural diagrams, and showcase guides into English.
- Updated `CONTRIBUTING.md` with exact pinned .NET SDK version (`10.0.100`), benchmark gate policy, and active branch strategy (`main`, `develop`).
- Updated `SUPPORT.md` with validated documentation paths, corrected repository URLs, and enterprise support policies.
- Bumped `Microsoft.Extensions.*` central package dependencies from `10.0.10` to `10.0.11` in `Directory.Packages.props`.
- Renamed internal test project `EricksonLopez.Processes.AotTests` to `EricksonLopez.Processes.AotSmokeTest`.

### Fixed
- Fixed non-existent `./test-unit.ps1` script references in `CONTRIBUTING.md` and `.github/PULL_REQUEST_TEMPLATE.md` to standard `dotnet test` commands.
- Fixed broken documentation hyperlinks in `SUPPORT.md` and `README.md`.
- Updated placeholder contact email in `CODE_OF_CONDUCT.md` to maintainer's verified email.

### Security
- Enabled central NuGet vulnerability audit enforcement (`<NuGetAudit>true</NuGetAudit>`, `<NuGetAuditMode>all</NuGetAuditMode>`, `<NuGetAuditLevel>low</NuGetAuditLevel>`).
- Enforced short-lived OIDC trusted publishing for NuGet.org package releases (`NuGet/login@v1`), eliminating static API keys.

---

## [1.0.0] - 2026-08-25

### Added
- **Core Process Engine (`EricksonLopez.Processes.Abstractions` & `EricksonLopez.Processes`)**:
  - Immutable contracts: `IProcess<TState>`, `IProcessHandler<TState, in TEvent>`, `ISaga<TState>`, `ICompensationHandler<TState>`, `IProcessCorrelation<in TEvent>`.
  - Zero-allocation strongly typed value object identifiers: `ProcessId` (RFC 9562 UUIDv7), `CorrelationId`, `CausationId`, `MessageId`, `ProcessType`, `ProcessVersion`, `Revision`, and `CompositeCorrelationKey`.
  - Pure output intents via `ProcessEffect` (`Command`, `Event`, `ScheduleTimeout`, `Compensation`).
  - Runtime execution coordinator (`ProcessCoordinator<TState>`) featuring Optimistic Concurrency Control (OCC CAS) with configurable linear/exponential backoff loops.
  - Native telemetry instrumentation with `System.Diagnostics.ActivitySource` and `System.Diagnostics.Metrics.Meter`.
- **Compile-Time Roslyn Generator & Analyzers**:
  - `EricksonLopez.Processes.Generator`: Incremental Source Generator discovering `[ProcessDefinition]` and `[SagaDefinition]` with static `AddGeneratedProcesses()` DI registrations.
  - `EricksonLopez.Processes.Analyzers`: Compile-time diagnostics validating state transitions and compensation completeness.
- **Relational Persistence Providers (`EricksonLopez.Processes.Storage.*`)**:
  - Native ADO.NET storage providers with atomic CAS semantics for PostgreSQL (`Npgsql`), SQL Server (`Microsoft.Data.SqlClient`), SQLite (`Microsoft.Data.Sqlite`), MySQL (`MySqlConnector`), MariaDB (`MySqlConnector`), and Oracle (`Oracle.ManagedDataAccess.Core`).
- **Integration Dispatchers**:
  - `EricksonLopez.Processes.Outbox`: Transactional outbox dispatching via `EricksonLopez.Outbox`.
  - `EricksonLopez.Processes.Mediator`: In-process CQRS command/notification dispatching via `EricksonLopez.Mediator`.
  - `EricksonLopez.Processes.Events`: Domain event dispatching via `EricksonLopez.Events.Contracts`.
- **Schema Evolution & Versioning**:
  - `ProcessStateMigrationPipeline` enabling zero-downtime sequential state migrations (V1 -> V2 -> V3).
- **Testing SDK**:
  - `EricksonLopez.Processes.Testing`: Fast, thread-safe `InMemoryProcessStore<TState>` with atomic CAS simulation for unit and property testing.
- **Comprehensive Reference Showcase (`samples/EricksonLopez.Processes.Showcase`)**:
  - 11 progressive levels (Level 00 to Level 10) demonstrating the entire public API surface, Native AOT compilation, and enterprise multi-database patterns.

---

[Unreleased]: https://github.com/ericksonlopezf/dotnet-processes/compare/v3.0.0...HEAD
[3.0.0]: https://github.com/ericksonlopezf/dotnet-processes/compare/v2.0.0...v3.0.0
[2.0.0]: https://github.com/ericksonlopezf/dotnet-processes/compare/v1.0.0...v2.0.0
[1.0.0]: https://github.com/ericksonlopezf/dotnet-processes/releases/tag/v1.0.0
