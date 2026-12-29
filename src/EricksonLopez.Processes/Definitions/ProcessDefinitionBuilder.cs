// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes;

/// <summary>
/// Provides a fluent builder for defining and validating process finite-state machine transition graphs at startup.
/// </summary>
/// <typeparam name="TState">The domain state type.</typeparam>
public sealed class ProcessDefinitionBuilder<TState>
    where TState : notnull
{
    private readonly ProcessType _type;
    private readonly ProcessVersion _version;
    private readonly List<ProcessTransitionEdge> _edges = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessDefinitionBuilder{TState}"/> class.
    /// </summary>
    /// <param name="type">The logical process type identifier.</param>
    /// <param name="version">The schema or definition version.</param>
    public ProcessDefinitionBuilder(ProcessType type, ProcessVersion version)
    {
        _type = type;
        _version = version;
    }

    /// <summary>
    /// Registers a directed transition edge between two process lifecycle statuses.
    /// </summary>
    /// <param name="from">The source status.</param>
    /// <param name="to">The target status.</param>
    /// <param name="stepName">The optional step or event name.</param>
    /// <returns>The current builder instance for fluent chaining.</returns>
    public ProcessDefinitionBuilder<TState> AddTransition(
        ProcessStatus from,
        ProcessStatus to,
        string? stepName = null)
    {
        _edges.Add(new ProcessTransitionEdge(from, to, stepName));
        return this;
    }

    /// <summary>
    /// Validates the registered transition graph for reachability from <see cref="ProcessStatus.Initialized"/>, absence of dead-end non-terminal states, and lifecycle transition legality.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph is empty, contains illegal lifecycle edges, unreachable states, or dead-end states that cannot reach a terminal status.</exception>
    public void ValidateGraph() => ValidateEdges(_type, _edges);

    /// <summary>
    /// Validates the transition graph and builds an immutable <see cref="ProcessDefinition{TState}"/>.
    /// </summary>
    /// <returns>A validated <see cref="ProcessDefinition{TState}"/> instance.</returns>
    /// <exception cref="InvalidOperationException">The graph is empty, contains illegal lifecycle edges, unreachable states, or dead-end states that cannot reach a terminal status.</exception>
    public ProcessDefinition<TState> Build()
    {
        ValidateGraph();
        return new ProcessDefinition<TState>(_type, _version, _edges.ToArray());
    }

    internal static void ValidateEdges(ProcessType type, IReadOnlyList<ProcessTransitionEdge> edges)
    {
        if (edges.Count == 0)
        {
            throw new InvalidOperationException(
                $"Process definition '{type}' contains no transition edges.");
        }

        foreach (var edge in edges)
        {
            if (IsTerminal(edge.From))
            {
                throw new InvalidOperationException(
                    $"Process definition '{type}' defines an illegal outgoing transition from terminal status '{edge.From}' to '{edge.To}'.");
            }

            if (!ProcessInstance<TState>.IsValidTransition(edge.From, edge.To))
            {
                throw new InvalidOperationException(
                    $"Process definition '{type}' defines an invalid lifecycle transition from '{edge.From}' to '{edge.To}'.");
            }
        }

        var allNodes = new HashSet<ProcessStatus>();
        foreach (var edge in edges)
        {
            allNodes.Add(edge.From);
            allNodes.Add(edge.To);
        }

        if (!allNodes.Contains(ProcessStatus.Initialized))
        {
            throw new InvalidOperationException(
                $"Process definition '{type}' has no transitions originating from '{ProcessStatus.Initialized}'.");
        }

        // 1. Forward reachability from Initialized
        var reachableFromInit = new HashSet<ProcessStatus> { ProcessStatus.Initialized };
        var queue = new Queue<ProcessStatus>();
        queue.Enqueue(ProcessStatus.Initialized);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var edge in edges)
            {
                if (edge.From == current && reachableFromInit.Add(edge.To))
                {
                    queue.Enqueue(edge.To);
                }
            }
        }

        var unreachable = allNodes.Where(n => !reachableFromInit.Contains(n)).ToList();
        if (unreachable.Count > 0)
        {
            throw new InvalidOperationException(
                $"Process definition '{type}' contains unreachable state(s) from '{ProcessStatus.Initialized}': {string.Join(", ", unreachable)}.");
        }

        // 2. Backward reachability from terminal states (Completed, Compensated, Failed)
        var canReachTerminal = new HashSet<ProcessStatus>(allNodes.Where(IsTerminal));
        if (canReachTerminal.Count == 0)
        {
            throw new InvalidOperationException(
                $"Process definition '{type}' does not contain any terminal state (Completed, Compensated, or Failed).");
        }

        var reverseQueue = new Queue<ProcessStatus>(canReachTerminal);
        while (reverseQueue.Count > 0)
        {
            var target = reverseQueue.Dequeue();
            foreach (var edge in edges)
            {
                if (edge.To == target && canReachTerminal.Add(edge.From))
                {
                    reverseQueue.Enqueue(edge.From);
                }
            }
        }

        var deadEndStates = allNodes
            .Where(n => !IsTerminal(n) && !canReachTerminal.Contains(n))
            .ToList();

        if (deadEndStates.Count > 0)
        {
            throw new InvalidOperationException(
                $"Process definition '{type}' contains dead-end non-terminal state(s) that cannot reach any terminal status: {string.Join(", ", deadEndStates)}.");
        }
    }

    private static bool IsTerminal(ProcessStatus status) =>
        status is ProcessStatus.Completed or ProcessStatus.Compensated or ProcessStatus.Failed;
}
