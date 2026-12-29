# Performance Guide — EricksonLopez.Processes

Design principles, zero-allocation techniques, and benchmark throughput analysis for `EricksonLopez.Processes`.

---

## Design Principles

The library is designed for minimal allocations and maximum throughput in hot paths:

1. **`readonly record struct` identifiers** — `ProcessId`, `CorrelationId`, `Revision`, `ProcessType`, `ProcessVersion`, `CausationId`, `MessageId` are all value types. No heap allocation on creation.
2. **`ValueTask<T>` handlers** — All `IProcessHandler<TState, TEvent>.HandleAsync` and `ICompensationHandler<TState>.CompensateAsync` return `ValueTask<T>`. Synchronous completions avoid `Task` allocation.
3. **Static generic dispatch** — `ProcessCoordinator<TState>` and `SagaCompensationEngine` use fully generic, static dispatch paths. No `Activator.CreateInstance`, no `DynamicMethod`, no `Expression.Compile` at runtime.
4. **Span-formattable identifiers** — All identifiers implement `ISpanFormattable`, enabling zero-allocation string formatting in logging pipelines (e.g., `$"Process {processId:D}"` with `StringBuilder`).
5. **`ISpanParsable<T>` identifiers** — Parsing from incoming headers/messages does not allocate via `string.Parse`.
6. **Deterministic builds** — `<Deterministic>true</Deterministic>` ensures byte-for-byte reproducible compilation, enabling strong caching.

---

## Zero-Allocation Identifier Formatting

```csharp
// ✅ Zero-allocation — uses ISpanFormattable
Span<char> buffer = stackalloc char[36];
processId.TryFormat(buffer, out int written, "D", CultureInfo.InvariantCulture);
var slice = buffer[..written];

// ✅ AOT-safe string interpolation — calls TryFormat internally
logger.LogInformation("Executing process {ProcessId}", processId);

// ❌ Avoid — allocates via .ToString() before every log call
logger.LogInformation($"Executing process {processId.Value}");
```

---

## Span-Parsable Correlation Extraction

```csharp
// ✅ Zero-allocation parsing from message headers
public CorrelationId ExtractCorrelationId(IMessageContext ctx)
{
    ReadOnlySpan<char> header = ctx.Headers["X-Correlation-Id"].AsSpan();
    return CorrelationId.TryParse(header, null, out var id)
        ? id
        : CorrelationId.From(Guid.NewGuid());
}
```

---

## OCC Retry Tuning

`ProcessCoordinatorOptions` controls the jittered exponential backoff retry loop for OCC conflicts (`CreateExponentialBackoffStrategy` / `DefaultBackoffStrategy`):

```csharp
services.AddProcessCoordinator<MyState>(options =>
{
    // Increase retries for very high-concurrency scenarios
    options.MaxConcurrencyRetries = 10;
    // Decrease initial delay for low-latency requirements
    options.InitialBackoffDelay = TimeSpan.FromMilliseconds(10);
});
```

**Backoff formula**: `min(InitialBackoffDelay * 2^clampedAttempt, maxDelay) + RandomNumberGenerator.GetInt32(0, jitterBound)` (clamped at `2^30`, with cryptographic PRNG jitter).

Custom backoff strategies can be injected via the `backoffStrategy` constructor parameter:

```csharp
// Example: linear backoff override
new ProcessCoordinator<MyState>(store, options, backoffStrategy: attempt =>
    TimeSpan.FromMilliseconds(50 * attempt));
```

| Scenario | Recommended `MaxRetries` | Recommended `InitialDelay` |
| :--- | :--- | :--- |
| Low concurrency (<10 concurrent writes/process) | 3 (default) | 50ms (default) |
| Medium concurrency (10–50 concurrent writes/process) | 5–8 | 25ms |
| High concurrency (>50 concurrent writes/process) | 8–10 | 10ms |

> **Tip**: Monitor `processes.concurrency_conflicts` and `processes.transition.duration` via OpenTelemetry (`ProcessDiagnostics.SourceName`) to tune these values for your workload.

---

## Benchmark Results

Benchmarks are located in `benchmarks/`. Run with:

```bash
dotnet run --project benchmarks/EricksonLopez.Processes.Benchmarks -c Release
```

See [`docs/benchmarks/results.md`](../benchmarks/results.md) for the latest recorded results.

---

## Throughput Targets

Based on the benchmark suite and production design goals:

| Scenario | Target Throughput | Allocations per op |
| :--- | :--- | :--- |
| ProcessId creation (`From(Guid)`) | >50M ops/s | 0 bytes |
| CorrelationId parsing (`TryParse`) | >20M ops/s | 0 bytes |
| `ProcessTransitionResult.Advance` (no effects) | >5M ops/s | <64 bytes |
| `InMemoryProcessStore.SaveAsync` (no OCC conflict) | >2M ops/s | <256 bytes |
| Full coordinator round-trip (in-memory store) | >500K ops/s | <1KB |

---

## Native AOT & Trimming

Core packages (`Abstractions`, `Processes`, `DependencyInjection`, `SystemTextJson`, `Events`, `Mediator`, `Outbox`, `Testing`) and four relational stores (`PostgreSql`, `Sqlite`, `MySql`, `MariaDb`) are **Full** Native AOT-compatible when paired with `SystemTextJsonProcessStateSerializer<TState>` and a registered `JsonSerializerContext`. `Storage.SqlServer` is **Partial** (`EX-AOT-PARTIAL`, `Microsoft.Data.SqlClient` reflection/SNI), and `Storage.Oracle` is **Incompatible** (`IsAotCompatible=false`, `IsTrimmable=false`, `BC-019`). AOT analyzers are enabled for compatible `net10.0` projects via `Directory.Build.props`:

```xml
<IsAotCompatible Condition="'$(TargetFramework)' != 'netstandard2.0'">true</IsAotCompatible>
<EnableTrimAnalyzer Condition="'$(TargetFramework)' != 'netstandard2.0'">true</EnableTrimAnalyzer>
<EnableSingleFileAnalyzer Condition="'$(TargetFramework)' != 'netstandard2.0'">true</EnableSingleFileAnalyzer>
<EnableAotAnalyzer Condition="'$(TargetFramework)' != 'netstandard2.0'">true</EnableAotAnalyzer>
```

`TreatWarningsAsErrors=true` ensures zero trim warnings ship in compatible package releases.

---

## State Payload Sizing and Memory Exhaustion Prevention

`IProcessState` is designed to represent the **current snapshot** of an active process or saga aggregate, **not an append-only event log**. 

### Anti-Pattern: Unbounded State Accumulation
Appending large collections or sub-events to the state record (e.g., `List<OrderEvent>` accumulating thousands of entries) causes severe performance degradation:
- **LOH Allocation**: Payloads exceeding 85,000 bytes allocate directly into the Large Object Heap (LOH), inducing Gen 2 garbage collections and memory fragmentation.
- **Serialization Latency**: High JSON serialization overhead on every state transition.
- **Database I/O Amplification**: Heavy write amplification updating the entire JSON/JSONB column on every OCC revision increment.

### Best Practices:
1. **Keep Payloads Under 64 KB**: Maintain saga states as compact aggregates storing only active coordination markers, status flags, and minimal contextual IDs.
2. **Offload Large Payloads**: Reference external business data via IDs or Claim Check pattern rather than embedding large blobs within the state.
3. **Enforce Hard Payload Limits**: Configure `SystemTextJsonProcessStateSerializer<TState>` with a defensive `maxPayloadSizeBytes` threshold to reject oversized states before memory exhaustion:

```csharp
// Limit serialized state to 64 KB to strictly prevent LOH allocation and DoS
var serializer = new SystemTextJsonProcessStateSerializer<OrderState>(
    OrderJsonContext.Default.OrderState,
    maxPayloadSizeBytes: 64 * 1024);
```

---

## Storage Performance Tips

- **PostgreSQL**: Use JSONB column type for `StateJson` — faster binary parsing than `JSON`. Enable `pg_trgm` for correlation ID lookups. Use `UNLOGGED TABLE` for ephemeral test processes.
- **SQL Server**: Index the `correlation_id` + `process_type` composite column. Use `READ_COMMITTED_SNAPSHOT` isolation to reduce lock contention.
- **SQLite**: Use `WAL` journal mode (`PRAGMA journal_mode=WAL`) for concurrent read/write workloads.
- **General**: Keep `tableName` table per state type — avoids single-table discriminator hot spots.

