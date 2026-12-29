// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using System.Threading;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents the logical, immutable name and category of a process definition.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe. An uninitialized <see langword="default"/>(<see cref="ProcessType"/>)
/// has a <see langword="null"/> <see cref="Value"/>; <see cref="ToString()"/> returns <see cref="string.Empty"/>
/// and <see cref="TryFormat"/> writes zero characters. Always construct instances via the constructor, <see cref="From"/>,
/// or <c>Parse</c>.
/// </remarks>
public readonly record struct ProcessType : IComparable<ProcessType>, IComparable, ISpanFormattable, ISpanParsable<ProcessType>, IUtf8SpanParsable<ProcessType>
{
    private const int MaxPooledUtf8Length = 128;
    private const int Utf8PoolSlotMask = 255;
    private static readonly Utf8PoolEntry?[] Utf8Pool = new Utf8PoolEntry?[Utf8PoolSlotMask + 1];

    private sealed class Utf8PoolEntry(ulong hash, byte[] utf8Bytes, string value)
    {
        public ulong Hash { get; } = hash;
        public byte[] Utf8Bytes { get; } = utf8Bytes;
        public string Value { get; } = value;
    }
    /// <summary>
    /// Gets the string token representing the process type.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessType"/> struct with the specified logical process type name.
    /// </summary>
    /// <param name="value">The logical process type name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public ProcessType(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    /// <summary>
    /// Creates a <see cref="ProcessType"/> from the specified string value.
    /// </summary>
    /// <param name="value">The logical process type name.</param>
    /// <returns>A new <see cref="ProcessType"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public static ProcessType From(string value) => new(value);

    /// <summary>
    /// Creates a <see cref="ProcessType"/> from the specified string value.
    /// </summary>
    /// <param name="value">The logical process type name.</param>
    /// <returns>A new <see cref="ProcessType"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public static ProcessType FromString(string value) => new(value);

    /// <summary>
    /// Parses a string into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed <see cref="ProcessType"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static ProcessType Parse(string s) => new(s);

    /// <summary>
    /// Parses a string into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <returns>The parsed <see cref="ProcessType"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static ProcessType Parse(string s, IFormatProvider? provider) => new(s);

    /// <summary>
    /// Attempts to parse a string into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="s">The string to parse, or <see langword="null"/>.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessType"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was non-empty and parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? s, IFormatProvider? provider, out ProcessType result)
    {
        if (!string.IsNullOrWhiteSpace(s))
        {
            result = new ProcessType(s);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of characters into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <returns>The parsed <see cref="ProcessType"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static ProcessType Parse(ReadOnlySpan<char> s) => Parse(s, null);

    /// <summary>
    /// Parses a span of characters into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <returns>The parsed <see cref="ProcessType"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static ProcessType Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        if (s.IsWhiteSpace())
        {
            throw new ArgumentException("Span cannot be empty or whitespace.", nameof(s));
        }

        return new ProcessType(s.ToString());
    }

    /// <summary>
    /// Attempts to parse a span of characters into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessType"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was non-empty and parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ProcessType result)
    {
        if (!s.IsWhiteSpace())
        {
            result = new ProcessType(s.ToString());
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <returns>The parsed <see cref="ProcessType"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="utf8Text"/> is empty, white-space, or invalid UTF-8.</exception>
    [OverloadResolutionPriority(-1)]
    public static ProcessType Parse(ReadOnlySpan<byte> utf8Text) => Parse(utf8Text, null);

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <returns>The parsed <see cref="ProcessType"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="utf8Text"/> is empty, white-space, or invalid UTF-8.</exception>
    [OverloadResolutionPriority(-1)]
    public static ProcessType Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider)
    {
        if (TryParse(utf8Text, provider, out var result))
        {
            return result;
        }

        throw new ArgumentException("UTF-8 span cannot be empty, whitespace, or invalid UTF-8.", nameof(utf8Text));
    }

    /// <summary>
    /// Attempts to parse a span of UTF-8 bytes into a <see cref="ProcessType"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessType"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="utf8Text"/> was valid non-empty UTF-8; otherwise, <see langword="false"/>.</returns>
    [OverloadResolutionPriority(-1)]
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ProcessType result)
    {
        if (!IsNullOrWhiteSpaceUtf8(utf8Text) && Utf8.IsValid(utf8Text))
        {
            if (utf8Text.Length <= MaxPooledUtf8Length)
            {
                var hash = ComputeFnv1a64(utf8Text);
                var slot = (int)(hash & Utf8PoolSlotMask);
                var cached = Volatile.Read(ref Utf8Pool[slot]);
                if (cached is not null && cached.Hash == hash && utf8Text.SequenceEqual(cached.Utf8Bytes))
                {
                    result = new ProcessType(cached.Value);
                    return true;
                }

                var decoded = Encoding.UTF8.GetString(utf8Text);
                if (!string.IsNullOrWhiteSpace(decoded))
                {
                    Volatile.Write(ref Utf8Pool[slot], new Utf8PoolEntry(hash, utf8Text.ToArray(), decoded));
                    result = new ProcessType(decoded);
                    return true;
                }
            }
            else
            {
                var decoded = Encoding.UTF8.GetString(utf8Text);
                if (!string.IsNullOrWhiteSpace(decoded))
                {
                    result = new ProcessType(decoded);
                    return true;
                }
            }
        }

        result = default;
        return false;
    }

    private static bool IsNullOrWhiteSpaceUtf8(ReadOnlySpan<byte> utf8Text)
    {
        for (var i = 0; i < utf8Text.Length; i++)
        {
            var b = utf8Text[i];
            if (b is not (byte)' ' and not (byte)'\t' and not (byte)'\r' and not (byte)'\n')
            {
                return false;
            }
        }

        return true;
    }

    private static ulong ComputeFnv1a64(ReadOnlySpan<byte> bytes)
    {
        var hash = 14695981039346656037UL;
        for (var i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= 1099511628211UL;
        }

        return hash;
    }

    /// <summary>
    /// Compares this <see cref="ProcessType"/> with another using case-insensitive ordinal comparison.
    /// </summary>
    /// <param name="other">The other <see cref="ProcessType"/> to compare against.</param>
    /// <returns>A signed integer indicating the relative order of the compared values.</returns>
    public int CompareTo(ProcessType other) =>
        string.Compare(Value, other.Value, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Compares this <see cref="ProcessType"/> with an untyped object using case-insensitive ordinal comparison.
    /// </summary>
    /// <param name="obj">The object to compare against, or <see langword="null"/>.</param>
    /// <returns>A signed integer indicating the relative order of the compared values (<c>1</c> when <paramref name="obj"/> is <see langword="null"/>).</returns>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a <see cref="ProcessType"/>.</exception>
    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        if (obj is ProcessType other) return CompareTo(other);
        throw new ArgumentException("Object must be of type ProcessType", nameof(obj));
    }

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;

    /// <summary>
    /// Formats this <see cref="ProcessType"/> using the specified format and format provider.
    /// </summary>
    /// <param name="format">An optional format specifier (ignored).</param>
    /// <param name="formatProvider">An optional format provider (ignored).</param>
    /// <returns>The underlying type name string, or <see cref="string.Empty"/> when this instance is <see langword="default"/>.</returns>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value ?? string.Empty;

    /// <summary>
    /// Attempts to format this <see cref="ProcessType"/> into the provided character span.
    /// </summary>
    /// <param name="destination">The span in which to write the formatted process type.</param>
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

    /// <summary>
    /// Determines whether one <see cref="ProcessType"/> instance is less than another.
    /// </summary>
    /// <param name="left">The first process type to compare.</param>
    /// <param name="right">The second process type to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <(ProcessType left, ProcessType right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessType"/> instance is less than or equal to another.
    /// </summary>
    /// <param name="left">The first process type to compare.</param>
    /// <param name="right">The second process type to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <=(ProcessType left, ProcessType right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessType"/> instance is greater than another.
    /// </summary>
    /// <param name="left">The first process type to compare.</param>
    /// <param name="right">The second process type to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >(ProcessType left, ProcessType right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessType"/> instance is greater than or equal to another.
    /// </summary>
    /// <param name="left">The first process type to compare.</param>
    /// <param name="right">The second process type to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >=(ProcessType left, ProcessType right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Converts a <see cref="ProcessType"/> to its underlying string representation.
    /// </summary>
    /// <param name="type">The process type to convert.</param>
    /// <returns>The underlying string value of <paramref name="type"/>.</returns>
    public static implicit operator string(ProcessType type) => type.Value;

    /// <summary>
    /// Converts a string explicitly to a <see cref="ProcessType"/> instance.
    /// </summary>
    /// <param name="value">The logical process type name.</param>
    /// <returns>A validated <see cref="ProcessType"/> wrapping <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public static explicit operator ProcessType(string value) => new(value);
}





