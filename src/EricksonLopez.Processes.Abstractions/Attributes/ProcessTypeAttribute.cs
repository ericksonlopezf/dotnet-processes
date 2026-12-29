// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Specifies the logical process type identifier for a process state or definition class.
/// </summary>
/// <remarks>
/// This attribute targets classes and structs (<see cref="AttributeTargets.Class"/> | <see cref="AttributeTargets.Struct"/>),
/// is non-inherited, and permits a single application per type.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class ProcessTypeAttribute : Attribute
{
    /// <summary>
    /// Gets the non-empty, non-whitespace logical process type identifier.
    /// </summary>
    public string ProcessType { get; }

    /// <summary>
    /// Binds the decorated process state or definition type to <paramref name="processType"/>.
    /// </summary>
    /// <param name="processType">Non-empty, non-whitespace logical process type identifier.</param>
    /// <exception cref="ArgumentNullException"><paramref name="processType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="processType"/> is empty or consists only of white-space characters.</exception>
    public ProcessTypeAttribute(string processType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processType);
        ProcessType = processType;
    }
}




