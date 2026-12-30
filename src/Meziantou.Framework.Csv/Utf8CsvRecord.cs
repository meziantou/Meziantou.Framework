using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv;

/// <summary>A record read by <see cref="Utf8CsvReader"/>. It is valid until the next record is read.</summary>
public readonly ref struct Utf8CsvRecord
{
    private readonly CsvParser<byte> _parser;
    private readonly ReadOnlySpan<byte> _data;

    // The loops that read the values keep the record in registers, with their own state: the record has as few fields as possible. The span of the ends
    // of the columns (see CsvParser.RowColumnEnds) is a reference, and the lowest bit of the column count is clear when the values are the raw values.
    private readonly ref readonly int _columnEnds;
    private readonly int _columnCountAndFlags;

    internal Utf8CsvRecord(CsvParser<byte> parser)
    {
        _parser = parser;
        _data = parser.Data;
        _columnEnds = ref unsafe(MemoryMarshal.GetReference(parser.RowColumnEnds));
        _columnCountAndFlags = parser.RowColumnCountAndFlags;
    }

    /// <summary>Gets the number of columns of the record. An empty line has no column.</summary>
    public int ColumnCount => _columnCountAndFlags >> 2;

    /// <summary>Gets the UTF-8 bytes of the record, as they are in the data, without its line terminator.</summary>
    public ReadOnlySpan<byte> RawUtf8Span => _parser is null ? default : _parser.RowSpan;

    /// <summary>Gets the 0-based index of the record. The header row and the comment lines are not counted.</summary>
    public long RowIndex => _parser.RecordIndex;

    /// <summary>Gets the 1-based line number where the record starts.</summary>
    public long LineNumber => _parser.LineNumber;

    /// <summary>Gets the value of a column.</summary>
    /// <param name="index">The 0-based index of the column.</param>
    /// <exception cref="ArgumentOutOfRangeException">The record has no column at <paramref name="index"/>.</exception>
    public Utf8CsvField this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)ColumnCount)
                ThrowIndexOutOfRange(index, ColumnCount);

            // There is one more end than columns
            ref readonly var columnEnd = ref unsafe(Unsafe.Add(ref Unsafe.AsRef(in _columnEnds), index));
            var raw = CsvParser<byte>.SliceColumn(_data, columnEnd + 1, unsafe(Unsafe.Add(ref Unsafe.AsRef(in columnEnd), 1)));
            if ((_columnCountAndFlags & 1) == 0)
                return new Utf8CsvField(_parser, index, raw, isQuoted: false);

            _parser.GetValue(index, raw, out var value, out var isQuoted);
            return new Utf8CsvField(_parser, index, value, isQuoted);
        }
    }

    /// <summary>Gets the value of a column.</summary>
    /// <param name="index">The index of the column, which can be from the end, such as <c>^1</c> for the last column.</param>
    /// <exception cref="ArgumentOutOfRangeException">The record has no column at <paramref name="index"/>.</exception>
    public Utf8CsvField this[Index index] => this[index.GetOffset(ColumnCount)];

    /// <summary>Gets the value of the column with the specified name in the header row.</summary>
    /// <param name="columnName">The name of the column.</param>
    /// <exception cref="InvalidOperationException">The reader has no header row.</exception>
    /// <exception cref="KeyNotFoundException">The header row has no column with this name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The record is shorter than the header row and has no value for this column.</exception>
    public Utf8CsvField this[string columnName]
    {
        get
        {
            if (!_parser.TryGetColumnIndex(columnName, out var index))
                throw new KeyNotFoundException($"The header row has no column named '{columnName}'.");

            return this[index];
        }
    }

    /// <summary>Gets the value of the column with the specified name in the header row.</summary>
    /// <param name="columnName">The name of the column.</param>
    /// <param name="field">The value of the column.</param>
    /// <returns><see langword="true"/> when the header row has a column with this name and the record has a value for it; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="InvalidOperationException">The reader has no header row.</exception>
    public bool TryGetField(string columnName, out Utf8CsvField field)
    {
        if (_parser.TryGetColumnIndex(columnName, out var index) && index < ColumnCount)
        {
            field = this[index];
            return true;
        }

        field = default;
        return false;
    }

    /// <summary>Gets the values of all the columns as strings.</summary>
    /// <returns>The values of the record.</returns>
    public string[] ToStringArray()
    {
        var result = new string[ColumnCount];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = this[i].ToString();
        }

        return result;
    }

    /// <summary>Gets the text of the record, as it is in the data.</summary>
    /// <returns>The text of the record.</returns>
    public override string ToString() => Utf8Transcoder.GetString(RawUtf8Span);

    [DoesNotReturn]
    private static void ThrowIndexOutOfRange(int index, int columnCount)
    {
        throw new ArgumentOutOfRangeException(nameof(index), index, $"The record has {columnCount.ToString(CultureInfo.InvariantCulture)} columns.");
    }
}
