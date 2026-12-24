using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Win32.ChangeJournalFuzz;

/// <summary>
/// The records of the journal come from a driver as variable-length structures whose offsets and lengths are part of the
/// data. <see cref="ChangeJournalRecordParser.ReadEntries"/> accepts exactly the buffers a reference reader accepts, and
/// reports the values this reader finds inside each record. It throws <see cref="InvalidDataException"/> for the others,
/// and <see cref="NotSupportedException"/> when it reaches a record of an unknown version.
/// </summary>
public static class ChangeJournalFuzzTargets
{
    private const int HeaderLength = 8;
    private const int Version4ExtentsOffset = 64;
    private const int ExtentLength = 16;

    private static readonly DateTime SeedTimeStamp = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static readonly byte[][] Tokens =
    [
        // Versions of the record (major, minor)
        [2, 0, 0, 0], [3, 0, 0, 0], [4, 0, 0, 0], [5, 0, 0, 0],

        // Lengths of a record, of a structure without its name or extents, and of an extent
        [0, 0, 0, 0], [8, 0, 0, 0], [60, 0, 0, 0], [64, 0, 0, 0], [76, 0, 0, 0], [80, 0, 0, 0], [96, 0, 0, 0], [0xFF, 0xFF, 0xFF, 0xFF], [0xFF, 0xFF, 0xFF, 0x7F],
        [60, 0], [76, 0], [16, 0], [0xFF, 0xFF],

        // Time stamps: the last valid one, the next one, and a negative one
        [0xFF, 0x3F, 0xC0, 0xD1, 0x5E, 0x5A, 0xC8, 0x24], [0x00, 0x40, 0xC0, 0xD1, 0x5E, 0x5A, 0xC8, 0x24], [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
    ];

    /// <summary>The input is the part of a buffer that holds the records.</summary>
    [FuzzTarget("changejournal-records")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ReadEntries(ReadOnlySpan<byte> data)
    {
        var entries = new List<ChangeJournalEntry>();
        var actual = Outcome.Valid;
        try
        {
            ChangeJournalRecordParser.ReadEntries(data, entries);
        }
        catch (InvalidDataException)
        {
            actual = Outcome.Invalid;
        }
        catch (NotSupportedException)
        {
            actual = Outcome.UnknownVersion;
        }

        // The entries read before an invalid record are the ones of the records that precede it
        var count = 0;
        var expected = Outcome.Valid;
        while (!data.IsEmpty)
        {
            expected = Validate(data, out var length);
            if (expected is not Outcome.Valid)
                break;

            FuzzAssert.True(count < entries.Count, $"The record {count} is missing");
            CheckEntry(entries[count], data[..length]);
            count++;
            data = data[length..];
        }

        FuzzAssert.Equal(expected, actual, "Outcome");
        FuzzAssert.Equal(count, entries.Count, "Number of entries");
    }

    private static Outcome Validate(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < HeaderLength)
            return Outcome.Invalid;

        var recordLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (recordLength < HeaderLength || recordLength > data.Length)
            return Outcome.Invalid;

        length = (int)recordLength;
        var record = data[..length];
        var minorVersion = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
        return (BinaryPrimitives.ReadUInt16LittleEndian(record[4..]), minorVersion) switch
        {
            (2, 0) => ValidateFileRecord(record, structureLength: 64, timeStampOffset: 32, nameOffset: 56),
            (3, 0) => ValidateFileRecord(record, structureLength: 80, timeStampOffset: 48, nameOffset: 72),
            (4, 0) => ValidateRangeRecord(record),
            _ => Outcome.UnknownVersion,
        };
    }

    private static Outcome ValidateFileRecord(ReadOnlySpan<byte> record, int structureLength, int timeStampOffset, int nameOffset)
    {
        if (record.Length < structureLength)
            return Outcome.Invalid;

        var timeStamp = BinaryPrimitives.ReadInt64LittleEndian(record[timeStampOffset..]);
        if (timeStamp < 0 || timeStamp > DateTime.MaxValue.ToFileTimeUtc())
            return Outcome.Invalid;

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record[nameOffset..]);
        var nameStart = BinaryPrimitives.ReadUInt16LittleEndian(record[(nameOffset + 2)..]);
        return nameStart + nameLength <= record.Length ? Outcome.Valid : Outcome.Invalid;
    }

    private static Outcome ValidateRangeRecord(ReadOnlySpan<byte> record)
    {
        if (record.Length < Version4ExtentsOffset)
            return Outcome.Invalid;

        var count = BinaryPrimitives.ReadUInt16LittleEndian(record[60..]);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(record[62..]);
        return count is 0 || (size >= ExtentLength && Version4ExtentsOffset + ((long)count * size) <= record.Length) ? Outcome.Valid : Outcome.Invalid;
    }

    private static void CheckEntry(ChangeJournalEntry entry, ReadOnlySpan<byte> record)
    {
        var majorVersion = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
        FuzzAssert.Equal(new Version(majorVersion, 0), entry.Version, "Version");
        switch (entry)
        {
            case ChangeJournalEntryVersion2or3 file when majorVersion is 2:
                FuzzAssert.Equal(new FileIdentifier(BinaryPrimitives.ReadUInt64LittleEndian(record[8..])), file.ReferenceNumber, "ReferenceNumber");
                FuzzAssert.Equal(new FileIdentifier(BinaryPrimitives.ReadUInt64LittleEndian(record[16..])), file.ParentReferenceNumber, "ParentReferenceNumber");
                CheckFileEntry(file, record, usnOffset: 24);
                break;

            case ChangeJournalEntryVersion2or3 file when majorVersion is 3:
                FuzzAssert.Equal(new FileIdentifier(BinaryPrimitives.ReadUInt128LittleEndian(record[8..])), file.ReferenceNumber, "ReferenceNumber");
                FuzzAssert.Equal(new FileIdentifier(BinaryPrimitives.ReadUInt128LittleEndian(record[24..])), file.ParentReferenceNumber, "ParentReferenceNumber");
                CheckFileEntry(file, record, usnOffset: 40);
                break;

            case ChangeJournalEntryVersion4 range when majorVersion is 4:
                FuzzAssert.Equal(new FileIdentifier(BinaryPrimitives.ReadUInt128LittleEndian(record[8..])), range.ReferenceNumber, "ReferenceNumber");
                FuzzAssert.Equal(new FileIdentifier(BinaryPrimitives.ReadUInt128LittleEndian(record[24..])), range.ParentReferenceNumber, "ParentReferenceNumber");
                FuzzAssert.Equal(BinaryPrimitives.ReadInt64LittleEndian(record[40..]), range.UniqueSequenceNumber.Value, "UniqueSequenceNumber");
                FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(record[48..]), (uint)range.Reason, "Reason");
                FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(record[52..]), (uint)range.Source, "Source");
                FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(record[56..]), range.RemainingExtents, "RemainingExtents");
                FuzzAssert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(record[60..]), range.Extents.Count, "Number of extents");
                var size = BinaryPrimitives.ReadUInt16LittleEndian(record[62..]);
                for (var i = 0; i < range.Extents.Count; i++)
                {
                    var extent = record[(Version4ExtentsOffset + (i * size))..];
                    FuzzAssert.Equal(BinaryPrimitives.ReadInt64LittleEndian(extent), range.Extents[i].Offset, "Offset of an extent");
                    FuzzAssert.Equal(BinaryPrimitives.ReadInt64LittleEndian(extent[8..]), range.Extents[i].Length, "Length of an extent");
                }

                break;

            default:
                FuzzAssert.Fail($"The entry of a version {majorVersion} record is a {entry.GetType()}");
                break;
        }
    }

    // The members from the USN to the name are the same in the versions 2 and 3
    private static void CheckFileEntry(ChangeJournalEntryVersion2or3 entry, ReadOnlySpan<byte> record, int usnOffset)
    {
        var members = record[usnOffset..];
        FuzzAssert.Equal(BinaryPrimitives.ReadInt64LittleEndian(members), entry.UniqueSequenceNumber.Value, "UniqueSequenceNumber");
        FuzzAssert.Equal(BinaryPrimitives.ReadInt64LittleEndian(members[8..]), entry.TimeStamp.ToFileTimeUtc(), "TimeStamp");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(members[16..]), (uint)entry.Reason, "Reason");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(members[20..]), (uint)entry.Source, "Source");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(members[24..]), entry.SecurityId, "SecurityId");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(members[28..]), (uint)entry.Attributes, "Attributes");

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(members[32..]);
        var name = record.Slice(BinaryPrimitives.ReadUInt16LittleEndian(members[34..]), nameLength);
        FuzzAssert.Equal(nameLength / sizeof(char), entry.Name.Length, "Length of the name");
        for (var i = 0; i < entry.Name.Length; i++)
        {
            FuzzAssert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(name[(i * sizeof(char))..]), (ushort)entry.Name[i], "Character of the name");
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var version2 = CreateFileRecord(majorVersion: 2, "test.txt");
        var version3 = CreateFileRecord(majorVersion: 3, "example.log");
        var version4 = CreateRangeRecord(extentCount: 2);

        yield return ("empty", []);
        yield return ("version2", version2);
        yield return ("version2-no-name", CreateFileRecord(majorVersion: 2, ""));
        yield return ("version3", version3);
        yield return ("version3-no-name", CreateFileRecord(majorVersion: 3, ""));
        yield return ("version3-unpaired-surrogate", CreateFileRecord(majorVersion: 3, "a\uD800b"));
        yield return ("version4", version4);
        yield return ("version4-no-extent", CreateRangeRecord(extentCount: 0));
        yield return ("version4-larger-extents", CreateRangeRecord(extentCount: 2, extentSize: 24));
        yield return ("several", [.. version2, .. version4, .. version3]);
        yield return ("trailing-bytes", [.. version2, 1, 2, 3]);
        yield return ("truncated", version3[..^8]);
        yield return ("zero-length", new byte[80]);
        yield return ("name-past-the-end", With(version2, 56, [0, 16]));
        yield return ("extents-past-the-end", With(version4, 60, [0, 2]));
        yield return ("small-extents", With(version4, 62, [8, 0]));
        yield return ("small-record", With(version4, 0, [40, 0]));
        yield return ("invalid-time-stamp", With(version2, 32, [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F]));
        yield return ("unknown-version", [.. version2, .. With(version3, 4, [5, 0])]);
        yield return ("unknown-minor-version", With(version2, 6, [1, 0]));
    }

    private static byte[] With(byte[] record, int offset, ReadOnlySpan<byte> bytes)
    {
        var copy = record.ToArray();
        bytes.CopyTo(copy.AsSpan(offset));
        return copy;
    }

    private static byte[] CreateFileRecord(ushort majorVersion, string name)
    {
        // The identifiers are the only members whose size changes between the versions 2 and 3
        var identifierLength = majorVersion is 2 ? 8 : 16;
        var membersOffset = HeaderLength + (2 * identifierLength);
        var nameOffset = membersOffset + 36;
        var record = new byte[(nameOffset + (name.Length * sizeof(char)) + 7) & ~7];
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)record.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), majorVersion);
        record.AsSpan(HeaderLength, 2 * identifierLength).Fill(0x5A);

        var members = record.AsSpan(membersOffset);
        BinaryPrimitives.WriteInt64LittleEndian(members, 4096);
        BinaryPrimitives.WriteInt64LittleEndian(members[8..], SeedTimeStamp.ToFileTimeUtc());
        BinaryPrimitives.WriteUInt32LittleEndian(members[16..], (uint)ChangeReason.FileCreate);
        BinaryPrimitives.WriteUInt32LittleEndian(members[20..], (uint)SourceInformation.AuxiliaryData);
        BinaryPrimitives.WriteUInt32LittleEndian(members[24..], 7);
        BinaryPrimitives.WriteUInt32LittleEndian(members[28..], (uint)FileAttributes.Archive);
        BinaryPrimitives.WriteUInt16LittleEndian(members[32..], (ushort)(name.Length * sizeof(char)));
        BinaryPrimitives.WriteUInt16LittleEndian(members[34..], (ushort)nameOffset);
        var nameBytes = unsafe(MemoryMarshal.AsBytes(name.AsSpan()));
        nameBytes.CopyTo(record.AsSpan(nameOffset));
        return record;
    }

    private static byte[] CreateRangeRecord(ushort extentCount, ushort extentSize = ExtentLength)
    {
        var record = new byte[Version4ExtentsOffset + (extentCount * extentSize)];
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)record.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 4);
        record.AsSpan(HeaderLength, 32).Fill(0xA5);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(40), 16384);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(48), (uint)ChangeReason.DataOverwrite);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(56), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(60), extentCount);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(62), extentSize);
        for (var i = 0; i < extentCount; i++)
        {
            var extent = record.AsSpan(Version4ExtentsOffset + (i * extentSize));
            BinaryPrimitives.WriteInt64LittleEndian(extent, 1000 + i);
            BinaryPrimitives.WriteInt64LittleEndian(extent[8..], 2000 + i);
        }

        return record;
    }

    private enum Outcome
    {
        Valid,
        Invalid,
        UnknownVersion,
    }
}
