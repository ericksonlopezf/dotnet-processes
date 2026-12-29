// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents the wire-level persistence record for a single <see cref="CompensationStep"/>.
/// </summary>
/// <param name="StepName">The logical name of the compensation step.</param>
/// <param name="RecordedAt">The UTC timestamp when the step was recorded.</param>
/// <param name="ContextPayload">The optional contextual metadata payload.</param>
/// <param name="FailureReason">The optional failure reason if the compensation step failed.</param>
/// <param name="FailedAt">The optional UTC timestamp when the compensation step failed.</param>
public sealed record PersistedCompensationStepRecord(
    string StepName,
    DateTimeOffset RecordedAt,
    string? ContextPayload,
    string? FailureReason = null,
    DateTimeOffset? FailedAt = null);
