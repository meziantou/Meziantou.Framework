using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using static Meziantou.Framework.Geo.Internals.Parquet.ParquetMetadata;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// A leaf column of the schema of a Parquet file: its path, its levels, its physical type, and the conversion of its
/// values to the .NET type of its logical type.
/// </summary>
internal sealed class ParquetColumn
{
    public const int Boolean = 0;
    public const int Int32 = 1;
    public const int Int64 = 2;
    public const int Int96 = 3;
    public const int Float = 4;
    public const int Double = 5;
    public const int ByteArray = 6;
    public const int FixedLenByteArray = 7;

    // The legacy converted types (ConvertedType of parquet.thrift)
    private const int ConvertedUtf8 = 0;
    private const int ConvertedEnum = 4;
    private const int ConvertedDecimal = 5;
    private const int ConvertedDate = 6;
    private const int ConvertedTimeMillis = 7;
    private const int ConvertedTimeMicros = 8;
    private const int ConvertedTimestampMillis = 9;
    private const int ConvertedTimestampMicros = 10;
    private const int ConvertedUInt8 = 11;
    private const int ConvertedUInt16 = 12;
    private const int ConvertedUInt32 = 13;
    private const int ConvertedUInt64 = 14;
    private const int ConvertedInt8 = 15;
    private const int ConvertedInt16 = 16;
    private const int ConvertedJson = 19;

    // Longer unscaled decimals (about 1,200 digits) are not data: their text would take a time quadratic in their length
    private const int MaxDecimalBitLength = 4096;

    private static readonly DateTime UnixEpoch = DateTime.UnixEpoch;

    private readonly ValueKind _kind;
    private readonly int _scale;
    private readonly bool _isUtc;

    public ParquetColumn(string[] path, SchemaElement element, int maxDefinitionLevel, int maxRepetitionLevel)
    {
        Path = path;
        Name = element.Name;
        PhysicalType = element.Type ?? throw new FormatException($"The column '{FullName}' of the Parquet file has no type.");
        TypeLength = element.TypeLength;
        MaxDefinitionLevel = maxDefinitionLevel;
        MaxRepetitionLevel = maxRepetitionLevel;
        if (PhysicalType is FixedLenByteArray && TypeLength <= 0)
            throw new FormatException($"The column '{FullName}' of the Parquet file has no length.");

        (_kind, _scale, _isUtc) = GetKind(element);
    }

    private enum ValueKind
    {
        Physical,
        String,
        Date,
        TimeMillis,
        TimeMicros,
        TimeNanos,
        TimestampMillis,
        TimestampMicros,
        TimestampNanos,
        Decimal,
        Int8,
        Int16,
        UInt8,
        UInt16,
        UInt32,
        UInt64,
        Uuid,
        Float16,
    }

    public string[] Path { get; }

    public string Name { get; }

    /// <summary>Gets the path as text, for the messages of the errors.</summary>
    public string FullName => string.Join('.', Path);

    public int PhysicalType { get; }

    public int TypeLength { get; }

    public int MaxDefinitionLevel { get; }

    public int MaxRepetitionLevel { get; }

    /// <summary>Gets a value that indicates whether the values are bytes without another meaning, such as a string or a decimal.</summary>
    public bool IsBinary => PhysicalType is ByteArray or FixedLenByteArray && _kind is ValueKind.Physical;

    /// <summary>Gets the number of bytes of a value of a column that is neither BOOLEAN nor BYTE_ARRAY.</summary>
    public int GetWidth() => PhysicalType switch
    {
        Int32 or Float => 4,
        Int64 or Double => 8,
        Int96 => 12,
        FixedLenByteArray => TypeLength,
        _ => throw new FormatException($"The physical type {PhysicalType} of the column '{FullName}' of the Parquet file is not valid."),
    };

    /// <summary>Reads the length of a BYTE_ARRAY value of the PLAIN encoding, which is before its bytes, and checks that the data has them.</summary>
    public int ReadPlainLength(ReadOnlySpan<byte> data, int position)
    {
        if (data.Length - position < 4)
            throw CreateTruncatedException();

        var length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
        if (length < 0 || length > data.Length - position - 4)
            throw CreateTruncatedException();

        return length;
    }

    public FormatException CreateTruncatedException() => new($"A page of the column '{FullName}' of the Parquet file is truncated.");

    public object FromFixedWidth(ReadOnlySpan<byte> value, ParquetBytesConverter convertBytes) => PhysicalType switch
    {
        Int32 => FromInt32(BinaryPrimitives.ReadInt32LittleEndian(value)),
        Int64 => FromInt64(BinaryPrimitives.ReadInt64LittleEndian(value)),
        Float => FromFloat(BinaryPrimitives.ReadSingleLittleEndian(value)),
        Double => FromDouble(BinaryPrimitives.ReadDoubleLittleEndian(value)),
        Int96 => FromInt96(value),
        _ => convertBytes(value),
    };

    public static object FromBoolean(bool value) => value;

    public object FromInt32(int value) => _kind switch
    {
        ValueKind.Int8 => (sbyte)value,
        ValueKind.Int16 => (short)value,
        ValueKind.UInt8 => (byte)value,
        ValueKind.UInt16 => (ushort)value,
        ValueKind.UInt32 => (uint)value,
        ValueKind.Date => ToDate(value),
        ValueKind.TimeMillis => ToTime(value * TimeSpan.TicksPerMillisecond),
        ValueKind.Decimal => ToDecimal(value),
        _ => value,
    };

    public object FromInt64(long value) => _kind switch
    {
        ValueKind.UInt64 => (ulong)value,
        ValueKind.UInt32 => (uint)value,
        // The values out of range stay out of range, without an overflow
        ValueKind.TimeMicros => ToTime(Math.Clamp(value, -1, TimeSpan.TicksPerDay) * TimeSpan.TicksPerMicrosecond),
        ValueKind.TimeNanos => ToTime(NanosecondsToTicks(value)),
        ValueKind.TimestampMillis => ToDateTime(MultiplyTicks(value, TimeSpan.TicksPerMillisecond)),
        ValueKind.TimestampMicros => ToDateTime(MultiplyTicks(value, TimeSpan.TicksPerMicrosecond)),
        ValueKind.TimestampNanos => ToDateTime(NanosecondsToTicks(value)),
        ValueKind.Decimal => ToDecimal(value),
        _ => value,
    };

    public static object FromFloat(float value) => value;

    public static object FromDouble(double value) => value;

    // The deprecated timestamps of Impala: the nanoseconds of the day, then the Julian day
    public static object FromInt96(ReadOnlySpan<byte> value)
    {
        var nanoseconds = BinaryPrimitives.ReadInt64LittleEndian(value);
        var julianDay = BinaryPrimitives.ReadInt32LittleEndian(value[8..]);
        const int UnixEpochJulianDay = 2_440_588;

        // The nanoseconds are at most 107 days, so the sum does not overflow for a day that a DateTime can hold
        var dayTicks = MultiplyTicks((long)julianDay - UnixEpochJulianDay, TimeSpan.TicksPerDay);
        return ToDateTime(dayTicks + NanosecondsToTicks(nanoseconds), isUtc: true);
    }

    public object FromBytes(ReadOnlySpan<byte> value) => _kind switch
    {
        ValueKind.String => Encoding.UTF8.GetString(value),
        ValueKind.Decimal => ToDecimal(new BigInteger(value, isUnsigned: false, isBigEndian: true)),
        ValueKind.Uuid when value.Length is 16 => new Guid(value, bigEndian: true),
        ValueKind.Float16 when value.Length is 2 => BinaryPrimitives.ReadHalfLittleEndian(value),
        _ => value.ToArray(),
    };

    private static DateOnly ToDate(int daysSinceEpoch)
    {
        var dayNumber = (long)DateOnly.FromDateTime(UnixEpoch).DayNumber + daysSinceEpoch;
        if (dayNumber < 0 || dayNumber > DateOnly.MaxValue.DayNumber)
            throw new FormatException("A date of the Parquet file is out of range.");

        return DateOnly.FromDayNumber((int)dayNumber);
    }

    private static TimeOnly ToTime(long ticks) => ticks is >= 0 and < TimeSpan.TicksPerDay ? new TimeOnly(ticks) : throw new FormatException("A time of the Parquet file is out of range.");

    private DateTime ToDateTime(long ticks) => ToDateTime(ticks, _isUtc);

    // The tick that contains the nanosecond: the division rounds down, also before the epoch
    private static long NanosecondsToTicks(long nanoseconds) => (nanoseconds / 100) - (nanoseconds % 100 < 0 ? 1 : 0);

    // Twice the range of DateTime, so that the ticks can still be added to the epoch or to a time of the day
    private static long MultiplyTicks(long value, long ticks)
    {
        var limit = 2 * DateTime.MaxValue.Ticks / ticks;
        if (value < -limit || value > limit)
            throw new FormatException("A timestamp of the Parquet file is out of range.");

        return value * ticks;
    }

    private static DateTime ToDateTime(long ticks, bool isUtc)
    {
        var result = UnixEpoch.Ticks + ticks;
        if (result < DateTime.MinValue.Ticks || result > DateTime.MaxValue.Ticks)
            throw new FormatException("A timestamp of the Parquet file is out of range.");

        return new DateTime(result, isUtc ? DateTimeKind.Utc : DateTimeKind.Unspecified);
    }

    // A decimal of up to 28 digits after the point and 96 bits, else the nearest double
    private object ToDecimal(BigInteger unscaled)
    {
        if (_scale is >= 0 and <= 28 && BigInteger.Abs(unscaled) < BigInteger.One << 96)
        {
            var magnitude = BigInteger.Abs(unscaled);
            var low = (int)(uint)(magnitude & uint.MaxValue);
            var middle = (int)(uint)((magnitude >> 32) & uint.MaxValue);
            var high = (int)(uint)((magnitude >> 64) & uint.MaxValue);
            return new decimal(low, middle, high, unscaled.Sign < 0, (byte)_scale);
        }

        if (unscaled.GetBitLength() > MaxDecimalBitLength)
            throw new FormatException("A decimal of the Parquet file is out of range.");

        // The parser rounds once, to the nearest double; a multiplication by a power of 10 rounds several times
        return double.Parse(string.Create(CultureInfo.InvariantCulture, $"{unscaled}E{-(long)_scale}"), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static (ValueKind Kind, int Scale, bool IsUtc) GetKind(SchemaElement element)
    {
        if (element.LogicalType is { } logicalType)
        {
            switch (logicalType.Kind)
            {
                case LogicalType.String or LogicalType.Enum or LogicalType.Json:
                    return (ValueKind.String, 0, false);
                case LogicalType.Decimal:
                    return (ValueKind.Decimal, logicalType.Scale, false);
                case LogicalType.Date:
                    return (ValueKind.Date, 0, false);
                case LogicalType.Uuid:
                    return (ValueKind.Uuid, 0, false);
                case LogicalType.Float16:
                    return (ValueKind.Float16, 0, false);
                case LogicalType.Time:
                    return (logicalType.TimeUnit switch
                    {
                        LogicalType.Millis => ValueKind.TimeMillis,
                        LogicalType.Micros => ValueKind.TimeMicros,
                        _ => ValueKind.TimeNanos,
                    }, 0, false);
                case LogicalType.Timestamp:
                    return (logicalType.TimeUnit switch
                    {
                        LogicalType.Millis => ValueKind.TimestampMillis,
                        LogicalType.Micros => ValueKind.TimestampMicros,
                        _ => ValueKind.TimestampNanos,
                    }, 0, logicalType.IsAdjustedToUtc);
                case LogicalType.Integer:
                    return ((logicalType.BitWidth, logicalType.IsSigned) switch
                    {
                        (8, true) => ValueKind.Int8,
                        (16, true) => ValueKind.Int16,
                        (8, false) => ValueKind.UInt8,
                        (16, false) => ValueKind.UInt16,
                        (32, false) => ValueKind.UInt32,
                        (64, false) => ValueKind.UInt64,
                        _ => ValueKind.Physical,
                    }, 0, false);
            }
        }

        // The legacy timestamps are adjusted to UTC
        return (element.ConvertedType switch
        {
            ConvertedUtf8 or ConvertedEnum or ConvertedJson => ValueKind.String,
            ConvertedDecimal => ValueKind.Decimal,
            ConvertedDate => ValueKind.Date,
            ConvertedTimeMillis => ValueKind.TimeMillis,
            ConvertedTimeMicros => ValueKind.TimeMicros,
            ConvertedTimestampMillis => ValueKind.TimestampMillis,
            ConvertedTimestampMicros => ValueKind.TimestampMicros,
            ConvertedUInt8 => ValueKind.UInt8,
            ConvertedUInt16 => ValueKind.UInt16,
            ConvertedUInt32 => ValueKind.UInt32,
            ConvertedUInt64 => ValueKind.UInt64,
            ConvertedInt8 => ValueKind.Int8,
            ConvertedInt16 => ValueKind.Int16,
            _ => ValueKind.Physical,
        }, element.Scale, element.ConvertedType is ConvertedTimestampMillis or ConvertedTimestampMicros);
    }
}
