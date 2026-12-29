// Copyright © Erickson Lopez. MIT License.
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Processes.Outbox;

using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;

/// <summary>
/// Defines a contract for dispatching process effects to a transactional outbox.
/// </summary>
public interface IProcessOutboxDispatcher
{
    /// <summary>
    /// Dispatches a sequence of process effects to the outbox within the specified transaction context.
    /// </summary>
    /// <param name="effects">The collection of process effects to dispatch.</param>
    /// <param name="processId">The unique process identifier.</param>
    /// <param name="transaction">The active outbox transaction context, or <see langword="null"/> if omitted (implementations may require a non-<see langword="null"/> context).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) dispatch operation.</returns>
    ValueTask DispatchEffectsAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Dispatches a sequence of process effects to the outbox preserving explicit business correlation and causation metadata.
    /// </summary>
    /// <param name="effects">The collection of process effects to dispatch.</param>
    /// <param name="processId">The unique process identifier.</param>
    /// <param name="correlationId">The business correlation identifier associated with the process instance.</param>
    /// <param name="causationId">The optional causation identifier of the triggering message or transition.</param>
    /// <param name="transaction">The active outbox transaction context, or <see langword="null"/> if omitted (implementations may require a non-<see langword="null"/> context).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) dispatch operation.</returns>
    ValueTask DispatchEffectsAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        CorrelationId correlationId,
        CausationId? causationId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default) =>
        DispatchEffectsAsync(effects, processId, transaction, cancellationToken);

    /// <summary>
    /// Dispatches a single process effect to the outbox within the specified transaction context.
    /// </summary>
    /// <param name="effect">The process effect to dispatch.</param>
    /// <param name="processId">The unique process identifier.</param>
    /// <param name="transaction">The active outbox transaction context, or <see langword="null"/> if omitted (implementations may require a non-<see langword="null"/> context).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) dispatch operation.</returns>
    ValueTask DispatchEffectAsync(
        ProcessEffect effect,
        ProcessId processId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Dispatches a single process effect to the outbox preserving explicit business correlation and causation metadata.
    /// </summary>
    /// <param name="effect">The process effect to dispatch.</param>
    /// <param name="processId">The unique process identifier.</param>
    /// <param name="correlationId">The business correlation identifier associated with the process instance.</param>
    /// <param name="causationId">The optional causation identifier of the triggering message or transition.</param>
    /// <param name="transaction">The active outbox transaction context, or <see langword="null"/> if omitted (implementations may require a non-<see langword="null"/> context).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) dispatch operation.</returns>
    ValueTask DispatchEffectAsync(
        ProcessEffect effect,
        ProcessId processId,
        CorrelationId correlationId,
        CausationId? causationId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default) =>
        DispatchEffectAsync(effect, processId, transaction, cancellationToken);

    /// <summary>
    /// Dispatches a batch of process effects to the outbox within the specified transaction context preserving full message metadata.
    /// </summary>
    /// <param name="effects">The collection of process effects to dispatch as a batch.</param>
    /// <param name="processId">The unique process identifier.</param>
    /// <param name="transaction">The required outbox transaction context.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) batch dispatch operation.</returns>
    ValueTask DispatchBatchAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        IOutboxTransactionContext transaction,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Dispatches a batch of process effects to the outbox preserving explicit business correlation and causation metadata.
    /// </summary>
    /// <param name="effects">The collection of process effects to dispatch as a batch.</param>
    /// <param name="processId">The unique process identifier.</param>
    /// <param name="correlationId">The business correlation identifier associated with the process instance.</param>
    /// <param name="causationId">The optional causation identifier of the triggering message or transition.</param>
    /// <param name="transaction">The required outbox transaction context.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) batch dispatch operation.</returns>
    ValueTask DispatchBatchAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        CorrelationId correlationId,
        CausationId? causationId,
        IOutboxTransactionContext transaction,
        CancellationToken cancellationToken = default) =>
        DispatchBatchAsync(effects, processId, transaction, cancellationToken);
}
