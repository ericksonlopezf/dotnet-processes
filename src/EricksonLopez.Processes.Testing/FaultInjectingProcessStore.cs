// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.Testing;

/// <summary>
/// Provides an in-memory test store decorator that injects simulated faults, concurrency conflicts, or forced errors for resilience testing.
/// </summary>
/// <typeparam name="TState">The strongly typed process state type.</typeparam>
public sealed class FaultInjectingProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    private readonly IProcessStore<TState> _innerStore;
    private readonly Lock _configGate = new();
    private int _concurrencyConflictsToSimulate;
    private ProcessSaveResult? _forcedSaveResult;
    private Exception? _exceptionToThrowOnSave;
    private Exception? _exceptionToThrowOnGet;
    private Exception? _exceptionToThrowOnExists;
    private bool? _forcedExistsResult;
    private Exception? _exceptionToThrowOnGetByCorrelationId;
    private ProcessInstance<TState>? _forcedGetByCorrelationIdResult;

    /// <summary>
    /// Initializes a new instance of the <see cref="FaultInjectingProcessStore{TState}"/> class with an optional inner store.
    /// </summary>
    /// <param name="innerStore">The underlying process store, or <see langword="null"/> to create an <see cref="InMemoryProcessStore{TState}"/>.</param>
    public FaultInjectingProcessStore(IProcessStore<TState>? innerStore = null)
    {
        _innerStore = innerStore ?? new InMemoryProcessStore<TState>();
    }

    /// <summary>
    /// Gets the underlying wrapped <see cref="IProcessStore{TState}"/>.
    /// </summary>
    public IProcessStore<TState> InnerStore => _innerStore;

    /// <summary>
    /// Gets or sets the number of transient concurrency conflict results to simulate on successive saves.
    /// </summary>
    public int ConcurrencyConflictsToSimulate
    {
        get => Volatile.Read(ref _concurrencyConflictsToSimulate);
        set => Volatile.Write(ref _concurrencyConflictsToSimulate, Math.Max(0, value));
    }

    /// <summary>
    /// Gets or sets a forced <see cref="ProcessSaveResult"/> to return unconditionally on saves.
    /// </summary>
    public ProcessSaveResult? ForcedSaveResult
    {
        get { lock (_configGate) { return _forcedSaveResult; } }
        set { lock (_configGate) { _forcedSaveResult = value; } }
    }

    /// <summary>
    /// Gets or sets an exception to throw unconditionally during <see cref="SaveAsync"/>.
    /// </summary>
    public Exception? ExceptionToThrowOnSave
    {
        get => Volatile.Read(ref _exceptionToThrowOnSave);
        set => Volatile.Write(ref _exceptionToThrowOnSave, value);
    }

    /// <summary>
    /// Gets or sets an exception to throw unconditionally during <see cref="GetByIdAsync"/>.
    /// </summary>
    public Exception? ExceptionToThrowOnGet
    {
        get => Volatile.Read(ref _exceptionToThrowOnGet);
        set => Volatile.Write(ref _exceptionToThrowOnGet, value);
    }

    /// <summary>
    /// Gets or sets an exception to throw unconditionally during <see cref="ExistsAsync"/>.
    /// </summary>
    public Exception? ExceptionToThrowOnExists
    {
        get => Volatile.Read(ref _exceptionToThrowOnExists);
        set => Volatile.Write(ref _exceptionToThrowOnExists, value);
    }

    /// <summary>
    /// Gets or sets a forced result to return unconditionally during <see cref="ExistsAsync"/>.
    /// </summary>
    public bool? ForcedExistsResult
    {
        get { lock (_configGate) { return _forcedExistsResult; } }
        set { lock (_configGate) { _forcedExistsResult = value; } }
    }

    /// <summary>
    /// Gets or sets an exception to throw unconditionally during <see cref="GetByCorrelationIdAsync"/>.
    /// </summary>
    public Exception? ExceptionToThrowOnGetByCorrelationId
    {
        get => Volatile.Read(ref _exceptionToThrowOnGetByCorrelationId);
        set => Volatile.Write(ref _exceptionToThrowOnGetByCorrelationId, value);
    }

    /// <summary>
    /// Gets or sets a forced result to return unconditionally during <see cref="GetByCorrelationIdAsync"/>.
    /// </summary>
    public ProcessInstance<TState>? ForcedGetByCorrelationIdResult
    {
        get => Volatile.Read(ref _forcedGetByCorrelationIdResult);
        set => Volatile.Write(ref _forcedGetByCorrelationIdResult, value);
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<IAsyncDisposable?> BeginConnectionScopeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _innerStore.BeginConnectionScopeAsync(cancellationToken);
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ex = ExceptionToThrowOnGet;
        if (ex is not null)
        {
            throw ex;
        }

        return _innerStore.GetByIdAsync(id, cancellationToken);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        cancellationToken.ThrowIfCancellationRequested();

        var ex = ExceptionToThrowOnSave;
        if (ex is not null)
        {
            throw ex;
        }

        var forced = ForcedSaveResult;
        if (forced.HasValue)
        {
            return ValueTask.FromResult(forced.Value);
        }

        if (TryConsumeSimulatedConflict())
        {
            return ValueTask.FromResult(ProcessSaveResult.ConcurrencyConflict);
        }

        return _innerStore.SaveAsync(instance, cancellationToken);
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ex = ExceptionToThrowOnExists;
        if (ex is not null)
        {
            throw ex;
        }

        var forced = ForcedExistsResult;
        if (forced.HasValue)
        {
            return ValueTask.FromResult(forced.Value);
        }

        return _innerStore.ExistsAsync(id, cancellationToken);
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> has been canceled.</exception>
    public ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ex = ExceptionToThrowOnGetByCorrelationId;
        if (ex is not null)
        {
            throw ex;
        }

        var forced = ForcedGetByCorrelationIdResult;
        if (forced is not null)
        {
            return ValueTask.FromResult<ProcessInstance<TState>?>(forced);
        }

        return _innerStore.GetByCorrelationIdAsync(correlationId, cancellationToken);
    }

    private bool TryConsumeSimulatedConflict()
    {
        while (true)
        {
            var current = Volatile.Read(ref _concurrencyConflictsToSimulate);
            if (current <= 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _concurrencyConflictsToSimulate, current - 1, current) == current)
            {
                return true;
            }
        }
    }
}
