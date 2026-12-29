// Copyright © Erickson Lopez. MIT License.
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes;

/// <summary>
/// Represents a directed state transition edge in a process finite-state machine definition.
/// </summary>
/// <param name="From">The source lifecycle status.</param>
/// <param name="To">The target lifecycle status.</param>
/// <param name="StepName">The optional logical step or message name associated with the edge.</param>
public readonly record struct ProcessTransitionEdge(
    ProcessStatus From,
    ProcessStatus To,
    string? StepName = null);
