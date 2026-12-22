using System.Runtime.CompilerServices;
using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv;

/// <summary>The value of a column of a <see cref="Utf8CsvRecord"/>. It is valid until the next record is read.</summary>
public readonly ref struct Utf8CsvField
{
    private const int IsQuotedFlag = int.MinValue;

    private readonly CsvParser<byte>? _parser;

    // The value is in the registers of the loops that read the values: the JIT keeps a struct of up to 4 fields there, not one that also has the raw
    // span. The raw span is found again from the parser, whose current record is the one of the value.
    private readonly int _columnIndexAndIsQuoted;

    internal Utf8CsvField(CsvParser<byte> parser, int columnIndex, ReadOnlySpan<byte> value, bool isQuoted)
    {
        _parser = parser;
        _columnIndexAndIsQuoted = columnIndex | (isQuoted ? IsQuotedFlag : 0);
        Utf8Span = value;
    }

    /// <summary>Gets the 0-based index of the column.</summary>
    public int ColumnIndex => _columnIndexAndIsQuoted & ~IsQuotedFlag;

    /// <summary>Gets the UTF-8 bytes of the value, without its quotes, with escaped quotes unescaped and trimmed as <see cref="CsvReaderOptions.Trim"/> says.</summary>
    public ReadOnlySpan<byte> Utf8Span { get; }

    /// <summary>Gets the UTF-8 bytes of the value, as they are in the data.</summary>
    public ReadOnlySpan<byte> RawUtf8Span => _parser is null ? default : _parser.GetRawValue(ColumnIndex);

    /// <summary>Gets a value indicating whether the value is quoted in the data.</summary>
    public bool IsQuoted => (_columnIndexAndIsQuoted & IsQuotedFlag) != 0;

    /// <summary>Gets a value indicating whether the value is empty.</summary>
    public bool IsEmpty => Utf8Span.IsEmpty;

    /// <summary>Gets the value as a string. Invalid UTF-8 sequences are replaced with U+FFFD.</summary>
    /// <returns>The value.</returns>
    public override string ToString() => _parser is null ? "" : _parser.GetString(Utf8Span, ColumnIndex);

    /// <summary>Parses the UTF-8 bytes of the value with <see cref="CsvReaderOptions.FormatProvider"/>.</summary>
    /// <typeparam name="T">The type to parse the value to.</typeparam>
    /// <returns>The parsed value.</returns>
    /// <exception cref="CsvException">The value is not valid for <typeparamref name="T"/>.</exception>
    /// <remarks>Use <see cref="ParseUtf16{T}"/> for the types that cannot parse UTF-8, such as <see cref="DateTime"/>.</remarks>
    public T Parse<T>()
        where T : IUtf8SpanParsable<T>
    {
        if (TryParse<T>(out var result))
            return result;

        throw CreateParseException(_parser, Utf8Span, _columnIndexAndIsQuoted, typeof(T));
    }

    /// <summary>Tries to parse the UTF-8 bytes of the value with <see cref="CsvReaderOptions.FormatProvider"/>.</summary>
    /// <typeparam name="T">The type to parse the value to.</typeparam>
    /// <param name="result">The parsed value.</param>
    /// <returns><see langword="true"/> when the value is valid for <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
    public bool TryParse<T>([MaybeNullWhen(false)] out T result)
        where T : IUtf8SpanParsable<T>
    {
        if (InvariantFloatingPoint.IsSupported<T>())
        {
            if ((_parser is null || _parser.IsInvariantFormat) && InvariantFloatingPoint.TryParse(Utf8Span, out result))
                return true;

            return TryParseWithFormatProvider(Utf8Span, GetFormatProvider(_parser), out result);
        }

        return T.TryParse(Utf8Span, GetFormatProvider(_parser), out result);
    }

    // Not inlined, so that the loop that parses the values keeps the registers of the fast path
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseWithFormatProvider<T>(ReadOnlySpan<byte> value, IFormatProvider formatProvider, [MaybeNullWhen(false)] out T result)
        where T : IUtf8SpanParsable<T>
    {
        return T.TryParse(value, formatProvider, out result);
    }

    /// <summary>Decodes the value to UTF-16 and parses it with <see cref="CsvReaderOptions.FormatProvider"/>.</summary>
    /// <typeparam name="T">The type to parse the value to.</typeparam>
    /// <returns>The parsed value.</returns>
    /// <exception cref="CsvException">The value is not valid for <typeparamref name="T"/>.</exception>
    public T ParseUtf16<T>()
        where T : ISpanParsable<T>
    {
        if (TryParseUtf16<T>(out var result))
            return result;

        throw CreateParseException(_parser, Utf8Span, _columnIndexAndIsQuoted, typeof(T));
    }

    /// <summary>Decodes the value to UTF-16 and tries to parse it with <see cref="CsvReaderOptions.FormatProvider"/>.</summary>
    /// <typeparam name="T">The type to parse the value to.</typeparam>
    /// <param name="result">The parsed value.</param>
    /// <returns><see langword="true"/> when the value is valid for <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
    public bool TryParseUtf16<T>([MaybeNullWhen(false)] out T result)
        where T : ISpanParsable<T>
    {
        Span<char> buffer = unsafe(stackalloc char[Utf8Transcoder.StackBufferSize]);
        var chars = Utf8Transcoder.Decode(Utf8Span, buffer, out var rented);
        try
        {
            return T.TryParse(chars, GetFormatProvider(_parser), out result);
        }
        finally
        {
            Utf8Transcoder.Return(rented);
        }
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
        Span<char> buffer = unsafe(stackalloc char[Utf8Transcoder.StackBufferSize]);
        var chars = Utf8Transcoder.Decode(Utf8Span, buffer, out var rented);
        try
        {
            if (CsvEnum.TryParse<TEnum>(chars, ignoreCase, allowUndefinedValues: false, out var result))
                return result;
        }
        finally
        {
            Utf8Transcoder.Return(rented);
        }

        throw CreateParseException(_parser, Utf8Span, _columnIndexAndIsQuoted, typeof(TEnum));
    }

    // The helpers are static: a call that gets the address of the field would keep it in memory in the loops that read the values
    private static IFormatProvider GetFormatProvider(CsvParser<byte>? parser) => parser?.FormatProvider ?? CultureInfo.InvariantCulture;

    private static CsvException CreateParseException(CsvParser<byte>? parser, ReadOnlySpan<byte> value, int columnIndexAndIsQuoted, Type type)
    {
        var message = $"The value '{CsvErrorText.Truncate(value)}' is not a valid {type.Name}.";
        return parser is null ? new CsvException(message) : parser.CreateException(message, columnIndexAndIsQuoted & ~IsQuotedFlag);
    }
}
