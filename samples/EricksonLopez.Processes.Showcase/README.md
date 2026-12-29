# EricksonLopez.Processes Showcase

The official executable reference implementation and learning architecture for **EricksonLopez.Processes**.

This showcase demonstrates 100% of the library's public API across **12 progressive learning levels (`Level 00` to `Level 11`)**, adhering strictly to zero-reflection, trimming-safe, and Native AOT-ready design constraints in .NET 10.

---

## How to Run

### Run All Progressive Levels (Automated / Non-Interactive)
```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase -- --all
```

### Run a Specific Level
```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase -- --level=3
```
Supported level numbers: `0` through `11`.

### Interactive Menu
```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase
```

---

## Progressive Architecture

| Level | File | Topic | Key Types & APIs Covered |
| :--- | :--- | :--- | :--- |
| **00** | `Levels/Level00_Conceptual.cs` | Conceptual & Invariant Foundation | Five invariant axes, state persistence vs runtime locks, OCC CAS tokens |
| **01** | `Levels/Level01_QuickStart.cs` | Quick Start | `IProcessState`, `IProcess<TState>`, `IProcessHandler`, `IProcessCorrelation`, `InMemoryProcessStore`, `ProcessCoordinator` |
| **02** | `Levels/Level02_FullConfiguration.cs` | Configuration, Options & AOT JSON | `AddProcesses`, `AddProcessCoordinator`, `ProcessCoordinatorOptions`, `SystemTextJsonProcessStateSerializer`, `ProcessJsonSerializerOptions`, 7 JSON converters, `ProcessRegistry`, `ProcessContext.Create`, value objects |
| **03** | `Levels/Level03_RealWorldUseCases.cs` | Real-World Domain Scenarios | `ISaga<TState>`, `ICompensationHandler`, LIFO rollback, `ProcessEffect.ScheduleTimeout`, `ProcessStatus.Suspended` |
| **04** | `Levels/Level04_AdvancedIntegration.cs` | Pipelines, Dispatchers & Roslyn Tooling | `GeneratedProcessRegistry`, `AddGeneratedProcesses()`, `ProcessTransitionAnalyzer` (`PROC001`–`PROC003`), `OutboxProcessDispatcher`, `MediatorProcessDispatcher`, `EventProcessDispatcher` |
| **05** | `Levels/Level05_ProcessingAndConcurrency.cs` | Execution Mechanics & Concurrency | `FaultInjectingProcessStore`, OCC backoff retries, `CompositeCorrelationKey` (`From`/`Create`/`Parse`/`TryParse`/`TryFormat`), all `ProcessEffect` variants |
| **06** | `Levels/Level06_ErrorHandlingAndRecovery.cs` | Fault Models & Recovery | Exception taxonomy, `ProcessExecutionResult`, `ProcessTransitionResult`, `ProcessDefinitionBuilder`, `ProcessSaveResult` values |
| **07** | `Levels/Level07_ScalabilityAndPerformance.cs` | Throughput, Zero-Alloc & Diagnostics | Sequential throughput, UTF-8 span parsing, `ProcessDiagnostics` (`ActivitySource`, `Meter`, `ProcessFailureCategory`, `ScrubSensitiveData`) |
| **08** | `Levels/Level08_Customization.cs` | Custom Extensibility & Seam Replacement | Custom `IProcessStore`, `IProcessStateSerializer`, `ISagaSnapshotRepository`, `IProcessProjectionWriter`, `ProcessStateRecord` |
| **09** | `Levels/Level09_ExtensionsAndStorage.cs` | Satellite Packages & Storage Engines | 6 RDBMS DI providers, autonomous SQLite `:memory:` execution + `BeginTransactionScope`, `PostgreSqlProcessSchema`, `PostgreSqlProcessSweeper`, `ProcessEventsIdentifierExtensions` |
| **10** | `Levels/Level10_EnterpriseArchitecture.cs` | Enterprise Architecture | `ProcessStateMigrationPipeline`, `IProcessStateMigrator`, layered DI + Native AOT `JsonSerializerContext` |
| **11** | `Levels/Level11_ComprehensiveApiCoverage.cs` | Comprehensive API Coverage Gate | `CompensationStepJsonSerializer`, `CompensateAsync` checkpoint callback, `Testing.Doubles`, all remaining overloads & diagnostics |
