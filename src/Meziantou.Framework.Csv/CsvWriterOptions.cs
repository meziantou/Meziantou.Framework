namespace Meziantou.Framework.Csv;

/// <summary>Options that control how <see cref="CsvWriter"/> and <see cref="Utf8CsvWriter"/> write CSV data.</summary>
/// <remarks>The options are immutable. Use a <see langword="with"/> expression to create a copy with other values.</remarks>
public sealed record CsvWriterOptions
{
    internal const int DefaultBufferSize = 16 * 1024;

    /// <summary>Gets the default options: comma separator, double quote, <c>\r\n</c> line terminator, values quoted as needed.</summary>
    public static CsvWriterOptions Default { get; } = new();

    /// <summary>Gets the character that separates the values of a row. Default is <c>,</c>.</summary>
    /// <remarks><see cref="Utf8CsvWriter"/> requires an ASCII separator.</remarks>
    public char Separator { get; init; } = CsvReaderOptions.DefaultSeparator;

    /// <summary>Gets the character that quotes values. Default is <c>"</c>. When <see langword="null"/>, values are never quoted.</summary>
    /// <remarks><see cref="Utf8CsvWriter"/> requires an ASCII quote character.</remarks>
    public char? Quote { get; init; } = CsvReaderOptions.DefaultQuote;

    /// <summary>Gets the string written at the end of each row. Default is <c>\r\n</c>, as in RFC 4180.</summary>
    public string NewLine { get; init; } = "\r\n";

    /// <summary>Gets the character that starts a comment line for the readers of the data, or <see langword="null"/> when the data has no comments. Default is <see langword="null"/>.</summary>
    /// <remarks>
    /// The first value of a row is quoted when it starts with this character, so that the row does not read back as a comment. When values cannot be quoted,
    /// because <see cref="Quote"/> is <see langword="null"/> or <see cref="QuoteMode"/> is <see cref="CsvQuoteMode.Never"/>, writing such a value throws a
    /// <see cref="CsvException"/>. The writer does not write comments. <see cref="Utf8CsvWriter"/> requires an ASCII comment character.
    /// </remarks>
    public char? CommentCharacter { get; init; }

    /// <summary>Gets when values are quoted. Default is <see cref="CsvQuoteMode.AsNeeded"/>.</summary>
    public CsvQuoteMode QuoteMode { get; init; }

    /// <summary>Gets a value indicating whether text values that a spreadsheet would run as a formula are escaped. Default is <see langword="false"/>.</summary>
    /// <remarks>
    /// When <see langword="true"/>, a text value that starts with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a tab or a carriage return is prefixed with
    /// a single quote, which prevents CSV injection when the file is opened in a spreadsheet. Values written from numbers and other formattable values
    /// are not escaped. When <see cref="Quote"/> is a single quote, an escaped value is always quoted and its prefix is doubled, so that it reads
    /// back with the prefix. When <see cref="Separator"/> is a single quote, or when <see cref="NewLine"/> contains one, the prefix would end the value: an
    /// escaped value is always quoted, and the options are not valid when values cannot be quoted.
    /// </remarks>
    public bool EscapeFormulas { get; init; }

    /// <summary>Gets the format provider used to format values. Default is <see langword="null"/>, which means <see cref="CultureInfo.InvariantCulture"/>.</summary>
    public IFormatProvider? FormatProvider { get; init; }

    /// <summary>Gets the size, in characters or in bytes, of the buffer of the writer. Default is 16384.</summary>
    /// <remarks>The writer sends its buffer to the underlying writer, stream or buffer writer when it is mostly full at the end of a row, and when it is flushed.</remarks>
    public int BufferSize { get; init; } = DefaultBufferSize;

    internal static void Validate(CsvWriterOptions options, bool utf8)
    {
        var separator = options.Separator;
        if (separator is '\r' or '\n')
            throw new ArgumentException("The separator cannot be a line terminator.", nameof(options));

        if (separator == options.Quote)
            throw new ArgumentException("The separator and the quote character must be different.", nameof(options));

        if (utf8 && separator > 0x7F)
            throw new ArgumentException("The separator must be an ASCII character to write UTF-8 data.", nameof(options));

        if (options.Quote is { } quote)
        {
            if (quote is '\r' or '\n')
                throw new ArgumentException("The quote character cannot be a line terminator.", nameof(options));

            if (utf8 && quote > 0x7F)
                throw new ArgumentException("The quote character must be an ASCII character to write UTF-8 data.", nameof(options));
        }

        var newLine = options.NewLine;
        if (string.IsNullOrEmpty(newLine))
            throw new ArgumentException("The new line string cannot be empty.", nameof(options));

        if (newLine.Contains(separator, StringComparison.Ordinal) || (options.Quote is { } q && newLine.Contains(q, StringComparison.Ordinal)))
            throw new ArgumentException("The new line string cannot contain the separator or the quote character.", nameof(options));

        if (!Enum.IsDefined(options.QuoteMode))
            throw new ArgumentOutOfRangeException(nameof(options), options.QuoteMode, "The quote mode is not valid.");

        if (options.CommentCharacter is { } comment)
        {
            if (comment is '\r' or '\n')
                throw new ArgumentException("The comment character cannot be a line terminator.", nameof(options));

            // A row that starts with an empty value or with a quoted value would be a comment
            if (comment == separator || comment == options.Quote)
                throw new ArgumentException("The comment character must be different from the separator and the quote character.", nameof(options));

            if (newLine.Contains(comment, StringComparison.Ordinal))
                throw new ArgumentException("The new line string cannot contain the comment character.", nameof(options));

            if (utf8 && comment > 0x7F)
                throw new ArgumentException("The comment character must be an ASCII character to write UTF-8 data.", nameof(options));
        }

        var canQuote = options.Quote is not null && options.QuoteMode is not CsvQuoteMode.Never;
        if (options.EscapeFormulas && !canQuote && (separator is '\'' || newLine.Contains('\'', StringComparison.Ordinal)))
            throw new ArgumentException("The formulas cannot be escaped when the separator or the new line string contains a single quote and the values cannot be quoted.", nameof(options));

        if (options.BufferSize < 1)
            throw new ArgumentOutOfRangeException(nameof(options), options.BufferSize, "The buffer size must be positive.");
    }
}
