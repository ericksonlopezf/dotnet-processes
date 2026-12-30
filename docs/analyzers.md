<!-- Copyright © Erickson Lopez. MIT License. -->

# Roslyn Analyzers Reference — EricksonLopez.Processes.Analyzers

Compile-time finite state machine and saga diagnostics enforced by `EricksonLopez.Processes.Analyzers` (`ProcessTransitionAnalyzer`, `0` CodeFixProviders; evaluates concrete non-abstract process/saga classes).

---

## Rule Summary

| Rule ID | Analyzer | Severity | Category |
|---|---|---|---|
| [`PROC001`](#proc001) | `ProcessTransitionAnalyzer` | Warning | Design |
| [`PROC002`](#proc002) | `ProcessTransitionAnalyzer` | Info | Reliability |
| [`PROC003`](#proc003) | `ProcessTransitionAnalyzer` | Warning | Design |

---

### PROC001

- **Title:** Process definition missing initial state handler
- **Severity:** Warning
- **Category:** Design
- **Remediation:** Configure an initial state transition handler in your `[ProcessDefinition]` or `[SagaDefinition]` class.

### PROC002

- **Title:** Saga definition missing compensation logic
- **Severity:** Info
- **Category:** Reliability
- **Remediation:** Implement `ICompensationHandler` or declare compensating steps for `[SagaDefinition]` classes.

### PROC003

- **Title:** Process definition contains dead-end or unreachable terminal state
- **Severity:** Warning
- **Category:** Design
- **Remediation:** Ensure every non-terminal state (`Running`, `Suspended`, `Compensating`) has a reachable path to `Completed`, `Failed`, or `Compensated`.
