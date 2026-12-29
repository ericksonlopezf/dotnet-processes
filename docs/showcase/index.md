<!-- Copyright © Erickson Lopez. MIT License. -->
# Showcase Official Documentation — EricksonLopez.Processes

Progressive learning guide and executable documentation for the official reference architecture of **EricksonLopez.Processes** in .NET 10.

---

## Progressive Pedagogical Structure (Levels 00 to 11)

| Level | Guide Document | Code Module | Topic and Demonstrated Capabilities |
| :---: | :--- | :--- | :--- |
| **00** | [Level 00: Conceptual Architecture](level-00-conceptual.md) | `Levels/Level00_Conceptual.cs` | Architectural axioms, five formal invariant axes, OCC vs distributed lock models, and trade-offs. |
| **01** | [Level 01: Quick Start](level-01-quickstart.md) | `Levels/Level01_QuickStart.cs` | Minimal working process: `IProcessState`, `IProcessHandler`, `IProcessCorrelation`, `InMemoryProcessStore`, `ProcessCoordinator`. |
| **02** | [Level 02: Full Configuration](level-02-full-configuration.md) | `Levels/Level02_FullConfiguration.cs` | Dependency injection (`AddProcesses`, `AddProcessCoordinator`), `ProcessCoordinatorOptions`, AOT serializer & all 7 identifier converters, `ProcessContext`, value object parsing. |
| **03** | [Level 03: Real-World Use Cases](level-03-real-world-use-cases.md) | `Levels/Level03_RealWorldUseCases.cs` | Distributed sagas (`ISaga`, `ICompensationHandler`, LIFO rollback) and suspended invoice certification process managers. |
| **04** | [Level 04: Advanced Integration](level-04-advanced-integration.md) | `Levels/Level04_AdvancedIntegration.cs` | Side-effect dispatching (`OutboxProcessDispatcher`, `MediatorProcessDispatcher`, `EventProcessDispatcher`) and compile-time `ProcessSourceGenerator` / Roslyn analyzers. |
| **05** | [Level 05: Processing and Concurrency](level-05-processing-and-concurrency.md) | `Levels/Level05_ProcessingAndConcurrency.cs` | OCC CAS retry loop with jittered exponential backoff, `FaultInjectingProcessStore`, `CompositeCorrelationKey` (SHA-256), and all `ProcessEffect` variants. |
| **06** | [Level 06: Error Handling and Recovery](level-06-error-handling-and-recovery.md) | `Levels/Level06_ErrorHandlingAndRecovery.cs` | Exception taxonomy, `ProcessDefinitionBuilder` FSM graph validation, and all `ProcessSaveResult` outcomes. |
| **07** | [Level 07: Scalability and Performance](level-07-scalability-and-performance.md) | `Levels/Level07_ScalabilityAndPerformance.cs` | Zero-allocation UTF-8 span parsing/formatting, high-throughput in-memory loop, and native OpenTelemetry observability (`ProcessDiagnostics`). |
| **08** | [Level 08: Customization and Extensibility](level-08-customization.md) | `Levels/Level08_Customization.cs` | Custom stores, binary serializers, `ISagaSnapshotRepository`, relational DTOs (`ProcessStateRecord`, `PersistedCompensationStepRecord`), and `IProcessProjectionWriter`. |
| **09** | [Level 09: Extensions and Storage](level-09-extensions-and-storage.md) | `Levels/Level09_ExtensionsAndStorage.cs` | All 6 RDBMS storage providers (`PostgreSql`, `SqlServer`, `Sqlite`, `MySql`, `MariaDb`, `Oracle`), schema DDL/GIN/sweeper APIs, real SQLite in-memory transactions, and identifier bridges. |
| **10** | [Level 10: Enterprise Architecture](level-10-enterprise-architecture.md) | `Levels/Level10_EnterpriseArchitecture.cs` | Zero-downtime hot schema migration pipeline (`ProcessStateMigrationPipeline`) and Native AOT compilation with `GeneratedProcessRegistry`. |
| **11** | [Level 11: Comprehensive API Coverage Gate](level-11-comprehensive-api-coverage.md) | `Levels/Level11_ComprehensiveApiCoverage.cs` | Semantic completion covering `CompensationStepJsonSerializer`, checkpointed `CompensateAsync`, `FaultInjectingProcessStore` hooks, multi-store transaction/connection scopes, and test doubles. |

---

## Companion Architecture References

- [Exhaustive Public API Inventory](api-inventory.md) — 9-column authoritative contract across all 16 packages under `src/`.
- [Functional & Invariant Map](functional-map.md) — Archetype III state transitions, 5 formal invariant axes, and AST Mermaid diagrams.

---

## Running the Showcase

### Run all progressive levels (CI / non-interactive):
```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase -- --all
```

### Run a specific level (0 to 11):
```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase -- --level=3
```
Supported level filters: `0`..`11` (e.g., `--level=0`, `--level=11`, `-a`, `--all`).

### Interactive menu:
```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase
```
