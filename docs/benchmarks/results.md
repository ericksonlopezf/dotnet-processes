# Official Benchmark Results: EricksonLopez.Processes

**Execution Environment (Verified `.NET 10.0.14` Audit Run `20261215-011800`):**
- **Runtime:** .NET 10.0.14 (10.0.1426.52326), `.NET SDK 10.0.403`, X64 RyuJIT x86-64-v4
- **Hardware:** AMD Ryzen 7 9800X3D 4.70GHz, 1 CPU, 8 logical and 8 physical cores (Windows 11 `10.0.26300.10251`)
- **Harness:** BenchmarkDotNet v0.15.8 (`ShortRun`: `IterationCount=3`, `LaunchCount=1`, `WarmupCount=3`)
- **Configuration:** Release Build, MemoryDiagnoser

---

## 1. Key Performance Metrics (`ProcessBenchmarks`)

| Benchmark Method | Workload / Operation | Mean Latency | Error | StdDev | Gen0 | Gen1 | Allocated |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| `Benchmark_ProcessId_NewId` | Sequential UUIDv7 generation with embedded timestamp | **59.833 ns** | 9.4287 ns | 0.5168 ns | - | - | **0 B** |
| `Benchmark_ProcessCoordinator_ExecuteAsync` | Full cycle: Load -> Transition -> CAS Save -> Yield Intents | **328.481 ns** | 86.8136 ns | 4.7585 ns | 0.0143 | - | **728 B** |
| `Benchmark_SagaCompensation_ExecutionAsync` | Reverse LIFO compensation step computation | **19.339 ns** | 3.8695 ns | 0.2121 ns | 0.0027 | - | **136 B** |
| `Benchmark_SystemTextJson_Serialize` | Source-generated AOT serialization via `JsonTypeInfo<T>` | **70.222 ns** | 20.4121 ns | 1.1189 ns | 0.0020 | - | **104 B** |
| `Benchmark_SystemTextJson_Deserialize` | Source-generated AOT deserialization via `JsonTypeInfo<T>` | **172.511 ns** | 13.1279 ns | 0.7196 ns | 0.0050 | - | **256 B** |
| `Benchmark_ProcessId_TryFormat_ZeroAlloc` | Zero-allocation `ISpanFormattable` UUIDv7 formatting | **1.469 ns** | 0.7390 ns | 0.0405 ns | - | - | **0 B** |
| `Benchmark_ProcessVersion_TryParse_Span_ZeroAlloc` | Zero-allocation `ISpanParsable` span parsing | **3.756 ns** | 1.0495 ns | 0.0575 ns | - | - | **0 B** |

### Extended Benchmarks (`ExtendedProcessBenchmarks`)

| Benchmark Method | Mean Latency | Error | StdDev | Gen0 | Gen1 | Allocated |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| `LongRunningProcess` | **2,153.5 ns** | 932.8 ns | 51.13 ns | 0.0496 | 0.0458 | **2,642 B** (`2.58 KB`) |
| `BulkEventThroughput` | **10,514.7 ns** | 5,384.0 ns | 295.12 ns | 0.4578 | - | **23,296 B** (`22.75 KB`) |
| `ConcurrentOptimisticConcurrencyRetries` | **486.0 ns** | 325.1 ns | 17.82 ns | 0.0248 | - | **1,270 B** (`1.24 KB`) |
| `CancellationLatency` | **4,100.4 ns** | 1,232.1 ns | 67.53 ns | 0.0305 | - | **1,894 B** (`1.85 KB`) |
| `MemorySoakStability` | **21,559.2 ns** | 9,118.6 ns | 499.82 ns | 0.9155 | - | **46,592 B** (`45.5 KB`) |

> **Artifact Provenance:** `ProcessBenchmarks` raw output is archived in [`benchmarks/EricksonLopez.Processes.Benchmarks/BenchmarkDotNet.Artifacts/results/`](../../benchmarks/EricksonLopez.Processes.Benchmarks/BenchmarkDotNet.Artifacts/results/). `ExtendedProcessBenchmarks` measurements above come from the `20261215-011800` benchmark run and are tracked in `benchmarks/results/baseline.json`; re-run with `--filter "*ExtendedProcessBenchmarks*"` to regenerate the GitHub markdown artifact.

> **Baseline Targets (`benchmarks/results/baseline.json`)**: The PR regression gate tracks zero-allocation bounds (`Benchmark_ProcessId_TryFormat_ZeroAlloc`, `Benchmark_ProcessVersion_TryParse_Span_ZeroAlloc`) and latency thresholds against `benchmarks/results/baseline.json`.

---

## 2. Allocation & Throughput Analysis

1. **Zero-Allocation Identifiers (`ProcessId`, `Revision`, `ProcessVersion`, `CorrelationId`)**:
   - All identifiers are immutable `readonly record struct` instances passed by value on the stack.
   - Calling `ProcessId.NewId()`, `TryFormat`, and `ProcessVersion.TryParse` incurs **0 bytes Heap allocation**.
   - `ISpanParsable<TSelf>`, `IUtf8SpanParsable<TSelf>`, and `ISpanFormattable` implementations format and parse identifiers directly on stack buffers (`stackalloc char[]` / UTF-8 spans) with zero intermediate string allocations.

2. **Coordinator Execution Hotpath**:
   - Total in-memory coordinator overhead is **328.481 ns** with **728 B** measured heap allocation on the `.NET 10.0.14` BenchmarkDotNet run across the load-transition-save pipeline.
   - `ProcessDiagnostics.ActivitySource.HasListeners()` guards bypass string formatting and activity instantiation when tracing is disabled.
   - Metric telemetry utilizes `System.Diagnostics.TagList` structs and bounded `ProcessFailureCategory` tags to avoid boxing primitive integers/enums and prevent cardinality explosion.

3. **Native AOT Serialization**:
   - 100% reflection-free JSON serialization powered by compile-time `JsonSerializerContext` with a default **64 KB** payload safety ceiling (`DefaultMaxPayloadSizeBytes`).

---

## 3. Conclusions

`EricksonLopez.Processes` delivers sub-microsecond state transition latency and deterministic, bounded Heap allocations, ensuring maximum compute density and minimal GC pressure in high-throughput enterprise event streams.

