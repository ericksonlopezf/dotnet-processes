// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Specifies that a method handles incoming events within a process manager or saga.
/// </summary>
/// <remarks>
/// This attribute targets methods (<see cref="AttributeTargets.Method"/>), is non-inherited, and permits a single
/// application per method. Methods decorated with this attribute satisfy handler discovery checks in the
/// process transition analyzer.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class ProcessHandlerAttribute : Attribute
{
    /// <summary>
    /// Gets a value indicating whether the handled event can initiate a new process instance when none exists.
    /// </summary>
    public bool CanInitiate { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessHandlerAttribute"/> class with the initiation capability indicator.
    /// </summary>
    /// <param name="canInitiate">A value indicating whether the handled event can initiate a new process instance (defaults to <see langword="false"/>).</param>
    public ProcessHandlerAttribute(bool canInitiate = false)
    {
        CanInitiate = canInitiate;
    }
}




