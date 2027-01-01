using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml;

/// <summary>
/// A value of a <see cref="TomlDocument"/>: a table, an array, or a scalar.
/// </summary>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
[StructLayout(LayoutKind.Auto)]
public readonly partial struct TomlElement : IEquatable<TomlElement>
{
    private const int StackallocThreshold = 256;

    private readonly TomlDocument? _document;
    private readonly int _row;

    internal TomlElement(TomlDocument document, int row)
    {
        _document = document;
        _row = row;
    }

    internal TomlDocument Document => _document ?? throw new InvalidOperationException("The element is the default value of TomlElement.");

    internal int RowIndex => _row;

    private ref TomlDocument.Row Row => ref Document.GetRow(_row);

    /// <summary>Gets the kind of the element.</summary>
    public TomlValueKind ValueKind
    {
        get
        {
            if (_document is null)
            {
                return TomlValueKind.Undefined;
            }

            ref var row = ref Row;
            return row.Kind switch
            {
                TomlDocument.RowKind.Table or TomlDocument.RowKind.InlineTable => TomlValueKind.Table,
                TomlDocument.RowKind.Array or TomlDocument.RowKind.ArrayOfTables => TomlValueKind.Array,
                _ => row.Token.Type switch
                {
                    Utf8TomlTokenType.String => TomlValueKind.String,
                    Utf8TomlTokenType.Integer => TomlValueKind.Integer,
                    Utf8TomlTokenType.Float => TomlValueKind.Float,
                    Utf8TomlTokenType.Boolean => TomlValueKind.Boolean,
                    Utf8TomlTokenType.OffsetDateTime => TomlValueKind.OffsetDateTime,
                    Utf8TomlTokenType.LocalDateTime => TomlValueKind.LocalDateTime,
                    Utf8TomlTokenType.LocalDate => TomlValueKind.LocalDate,
                    Utf8TomlTokenType.LocalTime => TomlValueKind.LocalTime,
                    _ => TomlValueKind.Undefined,
                },
            };
        }
    }

    /// <summary>Gets a value indicating whether the element is an inline table, such as <c>{ a = 1 }</c>.</summary>
    public bool IsInlineTable => Row.Kind == TomlDocument.RowKind.InlineTable;

    /// <summary>Gets a value indicating whether the element is an array of tables, defined by <c>[[header]]</c>.</summary>
    public bool IsArrayOfTables => Row.Kind == TomlDocument.RowKind.ArrayOfTables;

    /// <summary>Gets a value indicating whether the table has no header and is only created by the keys of its sub-tables, such as <c>a</c> in <c>[a.b]</c> or <c>a.b = 1</c>.</summary>
    public bool IsImplicitTable => Row is { Kind: TomlDocument.RowKind.Table, Flags: not TomlDocument.RowFlags.None };

    /// <summary>Gets a value indicating whether the table is created by dotted keys, such as <c>a</c> in <c>a.b = 1</c>.</summary>
    public bool IsDottedKeyTable => Row.Kind == TomlDocument.RowKind.Table && (Row.Flags & TomlDocument.RowFlags.FromDottedKeys) != TomlDocument.RowFlags.None;

    /// <summary>Gets how the scalar value is written, such as a literal string or a hexadecimal integer.</summary>
    public Utf8TomlTokenFlags ValueFlags => Row.Kind == TomlDocument.RowKind.Value ? Row.Token.Flags : Utf8TomlTokenFlags.None;

    /// <summary>Gets the element at an index of the array. The elements are linked, so the cost is linear in <paramref name="index"/>: prefer <see cref="EnumerateArray"/>.</summary>
    /// <exception cref="InvalidOperationException">The element is not an array.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the array.</exception>
    public TomlElement this[int index]
    {
        get
        {
            ref var row = ref GetArrayRow();
            var document = Document;
            ref var container = ref document.GetContainer(row);
            if ((uint)index >= (uint)container.ChildCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            var child = container.FirstChild;
            for (var i = 0; i < index; i++)
            {
                child = document.GetRow(child).NextSibling;
            }

            return new TomlElement(document, child);
        }
    }

    /// <summary>Gets the number of elements of the array.</summary>
    /// <exception cref="InvalidOperationException">The element is not an array.</exception>
    public int GetArrayLength() => Document.GetContainer(GetArrayRow()).ChildCount;

    /// <summary>Gets the number of keys of the table.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    public int GetPropertyCount() => Document.GetContainer(GetTableRow()).ChildCount;

    /// <summary>Enumerates the elements of the array.</summary>
    /// <exception cref="InvalidOperationException">The element is not an array.</exception>
    public ArrayEnumerator EnumerateArray()
    {
        ref var row = ref GetArrayRow();
        return new ArrayEnumerator(Document, Document.GetContainer(row).FirstChild);
    }

    /// <summary>Enumerates the keys and values of the table, in the order of the document.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    public TableEnumerator EnumerateTable()
    {
        ref var row = ref GetTableRow();
        return new TableEnumerator(Document, Document.GetContainer(row).FirstChild);
    }

    /// <summary>Gets the value of a key of the table.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    /// <exception cref="KeyNotFoundException">The table has no such key.</exception>
    public TomlElement GetProperty(string propertyName)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        return TryGetProperty(propertyName.AsSpan(), out var value) ? value : throw new KeyNotFoundException($"The key '{propertyName}' was not found.");
    }

    /// <summary>Gets the value of a key of the table.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    /// <exception cref="KeyNotFoundException">The table has no such key.</exception>
    public TomlElement GetProperty(ReadOnlySpan<byte> utf8PropertyName)
    {
        return TryGetProperty(utf8PropertyName, out var value) ? value : throw new KeyNotFoundException($"The key '{Encoding.UTF8.GetString(utf8PropertyName)}' was not found.");
    }

    /// <summary>Gets the value of a key of the table.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    public bool TryGetProperty(string propertyName, out TomlElement value)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        return TryGetProperty(propertyName.AsSpan(), out value);
    }

    /// <summary>Gets the value of a key of the table.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    public bool TryGetProperty(ReadOnlySpan<char> propertyName, out TomlElement value)
    {
        GetTableRow();
        var maxBytes = (long)propertyName.Length * 3;
        if (maxBytes > Array.MaxLength)
        {
            value = default;
            return false;
        }

        byte[]? rented = null;
        var buffer = maxBytes <= StackallocThreshold ? stackalloc byte[StackallocThreshold] : (rented = ArrayPool<byte>.Shared.Rent((int)maxBytes));
        try
        {
            if (Utf8.FromUtf16(propertyName, buffer, out _, out var written, replaceInvalidSequences: false) != OperationStatus.Done)
            {
                value = default;
                return false;
            }

            return TryGetProperty(buffer[..written], out value);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, (int)maxBytes);
            }
        }
    }

    /// <summary>Gets the value of a key of the table.</summary>
    /// <exception cref="InvalidOperationException">The element is not a table.</exception>
    public bool TryGetProperty(ReadOnlySpan<byte> utf8PropertyName, out TomlElement value)
    {
        GetTableRow();
        var document = Document;
        var child = document.FindChild(_row, utf8PropertyName);
        if (child < 0)
        {
            value = default;
            return false;
        }

        value = new TomlElement(document, child);
        return true;
    }

    /// <summary>Gets the value of a string.</summary>
    /// <exception cref="InvalidOperationException">The element is not a string.</exception>
    public string GetString()
    {
        ref var row = ref GetScalarRow(Utf8TomlTokenType.String);
        return Utf8TomlStringDecoder.GetString(Document.GetValueSpan(row), row.Token.Flags);
    }

    /// <summary>Compares the value of a string to UTF-8 text, without allocating.</summary>
    /// <exception cref="InvalidOperationException">The element is not a string.</exception>
    public bool ValueEquals(ReadOnlySpan<byte> utf8Text)
    {
        ref var row = ref GetScalarRow(Utf8TomlTokenType.String);
        return Utf8TomlStringDecoder.ValueEquals(Document.GetValueSpan(row), row.Token.Flags, utf8Text);
    }

    /// <summary>Compares the value of a string to text, without allocating.</summary>
    /// <exception cref="InvalidOperationException">The element is not a string.</exception>
    public bool ValueEquals(ReadOnlySpan<char> text)
    {
        ref var row = ref GetScalarRow(Utf8TomlTokenType.String);
        return Utf8TomlStringDecoder.ValueEquals(Document.GetValueSpan(row), row.Token.Flags, text);
    }

    /// <summary>Compares the value of a string to text, without allocating.</summary>
    /// <exception cref="InvalidOperationException">The element is not a string.</exception>
    public bool ValueEquals(string? text) => text is not null && ValueEquals(text.AsSpan());

    /// <summary>Gets the value of an integer.</summary>
    /// <exception cref="InvalidOperationException">The element is not an integer.</exception>
    public long GetInt64() => GetScalarRow(Utf8TomlTokenType.Integer).Token.Data;

    /// <summary>Gets the value of an integer.</summary>
    public bool TryGetInt64(out long value)
    {
        ref var row = ref Row;
        if (row.Kind == TomlDocument.RowKind.Value && row.Token.Type == Utf8TomlTokenType.Integer)
        {
            value = row.Token.Data;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>Gets the value of an integer that fits a <see cref="int"/>.</summary>
    public bool TryGetInt32(out int value)
    {
        if (TryGetInt64(out var int64) && int64 is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)int64;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>Gets the value of a float, or of an integer converted to a <see cref="double"/>.</summary>
    /// <exception cref="InvalidOperationException">The element is not a number.</exception>
    public double GetDouble() => TryGetDouble(out var value) ? value : throw CreateInvalidKindException("a number");

    /// <summary>Gets the value of a float, or of an integer converted to a <see cref="double"/>.</summary>
    public bool TryGetDouble(out double value)
    {
        ref var row = ref Row;
        if (row.Kind == TomlDocument.RowKind.Value)
        {
            return Utf8TomlReader.TryGetDouble(row.Token, out value);
        }

        value = 0;
        return false;
    }

    /// <summary>Gets the value of a number as a <see cref="decimal"/>, parsed from its text to keep its digits.</summary>
    public bool TryGetDecimal(out decimal value)
    {
        ref var row = ref Row;
        if (row.Kind == TomlDocument.RowKind.Value)
        {
            return Utf8TomlReader.TryGetDecimal(Document.Buffer, row.Token, out value);
        }

        value = 0;
        return false;
    }

    /// <summary>Gets the value of a boolean.</summary>
    /// <exception cref="InvalidOperationException">The element is not a boolean.</exception>
    public bool GetBoolean() => GetScalarRow(Utf8TomlTokenType.Boolean).Token.Data != 0;

    /// <summary>Gets the value of a date or a time.</summary>
    /// <exception cref="InvalidOperationException">The element is not a date or a time.</exception>
    public TomlDateTime GetTomlDateTime() => TryGetTomlDateTime(out var value) ? value : throw CreateInvalidKindException("a date or a time");

    /// <summary>Gets the value of a date or a time.</summary>
    public bool TryGetTomlDateTime(out TomlDateTime value)
    {
        ref var row = ref Row;
        if (row.Kind == TomlDocument.RowKind.Value)
        {
            return Utf8TomlReader.TryGetTomlDateTime(Document.Buffer, row.Token, out value);
        }

        value = default;
        return false;
    }

    /// <summary>Gets the text of the element in the document: a value, an array or an inline table as written, or the header of a table.</summary>
    /// <remarks>A table without a header, such as the root table or a table created by dotted keys, has no text.</remarks>
    public string GetRawText() => Encoding.UTF8.GetString(GetRawUtf8Text());

    /// <summary>Gets the UTF-8 text of the element in the document. See <see cref="GetRawText"/>.</summary>
    public ReadOnlySpan<byte> GetRawUtf8Text()
    {
        ref var row = ref Row;
        if (!row.HasToken)
        {
            return default;
        }

        if (row.Kind is TomlDocument.RowKind.Table or TomlDocument.RowKind.ArrayOfTables)
        {
            // The header, up to the end of its line
            var buffer = Document.Buffer;
            var start = row.Token.Start;
            var end = buffer[start..].IndexOfAny((byte)'\r', (byte)'\n');
            return end < 0 ? buffer[start..] : buffer.Slice(start, end);
        }

        return Document.Buffer.Slice(row.Token.Start, row.Token.Length);
    }

    /// <summary>Gets where the element is in the document. The offsets and columns count UTF-16 code units.</summary>
    /// <returns>The location of the value, or of the key of a table without a header; <see langword="null"/> for the root table.</returns>
    public TomlSourceSpan? GetSourceSpan()
    {
        ref var row = ref Row;
        var document = Document;
        if (row.HasToken && row.Kind is not (TomlDocument.RowKind.Table or TomlDocument.RowKind.ArrayOfTables))
        {
            return document.GetSourceSpan(row.Token.Start, row.Token.Start + row.Token.Length - 1);
        }

        if (row.HasToken)
        {
            var raw = GetRawUtf8Text();
            return document.GetSourceSpan(row.Token.Start, row.Token.Start + raw.Length - 1);
        }

        if (row.KeyIndex >= 0 && document.GetKey(row) is { HasKey: true } key)
        {
            return document.GetSourceSpan(key.KeyTokenStart, key.KeyTokenStart + key.KeyTokenLength - 1);
        }

        return null;
    }

    /// <summary>Gets a copy of the element that does not depend on the document, so it can be used after the document is disposed.</summary>
    public TomlElement Clone()
    {
        var document = Document;
        document.CheckNotDisposed();
        return new TomlElement(document.Clone(), _row);
    }

    /// <summary>Gets the text of a string, or the TOML text of other elements.</summary>
    /// <remarks>
    /// The text of a table that is not inline is its keys and sub-tables, without its header, and the text of an array of tables is
    /// an array of inline tables: see <see cref="WriteTo"/>. The other elements give their text as written: see <see cref="GetRawText"/>.
    /// </remarks>
    public override string ToString()
    {
        return ValueKind switch
        {
            TomlValueKind.Undefined => string.Empty,
            TomlValueKind.String => GetString(),
            TomlValueKind.Table when !IsInlineTable => GetTableText(),
            TomlValueKind.Array when IsArrayOfTables => GetArrayOfTablesText(),
            _ => GetRawText(),
        };
    }

    private string GetTableText()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer))
        {
            WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private string GetArrayOfTablesText()
    {
        var buffer = new ArrayBufferWriter<byte>();

        // A value without a key is not a valid document
        var options = new Utf8TomlWriterOptions { SkipValidation = true };
        using (var writer = new Utf8TomlWriter(buffer, options))
        {
            WriteTo(writer);
        }

        // The writer ends the line when it is disposed
        return Encoding.UTF8.GetString(buffer.WrittenSpan[..^options.NewLineBytes.Length]);
    }

    /// <inheritdoc />
    public bool Equals(TomlElement other) => ReferenceEquals(_document, other._document) && _row == other._row;

    /// <inheritdoc />
    public override bool Equals([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] object? obj) => obj is TomlElement other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_document, _row);

    /// <summary>Compares two elements.</summary>
    public static bool operator ==(TomlElement left, TomlElement right) => left.Equals(right);

    /// <summary>Compares two elements.</summary>
    public static bool operator !=(TomlElement left, TomlElement right) => !left.Equals(right);

    private string DebuggerDisplay => _document is null ? "Undefined" : $"ValueKind = {ValueKind} : \"{ToString()}\"";

    private ref TomlDocument.Row GetArrayRow()
    {
        ref var row = ref Row;
        if (row.Kind is not (TomlDocument.RowKind.Array or TomlDocument.RowKind.ArrayOfTables))
        {
            throw CreateInvalidKindException("an array");
        }

        return ref row;
    }

    private ref TomlDocument.Row GetTableRow()
    {
        ref var row = ref Row;
        if (row.Kind is not (TomlDocument.RowKind.Table or TomlDocument.RowKind.InlineTable))
        {
            throw CreateInvalidKindException("a table");
        }

        return ref row;
    }

    private ref TomlDocument.Row GetScalarRow(Utf8TomlTokenType type)
    {
        ref var row = ref Row;
        if (row.Kind != TomlDocument.RowKind.Value || row.Token.Type != type)
        {
            throw CreateInvalidKindException(type switch
            {
                Utf8TomlTokenType.String => "a string",
                Utf8TomlTokenType.Integer => "an integer",
                _ => "a boolean",
            });
        }

        return ref row;
    }

    private InvalidOperationException CreateInvalidKindException(string expected)
    {
        return new InvalidOperationException($"The element of kind '{ValueKind}' is not {expected}.");
    }

    /// <summary>Enumerates the elements of an array.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct ArrayEnumerator : IEnumerable<TomlElement>, IEnumerator<TomlElement>
    {
        private readonly TomlDocument? _document;
        private readonly int _first;
        private int _current;
        private bool _started;

        internal ArrayEnumerator(TomlDocument document, int first)
        {
            _document = document;
            _first = first;
            _current = -1;
            _started = false;
        }

        /// <inheritdoc />
        public readonly TomlElement Current => _current < 0 ? default : new TomlElement(_document!, _current);

        readonly object IEnumerator.Current => Current;

        /// <summary>Gets an enumerator that starts again at the first element.</summary>
        public readonly ArrayEnumerator GetEnumerator() => new(_document!, _first);

        readonly IEnumerator<TomlElement> IEnumerable<TomlElement>.GetEnumerator() => GetEnumerator();

        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <inheritdoc />
        public bool MoveNext()
        {
            if (_document is null)
            {
                return false;
            }

            if (!_started)
            {
                _started = true;
                _current = _first;
            }
            else if (_current >= 0)
            {
                _current = _document.GetRow(_current).NextSibling;
            }

            return _current >= 0;
        }

        /// <inheritdoc />
        public void Reset()
        {
            _current = -1;
            _started = false;
        }

        /// <inheritdoc />
        public readonly void Dispose()
        {
        }
    }

    /// <summary>Enumerates the keys and values of a table.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct TableEnumerator : IEnumerable<TomlProperty>, IEnumerator<TomlProperty>
    {
        private readonly TomlDocument? _document;
        private readonly int _first;
        private int _current;
        private bool _started;

        internal TableEnumerator(TomlDocument document, int first)
        {
            _document = document;
            _first = first;
            _current = -1;
            _started = false;
        }

        /// <inheritdoc />
        public readonly TomlProperty Current => _current < 0 ? default : new TomlProperty(new TomlElement(_document!, _current));

        readonly object IEnumerator.Current => Current;

        /// <summary>Gets an enumerator that starts again at the first key.</summary>
        public readonly TableEnumerator GetEnumerator() => new(_document!, _first);

        readonly IEnumerator<TomlProperty> IEnumerable<TomlProperty>.GetEnumerator() => GetEnumerator();

        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <inheritdoc />
        public bool MoveNext()
        {
            if (_document is null)
            {
                return false;
            }

            if (!_started)
            {
                _started = true;
                _current = _first;
            }
            else if (_current >= 0)
            {
                _current = _document.GetRow(_current).NextSibling;
            }

            return _current >= 0;
        }

        /// <inheritdoc />
        public void Reset()
        {
            _current = -1;
            _started = false;
        }

        /// <inheritdoc />
        public readonly void Dispose()
        {
        }
    }
}
