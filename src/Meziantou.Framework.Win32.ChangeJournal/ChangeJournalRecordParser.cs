using System.Runtime.InteropServices;
using Windows.Win32.System.Ioctl;

namespace Meziantou.Framework.Win32;

/// <summary>Parses the USN records that Windows returns. It calls no Windows API, so it runs on every platform.</summary>
internal static class ChangeJournalRecordParser
{
    /// <summary>
    ///     Offset of the extents inside a <see cref="USN_RECORD_V4"/>. It is a property of the layout rather than of any record,
    ///     so it is computed once instead of once per record.
    /// </summary>
    private static readonly int ExtentsOffset = (int)Marshal.OffsetOf<USN_RECORD_V4>(nameof(USN_RECORD_V4.Extents));

    /// <summary>The largest value that <see cref="DateTime.FromFileTimeUtc(long)"/> accepts.</summary>
    private static readonly long MaximumTimeStamp = DateTime.MaxValue.ToFileTimeUtc();

    /// <summary>Parses the records that follow each other in <paramref name="data"/>, and adds them to <paramref name="entries"/>.</summary>
    /// <exception cref="InvalidDataException">The data is not a sequence of well-formed records.</exception>
    /// <exception cref="NotSupportedException">A record has an unknown version.</exception>
    internal static void ReadEntries(ReadOnlySpan<byte> data, List<ChangeJournalEntry> entries)
    {
        while (!data.IsEmpty)
        {
            entries.Add(ReadEntry(data, out var recordLength));
            data = data[recordLength..];
        }
    }

    /// <summary>Parses the record at the start of <paramref name="data"/>.</summary>
    /// <param name="data">The data that starts with the record, and can hold other data after it.</param>
    /// <param name="recordLength">The length of the record, which is never 0 nor larger than <paramref name="data"/>.</param>
    /// <exception cref="InvalidDataException">The record is not well-formed.</exception>
    /// <exception cref="NotSupportedException">The record has an unknown version.</exception>
    internal static ChangeJournalEntry ReadEntry(ReadOnlySpan<byte> data, out int recordLength)
    {
        var headerLength = unsafe(sizeof(USN_RECORD_COMMON_HEADER));
        if (data.Length < headerLength)
            throw new InvalidDataException($"The change journal returned {data.Length} bytes, which cannot hold a record header");

        // A record must be large enough to hold its own header and must not extend past the data that was returned.
        // Without this check, a length of 0 loops forever and an oversized length covers data that is not the record.
        var header = unsafe(MemoryMarshal.Read<USN_RECORD_COMMON_HEADER>(data));
        if (header.RecordLength < headerLength || header.RecordLength > (uint)data.Length)
            throw new InvalidDataException($"The change journal returned a record of length {header.RecordLength}, which does not fit in the {data.Length} bytes that hold it");

        recordLength = (int)header.RecordLength;

        // Everything below is read from the record only, so its offsets and lengths cannot reach the next one
        var record = data[..recordLength];
        switch (header)
        {
            case { MajorVersion: 2, MinorVersion: 0 }:
                {
                    var entry = ReadStructure<USN_RECORD_V2>(header, record, unsafe(sizeof(USN_RECORD_V2)));
                    EnsureValidTimeStamp(entry.TimeStamp);
                    return new ChangeJournalEntryVersion2or3(entry, GetFileName(record, entry.FileNameOffset, entry.FileNameLength));
                }

            case { MajorVersion: 3, MinorVersion: 0 }:
                {
                    var entry = ReadStructure<USN_RECORD_V3>(header, record, unsafe(sizeof(USN_RECORD_V3)));
                    EnsureValidTimeStamp(entry.TimeStamp);
                    return new ChangeJournalEntryVersion2or3(entry, GetFileName(record, entry.FileNameOffset, entry.FileNameLength));
                }

            case { MajorVersion: 4, MinorVersion: 0 }:
                {
                    // The structure includes the first extent, which a record without extents does not have
                    var entry = ReadStructure<USN_RECORD_V4>(header, record, ExtentsOffset);
                    return new ChangeJournalEntryVersion4(entry, GetExtents(record, entry.NumberOfExtents, entry.ExtentSize));
                }

            default:
                throw new NotSupportedException($"Record version {header.MajorVersion}.{header.MinorVersion} is not supported");
        }
    }

    /// <summary>Reads the versioned structure of a record. The members after <paramref name="minimumLength"/> are zero when the record does not hold them.</summary>
    private static TStructure ReadStructure<TStructure>(USN_RECORD_COMMON_HEADER header, ReadOnlySpan<byte> record, int minimumLength)
        where TStructure : unmanaged
    {
        if (record.Length < minimumLength)
            throw new InvalidDataException($"The change journal returned a version {header.MajorVersion}.{header.MinorVersion} record of length {record.Length}, which is smaller than the {minimumLength}-byte structure it declares");

        unsafe
        {
            TStructure result = default;
            var destination = new Span<byte>(&result, sizeof(TStructure));
            record[..Math.Min(record.Length, destination.Length)].CopyTo(destination);
            return result;
        }
    }

    private static void EnsureValidTimeStamp(long timeStamp)
    {
        if (timeStamp < 0 || timeStamp > MaximumTimeStamp)
            throw new InvalidDataException($"The change journal returned a record whose time stamp, {timeStamp}, is not a valid date");
    }

    private static string GetFileName(ReadOnlySpan<byte> record, ushort fileNameOffset, ushort fileNameLength)
    {
        // The name is stored inside the record, so it must not extend past the record's own length.
        if (fileNameOffset + fileNameLength > record.Length)
            throw new InvalidDataException($"The change journal returned a record of length {record.Length} holding a file name of {fileNameLength} bytes at offset {fileNameOffset}");

        // Names in a USN record are always UTF-16. They can hold unpaired surrogates, which an encoding would replace.
        return new string(unsafe(MemoryMarshal.Cast<byte, char>(record.Slice(fileNameOffset, fileNameLength))));
    }

    private static ChangeJournalEntryExtent[] GetExtents(ReadOnlySpan<byte> record, ushort count, ushort extentSize)
    {
        if (count is 0)
            return [];

        // The extents are stored inside the record, so they must not extend past the record's own length.
        if (extentSize < unsafe(sizeof(USN_RECORD_EXTENT)) || ExtentsOffset + ((long)count * extentSize) > record.Length)
            throw new InvalidDataException($"The change journal returned a record of length {record.Length} holding {count} extents of {extentSize} bytes at offset {ExtentsOffset}");

        var extents = new ChangeJournalEntryExtent[count];
        for (var i = 0; i < extents.Length; i++)
        {
            extents[i] = new ChangeJournalEntryExtent(unsafe(MemoryMarshal.Read<USN_RECORD_EXTENT>(record[(ExtentsOffset + (i * extentSize))..])));
        }

        return extents;
    }
}
