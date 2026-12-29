// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents the final result of coordinating and persisting a process step.
/// </summary>
/// <typeparam name="TState">The domain state type.</typeparam>
public sealed record ProcessExecutionResult<TState>
    where TState : notnull
{
    /// <summary>
    /// Gets the persisted process instance after the transition.
    /// </summary>
    public ProcessInstance<TState> Instance { get; init; }

    /// <summary>
    /// Gets the list of side-effect intents emitted by the transition.
    /// </summary>
    public IReadOnlyList<ProcessEffect> Effects { get; init; }

    /// <summary>
    /// Gets the persistence outcome resulting from saving the instance.
    /// </summary>
    public ProcessSaveResult SaveResult { get; init; }

    /// <summary>
    /// Gets the list of compensations recorded by this process instance.
    /// </summary>
    public IReadOnlyList<CompensationStep> RecordedCompensations { get; init; }

    /// <summary>
    /// Gets the optional failure reason if the transition or compensation resulted in a failure.
    /// </summary>
    public string? FailureReason { get; init; }

    /// <summary>
    /// Gets a value indicating whether the state was durably persisted without a storage concurrency conflict,
    /// regardless of whether the resulting business status is <see cref="ProcessStatus.Failed"/>.
    /// </summary>
    public bool IsPersisted => SaveResult == ProcessSaveResult.Success;

    /// <summary>
    /// Gets a value indicating whether both storage persistence succeeded AND the domain process did not transition to <see cref="ProcessStatus.Failed"/>.
    /// </summary>
    public bool IsSuccess => SaveResult == ProcessSaveResult.Success && Instance.Status != ProcessStatus.Failed;

    /// <summary>
    /// Gets a value indicating whether the process transitioned to <see cref="ProcessStatus.Failed"/> and that failure state was durably persisted.
    /// </summary>
    public bool IsBusinessFailure => SaveResult == ProcessSaveResult.Success && Instance.Status == ProcessStatus.Failed;

    /// <summary>
    /// Gets a value indicating whether the execution failed to persist due to an optimistic concurrency conflict.
    /// </summary>
    public bool IsConcurrencyConflict => SaveResult == ProcessSaveResult.ConcurrencyConflict;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessExecutionResult{TState}"/> record with the instance, effects, and save result.
    /// </summary>
    /// <param name="instance">The persisted process instance after the transition.</param>
    /// <param name="effects">The list of side-effect intents emitted by the transition.</param>
    /// <param name="saveResult">The persistence outcome resulting from saving the instance.</param>
    /// <param name="recordedCompensations">The optional list of compensations recorded during execution.</param>
    /// <param name="failureReason">The optional failure reason when the process transitions to <see cref="ProcessStatus.Failed"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    public ProcessExecutionResult(
        ProcessInstance<TState> instance,
        IReadOnlyList<ProcessEffect> effects,
        ProcessSaveResult saveResult,
        IReadOnlyList<CompensationStep>? recordedCompensations = null,
        string? failureReason = null)
    {
        Instance = instance ?? throw new ArgumentNullException(nameof(instance));
        Effects = effects ?? Array.Empty<ProcessEffect>();
        SaveResult = saveResult;
        RecordedCompensations = recordedCompensations ?? instance.RecordedCompensations;
        FailureReason = failureReason;
    }
}
