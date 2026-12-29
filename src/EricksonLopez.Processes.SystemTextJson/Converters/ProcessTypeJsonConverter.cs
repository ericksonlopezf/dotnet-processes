// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.SystemTextJson;

/// <summary>
/// Converts <see cref="ProcessType"/> instances to or from JSON.
/// </summary>
public sealed class ProcessTypeJsonConverter : JsonConverter<ProcessType>
{
    /// <summary>
    /// Reads and validates a JSON string token as a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="reader">The UTF-8 JSON reader positioned on the value token.</param>
    /// <param name="typeToConvert">The target type to convert.</param>
    /// <param name="options">Serializer options governing the deserialization.</param>
    /// <returns>The deserialized <see cref="ProcessType"/>.</returns>
    /// <exception cref="JsonException">The current token is not a non-empty, non-whitespace JSON string.</exception>
    public override ProcessType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new JsonException("Expected non-empty string value for ProcessType.");
            }

            return new ProcessType(value);
        }

        throw new JsonException("Expected string value for ProcessType.");
    }

    /// <summary>
    /// Writes a <see cref="ProcessType"/> as a JSON string value.
    /// </summary>
    /// <param name="writer">The UTF-8 JSON writer to write to.</param>
    /// <param name="value">The <see cref="ProcessType"/> value to serialize.</param>
    /// <param name="options">Serializer options governing the serialization.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public override void Write(Utf8JsonWriter writer, ProcessType value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}
