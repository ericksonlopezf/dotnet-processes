// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Processes.Mediator;

using EricksonLopez.Mediator;

/// <summary>
/// Provides thread-safe configuration options for <see cref="MediatorProcessDispatcher"/>, enabling decoupled domain command and event adaptation without requiring domain payloads to implement mediator marker interfaces directly.
/// </summary>
/// <remarks>
/// Typed mappers and custom handlers are stored in concurrent dictionaries, allowing safe concurrent reads and
/// registration updates. By default, no mappers or custom handlers are registered and <see cref="CommandWrapper"/>
/// is <see langword="null"/>.
/// </remarks>
public sealed class MediatorProcessDispatcherOptions
{
    private readonly ConcurrentDictionary<Type, Func<object, object?>> _typeMappers = new();
    private readonly ConcurrentDictionary<Type, Func<IMediator, object, CancellationToken, ValueTask>> _customHandlers = new();

    /// <summary>
    /// Gets or sets an optional general adapter delegate that converts arbitrary domain command or event payloads into <see cref="ICommand{TResponse}"/> or <see cref="INotification"/> instances.
    /// </summary>
    /// <value>
    /// The fallback adaptation delegate, or <see langword="null"/> when no fallback wrapper is configured.
    /// The default value is <see langword="null"/>.
    /// </value>
    public Func<object, object?>? CommandWrapper { get; set; }

    /// <summary>
    /// Registers a typed adapter that maps a domain command payload of type <typeparamref name="TCommand"/> to an <see cref="ICommand{TResponse}"/> returning <see cref="bool"/>.
    /// </summary>
    /// <typeparam name="TCommand">The domain command payload type.</typeparam>
    /// <param name="mapper">The mapping function.</param>
    /// <returns>The current <see cref="MediatorProcessDispatcherOptions"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mapper"/> is <see langword="null"/>.</exception>
    public MediatorProcessDispatcherOptions MapCommand<TCommand>(Func<TCommand, ICommand<bool>> mapper)
        where TCommand : notnull
    {
        ArgumentNullException.ThrowIfNull(mapper);
        _typeMappers[typeof(TCommand)] = payload => mapper((TCommand)payload);
        return this;
    }

    /// <summary>
    /// Registers a typed adapter that maps a domain command payload of type <typeparamref name="TCommand"/> to an <see cref="ICommand{TResponse}"/> with an arbitrary response type.
    /// </summary>
    /// <typeparam name="TCommand">The domain command payload type.</typeparam>
    /// <typeparam name="TResponse">The mediator command response type.</typeparam>
    /// <param name="mapper">The mapping function.</param>
    /// <returns>The current <see cref="MediatorProcessDispatcherOptions"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mapper"/> is <see langword="null"/>.</exception>
    public MediatorProcessDispatcherOptions MapCommand<TCommand, TResponse>(Func<TCommand, ICommand<TResponse>> mapper)
        where TCommand : notnull
    {
        ArgumentNullException.ThrowIfNull(mapper);
        _customHandlers[typeof(TCommand)] = async (mediator, payload, ct) =>
        {
            var command = mapper((TCommand)payload);
            await mediator.Send(command, ct).ConfigureAwait(false);
        };
        return this;
    }

    /// <summary>
    /// Registers a typed adapter that maps a domain event or timeout payload of type <typeparamref name="TEvent"/> to an <see cref="INotification"/>.
    /// </summary>
    /// <typeparam name="TEvent">The domain event payload type.</typeparam>
    /// <param name="mapper">The mapping function.</param>
    /// <returns>The current <see cref="MediatorProcessDispatcherOptions"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mapper"/> is <see langword="null"/>.</exception>
    public MediatorProcessDispatcherOptions MapNotification<TEvent>(Func<TEvent, INotification> mapper)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(mapper);
        _typeMappers[typeof(TEvent)] = payload => mapper((TEvent)payload);
        return this;
    }

    /// <summary>
    /// Registers a custom asynchronous dispatch delegate for a domain payload of type <typeparamref name="TPayload"/>.
    /// </summary>
    /// <typeparam name="TPayload">The domain payload type.</typeparam>
    /// <param name="handler">The asynchronous dispatch delegate.</param>
    /// <returns>The current <see cref="MediatorProcessDispatcherOptions"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public MediatorProcessDispatcherOptions RegisterHandler<TPayload>(Func<IMediator, TPayload, CancellationToken, ValueTask> handler)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(handler);
        _customHandlers[typeof(TPayload)] = (mediator, payload, ct) => handler(mediator, (TPayload)payload, ct);
        return this;
    }

    internal bool TryGetCustomHandler(Type payloadType, out Func<IMediator, object, CancellationToken, ValueTask>? handler) =>
        _customHandlers.TryGetValue(payloadType, out handler);

    internal object? TryAdaptPayload(object? payload, Func<object, object?>? fallbackWrapper)
    {
        if (payload is null)
        {
            return null;
        }

        if (_typeMappers.TryGetValue(payload.GetType(), out var mapper))
        {
            return mapper(payload);
        }

        var wrapper = fallbackWrapper ?? CommandWrapper;
        return wrapper is not null ? wrapper(payload) : payload;
    }
}
