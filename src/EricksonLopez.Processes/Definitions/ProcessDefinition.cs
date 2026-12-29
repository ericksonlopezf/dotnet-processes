// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes;

/// <summary>
/// Represents a validated finite-state machine graph definition for a process type.
/// </summary>
/// <typeparam name="TState">The domain state type.</typeparam>
public sealed class ProcessDefinition<TState>
    where TState : notnull
{
    /// <summary>
    /// Gets the logical process type identifier.
    /// </summary>
    public ProcessType Type { get; }

    /// <summary>
    /// Gets the schema or definition version.
    /// </summary>
    public ProcessVersion Version { get; }

    /// <summary>
    /// Gets the registered directed transition edges in this process definition.
    /// </summary>
    public IReadOnlyList<ProcessTransitionEdge> Transitions { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessDefinition{TState}"/> class.
    /// </summary>
    /// <param name="type">The logical process type identifier.</param>
    /// <param name="version">The process definition version.</param>
    /// <param name="transitions">The directed transition edges.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transitions"/> is <see langword="null"/>.</exception>
    public ProcessDefinition(
        ProcessType type,
        ProcessVersion version,
        IReadOnlyList<ProcessTransitionEdge> transitions)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        Type = type;
        Version = version;
        Transitions = transitions;
    }

    /// <summary>
    /// Validates that all transitions in this definition form a valid, connected directed graph where all non-terminal states are reachable from <see cref="ProcessStatus.Initialized"/> and can reach at least one terminal state.
    /// </summary>
    /// <exception cref="InvalidOperationException">The transition graph contains invalid transitions, unreachable states, or dead-end non-terminal states.</exception>
    public void ValidateGraph() => ProcessDefinitionBuilder<TState>.ValidateEdges(Type, Transitions);
}
