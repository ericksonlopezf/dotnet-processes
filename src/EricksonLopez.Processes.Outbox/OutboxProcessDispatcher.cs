// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Processes.Outbox;

using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

/// <summary>
/// Dispatches process manager side-effect intents reliably via an outbox persistence mechanism.
/// </summary>
public sealed class OutboxProcessDispatcher : IProcessOutboxDispatcher
{
    private readonly IOutbox _outbox;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxProcessDispatcher"/> class with the specified outbox and time provider.
    /// </summary>
    /// <param name="outbox">The outbox instance.</param>
    /// <param name="timeProvider">The optional time provider for deterministic timestamp generation, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="outbox"/> is <see langword="null"/>.</exception>
    public OutboxProcessDispatcher(IOutbox outbox, TimeProvider? timeProvider = null)
    {
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Derives the correlation and causation identifiers from <paramref name="processId"/> and requires a non-<see langword="null"/>
    /// <paramref name="transaction"/> context.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public ValueTask DispatchEffectsAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var fallbackCorrelation = CorrelationId.From(processId.Value.ToString());
        return DispatchEffectsAsync(effects, processId, fallbackCorrelation, causationId: null, transaction, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Requires an active <paramref name="transaction"/> context to uphold transactional outbox consistency.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public async ValueTask DispatchEffectsAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        CorrelationId correlationId,
        CausationId? causationId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effects);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "An active IOutboxTransactionContext is required to dispatch outbox effects. Omitting the transaction context violates transactional outbox consistency.");
        }

        foreach (var effect in effects)
        {
            await DispatchEffectAsync(effect, processId, correlationId, causationId, transaction, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Derives the correlation and causation identifiers from <paramref name="processId"/> and requires a non-<see langword="null"/>
    /// <paramref name="transaction"/> context.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public ValueTask DispatchEffectAsync(
        ProcessEffect effect,
        ProcessId processId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var fallbackCorrelation = CorrelationId.From(processId.Value.ToString());
        return DispatchEffectAsync(effect, processId, fallbackCorrelation, causationId: null, transaction, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Requires an active <paramref name="transaction"/> context. Falls back to <paramref name="processId"/> when
    /// <paramref name="correlationId"/> or <paramref name="causationId"/> is uninitialized or white-space.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public async ValueTask DispatchEffectAsync(
        ProcessEffect effect,
        ProcessId processId,
        CorrelationId correlationId,
        CausationId? causationId,
        IOutboxTransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effect);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "An active IOutboxTransactionContext is required to dispatch outbox effects. Omitting the transaction context violates transactional outbox consistency.");
        }

        using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
            ? ProcessDiagnostics.ActivitySource.StartActivity("messaging.dispatch", ActivityKind.Producer)
            : null;
        if (activity is not null)
        {
            activity.SetTag("messaging.system", "outbox");
            activity.SetTag("messaging.operation", "publish");
            activity.SetTag("process.id", processId.Value.ToString());
            activity.SetTag("process.effect.type", effect.GetType().Name);
        }

        var resolvedCorrelation = string.IsNullOrWhiteSpace(correlationId.Value)
            ? processId.Value.ToString()
            : correlationId.Value;
        var resolvedCausation = causationId is { Value: { Length: > 0 } explicitCause } && !string.IsNullOrWhiteSpace(explicitCause)
            ? explicitCause
            : processId.Value.ToString();

        await StoreEffectWithMetadataAsync(effect, resolvedCorrelation, resolvedCausation, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Derives the correlation and causation identifiers from <paramref name="processId"/> and requires a non-<see langword="null"/>
    /// <paramref name="transaction"/> context.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public ValueTask DispatchBatchAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        IOutboxTransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var fallbackCorrelation = CorrelationId.From(processId.Value.ToString());
        return DispatchBatchAsync(effects, processId, fallbackCorrelation, causationId: null, transaction, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Requires an active <paramref name="transaction"/> context. Observes <paramref name="cancellationToken"/>
    /// before storing each effect in the batch.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public async ValueTask DispatchBatchAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        CorrelationId correlationId,
        CausationId? causationId,
        IOutboxTransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effects);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "An active IOutboxTransactionContext is required to dispatch outbox effects in batch. Omitting the transaction context violates transactional outbox consistency.");
        }

        var effectList = effects as IReadOnlyList<ProcessEffect> ?? System.Linq.Enumerable.ToList(effects);
        if (effectList.Count == 0)
        {
            return;
        }

        using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
            ? ProcessDiagnostics.ActivitySource.StartActivity("messaging.dispatch", ActivityKind.Producer)
            : null;
        if (activity is not null)
        {
            activity.SetTag("messaging.system", "outbox");
            activity.SetTag("messaging.operation", "publish_batch");
            activity.SetTag("process.id", processId.Value.ToString());
            activity.SetTag("messaging.batch.message_count", effectList.Count);
        }

        var resolvedCorrelation = string.IsNullOrWhiteSpace(correlationId.Value)
            ? processId.Value.ToString()
            : correlationId.Value;
        var resolvedCausation = causationId is { Value: { Length: > 0 } explicitCause } && !string.IsNullOrWhiteSpace(explicitCause)
            ? explicitCause
            : processId.Value.ToString();

        foreach (var effect in effectList)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await StoreEffectWithMetadataAsync(effect, resolvedCorrelation, resolvedCausation, transaction, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask StoreEffectWithMetadataAsync(
        ProcessEffect effect,
        string correlationId,
        string causationId,
        IOutboxTransactionContext transaction,
        CancellationToken cancellationToken)
    {
        switch (effect)
        {
            case ProcessEffect.Command command:
                {
                    var metadata = new OutboxMessageMetadata(
                        correlationId: correlationId,
                        causationId: causationId,
                        messageType: command.CommandType);

                    await _outbox.StoreAsync(
                        command.CommandPayload,
                        transaction,
                        metadata,
                        null,
                        cancellationToken).ConfigureAwait(false);
                    break;
                }

            case ProcessEffect.Event evt:
                {
                    var metadata = new OutboxMessageMetadata(
                        correlationId: correlationId,
                        causationId: causationId,
                        messageType: evt.EventType);

                    await _outbox.StoreAsync(
                        evt.EventPayload,
                        transaction,
                        metadata,
                        null,
                        cancellationToken).ConfigureAwait(false);
                    break;
                }

            case ProcessEffect.Compensation compensation:
                {
                    var metadata = new OutboxMessageMetadata(
                        correlationId: correlationId,
                        causationId: causationId,
                        messageType: compensation.Action.StepName);

                    await _outbox.StoreAsync(
                        compensation.Action.Payload,
                        transaction,
                        metadata,
                        null,
                        cancellationToken).ConfigureAwait(false);
                    break;
                }

            case ProcessEffect.ScheduleTimeout timeout:
                {
                    var metadata = new OutboxMessageMetadata(
                        correlationId: correlationId,
                        causationId: causationId,
                        messageType: timeout.TriggerType);

                    DateTimeOffset deliverAt = _timeProvider.GetUtcNow().Add(timeout.Delay);

                    await _outbox.StoreAsync(
                        timeout.TimeoutTrigger,
                        transaction,
                        metadata,
                        deliverAt,
                        cancellationToken).ConfigureAwait(false);
                    break;
                }
        }
    }
}
