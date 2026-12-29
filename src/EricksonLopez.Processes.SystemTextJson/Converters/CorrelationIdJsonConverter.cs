// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.SystemTextJson;

/// <summary>
/// Converts <see cref="CorrelationId"/> instances to or from JSON.
/// </summary>
public sealed class CorrelationIdJsonConverter : JsonConverter<CorrelationId>
{
    /// <summary>
    /// Reads and validates a JSON string token as a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="reader">The UTF-8 JSON reader positioned on the value token.</param>
    /// <param name="typeToConvert">The target type to convert.</param>
    /// <param name="options">Serializer options governing the deserialization.</param>
    /// <returns>The deserialized <see cref="CorrelationId"/>.</returns>
    /// <exception cref="JsonException">The current token is not a non-empty, non-whitespace JSON string.</exception>
    public override CorrelationId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new JsonException("Expected non-empty string value for CorrelationId.");
            }

            return new CorrelationId(value);
        }

        throw new JsonException("Expected string value for CorrelationId.");
    }

    /// <summary>
    /// Writes a <see cref="CorrelationId"/> as a JSON string value.
    /// </summary>
    /// <param name="writer">The UTF-8 JSON writer to write to.</param>
    /// <param name="value">The <see cref="CorrelationId"/> value to serialize.</param>
    /// <param name="options">Serializer options governing the serialization.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public override void Write(Utf8JsonWriter writer, CorrelationId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}
