using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv.Serialization;

/// <summary>Sets the options of the <c>Default</c> instance of a generated <see cref="CsvSerializerContext"/>, and the members the generator includes.</summary>
/// <remarks>
/// The properties are the ones of <see cref="CsvSerializerOptions"/>, except the format provider, the handlers and the resolver, which are not constants:
/// create the context with a <see cref="CsvSerializerOptions"/> to set them.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class CsvSourceGenerationOptionsAttribute : CsvAttribute
{
    /// <summary>Gets or sets the separator. Default is <c>,</c>.</summary>
    public char Separator { get; set; } = CsvReaderOptions.DefaultSeparator;

    /// <summary>Gets or sets the character that quotes values, or U+0000 (<c>'\0'</c>) when values are never quoted. Default is <c>"</c>.</summary>
    public char Quote { get; set; } = CsvReaderOptions.DefaultQuote;

    /// <summary>Gets or sets a value indicating whether the data has a header row. Default is <see langword="true"/>.</summary>
    public bool HasHeaderRow { get; set; } = true;

    /// <summary>Gets or sets the string written at the end of each row. Default is <c>\r\n</c>.</summary>
    public string NewLine { get; set; } = "\r\n";

    /// <summary>Gets or sets which spaces are removed from the values read. Default is <see cref="CsvTrimOptions.None"/>.</summary>
    public CsvTrimOptions Trim { get; set; }

    /// <summary>Gets or sets the character that starts a comment line, or U+0000 (<c>'\0'</c>) when the data has no comments. Default is U+0000.</summary>
    public char CommentCharacter { get; set; }

    /// <summary>Gets or sets a value indicating whether a record that does not have as many values as the first row is malformed data. Default is <see langword="false"/>.</summary>
    public bool ValidateColumnCount { get; set; }

    /// <summary>Gets or sets when values are quoted. Default is <see cref="CsvQuoteMode.AsNeeded"/>.</summary>
    public CsvQuoteMode QuoteMode { get; set; }

    /// <summary>Gets or sets a value indicating whether the values that a spreadsheet would run as a formula are escaped. Default is <see langword="false"/>.</summary>
    public bool EscapeFormulas { get; set; }

    /// <summary>Gets or sets a value indicating whether invalid quoting throws a <see cref="CsvException"/>. Default is <see langword="false"/>.</summary>
    public bool Strict { get; set; }

    /// <summary>Gets or sets the naming policy of the column names. Default is <see cref="CsvKnownNamingPolicy.Unspecified"/>: the names of the members.</summary>
    public CsvKnownNamingPolicy PropertyNamingPolicy { get; set; }

    /// <summary>Gets or sets a value indicating whether column names are matched ignoring case. Default is <see langword="false"/>.</summary>
    public bool PropertyNameCaseInsensitive { get; set; }

    /// <summary>Gets or sets a value indicating whether public fields are serialized. Default is <see langword="false"/>.</summary>
    public bool IncludeFields { get; set; }

    /// <summary>Gets or sets the types of the converters used before the built-in converters. Default is an empty array.</summary>
    /// <remarks>Each type must derive from <see cref="CsvConverter{T}"/> or <see cref="CsvConverterFactory"/>, and have a public constructor without parameters.</remarks>
    public Type[] Converters { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the enumerations without the <see cref="FlagsAttribute"/> accept the numbers that no member has, and the lists of names. Default is <see langword="false"/>.</summary>
    public bool AllowUndefinedEnumValues { get; set; }

    /// <summary>Gets or sets how a member without a column is handled. Default is <see cref="CsvMissingColumnHandling.Ignore"/>.</summary>
    public CsvMissingColumnHandling MissingColumnHandling { get; set; }

    /// <summary>Gets or sets how a column without a member is handled. Default is <see cref="CsvUnmappedColumnHandling.Ignore"/>.</summary>
    public CsvUnmappedColumnHandling UnmappedColumnHandling { get; set; }

    /// <summary>Gets or sets the size of the buffers of the readers and the writers. Default is 16384.</summary>
    public int BufferSize { get; set; } = CsvReaderOptions.DefaultBufferSize;

    /// <summary>Gets or sets the maximum length of a row read from a <see cref="TextReader"/> or a <see cref="Stream"/>. Default is 16777216.</summary>
    public int MaxRowLength { get; set; } = CsvReaderOptions.DefaultMaxRowLength;

    /// <summary>Gets or sets the maximum number of columns of a row read. Default is 16384.</summary>
    public int MaxColumnCount { get; set; } = CsvReaderOptions.DefaultMaxColumnCount;

    /// <summary>Gets or sets a value indicating whether the <see cref="string"/> members reuse the strings of the values that repeat. Default is <see langword="false"/>.</summary>
    public bool PoolStrings { get; set; }

    /// <summary>Gets or sets the maximum length, in characters, of the strings that <see cref="PoolStrings"/> reuses. Default is 32.</summary>
    public int MaxPooledStringLength { get; set; } = CsvStringPool.DefaultMaxLength;

    /// <summary>Gets or sets the maximum number of threads that convert the records to objects when reading data. Default is 1.</summary>
    /// <value>1 to convert the records on the calling thread, a larger value to convert them on the thread pool, or -1 to use <see cref="Environment.ProcessorCount"/>.</value>
    public int MaxDegreeOfParallelism { get; set; } = 1;
}
