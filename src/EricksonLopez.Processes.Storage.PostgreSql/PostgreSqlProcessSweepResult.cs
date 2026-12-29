// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Represents the outcome of a single <see cref="PostgreSqlProcessSweeper{TState}.SweepOnceAsync"/> cycle.
/// </summary>
/// <param name="LockAcquired"><see langword="true"/> if this worker acquired the PostgreSQL transaction-scoped advisory lock (<c>pg_try_advisory_xact_lock</c>); otherwise, <see langword="false"/>.</param>
/// <param name="InspectedCount">The number of stale process instances retrieved during the sweep.</param>
/// <param name="RecoveredCount">The number of stale process instances successfully processed by the recovery handler.</param>
/// <param name="SweptAt">The UTC timestamp when the sweep cycle executed.</param>
public readonly record struct PostgreSqlProcessSweepResult(
    bool LockAcquired,
    int InspectedCount,
    int RecoveredCount,
    DateTimeOffset SweptAt);
