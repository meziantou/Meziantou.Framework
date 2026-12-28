namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>The target type of a conversion, with its length, or its precision and scale.</summary>
internal sealed record SqlDataType(Type ClrType, SqlDataTypeKind Kind = SqlDataTypeKind.Other)
{
    /// <summary>The length of a text or binary type when CAST or CONVERT does not give it.</summary>
    private const int DefaultLength = 30;

    private const int MaxLength = 8000;
    private const int MaxUnicodeLength = 4000;
    private const int MaxPrecision = 38;
    private const int DefaultPrecision = 18;

    /// <summary>The number of digits after the decimal point that a <see cref="decimal"/> can have.</summary>
    private const int MaxDecimalScale = 28;

    private const int MaxFractionalSecondDigits = 7;

    /// <summary>The number of ticks that the values of a date and time type are a multiple of.</summary>
    private long TimeUnit { get; init; } = 1;

    /// <summary>The number of characters or bytes, or <see langword="null"/> when the type has no limit.</summary>
    public int? Length { get; private init; }

    public int Precision { get; private init; }

    public int Scale { get; private init; }

    /// <param name="name">The name of the type.</param>
    /// <param name="argument1">The length, the precision, or the number of digits of the seconds.</param>
    /// <param name="argument2">The scale.</param>
    /// <param name="isMaximum">Whether the length is <c>max</c>.</param>
    public static SqlDataType Create(string name, int? argument1, int? argument2, bool isMaximum)
    {
        name = name.ToUpperInvariant();
        return name switch
        {
            "BIT" => new(typeof(bool)),
            "TINYINT" => new(typeof(byte)),
            "SMALLINT" => new(typeof(short)),
            "INT" => new(typeof(int)),
            "BIGINT" => new(typeof(long)),
            "REAL" => new(typeof(float)),
            "FLOAT" => new(argument1 is >= 1 and <= 24 ? typeof(float) : typeof(double)),
            "DECIMAL" or "NUMERIC" => CreateDecimal(name, argument1 ?? DefaultPrecision, argument2 ?? 0),
            "MONEY" => new(typeof(decimal), SqlDataTypeKind.Decimal) { Precision = 19, Scale = 4 },
            "SMALLMONEY" => new(typeof(decimal), SqlDataTypeKind.Decimal) { Precision = 10, Scale = 4 },
            "CHAR" => new(typeof(string), SqlDataTypeKind.Char) { Length = GetLength(name, argument1, MaxLength) },
            "NCHAR" => new(typeof(string), SqlDataTypeKind.NChar) { Length = GetLength(name, argument1, MaxUnicodeLength) },
            "VARCHAR" => new(typeof(string), SqlDataTypeKind.VarChar) { Length = isMaximum ? null : GetLength(name, argument1, MaxLength) },
            "NVARCHAR" => new(typeof(string), SqlDataTypeKind.NVarChar) { Length = isMaximum ? null : GetLength(name, argument1, MaxUnicodeLength) },
            "SYSNAME" => new(typeof(string), SqlDataTypeKind.NVarChar) { Length = 128 },
            "TEXT" or "NTEXT" => new(typeof(string)),
            "XML" => new(typeof(SqlXmlValue)),
            "UNIQUEIDENTIFIER" => new(typeof(Guid)),
            "DATE" => new(typeof(DateOnly)),
            "TIME" => new(typeof(TimeSpan), SqlDataTypeKind.Time) { TimeUnit = GetTimeUnit(name, argument1) },
            "DATETIMEOFFSET" => new(typeof(DateTimeOffset), SqlDataTypeKind.Time) { TimeUnit = GetTimeUnit(name, argument1) },
            "DATETIME2" => new(typeof(DateTime), SqlDataTypeKind.Time) { TimeUnit = GetTimeUnit(name, argument1) },
            "SMALLDATETIME" => new(typeof(DateTime), SqlDataTypeKind.Time) { TimeUnit = TimeSpan.TicksPerMinute },
            "DATETIME" => new(typeof(DateTime)),
            "BINARY" => new(typeof(byte[]), SqlDataTypeKind.Binary) { Length = GetLength(name, argument1, MaxLength) },
            "VARBINARY" => new(typeof(byte[]), SqlDataTypeKind.VarBinary) { Length = isMaximum ? null : GetLength(name, argument1, MaxLength) },
            "IMAGE" or "ROWVERSION" or "TIMESTAMP" => new(typeof(byte[])),
            _ => throw new TdsQueryEngineException($"SQL data type '{name}' is not supported."),
        };
    }

    /// <summary>The text of the type in the materialized queries.</summary>
    public override string ToString()
    {
        if (Length is { } length)
            return string.Create(CultureInfo.InvariantCulture, $"{ClrType}({length})");

        return Precision > 0 ? string.Create(CultureInfo.InvariantCulture, $"{ClrType}({Precision}, {Scale})") : ClrType.ToString();
    }

    /// <summary>Applies the length, or the precision and scale, to a value already converted to <see cref="ClrType"/>.</summary>
    /// <param name="value">The converted value.</param>
    /// <param name="source">The value before its conversion: a number that does not fit in a text is not truncated.</param>
    public object ApplySize(object value, object source)
    {
        return value switch
        {
            string text => ApplyLength(text, source),
            byte[] bytes => ApplyLength(bytes),
            decimal number when Kind is SqlDataTypeKind.Decimal => ApplyScale(number),
            DateTime dateTime when Kind is SqlDataTypeKind.Time => new DateTime(RoundTicks(dateTime.Ticks, DateTime.MaxValue.Ticks), dateTime.Kind),
            DateTimeOffset dateTimeOffset when Kind is SqlDataTypeKind.Time => dateTimeOffset.AddTicks(RoundTicks(dateTimeOffset.UtcTicks, DateTime.MaxValue.Ticks) - dateTimeOffset.UtcTicks),
            TimeSpan time when Kind is SqlDataTypeKind.Time => TimeSpan.FromTicks(RoundTicks(time.Ticks, TimeSpan.TicksPerDay - 1)),
            _ => value,
        };
    }

    private string ApplyLength(string text, object source)
    {
        if (Length is not { } length)
        {
            return text;
        }

        if (text.Length <= length)
        {
            return Kind is SqlDataTypeKind.Char or SqlDataTypeKind.NChar ? text.PadRight(length) : text;
        }

        switch (source)
        {
            case byte or short or int when Kind is SqlDataTypeKind.Char or SqlDataTypeKind.VarChar:
                // As SQL Server, an asterisk tells that the number is too long
                return Kind is SqlDataTypeKind.Char ? "*".PadRight(length) : "*";

            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal or float or double:
                throw CreateOverflowError();

            default:
                return text[..length];
        }
    }

    private byte[] ApplyLength(byte[] bytes)
    {
        if (Length is not { } length || bytes.Length == length || (bytes.Length < length && Kind is SqlDataTypeKind.VarBinary))
        {
            return bytes;
        }

        var result = new byte[length];
        bytes.AsSpan(0, Math.Min(length, bytes.Length)).CopyTo(result);
        return result;
    }

    private decimal ApplyScale(decimal value)
    {
        var scale = Math.Min(Scale, MaxDecimalScale);
        value = Math.Round(value, scale, MidpointRounding.AwayFromZero);
        var integerDigits = Precision - Scale;
        if (integerDigits <= MaxDecimalScale && Math.Abs(value) >= GetPowerOfTen(integerDigits))
        {
            throw CreateOverflowError();
        }

        // Adding 0.00 gives the trailing zeros of the scale to the value
        return value + new decimal(0, 0, 0, isNegative: false, (byte)scale);
    }

    private static decimal GetPowerOfTen(int exponent)
    {
        var result = 1m;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10;
        }

        return result;
    }

    /// <summary>Rounds a time to a multiple of <see cref="TimeUnit"/>, or truncates it when the result is above the maximum.</summary>
    private long RoundTicks(long ticks, long maxTicks)
    {
        var remainder = ticks % TimeUnit;
        var truncatedTicks = ticks - remainder;
        return remainder * 2 >= TimeUnit && truncatedTicks <= maxTicks - TimeUnit ? truncatedTicks + TimeUnit : truncatedTicks;
    }

    private static SqlDataType CreateDecimal(string name, int precision, int scale)
    {
        if (precision is < 1 or > MaxPrecision || scale < 0 || scale > precision)
        {
            throw new TdsQueryEngineException($"The precision and the scale of the data type '{name}' are invalid.");
        }

        return new SqlDataType(typeof(decimal), SqlDataTypeKind.Decimal) { Precision = precision, Scale = scale };
    }

    private static int GetLength(string name, int? length, int maxLength)
    {
        return length switch
        {
            null => DefaultLength,
            <= 0 => throw new TdsQueryEngineException($"The length of the data type '{name}' is invalid."),
            _ when length > maxLength => throw new TdsQueryEngineException($"The length of the data type '{name}' exceeds the maximum ({maxLength.ToString(CultureInfo.InvariantCulture)})."),
            _ => length.Value,
        };
    }

    private static long GetTimeUnit(string name, int? digits)
    {
        if (digits is < 0 or > MaxFractionalSecondDigits)
        {
            throw new TdsQueryEngineException($"The scale of the data type '{name}' is invalid.");
        }

        var result = 1L;
        for (var i = digits ?? MaxFractionalSecondDigits; i < MaxFractionalSecondDigits; i++)
        {
            result *= 10;
        }

        return result;
    }

    private static TdsQueryEngineException CreateOverflowError() => new("Arithmetic overflow error.", errorNumber: 8115);
}
