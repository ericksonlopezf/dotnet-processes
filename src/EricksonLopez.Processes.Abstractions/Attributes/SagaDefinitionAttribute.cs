// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Specifies that a class is a saga definition with compensation capabilities discovered for compile-time registration.
/// </summary>
/// <remarks>
/// This attribute targets classes (<see cref="AttributeTargets.Class"/>), is non-inherited, and permits a single
/// application per type. It triggers compile-time registration discovery by the source generator and static
/// compensation and reachability checks by the process transition analyzer.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class SagaDefinitionAttribute : Attribute
{
    /// <summary>
    /// Gets the non-empty, non-whitespace logical saga process type identifier.
    /// </summary>
    public string ProcessType { get; }

    /// <summary>
    /// Gets the schema or definition version number for this saga (defaults to <c>1</c> when omitted).
    /// </summary>
    public int Version { get; }

    /// <summary>
    /// Binds a saga class to <paramref name="processType"/> and definition <paramref name="version"/> for source-generator discovery.
    /// </summary>
    /// <param name="processType">Non-empty, non-whitespace logical saga process type identifier.</param>
    /// <param name="version">Schema or definition version number (defaults to <c>1</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="processType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="processType"/> is empty or consists only of white-space characters.</exception>
    public SagaDefinitionAttribute(string processType, int version = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processType);
        ProcessType = processType;
        Version = version;
    }
}




