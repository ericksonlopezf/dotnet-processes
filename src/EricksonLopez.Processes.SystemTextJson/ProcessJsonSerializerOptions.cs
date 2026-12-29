// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.SystemTextJson;

/// <summary>
/// Provides options configuring custom JSON converters for process primitives and identifiers.
/// </summary>
public static class ProcessJsonSerializerOptions
{
    private const int DefaultSafeMaxDepth = 64;

    /// <summary>
    /// Configures the specified <see cref="JsonSerializerOptions"/> with custom converters for all process primitives in an idempotent manner.
    /// </summary>
    /// <remarks>
    /// When <see cref="JsonSerializerOptions.MaxDepth"/> is <c>0</c>, it is initialized to <c>64</c>.
    /// </remarks>
    /// <param name="options">The JSON serializer options to configure.</param>
    /// <returns>The configured <see cref="JsonSerializerOptions"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.MaxDepth == 0)
        {
            options.MaxDepth = DefaultSafeMaxDepth;
        }

        AddConverterIfMissing(options, static () => new ProcessIdJsonConverter());
        AddConverterIfMissing(options, static () => new ProcessTypeJsonConverter());
        AddConverterIfMissing(options, static () => new ProcessVersionJsonConverter());
        AddConverterIfMissing(options, static () => new RevisionJsonConverter());
        AddConverterIfMissing(options, static () => new CorrelationIdJsonConverter());
        AddConverterIfMissing(options, static () => new CausationIdJsonConverter());
        AddConverterIfMissing(options, static () => new MessageIdJsonConverter());

        return options;
    }

    /// <summary>
    /// Creates a new <see cref="JsonSerializerOptions"/> pre-configured with all process converters and an optional type resolver.
    /// </summary>
    /// <param name="typeInfoResolver">The optional JSON type info resolver, or <see langword="null"/>.</param>
    /// <returns>A new pre-configured <see cref="JsonSerializerOptions"/> instance.</returns>
    public static JsonSerializerOptions Create(IJsonTypeInfoResolver? typeInfoResolver = null)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            MaxDepth = DefaultSafeMaxDepth
        };

        if (typeInfoResolver is not null)
        {
            options.TypeInfoResolver = typeInfoResolver;
            CompensationStepJsonSerializer.RegisterSerializerOptions(options);
        }

        return Configure(options);
    }

    private static void AddConverterIfMissing<TConverter>(JsonSerializerOptions options, Func<TConverter> factory)
        where TConverter : JsonConverter
    {
        for (var i = 0; i < options.Converters.Count; i++)
        {
            if (options.Converters[i] is TConverter)
            {
                return;
            }
        }

        options.Converters.Add(factory());
    }
}
