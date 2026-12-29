// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Defines a saga orchestration contract with support for explicit step compensation.
/// </summary>
/// <typeparam name="TState">The domain state type.</typeparam>
public interface ISaga<TState> : IProcess<TState>
    where TState : notnull
{
}
