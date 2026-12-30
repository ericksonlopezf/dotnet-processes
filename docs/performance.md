<!-- Copyright © Erickson Lopez. MIT License. -->
# Performance & Allocation Profile — EricksonLopez.Processes

Empirical benchmarks, heap allocation profiles, and concurrency scalability characteristics for `EricksonLopez.Processes` (`.NET 10`, C# 14). See [`docs/benchmarks/results.md`](benchmarks/results.md) for the complete BenchmarkDotNet hardware report.

---

## 1. Benchmark Summary (.NET 10.0.14, BenchmarkDotNet v0.15.8, MemoryDiagnoser)

Measured on `AMD Ryzen 7 9800X3D 4.70GHz` (1 CPU, 8 physical/logical cores, Windows 11, `.NET SDK 10.0.403`, `.NET 10.0.14 (10.0.1426.52326)`, `X64 RyuJIT x86-64-v4`, `ShortRun` job):

### `ProcessBenchmarks`

| Benchmark Method | Operation | Mean Latency | Error | StdDev | Gen0 | Allocated |
|---|---|---:|---:|---:|---:|---:|
| `Benchmark_ProcessId_NewId` | Sequential UUIDv7 generation | **59.833 ns** | 9.4287 ns | 0.5168 ns | — | **0 B** |
| `Benchmark_SagaCompensation_ExecutionAsync` | Reverse LIFO compensation step execution | **19.339 ns** | 3.8695 ns | 0.2121 ns | 0.0027 | **136 B** |
| `Benchmark_SystemTextJson_Serialize` | Source-generated AOT serialization (`JsonTypeInfo<T>`) | **70.222 ns** | 20.4121 ns | 1.1189 ns | 0.0020 | **104 B** |
| `Benchmark_ProcessCoordinator_ExecuteAsync` | Full Load -> Transition -> CAS Save -> Yield Intents cycle | **328.481 ns** | 86.8136 ns | 4.7585 ns | 0.0143 | **728 B** |
| `Benchmark_SystemTextJson_Deserialize` | Source-generated AOT deserialization (`JsonTypeInfo<T>`) | **172.511 ns** | 13.1279 ns | 0.7196 ns | 0.0050 | **256 B** |
| `Benchmark_ProcessId_TryFormat_ZeroAlloc` | Zero-allocation `ISpanFormattable` UUIDv7 formatting | **1.469 ns** | 0.7390 ns | 0.0405 ns | — | **0 B** |
| `Benchmark_ProcessVersion_TryParse_Span_ZeroAlloc` | Zero-allocation `ISpanParsable` span parsing | **3.756 ns** | 1.0495 ns | 0.0575 ns | — | **0 B** |

### `ExtendedProcessBenchmarks`

| Benchmark Method | Mean Latency | Error | StdDev | Gen0 | Gen1 | Allocated |
|---|---:|---:|---:|---:|---:|---:|
| `LongRunningProcess` | **2,153.5 ns** | 932.8 ns | 51.13 ns | 0.0496 | 0.0458 | **2,642 B** (`2.58 KB`) |
| `BulkEventThroughput` | **10,514.7 ns** | 5,384.0 ns | 295.12 ns | 0.4578 | — | **23,296 B** (`22.75 KB`) |
| `ConcurrentOptimisticConcurrencyRetries` | **486.0 ns** | 325.1 ns | 17.82 ns | 0.0248 | — | **1,270 B** (`1.24 KB`) |
| `CancellationLatency` | **4,100.4 ns** | 1,232.1 ns | 67.53 ns | 0.0305 | — | **1,894 B** (`1.85 KB`) |
| `MemorySoakStability` | **21,559.2 ns** | 9,118.6 ns | 499.82 ns | 0.9155 | — | **46,592 B** (`45.5 KB`) |

> **Baseline Targets & Provenance:** The `.NET 10.0.14` (`20261215-011800`) 12-row measurements above coexist with the loose regression thresholds in `benchmarks/results/baseline.json` (`6` keys) and an earlier `.gitignore`-d 5-row `.NET 10.0.11` local artifact snapshot under `benchmarks/EricksonLopez.Processes.Benchmarks/BenchmarkDotNet.Artifacts/results/` (`Benchmark_ProcessId_NewId = 60.04 ns`, `Benchmark_ProcessCoordinator_ExecuteAsync = 350.96 ns / 888 B`). Re-run `dotnet run --project benchmarks/EricksonLopez.Processes.Benchmarks/EricksonLopez.Processes.Benchmarks.csproj -c Release -- --filter "*" --memory` to capture updated local measurements on your hardware.

---

## 2. Zero-Allocation & Low-Allocation Guarantees

1. **Stack-Allocated Value Identifiers**: `ProcessId`, `CorrelationId`, `CausationId`, `MessageId`, `ProcessType`, `ProcessVersion`, and `Revision` are immutable `readonly record struct` types passed by value with zero boxing allocations (`0 B` on `ProcessId.NewId()`).
2. **Span-First Formatting & UTF-8 Parsing**: Every strong identifier implements `ISpanFormattable`, `ISpanParsable<TSelf>`, and `IUtf8SpanParsable<TSelf>`, parsing and formatting directly into caller `Span<char>` / `ReadOnlySpan<byte>` buffers without string allocations.
3. **`ValueTask` Fast Path**: `IProcessHandler<TState, TEvent>.HandleAsync`, `ICompensationHandler<TState>.CompensateAsync`, and `IProcessStore<TState>` operations return `ValueTask<...>` to eliminate heap `Task` allocations on synchronous and cached paths.
4. **Shared Empty Singletons**: `ProcessContext` reuses `FrozenDictionary<string, object?>.Empty` and `ProcessTransitionResult<TState>` reuses static empty effect/compensation lists to minimize coordinator cycle overhead.
5. **Listener-Guarded Telemetry & Connection Scoping**: `ProcessDiagnostics.ActivitySource.HasListeners()` prevents span/tag allocation when collectors are disabled, while `IProcessStore<TState>.BeginConnectionScopeAsync()` eliminates pool checkout churn across OCC retry loops.
