// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json.Serialization.Metadata;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents an executable compensation instruction that semantically undoes or mitigates a completed step.
/// </summary>
public sealed record CompensationAction
{
    /// <summary>
    /// Gets the unique logical name of the step to compensate.
    /// </summary>
    public string StepName { get; init; }

    /// <summary>
    /// Gets the payload containing parameters required to execute the compensation.
    /// </summary>
    public object Payload { get; init; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CompensationAction"/> record with the specified step name and payload.
    /// </summary>
    /// <param name="stepName">The unique logical name of the step to compensate.</param>
    /// <param name="payload">The payload containing parameters required to execute the compensation.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stepName"/> or <paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stepName"/> is empty or consists only of white-space characters.</exception>
    public CompensationAction(string stepName, object payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        StepName = stepName;
        Payload = payload ?? throw new ArgumentNullException(nameof(payload));
    }

    /// <summary>
    /// Creates a new <see cref="CompensationAction"/> instance with the specified step name and payload.
    /// </summary>
    /// <typeparam name="TPayload">The type of the payload.</typeparam>
    /// <param name="stepName">The unique logical name of the step to compensate.</param>
    /// <param name="payload">The compensation action payload.</param>
    /// <returns>A new <see cref="CompensationAction"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stepName"/> or <paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stepName"/> is empty or consists only of white-space characters.</exception>
    public static CompensationAction Create<TPayload>(string stepName, TPayload payload) where TPayload : notnull =>
        new(stepName, payload);

    /// <summary>
    /// Extracts the compensation payload cast or hydrated (via registered AOT <see cref="JsonTypeInfo{T}"/>) to the specified type.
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
    /// Extracts the compensation payload using explicit compile-time <see cref="JsonTypeInfo{T}"/> metadata.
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
    /// Attempts to extract the compensation payload as the specified type.
    /// </summary>
    /// <typeparam name="T">The expected payload type.</typeparam>
    /// <param name="payload">When this method returns, contains the typed payload if successful; otherwise, the default value for <typeparamref name="T"/>.</param>
    /// <returns><see langword="true"/> if the payload is or can be hydrated via registered AOT metadata as <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
    public bool TryExtractPayload<T>(out T? payload) =>
        CompensationStepJsonSerializer.TryConvertPayload(Payload, out payload);
}
