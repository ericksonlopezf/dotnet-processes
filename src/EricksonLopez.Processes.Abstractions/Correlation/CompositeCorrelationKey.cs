// Copyright © Erickson Lopez. MIT License.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents a composite, deterministic correlation key constructed from multiple business identifiers
/// using canonical backslash escaping (<c>\</c> and <c>:</c>) to prevent delimiter-framing collisions.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe. An uninitialized <see langword="default"/>(<see cref="CompositeCorrelationKey"/>)
/// has a <see langword="null"/> <see cref="Value"/> and causes <see cref="ToCorrelationId"/> to throw
/// <see cref="ArgumentNullException"/>; always construct instances via the constructor, <c>Create</c>, <c>From</c>, or <c>Parse</c>.
/// </remarks>
public readonly record struct CompositeCorrelationKey :
    IEquatable<CompositeCorrelationKey>,
    ISpanFormattable,
    ISpanParsable<CompositeCorrelationKey>
{
    private const char SeparatorChar = ':';
    private const char EscapeChar = '\\';
    private const int MaxStackUtf8Bytes = 512;

    /// <summary>
    /// Gets the canonical escaped and colon-delimited key string value.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeCorrelationKey"/> struct with the specified key parts.
    /// </summary>
    /// <param name="parts">The key parts to combine.</param>
    /// <exception cref="ArgumentNullException"><paramref name="parts"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parts"/> is empty or contains elements that are <see langword="null"/> or white-space.</exception>
    public CompositeCorrelationKey(params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0)
        {
            throw new ArgumentException("At least one key part must be provided.", nameof(parts));
        }

        var needsEscaping = false;
        var totalLength = parts.Length - 1;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (string.IsNullOrWhiteSpace(part))
            {
                throw new ArgumentException($"Key part at index {i} cannot be null or whitespace.", nameof(parts));
            }

            totalLength += part.Length;
            for (var c = 0; c < part.Length; c++)
            {
                var ch = part[c];
                if (ch is SeparatorChar or EscapeChar)
                {
                    needsEscaping = true;
                    totalLength++;
                }
            }
        }

        if (!needsEscaping)
        {
            Value = parts.Length == 1 ? parts[0] : string.Join(SeparatorChar, parts);
            return;
        }

        Value = string.Create(totalLength, parts, static (span, sourceParts) =>
        {
            var pos = 0;
            for (var i = 0; i < sourceParts.Length; i++)
            {
                if (i > 0)
                {
                    span[pos++] = SeparatorChar;
                }

                var part = sourceParts[i];
                for (var c = 0; c < part.Length; c++)
                {
                    var ch = part[c];
                    if (ch is SeparatorChar or EscapeChar)
                    {
                        span[pos++] = EscapeChar;
                    }

                    span[pos++] = ch;
                }
            }
        });
    }

    private CompositeCorrelationKey(string rawCanonicalValue, bool validatedCanonical)
    {
        _ = validatedCanonical;
        Value = rawCanonicalValue;
    }

    /// <summary>
    /// Creates a new composite correlation key from the specified string parts.
    /// </summary>
    /// <param name="parts">The key parts to combine.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parts"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parts"/> is empty or contains elements that are <see langword="null"/> or white-space.</exception>
    public static CompositeCorrelationKey Create(params string[] parts) => new(parts);

    /// <summary>
    /// Creates a new composite correlation key from two strongly typed parts using invariant formatting.
    /// </summary>
    /// <typeparam name="T1">The type of the first key part.</typeparam>
    /// <typeparam name="T2">The type of the second key part.</typeparam>
    /// <param name="part1">The first key part.</param>
    /// <param name="part2">The second key part.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="part1"/> or <paramref name="part2"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any formatted key part is empty or white-space.</exception>
    public static CompositeCorrelationKey Create<T1, T2>(T1 part1, T2 part2)
        where T1 : notnull
        where T2 : notnull =>
        From(part1, part2);

    /// <summary>
    /// Creates a new composite correlation key from three strongly typed parts using invariant formatting.
    /// </summary>
    /// <typeparam name="T1">The type of the first key part.</typeparam>
    /// <typeparam name="T2">The type of the second key part.</typeparam>
    /// <typeparam name="T3">The type of the third key part.</typeparam>
    /// <param name="part1">The first key part.</param>
    /// <param name="part2">The second key part.</param>
    /// <param name="part3">The third key part.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="part1"/>, <paramref name="part2"/>, or <paramref name="part3"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any formatted key part is empty or white-space.</exception>
    public static CompositeCorrelationKey Create<T1, T2, T3>(T1 part1, T2 part2, T3 part3)
        where T1 : notnull
        where T2 : notnull
        where T3 : notnull =>
        From(part1, part2, part3);

    /// <summary>
    /// Creates a new composite correlation key from four strongly typed parts using invariant formatting.
    /// </summary>
    /// <typeparam name="T1">The type of the first key part.</typeparam>
    /// <typeparam name="T2">The type of the second key part.</typeparam>
    /// <typeparam name="T3">The type of the third key part.</typeparam>
    /// <typeparam name="T4">The type of the fourth key part.</typeparam>
    /// <param name="part1">The first key part.</param>
    /// <param name="part2">The second key part.</param>
    /// <param name="part3">The third key part.</param>
    /// <param name="part4">The fourth key part.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="part1"/>, <paramref name="part2"/>, <paramref name="part3"/>, or <paramref name="part4"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any formatted key part is empty or white-space.</exception>
    [SuppressMessage("Major Code Smell", "S2436:Types and methods should not have too many generic parameters", Justification = "Overload provided for 4 composite key parts")]
    public static CompositeCorrelationKey Create<T1, T2, T3, T4>(T1 part1, T2 part2, T3 part3, T4 part4)
        where T1 : notnull
        where T2 : notnull
        where T3 : notnull
        where T4 : notnull =>
        From(part1, part2, part3, part4);

    /// <summary>
    /// Creates a new composite correlation key from two strongly typed parts using invariant formatting.
    /// </summary>
    /// <typeparam name="T1">The type of the first key part.</typeparam>
    /// <typeparam name="T2">The type of the second key part.</typeparam>
    /// <param name="part1">The first key part.</param>
    /// <param name="part2">The second key part.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="part1"/> or <paramref name="part2"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any formatted key part is empty or white-space.</exception>
    public static CompositeCorrelationKey From<T1, T2>(T1 part1, T2 part2)
        where T1 : notnull
        where T2 : notnull =>
        new(FormatInvariant(part1), FormatInvariant(part2));

    /// <summary>
    /// Creates a new composite correlation key from three strongly typed parts using invariant formatting.
    /// </summary>
    /// <typeparam name="T1">The type of the first key part.</typeparam>
    /// <typeparam name="T2">The type of the second key part.</typeparam>
    /// <typeparam name="T3">The type of the third key part.</typeparam>
    /// <param name="part1">The first key part.</param>
    /// <param name="part2">The second key part.</param>
    /// <param name="part3">The third key part.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="part1"/>, <paramref name="part2"/>, or <paramref name="part3"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any formatted key part is empty or white-space.</exception>
    public static CompositeCorrelationKey From<T1, T2, T3>(T1 part1, T2 part2, T3 part3)
        where T1 : notnull
        where T2 : notnull
        where T3 : notnull =>
        new(FormatInvariant(part1), FormatInvariant(part2), FormatInvariant(part3));

    /// <summary>
    /// Creates a new composite correlation key from four strongly typed parts using invariant formatting.
    /// </summary>
    /// <typeparam name="T1">The type of the first key part.</typeparam>
    /// <typeparam name="T2">The type of the second key part.</typeparam>
    /// <typeparam name="T3">The type of the third key part.</typeparam>
    /// <typeparam name="T4">The type of the fourth key part.</typeparam>
    /// <param name="part1">The first key part.</param>
    /// <param name="part2">The second key part.</param>
    /// <param name="part3">The third key part.</param>
    /// <param name="part4">The fourth key part.</param>
    /// <returns>A new <see cref="CompositeCorrelationKey"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="part1"/>, <paramref name="part2"/>, <paramref name="part3"/>, or <paramref name="part4"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any formatted key part is empty or white-space.</exception>
    [SuppressMessage("Major Code Smell", "S2436:Types and methods should not have too many generic parameters", Justification = "Overload provided for 4 composite key parts")]
    public static CompositeCorrelationKey From<T1, T2, T3, T4>(T1 part1, T2 part2, T3 part3, T4 part4)
        where T1 : notnull
        where T2 : notnull
        where T3 : notnull
        where T4 : notnull =>
        new(FormatInvariant(part1), FormatInvariant(part2), FormatInvariant(part3), FormatInvariant(part4));

    /// <summary>
    /// Converts this composite correlation key into a deterministic, platform-endianness-invariant <see cref="CorrelationId"/>.
    /// </summary>
    /// <returns>A deterministic <see cref="CorrelationId"/> generated via SHA-256 hashing.</returns>
    /// <exception cref="ArgumentNullException">This instance is an uninitialized <see langword="default"/> value.</exception>
    public CorrelationId ToCorrelationId()
    {
        ArgumentNullException.ThrowIfNull(Value, "s");

        Span<byte> hash = stackalloc byte[32];
        var maxBytes = Encoding.UTF8.GetMaxByteCount(Value.Length);
        if (maxBytes <= MaxStackUtf8Bytes)
        {
            Span<byte> utf8Buffer = stackalloc byte[maxBytes];
            var written = Encoding.UTF8.GetBytes(Value.AsSpan(), utf8Buffer);
            SHA256.HashData(utf8Buffer[..written], hash);
        }
        else
        {
            var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
            try
            {
                var written = Encoding.UTF8.GetBytes(Value.AsSpan(), rented);
                SHA256.HashData(rented.AsSpan(0, written), hash);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: false);
            }
        }

        Span<byte> guidBytes = stackalloc byte[16];
        hash[..16].CopyTo(guidBytes);

        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x40);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);

        // Explicit little-endian field decoding guarantees identical GUID text across little-endian and big-endian CPUs.
        var a = BinaryPrimitives.ReadInt32LittleEndian(guidBytes[..4]);
        var b = BinaryPrimitives.ReadInt16LittleEndian(guidBytes.Slice(4, 2));
        var c = BinaryPrimitives.ReadInt16LittleEndian(guidBytes.Slice(6, 2));
        var deterministicGuid = new Guid(
            a,
            b,
            c,
            guidBytes[8],
            guidBytes[9],
            guidBytes[10],
            guidBytes[11],
            guidBytes[12],
            guidBytes[13],
            guidBytes[14],
            guidBytes[15]);

        return CorrelationId.From(deterministicGuid);
    }

    /// <summary>
    /// Parses a canonical composite correlation key string into a <see cref="CompositeCorrelationKey"/>.
    /// </summary>
    /// <param name="s">The canonical escaped key string to parse.</param>
    /// <param name="provider">An optional format provider (unused by canonical key parsing).</param>
    /// <returns>The parsed <see cref="CompositeCorrelationKey"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is not a valid canonical <see cref="CompositeCorrelationKey"/>.</exception>
    public static CompositeCorrelationKey Parse(string s, IFormatProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Parse(s.AsSpan(), provider);
    }

    /// <summary>
    /// Attempts to parse a canonical composite correlation key string into a <see cref="CompositeCorrelationKey"/>.
    /// </summary>
    /// <param name="s">The canonical escaped key string to parse, or <see langword="null"/>.</param>
    /// <param name="provider">An optional format provider (unused by canonical key parsing).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="CompositeCorrelationKey"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was successfully parsed; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out CompositeCorrelationKey result)
    {
        if (s is null)
        {
            result = default;
            return false;
        }

        return TryParse(s.AsSpan(), provider, out result);
    }

    /// <summary>
    /// Parses a canonical composite correlation key character span into a <see cref="CompositeCorrelationKey"/>.
    /// </summary>
    /// <param name="s">The canonical escaped character span to parse.</param>
    /// <param name="provider">An optional format provider (unused by canonical key parsing).</param>
    /// <returns>The parsed <see cref="CompositeCorrelationKey"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="s"/> is not a valid canonical <see cref="CompositeCorrelationKey"/>.</exception>
    public static CompositeCorrelationKey Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        if (TryParse(s, provider, out var result))
        {
            return result;
        }

        throw new ArgumentException("Input span is not a valid canonical CompositeCorrelationKey.", nameof(s));
    }

    /// <summary>
    /// Attempts to parse a canonical composite correlation key character span into a <see cref="CompositeCorrelationKey"/>.
    /// </summary>
    /// <param name="s">The canonical escaped character span to parse.</param>
    /// <param name="provider">An optional format provider (unused by canonical key parsing).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="CompositeCorrelationKey"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was successfully parsed; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out CompositeCorrelationKey result)
    {
        if (s.IsWhiteSpace())
        {
            result = default;
            return false;
        }

        var current = new StringBuilder(s.Length);
        var escaping = false;

        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (escaping)
            {
                if (ch is not (SeparatorChar or EscapeChar))
                {
                    result = default;
                    return false;
                }

                current.Append(ch);
                escaping = false;
            }
            else if (ch == EscapeChar)
            {
                escaping = true;
            }
            else if (ch == SeparatorChar)
            {
                if (string.IsNullOrWhiteSpace(current.ToString()))
                {
                    result = default;
                    return false;
                }

                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        if (escaping || string.IsNullOrWhiteSpace(current.ToString()))
        {
            result = default;
            return false;
        }

        result = new CompositeCorrelationKey(s.ToString(), validatedCanonical: true);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>
    /// Formats this composite correlation key using the specified format and format provider.
    /// </summary>
    /// <param name="format">An optional format specifier (ignored; the canonical key string is returned).</param>
    /// <param name="formatProvider">An optional format provider (ignored).</param>
    /// <returns>The canonical key string, or <see cref="string.Empty"/> when this instance is <see langword="default"/>.</returns>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value ?? string.Empty;

    /// <summary>
    /// Attempts to format this composite correlation key into the provided character span.
    /// </summary>
    /// <param name="destination">The span in which to write the formatted key.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written to <paramref name="destination"/>.</param>
    /// <param name="format">An optional format specifier (ignored).</param>
    /// <param name="provider">An optional format provider (ignored).</param>
    /// <returns><see langword="true"/> if <paramref name="destination"/> was large enough (or this instance is <see langword="default"/>); otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        if (Value is null)
        {
            charsWritten = 0;
            return true;
        }

        if (destination.Length >= Value.Length)
        {
            Value.AsSpan().CopyTo(destination);
            charsWritten = Value.Length;
            return true;
        }

        charsWritten = 0;
        return false;
    }

    private static string FormatInvariant<T>(T value) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is string str)
        {
            return str;
        }

        if (value is IFormattable formattable)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        return value.ToString() ?? string.Empty;
    }
}
