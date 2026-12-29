// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;

namespace EricksonLopez.Processes.Abstractions;

/// <summary>
/// Represents a monotonically increasing revision token for optimistic concurrency control in state persistence.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe, representing non-negative integer revisions.
/// An uninitialized <see langword="default"/>(<see cref="Revision"/>) has <see cref="Value"/> equal to <c>0</c>,
/// which is equivalent to <see cref="None"/>.
/// </remarks>
public readonly record struct Revision : IComparable<Revision>, IComparable, ISpanFormattable, ISpanParsable<Revision>, IUtf8SpanParsable<Revision>
{
    /// <summary>
    /// Gets the long revision value.
    /// </summary>
    public long Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="Revision"/> struct with the specified revision value.
    /// </summary>
    /// <param name="value">The revision value (must be greater than or equal to 0).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>0</c>.</exception>
    public Revision(long value)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Revision must be greater than or equal to 0.");
        }

        Value = value;
    }

    /// <summary>
    /// Gets the zero uncommitted revision (<c>0</c>).
    /// </summary>
    public static Revision None => new(0);

    /// <summary>
    /// Gets the initial committed revision (<c>1</c>).
    /// </summary>
    public static Revision Initial => new(1);

    /// <summary>
    /// Creates a <see cref="Revision"/> from a long integer value.
    /// </summary>
    /// <param name="value">The revision value (must be greater than or equal to 0).</param>
    /// <returns>A new <see cref="Revision"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>0</c>.</exception>
    public static Revision From(long value) => new(value);

    /// <summary>
    /// Creates a <see cref="Revision"/> from a long integer value.
    /// </summary>
    /// <param name="value">The revision value (must be greater than or equal to 0).</param>
    /// <returns>A new <see cref="Revision"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>0</c>.</exception>
    public static Revision FromInt64(long value) => new(value);

    /// <summary>
    /// Converts this instance to its long integer value.
    /// </summary>
    /// <returns>The revision long integer value.</returns>
    public long ToInt64() => Value;

    /// <summary>
    /// Returns the next incremented revision.
    /// </summary>
    /// <returns>A new <see cref="Revision"/> incremented by one.</returns>
    /// <exception cref="OverflowException">The current revision is <see cref="long.MaxValue"/>.</exception>
    public Revision Next() => new(checked(Value + 1));

    /// <summary>
    /// Parses a string into a <see cref="Revision"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed <see cref="Revision"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="long"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>0</c>.</exception>
    public static Revision Parse(string s) => Parse(s, null);

    /// <summary>
    /// Parses a string into a <see cref="Revision"/> using an optional format provider.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The parsed <see cref="Revision"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="long"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>0</c>.</exception>
    public static Revision Parse(string s, IFormatProvider? provider) =>
        new(long.Parse(s, provider ?? CultureInfo.InvariantCulture));

    /// <summary>
    /// Attempts to parse a string into a <see cref="Revision"/>.
    /// </summary>
    /// <param name="s">The string to parse, or <see langword="null"/>.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="Revision"/> if parsing succeeded and the value is non-negative; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was parsed as a non-negative integer; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? s, IFormatProvider? provider, out Revision result)
    {
        if (long.TryParse(s, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var val) && val >= 0)
        {
            result = new Revision(val);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of characters into a <see cref="Revision"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <returns>The parsed <see cref="Revision"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="long"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>0</c>.</exception>
    public static Revision Parse(ReadOnlySpan<char> s) => Parse(s, null);

    /// <summary>
    /// Parses a span of characters into a <see cref="Revision"/> using an optional format provider.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The parsed <see cref="Revision"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="s"/> represents a number outside the <see cref="long"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>0</c>.</exception>
    public static Revision Parse(ReadOnlySpan<char> s, IFormatProvider? provider) =>
        new(long.Parse(s, provider ?? CultureInfo.InvariantCulture));

    /// <summary>
    /// Attempts to parse a span of characters into a <see cref="Revision"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="Revision"/> if parsing succeeded and the value is non-negative; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was parsed as a non-negative integer; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Revision result)
    {
        if (long.TryParse(s, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var val) && val >= 0)
        {
            result = new Revision(val);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="Revision"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <returns>The parsed <see cref="Revision"/>.</returns>
    /// <exception cref="FormatException"><paramref name="utf8Text"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="utf8Text"/> represents a number outside the <see cref="long"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>0</c>.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static Revision Parse(ReadOnlySpan<byte> utf8Text) => Parse(utf8Text, null);

    /// <summary>
    /// Parses a span of UTF-8 bytes into a <see cref="Revision"/> using an optional format provider.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The parsed <see cref="Revision"/>.</returns>
    /// <exception cref="FormatException"><paramref name="utf8Text"/> is not in a valid integer format.</exception>
    /// <exception cref="OverflowException"><paramref name="utf8Text"/> represents a number outside the <see cref="long"/> range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parsed integer is less than <c>0</c>.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static Revision Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) =>
        new(long.Parse(utf8Text, provider ?? CultureInfo.InvariantCulture));

    /// <summary>
    /// Attempts to parse a span of UTF-8 bytes into a <see cref="Revision"/>.
    /// </summary>
    /// <param name="utf8Text">The span of UTF-8 bytes to parse.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="Revision"/> if parsing succeeded and the value is non-negative; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if <paramref name="utf8Text"/> was parsed as a non-negative integer; otherwise, <see langword="false"/>.</returns>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Revision result)
    {
        if (long.TryParse(utf8Text, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var val) && val >= 0)
        {
            result = new Revision(val);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Compares this <see cref="Revision"/> with another numerically.
    /// </summary>
    /// <param name="other">The other <see cref="Revision"/> to compare against.</param>
    /// <returns>A signed integer indicating the relative order of the compared revisions.</returns>
    public int CompareTo(Revision other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Compares this <see cref="Revision"/> with an untyped object.
    /// </summary>
    /// <param name="obj">The object to compare against, or <see langword="null"/>.</param>
    /// <returns>A signed integer indicating the relative order of the compared values (<c>1</c> when <paramref name="obj"/> is <see langword="null"/>).</returns>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a <see cref="Revision"/>.</exception>
    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        if (obj is Revision other) return CompareTo(other);
        throw new ArgumentException("Object must be of type Revision", nameof(obj));
    }

    /// <inheritdoc />
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats this <see cref="Revision"/> using the specified numeric format specifier and format provider.
    /// </summary>
    /// <param name="format">A standard or custom numeric format string, or <see langword="null"/> for the default format.</param>
    /// <param name="formatProvider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns>The formatted string representation of <see cref="Value"/>.</returns>
    /// <exception cref="FormatException"><paramref name="format"/> is not a valid numeric format string.</exception>
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        Value.ToString(format, formatProvider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Attempts to format this <see cref="Revision"/> into the provided character span.
    /// </summary>
    /// <param name="destination">The span in which to write the formatted revision number.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written to <paramref name="destination"/>.</param>
    /// <param name="format">A standard or custom numeric format span, or an empty span for the default format.</param>
    /// <param name="provider">An optional format provider (defaults to <see cref="CultureInfo.InvariantCulture"/> when <see langword="null"/>).</param>
    /// <returns><see langword="true"/> if the formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(destination, out charsWritten, format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Determines whether one <see cref="Revision"/> instance is less than another.
    /// </summary>
    /// <param name="left">The first revision to compare.</param>
    /// <param name="right">The second revision to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <(Revision left, Revision right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether one <see cref="Revision"/> instance is less than or equal to another.
    /// </summary>
    /// <param name="left">The first revision to compare.</param>
    /// <param name="right">The second revision to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <=(Revision left, Revision right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether one <see cref="Revision"/> instance is greater than another.
    /// </summary>
    /// <param name="left">The first revision to compare.</param>
    /// <param name="right">The second revision to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >(Revision left, Revision right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether one <see cref="Revision"/> instance is greater than or equal to another.
    /// </summary>
    /// <param name="left">The first revision to compare.</param>
    /// <param name="right">The second revision to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >=(Revision left, Revision right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Converts a <see cref="Revision"/> to its long integer value.
    /// </summary>
    /// <param name="revision">The revision to convert.</param>
    /// <returns>The underlying <see cref="long"/> value of <paramref name="revision"/>.</returns>
    public static implicit operator long(Revision revision) => revision.Value;

    /// <summary>
    /// Converts a long integer explicitly to a <see cref="Revision"/> instance.
    /// </summary>
    /// <param name="value">The revision value.</param>
    /// <returns>A validated <see cref="Revision"/> wrapping <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>0</c>.</exception>
    public static explicit operator Revision(long value) => new(value);
}





