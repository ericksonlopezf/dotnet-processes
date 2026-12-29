// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json.Serialization.Metadata;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents a recorded milestone of a completed saga step, storing the payload required for reverse compensation.
/// </summary>
public sealed record CompensationStep
{
    /// <summary>
    /// Gets the unique logical step name.
    /// </summary>
    public string StepName { get; init; }

    /// <summary>
    /// Gets the payload recorded during forward execution.
    /// </summary>
    public object Payload { get; init; }

    /// <summary>
    /// Gets the UTC timestamp when the step was recorded.
    /// </summary>
    public DateTimeOffset RecordedAt { get; init; }

    /// <summary>
    /// Gets the failure reason explanation if this compensation step failed.
    /// </summary>
    public string? FailureReason { get; init; }

    /// <summary>
    /// Gets the UTC timestamp when the failure occurred, if any.
    /// </summary>
    public DateTimeOffset? FailedAt { get; init; }

    /// <summary>
    /// Gets a value indicating whether this compensation step has failed.
    /// </summary>
    public bool HasFailed => FailureReason is not null;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompensationStep"/> record with the specified step name, payload, and timestamp.
    /// </summary>
    /// <param name="stepName">The unique logical name of the step.</param>
    /// <param name="payload">The payload recorded during forward execution.</param>
    /// <param name="recordedAt">The UTC timestamp when the step was recorded.</param>
    /// <param name="failureReason">The optional failure reason explanation.</param>
    /// <param name="failedAt">The optional UTC timestamp when the step failed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stepName"/> or <paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stepName"/> is empty or consists only of white-space characters.</exception>
    public CompensationStep(
        string stepName,
        object payload,
        DateTimeOffset recordedAt,
        string? failureReason = null,
        DateTimeOffset? failedAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        StepName = stepName;
        Payload = payload ?? throw new ArgumentNullException(nameof(payload));
        RecordedAt = recordedAt;
        FailureReason = failureReason;
        FailedAt = failedAt;
    }

    /// <summary>
    /// Creates a copy of this compensation step annotated with failure details.
    /// </summary>
    /// <param name="failureReason">The failure reason explanation.</param>
    /// <param name="failedAt">The UTC timestamp when the failure occurred.</param>
    /// <returns>A new <see cref="CompensationStep"/> record with failure information recorded.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="failureReason"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="failureReason"/> is empty or consists only of white-space characters.</exception>
    public CompensationStep WithFailure(string failureReason, DateTimeOffset failedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureReason);
        return this with
        {
            FailureReason = failureReason,
            FailedAt = failedAt
        };
    }

    /// <summary>
    /// Creates a new <see cref="CompensationStep"/> instance with the specified step name, payload, and timestamp.
    /// </summary>
    /// <typeparam name="TPayload">The type of the recorded payload.</typeparam>
    /// <param name="stepName">The unique logical name of the step.</param>
    /// <param name="payload">The recorded step payload.</param>
    /// <param name="recordedAt">The UTC timestamp when the step was recorded.</param>
    /// <returns>A new <see cref="CompensationStep"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stepName"/> or <paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stepName"/> is empty or consists only of white-space characters.</exception>
    public static CompensationStep Create<TPayload>(string stepName, TPayload payload, DateTimeOffset recordedAt)
        where TPayload : notnull =>
        new(stepName, payload, recordedAt);

    /// <summary>
    /// Creates a new <see cref="CompensationStep"/> instance with compile-time <see cref="JsonTypeInfo{TPayload}"/> metadata registered for lossless SQL persistence under Native AOT.
    /// </summary>
    /// <typeparam name="TPayload">The type of the recorded payload.</typeparam>
    /// <param name="stepName">The unique logical name of the step.</param>
    /// <param name="payload">The recorded step payload.</param>
    /// <param name="jsonTypeInfo">The source-generated <see cref="JsonTypeInfo{TPayload}"/> metadata.</param>
    /// <param name="recordedAt">The UTC timestamp when the step was recorded.</param>
    /// <returns>A new <see cref="CompensationStep"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stepName"/>, <paramref name="payload"/>, or <paramref name="jsonTypeInfo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stepName"/> is empty or consists only of white-space characters.</exception>
    public static CompensationStep Create<TPayload>(
        string stepName,
        TPayload payload,
        JsonTypeInfo<TPayload> jsonTypeInfo,
        DateTimeOffset recordedAt)
        where TPayload : notnull
    {
        CompensationStepJsonSerializer.RegisterPayloadTypeInfo(jsonTypeInfo);
        return new CompensationStep(stepName, payload, recordedAt);
    }

    /// <summary>
    /// Extracts the recorded payload cast or deserialized (via registered AOT <see cref="JsonTypeInfo{T}"/>) to the specified type.
    /// </summary>
    /// <typeparam name="T">The expected payload type.</typeparam>
    /// <returns>The payload as <typeparamref name="T"/>.</returns>
    /// <exception cref="InvalidCastException"><see cref="Payload"/> cannot be converted via registered AOT metadata and is not directly assignable to <typeparamref name="T"/>.</exception>
    public T ExtractPayload<T>()
    {
        if (CompensationStepJsonSerializer.TryConvertPayload<T>(Payload, out var converted))
        {
            return converted;
        }

        return (T)Payload;
    }

    /// <summary>
    /// Extracts the recorded payload using explicit compile-time <see cref="JsonTypeInfo{T}"/> metadata.
    /// </summary>
    /// <typeparam name="T">The expected payload type.</typeparam>
    /// <param name="jsonTypeInfo">The source-generated <see cref="JsonTypeInfo{T}"/> metadata.</param>
    /// <returns>The payload as <typeparamref name="T"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="jsonTypeInfo"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidCastException"><see cref="Payload"/> cannot be deserialized with <paramref name="jsonTypeInfo"/> and is not directly assignable to <typeparamref name="T"/>.</exception>
    public T ExtractPayload<T>(JsonTypeInfo<T> jsonTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        if (CompensationStepJsonSerializer.TryConvertPayload(Payload, out var converted, jsonTypeInfo))
        {
            return converted;
        }

        return (T)Payload;
    }

    /// <summary>
    /// Attempts to extract the recorded payload as the specified type.
    /// </summary>
    /// <typeparam name="T">The expected payload type.</typeparam>
    /// <param name="payload">When this method returns, contains the typed payload if successful; otherwise, the default value for <typeparamref name="T"/>.</param>
    /// <returns><see langword="true"/> if the payload is or can be hydrated via registered AOT metadata as <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
    public bool TryExtractPayload<T>(out T? payload) =>
        CompensationStepJsonSerializer.TryConvertPayload(Payload, out payload);
}
