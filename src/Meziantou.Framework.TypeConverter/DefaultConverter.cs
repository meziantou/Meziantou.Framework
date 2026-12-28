using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Numerics;
using System.Reflection;

namespace Meziantou.Framework;

/// <summary>
/// Provides a powerful type converter that extends the capabilities of System.Convert with support for culture-specific formatting, byte arrays, enums, nullable types, and custom TypeConverters.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.TypeConverter.Tests/DefaultConverterTests_ConversionType.cs" ref:region="DefaultConverter_Example" ref:dedent="true">
/// var converter = new DefaultConverter();
///
/// // Convert string to int
/// Assert.True(converter.TryChangeType("42", typeof(int), CultureInfo.InvariantCulture, out var result));
/// Assert.Equal(42, result);
///
/// // Convert byte array to hex string
/// converter.ByteArrayToStringFormat = ByteArrayToStringFormat.Base16Prefixed;
/// Assert.True(converter.TryChangeType(new byte[] { 1, 2, 3, 4 }, typeof(string), CultureInfo.InvariantCulture, out var hex));
/// Assert.Equal("0x01020304", hex);
///
/// // Convert hex string to byte array
/// Assert.True(converter.TryChangeType("0x01020304", typeof(byte[]), CultureInfo.InvariantCulture, out var bytes));
/// Assert.Equal(new byte[] { 1, 2, 3, 4 }, (byte[]?)bytes);
///
/// // Parse enum with flags
/// Assert.True(converter.TryChangeType("ReadOnly, Hidden", typeof(FileAttributes), CultureInfo.InvariantCulture, out var enumValue));
/// Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden, enumValue);
/// </code>
/// </example>
public class DefaultConverter : IConverter
{
    private static readonly ConcurrentDictionary<(Type Source, Type Target), MethodInfo?> ImplicitConversions = new();

    /// <summary>Gets or sets the format to use when converting byte arrays to strings.</summary>
    public ByteArrayToStringFormat ByteArrayToStringFormat { get; set; } = ByteArrayToStringFormat.Base64;

    /// <summary>Attempts to convert an input value to the specified type.</summary>
    /// <param name="input">The value to convert.</param>
    /// <param name="conversionType">The type to convert to.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the converted value if the conversion succeeded, or null if the conversion failed.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    public virtual bool TryChangeType(object? input, Type conversionType, IFormatProvider? provider, out object? value)
    {
        return TryConvert(input, conversionType, provider, out value);
    }

    private static bool NormalizeHexString(ref string? s)
    {
        if (s is ['0', 'x' or 'X', .. var rest])
        {
            s = rest;
            return true;
        }

        return false;
    }

    private static void GetBytes(decimal d, byte[] buffer)
    {
        var ints = decimal.GetBits(d);
        buffer[0] = (byte)ints[0];
        buffer[1] = (byte)(ints[0] >> 8);
        buffer[2] = (byte)(ints[0] >> 0x10);
        buffer[3] = (byte)(ints[0] >> 0x18);
        buffer[4] = (byte)ints[1];
        buffer[5] = (byte)(ints[1] >> 8);
        buffer[6] = (byte)(ints[1] >> 0x10);
        buffer[7] = (byte)(ints[1] >> 0x18);
        buffer[8] = (byte)ints[2];
        buffer[9] = (byte)(ints[2] >> 8);
        buffer[10] = (byte)(ints[2] >> 0x10);
        buffer[11] = (byte)(ints[2] >> 0x18);
        buffer[12] = (byte)ints[3];
        buffer[13] = (byte)(ints[3] >> 8);
        buffer[14] = (byte)(ints[3] >> 0x10);
        buffer[15] = (byte)(ints[3] >> 0x18);
    }

    private static bool IsNumberType(Type type)
    {
        if (type == null)
            return false;

        return type == typeof(int) || type == typeof(long) || type == typeof(short) ||
               type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) ||
               type == typeof(bool) || type == typeof(double) || type == typeof(float) ||
               type == typeof(decimal) || type == typeof(byte) || type == typeof(sbyte);
    }

    /// <summary>
    /// Determines whether the <c>ConvertFrom</c> method of a converter of the BCL throws for a text, to avoid the cost of the exceptions.
    /// </summary>
    private static bool TypeConverterRejects(TypeConverter converter, Type conversionType, string? text, CultureInfo? culture)
    {
        if (text is null)
            return false;

        // Compare the exact types: a derived converter may accept other texts
        var type = converter.GetType();
        if (type == typeof(Int32Converter))
            return IntegerConverterRejects<int>(text, culture);

        if (type == typeof(Int64Converter))
            return IntegerConverterRejects<long>(text, culture);

        if (type == typeof(DoubleConverter))
            return IsInvalidNumber<double>(text.AsSpan().Trim(), NumberStyles.Float, culture);

        if (type == typeof(DecimalConverter))
            return IsInvalidNumber<decimal>(text.AsSpan().Trim(), NumberStyles.Float, culture);

        if (type == typeof(SingleConverter))
            return IsInvalidNumber<float>(text.AsSpan().Trim(), NumberStyles.Float, culture);

        if (type == typeof(ByteConverter))
            return IntegerConverterRejects<byte>(text, culture);

        if (type == typeof(SByteConverter))
            return IntegerConverterRejects<sbyte>(text, culture);

        if (type == typeof(Int16Converter))
            return IntegerConverterRejects<short>(text, culture);

        if (type == typeof(UInt16Converter))
            return IntegerConverterRejects<ushort>(text, culture);

        if (type == typeof(UInt32Converter))
            return IntegerConverterRejects<uint>(text, culture);

        if (type == typeof(UInt64Converter))
            return IntegerConverterRejects<ulong>(text, culture);

        if (type == typeof(GuidConverter))
            return !Guid.TryParse(text, out _);

        if (type == typeof(BooleanConverter))
            return !bool.TryParse(text.AsSpan().Trim(), out _);

        // The converter reads a blank text as '\0'
        if (type == typeof(CharConverter))
            return text.Length > 1 && text.AsSpan().Trim().Length > 1;

        // The converters read a blank text as the minimum value
        if (type == typeof(DateTimeConverter))
        {
            var trimmedText = text.AsSpan().Trim();
            return !trimmedText.IsEmpty && !DateTime.TryParse(trimmedText, GetFormat<DateTimeFormatInfo>(culture), DateTimeStyles.None, out _);
        }

        if (type == typeof(DateTimeOffsetConverter))
        {
            var trimmedText = text.AsSpan().Trim();
            return !trimmedText.IsEmpty && !DateTimeOffset.TryParse(trimmedText, GetFormat<DateTimeFormatInfo>(culture), DateTimeStyles.None, out _);
        }

        if (type == typeof(TimeSpanConverter))
            return !TimeSpan.TryParse(text.AsSpan().Trim(), culture, out _);

        if (type == typeof(EnumConverter) && conversionType.IsEnum)
            return EnumConverterRejects(conversionType, text);

        return false;

        // The converter parses each item of a list, so it accepts a list that mixes names and numbers
        static bool EnumConverterRejects(Type enumType, string text)
        {
            foreach (var range in text.AsSpan().Split(','))
            {
                if (!Enum.TryParse(enumType, text.AsSpan(range), ignoreCase: true, out _))
                    return true;
            }

            return false;
        }

        static bool IntegerConverterRejects<T>(string text, CultureInfo? culture)
            where T : INumberBase<T>
        {
            var trimmedText = text.AsSpan().Trim();

            // The converter parses the hexadecimal notations
            if (trimmedText is ['#', ..] or ['0', 'x' or 'X', ..] or ['&', 'h' or 'H', ..])
                return false;

            return IsInvalidNumber<T>(trimmedText, NumberStyles.Integer, culture);
        }

        static bool IsInvalidNumber<T>(ReadOnlySpan<char> text, NumberStyles styles, CultureInfo? culture)
            where T : INumberBase<T>
        {
            return !T.TryParse(text, styles, GetFormat<NumberFormatInfo>(culture), out _);
        }

        static T? GetFormat<T>(CultureInfo? culture)
            where T : class, IFormatProvider
        {
            return (culture ?? CultureInfo.CurrentCulture).GetFormat(typeof(T)) as T;
        }
    }

    /// <summary>Determines whether a <see cref="TypeConverter"/> returned a value of the type: some of them return <see langword="null"/> for a value type.</summary>
    private static bool IsConverted(object? value, Type conversionType)
    {
        return value is not null || !conversionType.IsValueType;
    }

    /// <summary>Gets a culture that has the formats of the provider that the value uses, as a <see cref="TypeConverter"/> only takes a <see cref="CultureInfo"/>.</summary>
    private static CultureInfo? GetCulture(object input, IFormatProvider? provider)
    {
        if (provider is null or CultureInfo)
            return (CultureInfo?)provider;

        // The converters of the dates have a format for the invariant culture, that they do not use for a copy of this culture:
        // the current culture is only copied to change its date format
        var numberFormat = input is DateTime or DateTimeOffset or DateOnly or TimeOnly ? null : provider.GetFormat(typeof(NumberFormatInfo)) as NumberFormatInfo;
        var dateTimeFormat = provider.GetFormat(typeof(DateTimeFormatInfo)) as DateTimeFormatInfo;
        if (numberFormat is null && dateTimeFormat is null)
            return null;

        // The formats that the provider does not have are the ones of the current culture, as for the IFormattable types of the BCL
        var culture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
        if (numberFormat is not null)
        {
            culture.NumberFormat = numberFormat;
        }

        if (dateTimeFormat is not null)
        {
            culture.DateTimeFormat = dateTimeFormat;
        }

        return culture;
    }

    /// <summary>Formats a value using its converter, except for the converters of the BCL that drop the seconds.</summary>
    private static string? ConvertToString(TypeConverter converter, object input, IFormatProvider? provider)
    {
        // Compare the exact types: a derived converter may use another format
        var type = converter.GetType();

        // The type has no converter of its own. A provider that is not a culture can have formats that only this type knows.
        if (type == typeof(TypeConverter) && provider is not null and not CultureInfo && input is IFormattable formattable)
            return formattable.ToString(format: null, provider);

        var culture = GetCulture(input, provider);
        return input switch
        {
            DateTime dateTime when type == typeof(DateTimeConverter) && dateTime.TimeOfDay != TimeSpan.Zero => dateTime.ToString(culture),
            DateTimeOffset dateTimeOffset when type == typeof(DateTimeOffsetConverter) && dateTimeOffset.TimeOfDay != TimeSpan.Zero => dateTimeOffset.ToString(culture),
            TimeOnly time when type == typeof(TimeOnlyConverter) => time.ToString("T", culture),
            _ => (string?)converter.ConvertTo(context: null, culture, input, typeof(string)),
        };
    }

    private static bool IsNullOrEmptyString(object? input)
    {
        if (input is null)
            return true;

        if (input is string s)
            return string.IsNullOrWhiteSpace(s);

        return false;
    }

    private static string ToHexa(byte[]? bytes)
    {
        if (bytes is null)
            return "";

        return Convert.ToHexString(bytes);
    }

    /// <summary>Converts a byte array to a string using the configured <see cref="ByteArrayToStringFormat"/>.</summary>
    /// <param name="input">The byte array to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the string representation of the byte array.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(byte[] input, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out string? value)
    {
        switch (ByteArrayToStringFormat)
        {
            case ByteArrayToStringFormat.Base16:
                value = ToHexa(input);
                return true;

            case ByteArrayToStringFormat.Base16Prefixed:
                value = "0x" + ToHexa(input);
                return true;

            case ByteArrayToStringFormat.Base64:
                value = Convert.ToBase64String(input);
                return true;
        }

        value = default;
        return false;
    }

    /// <summary>Converts a TimeSpan to its binary representation as a byte array.</summary>
    /// <param name="input">The TimeSpan to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the byte array representation of the TimeSpan.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(TimeSpan input, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out byte[]? value)
    {
        value = BitConverter.GetBytes(input.Ticks);
        return true;
    }

    /// <summary>Converts a Guid to its binary representation as a byte array.</summary>
    /// <param name="input">The Guid to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the byte array representation of the Guid.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(Guid input, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out byte[]? value)
    {
        value = input.ToByteArray();
        return true;
    }

    /// <summary>Converts a DateTime to its binary representation as a byte array.</summary>
    /// <param name="input">The DateTime to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the byte array representation of the DateTime.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(DateTime input, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out byte[]? value)
    {
        value = BitConverter.GetBytes(input.ToBinary());
        return true;
    }

    /// <summary>Converts a decimal to its binary representation as a byte array.</summary>
    /// <param name="input">The decimal to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the byte array representation of the decimal.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(decimal input, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out byte[]? value)
    {
        var decBytes = new byte[16];
        GetBytes(input, decBytes);
        value = decBytes;
        return true;
    }

    /// <summary>Converts various types (Guid, DateTimeOffset, TimeSpan) to byte arrays. The bytes of a DateTimeOffset are the ones of its <see cref="DateTimeOffset.DateTime"/>: they do not have the offset.</summary>
    /// <param name="input">The value to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the byte array representation if conversion succeeded.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(object? input, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out byte[]? value)
    {
        byte[]? bytes;
        if (input is Guid guid)
        {
            if (TryConvert(guid, provider, out bytes))
            {
                value = bytes;
                return true;
            }

            value = null;
            return false;
        }

        if (input is DateTimeOffset dateTimeOffset && TryConvert(dateTimeOffset.DateTime, provider, out var result))
        {
            value = result;
            return true;
        }

        if (input is TimeSpan timeSpan)
        {
            if (TryConvert(timeSpan, provider, out bytes))
            {
                value = bytes;
                return true;
            }

            value = null;
            return false;
        }

        value = null;
        return false;
    }

    /// <summary>Converts a string to an enum value.</summary>
    /// <param name="input">The value to convert.</param>
    /// <param name="conversionType">The enum type to convert to.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the enum value if conversion succeeded.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvertEnum(object? input, Type conversionType, IFormatProvider? provider, out object? value)
    {
        return Enum.TryParse(conversionType, Convert.ToString(input, provider), ignoreCase: true, out value);
    }

    private bool TryConvertToInteger(object? input, TypeCode typeCode, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out object? value)
    {
        switch (typeCode)
        {
            case TypeCode.Byte when TryConvert(input, provider, out byte byteValue):
                value = byteValue;
                return true;

            case TypeCode.SByte when TryConvert(input, provider, out sbyte sbyteValue):
                value = sbyteValue;
                return true;

            case TypeCode.Int16 when TryConvert(input, provider, out short i16Value):
                value = i16Value;
                return true;

            case TypeCode.UInt16 when TryConvert(input, provider, out ushort u16Value):
                value = u16Value;
                return true;

            case TypeCode.Int32 when TryConvert(input, provider, out int i32Value):
                value = i32Value;
                return true;

            case TypeCode.UInt32 when TryConvert(input, provider, out uint u32Value):
                value = u32Value;
                return true;

            case TypeCode.Int64 when TryConvert(input, provider, out long i64Value):
                value = i64Value;
                return true;

            case TypeCode.UInt64 when TryConvert(input, provider, out ulong u64Value):
                value = u64Value;
                return true;

            default:
                value = null;
                return false;
        }
    }

    /// <summary>Converts a string to a byte array, supporting Base64 and hexadecimal formats.</summary>
    /// <param name="text">The string to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the byte array if conversion succeeded.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(string? text, IFormatProvider? provider, out byte[]? value)
    {
        if (text is null)
        {
            value = null;
            return true;
        }

        // Both encodings use more than one character per byte
        byte[]? rentedBuffer = null;
        var buffer = text.Length <= 256
            ? stackalloc byte[256]
            : (rentedBuffer = ArrayPool<byte>.Shared.Rent(text.Length));
        try
        {
            var isHex = IsHexPrefix(text);
            if (!isHex && Convert.TryFromBase64String(text, buffer, out var bytesWritten))
            {
                value = buffer[..bytesWritten].ToArray();
                return true;
            }

            var hex = text.AsSpan(isHex ? 2 : 0); // handle 0x or 0X notation
            if (Convert.FromHexString(hex, buffer, out _, out bytesWritten) is OperationStatus.Done)
            {
                value = buffer[..bytesWritten].ToArray();
                return true;
            }
        }
        finally
        {
            if (rentedBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedBuffer);
            }
        }

        value = null;
        return false;
    }

    private static bool IsHexPrefix(string text) => text is ['0', ('x' or 'X'), ..];

    /// <summary>Converts a string or integer to a CultureInfo instance.</summary>
    /// <param name="input">The value to convert (culture name or LCID).</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the CultureInfo instance if conversion succeeded.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// The .NET runtime also creates cultures for names that no culture has, such as <c>en-x-1</c>, and keeps each one until the process ends.
    /// Compare the name with the names that the application supports when it comes from someone else.
    /// </remarks>
    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out CultureInfo? value)
    {
        if (input is null)
        {
            value = null;
            return true;
        }

        if (input is string name)
        {
            // On Linux any name seems to be valid. If the name is a LCID, skip it.
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                return TryConvert(i, provider, out value);

            try
            {
                value = CultureInfo.GetCultureInfo(name);
                return true;
            }
            catch (CultureNotFoundException)
            {
            }
        }

        if (input is int lcid)
        {
            if (TryConvert(lcid, provider, out value))
                return true;
        }

        value = null;
        return false;
    }

    /// <summary>Converts a locale identifier (LCID) to a CultureInfo instance.</summary>
    /// <param name="lcid">The LCID to convert.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the CultureInfo instance if conversion succeeded.</param>
    /// <returns><see langword="true"/> if the conversion succeeded; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvert(int lcid, IFormatProvider? provider, [NotNullWhen(returnValue: true)] out CultureInfo? value)
    {
        if (OperatingSystem.IsWindows() && lcid > 0)
        {
            try
            {
                value = CultureInfo.GetCultureInfo(lcid);
                return true;
            }
            catch (CultureNotFoundException)
            {
            }
        }

        value = null;
        return false;
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out DateTimeOffset value)
    {
        // The text of a DateTime has neither its kind nor the fractions of a second
        if (input is DateTime dateTime)
            return TryCreate(dateTime, out value);

        if (DateTimeOffset.TryParse(Convert.ToString(input, provider), provider, DateTimeStyles.None, out value))
            return true;

        if (TryConvert(input, provider, out DateTime dt))
            return TryCreate(dt, out value);

        value = DateTimeOffset.MinValue;
        return false;

        static bool TryCreate(DateTime dateTime, out DateTimeOffset value)
        {
            // The instant can be out of range, near the limits of DateTime
            if (dateTime.Kind is not DateTimeKind.Utc)
            {
                var utcTicks = dateTime.Ticks - TimeZoneInfo.Local.GetUtcOffset(dateTime).Ticks;
                if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
                {
                    value = DateTimeOffset.MinValue;
                    return false;
                }
            }

            value = new DateTimeOffset(dateTime);
            return true;
        }
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out TimeSpan value)
    {
        if (input is TimeOnly time)
        {
            value = time.ToTimeSpan();
            return true;
        }

        if (TimeSpan.TryParse(Convert.ToString(input, provider), provider, out value))
            return true;

        value = TimeSpan.Zero;
        return false;
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out Guid value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = Guid.Empty;
            return false;
        }

        if (input is byte[] inputBytes)
        {
            if (inputBytes.Length != 16)
            {
                value = Guid.Empty;
                return false;
            }

            value = new Guid(inputBytes);
            return true;
        }

        return Guid.TryParse(Convert.ToString(input, provider), out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out ulong value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToUInt64(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return ulong.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out ushort value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToUInt16(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return ushort.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out decimal value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToDecimal(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        if (NormalizeHexString(ref s))
        {
            // Hexadecimal notation is not supported by floating-point types
            value = 0;
            return false;
        }

        return decimal.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out float value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToSingle(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        if (NormalizeHexString(ref s))
        {
            // Hexadecimal notation is not supported by floating-point types
            value = 0;
            return false;
        }

        return float.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out double value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0d;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToDouble(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        if (NormalizeHexString(ref s))
        {
            // Hexadecimal notation is not supported by floating-point types
            value = 0;
            return false;
        }

        return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out char value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = '\0';
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToChar(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        return char.TryParse(s, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out DateTime value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = DateTime.MinValue;
            return false;
        }

        // The text of a DateTimeOffset does not have the fractions of a second
        if (input is DateTimeOffset dateTimeOffset)
        {
            value = dateTimeOffset.LocalDateTime;
            return true;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToDateTime(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        return DateTime.TryParse(s, provider, DateTimeStyles.None, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out uint value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToUInt32(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return uint.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out byte value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToByte(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return byte.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out sbyte value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToSByte(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return sbyte.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out short value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        value = 0;
        if (input is byte[] inputBytes)
        {
            if (inputBytes.Length == 2)
            {
                value = BitConverter.ToInt16(inputBytes, 0);
                return true;
            }

            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToInt16(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return short.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out int value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        value = 0;
        if (input is byte[] inputBytes)
        {
            if (inputBytes.Length == 4)
            {
                value = BitConverter.ToInt32(inputBytes, 0);
                return true;
            }

            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToInt32(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return int.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out long value)
    {
        if (IsNullOrEmptyString(input))
        {
            value = 0;
            return false;
        }

        value = 0;
        if (input is byte[] inputBytes)
        {
            if (inputBytes.Length == 8)
            {
                value = BitConverter.ToInt64(inputBytes, 0);
                return true;
            }

            return false;
        }

        if (input is not string)
        {
            if (input is IConvertible ic)
            {
                try
                {
                    value = ic.ToInt64(provider);
                    return true;
                }
                catch
                {
                }
            }
        }

        var s = Convert.ToString(input, provider);
        var styles = NormalizeHexString(ref s) ? NumberStyles.HexNumber : NumberStyles.Integer;

        return long.TryParse(s, styles, provider, out value);
    }

    protected virtual bool TryConvert(object? input, IFormatProvider? provider, out bool value)
    {
        value = false;
        if (input is byte[] inputBytes)
        {
            if (inputBytes.Length == 1)
            {
                value = BitConverter.ToBoolean(inputBytes, 0);
                return true;
            }

            return false;
        }

        switch (input)
        {
            // The conversion to long rounds these numbers
            case double number:
                value = number != 0;
                return true;

            case float number:
                value = number != 0;
                return true;

            case decimal number:
                value = number != 0;
                return true;

            // The number of a character is its code
            case char character:
                input = character.ToString();
                break;
        }

        if (TryConvert(input, typeof(long), provider, out var b))
        {
            value = (long)b! != 0;
            return true;
        }

        var bools = Convert.ToString(input, provider);
        if (bools is null)
            return false; // arguable...

        bools = bools.Trim().ToUpperInvariant();
        if (string.Equals(bools, "Y", StringComparison.Ordinal) ||
            string.Equals(bools, "YES", StringComparison.Ordinal) ||
            string.Equals(bools, "T", StringComparison.Ordinal) ||
            string.Equals(bools, "TRUE", StringComparison.Ordinal))
        {
            value = true;
            return true;
        }

        return string.Equals(bools, "N", StringComparison.Ordinal) ||
            string.Equals(bools, "NO", StringComparison.Ordinal) ||
            string.Equals(bools, "F", StringComparison.Ordinal) ||
            string.Equals(bools, "FALSE", StringComparison.Ordinal);
    }

    protected virtual bool TryConvert(object? input, Type conversionType, IFormatProvider? provider, out object? value)
    {
        ArgumentNullException.ThrowIfNull(conversionType);

        // No instance of these types can be created, so there is nothing to convert to
        if (!ConvertUtilities.IsInstantiable(conversionType))
        {
            value = null;
            return false;
        }

        if (conversionType == typeof(object))
        {
            value = input;
            return true;
        }

        if (input is null || Convert.IsDBNull(input))
        {
            if (conversionType.IsNullableOfT())
            {
                value = null;
                return true;
            }

            if (conversionType.IsValueType)
            {
                value = Activator.CreateInstance(conversionType);
                return false;
            }

            value = null;
            return true;
        }

        var inputType = input.GetType();
        if (conversionType.IsAssignableFrom(inputType.GetTypeInfo()))
        {
            value = input;
            return true;
        }

        if (conversionType.IsNullableOfT())
        {
            // An empty or white-space string is successfully converted into a nullable.
            // Other values are converted to the underlying type.
            if (input is string inps && string.IsNullOrWhiteSpace(inps))
            {
                value = null;
                return true;
            }

            var vtType = Nullable.GetUnderlyingType(conversionType);
            if (vtType != null && TryConvert(input, vtType, provider, out var vtValue))
            {
                // A boxed Nullable<T> that has a value is a boxed T, so the value is already the result
                if (vtValue is not null && vtValue.GetType() == vtType)
                {
                    value = vtValue;
                    return true;
                }

                // Reflection converts a null value to default(T), widens a primitive value, or throws for an unexpected type
                var nt = typeof(Nullable<>).MakeGenericType(vtType);
                value = Activator.CreateInstance(nt, vtValue);
                return true;
            }

            value = null;
            return false;
        }

        // enum must be before integers
        if (conversionType.IsEnum)
        {
            if (TryConvertEnum(input, conversionType, provider, out value))
                return true;

            // A value that is not a name nor an integer, such as 1.5, is converted to the underlying type of the enum
            if (TryConvertToInteger(input, Type.GetTypeCode(conversionType), provider, out var integerValue))
            {
                value = Enum.ToObject(conversionType, integerValue);
                return true;
            }
        }

        var conversionCode = Type.GetTypeCode(conversionType);
        switch (conversionCode)
        {
            case TypeCode.Boolean:
                if (TryConvert(input, provider, out bool boolValue))
                {
                    value = boolValue;
                    return true;
                }

                break;

            case TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64:
                // An enum is converted before the switch
                if (!conversionType.IsEnum && TryConvertToInteger(input, conversionCode, provider, out value))
                    return true;

                break;

            case TypeCode.Char:
                if (TryConvert(input, provider, out char charValue))
                {
                    value = charValue;
                    return true;
                }

                break;

            case TypeCode.DateTime:
                if (TryConvert(input, provider, out DateTime dtValue))
                {
                    value = dtValue;
                    return true;
                }

                break;

            case TypeCode.Decimal:
                if (TryConvert(input, provider, out decimal decValue))
                {
                    value = decValue;
                    return true;
                }

                break;

            case TypeCode.Double:
                if (TryConvert(input, provider, out double dblValue))
                {
                    value = dblValue;
                    return true;
                }

                break;

            case TypeCode.Single:
                if (TryConvert(input, provider, out float fltValue))
                {
                    value = fltValue;
                    return true;
                }

                break;

            case TypeCode.String:
                if (input is byte[] inputBytes)
                {
                    if (TryConvert(inputBytes, provider, out var str))
                    {
                        value = str;
                        return true;
                    }

                    value = null;
                    return false;
                }

                if (input is CultureInfo ci)
                {
                    value = ci.Name;
                    return true;
                }

                try
                {
                    var tc = TypeDescriptor.GetConverter(inputType);
                    if (tc is not null && tc.CanConvertTo(typeof(string)))
                    {
                        value = ConvertToString(tc, input, provider);
                        return true;
                    }
                }
                catch
                {
                    // The TypeConverter cannot handle the value, fall back to Convert.ToString
                }

                value = Convert.ToString(input, provider);
                return true;

            case TypeCode.Object:
                if (conversionType == typeof(Guid))
                {
                    if (TryConvert(input, provider, out Guid gValue))
                    {
                        value = gValue;
                        return true;
                    }
                }
                else if (conversionType == typeof(CultureInfo))
                {
                    if (TryConvert(input, provider, out CultureInfo? cultureInfo))
                    {
                        value = cultureInfo;
                        return true;
                    }

                    value = null;
                    return false;
                }
                else if (conversionType == typeof(DateTimeOffset))
                {
                    if (TryConvert(input, provider, out DateTimeOffset dto))
                    {
                        value = dto;
                        return true;
                    }
                }
                else if (conversionType == typeof(TimeSpan))
                {
                    if (TryConvert(input, provider, out TimeSpan ts))
                    {
                        value = ts;
                        return true;
                    }
                }
                else if (conversionType == typeof(byte[]))
                {
                    byte[]? bytes;
                    var inputCode = Type.GetTypeCode(inputType);
                    switch (inputCode)
                    {
                        case TypeCode.DBNull:
                            value = null;
                            return true;

                        case TypeCode.Boolean:
                            value = BitConverter.GetBytes((bool)input);
                            return true;

                        case TypeCode.Char:
                            value = BitConverter.GetBytes((char)input);
                            return true;

                        case TypeCode.Double:
                            value = BitConverter.GetBytes((double)input);
                            return true;

                        case TypeCode.Int16:
                            value = BitConverter.GetBytes((short)input);
                            return true;

                        case TypeCode.Int32:
                            value = BitConverter.GetBytes((int)input);
                            return true;

                        case TypeCode.Int64:
                            value = BitConverter.GetBytes((long)input);
                            return true;

                        case TypeCode.Single:
                            value = BitConverter.GetBytes((float)input);
                            return true;

                        case TypeCode.UInt16:
                            value = BitConverter.GetBytes((ushort)input);
                            return true;

                        case TypeCode.UInt32:
                            value = BitConverter.GetBytes((uint)input);
                            return true;

                        case TypeCode.UInt64:
                            value = BitConverter.GetBytes((ulong)input);
                            return true;

                        case TypeCode.Byte:
                            value = new[] { (byte)input };
                            return true;

                        case TypeCode.DateTime:
                            if (TryConvert((DateTime)input, provider, out bytes))
                            {
                                value = bytes;
                                return true;
                            }

                            value = null;
                            return false;

                        case TypeCode.Decimal:
                            if (TryConvert((decimal)input, provider, out bytes))
                            {
                                value = bytes;
                                return true;
                            }

                            value = null;
                            return false;

                        case TypeCode.SByte:
                            value = new[] { unchecked((byte)(sbyte)input) };
                            return true;

                        case TypeCode.String:
                            if (TryConvert((string)input, provider, out bytes))
                            {
                                value = bytes;
                                return true;
                            }

                            value = null;
                            return false;

                        default:
                            if (TryConvert(input, provider, out bytes))
                            {
                                value = bytes;
                                return true;
                            }

                            break;
                    }
                }

                break;
        }

        // catch many exceptions before they happen
        if (IsNumberType(conversionType) && IsNullOrEmptyString(input))
        {
            value = Activator.CreateInstance(conversionType);
            return false;
        }

        TypeConverter? ctConverter = null;
        try
        {
            ctConverter = TypeDescriptor.GetConverter(conversionType);
            if (ctConverter is not null && ctConverter.CanConvertFrom(inputType) && !TypeConverterRejects(ctConverter, conversionType, input as string, provider as CultureInfo))
            {
                value = provider is CultureInfo cultureInfo ? ctConverter.ConvertFrom(context: null, cultureInfo, input) : ctConverter.ConvertFrom(input);
                if (IsConverted(value, conversionType))
                    return true;
            }
        }
        catch
        {
            // do nothing
        }

        try
        {
            var inputConverter = TypeDescriptor.GetConverter(inputType);
            if (inputConverter is not null && inputConverter.CanConvertTo(conversionType))
            {
                value = inputConverter.ConvertTo(context: null, provider as CultureInfo, input, conversionType);
                if (IsConverted(value, conversionType))
                    return true;
            }
        }
        catch
        {
            // do nothing
        }

        var defaultValue = conversionType.IsValueType ? Activator.CreateInstance(conversionType) : null;
        try
        {
            if (ctConverter is not null && input is not string && ctConverter.CanConvertFrom(typeof(string)))
            {
                var text = Convert.ToString(input, provider);
                if (!TypeConverterRejects(ctConverter, conversionType, text, provider as CultureInfo))
                {
                    value = ctConverter.ConvertFrom(context: null, provider as CultureInfo, text!);
                    if (IsConverted(value, conversionType))
                        return true;
                }
            }
        }
        catch
        {
            // do nothing
        }

        if (TryConvertUsingImplicitConverter(input, conversionType, provider, out value))
            return true;

        value = defaultValue;
        return false;
    }

    /// <summary>Attempts to convert a value using implicit conversion operators defined on the types.</summary>
    /// <param name="input">The value to convert.</param>
    /// <param name="conversionType">The type to convert to.</param>
    /// <param name="provider">An object that provides culture-specific formatting information.</param>
    /// <param name="value">When this method returns, contains the converted value if an implicit conversion operator was found and succeeded.</param>
    /// <returns><see langword="true"/> if an implicit conversion operator was found and did not throw; otherwise, <see langword="false"/>.</returns>
    protected virtual bool TryConvertUsingImplicitConverter(object? input, Type conversionType, IFormatProvider? provider, out object? value)
    {
        var op = GetImplicitConversion(input, conversionType);
        if (op == null)
        {
            value = default;
            return false;
        }

        try
        {
            value = op.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, [input], culture: null);
            return true;
        }
        catch
        {
            // The operator cannot convert the value
            value = default;
            return false;
        }
    }

    private static MethodInfo? GetImplicitConversion(object? input, Type conversionType)
    {
        if (input is null)
            return null;

        // The cache must not prevent a collectible assembly from being unloaded
        var inputType = input.GetType();
        if (inputType.IsCollectible || conversionType.IsCollectible)
            return ReflectionUtilities.GetImplicitConversion(input, conversionType);

        return ImplicitConversions.GetOrAdd((inputType, conversionType), static (key, input) => ReflectionUtilities.GetImplicitConversion(input, key.Target), input);
    }
}
