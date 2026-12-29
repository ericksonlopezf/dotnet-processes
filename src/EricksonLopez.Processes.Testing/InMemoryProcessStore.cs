// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.Testing;

/// <summary>
/// Provides a thread-safe in-memory store simulating atomic optimistic concurrency control with strict relational SQL parity for unit and integration tests.
/// </summary>
/// <typeparam name="TState">The state type.</typeparam>
public sealed class InMemoryProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    private readonly ConcurrentDictionary<ProcessId, ProcessInstance<TState>> _instances = new();
    private readonly Lock _lock = new();

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _instances.TryGetValue(id, out var instance);
        return ValueTask.FromResult(instance);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_instances.TryGetValue(instance.Id, out var existing))
            {
                if (instance.Revision != Revision.Initial)
                {
                    return ValueTask.FromResult(ProcessSaveResult.NotFound);
                }

                _instances[instance.Id] = instance;
                return ValueTask.FromResult(ProcessSaveResult.Success);
            }

            if (instance.Revision == Revision.Initial || existing.Revision.Value != instance.Revision.Value - 1)
            {
                return ValueTask.FromResult(ProcessSaveResult.ConcurrencyConflict);
            }

            _instances[instance.Id] = instance;
            return ValueTask.FromResult(ProcessSaveResult.Success);
        }
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_instances.ContainsKey(id));
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ProcessInstance<TState>? bestMatch = null;
        foreach (var kvp in _instances)
        {
            var candidate = kvp.Value;
            if (candidate.CorrelationId == correlationId)
            {
                if (bestMatch is null ||
                    candidate.CreatedAt > bestMatch.CreatedAt ||
                    (candidate.CreatedAt == bestMatch.CreatedAt && candidate.Id.CompareTo(bestMatch.Id) > 0))
                {
                    bestMatch = candidate;
                }
            }
        }

        return ValueTask.FromResult(bestMatch);
    }
}
