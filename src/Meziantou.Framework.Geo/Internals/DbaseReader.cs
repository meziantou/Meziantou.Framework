using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Reads the records of a dBASE III/IV file (<c>.dbf</c>), in order, from a stream that may not be seekable.</summary>
internal sealed class DbaseReader
{
    private const int HeaderLength = 32;
    private const int FieldDescriptorLength = 32;

    private const string HeaderTooShortMessage = "The .dbf file is too short to have a header.";
    private const string TruncatedMessage = "The .dbf file is truncated.";
    private const string RecordsMissingMessage = "The .dbf file is truncated: it has fewer records than its header says.";

    private readonly Stream _stream;
    private readonly Field[] _fields;
    private readonly byte[] _record;
    private readonly DbaseTextDecoder _decoder;

    private DbaseReader(Stream stream, byte[] header, byte[] descriptors, Encoding? encoding, string? codePage)
    {
        _stream = stream;
        var recordLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10));
        RecordCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        _decoder = DbaseTextDecoder.Create(encoding, codePage, header[29]);

        // The field descriptors end with 0x0D; the header may have more bytes after it, such as the database container of Visual FoxPro
        var descriptorsEnd = 0;
        while (descriptorsEnd + FieldDescriptorLength <= descriptors.Length && descriptors[descriptorsEnd] is not 0x0D)
        {
            descriptorsEnd += FieldDescriptorLength;
        }

        // Clipper and FoxPro write the length of a long character field on two bytes. The second one is the decimal count of
        // the other fields, and some writers give one to the character fields too: it is not a length when the fields would
        // be longer than the record.
        var hasLongFields = GetRecordLength(descriptors.AsSpan(0, descriptorsEnd), hasLongFields: true) <= recordLength;
        if (!hasLongFields && GetRecordLength(descriptors.AsSpan(0, descriptorsEnd), hasLongFields: false) > recordLength)
            throw new FormatException("The fields of the .dbf file are longer than its records.");

        var fields = new List<Field>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var offset = 1; // The deletion flag
        for (var position = 0; position < descriptorsEnd; position += FieldDescriptorLength)
        {
            var descriptor = descriptors.AsSpan(position, FieldDescriptorLength);

            // A field of length 0 has no value. A small file can have thousands of them, and give each of its bytes, which is
            // a record, as many properties.
            var length = GetFieldLength(descriptor, hasLongFields);
            if (length is 0)
                continue;

            var nameBytes = descriptor[..11];
            var nameLength = nameBytes.IndexOf((byte)0);
            var name = _decoder.Decode(nameLength < 0 ? nameBytes : nameBytes[..nameLength]).Trim();
            fields.Add(new Field(GetUniqueName(names, name), (char)descriptor[11], offset, length));
            offset += length;
        }

        _fields = [.. fields];
        _record = new byte[recordLength];
    }

    /// <summary>Gets the number of records, from the header.</summary>
    public int RecordCount { get; }

    /// <summary>Creates a reader, reading the header of the file.</summary>
    public static DbaseReader Create(Stream stream, Encoding? encoding, string? codePage)
    {
        var header = new byte[HeaderLength];
        ReadExactly(stream, header, HeaderTooShortMessage);
        var descriptors = new byte[GetHeaderLength(header) - HeaderLength];
        ReadExactly(stream, descriptors, TruncatedMessage);
        return new DbaseReader(stream, header, descriptors, encoding, codePage);
    }

    /// <summary>Creates a reader, reading the header of the file asynchronously.</summary>
    public static async ValueTask<DbaseReader> CreateAsync(Stream stream, Encoding? encoding, string? codePage, CancellationToken cancellationToken)
    {
        var header = new byte[HeaderLength];
        await ReadExactlyAsync(stream, header, HeaderTooShortMessage, cancellationToken).ConfigureAwait(false);
        var descriptors = new byte[GetHeaderLength(header) - HeaderLength];
        await ReadExactlyAsync(stream, descriptors, TruncatedMessage, cancellationToken).ConfigureAwait(false);
        return new DbaseReader(stream, header, descriptors, encoding, codePage);
    }

    /// <summary>Reads the next record.</summary>
    /// <returns>The values of the fields, by name, or <see langword="null"/> when the record is marked as deleted.</returns>
    public Dictionary<string, object?>? Read()
    {
        ReadExactly(_stream, _record, RecordsMissingMessage);
        return ParseRecord();
    }

    /// <summary>Reads the next record asynchronously.</summary>
    /// <returns>The values of the fields, by name, or <see langword="null"/> when the record is marked as deleted.</returns>
    public async ValueTask<Dictionary<string, object?>?> ReadAsync(CancellationToken cancellationToken)
    {
        await ReadExactlyAsync(_stream, _record, RecordsMissingMessage, cancellationToken).ConfigureAwait(false);
        return ParseRecord();
    }

    private Dictionary<string, object?>? ParseRecord()
    {
        if (_record[0] is (byte)'*')
            return null;

        var properties = new Dictionary<string, object?>(_fields.Length, StringComparer.Ordinal);
        foreach (var field in _fields)
        {
            properties[field.Name] = ReadValue(field, _record.AsSpan(field.Offset, field.Length));
        }

        return properties;
    }

    private static int GetFieldLength(ReadOnlySpan<byte> descriptor, bool hasLongFields) =>
        hasLongFields && descriptor[11] is (byte)'C' ? BinaryPrimitives.ReadUInt16LittleEndian(descriptor[16..]) : descriptor[16];

    private static int GetRecordLength(ReadOnlySpan<byte> descriptors, bool hasLongFields)
    {
        var length = 1; // The deletion flag
        for (; !descriptors.IsEmpty; descriptors = descriptors[FieldDescriptorLength..])
        {
            length += GetFieldLength(descriptors, hasLongFields);
        }

        return length;
    }

    private static int GetHeaderLength(byte[] header)
    {
        var recordCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var headerLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
        var recordLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10));
        if (recordCount > int.MaxValue || headerLength < HeaderLength + 1 || recordLength < 1)
            throw new FormatException("The header of the .dbf file is invalid.");

        return headerLength;
    }

    private object? ReadValue(Field field, ReadOnlySpan<byte> value)
    {
        switch (field.Type)
        {
            case 'N' or 'F':
                var number = value.Trim((byte)' ');
                if (number.IsEmpty || number[0] is (byte)'*')
                    return null;

                return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : null;

            case 'L':
                return value.IsEmpty ? null : (char)value[0] switch
                {
                    'T' or 't' or 'Y' or 'y' => true,
                    'F' or 'f' or 'N' or 'n' => false,
                    _ => null,
                };

            case 'D':
                var date = value.Trim((byte)' ');
                if (date.Length is 8 && int.TryParse(date[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year) &&
                    int.TryParse(date[4..6], NumberStyles.None, CultureInfo.InvariantCulture, out var month) &&
                    int.TryParse(date[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var day) &&
                    year >= 1 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    return new DateOnly(year, month, day);
                }

                return null;

            case 'C':
                var text = CutAtNull(value).TrimEnd((byte)' ');
                return text.IsEmpty ? null : _decoder.Decode(text);

            default:
                // The other types (memo block numbers, FoxPro types) as their text, as GDAL does, without the padding
                var other = CutAtNull(value).Trim((byte)' ');
                return other.IsEmpty ? null : _decoder.Decode(other);
        }
    }

    // A value ends at its first NUL byte, as shapelib reads it as a C string: the NUL bytes pad it, after its spaces or instead of them
    private static ReadOnlySpan<byte> CutAtNull(ReadOnlySpan<byte> value)
    {
        var end = value.IndexOf((byte)0);
        return end < 0 ? value : value[..end];
    }

    private static string GetUniqueName(HashSet<string> names, string name)
    {
        var unique = name;
        for (var i = 1; !names.Add(unique); i++)
        {
            unique = name + "_" + i.ToString(CultureInfo.InvariantCulture);
        }

        return unique;
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer, string message)
    {
        if (stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length)
            throw new FormatException(message);
    }

    private static async ValueTask ReadExactlyAsync(Stream stream, Memory<byte> buffer, string message, CancellationToken cancellationToken)
    {
        if (await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < buffer.Length)
            throw new FormatException(message);
    }

    private readonly record struct Field(string Name, char Type, int Offset, int Length);
}
