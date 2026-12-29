// Copyright © Erickson Lopez. MIT License.
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Provides Native AOT and trimming-safe JSON serialization and deserialization for <see cref="CompensationStep"/> collections.
/// </summary>
public static class CompensationStepJsonSerializer
{
    private const int MaxPayloadDepth = 16;

    private static readonly ConcurrentDictionary<Type, JsonTypeInfo> RegisteredTypeInfos = new();
    private static readonly ConcurrentBag<JsonSerializerOptions> RegisteredOptions = [];
    private static readonly Lock OptionsGate = new();

    /// <summary>
    /// Registers a compile-time generated <see cref="JsonTypeInfo{TPayload}"/> for lossless structured compensation step serialization and hydration.
    /// </summary>
    /// <typeparam name="TPayload">The structured compensation payload type.</typeparam>
    /// <param name="jsonTypeInfo">The source-generated <see cref="JsonTypeInfo{TPayload}"/> metadata.</param>
    /// <exception cref="ArgumentNullException"><paramref name="jsonTypeInfo"/> is <see langword="null"/>.</exception>
    public static void RegisterPayloadTypeInfo<TPayload>(JsonTypeInfo<TPayload> jsonTypeInfo)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        RegisteredTypeInfos[typeof(TPayload)] = jsonTypeInfo;
    }

    /// <summary>
    /// Registers a <see cref="JsonSerializerOptions"/> instance backed by a compile-time <see cref="IJsonTypeInfoResolver"/> so structured compensation payloads declared on the same <c>JsonSerializerContext</c> round-trip without reflection.
    /// </summary>
    /// <param name="options">The <see cref="JsonSerializerOptions"/> containing a source-generated type info resolver.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static void RegisterSerializerOptions(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.TypeInfoResolver is null)
        {
            return;
        }

        lock (OptionsGate)
        {
            foreach (var existing in RegisteredOptions)
            {
                if (ReferenceEquals(existing, options) || ReferenceEquals(existing.TypeInfoResolver, options.TypeInfoResolver))
                {
                    return;
                }
            }

            RegisteredOptions.Add(options);
        }
    }

    /// <summary>
    /// Attempts to resolve a registered compile-time <see cref="JsonTypeInfo"/> for the specified payload type.
    /// </summary>
    /// <param name="payloadType">The CLR payload type.</param>
    /// <param name="jsonTypeInfo">When this method returns, contains the resolved <see cref="JsonTypeInfo"/> if found; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if a compile-time <see cref="JsonTypeInfo"/> is registered for <paramref name="payloadType"/>; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="payloadType"/> is <see langword="null"/>.</exception>
    public static bool TryResolveTypeInfo(Type payloadType, [NotNullWhen(true)] out JsonTypeInfo? jsonTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(payloadType);

        if (RegisteredTypeInfos.TryGetValue(payloadType, out jsonTypeInfo))
        {
            return true;
        }

        foreach (var options in RegisteredOptions)
        {
            if (options.TryGetTypeInfo(payloadType, out var candidate) && candidate is not null)
            {
                RegisteredTypeInfos.TryAdd(payloadType, candidate);
                jsonTypeInfo = candidate;
                return true;
            }
        }

        jsonTypeInfo = null;
        return false;
    }

    /// <summary>
    /// Attempts to convert a hydrated compensation payload (dictionary or <see cref="JsonElement"/>) into a strongly typed <typeparamref name="T"/> using registered AOT metadata.
    /// </summary>
    /// <typeparam name="T">The target payload type.</typeparam>
    /// <param name="rawPayload">The raw or hydrated payload object.</param>
    /// <param name="typedPayload">When this method returns, contains the typed payload if conversion succeeded; otherwise, the default value.</param>
    /// <param name="explicitTypeInfo">An optional explicit <see cref="JsonTypeInfo{T}"/>.</param>
    /// <returns><see langword="true"/> if conversion succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryConvertPayload<T>(
        object? rawPayload,
        [NotNullWhen(true)] out T? typedPayload,
        JsonTypeInfo<T>? explicitTypeInfo = null)
    {
        if (rawPayload is T direct)
        {
            typedPayload = direct;
            return true;
        }

        if (rawPayload is null)
        {
            typedPayload = default;
            return false;
        }

        JsonTypeInfo? resolved = explicitTypeInfo;
        if (resolved is null && !TryResolveTypeInfo(typeof(T), out resolved))
        {
            typedPayload = default;
            return false;
        }

        if (resolved is not JsonTypeInfo<T> typedInfo)
        {
            typedPayload = default;
            return false;
        }

        if (rawPayload is JsonElement element)
        {
            var fromElement = JsonSerializer.Deserialize(element, typedInfo);
            if (fromElement is not null)
            {
                typedPayload = fromElement;
                return true;
            }
        }
        else if (rawPayload is IEnumerable<KeyValuePair<string, object?>> or IEnumerable<KeyValuePair<string, string>> or System.Collections.IDictionary or System.Collections.IList)
        {
            var buffer = new ArrayBufferWriter<byte>(128);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
                WritePayloadValue(writer, rawPayload, 0, visited);
            }

            var deserialized = JsonSerializer.Deserialize(buffer.WrittenSpan, typedInfo);
            if (deserialized is not null)
            {
                typedPayload = deserialized;
                return true;
            }
        }

        typedPayload = default;
        return false;
    }

    /// <summary>
    /// Serializes a list of <see cref="CompensationStep"/> instances to a JSON array string.
    /// </summary>
    /// <remarks>
    /// Custom structured CLR payloads with a registered <see cref="JsonTypeInfo"/> are serialized via
    /// <see cref="JsonSerializer"/>; unregistered custom payloads fall back to their <see cref="object.ToString"/>
    /// string representation.
    /// </remarks>
    /// <param name="steps">The compensation steps to serialize.</param>
    /// <returns>A JSON array string representing the recorded compensation steps (or <c>"[]"</c> when <paramref name="steps"/> is <see langword="null"/> or empty).</returns>
    /// <exception cref="InvalidOperationException">A compensation payload contains a circular object reference or exceeds maximum nesting depth.</exception>
    public static string Serialize(IReadOnlyList<CompensationStep>? steps)
    {
        if (steps is null || steps.Count == 0)
        {
            return "[]";
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            writer.WriteStartArray();
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                visited.Clear();
                writer.WriteStartObject();
                writer.WriteString("StepName", step.StepName);
                writer.WriteString("RecordedAt", step.RecordedAt.ToString("O", CultureInfo.InvariantCulture));
                writer.WritePropertyName("ContextPayload");
                WritePayloadValue(writer, step.Payload, 0, visited);

                if (step.FailureReason is not null)
                {
                    writer.WriteString("FailureReason", step.FailureReason);
                }

                if (step.FailedAt.HasValue)
                {
                    writer.WriteString("FailedAt", step.FailedAt.Value.ToString("O", CultureInfo.InvariantCulture));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WritePayloadValue(Utf8JsonWriter writer, object? value, int depth, HashSet<object> activeAncestors)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (depth > MaxPayloadDepth)
        {
            throw new InvalidOperationException(
                $"CompensationStep payload exceeded maximum allowed nesting depth ({MaxPayloadDepth}).");
        }

        switch (value)
        {
            case string s:
                writer.WriteStringValue(s);
                return;
            case bool b:
                writer.WriteBooleanValue(b);
                return;
            case int i:
                writer.WriteNumberValue(i);
                return;
            case long l:
                writer.WriteNumberValue(l);
                return;
            case short sh:
                writer.WriteNumberValue(sh);
                return;
            case byte by:
                writer.WriteNumberValue(by);
                return;
            case uint ui:
                writer.WriteNumberValue(ui);
                return;
            case ulong ul:
                writer.WriteNumberValue(ul);
                return;
            case decimal m:
                writer.WriteNumberValue(m);
                return;
            case double d:
                writer.WriteNumberValue(d);
                return;
            case float f:
                writer.WriteNumberValue(f);
                return;
            case Guid g:
                writer.WriteStringValue(g);
                return;
            case DateTimeOffset dto:
                writer.WriteStringValue(dto.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateTime dt:
                writer.WriteStringValue(dt.ToString("O", CultureInfo.InvariantCulture));
                return;
            case ProcessId pid:
                writer.WriteStringValue(pid.Value);
                return;
            case CorrelationId cid:
                writer.WriteStringValue(cid.Value);
                return;
            case CausationId caid:
                writer.WriteStringValue(caid.Value);
                return;
            case MessageId mid:
                writer.WriteStringValue(mid.Value);
                return;
            case ProcessType ptype:
                writer.WriteStringValue(ptype.Value);
                return;
            case ProcessVersion pver:
                writer.WriteNumberValue(pver.Value);
                return;
            case Revision rev:
                writer.WriteNumberValue(rev.Value);
                return;
            case JsonElement je:
                je.WriteTo(writer);
                return;
            case IEnumerable<KeyValuePair<string, object?>> objDict:
                EnterReferenceNode(value, activeAncestors);
                try
                {
                    writer.WriteStartObject();
                    foreach (var kvp in objDict)
                    {
                        writer.WritePropertyName(kvp.Key);
                        WritePayloadValue(writer, kvp.Value, depth + 1, activeAncestors);
                    }

                    writer.WriteEndObject();
                }
                finally
                {
                    activeAncestors.Remove(value);
                }

                return;
            case IEnumerable<KeyValuePair<string, string>> strDict:
                EnterReferenceNode(value, activeAncestors);
                try
                {
                    writer.WriteStartObject();
                    foreach (var kvp in strDict)
                    {
                        writer.WriteString(kvp.Key, kvp.Value);
                    }

                    writer.WriteEndObject();
                }
                finally
                {
                    activeAncestors.Remove(value);
                }

                return;
            case System.Collections.IDictionary rawDict:
                EnterReferenceNode(value, activeAncestors);
                try
                {
                    writer.WriteStartObject();
                    foreach (System.Collections.DictionaryEntry entry in rawDict)
                    {
                        var key = entry.Key?.ToString();
                        if (key is not null)
                        {
                            writer.WritePropertyName(key);
                            WritePayloadValue(writer, entry.Value, depth + 1, activeAncestors);
                        }
                    }

                    writer.WriteEndObject();
                }
                finally
                {
                    activeAncestors.Remove(value);
                }

                return;
            case System.Collections.IEnumerable enumerable:
                EnterReferenceNode(value, activeAncestors);
                try
                {
                    writer.WriteStartArray();
                    foreach (var item in enumerable)
                    {
                        WritePayloadValue(writer, item, depth + 1, activeAncestors);
                    }

                    writer.WriteEndArray();
                }
                finally
                {
                    activeAncestors.Remove(value);
                }

                return;
            default:
                if (TryResolveTypeInfo(value.GetType(), out var typeInfo))
                {
                    JsonSerializer.Serialize(writer, value, typeInfo);
                    return;
                }

                // Fallback for anonymous types or unannotated legacy v3.0.0 objects that cannot carry [JsonSerializable]
                writer.WriteStringValue(value.ToString());
                return;
        }
    }

    private static void EnterReferenceNode(object node, HashSet<object> activeAncestors)
    {
        if (!activeAncestors.Add(node))
        {
            throw new InvalidOperationException("Circular reference detected while serializing CompensationStep payload.");
        }
    }

    /// <summary>
    /// Deserializes a JSON array string into a read-only list of <see cref="CompensationStep"/> instances.
    /// </summary>
    /// <param name="json">The JSON array string to deserialize.</param>
    /// <returns>A read-only list of <see cref="CompensationStep"/> instances.</returns>
    /// <exception cref="JsonException"><paramref name="json"/> is not valid JSON or a payload exceeds the maximum nesting depth (<c>16</c>).</exception>
    public static IReadOnlyList<CompensationStep> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]")
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var length = document.RootElement.GetArrayLength();
        if (length == 0)
        {
            return [];
        }

        var result = new List<CompensationStep>(length);
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? stepName = null;
            var recordedAt = DateTimeOffset.UnixEpoch;
            object? contextPayload = null;
            string? failureReason = null;
            DateTimeOffset? failedAt = null;

            if (element.TryGetProperty("StepName", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
            {
                stepName = nameProp.GetString();
            }
            else if (element.TryGetProperty("stepName", out var camelNameProp) && camelNameProp.ValueKind == JsonValueKind.String)
            {
                stepName = camelNameProp.GetString();
            }

            if (string.IsNullOrWhiteSpace(stepName))
            {
                continue;
            }

            if (element.TryGetProperty("RecordedAt", out var recordedProp) && recordedProp.ValueKind == JsonValueKind.String)
            {
                _ = DateTimeOffset.TryParse(
                    recordedProp.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out recordedAt);
            }
            else if (element.TryGetProperty("recordedAt", out var camelRecordedProp) && camelRecordedProp.ValueKind == JsonValueKind.String)
            {
                _ = DateTimeOffset.TryParse(
                    camelRecordedProp.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out recordedAt);
            }

            if (element.TryGetProperty("ContextPayload", out var payloadProp))
            {
                contextPayload = ReadPayloadValue(payloadProp, 0);
            }
            else if (element.TryGetProperty("contextPayload", out var camelPayloadProp))
            {
                contextPayload = ReadPayloadValue(camelPayloadProp, 0);
            }

            if (element.TryGetProperty("FailureReason", out var failProp) && failProp.ValueKind == JsonValueKind.String)
            {
                failureReason = failProp.GetString();
            }
            else if (element.TryGetProperty("failureReason", out var camelFailProp) && camelFailProp.ValueKind == JsonValueKind.String)
            {
                failureReason = camelFailProp.GetString();
            }

            if (element.TryGetProperty("FailedAt", out var failedAtProp) && failedAtProp.ValueKind == JsonValueKind.String)
            {
                if (DateTimeOffset.TryParse(
                    failedAtProp.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsedFailedAt))
                {
                    failedAt = parsedFailedAt;
                }
            }
            else if (element.TryGetProperty("failedAt", out var camelFailedAtProp) && camelFailedAtProp.ValueKind == JsonValueKind.String)
            {
                if (DateTimeOffset.TryParse(
                    camelFailedAtProp.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsedFailedAt))
                {
                    failedAt = parsedFailedAt;
                }
            }

            result.Add(new CompensationStep(stepName, contextPayload ?? string.Empty, recordedAt, failureReason, failedAt));
        }

        return result;
    }

    private static object? ReadPayloadValue(JsonElement element, int depth)
    {
        if (depth > MaxPayloadDepth)
        {
            throw new JsonException($"Persisted CompensationStep payload exceeded maximum allowed nesting depth ({MaxPayloadDepth}).");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                if (element.TryGetInt32(out var i))
                {
                    return i;
                }

                if (element.TryGetInt64(out var l))
                {
                    return l;
                }

                if (element.TryGetDecimal(out var dec))
                {
                    return dec;
                }

                return element.GetDouble();
            case JsonValueKind.Object:
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    dict[prop.Name] = ReadPayloadValue(prop.Value, depth + 1);
                }

                return dict;
            case JsonValueKind.Array:
                var list = new List<object?>(element.GetArrayLength());
                foreach (var item in element.EnumerateArray())
                {
                    list.Add(ReadPayloadValue(item, depth + 1));
                }

                return list;
            default:
                return element.ToString();
        }
    }
}
