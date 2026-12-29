// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Defines the application-facing contract for coordinating stateful process transitions, saga compensations, and durable persistence.
/// </summary>
/// <remarks>
/// Implementations enforce four foundational saga invariants:
/// <list type="bullet">
/// <item><term>Durable State Persistence</term><description>Transitioned domain state and recorded compensations are committed atomically via optimistic concurrency control (<see cref="Revision"/> CAS) before confirming success.</description></item>
/// <item><term>Crash Recovery</term><description>Persisted non-terminal instances and stored compensation steps enable deterministic resumption or sweeper-driven recovery after process crashes or restarts.</description></item>
/// <item><term>Step Idempotency</term><description>Monotonic <see cref="Revision"/> tokens, terminal state short-circuiting, and business correlation lookups prevent duplicate state transitions under at-least-once event delivery.</description></item>
/// <item><term>Explicit Compensations</term><description>Forward steps explicitly record <see cref="CompensationStep"/> records executed sequentially in reverse (LIFO) order during <see cref="CompensateAsync{TSaga}(ProcessId, TSaga, CancellationToken)"/>.</description></item>
/// </list>
/// </remarks>
/// <typeparam name="TState">The domain state type managed by the coordinator.</typeparam>
public interface IProcessCoordinator<TState>
    where TState : notnull
{
    /// <summary>
    /// Executes a process handler against the targeted process instance with optimistic concurrency retries.
    /// </summary>
    /// <typeparam name="TEvent">The incoming event payload type.</typeparam>
    /// <param name="handler">The typed process handler to invoke.</param>
    /// <param name="correlation">The correlation extractor used to obtain identifiers from the event.</param>
    /// <param name="eventMessage">The incoming event instance to handle.</param>
    /// <param name="initialStateFactory">The factory function to initialize state when a new instance is created.</param>
    /// <param name="canInitiate">A value indicating whether this event is allowed to initiate a new process instance.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    ValueTask<ProcessExecutionResult<TState>> ExecuteAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        Func<TEvent, TState>? initialStateFactory = null,
        bool canInitiate = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Initiates a new process instance using a required initial state factory and executes the initial message transition.
    /// </summary>
    /// <typeparam name="TEvent">The initiating event payload type.</typeparam>
    /// <param name="handler">The typed process handler to invoke.</param>
    /// <param name="correlation">The correlation extractor used to obtain identifiers from the event.</param>
    /// <param name="eventMessage">The incoming event instance to handle.</param>
    /// <param name="initialStateFactory">The required factory function to initialize state when a new instance is created.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    ValueTask<ProcessExecutionResult<TState>> StartAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        Func<TEvent, TState> initialStateFactory,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Initiates a new process instance using a required initial state factory and executes the initial message transition by delegating to <see cref="StartAsync{TEvent}"/>.
    /// </summary>
    /// <typeparam name="TEvent">The initiating event payload type.</typeparam>
    /// <param name="handler">The typed process handler to invoke.</param>
    /// <param name="correlation">The correlation extractor used to obtain identifiers from the event.</param>
    /// <param name="eventMessage">The incoming event instance to handle.</param>
    /// <param name="initialStateFactory">The required factory function to initialize state when a new instance is created.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    ValueTask<ProcessExecutionResult<TState>> InitiateAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        Func<TEvent, TState> initialStateFactory,
        CancellationToken cancellationToken = default)
        => StartAsync(handler, correlation, eventMessage, initialStateFactory, cancellationToken);

    /// <summary>
    /// Resumes an existing persisted process instance and executes the specified continuation message transition.
    /// </summary>
    /// <typeparam name="TEvent">The continuation event payload type.</typeparam>
    /// <param name="handler">The typed process handler to invoke.</param>
    /// <param name="correlation">The correlation extractor used to obtain identifiers from the event.</param>
    /// <param name="eventMessage">The incoming event instance to handle.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    /// <exception cref="ProcessNotFoundException">The target process instance does not exist in storage.</exception>
    ValueTask<ProcessExecutionResult<TState>> ResumeAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes reverse-order compensation steps for a saga using optimistic concurrency control, automatically reading recorded compensation steps from the persisted process instance.
    /// </summary>
    /// <typeparam name="TSaga">The saga definition and compensation handler type.</typeparam>
    /// <param name="processId">The unique process identifier of the saga to compensate.</param>
    /// <param name="saga">The saga instance providing compensation logic.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(
        ProcessId processId,
        TSaga saga,
        CancellationToken cancellationToken = default)
        where TSaga : IProcess<TState>, ICompensationHandler<TState>;

    /// <summary>
    /// Executes reverse-order compensation steps for a saga using optimistic concurrency control.
    /// </summary>
    /// <typeparam name="TSaga">The saga definition and compensation handler type.</typeparam>
    /// <param name="processId">The unique process identifier of the saga to compensate.</param>
    /// <param name="recordedSteps">The list of steps recorded during forward execution.</param>
    /// <param name="saga">The saga instance providing compensation logic.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(
        ProcessId processId,
        IReadOnlyList<CompensationStep> recordedSteps,
        TSaga saga,
        CancellationToken cancellationToken = default)
        where TSaga : IProcess<TState>, ICompensationHandler<TState>;
}
