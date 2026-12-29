// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Processes.Mediator;

using EricksonLopez.Mediator;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

/// <summary>
/// Dispatches process manager side-effect intents directly through an in-memory mediator.
/// </summary>
public sealed class MediatorProcessDispatcher : IMediatorProcessDispatcher
{
    private readonly IMediator _mediator;
    private readonly TimeProvider _timeProvider;
    private readonly MediatorProcessDispatcherOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediatorProcessDispatcher"/> class with the specified mediator.
    /// </summary>
    /// <param name="mediator">The mediator instance.</param>
    /// <param name="timeProvider">An optional <see cref="TimeProvider"/> for controlling delay scheduling, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    /// <param name="options">Optional configuration for decoupled command and notification payload adaptation.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mediator"/> is <see langword="null"/>.</exception>
    public MediatorProcessDispatcher(
        IMediator mediator,
        TimeProvider? timeProvider = null,
        MediatorProcessDispatcherOptions? options = null)
    {
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? new MediatorProcessDispatcherOptions();
        _ = ProcessDiagnostics.ActivitySource.HasListeners();
    }

    /// <summary>
    /// Gets or sets an optional callback invoked when a <see cref="ProcessEffect"/> payload cannot be dispatched.
    /// </summary>
    /// <remarks>
    /// Use this callback to log, trace, or handle payloads that are not recognized by the dispatcher.
    /// </remarks>
    public Action<ProcessId, ProcessEffect, object?>? OnUnrecognizedPayload { get; set; }

    /// <summary>
    /// Gets or sets an optional callback invoked when an asynchronous background timeout dispatch faults after its delay expires.
    /// </summary>
    public Action<ProcessId, ProcessEffect.ScheduleTimeout, Exception>? OnBackgroundDispatchError { get; set; }

    /// <summary>
    /// Gets or sets an optional adapter function that wraps decoupled domain command or event payloads into <see cref="ICommand{TResponse}"/> or <see cref="INotification"/> instances before dispatching.
    /// </summary>
    public Func<object, object?>? CommandWrapper { get; set; }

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

            var adapted = _options.TryAdaptPayload(timeout.TimeoutTrigger, CommandWrapper);
            if (adapted is INotification notification)
            {
                await _mediator.Publish(notification, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                OnUnrecognizedPayload?.Invoke(processId, timeout, timeout.TimeoutTrigger);
            }
        }
        catch (OperationCanceledException)
        {
            // Abort decoupled background task gracefully on cancellation
        }
        catch (Exception ex)
        {
            using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
                ? ProcessDiagnostics.ActivitySource.StartActivity("messaging.dispatch.timeout_error", ActivityKind.Producer)
                : null;
            if (activity is not null)
            {
                activity.SetTag("messaging.system", "mediator");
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
    /// Resolves payloads via registered custom handlers, typed mappers, <see cref="CommandWrapper"/>, or direct
    /// <see cref="INotification"/> / <see cref="ICommand{TResponse}"/> dispatch; unrecognized payloads invoke
    /// <see cref="OnUnrecognizedPayload"/>. When dispatching a single <see cref="ProcessEffect.ScheduleTimeout"/> with
    /// positive delay, the delay is awaited inline before publishing.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    public async ValueTask DispatchEffectAsync(
        ProcessEffect effect,
        ProcessId processId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effect);

        using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
            ? ProcessDiagnostics.ActivitySource.StartActivity("messaging.dispatch", ActivityKind.Producer)
            : null;
        if (activity is not null)
        {
            activity.SetTag("messaging.system", "mediator");
            activity.SetTag("messaging.operation", "publish");
            activity.SetTag("process.id", processId.Value.ToString());
            activity.SetTag("process.effect.type", effect.GetType().Name);
        }

        switch (effect)
        {
            case ProcessEffect.Command command:
                {
                    await DispatchPayloadAsync(command.CommandPayload, processId, effect, cancellationToken).ConfigureAwait(false);
                    break;
                }

            case ProcessEffect.Event evt:
                {
                    if (evt.EventPayload is not null && _options.TryGetCustomHandler(evt.EventPayload.GetType(), out var customHandler) && customHandler is not null)
                    {
                        await customHandler(_mediator, evt.EventPayload, cancellationToken).ConfigureAwait(false);
                        break;
                    }

                    var adapted = _options.TryAdaptPayload(evt.EventPayload, CommandWrapper);
                    if (adapted is INotification notification)
                    {
                        await _mediator.Publish(notification, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        OnUnrecognizedPayload?.Invoke(processId, effect, evt.EventPayload);
                    }
                    break;
                }

            case ProcessEffect.Compensation compensation:
                {
                    await DispatchPayloadAsync(compensation.Action.Payload, processId, effect, cancellationToken).ConfigureAwait(false);
                    break;
                }

            case ProcessEffect.ScheduleTimeout timeout:
                {
                    var adapted = _options.TryAdaptPayload(timeout.TimeoutTrigger, CommandWrapper);
                    if (adapted is INotification notification)
                    {
                        if (timeout.Delay > TimeSpan.Zero)
                        {
                            await Task.Delay(timeout.Delay, _timeProvider, cancellationToken).ConfigureAwait(false);
                        }

                        await _mediator.Publish(notification, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        OnUnrecognizedPayload?.Invoke(processId, effect, timeout.TimeoutTrigger);
                    }
                    break;
                }
        }
    }

    private async ValueTask DispatchPayloadAsync(
        object? payload,
        ProcessId processId,
        ProcessEffect effect,
        CancellationToken cancellationToken)
    {
        if (payload is not null && _options.TryGetCustomHandler(payload.GetType(), out var customHandler) && customHandler is not null)
        {
            await customHandler(_mediator, payload, cancellationToken).ConfigureAwait(false);
            return;
        }

        var adapted = _options.TryAdaptPayload(payload, CommandWrapper);
        if (adapted is not null && !ReferenceEquals(adapted, payload) &&
            _options.TryGetCustomHandler(adapted.GetType(), out var adaptedHandler) && adaptedHandler is not null)
        {
            await adaptedHandler(_mediator, adapted, cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (adapted)
        {
            case INotification notification:
                await _mediator.Publish(notification, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<Unit> cmdUnit:
                await _mediator.Send(cmdUnit, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<bool> cmdBool:
                await _mediator.Send(cmdBool, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<Guid> cmdGuid:
                await _mediator.Send(cmdGuid, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<int> cmdInt:
                await _mediator.Send(cmdInt, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<long> cmdLong:
                await _mediator.Send(cmdLong, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<string> cmdString:
                await _mediator.Send(cmdString, cancellationToken).ConfigureAwait(false);
                break;
            case ICommand<object> cmdObject:
                await _mediator.Send(cmdObject, cancellationToken).ConfigureAwait(false);
                break;
            default:
                OnUnrecognizedPayload?.Invoke(processId, effect, payload);
                break;
        }
    }
}
