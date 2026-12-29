// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents the schema and definition version of a process.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe, representing positive integer versions greater than or equal to <c>1</c>.
/// An uninitialized <see langword="default"/>(<see cref="ProcessVersion"/>) has <see cref="Value"/> equal to <c>0</c>,
/// which is outside the valid domain; always use <see cref="Initial"/>, the constructor, <see cref="From"/>, or <c>Parse</c>.
/// </remarks>
public readonly record struct ProcessVersion : IComparable<ProcessVersion>, IComparable, ISpanFormattable, ISpanParsable<ProcessVersion>, IUtf8SpanParsable<ProcessVersion>
{
    /// <summary>
    /// Gets the integer version value.
    /// </summary>
    public int Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessVersion"/> struct with the specified version number.
    /// </summary>
    /// <param name="value">The version number (must be greater than or equal to 1).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>1</c>.</exception>
    public ProcessVersion(int value)
    {
        if (value < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Process version must be greater than or equal to 1.");
        }

        Value = value;
    }

    /// <summary>
    /// Gets the initial version (<c>1</c>).
    /// </summary>
    public static ProcessVersion Initial => new(1);

    /// <summary>
    /// Creates a <see cref="ProcessVersion"/> from an integer value.
    /// </summary>
    /// <param name="value">The version number (must be greater than or equal to 1).</param>
    /// <returns>A new <see cref="ProcessVersion"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>1</c>.</exception>
    public static ProcessVersion From(int value) => new(value);

    /// <summary>
    /// Creates a <see cref="ProcessVersion"/> from an integer value.
    /// </summary>
    /// <param name="value">The version number (must be greater than or equal to 1).</param>
    /// <returns>A new <see cref="ProcessVersion"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>1</c>.</exception>
    public static ProcessVersion FromInt32(int value) => new(value);

    /// <summary>
    /// Converts this instance to its integer value.
    /// </summary>
    /// <returns>The version integer value.</returns>
    public int ToInt32() => Value;

    /// <summary>
    /// Returns the next incremented version.
    /// </summary>
    /// <returns>A new <see cref="ProcessVersion"/> incremented by one.</returns>
    /// <exception cref="OverflowException">The current version is <see cref="int.MaxValue"/>.</exception>
    public ProcessVersion Next() => new(checked(Value + 1));

    /// <summary>
    /// Parses a string into a <see cref="ProcessVersion"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed <see cref="ProcessVersion"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="int"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>1</c>.</exception>
    public static ProcessVersion Parse(string s) => Parse(s, null);

    /// <summary>
    /// Parses a string into a <see cref="ProcessVersion"/> using an optional format provider.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The parsed <see cref="ProcessVersion"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="int"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>1</c>.</exception>
    public static ProcessVersion Parse(string s, IFormatProvider? provider) =>
        new(int.Parse(s, provider ?? CultureInfo.InvariantCulture));

    /// <summary>
    /// Attempts to parse a string into a <see cref="ProcessVersion"/>.
    /// </summary>
    /// <param name="s">The string to parse, or <see langword="null"/>.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessVersion"/> if parsing succeeded and the value is at least <c>1</c>; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was parsed as an integer greater than or equal to <c>1</c>; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? s, IFormatProvider? provider, out ProcessVersion result)
    {
        if (int.TryParse(s, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var val) && val >= 1)
        {
            result = new ProcessVersion(val);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of characters into a <see cref="ProcessVersion"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <returns>The parsed <see cref="ProcessVersion"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="int"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>1</c>.</exception>
    public static ProcessVersion Parse(ReadOnlySpan<char> s) => Parse(s, null);

    /// <summary>
    /// Parses a span of characters into a <see cref="ProcessVersion"/> using an optional format provider.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The parsed <see cref="ProcessVersion"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="int"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>1</c>.</exception>
    public static ProcessVersion Parse(ReadOnlySpan<char> s, IFormatProvider? provider) =>
        new(int.Parse(s, provider ?? CultureInfo.InvariantCulture));

    /// <summary>
    /// Attempts to parse a span of characters into a <see cref="ProcessVersion"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessVersion"/> if parsing succeeded and the value is at least <c>1</c>; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was parsed as an integer greater than or equal to <c>1</c>; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ProcessVersion result)
    {
        if (int.TryParse(s, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var val) && val >= 1)
        {
            result = new ProcessVersion(val);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="ProcessVersion"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <returns>The parsed <see cref="ProcessVersion"/>.</returns>
    /// <exception cref="FormatException"><paramref name="utf8Text"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="utf8Text"/> represents a number outside the <see cref="int"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>1</c>.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static ProcessVersion Parse(ReadOnlySpan<byte> utf8Text) => Parse(utf8Text, null);

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="ProcessVersion"/> using an optional format provider.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The parsed <see cref="ProcessVersion"/>.</returns>
    /// <exception cref="FormatException"><paramref name="utf8Text"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="utf8Text"/> represents a number outside the <see cref="int"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>1</c>.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static ProcessVersion Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) =>
        new(int.Parse(utf8Text, provider ?? CultureInfo.InvariantCulture));

    /// <summary>
    /// Attempts to parse a span of UTF-8 bytes into a <see cref="ProcessVersion"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="ProcessVersion"/> if parsing succeeded and the value is at least <c>1</c>; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="utf8Text"/> was parsed as an integer greater than or equal to <c>1</c>; otherwise, <see langword="false"/>.</returns>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ProcessVersion result)
    {
        if (int.TryParse(utf8Text, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var val) && val >= 1)
        {
            result = new ProcessVersion(val);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Compares this <see cref="ProcessVersion"/> with another numerically.
    /// </summary>
    /// <param name="other">The other <see cref="ProcessVersion"/> to compare against.</param>
    /// <returns>A signed integer indicating the relative order of the compared versions.</returns>
    public int CompareTo(ProcessVersion other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Compares this <see cref="ProcessVersion"/> with an untyped object.
    /// </summary>
    /// <param name="obj">The object to compare against, or <see langword="null"/>.</param>
    /// <returns>A signed integer indicating the relative order of the compared values (<c>1</c> when <paramref name="obj"/> is <see langword="null"/>).</returns>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a <see cref="ProcessVersion"/>.</exception>
    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        if (obj is ProcessVersion other) return CompareTo(other);
        throw new ArgumentException("Object must be of type ProcessVersion", nameof(obj));
    }

    /// <inheritdoc />
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats this <see cref="ProcessVersion"/> using the specified numeric format specifier and format provider.
    /// </summary>
    /// <param name="format">A standard or custom numeric format string, or <see langword="null"/> for the default format.</param>
    /// <param name="formatProvider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The formatted string representation of <see cref="Value"/>.</returns>
    /// <exception cref="FormatException"><paramref name="format"/> is not a valid numeric format string.</exception>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        Value.ToString(format, formatProvider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Attempts to format this <see cref="ProcessVersion"/> into the provided character span.
    /// </summary>
    /// <param name="destination">The span in which to write the formatted version number.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written to <paramref name="destination"/>.</param>
    /// <param name="format">A standard or custom numeric format span, or an empty span for the default format.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns><see langword="true"/> if the formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(destination, out charsWritten, format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Determines whether one <see cref="ProcessVersion"/> instance is less than another.
    /// </summary>
    /// <param name="left">The first process version to compare.</param>
    /// <param name="right">The second process version to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <(ProcessVersion left, ProcessVersion right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessVersion"/> instance is less than or equal to another.
    /// </summary>
    /// <param name="left">The first process version to compare.</param>
    /// <param name="right">The second process version to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <=(ProcessVersion left, ProcessVersion right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessVersion"/> instance is greater than another.
    /// </summary>
    /// <param name="left">The first process version to compare.</param>
    /// <param name="right">The second process version to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >(ProcessVersion left, ProcessVersion right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether one <see cref="ProcessVersion"/> instance is greater than or equal to another.
    /// </summary>
    /// <param name="left">The first process version to compare.</param>
    /// <param name="right">The second process version to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >=(ProcessVersion left, ProcessVersion right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Converts a <see cref="ProcessVersion"/> to its integer value.
    /// </summary>
    /// <param name="version">The process version to convert.</param>
    /// <returns>The underlying integer value of <paramref name="version"/>.</returns>
    public static implicit operator int(ProcessVersion version) => version.Value;

    /// <summary>
    /// Converts an integer explicitly to a <see cref="ProcessVersion"/> instance.
    /// </summary>
    /// <param name="value">The version number.</param>
    /// <returns>A validated <see cref="ProcessVersion"/> wrapping <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>1</c>.</exception>
    public static explicit operator ProcessVersion(int value) => new(value);
}





