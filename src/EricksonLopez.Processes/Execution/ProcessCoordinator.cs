// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes;

/// <summary>
/// Coordinates process lifecycle execution, handler invocation, optimistic concurrency retries, and persistence.
/// </summary>
/// <remarks>
/// Preserves durable state persistence (OCC <see cref="Revision"/> CAS), crash recovery from persisted state and compensation logs, step idempotency against duplicate/terminal deliveries, and explicit LIFO compensations.
/// </remarks>
/// <typeparam name="TState">The strongly typed domain state type.</typeparam>
public sealed class ProcessCoordinator<TState> : IProcessCoordinator<TState>
    where TState : notnull
{
    private const int MaxExponentClamp = 30;
    private readonly IProcessStore<TState> _store;
    private readonly int _maxConcurrencyRetries;
    private readonly int _maxCompensations;
    private readonly TimeProvider _timeProvider;
    private readonly Func<int, TimeSpan> _backoffStrategy;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessCoordinator{TState}"/> class with the specified store and options.
    /// </summary>
    /// <param name="store">The persistence store for process instances.</param>
    /// <param name="options">The optional coordinator configuration options, or <see langword="null"/> for defaults.</param>
    /// <param name="timeProvider">The optional time provider instance, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    /// <param name="backoffStrategy">The optional backoff retry delay strategy, or <see langword="null"/> to use jittered exponential backoff.</param>
    /// <exception cref="ArgumentNullException"><paramref name="store"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/> specifies a non-positive <see cref="ProcessCoordinatorOptions.InitialBackoffDelay"/> when <paramref name="backoffStrategy"/> is <see langword="null"/>.</exception>
    public ProcessCoordinator(
        IProcessStore<TState> store,
        ProcessCoordinatorOptions? options = null,
        TimeProvider? timeProvider = null,
        Func<int, TimeSpan>? backoffStrategy = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        var opt = options ?? new ProcessCoordinatorOptions();
        _maxConcurrencyRetries = Math.Max(0, opt.MaxConcurrencyRetries);
        _maxCompensations = Math.Max(0, opt.MaxCompensations);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _backoffStrategy = backoffStrategy ?? CreateExponentialBackoffStrategy(opt.InitialBackoffDelay);
    }

    /// <summary>
    /// Creates a continuous exponential backoff strategy with cryptographic PRNG jitter scaled from the specified initial delay.
    /// </summary>
    /// <param name="initialDelay">The base delay before exponential scaling (must be strictly greater than <see cref="TimeSpan.Zero"/>).</param>
    /// <returns>A delegate computing the jittered exponential backoff <see cref="TimeSpan"/> for each attempt.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialDelay"/> is zero or negative.</exception>
    public static Func<int, TimeSpan> CreateExponentialBackoffStrategy(TimeSpan initialDelay)
    {
        if (initialDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialDelay),
                initialDelay,
                "Initial backoff delay must be strictly greater than zero.");
        }

        var baseMs = initialDelay.TotalMilliseconds;
        var maxDelay = Math.Max(1000.0, baseMs * 20.0);
        var jitterBound = Math.Max(1, (int)Math.Min(50.0, Math.Ceiling(baseMs)));
        return attempt =>
        {
            var clampedAttempt = Math.Clamp(attempt, 0, MaxExponentClamp);
            var delay = Math.Min(baseMs * Math.Pow(2, clampedAttempt), maxDelay);
            var jitter = RandomNumberGenerator.GetInt32(0, jitterBound);
            return TimeSpan.FromMilliseconds(delay + jitter);
        };
    }

    /// <summary>
    /// Calculates an exponential backoff delay with cryptographic pseudo-random jitter using a 50ms base and 1000ms ceiling.
    /// </summary>
    /// <param name="attempt">The retry attempt index.</param>
    /// <returns>The calculated backoff <see cref="TimeSpan"/> duration.</returns>
    public static TimeSpan DefaultBackoffStrategy(int attempt)
    {
        const double maxDelay = 1000.0;
        var clampedAttempt = Math.Clamp(attempt, 0, MaxExponentClamp);
        var delay = Math.Min(50.0 * Math.Pow(2, clampedAttempt), maxDelay);
        var jitter = RandomNumberGenerator.GetInt32(0, 50);
        return TimeSpan.FromMilliseconds(delay + jitter);
    }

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
    /// <exception cref="ArgumentNullException"><paramref name="handler"/>, <paramref name="correlation"/>, <paramref name="eventMessage"/>, or <paramref name="initialStateFactory"/> is <see langword="null"/>.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public ValueTask<ProcessExecutionResult<TState>> StartAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        Func<TEvent, TState> initialStateFactory,
        CancellationToken cancellationToken = default)
        => ExecuteAsync(handler, correlation, eventMessage, initialStateFactory, canInitiate: true, cancellationToken);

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
    /// <exception cref="ArgumentNullException"><paramref name="handler"/>, <paramref name="correlation"/>, <paramref name="eventMessage"/>, or <paramref name="initialStateFactory"/> is <see langword="null"/>.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public ValueTask<ProcessExecutionResult<TState>> InitiateAsync<TEvent>(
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
    /// <exception cref="ArgumentNullException"><paramref name="handler"/>, <paramref name="correlation"/>, or <paramref name="eventMessage"/> is <see langword="null"/>.</exception>
    /// <exception cref="ProcessNotFoundException">The process instance was not found in storage.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public ValueTask<ProcessExecutionResult<TState>> ResumeAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        CancellationToken cancellationToken = default)
        => ExecuteAsync(handler, correlation, eventMessage, initialStateFactory: null, canInitiate: false, cancellationToken);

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
    /// <exception cref="ArgumentNullException">
    /// <paramref name="handler"/>, <paramref name="correlation"/>, or <paramref name="eventMessage"/> is <see langword="null"/>,
    /// or <paramref name="initialStateFactory"/> is <see langword="null"/> when <paramref name="canInitiate"/> is <see langword="true"/>.
    /// </exception>
    /// <exception cref="ProcessNotFoundException">The process instance was not found and <paramref name="canInitiate"/> is <see langword="false"/>.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public async ValueTask<ProcessExecutionResult<TState>> ExecuteAsync<TEvent>(
        IProcessHandler<TState, TEvent> handler,
        IProcessCorrelation<TEvent> correlation,
        TEvent eventMessage,
        Func<TEvent, TState>? initialStateFactory = null,
        bool canInitiate = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(correlation);
        ArgumentNullException.ThrowIfNull(eventMessage);

        if (canInitiate && initialStateFactory == null)
        {
            throw new ArgumentNullException(nameof(initialStateFactory), "Initial state factory is required when canInitiate is true.");
        }

        var processId = correlation.ExtractProcessId(eventMessage);
        var correlationId = correlation.ExtractCorrelationId(eventMessage);
        var causationId = correlation.ExtractCausationId(eventMessage) ?? CausationId.NewId();
        var messageId = MessageId.NewId();

        var processType = handler.Type.Value;
        var processVersion = handler.Version.Value;

        using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
            ? ProcessDiagnostics.ActivitySource.StartActivity($"Process {processType}.Execute", ActivityKind.Internal)
            : null;

        if (activity is not null)
        {
            activity.SetTag("process.id", processId.ToString());
            activity.SetTag("process.type", processType);
            activity.SetTag("process.version", processVersion);
            activity.SetTag("correlation.id", correlationId.ToString());
        }

        var attempt = 0;
        var stopwatch = Stopwatch.StartNew();

        var context = new ProcessContext(
            processId: processId,
            correlationId: correlationId,
            causationId: causationId,
            messageId: messageId,
            now: _timeProvider.GetUtcNow(),
            timeProvider: _timeProvider,
            cancellationToken: cancellationToken);

        var connectionScope = await _store.BeginConnectionScopeAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var (instance, resolution) = await ResolveInstanceAsync(
                    processId, correlationId, handler, eventMessage, initialStateFactory, canInitiate, cancellationToken).ConfigureAwait(false);

                if (resolution == ResolutionTerminal)
                {
                    return new ProcessExecutionResult<TState>(instance, Array.Empty<ProcessEffect>(), ProcessSaveResult.Success);
                }

                if (resolution == ResolutionNew)
                {
                    var initialSaveResult = await _store.SaveAsync(instance, cancellationToken).ConfigureAwait(false);
                    if (initialSaveResult != ProcessSaveResult.Success)
                    {
                        if (initialSaveResult == ProcessSaveResult.ConcurrencyConflict)
                        {
                            attempt = await HandleConcurrencyRetryAsync(processType, processVersion, processId, instance.Revision, attempt, cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        activity?.SetStatus(ActivityStatusCode.Error, $"Initial persistence failed with '{initialSaveResult}'.");
                        return new ProcessExecutionResult<TState>(instance, Array.Empty<ProcessEffect>(), initialSaveResult);
                    }

                    // Only increment processes.started once initial CAS INSERT wins cleanly.
                    ProcessDiagnostics.RecordProcessStarted(processType, processVersion);
                }

                var transitionResult = await handler.HandleAsync(instance.State, eventMessage, context).ConfigureAwait(false);

                var updatedInstance = instance.Advance(
                    newState: transitionResult.State,
                    newStatus: transitionResult.Status,
                    now: _timeProvider.GetUtcNow(),
                    newCompensations: transitionResult.RecordedCompensations,
                    maxCompensations: _maxCompensations);

                var saveResult = await _store.SaveAsync(updatedInstance, cancellationToken).ConfigureAwait(false);

                if (saveResult == ProcessSaveResult.Success)
                {
                    return HandleSuccessSave(processType, processVersion, updatedInstance, transitionResult, stopwatch);
                }

                if (saveResult == ProcessSaveResult.ConcurrencyConflict)
                {
                    attempt = await HandleConcurrencyRetryAsync(processType, processVersion, processId, instance.Revision, attempt, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // Never emit phantom side-effect intents when persistence did not succeed.
                activity?.SetStatus(ActivityStatusCode.Error, $"State persistence failed with '{saveResult}'.");
                return new ProcessExecutionResult<TState>(
                    instance: updatedInstance,
                    effects: Array.Empty<ProcessEffect>(),
                    saveResult: saveResult,
                    failureReason: transitionResult.FailureReason);
            }
        }
        finally
        {
            if (connectionScope is not null)
            {
                await connectionScope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private const int ResolutionNew = 0;
    private const int ResolutionExisting = 1;
    private const int ResolutionTerminal = 2;

    private async ValueTask<(ProcessInstance<TState> Instance, int Resolution)> ResolveInstanceAsync<TEvent>(
        ProcessId processId,
        CorrelationId correlationId,
        IProcessHandler<TState, TEvent> handler,
        TEvent eventMessage,
        Func<TEvent, TState>? initialStateFactory,
        bool canInitiate,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetByIdAsync(processId, cancellationToken).ConfigureAwait(false);
        if (instance is null)
        {
            if (!canInitiate)
            {
                throw new ProcessNotFoundException(
                    $"Process '{handler.Type.Value}' with ID '{processId}' not found and incoming message cannot initiate it.",
                    processId);
            }

            var initialState = initialStateFactory!(eventMessage);
            var created = ProcessInstance<TState>.Create(
                id: processId,
                type: handler.Type,
                version: handler.Version,
                correlationId: correlationId,
                initialState: initialState,
                now: _timeProvider.GetUtcNow());

            return (created, ResolutionNew);
        }

        if (instance.Status is ProcessStatus.Completed or ProcessStatus.Compensated or ProcessStatus.Failed)
        {
            return (instance, ResolutionTerminal);
        }

        return (instance, ResolutionExisting);
    }

    private static ProcessExecutionResult<TState> HandleSuccessSave(
        string processType,
        int processVersion,
        ProcessInstance<TState> updatedInstance,
        ProcessTransitionResult<TState> transitionResult,
        Stopwatch stopwatch)
    {
        ProcessDiagnostics.RecordTransitionDuration(processType, stopwatch.Elapsed.TotalMilliseconds);

        if (updatedInstance.Status == ProcessStatus.Completed)
        {
            ProcessDiagnostics.RecordProcessCompleted(processType, processVersion);
        }
        else if (updatedInstance.Status == ProcessStatus.Compensated)
        {
            ProcessDiagnostics.RecordProcessCompensated(processType, processVersion);
        }
        else if (updatedInstance.Status == ProcessStatus.Failed)
        {
            ProcessDiagnostics.RecordProcessFailed(processType, processVersion, transitionResult.FailureReason);
        }

        return new ProcessExecutionResult<TState>(
            instance: updatedInstance,
            effects: transitionResult.Effects,
            saveResult: ProcessSaveResult.Success,
            failureReason: transitionResult.FailureReason);
    }

    private async ValueTask<int> HandleConcurrencyRetryAsync(
        string processType,
        int processVersion,
        ProcessId processId,
        Revision revision,
        int attempt,
        CancellationToken cancellationToken)
    {
        ProcessDiagnostics.RecordConcurrencyConflict(processType, processVersion);
        attempt++;

        if (attempt > _maxConcurrencyRetries)
        {
            throw new ConcurrencyConflictException(processId, revision);
        }

        await Task.Delay(_backoffStrategy(attempt), _timeProvider, cancellationToken).ConfigureAwait(false);
        return attempt;
    }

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
    /// <exception cref="ArgumentNullException"><paramref name="saga"/> is <see langword="null"/>.</exception>
    /// <exception cref="ProcessNotFoundException">The process instance was not found in storage.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(
        ProcessId processId,
        TSaga saga,
        CancellationToken cancellationToken = default)
        where TSaga : IProcess<TState>, ICompensationHandler<TState>
    {
        ArgumentNullException.ThrowIfNull(saga);
        return CompensateCoreAsync(processId, explicitSteps: null, saga, onStepCompensated: null, cancellationToken);
    }

    /// <summary>
    /// Executes reverse-order compensation steps for a saga using optimistic concurrency control, invoking an optional checkpoint callback immediately after each step is persisted to eliminate in-memory effect loss windows (<c>WIN-07</c>).
    /// </summary>
    /// <typeparam name="TSaga">The saga definition and compensation handler type.</typeparam>
    /// <param name="processId">The unique process identifier of the saga to compensate.</param>
    /// <param name="saga">The saga instance providing compensation logic.</param>
    /// <param name="onStepCompensated">An optional callback invoked after each individual compensation step is durably saved, receiving the checkpointed instance and that step's emitted effects.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the <see cref="ProcessExecutionResult{TState}"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="saga"/> is <see langword="null"/>.</exception>
    /// <exception cref="ProcessNotFoundException">The process instance was not found in storage.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(
        ProcessId processId,
        TSaga saga,
        Func<ProcessInstance<TState>, IReadOnlyList<ProcessEffect>, CancellationToken, ValueTask>? onStepCompensated,
        CancellationToken cancellationToken = default)
        where TSaga : IProcess<TState>, ICompensationHandler<TState>
    {
        ArgumentNullException.ThrowIfNull(saga);
        return CompensateCoreAsync(processId, explicitSteps: null, saga, onStepCompensated, cancellationToken);
    }

    /// <summary>
    /// Executes reverse-order compensation steps for a saga using optimistic concurrency control.
    /// When the persisted instance has no recorded steps in storage, <paramref name="recordedSteps"/> is used as the compensation stack.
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
    /// <exception cref="ArgumentNullException"><paramref name="recordedSteps"/> or <paramref name="saga"/> is <see langword="null"/>.</exception>
    /// <exception cref="ProcessNotFoundException">The process instance was not found in storage.</exception>
    /// <exception cref="ConcurrencyConflictException">Optimistic concurrency retries exceeded the configured maximum limit.</exception>
    public ValueTask<ProcessExecutionResult<TState>> CompensateAsync<TSaga>(
        ProcessId processId,
        IReadOnlyList<CompensationStep> recordedSteps,
        TSaga saga,
        CancellationToken cancellationToken = default)
        where TSaga : IProcess<TState>, ICompensationHandler<TState>
    {
        ArgumentNullException.ThrowIfNull(recordedSteps);
        ArgumentNullException.ThrowIfNull(saga);
        return CompensateCoreAsync(processId, recordedSteps, saga, onStepCompensated: null, cancellationToken);
    }

    private async ValueTask<ProcessExecutionResult<TState>> CompensateCoreAsync<TSaga>(
        ProcessId processId,
        IReadOnlyList<CompensationStep>? explicitSteps,
        TSaga saga,
        Func<ProcessInstance<TState>, IReadOnlyList<ProcessEffect>, CancellationToken, ValueTask>? onStepCompensated,
        CancellationToken cancellationToken)
        where TSaga : IProcess<TState>, ICompensationHandler<TState>
    {
        var processType = saga.Type.Value;
        var processVersion = saga.Version.Value;

        using var activity = ProcessDiagnostics.ActivitySource.HasListeners()
            ? ProcessDiagnostics.ActivitySource.StartActivity($"Process {processType}.Compensate", ActivityKind.Internal)
            : null;

        if (activity is not null)
        {
            activity.SetTag("process.id", processId.ToString());
            activity.SetTag("process.type", processType);
            activity.SetTag("process.version", processVersion);
        }

        var attempt = 0;
        var stopwatch = Stopwatch.StartNew();
        var causationId = CausationId.NewId();
        var messageId = MessageId.NewId();
        var accumulatedEffects = new List<ProcessEffect>();

        var connectionScope = await _store.BeginConnectionScopeAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var instance = await _store.GetByIdAsync(processId, cancellationToken).ConfigureAwait(false);
                if (instance is null)
                {
                    throw new ProcessNotFoundException($"Process '{saga.Type.Value}' with ID '{processId}' not found for compensation.", processId);
                }

                if (instance.Status is ProcessStatus.Completed or ProcessStatus.Compensated or ProcessStatus.Failed)
                {
                    return new ProcessExecutionResult<TState>(instance, accumulatedEffects, ProcessSaveResult.Success);
                }

                var activeSteps = instance.RecordedCompensations is { Count: > 0 }
                    ? instance.RecordedCompensations
                    : (explicitSteps ?? []);

                if (activeSteps.Count == 0)
                {
                    var finalInstance = instance.AdvanceCompensation(
                        instance.State,
                        ProcessStatus.Compensated,
                        _timeProvider.GetUtcNow(),
                        updatedCompensations: Array.Empty<CompensationStep>());
                    var saveFinal = await _store.SaveAsync(finalInstance, cancellationToken).ConfigureAwait(false);
                    if (saveFinal == ProcessSaveResult.Success)
                    {
                        return HandleSuccessSave(
                            processType,
                            processVersion,
                            finalInstance,
                            ProcessTransitionResult<TState>.Compensated(finalInstance.State, accumulatedEffects),
                            stopwatch);
                    }

                    if (saveFinal == ProcessSaveResult.ConcurrencyConflict)
                    {
                        attempt = await HandleConcurrencyRetryAsync(processType, processVersion, processId, instance.Revision, attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    // Never report false Compensated / Success when storage failed!
                    activity?.SetStatus(ActivityStatusCode.Error, $"Final compensation persistence failed with '{saveFinal}'.");
                    return new ProcessExecutionResult<TState>(finalInstance, Array.Empty<ProcessEffect>(), saveFinal);
                }

                var context = new ProcessContext(
                    processId: processId,
                    correlationId: instance.CorrelationId,
                    causationId: causationId,
                    messageId: messageId,
                    now: _timeProvider.GetUtcNow(),
                    timeProvider: _timeProvider,
                    cancellationToken: cancellationToken);

                var stepToCompensate = activeSteps[^1];

                var transitionResult = await SagaCompensationEngine.ExecuteNextCompensationStepAsync(
                    instance.State,
                    stepToCompensate,
                    saga,
                    context).ConfigureAwait(false);

                var now = _timeProvider.GetUtcNow();
                var newStatus = transitionResult.Status;
                IReadOnlyList<CompensationStep> updatedCompensations;

                if (newStatus == ProcessStatus.Failed)
                {
                    var failureReason = transitionResult.FailureReason ?? $"Compensation step '{stepToCompensate.StepName}' failed.";
                    var failedStep = stepToCompensate.WithFailure(failureReason, now);
                    var compList = activeSteps.ToList();
                    compList[^1] = failedStep;
                    updatedCompensations = compList;

                    activity?.SetStatus(ActivityStatusCode.Error, ProcessDiagnostics.ScrubSensitiveData(failureReason));
                    activity?.AddEvent(new ActivityEvent(
                        "CompensationStepFailed",
                        tags: new ActivityTagsCollection
                        {
                            { "step.name", stepToCompensate.StepName },
                            { "error.reason", ProcessDiagnostics.ScrubSensitiveData(failureReason) }
                        }));
                }
                else
                {
                    updatedCompensations = activeSteps.Take(activeSteps.Count - 1).ToArray();
                    newStatus = updatedCompensations.Count > 0
                        ? ProcessStatus.Compensating
                        : ProcessStatus.Compensated;

                    activity?.AddEvent(new ActivityEvent(
                        "CompensationStepCompleted",
                        tags: new ActivityTagsCollection
                        {
                            { "step.name", stepToCompensate.StepName },
                            { "remaining.steps", updatedCompensations.Count }
                        }));
                }

                var updatedInstance = instance.AdvanceCompensation(
                    newState: transitionResult.State,
                    newStatus: newStatus,
                    now: now,
                    updatedCompensations: updatedCompensations);

                var saveResult = await _store.SaveAsync(updatedInstance, cancellationToken).ConfigureAwait(false);

                if (saveResult == ProcessSaveResult.Success)
                {
                    accumulatedEffects.AddRange(transitionResult.Effects);
                    if (onStepCompensated is not null)
                    {
                        await onStepCompensated(updatedInstance, transitionResult.Effects, cancellationToken).ConfigureAwait(false);
                    }

                    if (newStatus is ProcessStatus.Compensated or ProcessStatus.Failed)
                    {
                        var finalTransition = new ProcessTransitionResult<TState>(
                            state: updatedInstance.State,
                            status: newStatus,
                            effects: accumulatedEffects,
                            failureReason: transitionResult.FailureReason);

                        return HandleSuccessSave(processType, processVersion, updatedInstance, finalTransition, stopwatch);
                    }

                    attempt = 0;
                    continue;
                }

                if (saveResult == ProcessSaveResult.ConcurrencyConflict)
                {
                    attempt = await HandleConcurrencyRetryAsync(processType, processVersion, processId, instance.Revision, attempt, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                activity?.SetStatus(ActivityStatusCode.Error, $"Compensation checkpoint persistence failed with '{saveResult}'.");
                return new ProcessExecutionResult<TState>(updatedInstance, accumulatedEffects, saveResult);
            }
        }
        finally
        {
            if (connectionScope is not null)
            {
                await connectionScope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
