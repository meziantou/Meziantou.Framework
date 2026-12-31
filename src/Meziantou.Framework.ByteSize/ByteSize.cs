using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Unicode;

namespace Meziantou.Framework;

/// <summary>Represents a byte size value that can be formatted, parsed, and compared. Supports both decimal (kB, MB, GB) and binary (kiB, MiB, GiB) units.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.ByteSize.Tests/ByteSizeTests.cs" ref:region="ByteSize_Example" ref:dedent="true">
/// // Create an instance
/// var size = new ByteSize(1024);
/// var size2 = ByteSize.FromKiloBytes(10);
/// var size3 = ByteSize.Parse("10MB", CultureInfo.InvariantCulture);
/// Assert.Equal(10_000, size2.Value);
/// Assert.Equal(10_000_000, size3.Value);
///
/// // Format with automatic unit selection
/// Assert.Equal("1.024kB", size.ToString(CultureInfo.InvariantCulture)); // decimal units
/// Assert.Equal("1kiB", size.ToString("gi", CultureInfo.InvariantCulture)); // binary units
///
/// // Format with specific unit
/// Assert.Equal("0.001024MB", size.ToString("MB", CultureInfo.InvariantCulture));
///
/// // Perform arithmetic operations
/// var total = ByteSize.FromKiloBytes(1) + ByteSize.FromKiloBytes(2);
/// Assert.Equal("3kB", total.ToString(CultureInfo.InvariantCulture));
/// </code>
/// </example>
[StructLayout(LayoutKind.Auto)]
public readonly partial struct ByteSize : IEquatable<ByteSize>, IComparable, IComparable<ByteSize>, IFormattable, ISpanFormattable, ISpanParsable<ByteSize>, IUtf8SpanFormattable, IUtf8SpanParsable<ByteSize>
{
    // 'F' followed by the 10 digits of int.MaxValue
    private const int MaxNumberFormatLength = 11;

    /// <summary>Initializes a new instance of the <see cref="ByteSize"/> struct with the specified byte value.</summary>
    /// <param name="length">The size in bytes.</param>
    public ByteSize(long length)
    {
        Value = length;
    }

    /// <summary>Gets the size in bytes.</summary>
    public long Value { get; }

    /// <summary>Gets a <see cref="ByteSize"/> instance representing zero bytes.</summary>
    public static ByteSize Zero => new(0L);

    /// <summary>Gets a <see cref="ByteSize"/> instance representing the maximum possible byte value.</summary>
    public static ByteSize MaxValue => new(long.MaxValue);

    /// <summary>Gets a <see cref="ByteSize"/> instance representing the minimum possible byte value.</summary>
    public static ByteSize MinValue => new(long.MinValue);

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is ByteSize byteSize && Equals(byteSize);

    public bool Equals(ByteSize other) => Value == other.Value;

    public override int GetHashCode() => Value.GetHashCode();

    public int CompareTo(ByteSize other) => Value.CompareTo(other.Value);

    public int CompareTo(object? obj)
    {
        if (obj is null)
            return 1;

        if (obj is not ByteSize byteSize)
            throw new ArgumentException($"Object must be of type {nameof(ByteSize)}", nameof(obj));

        return CompareTo(byteSize);
    }

    public override string ToString() => ToString(format: null, formatProvider: null);

    public string ToString(ByteSizeUnit unit) => ToString(unit, formatProvider: null);

    public string ToString(ByteSizeUnit unit, IFormatProvider? formatProvider) => FormatToString(unit, numberFormat: default, formatProvider);

    public string ToString(IFormatProvider? formatProvider)
    {
        return ToString(format: null, formatProvider);
    }

    /// <summary>Convert value to string</summary>
    /// <param name="format">
    /// Allowed formats:
    /// <list type="bullet">
    ///     <item><c>G</c>: Find the best unit (B, kB, MB, GB, etc.), and use G format for the value</item>
    ///     <item><c>G2</c>: Find the best unit (B, kB, MB, GB, etc.), and use F2 format for the value</item>
    ///     <item><c>Gi</c>: Find the best unit (B, kiB, MiB, GiB, etc.), and use G format for the value</item>
    ///     <item><c>Gi2</c>: Find the best unit (B, kiB, MiB, GiB, etc.), and use F2 format for the value</item>
    ///     <item><c>F</c>, <c>F2</c>, <c>Fi</c>, <c>Fi2</c>: Synonyms of <c>G</c>, <c>G2</c>, <c>Gi</c>, <c>Gi2</c></item>
    ///     <item>
    ///         <c>B</c>, <c>kB</c>, <c>kiB</c>, <c>MB</c>, <c>MiB</c>, <c>GB</c>, <c>GiB</c>, <c>TB</c>, <c>TiB</c>, <c>PB</c>, <c>PiB</c>, <c>EB</c>, <c>EiB</c>:
    ///         Use the provided unit, and use G format for the value. If a number is provided (e.g. <c>kB3</c>), it use Fn (e.g. F3) format to convert the value to string.
    ///     </item>
    /// </list>
    /// </param>
    /// <exception cref="FormatException">The provided format is not valid</exception>
    public string ToString(string? format)
    {
        return ToString(format, formatProvider: null);
    }

    /// <summary>Convert value to string</summary>
    /// <param name="format">
    /// Allowed formats:
    /// <list type="bullet">
    ///     <item><c>G</c>: Find the best unit (B, kB, MB, GB, etc.), and use G format for the value</item>
    ///     <item><c>G2</c>: Find the best unit (B, kB, MB, GB, etc.), and use F2 format for the value</item>
    ///     <item><c>Gi</c>: Find the best unit (B, kiB, MiB, GiB, etc.), and use G format for the value</item>
    ///     <item><c>Gi2</c>: Find the best unit (B, kiB, MiB, GiB, etc.), and use F2 format for the value</item>
    ///     <item><c>F</c>, <c>F2</c>, <c>Fi</c>, <c>Fi2</c>: Synonyms of <c>G</c>, <c>G2</c>, <c>Gi</c>, <c>Gi2</c></item>
    ///     <item>
    ///         <c>B</c>, <c>kB</c>, <c>kiB</c>, <c>MB</c>, <c>MiB</c>, <c>GB</c>, <c>GiB</c>, <c>TB</c>, <c>TiB</c>, <c>PB</c>, <c>PiB</c>, <c>EB</c>, <c>EiB</c>:
    ///         Use the provided unit, and use G format for the value. If a number is provided (e.g. <c>kB3</c>), it use Fn (e.g. F3) format to convert the value to string.
    ///     </item>
    /// </list>
    /// </param>
    /// <param name="formatProvider"></param>
    /// <returns></returns>
    /// <exception cref="FormatException">The provided format is not valid</exception>
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        ParseFormat(format, out var unit, out var precision);
        return FormatToString(unit, GetNumberFormat(stackalloc char[MaxNumberFormatLength], precision), formatProvider);
    }

    /// <summary>Tries to format the value into the provided span of characters.</summary>
    /// <param name="destination">The span in which to write this instance's value formatted as a span of characters.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters that were written in destination.</param>
    /// <param name="format">A span containing the characters that represent a standard or custom format string.</param>
    /// <param name="provider">An optional object that supplies culture-specific formatting information for destination.</param>
    /// <returns>true if the formatting was successful; false if the destination is too small.</returns>
    /// <exception cref="FormatException">The provided format is not valid</exception>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ParseFormat(format, out var unit, out var precision);
        var numberFormat = GetNumberFormat(stackalloc char[MaxNumberFormatLength], precision);

        // Format the value
        var unitStr = UnitToString(unit);

        // Try to format the number part
        if (!TryFormatValue(destination, out var numberCharsWritten, unit, numberFormat, provider))
        {
            charsWritten = 0;
            return false;
        }

        // Check if there's enough space for the unit string
        if (destination.Length - numberCharsWritten < unitStr.Length)
        {
            charsWritten = 0;
            return false;
        }

        // Copy the unit string
        unitStr.AsSpan().CopyTo(destination[numberCharsWritten..]);
        charsWritten = numberCharsWritten + unitStr.Length;
        return true;
    }

    // TryFormat must also throw: its callers, such as the interpolated strings, grow the destination and try again as long as
    // it returns false
    private void ParseFormat(ReadOnlySpan<char> format, out ByteSizeUnit unit, out int precision)
    {
        if (!TryParseFormat(format, out unit, out precision))
            throw new FormatException($"format '{format}' is invalid");
    }

    /// <summary>Parses a format string, such as <c>Gi2</c> or <c>MB</c>.</summary>
    /// <param name="format">The format string. An empty format is the same as <c>g</c>.</param>
    /// <param name="unit">The unit of the format, or the best unit for the value.</param>
    /// <param name="precision">The number of decimal digits, or <c>-1</c> when the format does not contain it.</param>
    private bool TryParseFormat(ReadOnlySpan<char> format, out ByteSizeUnit unit, out int precision)
    {
        precision = -1;
        if (format.IsEmpty)
        {
            format = "g";
        }

        var index = format.IndexOfAnyInRange('0', '9');
        var unitString = index >= 0 ? format[..index] : format;
        if (!TryParseUnit(unitString, out unit, out var parsedLength) || unitString.Length != parsedLength)
        {
            if (unitString.Equals("gi", StringComparison.OrdinalIgnoreCase) || unitString.Equals("fi", StringComparison.OrdinalIgnoreCase))
            {
                unit = FindBestUnitI();
            }
            else if (unitString is "g" or "f" or "G" or "F")
            {
                unit = FindBestUnit();
            }
            else
            {
                return false;
            }
        }

        return index <= 0 || int.TryParse(format[index..], NumberStyles.Integer, CultureInfo.InvariantCulture, out precision);
    }

    /// <summary>Gets the format of the number: <c>G</c> when there is no precision; otherwise, <c>F</c> followed by the precision.</summary>
    private static ReadOnlySpan<char> GetNumberFormat(Span<char> buffer, int precision)
    {
        if (precision < 0)
            return "G";

        buffer[0] = 'F';
        var success = precision.TryFormat(buffer[1..], out var charsWritten, provider: CultureInfo.InvariantCulture);
        Debug.Assert(success);
        return buffer[..(charsWritten + 1)];
    }

    // The unit is chosen from the magnitude so negative sizes scale like positive ones.
    // Negating long.MinValue overflows, but the unchecked wrap-around reinterpreted as
    // ulong is exactly its magnitude (2^63), so no value needs a special case.
    private ulong Magnitude => Value < 0 ? unchecked((ulong)(-Value)) : (ulong)Value;

    private ByteSizeUnit FindBestUnit()
    {
        var magnitude = Magnitude;
        if (magnitude >= (ulong)ByteSizeUnit.ExaByte)
            return ByteSizeUnit.ExaByte;

        if (magnitude >= (ulong)ByteSizeUnit.PetaByte)
            return ByteSizeUnit.PetaByte;

        if (magnitude >= (ulong)ByteSizeUnit.TeraByte)
            return ByteSizeUnit.TeraByte;

        if (magnitude >= (ulong)ByteSizeUnit.GigaByte)
            return ByteSizeUnit.GigaByte;

        if (magnitude >= (ulong)ByteSizeUnit.MegaByte)
            return ByteSizeUnit.MegaByte;

        if (magnitude >= (ulong)ByteSizeUnit.KiloByte)
            return ByteSizeUnit.KiloByte;

        return ByteSizeUnit.Byte;
    }

    private ByteSizeUnit FindBestUnitI()
    {
        var magnitude = Magnitude;
        if (magnitude >= (ulong)ByteSizeUnit.ExbiByte)
            return ByteSizeUnit.ExbiByte;

        if (magnitude >= (ulong)ByteSizeUnit.PebiByte)
            return ByteSizeUnit.PebiByte;

        if (magnitude >= (ulong)ByteSizeUnit.TebiByte)
            return ByteSizeUnit.TebiByte;

        if (magnitude >= (ulong)ByteSizeUnit.GibiByte)
            return ByteSizeUnit.GibiByte;

        if (magnitude >= (ulong)ByteSizeUnit.MebiByte)
            return ByteSizeUnit.MebiByte;

        if (magnitude >= (ulong)ByteSizeUnit.KibiByte)
            return ByteSizeUnit.KibiByte;

        return ByteSizeUnit.Byte;
    }

    /// <summary>Converts the byte size to the specified unit.</summary>
    /// <param name="unit">The unit to convert to.</param>
    /// <returns>The value in the specified unit.</returns>
    public double GetValue(ByteSizeUnit unit)
    {
        var divisor = unit switch
        {
            ByteSizeUnit.Byte or ByteSizeUnit.KiloByte or ByteSizeUnit.MegaByte or ByteSizeUnit.GigaByte
                or ByteSizeUnit.TeraByte or ByteSizeUnit.PetaByte or ByteSizeUnit.ExaByte
                or ByteSizeUnit.KibiByte or ByteSizeUnit.MebiByte or ByteSizeUnit.GibiByte
                or ByteSizeUnit.TebiByte or ByteSizeUnit.PebiByte or ByteSizeUnit.ExbiByte => (long)unit,
            _ => throw new ArgumentOutOfRangeException(nameof(unit)),
        };

        return (double)Value / divisor;
    }

    // Going through double loses integer precision, and can round the value out of the range of a long. A double holds
    // any size below these limits closely enough for its shortest representation to identify the number of bytes: 15
    // significant digits for a decimal unit, and 2^53 for a binary unit as dividing by a power of two is exact.
    // The Byte unit never goes through double: the "G" specifier could emit scientific notation.
    private const ulong MaxDoubleMagnitudeDecimal = 1_000_000_000_000_000;
    private const ulong MaxDoubleMagnitudeBinary = 1UL << 53;

    private static bool IsBinaryUnit(ByteSizeUnit unit) => unit is not ByteSizeUnit.Byte && long.IsPow2((long)unit);

    private bool MustFormatAsDecimal(ByteSizeUnit unit) => Magnitude >= (IsBinaryUnit(unit) ? MaxDoubleMagnitudeBinary : MaxDoubleMagnitudeDecimal);

    // Returns the value in the unit, as a number that parses back to the same number of bytes. It is exact for the decimal
    // units. A binary unit can require up to 60 decimals, so the value is limited to the decimals needed to identify a byte,
    // and rounded away from zero because the parser truncates.
    private decimal GetDecimalValue(ByteSizeUnit unit)
    {
        var divisor = (ulong)unit;
        byte scale = 0;
        UInt128 power = UInt128.One;
        while (power < divisor)
        {
            power *= 10;
            scale++;
        }

        // Magnitude <= 2^63 and power <= 10^19, so the product fits in 127 bits
        var (mantissa, remainder) = UInt128.DivRem(Magnitude * power, divisor);
        if (remainder != UInt128.Zero)
        {
            mantissa++;
        }

        // Remove the trailing zeros, as the "G" specifier writes them
        while (scale > 0)
        {
            var (quotient, digit) = UInt128.DivRem(mantissa, 10);
            if (digit != UInt128.Zero)
                break;

            mantissa = quotient;
            scale--;
        }

        var low = (ulong)mantissa;
        return new decimal((int)(uint)low, (int)(uint)(low >> 32), (int)(uint)(mantissa >> 64), isNegative: Value < 0, scale);
    }

    // .NET 10 writes 2^-25 as 2.980232238769531E-08, which is the previous double: 17 significant digits always identify the
    // value. It is the only power of two from 2^-60 to 2^-1 that does not round-trip.
    private bool MustFormatWithAllDigits(ByteSizeUnit unit, ReadOnlySpan<char> numberFormat)
    {
        return numberFormat is "" or "G" && IsBinaryUnit(unit) && Magnitude == (ulong)unit >> 25 && Magnitude != 0;
    }

    private string FormatToString(ByteSizeUnit unit, ReadOnlySpan<char> numberFormat, IFormatProvider? formatProvider)
    {
        Span<char> buffer = stackalloc char[64];
        if (TryFormatValue(buffer, out var charsWritten, unit, numberFormat, formatProvider))
        {
            var unitString = UnitToString(unit);
            if (unitString.TryCopyTo(buffer[charsWritten..]))
                return new string(buffer[..(charsWritten + unitString.Length)]);
        }

        // The text is longer than the buffer, for instance because of a large precision
        return FormatValue(unit, numberFormat.ToString(), formatProvider) + UnitToString(unit);
    }

    private string FormatValue(ByteSizeUnit unit, string numberFormat, IFormatProvider? formatProvider)
    {
        if (unit is ByteSizeUnit.Byte)
            return Value.ToString(numberFormat, formatProvider);

        if (MustFormatAsDecimal(unit))
            return GetDecimalValue(unit).ToString(numberFormat, formatProvider);

        if (MustFormatWithAllDigits(unit, numberFormat))
        {
            numberFormat = "G17";
        }

        return GetValue(unit).ToString(numberFormat, formatProvider);
    }

    private bool TryFormatValue(Span<char> destination, out int charsWritten, ByteSizeUnit unit, ReadOnlySpan<char> numberFormat, IFormatProvider? provider)
    {
        if (unit is ByteSizeUnit.Byte)
            return Value.TryFormat(destination, out charsWritten, numberFormat, provider);

        if (MustFormatAsDecimal(unit))
            return GetDecimalValue(unit).TryFormat(destination, out charsWritten, numberFormat, provider);

        if (MustFormatWithAllDigits(unit, numberFormat))
        {
            numberFormat = "G17";
        }

        return GetValue(unit).TryFormat(destination, out charsWritten, numberFormat, provider);
    }

    private bool TryFormatValue(Span<byte> utf8Destination, out int bytesWritten, ByteSizeUnit unit, ReadOnlySpan<char> numberFormat, IFormatProvider? provider)
    {
        if (unit is ByteSizeUnit.Byte)
            return Value.TryFormat(utf8Destination, out bytesWritten, numberFormat, provider);

        if (MustFormatAsDecimal(unit))
            return GetDecimalValue(unit).TryFormat(utf8Destination, out bytesWritten, numberFormat, provider);

        if (MustFormatWithAllDigits(unit, numberFormat))
        {
            numberFormat = "G17";
        }

        return GetValue(unit).TryFormat(utf8Destination, out bytesWritten, numberFormat, provider);
    }

    private static string UnitToString(ByteSizeUnit unit)
    {
        return unit switch
        {
            ByteSizeUnit.Byte => "B",
            ByteSizeUnit.KiloByte => "kB",
            ByteSizeUnit.MegaByte => "MB",
            ByteSizeUnit.GigaByte => "GB",
            ByteSizeUnit.TeraByte => "TB",
            ByteSizeUnit.PetaByte => "PB",
            ByteSizeUnit.ExaByte => "EB",
            ByteSizeUnit.KibiByte => "kiB",
            ByteSizeUnit.MebiByte => "MiB",
            ByteSizeUnit.GibiByte => "GiB",
            ByteSizeUnit.TebiByte => "TiB",
            ByteSizeUnit.PebiByte => "PiB",
            ByteSizeUnit.ExbiByte => "EiB",
            _ => throw new ArgumentOutOfRangeException(nameof(unit)),
        };
    }

    public static bool operator ==(ByteSize value1, ByteSize value2) => value1.Equals(value2);

    public static bool operator !=(ByteSize value1, ByteSize value2) => !(value1 == value2);

    public static bool operator <=(ByteSize value1, ByteSize value2) => value1.CompareTo(value2) <= 0;

    public static bool operator >=(ByteSize value1, ByteSize value2) => value1.CompareTo(value2) >= 0;

    public static bool operator <(ByteSize value1, ByteSize value2) => value1.CompareTo(value2) < 0;

    public static bool operator >(ByteSize value1, ByteSize value2) => value1.CompareTo(value2) > 0;

    public static ByteSize operator +(ByteSize value1, ByteSize value2) => new(checked(value1.Value + value2.Value));
    public static ByteSize operator -(ByteSize value1, ByteSize value2) => new(checked(value1.Value - value2.Value));

    /// <summary>Scales a byte size by a factor.</summary>
    public static ByteSize operator *(ByteSize value, long multiplier) => new(checked(value.Value * multiplier));

    /// <summary>Scales a byte size by a factor.</summary>
    public static ByteSize operator *(long multiplier, ByteSize value) => new(checked(multiplier * value.Value));

    /// <summary>Divides a byte size by a factor.</summary>
    public static ByteSize operator /(ByteSize value, long divisor) => new(value.Value / divisor);

    public static implicit operator ByteSize(long value) => new(value);

    /// <summary>Adds two byte size values.</summary>
    /// <param name="other">The value to add.</param>
    /// <returns>The sum of the two byte sizes.</returns>
    public ByteSize Add(ByteSize other) => this + other;

    /// <summary>Subtracts a byte size value from this instance.</summary>
    /// <param name="other">The value to subtract.</param>
    /// <returns>The result of the subtraction.</returns>
    public ByteSize Subtract(ByteSize other) => this - other;

    /// <summary>Scales this byte size by a factor.</summary>
    /// <param name="multiplier">The factor to scale by.</param>
    /// <returns>The scaled byte size.</returns>
    public ByteSize Multiply(long multiplier) => this * multiplier;

    /// <summary>Divides this byte size by a factor.</summary>
    /// <param name="divisor">The factor to divide by.</param>
    /// <returns>The divided byte size.</returns>
    public ByteSize Divide(long divisor) => this / divisor;

    private static bool TryParseUnit(ReadOnlySpan<char> unit, out ByteSizeUnit result, out int parsedLength)
    {
        if (unit.IsEmpty || unit[^1] is not 'b' and not 'B')
        {
            result = default;
            parsedLength = 0;
            return false;
        }

        if (unit.Length > 1)
        {
            parsedLength = 2;
            var isI = false;
            var c = char.ToUpperInvariant(unit[^2]);
            if (c is 'I')
            {
                parsedLength = 3;
                if (unit.Length > 2)
                {
                    c = char.ToUpperInvariant(unit[^3]);
                    isI = true;
                }
                else
                {
                    result = default;
                    parsedLength = 0;
                    return false;
                }
            }

            switch (c)
            {
                case 'K':
                    result = isI ? ByteSizeUnit.KibiByte : ByteSizeUnit.KiloByte;
                    return true;

                case 'M':
                    result = isI ? ByteSizeUnit.MebiByte : ByteSizeUnit.MegaByte;
                    return true;

                case 'G':
                    result = isI ? ByteSizeUnit.GibiByte : ByteSizeUnit.GigaByte;
                    return true;

                case 'T':
                    result = isI ? ByteSizeUnit.TebiByte : ByteSizeUnit.TeraByte;
                    return true;

                case 'P':
                    result = isI ? ByteSizeUnit.PebiByte : ByteSizeUnit.PetaByte;
                    return true;

                case 'E':
                    result = isI ? ByteSizeUnit.ExbiByte : ByteSizeUnit.ExaByte;
                    return true;
            }
        }

        parsedLength = 1;
        result = ByteSizeUnit.Byte;
        return true;
    }

    /// <summary>Converts the string representation of a byte size to its <see cref="ByteSize"/> equivalent.</summary>
    /// <param name="text">A string containing a byte size to convert.</param>
    /// <param name="formatProvider">An object that supplies culture-specific formatting information.</param>
    /// <returns>A <see cref="ByteSize"/> equivalent to the byte size specified in <paramref name="text"/>.</returns>
    /// <exception cref="FormatException"><paramref name="text"/> is not in a valid format.</exception>
    [SuppressMessage("Naming", "CA1725:Parameter names should match base declaration", Justification = "Would be a breaking change")]
    public static ByteSize Parse(string text, IFormatProvider? formatProvider)
    {
        if (TryParse(text, formatProvider, out var result))
            return result;

        throw new FormatException($"The value '{text}' is not valid");
    }

    /// <summary>Tries to convert the string representation of a byte size to its <see cref="ByteSize"/> equivalent.</summary>
    /// <param name="text">A string containing a byte size to convert.</param>
    /// <param name="result">When this method returns, contains the <see cref="ByteSize"/> equivalent to the byte size specified in <paramref name="text"/>, if the conversion succeeded, or zero if the conversion failed.</param>
    /// <returns><see langword="true"/> if <paramref name="text"/> was converted successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string text, out ByteSize result)
    {
        return TryParse(text, formatProvider: null, out result);
    }

    /// <summary>Tries to convert the string representation of a byte size to its <see cref="ByteSize"/> equivalent.</summary>
    /// <param name="text">A string containing a byte size to convert.</param>
    /// <param name="formatProvider">An object that supplies culture-specific formatting information.</param>
    /// <param name="result">When this method returns, contains the <see cref="ByteSize"/> equivalent to the byte size specified in <paramref name="text"/>, if the conversion succeeded, or zero if the conversion failed.</param>
    /// <returns><see langword="true"/> if <paramref name="text"/> was converted successfully; otherwise, <see langword="false"/>.</returns>
    [SuppressMessage("Naming", "CA1725:Parameter names should match base declaration", Justification = "Would be a breaking change")]
    public static bool TryParse(string? text, IFormatProvider? formatProvider, out ByteSize result)
    {
        if (text is null)
        {
            result = default;
            return false;
        }

        return TryParse(text.AsSpan(), formatProvider, out result);
    }

    /// <summary>Parses a span of characters into a ByteSize value.</summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An object that provides culture-specific formatting information about s.</param>
    /// <returns>The result of parsing s.</returns>
    /// <exception cref="FormatException">s is not in the correct format.</exception>
    public static ByteSize Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        if (TryParse(s, provider, out var result))
            return result;

        throw new FormatException($"The value is not valid");
    }

    /// <summary>Tries to parse a span of characters into a ByteSize value.</summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An object that provides culture-specific formatting information about s.</param>
    /// <param name="result">When this method returns, contains the result of successfully parsing s, or an undefined value on failure.</param>
    /// <returns>true if s was successfully parsed; otherwise, false.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ByteSize result)
    {
        s = s.Trim();

        // Find unit
        ByteSizeUnit unit;
        if (TryParseUnit(s, out unit, out var unitLength))
        {
            s = s[..^unitLength];
        }
        else
        {
            unit = ByteSizeUnit.Byte;
        }

        // Convert number
        if (long.TryParse(s, NumberStyles.Integer, provider, out var resultLong))
            return TryFrom(resultLong, unit, out result);

        if (double.TryParse(s, NumberStyles.Float, provider, out var resultDouble))
            return TryFromFloat(s, resultDouble, unit, NumberFormatInfo.GetInstance(provider), out result);

        result = default;
        return false;
    }

    // Text is untrusted input, so a size that does not fit in a long must be reported as a
    // parse failure. Multiplying it out and letting it wrap would make TryParse return true
    // with a negative value, which silently defeats any "size <= limit" check on the result.
    private static bool TryFrom(long value, ByteSizeUnit unit, out ByteSize result)
    {
        var scaled = (Int128)value * (long)unit;
        if (scaled < long.MinValue || scaled > long.MaxValue)
        {
            result = default;
            return false;
        }

        result = new ByteSize((long)scaled);
        return true;
    }

    private static bool TryFrom(double value, ByteSizeUnit unit, out ByteSize result)
    {
        // long.MinValue and long.MaxValue + 1 are both exactly representable as double, so
        // this is the exact representable range of a long. Written as a negated condition so
        // NaN - which compares false against everything - is rejected too.
        const double MinInclusive = -9223372036854775808d;
        const double MaxExclusive = 9223372036854775808d;

        var scaled = value * (long)unit;
        if (!(scaled >= MinInclusive && scaled < MaxExclusive))
        {
            result = default;
            return false;
        }

        result = new ByteSize((long)scaled);
        return true;
    }

    // Computes the number of bytes from the digits of a number that double.TryParse accepted, so that a size that is a whole
    // number of bytes is not changed by the rounding of the double. A fraction of a byte is truncated.
    private static bool TryFromFloat(ReadOnlySpan<char> text, double value, ByteSizeUnit unit, NumberFormatInfo numberFormat, out ByteSize result)
    {
        // A fraction of a binary unit usually has more digits than a double can hold, so texts contain the shortest
        // representation of the double, which can be slightly less than the number of bytes it represents. Multiplying a
        // double by a power of two is exact, so below 2^53 the product is the value that was formatted.
        // Also use double for NaN and the infinities, which have no digits.
        if (!double.IsFinite(value) || (IsBinaryUnit(unit) && double.Abs(value * (long)unit) < MaxDoubleMagnitudeBinary))
            return TryFrom(value, unit, out result);

        return TryFromDigits(text, double.IsNegative(value), unit, numberFormat, out result);
    }

    // The text is a number that double.TryParse accepted, without leading white spaces. The computation is exact, whatever the unit.
    private static bool TryFromDigits(ReadOnlySpan<char> text, bool isNegative, ByteSizeUnit unit, NumberFormatInfo numberFormat, out ByteSize result)
    {
        var decimalSeparator = numberFormat.NumberDecimalSeparator;

        var position = GetSignLength(text, isNegative, numberFormat);
        var integerDigits = ReadDigits(text, ref position);
        ReadOnlySpan<char> fractionDigits = default;
        if (StartsWithSymbol(text[position..], decimalSeparator))
        {
            position += decimalSeparator.Length;
            fractionDigits = ReadDigits(text, ref position);
        }

        var exponent = 0L;
        if (position < text.Length && text[position] is 'e' or 'E')
        {
            exponent = ReadExponent(text[(position + 1)..], numberFormat);
        }

        // Digits before pointIndex are the integer part
        var digitCount = (long)integerDigits.Length + fractionDigits.Length;
        var pointIndex = integerDigits.Length + exponent;

        var total = UInt128.Zero;
        for (var i = 0L; i < Math.Min(pointIndex, digitCount); i++)
        {
            total = (total * 10) + GetDigit(integerDigits, fractionDigits, i);
            if (total > (UInt128)long.MaxValue + 1)
            {
                result = default;
                return false;
            }
        }

        if (total != UInt128.Zero)
        {
            for (var i = digitCount; i < pointIndex; i++)
            {
                total *= 10;
                if (total > (UInt128)long.MaxValue + 1)
                {
                    result = default;
                    return false;
                }
            }
        }

        // Compute floor(fraction * unit) from the last digit to the first one. Truncating each step is the same as truncating
        // the final result, as floor((n + x) / 10) == floor((n + floor(x)) / 10) when n is an integer.
        var fraction = 0UL;
        for (var i = digitCount - 1; i >= Math.Max(pointIndex, 0); i--)
        {
            fraction = ((GetDigit(integerDigits, fractionDigits, i) * (ulong)unit) + fraction) / 10;
        }

        for (var i = pointIndex; i < 0 && fraction > 0; i++)
        {
            fraction /= 10;
        }

        total = (total * (ulong)unit) + fraction;

        var limit = isNegative ? (UInt128)long.MaxValue + 1 : (UInt128)long.MaxValue;
        if (total > limit)
        {
            result = default;
            return false;
        }

        // The unchecked negation maps 2^63 to long.MinValue
        var magnitude = (ulong)total;
        result = new ByteSize(isNegative ? unchecked((long)(0UL - magnitude)) : (long)magnitude);
        return true;

        static ReadOnlySpan<char> ReadDigits(ReadOnlySpan<char> text, scoped ref int position)
        {
            var start = position;
            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }

            return text[start..position];
        }

        static ulong GetDigit(ReadOnlySpan<char> integerDigits, ReadOnlySpan<char> fractionDigits, long index)
        {
            var c = index < integerDigits.Length ? integerDigits[(int)index] : fractionDigits[(int)(index - integerDigits.Length)];
            return (ulong)(c - '0');
        }

        // The signs can contain digits, so the digits must not be searched before removing the sign
        static int GetSignLength(ReadOnlySpan<char> text, bool isNegative, NumberFormatInfo numberFormat)
        {
            var sign = isNegative ? numberFormat.NegativeSign : numberFormat.PositiveSign;
            var length = 0;
            if (StartsWithSymbol(text, sign))
            {
                length = sign.Length;
            }
            else if (isNegative)
            {
                // .NET also accepts the hyphen when the negative sign is another dash, such as U+2212
                length = 1;
            }

            // .NET accepts white spaces after the sign when the negative numbers are written "- n"
            if (length > 0 && numberFormat.NumberNegativePattern is 2)
            {
                while (length < text.Length && text[length] is ' ' or (>= '\t' and <= '\r'))
                {
                    length++;
                }
            }

            return length;
        }

        // .NET accepts a space instead of the no-break spaces, as they are not easy to type
        static bool StartsWithSymbol(ReadOnlySpan<char> text, string symbol)
        {
            if (symbol.Length is 0 || text.Length < symbol.Length)
                return false;

            for (var i = 0; i < symbol.Length; i++)
            {
                if (NormalizeSpace(text[i]) != NormalizeSpace(symbol[i]))
                    return false;
            }

            return true;
        }

        static char NormalizeSpace(char c) => c is '\u00A0' or '\u202F' ? ' ' : c;

        // The exponent is a sign and digits, so double.TryParse reads the same sign as when it parsed the whole number. There is
        // no need for the exact value once it is greater than the length of any text.
        static long ReadExponent(ReadOnlySpan<char> text, NumberFormatInfo numberFormat)
        {
            const double MaxExponent = 10_000_000_000;

            _ = double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowTrailingWhite, numberFormat, out var exponent);
            return (long)double.Clamp(exponent, -MaxExponent, MaxExponent);
        }
    }

    /// <summary>Tries to format the value as UTF-8 into the provided span of bytes.</summary>
    /// <param name="utf8Destination">The span in which to write this instance's value formatted as UTF-8.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes that were written in utf8Destination.</param>
    /// <param name="format">A span containing the characters that represent a standard or custom format string.</param>
    /// <param name="provider">An optional object that supplies culture-specific formatting information.</param>
    /// <returns>true if the formatting was successful; false if the destination is too small.</returns>
    /// <exception cref="FormatException">The provided format is not valid</exception>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ParseFormat(format, out var unit, out var precision);
        var numberFormat = GetNumberFormat(stackalloc char[MaxNumberFormatLength], precision);

        // Format the value
        var unitStr = UnitToString(unit);

        // Try to format the number part as UTF-8
        if (!TryFormatValue(utf8Destination, out var numberBytesWritten, unit, numberFormat, provider))
        {
            bytesWritten = 0;
            return false;
        }

        // Check if there's enough space for the unit string (ASCII characters)
        if (utf8Destination.Length - numberBytesWritten < unitStr.Length)
        {
            bytesWritten = 0;
            return false;
        }

        // Copy the unit string as UTF-8 bytes (ASCII)
        for (var i = 0; i < unitStr.Length; i++)
        {
            utf8Destination[numberBytesWritten + i] = (byte)unitStr[i];
        }

        bytesWritten = numberBytesWritten + unitStr.Length;
        return true;
    }

    static bool IUtf8SpanParsable<ByteSize>.TryParse(ReadOnlySpan<byte> s, IFormatProvider? provider, out ByteSize result) => TryParseUtf8(s, provider, out result);

    static ByteSize IUtf8SpanParsable<ByteSize>.Parse(ReadOnlySpan<byte> s, IFormatProvider? provider)
    {
        if (TryParseUtf8(s, provider, out var result))
            return result;

        throw new FormatException("The value is not valid");
    }

    /// <summary>Parses a span of UTF-8 characters into a ByteSize value.</summary>
    /// <param name="utf8Text">The span of UTF-8 characters to parse.</param>
    /// <returns>The result of parsing utf8Text.</returns>
    /// <exception cref="FormatException">utf8Text is not in the correct format.</exception>
    public static ByteSize Parse(ReadOnlySpan<byte> utf8Text)
    {
        if (TryParse(utf8Text, out var result))
            return result;

        throw new FormatException($"The value is not valid");
    }

    /// <summary>Tries to parse a span of UTF-8 characters into a ByteSize value.</summary>
    /// <param name="utf8Text">The span of UTF-8 characters to parse.</param>
    /// <param name="result">When this method returns, contains the result of successfully parsing utf8Text, or an undefined value on failure.</param>
    /// <returns>true if utf8Text was successfully parsed; otherwise, false.</returns>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out ByteSize result)
    {
        return TryParseUtf8(utf8Text, CultureInfo.InvariantCulture, out result);
    }

    // The text is parsed by the UTF-16 parser, so both accept the same texts
    private static bool TryParseUtf8(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ByteSize result)
    {
        const int StackallocThreshold = 256;

        // UTF-8 never has fewer bytes than UTF-16 has chars
        char[]? rented = null;
        var buffer = utf8Text.Length <= StackallocThreshold
            ? stackalloc char[StackallocThreshold]
            : (rented = ArrayPool<char>.Shared.Rent(utf8Text.Length));

        try
        {
            if (Utf8.ToUtf16(utf8Text, buffer, out _, out var charsWritten, replaceInvalidSequences: false) is OperationStatus.Done)
                return TryParse(buffer[..charsWritten], provider, out result);

            result = default;
            return false;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    public static ByteSize From(byte value, ByteSizeUnit unit) => new(checked(value * (long)unit));

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    public static ByteSize From(short value, ByteSizeUnit unit) => new(checked(value * (long)unit));

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    public static ByteSize From(int value, ByteSizeUnit unit) => new(checked(value * (long)unit));

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    public static ByteSize From(long value, ByteSizeUnit unit) => new(checked(value * (long)unit));

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    /// <exception cref="OverflowException">The size does not fit in a <see langword="long"/>.</exception>
    public static ByteSize From(ulong value, ByteSizeUnit unit) => new(checked((long)value * (long)unit));

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    /// <exception cref="OverflowException">The size does not fit in a <see langword="long"/>, or <paramref name="value"/> is not a number.</exception>
    public static ByteSize From(float value, ByteSizeUnit unit)
    {
        if (!IsDecimalMultiple(unit))
            return new(checked((long)(value * (long)unit)));

        // The shortest text of a large whole number can be another number: 134217728 is "1.3421773E+08"
        if (float.IsInteger(value))
            return From(checked((long)value), unit);

        return FromShortestText(value, unit);
    }

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    /// <exception cref="OverflowException">The size does not fit in a <see langword="long"/>, or <paramref name="value"/> is not a number.</exception>
    public static ByteSize From(double value, ByteSizeUnit unit)
    {
        var scaled = value * (long)unit;
        if (!IsDecimalMultiple(unit))
            return new(checked((long)scaled));

        // A double identifies any number of 15 significant digits. So when it is the closest one to a whole number of bytes
        // below this limit, its shortest text is this number of bytes.
        var rounded = Math.Round(scaled, MidpointRounding.ToEven);
        if (Math.Abs(rounded) < MaxDoubleMagnitudeDecimal && rounded / (long)unit == value)
            return new((long)rounded);

        return FromShortestText(value, unit);
    }

    /// <summary>Creates a <see cref="ByteSize"/> instance from a value and unit.</summary>
    /// <param name="value">The numeric value.</param>
    /// <param name="unit">The unit of the value.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the specified value and unit.</returns>
    /// <exception cref="OverflowException">The size does not fit in a <see langword="long"/>.</exception>
    public static ByteSize From(decimal value, ByteSizeUnit unit)
    {
        var scaled = value * (long)unit;

        // A product that has more digits than a decimal can hold is rounded, and loses decimals. It can only change the
        // truncated size when the result is a whole number: 6.9999999999999999999999999999 EiB is less than 7 EiB.
        if (scaled.Scale == value.Scale || !decimal.IsInteger(scaled))
            return new((long)scaled);

        // The longest text has 31 chars: "-7.9228162514264337593543950335"
        Span<char> buffer = stackalloc char[32];
        var success = value.TryFormat(buffer, out var charsWritten, format: default, CultureInfo.InvariantCulture);
        Debug.Assert(success);

        if (!TryFromDigits(buffer[..charsWritten], decimal.IsNegative(value), unit, NumberFormatInfo.InvariantInfo, out var result))
            throw new OverflowException();

        return result;
    }

    // The product of a floating-point number and a decimal unit is rounded, so it can be just below the whole number of bytes
    // that the number stands for: 2.01 * 1_000_000 is 2009999.9999999998. The shortest text that identifies the number, "2.01",
    // has the digits it stands for, and gives the same size as the parser.
    // The binary units are powers of two, so their products are exact.
    private static ByteSize FromShortestText<T>(T value, ByteSizeUnit unit)
        where T : struct, IBinaryFloatingPointIeee754<T>
    {
        // The longest text has 24 chars: "-2.2250738585072014E-308"
        Span<char> buffer = stackalloc char[32];
        var success = value.TryFormat(buffer, out var charsWritten, format: default, CultureInfo.InvariantCulture);
        Debug.Assert(success);

        if (!TryFromFloat(buffer[..charsWritten], double.CreateChecked(value), unit, NumberFormatInfo.InvariantInfo, out var result))
            throw new OverflowException();

        return result;
    }

    private static bool IsDecimalMultiple(ByteSizeUnit unit)
    {
        return unit is ByteSizeUnit.KiloByte or ByteSizeUnit.MegaByte or ByteSizeUnit.GigaByte or ByteSizeUnit.TeraByte or ByteSizeUnit.PetaByte or ByteSizeUnit.ExaByte;
    }

    /// <summary>Creates a <see cref="ByteSize"/> instance from a file's length.</summary>
    /// <param name="fileInfo">The file information.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the file's size.</returns>
    public static ByteSize FromFileLength(FileInfo fileInfo) => new(fileInfo.Length);

    /// <summary>Creates a <see cref="ByteSize"/> instance from a file's length.</summary>
    /// <param name="filePath">The path to the file.</param>
    /// <returns>A <see cref="ByteSize"/> instance representing the file's size.</returns>
    public static ByteSize FromFileLength(string filePath) => FromFileLength(new FileInfo(filePath));
}
