namespace Meziantou.Framework.Csv.Serialization;

/// <summary>Describes an error of <see cref="CsvSerializer"/> while it converts records to objects, passed to <see cref="CsvSerializerOptions.DeserializationErrorHandler"/>.</summary>
public sealed class CsvDeserializationErrorContext
{
    private CsvException _exception;

    // Creates the exception with the details of the converter, which only throws when the exception is needed
    private Func<CsvException, CsvException>? _exceptionFactory;

    internal CsvDeserializationErrorContext(CsvDeserializationErrorKind kind, Type type, string? memberName, string? rawValue, CsvException exception, Func<CsvException, CsvException>? exceptionFactory)
    {
        Kind = kind;
        Type = type;
        MemberName = memberName;
        RawValue = rawValue;
        _exception = exception;
        _exceptionFactory = exceptionFactory;
    }

    /// <summary>Gets the kind of error.</summary>
    public CsvDeserializationErrorKind Kind { get; }

    /// <summary>Gets the type of the objects being read.</summary>
    public Type Type { get; }

    /// <summary>Gets the column name of the member, as the type defines it, or <see langword="null"/> when the column has no member.</summary>
    /// <remarks>
    /// When <see cref="CsvSerializerOptions.PropertyNameCaseInsensitive"/> is <see langword="true"/>, the header row can write it differently: <see cref="ColumnName"/>
    /// is the name as written in the header row.
    /// </remarks>
    public string? MemberName { get; }

    /// <summary>Gets the value that cannot be converted, for <see cref="CsvDeserializationErrorKind.ConversionFailed"/>; otherwise, <see langword="null"/>.</summary>
    public string? RawValue { get; }

    /// <summary>Gets the 0-based index of the record, not counting the header row.</summary>
    /// <remarks>
    /// The header row is checked when the first record is read: an error of the header row has the index of the first record, or <see langword="null"/> when
    /// the data has no record.
    /// </remarks>
    public long? RowIndex => _exception.RowIndex;

    /// <summary>Gets the 1-based line number where the record starts.</summary>
    public long? LineNumber => _exception.LineNumber;

    /// <summary>Gets the 0-based position, in characters or in bytes from the start of the data, where the record starts.</summary>
    public long? Position => _exception.Position;

    /// <summary>Gets the 0-based index of the column, or <see langword="null"/> when the error is not about one column.</summary>
    public int? ColumnIndex => _exception.ColumnIndex;

    /// <summary>Gets the name of the column from the header row, or <see langword="null"/> when the data has no header row or the error is not about one column.</summary>
    public string? ColumnName => _exception.ColumnName;

    /// <summary>Gets the exception that the serializer throws for this error when the handler returns <see cref="CsvDeserializationErrorAction.Throw"/>, or when there is no handler.</summary>
    /// <remarks>
    /// When the converter reports the invalid value without an exception, as the built-in converters do, the value is converted again the first time the
    /// property is read, to get the message and the inner exception: a handler that skips many records is faster when it does not read the property. See
    /// <see cref="CsvConverter{T}.TryRead(ReadOnlySpan{char}, CsvConverterContext, out T)"/>.
    /// </remarks>
    public CsvException Exception
    {
        get
        {
            if (_exceptionFactory is { } factory)
            {
                _exception = factory(_exception);
                _exceptionFactory = null;
            }

            return _exception;
        }
    }
}
