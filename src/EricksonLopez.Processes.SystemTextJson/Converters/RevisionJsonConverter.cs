// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.SystemTextJson;

/// <summary>
/// Converts <see cref="Revision"/> instances to or from JSON.
/// </summary>
public sealed class RevisionJsonConverter : JsonConverter<Revision>
{
    /// <summary>
    /// Reads and validates a JSON number token as a <see cref="Revision"/>.
    /// </summary>
    /// <param name="reader">The UTF-8 JSON reader positioned on the value token.</param>
    /// <param name="typeToConvert">The target type to convert.</param>
    /// <param name="options">Serializer options governing the deserialization.</param>
    /// <returns>The deserialized <see cref="Revision"/>.</returns>
    /// <exception cref="JsonException">The current token is not a non-negative 64-bit integer JSON number.</exception>
    public override Revision Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var val) && val >= 0)
        {
            return new Revision(val);
        }

        throw new JsonException("Expected non-negative integer value for Revision.");
    }

    /// <summary>
    /// Writes a <see cref="Revision"/> as a JSON integer value.
    /// </summary>
    /// <param name="writer">The UTF-8 JSON writer to write to.</param>
    /// <param name="value">The <see cref="Revision"/> value to serialize.</param>
    /// <param name="options">Serializer options governing the serialization.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public override void Write(Utf8JsonWriter writer, Revision value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteNumberValue(value.Value);
    }
}




