// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.Events;

/// <summary>
/// Dispatches process manager side-effect intents through an event publisher.
/// </summary>
public sealed class EventProcessDispatcher : IEventProcessDispatcher
{
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventProcessDispatcher"/> class with the specified event publisher.
    /// </summary>
    /// <param name="eventPublisher">The event publisher instance.</param>
    /// <param name="timeProvider">An optional <see cref="TimeProvider"/> for controlling delay scheduling, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="eventPublisher"/> is <see langword="null"/>.</exception>
    public EventProcessDispatcher(IEventPublisher eventPublisher, TimeProvider? timeProvider = null)
    {
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _ = ProcessDiagnostics.ActivitySource.HasListeners();
    }

    /// <summary>
    /// Gets or sets an optional callback invoked when an asynchronous background timeout dispatch faults after its delay expires.
    /// </summary>
    public Action<ProcessId, ProcessEffect.ScheduleTimeout, Exception>? OnBackgroundDispatchError { get; set; }

    /// <inheritdoc/>
    /// <remarks>
    /// Delayed <see cref="ProcessEffect.ScheduleTimeout"/> effects with <see cref="ProcessEffect.ScheduleTimeout.Delay"/>
    /// greater than <see cref="TimeSpan.Zero"/> are scheduled in background tasks without blocking this call, routing any
    /// non-cancellation failures to <see cref="OnBackgroundDispatchError"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    public async ValueTask DispatchEffectsAsync(
        IEnumerable<ProcessEffect> effects,
        ProcessId processId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effects);

        List<ProcessEffect.ScheduleTimeout>? delayedTimeouts = null;

        foreach (var effect in effects)
        {
            if (effect is ProcessEffect.ScheduleTimeout timeout && timeout.Delay > TimeSpan.Zero)
            {
                delayedTimeouts ??= new List<ProcessEffect.ScheduleTimeout>();
                delayedTimeouts.Add(timeout);
            }
            else
            {
                await DispatchEffectAsync(effect, processId, cancellationToken).ConfigureAwait(false);
            }
        }

        if (delayedTimeouts is not null)
        {
            foreach (var timeout in delayedTimeouts)
            {
                _ = ScheduleDelayedTimeoutBackgroundTaskAsync(timeout, processId, cancellationToken);
            }
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Decoupled background timeout task must observe non-fatal exceptions to prevent UnobservedTaskException.")]
    private async Task ScheduleDelayedTimeoutBackgroundTaskAsync(
        ProcessEffect.ScheduleTimeout timeout,
        ProcessId processId,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(timeout.Delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            if (timeout.TimeoutTrigger is IEvent eventInstance)
            {
                await _eventPublisher.PublishAsync(eventInstance, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Decoupled background task gracefully aborts on cancellation without throwing unhandled exception
        }
        catch (Exception ex)
        {
            using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
                ? ProcessDiagnostics.ActivitySource.StartActivity("messaging.dispatch.timeout_error", ActivityKind.Producer)
                : null;
            if (activity is not null)
            {
                activity.SetTag("messaging.system", "events");
                activity.SetTag("process.id", processId.Value.ToString());
                activity.SetTag("error.type", ex.GetType().Name);
                activity.SetStatus(ActivityStatusCode.Error, ProcessDiagnostics.ScrubSensitiveData(ex.Message));
            }

            try
            {
                OnBackgroundDispatchError?.Invoke(processId, timeout, ex);
            }
            catch
            {
                // Prevent error callback exceptions from surfacing as UnobservedTaskException
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Only payloads implementing <see cref="IEvent"/> are published; unrecognized payloads complete immediately.
    /// When dispatching a single <see cref="ProcessEffect.ScheduleTimeout"/> with positive delay, the delay is awaited inline before publishing.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    public ValueTask DispatchEffectAsync(
        ProcessEffect effect,
        ProcessId processId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effect);

        if (ProcessDiagnostics.ActivitySource.HasListeners())
        {
            return DispatchEffectWithTracingAsync(effect, processId, cancellationToken);
        }

        return DispatchEffectCoreAsync(effect, cancellationToken);
    }

    private async ValueTask DispatchEffectWithTracingAsync(
        ProcessEffect effect,
        ProcessId processId,
        CancellationToken cancellationToken)
    {
        using var activity = ProcessDiagnostics.ActivitySource.StartActivity("messaging.dispatch", ActivityKind.Producer);
        if (activity is not null)
        {
            activity.SetTag("messaging.system", "events");
            activity.SetTag("messaging.operation", "publish");
            activity.SetTag("process.id", processId.Value.ToString());
            activity.SetTag("process.effect.type", effect.GetType().Name);
        }

        await DispatchEffectCoreAsync(effect, cancellationToken).ConfigureAwait(false);
    }

    private ValueTask DispatchEffectCoreAsync(
        ProcessEffect effect,
        CancellationToken cancellationToken)
    {
        switch (effect)
        {
            case ProcessEffect.Event evt when evt.EventPayload is IEvent eventInstance:
                return _eventPublisher.PublishAsync(eventInstance, cancellationToken);

            case ProcessEffect.Command cmd when cmd.CommandPayload is IEvent eventInstance:
                return _eventPublisher.PublishAsync(eventInstance, cancellationToken);

            case ProcessEffect.Compensation comp when comp.Action.Payload is IEvent eventInstance:
                return _eventPublisher.PublishAsync(eventInstance, cancellationToken);

            case ProcessEffect.ScheduleTimeout timeout when timeout.TimeoutTrigger is IEvent eventInstance:
                if (timeout.Delay > TimeSpan.Zero)
                {
                    return ScheduleDelayedEventAsync(eventInstance, timeout.Delay, cancellationToken);
                }
                return _eventPublisher.PublishAsync(eventInstance, cancellationToken);

            default:
                return ValueTask.CompletedTask;
        }
    }

    private async ValueTask ScheduleDelayedEventAsync(IEvent eventInstance, TimeSpan delay, CancellationToken cancellationToken)
    {
        await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(eventInstance, cancellationToken).ConfigureAwait(false);
    }
}
