// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using System.Text;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents a strongly typed identifier for the overarching business transaction or conversation thread.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe. An uninitialized <see langword="default"/>(<see cref="CorrelationId"/>)
/// has a <see langword="null"/> <see cref="Value"/>; <see cref="ToString()"/> returns <see cref="string.Empty"/>
/// and <see cref="TryFormat"/> writes zero characters. Always construct instances via the constructor, <see cref="NewId"/>,
/// <see cref="From(string)"/>, <see cref="From(Guid)"/>, or <c>Parse</c>.
/// </remarks>
public readonly record struct CorrelationId : IComparable<CorrelationId>, IComparable, ISpanFormattable, ISpanParsable<CorrelationId>, IUtf8SpanParsable<CorrelationId>
{
    /// <summary>
    /// Gets the string value of the correlation identifier.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CorrelationId"/> struct with the specified string value.
    /// </summary>
    /// <param name="value">The correlation identifier string.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public CorrelationId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    /// <summary>
    /// Creates a new <see cref="CorrelationId"/> from a time-ordered UUIDv7.
    /// </summary>
    /// <returns>A new <see cref="CorrelationId"/> instance.</returns>
    public static CorrelationId NewId() => new(Guid.CreateVersion7().ToString());

    /// <summary>
    /// Creates a <see cref="CorrelationId"/> from the specified string.
    /// </summary>
    /// <param name="value">The correlation identifier string.</param>
    /// <returns>A new <see cref="CorrelationId"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public static CorrelationId From(string value) => new(value);

    /// <summary>
    /// Creates a <see cref="CorrelationId"/> from the specified <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">The unique identifier GUID.</param>
    /// <returns>A new <see cref="CorrelationId"/> instance.</returns>
    public static CorrelationId From(Guid value) => new(value.ToString());

    /// <summary>
    /// Creates a <see cref="CorrelationId"/> from the specified string.
    /// </summary>
    /// <param name="value">The correlation identifier string.</param>
    /// <returns>A new <see cref="CorrelationId"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public static CorrelationId FromString(string value) => new(value);

    /// <summary>
    /// Creates a <see cref="CorrelationId"/> from the specified <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">The unique identifier GUID.</param>
    /// <returns>A new <see cref="CorrelationId"/> instance.</returns>
    public static CorrelationId FromGuid(Guid value) => new(value.ToString());

    /// <summary>
    /// Parses a string into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed <see cref="CorrelationId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static CorrelationId Parse(string s) => new(s);

    /// <summary>
    /// Parses a string into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <returns>The parsed <see cref="CorrelationId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static CorrelationId Parse(string s, IFormatProvider? provider) => new(s);

    /// <summary>
    /// Attempts to parse a string into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="s">The string to parse, or <see langword="null"/>.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="CorrelationId"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was non-empty and parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? s, IFormatProvider? provider, out CorrelationId result)
    {
        if (!string.IsNullOrWhiteSpace(s))
        {
            result = new CorrelationId(s);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of characters into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <returns>The parsed <see cref="CorrelationId"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static CorrelationId Parse(ReadOnlySpan<char> s) => Parse(s, null);

    /// <summary>
    /// Parses a span of characters into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <returns>The parsed <see cref="CorrelationId"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    public static CorrelationId Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        if (s.IsWhiteSpace())
        {
            throw new ArgumentException("Span cannot be empty or whitespace.", nameof(s));
        }

        return new CorrelationId(s.ToString());
    }

    /// <summary>
    /// Attempts to parse a span of characters into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="CorrelationId"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was non-empty and parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out CorrelationId result)
    {
        if (!s.IsWhiteSpace())
        {
            result = new CorrelationId(s.ToString());
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <returns>The parsed <see cref="CorrelationId"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="utf8Text"/> is empty, white-space, or invalid UTF-8.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static CorrelationId Parse(ReadOnlySpan<byte> utf8Text) => Parse(utf8Text, null);

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <returns>The parsed <see cref="CorrelationId"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="utf8Text"/> is empty, white-space, or invalid UTF-8.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static CorrelationId Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider)
    {
        if (TryParse(utf8Text, provider, out var result))
        {
            return result;
        }

        throw new ArgumentException("UTF-8 span cannot be empty or whitespace.", nameof(utf8Text));
    }

    /// <summary>
    /// Attempts to parse a span of UTF-8 bytes into a <see cref="CorrelationId"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (unused).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="CorrelationId"/> if parsing succeeded; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="utf8Text"/> was valid non-empty UTF-8; otherwise, <see langword="false"/>.</returns>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out CorrelationId result)
    {
        if (!IsNullOrWhiteSpaceUtf8(utf8Text) && System.Text.Unicode.Utf8.IsValid(utf8Text))
        {
            var str = Encoding.UTF8.GetString(utf8Text);
            if (!string.IsNullOrWhiteSpace(str))
            {
                result = new CorrelationId(str);
                return true;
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

    /// <summary>
    /// Compares this <see cref="CorrelationId"/> with another using case-insensitive ordinal comparison.
    /// </summary>
    /// <param name="other">The other <see cref="CorrelationId"/> to compare against.</param>
    /// <returns>A signed integer indicating the relative order of the compared values.</returns>
    public int CompareTo(CorrelationId other) =>
        string.Compare(Value, other.Value, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Compares this <see cref="CorrelationId"/> with an untyped object using case-insensitive ordinal comparison.
    /// </summary>
    /// <param name="obj">The object to compare against, or <see langword="null"/>.</param>
    /// <returns>A signed integer indicating the relative order of the compared values (<c>1</c> when <paramref name="obj"/> is <see langword="null"/>).</returns>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a <see cref="CorrelationId"/>.</exception>
    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        if (obj is CorrelationId other) return CompareTo(other);
        throw new ArgumentException("Object must be of type CorrelationId", nameof(obj));
    }

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;

    /// <summary>
    /// Formats this <see cref="CorrelationId"/> using the specified format and format provider.
    /// </summary>
    /// <param name="format">An optional format specifier (ignored).</param>
    /// <param name="formatProvider">An optional format provider (ignored).</param>
    /// <returns>The underlying identifier string, or <see cref="string.Empty"/> when this instance is <see langword="default"/>.</returns>
    public string ToString(string? format, IFormatProvider? formatProvider) => Value ?? string.Empty;

    /// <summary>
    /// Attempts to format this <see cref="CorrelationId"/> into the provided character span.
    /// </summary>
    /// <param name="destination">The span in which to write the formatted identifier.</param>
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
    /// Determines whether one <see cref="CorrelationId"/> instance is less than another.
    /// </summary>
    /// <param name="left">The first correlation identifier to compare.</param>
    /// <param name="right">The second correlation identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <(CorrelationId left, CorrelationId right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether one <see cref="CorrelationId"/> instance is less than or equal to another.
    /// </summary>
    /// <param name="left">The first correlation identifier to compare.</param>
    /// <param name="right">The second correlation identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <=(CorrelationId left, CorrelationId right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether one <see cref="CorrelationId"/> instance is greater than another.
    /// </summary>
    /// <param name="left">The first correlation identifier to compare.</param>
    /// <param name="right">The second correlation identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >(CorrelationId left, CorrelationId right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether one <see cref="CorrelationId"/> instance is greater than or equal to another.
    /// </summary>
    /// <param name="left">The first correlation identifier to compare.</param>
    /// <param name="right">The second correlation identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >=(CorrelationId left, CorrelationId right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Converts a <see cref="CorrelationId"/> to its underlying string representation.
    /// </summary>
    /// <param name="id">The correlation identifier to convert.</param>
    /// <returns>The underlying string value of <paramref name="id"/>.</returns>
    public static implicit operator string(CorrelationId id) => id.Value;

    /// <summary>
    /// Converts a string explicitly to a <see cref="CorrelationId"/> instance.
    /// </summary>
    /// <param name="value">The correlation identifier string.</param>
    /// <returns>A validated <see cref="CorrelationId"/> wrapping <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public static explicit operator CorrelationId(string value) => new(value);
}





