// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;

namespace EricksonLopez.Processes.Abstractions;

internal static class ProcessTransitionDefaults
{
    internal static readonly IReadOnlyList<ProcessEffect> EmptyEffects = Array.Empty<ProcessEffect>();
    internal static readonly IReadOnlyList<CompensationStep> EmptyCompensations = Array.Empty<CompensationStep>();
}
