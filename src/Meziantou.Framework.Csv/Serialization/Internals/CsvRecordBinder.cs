using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Csv.Internals;
using Meziantou.Framework.Csv.Serialization.Metadata;

namespace Meziantou.Framework.Csv.Serialization.Internals;

/// <summary>Maps the columns of a file to the members of a type, then creates an instance from each record.</summary>
internal sealed class CsvRecordBinder<T>
{
    private readonly CsvTypeInfo<T> _typeInfo;
    private readonly CsvPropertyInfo<T>?[] _columns;
    private readonly int[] _requiredColumns;
    private readonly CsvConstructorArguments? _arguments;
    private readonly bool _throwOnUnmappedColumn;
    private readonly CsvDeserializationErrorHandler? _errorHandler;

    // The columns whose member is set after the object is created, in the order of the columns: the loop over the values of a record does not
    // skip the columns without a member, and does not call CanSet for each value
    private readonly int[] _setColumns;
    private readonly CsvPropertyInfo<T>[] _setProperties;

    // The column of each member of CsvTypeInfo<T>.DeclaredProperties, -1 for a member without a column, when the members reader of the generated metadata
    // sets the members: see CsvObjectInfoValues<T>.MembersReader. Null when the members are set with their setters.
    private readonly int[]? _memberColumns;

    private CsvRecordBinder(CsvTypeInfo<T> typeInfo, CsvPropertyInfo<T>?[] columns, int[] requiredColumns, bool throwOnUnmappedColumn)
    {
        _typeInfo = typeInfo;
        _errorHandler = typeInfo.Options.DeserializationErrorHandler;
        _columns = columns;
        _requiredColumns = requiredColumns;
        _throwOnUnmappedColumn = throwOnUnmappedColumn;
        if (typeInfo.ParameterizedCreator is not null)
        {
            _arguments = typeInfo.CreateArguments();
        }

        var setColumns = new List<int>();
        var setProperties = new List<CsvPropertyInfo<T>>();
        for (var i = 0; i < columns.Length; i++)
        {
            if (columns[i] is { CanSet: true } property)
            {
                setColumns.Add(i);
                setProperties.Add(property);
            }
        }

        _setColumns = [.. setColumns];
        _setProperties = [.. setProperties];
        _memberColumns = GetMemberColumns(typeInfo, columns, _errorHandler);
    }

    // The members reader sets the members in their declaration order, and throws on the first error: it is used when the columns of the members it sets
    // are in this order, so that the members are set in the order of the columns, and when there is no error handler, which can skip a record or
    // ignore an error
    private static int[]? GetMemberColumns(CsvTypeInfo<T> typeInfo, CsvPropertyInfo<T>?[] columns, CsvDeserializationErrorHandler? errorHandler)
    {
        if (errorHandler is not null || (typeInfo.MembersReader is null && typeInfo.Utf8MembersReader is null))
            return null;

        var members = typeInfo.DeclaredProperties;
        var memberColumns = new int[members.Length];
        memberColumns.AsSpan().Fill(-1);
        var previous = -1;
        for (var column = 0; column < columns.Length; column++)
        {
            if (columns[column] is not { } property)
                continue;

            var member = Array.IndexOf(members, property);
            memberColumns[member] = column;
            if (property.CanSet)
            {
                if (member < previous)
                    return null;

                previous = member;
            }
        }

        return memberColumns;
    }

    private CsvRecordBinder(CsvRecordBinder<T> binder, CsvDeserializationErrorHandler? errorHandler)
    {
        _typeInfo = binder._typeInfo;
        _errorHandler = errorHandler;
        _columns = binder._columns;
        _requiredColumns = binder._requiredColumns;
        _throwOnUnmappedColumn = binder._throwOnUnmappedColumn;
        _setColumns = binder._setColumns;
        _setProperties = binder._setProperties;

        // The array is not modified once created. The members reader is not used with an error handler.
        _memberColumns = errorHandler is null ? binder._memberColumns : null;
        if (_typeInfo.ParameterizedCreator is not null)
        {
            _arguments = _typeInfo.CreateArguments();
        }
    }

    public CsvDeserializationErrorHandler? ErrorHandler => _errorHandler;

    /// <summary>Creates a binder of the same columns that can read records at the same time as this one, on another thread.</summary>
    /// <param name="errorHandler">The handler called for the errors of the records, instead of the handler of the options.</param>
    public CsvRecordBinder<T> Clone(CsvDeserializationErrorHandler? errorHandler) => new(this, errorHandler);

    public static CsvRecordBinder<T> Create<TChar>(CsvTypeInfo<T> typeInfo, CsvParser<TChar> parser)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        var options = typeInfo.Options;
        var properties = typeInfo.TypedProperties;
        var header = parser.Header;
        var throwOnUnmapped = options.UnmappedColumnHandling is CsvUnmappedColumnHandling.Throw;
        if (header is null)
        {
            var layout = typeInfo.Layout;
            var required = new List<int>();
            for (var i = 0; i < layout.Length; i++)
            {
                if (layout[i] is { IsRequired: true })
                {
                    required.Add(i);
                }
            }

            return new CsvRecordBinder<T>(typeInfo, layout, [.. required], throwOnUnmapped);
        }

        var comparer = options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var columns = BindColumns(typeInfo, header.ColumnNames, comparer);
        for (var column = 0; column < columns.Length; column++)
        {
            if (columns[column] is null && throwOnUnmapped)
            {
                var name = header.ColumnNames[column];

                // The column is ignored unless the handler throws: the header row is not a record to skip
                ReportError(options.DeserializationErrorHandler, CsvDeserializationErrorKind.UnmappedColumn, parser.CreateException($"The column '{name}' has no member in '{typeof(T)}'.", column), memberName: null, rawValue: null);
            }
        }

        var requiredColumns = new List<int>();
        for (var i = 0; i < properties.Length; i++)
        {
            var property = properties[i];
            if (!property.CanDeserialize)
                continue;

            if (Array.IndexOf(columns, property) < 0)
            {
                // The member keeps its default value unless the handler throws: the header row is not a record to skip
                if (property.IsRequired)
                {
                    ReportError(options.DeserializationErrorHandler, CsvDeserializationErrorKind.MissingColumn, parser.CreateException($"The required column '{property.Name}' of '{typeof(T)}' is missing."), property.Name, rawValue: null);
                }
                else if (options.MissingColumnHandling is CsvMissingColumnHandling.Throw)
                {
                    ReportError(options.DeserializationErrorHandler, CsvDeserializationErrorKind.MissingColumn, parser.CreateException($"The column '{property.Name}' of '{typeof(T)}' is missing."), property.Name, rawValue: null);
                }
            }
            else if (property.IsRequired)
            {
                requiredColumns.Add(Array.IndexOf(columns, property));
            }
        }

        // Only the columns of the header are checked
        return new CsvRecordBinder<T>(typeInfo, columns, [.. requiredColumns], throwOnUnmappedColumn: false);
    }

    /// <summary>Checks the header row of data without records, which has no binder.</summary>
    /// <remarks>Data without any row has no header row to check.</remarks>
    public static void ValidateHeader<TChar>(CsvTypeInfo<T> typeInfo, CsvParser<TChar> parser)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        if (parser.Header is not null)
        {
            _ = Create(typeInfo, parser);
        }
    }

    // Several members can have the same name, because of a naming policy, of explicit names or of a comparison that ignores the case: the columns with
    // this name are bound to these members in the order the serializer writes them
    private static CsvPropertyInfo<T>?[] BindColumns(CsvTypeInfo<T> typeInfo, IReadOnlyList<string> names, StringComparer comparer)
    {
        var candidates = typeInfo.HeaderProperties;
        var columns = new CsvPropertyInfo<T>?[names.Count];
        var bound = new bool[candidates.Length];

        // The members whose names only differ by case are told apart by their exact name
        if (!ReferenceEquals(comparer, StringComparer.Ordinal))
        {
            for (var column = 0; column < columns.Length; column++)
            {
                var name = names[column];
                if (Array.Exists(candidates, candidate => candidate.Name != name && comparer.Equals(candidate.Name, name)))
                {
                    Bind(column, FindUnbound(candidate => candidate.Name == name));
                }
            }
        }

        for (var column = 0; column < columns.Length; column++)
        {
            if (columns[column] is not null)
                continue;

            var name = names[column];
            var index = FindUnbound(candidate => comparer.Equals(candidate.Name, name));

            // A member that is only written does not take the single column of a member that is read
            if (index >= 0 && !candidates[index].CanDeserialize && names.Count(other => comparer.Equals(other, name)) == 1)
            {
                var readable = Array.FindIndex(candidates, candidate => candidate.CanDeserialize && comparer.Equals(candidate.Name, name));
                index = readable >= 0 ? readable : index;
            }

            Bind(column, index);
        }

        return columns;

        int FindUnbound(Predicate<CsvPropertyInfo<T>> predicate)
        {
            for (var i = 0; i < candidates.Length; i++)
            {
                if (!bound[i] && predicate(candidates[i]))
                    return i;
            }

            return -1;
        }

        void Bind(int column, int index)
        {
            if (index >= 0)
            {
                bound[index] = true;
                columns[column] = candidates[index];
            }
        }
    }

    /// <summary>Creates an instance from the current record.</summary>
    /// <returns><see langword="true"/> when <paramref name="result"/> is the instance; <see langword="false"/> when the error handler skips the record.</returns>
    public bool TryRead<TChar>(CsvParser<TChar> parser, [MaybeNullWhen(false)] out T result)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        if (_errorHandler is null)
            return TryRead<TChar, WithoutErrorHandler>(parser, out result);

        return TryRead<TChar, WithErrorHandler>(parser, out result);
    }

    // Without a handler, every error throws and the code that reports the errors and skips the record is removed: the method that handles both cases
    // measured 3 to 4% more instructions per record
    private bool TryRead<TChar, TMode>(CsvParser<TChar> parser, [MaybeNullWhen(false)] out T result)
        where TChar : unmanaged, IBinaryInteger<TChar>
        where TMode : struct
    {
        var columns = _columns;
        var columnCount = parser.ColumnCount;
        if (_throwOnUnmappedColumn)
        {
            // Each extra column is reported, so that a handler can accept some of them and not the others
            for (var column = columns.Length; column < columnCount; column++)
            {
                var exception = parser.CreateException($"The column {column.ToString(CultureInfo.InvariantCulture)} has no member in '{typeof(T)}'.", column);
                if (typeof(TMode) == typeof(WithoutErrorHandler))
                    throw exception;

                if (!ReportError(_errorHandler, CsvDeserializationErrorKind.UnmappedColumn, exception, memberName: null, rawValue: null))
                    goto Skip;
            }
        }

        foreach (var required in _requiredColumns)
        {
            if (required >= columnCount)
            {
                var name = columns[required]!.Name;
                var exception = parser.CreateException($"The record has no value for the required column '{name}'.", required);
                if (typeof(TMode) == typeof(WithoutErrorHandler))
                    throw exception;

                if (!ReportError(_errorHandler, CsvDeserializationErrorKind.MissingRequiredValue, exception, name, rawValue: null))
                    goto Skip;
            }
        }

        var count = Math.Min(columnCount, columns.Length);
        var data = parser.Data;
        T obj;
        if (_typeInfo.ParameterizedCreator is { } creator)
        {
            var arguments = _arguments!;
            arguments.Reset();
            for (var column = 0; column < count; column++)
            {
                var property = columns[column];
                if (property is null || property.ParameterIndex < 0)
                    continue;

                parser.GetField(data, column, out var value, out _, out _);
                var isValid = true;
                try
                {
                    var slot = arguments.GetSlot(property.ParameterIndex);
                    if (typeof(TMode) == typeof(WithErrorHandler))
                    {
                        isValid = typeof(TChar) == typeof(char)
                            ? property.TryReadInto(slot, unsafe(MemoryMarshal.Cast<TChar, char>(value)), (CsvParser<char>)(object)parser, column)
                            : property.TryReadInto(slot, unsafe(MemoryMarshal.Cast<TChar, byte>(value)), (CsvParser<byte>)(object)parser, column);
                    }
                    else if (typeof(TChar) == typeof(char))
                    {
                        property.ReadInto(slot, unsafe(MemoryMarshal.Cast<TChar, char>(value)), (CsvParser<char>)(object)parser, column);
                    }
                    else
                    {
                        property.ReadInto(slot, unsafe(MemoryMarshal.Cast<TChar, byte>(value)), (CsvParser<byte>)(object)parser, column);
                    }
                }
                catch (Exception ex) when (IsConversionException(ex))
                {
                    if (typeof(TMode) == typeof(WithoutErrorHandler))
                        throw CreateConversionException(parser, column, property, parser.GetString(value), ex);

                    // The parameter keeps its default value when the error is ignored
                    if (!ReportConversionError(parser, column, property, value, ex))
                        goto Skip;
                }

                if (typeof(TMode) == typeof(WithErrorHandler) && !isValid && !ReportConversionError(parser, column, property, value, exception: null))
                    goto Skip;
            }

            obj = creator(arguments);
        }
        else
        {
            obj = _typeInfo.CreateObject();
        }

        if (_typeInfo.HasOnDeserializing)
        {
            // A struct is boxed: the callback changes the box
            object boxed = obj!;
            ((ICsvOnDeserializing)boxed).OnDeserializing();
            obj = (T)boxed;
        }

        if (typeof(TMode) == typeof(WithoutErrorHandler) && _memberColumns is not null && (typeof(TChar) == typeof(char) ? _typeInfo.MembersReader is not null : _typeInfo.Utf8MembersReader is not null))
        {
            ReadMembers(parser, ref obj);
        }
        else if (!SetMembers<TChar, TMode>(parser, ref obj, columnCount, data))
        {
            goto Skip;
        }

        if (_typeInfo.HasOnDeserialized)
        {
            object boxed = obj!;
            ((ICsvOnDeserialized)boxed).OnDeserialized();
            obj = (T)boxed;
        }

        result = obj;
        return true;

    Skip:
        result = default;
        return false;
    }

    // The members reader of the generated metadata converts and sets each member, which keeps its value when the record has no value for it. A conversion
    // error, or an exception of a setter, is wrapped with the position of the value, as without a handler.
    private void ReadMembers<TChar>(CsvParser<TChar> parser, ref T obj)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        if (typeof(TChar) == typeof(char))
        {
            var values = new CsvMemberValues<T>((CsvParser<char>)(object)parser, _memberColumns!, _typeInfo.DeclaredProperties);
            try
            {
                _typeInfo.MembersReader!(ref obj, ref values);
            }
            catch (Exception ex) when (values.Member >= 0 && IsConversionException(ex))
            {
                throw CreateMemberException(parser, values.Member, ex);
            }
        }
        else
        {
            var values = new Utf8CsvMemberValues<T>((CsvParser<byte>)(object)parser, _memberColumns!, _typeInfo.DeclaredProperties);
            try
            {
                _typeInfo.Utf8MembersReader!(ref obj, ref values);
            }
            catch (Exception ex) when (values.Member >= 0 && IsConversionException(ex))
            {
                throw CreateMemberException(parser, values.Member, ex);
            }
        }
    }

    private CsvException CreateMemberException<TChar>(CsvParser<TChar> parser, int member, Exception exception)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        var column = _memberColumns![member];
        parser.GetField(column, out var value, out _, out _);
        return CreateConversionException(parser, column, _typeInfo.DeclaredProperties[member], parser.GetString(value), exception);
    }

    // Returns false when the error handler skips the record
    private bool SetMembers<TChar, TMode>(CsvParser<TChar> parser, ref T obj, int columnCount, ReadOnlySpan<TChar> data)
        where TChar : unmanaged, IBinaryInteger<TChar>
        where TMode : struct
    {
        // The ends of the columns are read once for the record, instead of checking the index of each value
        var columnEnds = parser.RowColumnEnds;
        var setColumns = _setColumns;
        var setProperties = _setProperties;
        for (var i = 0; i < setColumns.Length; i++)
        {
            // The columns are in ascending order: the next ones are not in the record either
            var column = setColumns[i];
            if (column >= columnCount)
                break;

            var property = setProperties[i];
            var start = columnEnds[column] + 1;
            parser.GetValue(column, data[start..columnEnds[column + 1]], out var value, out _);
            var converted = false;
            var isValid = true;
            try
            {
                if (typeof(TMode) == typeof(WithErrorHandler))
                {
                    isValid = typeof(TChar) == typeof(char)
                        ? property.TryReadAndSet(ref obj, unsafe(MemoryMarshal.Cast<TChar, char>(value)), (CsvParser<char>)(object)parser, column, ref converted)
                        : property.TryReadAndSet(ref obj, unsafe(MemoryMarshal.Cast<TChar, byte>(value)), (CsvParser<byte>)(object)parser, column, ref converted);
                }
                else if (typeof(TChar) == typeof(char))
                {
                    property.ReadAndSet(ref obj, unsafe(MemoryMarshal.Cast<TChar, char>(value)), (CsvParser<char>)(object)parser, column, ref converted);
                }
                else
                {
                    property.ReadAndSet(ref obj, unsafe(MemoryMarshal.Cast<TChar, byte>(value)), (CsvParser<byte>)(object)parser, column, ref converted);
                }
            }
            catch (Exception ex) when (IsConversionException(ex))
            {
                // An exception of the setter is not reported to the handler, but it is wrapped as without a handler, with the position of the value
                if (typeof(TMode) == typeof(WithoutErrorHandler) || converted)
                    throw CreateConversionException(parser, column, property, parser.GetString(value), ex);

                // The member keeps its value when the error is ignored
                if (!ReportConversionError(parser, column, property, value, ex))
                    return false;
            }

            if (typeof(TMode) == typeof(WithErrorHandler) && !isValid && !ReportConversionError(parser, column, property, value, exception: null))
                return false;
        }

        return true;
    }

    /// <summary>Calls the error handler, or throws when there is none.</summary>
    /// <returns><see langword="true"/> to ignore the error; <see langword="false"/> to skip the record.</returns>
    private static bool ReportError(CsvDeserializationErrorHandler? handler, CsvDeserializationErrorKind kind, CsvException exception, string? memberName, string? rawValue, Func<CsvException, CsvException>? exceptionFactory = null)
    {
        if (handler is null)
            throw exception;

        var context = new CsvDeserializationErrorContext(kind, typeof(T), memberName, rawValue, exception, exceptionFactory);
        var action = handler(context);
        return action switch
        {
            CsvDeserializationErrorAction.Ignore => true,
            CsvDeserializationErrorAction.SkipRecord => false,
            CsvDeserializationErrorAction.Throw => throw context.Exception,
            _ => throw new InvalidOperationException($"The deserialization error handler returned an invalid action ({action})."),
        };
    }

    private bool ReportConversionError<TChar>(CsvParser<TChar> parser, int column, CsvPropertyInfo<T> property, ReadOnlySpan<TChar> value, Exception? exception)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        var text = parser.GetString(value);
        if (exception is not null)
            return ReportError(_errorHandler, CsvDeserializationErrorKind.ConversionFailed, CreateConversionException(parser, column, property, text, exception), property.Name, text);

        // CsvConverter<T>.TryRead returned false: this exception only has the position of the value. The bytes of the value are kept, as the converter can
        // read them differently from the text, which is not the same data when they are not valid UTF-8.
        var utf8Value = typeof(TChar) == typeof(byte) ? unsafe(MemoryMarshal.Cast<TChar, byte>(value)).ToArray() : null;
        return ReportError(_errorHandler, CsvDeserializationErrorKind.ConversionFailed, parser.CreateException("", column), property.Name, text, position =>
        {
            var innerException = utf8Value is null ? property.GetReadException(text.AsSpan()) : property.GetReadException(utf8Value.AsSpan());
            return new CsvException(CreateConversionMessage(property, text, innerException), position.RowIndex, position.LineNumber, position.Position, position.ColumnIndex, position.ColumnName, innerException);
        });
    }

    internal static bool IsConversionException(Exception exception) => exception is FormatException or OverflowException or ArgumentException or InvalidCastException or CsvException;

    private static CsvException CreateConversionException<TChar>(CsvParser<TChar> parser, int column, CsvPropertyInfo property, string text, Exception exception)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        return parser.CreateException(CreateConversionMessage(property, text, exception), column, exception);
    }

    private static string CreateConversionMessage(CsvPropertyInfo property, string text, Exception? exception)
    {
        var details = exception is null ? "." : ": " + CsvErrorText.TruncateMessage(exception.Message, text);
        return $"The value '{CsvErrorText.Truncate(text)}' of the column '{property.Name}' cannot be converted to '{property.PropertyType}'{details}";
    }
}

// The modes of CsvRecordBinder<T>.TryRead: the JIT removes the code under a typeof comparison of the type arguments. They are not nested in the
// generic type: nested, they would be shared generic types when T is a reference type, and the comparison would be done at run time.
[SuppressMessage("Design", "MA0048:File name must match type name", Justification = "Implementation detail of CsvRecordBinder")]
internal readonly struct WithoutErrorHandler;

[SuppressMessage("Design", "MA0048:File name must match type name", Justification = "Implementation detail of CsvRecordBinder")]
internal readonly struct WithErrorHandler;
