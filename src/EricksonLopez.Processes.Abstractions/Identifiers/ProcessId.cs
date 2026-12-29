// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents a strongly typed, immutable identifier for a process instance.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe. An uninitialized <see langword="default"/>(<see cref="ProcessId"/>)
/// is equivalent to <see cref="Empty"/> (<see cref="Guid.Empty"/>). Use <see cref="NewId"/> or <see cref="From"/>
/// for live process instances.
/// </remarks>
public readonly record struct ProcessId : IComparable<ProcessId>, IComparable, ISpanFormattable, ISpanParsable<ProcessId>, IUtf8SpanParsable<ProcessId>
{
    /// <summary>
    /// Gets the underlying <see cref="Guid"/> value.
    /// </summary>
    public Guid Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessId"/> struct with the specified <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">The underlying unique identifier.</param>
    public ProcessId(Guid value)
    {
        Value = value;
    }

    /// <summary>
    /// Gets an empty <see cref="ProcessId"/>.
    /// </summary>
    public static ProcessId Empty => new(Guid.Empty);

    /// <summary>
    /// Creates a new <see cref="ProcessId"/> from a time-ordered UUIDv7.
    /// </summary>
    /// <returns>A new unique <see cref="ProcessId"/>.</returns>
    public static ProcessId NewId() => new(Guid.CreateVersion7());

    /// <summary>
    /// Creates a <see cref="ProcessId"/> from an existing <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">The underlying unique identifier GUID.</param>
    /// <returns>A new <see cref="ProcessId"/> instance.</returns>
    public static ProcessId From(Guid value) => new(value);

    /// <summary>
    /// Creates a <see cref="ProcessId"/> from an existing <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">The underlying unique identifier GUID.</param>
    /// <returns>A new <see cref="ProcessId"/> instance.</returns>
    public static ProcessId FromGuid(Guid value) => new(value);

    /// <summary>
    /// Converts this instance to its underlying <see cref="Guid"/> value.
    /// </summary>
    /// <returns>The underlying <see cref="Guid"/> value.</returns>
    public Guid ToGuid() => Value;

    /// <summary>
    /// Parses a string into a <see cref="ProcessId"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed <see cref="ProcessId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid <see cref="Guid"/> representation.</exception>
    public static ProcessId Parse(string s) => Parse(s, null);

    /// <summary>
    /// Parses a string into a <see cref="ProcessId"/> using an optional format provider.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider passed to <see cref="Guid.Parse(string, IFormatProvider?)"/>.</param>
    /// <returns>The parsed <see cref="ProcessId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="s"/> is empty or consists only of white-space characters.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid <see cref="Guid"/> representation.</exception>
    public static ProcessId Parse(string s, IFormatProvider? provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(s);
        return new ProcessId(Guid.Parse(s, provider));
    }

    /// <summary>
    /// Attempts to parse a string into a <see cref="ProcessId"/>.
    /// </summary>
    /// <param name="s">The string to parse, or <see langword="null"/>.</param>
    /// <param name="provider">An optional format provider passed to <see cref="Guid.TryParse(string?, IFormatProvider?, out Guid)"/>.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessId"/> if parsing succeeded; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was successfully parsed as a <see cref="Guid"/>; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? s, IFormatProvider? provider, out ProcessId result)
    {
        if (s is not null && Guid.TryParse(s, provider, out var parsedGuid))
        {
            result = new ProcessId(parsedGuid);
            return true;
        }

        result = Empty;
        return false;
    }

    /// <summary>
    /// Parses a span of characters into a <see cref="ProcessId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <returns>The parsed <see cref="ProcessId"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid <see cref="Guid"/> representation.</exception>
    public static ProcessId Parse(ReadOnlySpan<char> s) => Parse(s, null);

    /// <summary>
    /// Parses a span of characters into a <see cref="ProcessId"/> using an optional format provider.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider passed to <see cref="Guid.Parse(ReadOnlySpan{char}, IFormatProvider?)"/>.</param>
    /// <returns>The parsed <see cref="ProcessId"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid <see cref="Guid"/> representation.</exception>
    public static ProcessId Parse(ReadOnlySpan<char> s, IFormatProvider? provider) =>
        new(Guid.Parse(s, provider));

    /// <summary>
    /// Attempts to parse a span of characters into a <see cref="ProcessId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider passed to <see cref="Guid.TryParse(ReadOnlySpan{char}, IFormatProvider?, out Guid)"/>.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessId"/> if parsing succeeded; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was successfully parsed as a <see cref="Guid"/>; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ProcessId result)
    {
        if (Guid.TryParse(s, provider, out var parsedGuid))
        {
            result = new ProcessId(parsedGuid);
            return true;
        }

        result = Empty;
        return false;
    }

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="ProcessId"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <returns>The parsed <see cref="ProcessId"/>.</returns>
    /// <exception cref="FormatException"><paramref name="utf8Text"/> is not a valid UTF-8 <see cref="Guid"/> representation.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static ProcessId Parse(ReadOnlySpan<byte> utf8Text) => Parse(utf8Text, null);

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="ProcessId"/> using an optional format provider.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider passed to <see cref="Guid.Parse(ReadOnlySpan{byte}, IFormatProvider?)"/>.</param>
    /// <returns>The parsed <see cref="ProcessId"/>.</returns>
    /// <exception cref="FormatException"><paramref name="utf8Text"/> is not a valid UTF-8 <see cref="Guid"/> representation.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static ProcessId Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) =>
        new(Guid.Parse(utf8Text, provider));

    /// <summary>
    /// Attempts to parse a span of UTF-8 bytes into a <see cref="ProcessId"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider passed to <see cref="Guid.TryParse(ReadOnlySpan{byte}, IFormatProvider?, out Guid)"/>.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessId"/> if parsing succeeded; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="utf8Text"/> was successfully parsed as a <see cref="Guid"/>; otherwise, <see langword="false"/>.</returns>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ProcessId result)
    {
        if (Guid.TryParse(utf8Text, provider, out var parsedGuid))
        {
            result = new ProcessId(parsedGuid);
            return true;
        }

        result = Empty;
        return false;
    }

    /// <summary>
    /// Compares this <see cref="ProcessId"/> with another by comparing their underlying <see cref="Guid"/> values.
    /// </summary>
    /// <param name="other">The other <see cref="ProcessId"/> to compare against.</param>
    /// <returns>A signed integer indicating the relative order of the compared values.</returns>
    public int CompareTo(ProcessId other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Compares this <see cref="ProcessId"/> with an untyped object.
    /// </summary>
    /// <param name="obj">The object to compare against, or <see langword="null"/>.</param>
    /// <returns>A signed integer indicating the relative order of the compared values (<c>1</c> when <paramref name="obj"/> is <see langword="null"/>).</returns>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a <see cref="ProcessId"/>.</exception>
    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        if (obj is ProcessId other) return CompareTo(other);
        throw new ArgumentException("Object must be of type ProcessId", nameof(obj));
    }

    /// <inheritdoc />
    public override string ToString() => Value.ToString();

    /// <summary>
    /// Formats this <see cref="ProcessId"/> using the specified <see cref="Guid"/> format specifier and format provider.
    /// </summary>
    /// <param name="format">A standard <see cref="Guid"/> format specifier, or <see langword="null"/> for the default format.</param>
    /// <param name="formatProvider">An optional format provider.</param>
    /// <returns>The formatted string representation of the underlying <see cref="Guid"/>.</returns>
    /// <exception cref="FormatException"><paramref name="format"/> is not a valid <see cref="Guid"/> format specifier.</exception>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        Value.ToString(format, formatProvider);

    /// <summary>
    /// Attempts to format this <see cref="ProcessId"/> into the provided character span.
    /// </summary>
    /// <param name="destination">The span in which to write the formatted <see cref="Guid"/>.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written to <paramref name="destination"/>.</param>
    /// <param name="format">A standard <see cref="Guid"/> format specifier, or an empty span for the default format.</param>
    /// <param name="provider">An optional format provider (unused by <see cref="Guid.TryFormat(Span{char}, out int, ReadOnlySpan{char})"/>).</param>
    /// <returns><see langword="true"/> if the formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(destination, out charsWritten, format);

    /// <summary>
    /// Determines whether one <see cref="ProcessId"/> instance is less than another.
    /// </summary>
    /// <param name="left">The first process identifier to compare.</param>
    /// <param name="right">The second process identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <(ProcessId left, ProcessId right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessId"/> instance is less than or equal to another.
    /// </summary>
    /// <param name="left">The first process identifier to compare.</param>
    /// <param name="right">The second process identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <=(ProcessId left, ProcessId right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessId"/> instance is greater than another.
    /// </summary>
    /// <param name="left">The first process identifier to compare.</param>
    /// <param name="right">The second process identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >(ProcessId left, ProcessId right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessId"/> instance is greater than or equal to another.
    /// </summary>
    /// <param name="left">The first process identifier to compare.</param>
    /// <param name="right">The second process identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >=(ProcessId left, ProcessId right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Converts a <see cref="ProcessId"/> to its underlying <see cref="Guid"/> value.
    /// </summary>
    /// <param name="id">The process identifier to convert.</param>
    /// <returns>The underlying <see cref="Guid"/> value of <paramref name="id"/>.</returns>
    public static implicit operator Guid(ProcessId id) => id.Value;

    /// <summary>
    /// Converts a <see cref="Guid"/> explicitly to a <see cref="ProcessId"/> instance.
    /// </summary>
    /// <param name="value">The unique identifier GUID.</param>
    /// <returns>A <see cref="ProcessId"/> wrapping <paramref name="value"/>.</returns>
    public static explicit operator ProcessId(Guid value) => new(value);
}





