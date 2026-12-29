# Showcase — Level 05: Processing & Concurrency (OCC / CAS / Composite Keys / Effects)

**Level 05** explores in depth the mechanics of Optimistic Concurrency Control (OCC CAS), deterministic composite key generation, and exhaustive inspection of all `ProcessEffect` variants.

---

## Covered Components

1. **Optimistic Concurrency Control Loop (OCC CAS)**:
   - Monotonic `Revision` token.
   - `FaultInjectingProcessStore<TState>` to simulate concurrent CAS collisions on demand.
   - Exponential backoff formula with cryptographic PRNG jitter (`CreateExponentialBackoffStrategy`).
   - Automatic retry loop up to `MaxConcurrencyRetries` before raising `ConcurrencyConflictException`.

2. **Composite Correlation Keys**:
   - `CompositeCorrelationKey.From(...)` with 2, 3, or 4 parts.
   - Deterministic `CorrelationId` generation via little-endian SHA-256 hashing of escaped segments for partition routing in distributed clusters.

3. **Complete Catalog of `ProcessEffect` Variants**:
   - `ProcessEffect.Command`: `GetPayload<T>()`, `TryGetPayload<T>()`.
   - `ProcessEffect.Event`: `GetPayload<T>()`, `TryGetPayload<T>()`.
   - `ProcessEffect.ScheduleTimeout`: `GetTrigger<T>()`, `TryGetTrigger<T>()`.
   - `ProcessEffect.Compensation`: `Action.ExtractPayload<T>()`.

---

## OCC Conflict Resolution Diagram

```mermaid
sequenceDiagram
    participant Worker1 as Worker A (Wins)
    participant Worker2 as Worker B (Collides)
    participant Store as IProcessStore
    
    Worker1->>Store: "SaveAsync (expects Rev 1, saves Rev 2)"
    Store-->>Worker1: "ProcessSaveResult.Success"
    
    Worker2->>Store: "SaveAsync (expects Rev 1, collision)"
    Store-->>Worker2: "ProcessSaveResult.ConcurrencyConflict"
    Note over Worker2: Jittered exponential backoff delay
    Worker2->>Store: "GetByIdAsync (reloads state with Rev 2)"
    Worker2->>Store: "SaveAsync (expects Rev 2, saves Rev 3)"
    Store-->>Worker2: "ProcessSaveResult.Success"
```

---

## Showcase Execution

Executable code: `samples/EricksonLopez.Processes.Showcase/Levels/Level05_ProcessingAndConcurrency.cs`

```bash
dotnet run --project samples/EricksonLopez.Processes.Showcase -- --level=5
```
