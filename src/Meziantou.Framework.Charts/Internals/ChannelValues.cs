using System.Globalization;
using System.Numerics;

namespace Meziantou.Framework.Charts;

/// <summary>
/// The values of a channel for every row of a mark, as one column: numbers, times (milliseconds since the Unix epoch,
/// UTC), durations and times of a day (milliseconds) or categories. Missing values are NaN or <see langword="null"/>.
/// </summary>
internal sealed class ChannelValues
{
    private static readonly string?[] NoCategories = [];
    private static readonly double[] NoNumbers = [];

    // The integers up to 2^53 convert to double exactly
    private const long MaxExactInteger = 1L << 53;

    // The texts of the numbers a double cannot represent, such as large 64-bit identifiers, or null when there is none
    private readonly string?[]? _exactTexts;

    // The texts of the continuous values used as categories, formatted when they are first read
    private string?[]? _categoryTexts;

    private ChannelValues(ChannelKind kind, double[] numbers, string?[] categories, string?[]? exactTexts = null)
    {
        Kind = kind;
        Numbers = numbers;
        Categories = categories;
        _exactTexts = exactTexts;
    }

    public ChannelKind Kind { get; }

    public double[] Numbers { get; }

    public string?[] Categories { get; }

    public int Count => Kind is ChannelKind.Category ? Categories.Length : Numbers.Length;

    public bool IsContinuous => Kind is not ChannelKind.Category;

    public static ChannelValues FromNumbers(double[] numbers, ChannelKind kind = ChannelKind.Number) => new(kind, numbers, NoCategories);

    public static ChannelValues FromCategories(string?[] categories) => new(ChannelKind.Category, NoNumbers, categories);

    public static ChannelValues FromObjects(IReadOnlyList<object?> values)
    {
        var kind = (ChannelKind?)null;
        foreach (var value in values)
        {
            var valueKind = GetKind(value);
            if (valueKind is null)
                continue;

            if (kind is null)
            {
                kind = valueKind;
            }
            else if (kind != valueKind)
            {
                kind = ChannelKind.Category;
                break;
            }
        }

        if (kind is ChannelKind.Category)
        {
            var categories = new string?[values.Count];
            for (var i = 0; i < categories.Length; i++)
            {
                categories[i] = ToCategory(values[i]);
            }

            return FromCategories(categories);
        }

        var numbers = new double[values.Count];
        if (kind is null or ChannelKind.Number)
        {
            string?[]? exactTexts = null;
            for (var i = 0; i < numbers.Length; i++)
            {
                numbers[i] = ToNumber(values[i]);
                if (GetExactText(values[i], numbers[i]) is { } text)
                {
                    exactTexts ??= new string?[numbers.Length];
                    exactTexts[i] = text;
                }
            }

            return new ChannelValues(ChannelKind.Number, numbers, NoCategories, exactTexts);
        }

        for (var i = 0; i < numbers.Length; i++)
        {
            numbers[i] = kind is ChannelKind.Time ? ToTime(values[i]) : ToDuration(values[i]);
        }

        return FromNumbers(numbers, kind.Value);
    }

    /// <summary>Joins channels, some of which may be missing, into a channel of the kind their values share, or of categories when they do not share one.</summary>
    public static ChannelValues Concat(IReadOnlyList<(ChannelValues? Channel, int Count)> parts)
    {
        // The kind of a channel without any value means nothing: it only has missing values
        ChannelKind? kind = null;
        foreach (var (channel, _) in parts)
        {
            if (channel is null || !channel.HasValues())
                continue;

            if (kind is null)
            {
                kind = channel.Kind;
            }
            else if (kind != channel.Kind)
            {
                kind = ChannelKind.Category;
                break;
            }
        }

        var count = parts.Sum(part => part.Count);
        var offset = 0;
        if (kind is ChannelKind.Category)
        {
            var categories = new string?[count];
            foreach (var (channel, length) in parts)
            {
                channel?.ToCategorical().Categories.CopyTo(categories, offset);
                offset += length;
            }

            return FromCategories(categories);
        }

        var numbers = new double[count];
        string?[]? exactTexts = null;
        foreach (var (channel, length) in parts)
        {
            if (channel is null or { Kind: ChannelKind.Category })
            {
                numbers.AsSpan(offset, length).Fill(double.NaN);
            }
            else
            {
                channel.Numbers.CopyTo(numbers, offset);
                if (channel._exactTexts is { } texts)
                {
                    exactTexts ??= new string?[count];
                    texts.CopyTo(exactTexts, offset);
                }
            }

            offset += length;
        }

        return new ChannelValues(kind ?? ChannelKind.Number, numbers, NoCategories, exactTexts);
    }

    private bool HasValues()
    {
        for (var i = 0; i < Count; i++)
        {
            if (!IsMissing(i))
                return true;
        }

        return false;
    }

    public bool IsMissing(int index) => Kind is ChannelKind.Category ? Categories[index] is null : double.IsNaN(Numbers[index]);

    public double GetNumber(int index) => Kind is ChannelKind.Category ? double.NaN : Numbers[index];

    public string? GetCategory(int index)
    {
        if (Kind is ChannelKind.Category)
            return Categories[index];

        var number = Numbers[index];
        if (double.IsNaN(number))
            return null;

        // The category of a row is read several times: to find the categories of a scale, then to place each shape
        _categoryTexts ??= new string?[Numbers.Length];
        return _categoryTexts[index] ??= Kind switch
        {
            ChannelKind.Time => TimeFormats.FormatCategory(number),
            ChannelKind.Duration => DurationFormats.FormatCategory(number),
            ChannelKind.TimeOfDay => DurationFormats.FormatTimeOfDay(number),
            _ => _exactTexts?[index] ?? FormatNumberCategory(number),
        };
    }

    /// <summary>A key that identifies the value of a row: continuous values are compared exactly, and the positive and negative zeros are the same value.</summary>
    public (double Number, string? Category) GetGroupKey(int index) => IsContinuous ? (Numbers[index], _exactTexts?[index]) : (double.NaN, Categories[index]);

    /// <summary>The values as categories: numbers used to group rows, such as years, are names, not quantities.</summary>
    public ChannelValues ToCategorical()
    {
        if (Kind is ChannelKind.Category)
            return this;

        var categories = new string?[Count];
        for (var i = 0; i < categories.Length; i++)
        {
            categories[i] = GetCategory(i);
        }

        return FromCategories(categories);
    }

    public ChannelValues Select(IReadOnlyList<int> indices)
    {
        if (Kind is ChannelKind.Category)
        {
            var categories = new string?[indices.Count];
            for (var i = 0; i < categories.Length; i++)
            {
                categories[i] = Categories[indices[i]];
            }

            return FromCategories(categories);
        }

        var numbers = new double[indices.Count];
        for (var i = 0; i < numbers.Length; i++)
        {
            numbers[i] = Numbers[indices[i]];
        }

        string?[]? exactTexts = null;
        if (_exactTexts is not null)
        {
            exactTexts = new string?[indices.Count];
            for (var i = 0; i < exactTexts.Length; i++)
            {
                exactTexts[i] = _exactTexts[indices[i]];
            }
        }

        return new ChannelValues(Kind, numbers, NoCategories, exactTexts);
    }

    /// <summary>A number used as a category, such as a year: all the digits of an integer under 10^21, else the shortest text that round-trips, without thousands separators. The positive and negative zeros are the same category.</summary>
    internal static string FormatNumberCategory(double value)
    {
        if (value is 0)
            return "0";

        // From 10^15, a double is written with an exponent. As an identifier, it is the same category as the same long.
        if (Math.Abs(value) is >= 1e15 and < 1e21 && Math.Floor(value) == value)
            return ((Int128)value).ToString(CultureInfo.InvariantCulture);

        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Returns the text of a number that is not the one of its conversion to <see cref="double"/>, or <see langword="null"/> when the conversion keeps the number: <c>1</c>, <c>1L</c>, <c>1.0</c> and <c>1.0m</c> are the same category.</summary>
    private static string? GetExactText(object? value, double number)
    {
        return value switch
        {
            long l when l is < -MaxExactInteger or > MaxExactInteger => Get(l, number),
            ulong ul when ul is > MaxExactInteger => Get(ul, number),
            Int128 i128 => Get(i128, number),
            UInt128 u128 => Get(u128, number),
            BigInteger big => Get(big, number),
            decimal m => IsExactDecimal(m) ? null : Get(m, number),
#if NET11_0_OR_GREATER
            Decimal64 d64 when Decimal64.IsFinite(d64) => Get(d64, number),
            Decimal128 d128 when Decimal128.IsFinite(d128) => Get(d128, number),
#endif
            _ => null,
        };

        static string? Get<TNumber>(TNumber value, double number)
            where TNumber : INumberBase<TNumber>
        {
            if (double.IsFinite(number) && TNumber.TryParse(FormatNumberCategory(number), NumberStyles.Float, CultureInfo.InvariantCulture, out var converted) && converted == value)
                return null;

            // 1.50 is 1.5, as for the numbers a double represents
            var text = value.ToString(format: null, CultureInfo.InvariantCulture);
            return text.Contains('.', StringComparison.Ordinal) && !text.Contains('E', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;
        }

        // A double keeps the numbers of 15 digits
        static bool IsExactDecimal(decimal value)
        {
            Span<int> bits = stackalloc int[4];
            decimal.GetBits(value, bits);
            return bits[2] is 0 && (((ulong)(uint)bits[1] << 32) | (uint)bits[0]) <= 999_999_999_999_999;
        }
    }

    internal static ChannelKind? GetKind(object? value)
    {
        return value switch
        {
            null => null,
            double d when double.IsNaN(d) => null,
            float f when float.IsNaN(f) => null,
            Half h when Half.IsNaN(h) => null,
#if NET11_0_OR_GREATER
            BFloat16 b when BFloat16.IsNaN(b) => null,
            Decimal32 d32 when Decimal32.IsNaN(d32) => null,
            Decimal64 d64 when Decimal64.IsNaN(d64) => null,
            Decimal128 d128 when Decimal128.IsNaN(d128) => null,
            BFloat16 or Decimal32 or Decimal64 or Decimal128 => ChannelKind.Number,
#endif
            double or float or decimal or int or long or short or byte or sbyte or uint or ulong or ushort or Half or Int128 or UInt128 or BigInteger => ChannelKind.Number,
            DateTime or DateTimeOffset or DateOnly => ChannelKind.Time,
            TimeSpan => ChannelKind.Duration,
            TimeOnly => ChannelKind.TimeOfDay,
            _ => ChannelKind.Category,
        };
    }

    internal static double ToNumber(object? value)
    {
        return value switch
        {
            null => double.NaN,
            double d => d,
            float f => f,
            decimal m => (double)m,
            int i => i,
            long l => l,
            short s => s,
            byte b => b,
            sbyte sb => sb,
            uint ui => ui,
            ulong ul => ul,
            ushort us => us,
            Half h => (double)h,
            Int128 i128 => (double)i128,
            UInt128 u128 => (double)u128,
            BigInteger big => (double)big,
#if NET11_0_OR_GREATER
            BFloat16 b => (double)b,
            Decimal32 d32 => (double)d32,
            Decimal64 d64 => (double)d64,
            Decimal128 d128 => (double)d128,
#endif
            _ => double.NaN,
        };
    }

    /// <summary>Converts a time to milliseconds since the Unix epoch. A <see cref="DateTime"/> is used as it is, whatever its kind: converting a local time would give a different chart in each time zone.</summary>
    internal static double ToTime(object? value)
    {
        return value switch
        {
            DateTimeOffset offset => TimeFormats.ToMilliseconds(offset.UtcDateTime),
            DateTime dateTime => TimeFormats.ToMilliseconds(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
            DateOnly date => TimeFormats.ToMilliseconds(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
            _ => double.NaN,
        };
    }

    internal static double ToDuration(object? value)
    {
        return value switch
        {
            TimeSpan duration => duration.Ticks / (double)TimeSpan.TicksPerMillisecond,
            TimeOnly time => time.Ticks / (double)TimeSpan.TicksPerMillisecond,
            _ => double.NaN,
        };
    }

    internal static string? ToCategory(object? value)
    {
        return value switch
        {
            null => null,
            string s => s,
            double d when double.IsNaN(d) => null,
            float f when float.IsNaN(f) => null,
            Half h when Half.IsNaN(h) => null,
#if NET11_0_OR_GREATER
            BFloat16 b when BFloat16.IsNaN(b) => null,
            Decimal32 d32 when Decimal32.IsNaN(d32) => null,
            Decimal64 d64 when Decimal64.IsNaN(d64) => null,
            Decimal128 d128 when Decimal128.IsNaN(d128) => null,
            BFloat16 or Decimal32 or Decimal64 or Decimal128 => FormatNumber(value),
#endif
            double or float or decimal or int or long or short or byte or sbyte or uint or ulong or ushort or Half or Int128 or UInt128 or BigInteger => FormatNumber(value),
            DateTime or DateTimeOffset or DateOnly => TimeFormats.FormatCategory(ToTime(value)),
            TimeSpan => DurationFormats.FormatCategory(ToDuration(value)),
            TimeOnly => DurationFormats.FormatTimeOfDay(ToDuration(value)),
            bool b => b ? "true" : "false",
            IFormattable formattable => formattable.ToString(format: null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };

        static string FormatNumber(object value)
        {
            var number = ToNumber(value);
            return GetExactText(value, number) ?? FormatNumberCategory(number);
        }
    }
}
