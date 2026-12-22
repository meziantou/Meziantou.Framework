using System.Runtime.CompilerServices;
using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv;

/// <summary>The value of a column of a <see cref="CsvRecord"/>. It is valid until the next record is read.</summary>
public readonly ref struct CsvField
{
    private const int IsQuotedFlag = int.MinValue;

    private readonly CsvParser<char>? _parser;

    // The value is in the registers of the loops that read the values: the JIT keeps a struct of up to 4 fields there, not one that also has the raw
    // span. The raw span is found again from the parser, whose current record is the one of the value.
    private readonly int _columnIndexAndIsQuoted;

    internal CsvField(CsvParser<char> parser, int columnIndex, ReadOnlySpan<char> value, bool isQuoted)
    {
        _parser = parser;
        _columnIndexAndIsQuoted = columnIndex | (isQuoted ? IsQuotedFlag : 0);
        Span = value;
    }

    /// <summary>Gets the 0-based index of the column.</summary>
    public int ColumnIndex => _columnIndexAndIsQuoted & ~IsQuotedFlag;

    /// <summary>Gets the value, without its quotes, with escaped quotes unescaped and trimmed as <see cref="CsvReaderOptions.Trim"/> says.</summary>
    public ReadOnlySpan<char> Span { get; }

    /// <summary>Gets the text of the value, as it is in the data.</summary>
    public ReadOnlySpan<char> RawSpan => _parser is null ? default : _parser.GetRawValue(ColumnIndex);

    /// <summary>Gets a value indicating whether the value is quoted in the data.</summary>
    public bool IsQuoted => (_columnIndexAndIsQuoted & IsQuotedFlag) != 0;

    /// <summary>Gets a value indicating whether the value is empty.</summary>
    public bool IsEmpty => Span.IsEmpty;

    /// <summary>Gets the value as a string.</summary>
    /// <returns>The value.</returns>
    public override string ToString() => _parser is null ? "" : _parser.GetString(Span, ColumnIndex);

    /// <summary>Parses the value with <see cref="CsvReaderOptions.FormatProvider"/>.</summary>
    /// <typeparam name="T">The type to parse the value to.</typeparam>
    /// <returns>The parsed value.</returns>
    /// <exception cref="CsvException">The value is not valid for <typeparamref name="T"/>.</exception>
    public T Parse<T>()
        where T : ISpanParsable<T>
    {
        if (TryParse<T>(out var result))
            return result;

        throw CreateParseException(_parser, Span, _columnIndexAndIsQuoted, typeof(T));
    }

    /// <summary>Tries to parse the value with <see cref="CsvReaderOptions.FormatProvider"/>.</summary>
    /// <typeparam name="T">The type to parse the value to.</typeparam>
    /// <param name="result">The parsed value.</param>
    /// <returns><see langword="true"/> when the value is valid for <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
    public bool TryParse<T>([MaybeNullWhen(false)] out T result)
        where T : ISpanParsable<T>
    {
        if (InvariantFloatingPoint.IsSupported<T>())
        {
            if ((_parser is null || _parser.IsInvariantFormat) && InvariantFloatingPoint.TryParse(Span, out result))
                return true;

            return TryParseWithFormatProvider(Span, GetFormatProvider(_parser), out result);
        }

        return T.TryParse(Span, GetFormatProvider(_parser), out result);
    }

    // Not inlined, so that the loop that parses the values keeps the registers of the fast path
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseWithFormatProvider<T>(ReadOnlySpan<char> value, IFormatProvider formatProvider, [MaybeNullWhen(false)] out T result)
        where T : ISpanParsable<T>
    {
        return T.TryParse(value, formatProvider, out result);
    }

    /// <summary>Parses the value as the name or the number of a member of an enumeration.</summary>
    /// <remarks>When the enumeration does not have the <see cref="FlagsAttribute"/>, a list of names and the number of no member are not valid.</remarks>
    /// <typeparam name="TEnum">The type of the enumeration.</typeparam>
    /// <param name="ignoreCase"><see langword="true"/> to ignore the case of the name.</param>
    /// <returns>The parsed value.</returns>
    /// <exception cref="CsvException">The value is not valid for <typeparamref name="TEnum"/>.</exception>
    public TEnum ParseEnum<TEnum>(bool ignoreCase = true)
        where TEnum : struct, Enum
    {
        if (CsvEnum.TryParse<TEnum>(Span, ignoreCase, allowUndefinedValues: false, out var result))
            return result;

        throw CreateParseException(_parser, Span, _columnIndexAndIsQuoted, typeof(TEnum));
    }

    // The helpers are static: a call that gets the address of the field would keep it in memory in the loops that read the values
    private static IFormatProvider GetFormatProvider(CsvParser<char>? parser) => parser?.FormatProvider ?? CultureInfo.InvariantCulture;

    private static CsvException CreateParseException(CsvParser<char>? parser, ReadOnlySpan<char> value, int columnIndexAndIsQuoted, Type type)
    {
        var message = $"The value '{CsvErrorText.Truncate(value)}' is not a valid {type.Name}.";
        return parser is null ? new CsvException(message) : parser.CreateException(message, columnIndexAndIsQuoted & ~IsQuotedFlag);
    }
}
