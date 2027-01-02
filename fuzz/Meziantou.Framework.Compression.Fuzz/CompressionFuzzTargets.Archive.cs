using System.Formats.Tar;
using System.Text;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

/// <summary>
/// The readers and the decoders of Meziantou.Framework.Compression reject invalid data with an <see cref="InvalidDataException"/>
/// (an <see cref="Compression.ArchivePasswordException"/> for a wrong password), or a <see cref="NotSupportedException"/> for a
/// method they do not support, and never throw anything else. The encoders produce data the decoders read back unchanged.
/// </summary>
public static partial class CompressionFuzzTargets
{
    private const string ArchiveTestDataPrefix = "TestData/Archive/";

    // The content read from an entry is at most 1 MB
    private const int MaxArchiveEntryOutput = 1 << 20;

    // The seeds of the other formats that the detection and the generic readers start from (one or two of each).
    private static string[] ArchiveSeedFiles =>
    [
        "TestData/Zip/deflate.zip", "TestData/Zip/sfx.zip", "TestData/SevenZip/lzma2.7z", "TestData/Rar/generated-rar4-stored.rar",
        "TestData/Rar/generated-rar5-compressed.rar", "TestData/Zip/split-infozip.zip", "TestData/Zpaq/versions.zpaq",
    ];

    // Written as FuzzText encodes bytes: a byte from 0x80 that is not part of UTF-8 is the unpaired surrogate U+DC00 + byte
    private static byte[][] ArchiveTokens =>
    FuzzDictionary.Binary([
        "PK\u0003\u0004", "PK\u0005\u0006", "7z\u00BC\u00AF'\u001C", "Rar!\u001A\u0007\u0000", "Rar!\u001A\u0007\u0001\u0000", "BZh9",
        "\u00FD7zXZ\u0000", "(\u00B5/\u00FD", "P*M\u0018", "LZIP", "\u001F\u008B", "\u001F\u009D", "ustar\u0000", "ustar  \u0000", "MZ",
        "7kSt\u00A01\u0083\u00D3\u008C\u00B2(\u00B0\u00D3zPQ\u0002\u0001", "././@LongLink", "PaxHeader", "path=", "linkpath=", "size=", "mtime=", "atime=", "ctime=", "LIBARCHIVE.creationtime=",
        "GNU.sparse.map=", "GNU.sparse.name=", "GNU.sparse.size=", "GNU.sparse.realsize=", "GNU.sparse.offset=", "GNU.sparse.numbytes=",
        "GNU.sparse.major=1\n", "GNU.sparse.minor=0\n",
    ]);

    /// <summary>
    /// <c>data</c>: any data. <see cref="ArchiveFile.DetectFormat(Stream)"/> never throws and restores the position of the
    /// stream; <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/> opens the formats it reports, or rejects
    /// invalid data with an <see cref="InvalidDataException"/> (an <see cref="ArchivePasswordException"/> for a wrong password,
    /// a <see cref="NotSupportedException"/> for a method it does not support), and never throws anything else. The asynchronous
    /// methods give the same results, without any synchronous read. A tar archive is detected whatever its first name is, and a
    /// skippable frame before Zstandard data changes nothing.
    /// </summary>
    [FuzzTarget("archive-detect", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetArchiveDetectSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void ArchiveDetectTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        using var stream = new MemoryStream(bytes, writable: false);
        var info = ArchiveFile.DetectFormat(stream);
        FuzzAssert.Equal(0L, stream.Position, "DetectFormat does not restore the position of the stream");
        FuzzAssert.Equal(info, ArchiveFile.DetectFormat(stream), "DetectFormat returns another format the second time");
        using var asyncStream = new SeekableAsyncOnlyFuzzStream(bytes);
        FuzzAssert.Equal(info, ArchiveFile.DetectFormatAsync(asyncStream).GetAwaiter().GetResult(), "DetectFormatAsync returns another format than DetectFormat");
        FuzzAssert.Equal(0L, asyncStream.Position, "DetectFormatAsync does not restore the position of the stream");
        FuzzAssert.Equal(
            DescribeArchive(() => ArchiveFile.Open(stream, CreateArchiveOptions(), leaveOpen: true)),
            DescribeArchive(() => ArchiveFile.OpenAsync(asyncStream, CreateArchiveOptions(), leaveOpen: true).GetAwaiter().GetResult()),
            "ArchiveFile.OpenAsync does not open the same archive as ArchiveFile.Open");

        if (info is { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.None })
        {
            CheckTarIsDetectedWhateverItsFirstName(bytes);
        }
        else if (info.CompressionFormat is CompressionFormat.Zstandard)
        {
            var prefixed = AddSkippableFrame(bytes);
            FuzzAssert.Equal(info, ArchiveFile.DetectFormat(new MemoryStream(prefixed)), "A skippable frame before Zstandard data changes the format");
            stream.Position = 0;
            FuzzAssert.Equal(
                DescribeArchive(() => ArchiveFile.Open(stream, CreateArchiveOptions(), leaveOpen: true)),
                DescribeArchive(() => ArchiveFile.Open(new MemoryStream(prefixed), CreateArchiveOptions())),
                "A skippable frame before Zstandard data changes the archive");
        }

        // An archive that is open moves the position of the stream
        stream.Position = 0;

        try
        {
            using var archive = ArchiveFile.Open(stream, CreateArchiveOptions(), leaveOpen: true);
            FuzzAssert.True(info.SupportsRandomAccess, "ArchiveFile.Open opens data whose format is unknown");
            FuzzAssert.Equal(info.Format, archive.Format, "ArchiveFile.Open opens another format than the detected one");
            foreach (var entry in archive.Entries)
            {
                ExerciseEntry(entry, entry.Open);
            }
        }
        catch (Exception ex) when (IsArchiveFuzzException(ex))
        {
        }
    }

    /// <summary>Checks that a tar archive is still detected when its first name starts with the signature of a compression format.</summary>
    private static void CheckTarIsDetectedWhateverItsFirstName(byte[] tar)
    {
        // (a tar archive without entries has no header)
        if (!tar.AsSpan(0, 512).ContainsAnyExcept((byte)0))
            return;

        foreach (var signature in new[] { "LZIP", "BZh1", "BZh9", "P*M\u0018" })
        {
            var renamed = tar.ToArray();
            Encoding.ASCII.GetBytes(signature, renamed);
            WriteTarChecksum(renamed.AsSpan(0, 512));
            FuzzAssert.Equal(new ArchiveFormatInfo(ArchiveFormat.Tar, CompressionFormat.None), ArchiveFile.DetectFormat(new MemoryStream(renamed)), $"A tar archive whose first name starts with '{signature}' is not detected");
        }
    }

    /// <summary>Adds a skippable frame before Zstandard data. Its length depends on the data, so that it ends inside or outside the bytes that are read to detect the format.</summary>
    private static byte[] AddSkippableFrame(byte[] data)
    {
        var length = data.Length % 1100;
        return [(byte)(0x50 + (data.Length % 16)), 0x2A, 0x4D, 0x18, .. BitConverter.GetBytes(length), .. new byte[length], .. data];
    }

    /// <summary>Opens an archive, and gets the names and the lengths of its entries, or the exception.</summary>
    private static string DescribeArchive(Func<Archive> open)
    {
        try
        {
            using var archive = open();
            return string.Join('\n', archive.Entries.Select(entry => FormattableString.Invariant($"{entry.FullName}: {entry.Length}")).Prepend(archive.Format.ToString()));
        }
        catch (Exception ex) when (IsArchiveFuzzException(ex))
        {
            return $"{ex.GetType()}: {ex.Message}";
        }
    }

    /// <summary>
    /// <c>readSize, data</c>: an archive, read forward only by <see cref="ArchiveReader.Create(Stream, ArchiveReaderOptions?, bool)"/>
    /// from a non-seekable stream whose reads return at most <c>1 + readSize * 64</c> bytes. It rejects invalid data as
    /// <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/> does. For an uncompressed tar archive that both
    /// read without error, the entries are the same, in the same order, with the same content. A skippable frame before
    /// Zstandard data does not change the entries.
    /// </summary>
    [FuzzTarget("archive-reader", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetArchiveReaderSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void ArchiveReaderTarget(byte readSizeByte, ReadOnlySpan<byte> data)
    {
        var readSize = 1 + (readSizeByte * 64);
        var bytes = data.ToArray();
        var forward = ReadForward(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        var info = ArchiveFile.DetectFormat(stream);
        if (info.CompressionFormat is CompressionFormat.Zstandard)
        {
            var prefixed = ReadForward(AddSkippableFrame(bytes));
            FuzzAssert.Equal(forward is null, prefixed is null, "ArchiveReader does not accept the same Zstandard data after a skippable frame");
            FuzzAssert.True(forward is null || prefixed is null || forward.Select(entry => entry.Name).SequenceEqual(prefixed.Select(entry => entry.Name)), "A skippable frame before Zstandard data changes the entries");
        }

        if (forward is null || info is not { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.None })
            return;

        List<(string Name, byte[]? Content)> random = [];
        try
        {
            using var archive = ArchiveFile.Open(stream, CreateArchiveOptions(), leaveOpen: true);
            foreach (var entry in archive.Entries)
            {
                random.Add((entry.FullName, ExerciseEntry(entry, entry.Open)));
            }
        }
        catch (Exception ex) when (IsArchiveFuzzException(ex))
        {
            return;
        }

        FuzzAssert.Equal(random.Count, forward.Count, "ArchiveReader and ArchiveFile.Open read a different number of entries of a tar archive");
        for (var i = 0; i < random.Count; i++)
        {
            FuzzAssert.Equal(random[i].Name, forward[i].Name, "ArchiveReader and ArchiveFile.Open read different names");
            FuzzAssert.True(random[i].Content is null || forward[i].Content is null || random[i].Content.AsSpan().SequenceEqual(forward[i].Content), $"ArchiveReader and ArchiveFile.Open read a different content for '{random[i].Name}'");
        }

        List<(string Name, byte[]? Content)>? ReadForward(byte[] archive)
        {
            List<(string Name, byte[]? Content)> entries = [];
            try
            {
                using var reader = ArchiveReader.Create(new ForwardOnlyFuzzStream(archive, readSize), CreateArchiveOptions());
                FuzzAssert.True(reader.Format is ArchiveFormat.Zip or ArchiveFormat.Rar or ArchiveFormat.Tar, "ArchiveReader reads a format it does not support");
                while (reader.MoveToNextEntry())
                {
                    var entry = reader.Entry!;
                    entries.Add((entry.FullName, ExerciseEntry(entry, reader.OpenEntryStream)));
                }

                FuzzAssert.False(reader.MoveToNextEntry(), "ArchiveReader moves past the end of the archive");
                return entries;
            }
            catch (Exception ex) when (IsArchiveFuzzException(ex))
            {
                return null;
            }
        }
    }

    /// <summary>
    /// <c>readSize, data</c>: a tar archive whose headers get the checksum of their bytes, so that a change of a header is not
    /// rejected by its checksum. <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/>, the forward reader and its
    /// asynchronous methods, on a stream that refuses the synchronous reads, return the same entries and accept the same
    /// archives. When <see cref="TarReader"/> accepts the archive too, the files that are not sparse have the same names and
    /// contents. The archive is detected whatever its first name is, global extended attributes before it only change the times,
    /// whatever they contain, and a global modification time is read as the one of an entry.
    /// </summary>
    [FuzzTarget("tar-reader", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetTarReaderSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void TarReaderTarget(byte readSizeByte, ReadOnlySpan<byte> data)
    {
        var readSize = 1 + (readSizeByte * 64);
        var bytes = data.ToArray();
        FixTarChecksums(bytes, out var hasEmptyLongName);
        if (ArchiveFile.DetectFormat(new MemoryStream(bytes)) is not { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.None })
            return;

        CheckTarIsDetectedWhateverItsFirstName(bytes);
        var random = ReadTarEntries(entries =>
        {
            using var archive = ArchiveFile.Open(new MemoryStream(bytes, writable: false), CreateArchiveOptions());
            foreach (var entry in archive.Entries)
            {
                entries.Add((entry.FullName, entry.Length, GetTimes(entry), IsTarLink(entry) ? null : ExerciseEntry(entry, entry.Open)));
            }
        });
        var forward = ReadTarEntries(entries =>
        {
            using var reader = ArchiveReader.Create(new ForwardOnlyFuzzStream(bytes, readSize), CreateArchiveOptions());
            while (reader.MoveToNextEntry())
            {
                entries.Add((reader.Entry!.FullName, reader.Entry.Length, GetTimes(reader.Entry), ExerciseEntry(reader.Entry, reader.OpenEntryStream)));
            }
        });
        var forwardAsync = ReadTarEntries(entries => ReadTarEntriesAsync(bytes, readSize, entries).GetAwaiter().GetResult());
        AssertSameTarEntries(random, forward, "The forward reader");
        AssertSameTarEntries(random, forwardAsync, "The asynchronous forward reader");
        if (random is not null)
        {
            CheckGlobalAttributesOnlyChangeTheTimes(bytes, random.Select(entry => (entry.Name, entry.Length)));
        }

        CheckGlobalModificationTime(bytes);

        // TarReader gives another name to the entry that follows a long name entry without content, which the library ignores
        if (random is null || hasEmptyLongName || bytes.AsSpan().IndexOf("GNU.sparse"u8) >= 0)
            return;

        List<(string Name, byte[] Content)> reference = [];
        try
        {
            using var reader = new TarReader(new MemoryStream(bytes, writable: false));
            while (reader.GetNextEntry() is { } entry)
            {
                // TarReader does not expand the sparse files of GNU tar, and reads the rest of their map as an entry
                if (entry.EntryType is TarEntryType.SparseFile)
                    return;

                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile)
                {
                    using var content = new MemoryStream();
                    entry.DataStream?.CopyTo(content);
                    reference.Add((entry.Name, content.ToArray()));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or FormatException or ArgumentException or OverflowException)
        {
            return;
        }

        // TarReader may return more files: the library returns an empty file whose name ends with a slash as a directory, and
        // TarReader continues after a single block of zeros, where GNU tar and the library stop
        var position = 0;
        foreach (var (name, _, _, content) in random.Where(entry => entry.Content is not null))
        {
            while (position < reference.Count && !(IsSameTarName(name, reference[position].Name) && reference[position].Content.AsSpan().SequenceEqual(content)))
            {
                position++;
            }

            FuzzAssert.True(position < reference.Count, $"TarReader does not return the file '{name}', or it returns another content");
            position++;
        }
    }

    /// <summary>
    /// Compares the names of a file. <see cref="TarReader"/> also uses the prefix of the name in a header whose magic is not "ustar",
    /// and ignores it after extended attributes without a path, where the other tools use it. It adds a separator after a prefix
    /// that ends with one.
    /// </summary>
    private static bool IsSameTarName(string name, string reference)
    {
        name = name.Replace("//", "/", StringComparison.Ordinal);
        reference = reference.Replace("//", "/", StringComparison.Ordinal);
        return reference == name || reference.EndsWith("/" + name, StringComparison.Ordinal) || name.EndsWith("/" + reference, StringComparison.Ordinal);
    }

    private static string GetTimes(ArchiveEntry entry) => FormattableString.Invariant($"{entry.LastWriteTime:O} {entry.LastAccessTime:O} {entry.CreationTime:O}");

    private static bool IsTarLink(ArchiveEntry entry) => entry.LinkTarget is not null || entry.HardLinkTarget is not null;

    /// <summary>Checks that a tar archive is still read, with the same entries, after global extended attributes: the start of the archive, which is rarely valid, then valid ones.</summary>
    private static void CheckGlobalAttributesOnlyChangeTheTimes(byte[] tar, IEnumerable<(string Name, long Length)> entries)
    {
        foreach (var attributes in new[] { tar.AsSpan(0, Math.Min(tar.Length, 1000)).ToArray(), [.. CreatePaxRecord("path", "x"u8), .. CreatePaxRecord("size", "1"u8), .. CreatePaxRecord("mtime", "1"u8)] })
        {
            using var archive = ArchiveFile.Open(new MemoryStream([.. CreateTarRecord('g', attributes), .. tar]), CreateArchiveOptions());
            FuzzAssert.True(entries.SequenceEqual(archive.Entries.Select(entry => (entry.FullName, entry.Length))), "Global extended attributes change the entries");
        }
    }

    /// <summary>Checks that the first <c>mtime=</c> of the input gives the same time to a file in its extended attributes and in global ones.</summary>
    private static void CheckGlobalModificationTime(byte[] data)
    {
        var start = data.AsSpan().IndexOf("mtime="u8);
        if (start < 0)
            return;

        var value = data.AsSpan(start + "mtime=".Length);
        var length = value[..Math.Min(value.Length, 64)].IndexOf((byte)'\n');
        if (length < 0)
            return;

        var attributes = CreatePaxRecord("mtime", value[..length]);
        DateTimeOffset? expected;
        try
        {
            expected = Read('x');
        }
        catch (InvalidDataException)
        {
            // A time out of the range of a date is only ignored in the global attributes: the file has the time of its header
            expected = DateTimeOffset.UnixEpoch;
        }

        FuzzAssert.Equal(expected, Read('g'), "A global modification time is not read as the one of an entry");

        DateTimeOffset? Read(char type)
        {
            using var archive = ArchiveFile.Open(new MemoryStream([.. CreateTarRecord(type, attributes), .. CreateTarRecord('0', [])]), CreateArchiveOptions());
            return archive.Entries.Single().LastWriteTime;
        }
    }

    private static List<(string Name, long Length, string Times, byte[]? Content)>? ReadTarEntries(Action<List<(string Name, long Length, string Times, byte[]? Content)>> read)
    {
        var entries = new List<(string Name, long Length, string Times, byte[]? Content)>();
        try
        {
            read(entries);
            return entries;
        }
        catch (Exception ex) when (IsArchiveFuzzException(ex))
        {
            return null;
        }
    }

    private static async Task ReadTarEntriesAsync(byte[] bytes, int readSize, List<(string Name, long Length, string Times, byte[]? Content)> entries)
    {
        await using var reader = await ArchiveReader.CreateAsync(new ForwardOnlyFuzzStream(bytes, readSize, asyncOnly: true), CreateArchiveOptions()).ConfigureAwait(false);
        while (await reader.MoveToNextEntryAsync().ConfigureAwait(false))
        {
            var entry = reader.Entry!;
            byte[]? content = null;
            if (!entry.IsDirectory && entry.Length < MaxArchiveEntryOutput)
            {
                await using var stream = reader.OpenEntryStream();
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy).ConfigureAwait(false);
                content = copy.ToArray();
            }

            entries.Add((entry.FullName, entry.Length, GetTimes(entry), content));
        }
    }

    private static void AssertSameTarEntries(List<(string Name, long Length, string Times, byte[]? Content)>? expected, List<(string Name, long Length, string Times, byte[]? Content)>? actual, string reader)
    {
        FuzzAssert.Equal(expected is null, actual is null, reader + " and ArchiveFile.Open do not accept the same tar archives");
        if (expected is null || actual is null)
            return;

        FuzzAssert.Equal(expected.Count, actual.Count, reader + " and ArchiveFile.Open return a different number of entries");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal((expected[i].Name, expected[i].Length, expected[i].Times), (actual[i].Name, actual[i].Length, actual[i].Times), reader + " and ArchiveFile.Open return different entries");
            FuzzAssert.True(expected[i].Content is null || actual[i].Content is null || expected[i].Content.AsSpan().SequenceEqual(actual[i].Content), $"{reader} and ArchiveFile.Open return a different content for '{expected[i].Name}'");
        }
    }

    /// <summary>Writes the checksum of the headers of a tar archive: the record at the start, and each one after the content of the previous entry.</summary>
    private static void FixTarChecksums(byte[] data, out bool hasEmptyLongName)
    {
        hasEmptyLongName = false;
        const int RecordLength = 512;
        for (long position = 0; position + RecordLength <= data.Length;)
        {
            var header = data.AsSpan((int)position, RecordLength);
            if (!header.ContainsAnyExcept((byte)0))
                return;

            WriteTarChecksum(header);
            long size = 0;
            foreach (var digit in header.Slice(124, 12))
            {
                if (digit is < (byte)'0' or > (byte)'7')
                    break;

                size = (size * 8) + (digit - '0');
            }

            hasEmptyLongName |= size is 0 && header[156] is (byte)'L' or (byte)'K';
            position += RecordLength + ((size + RecordLength - 1) / RecordLength * RecordLength);
        }
    }

    private static void WriteTarChecksum(Span<byte> header)
    {
        "        "u8.CopyTo(header[148..]);
        var checksum = 0;
        foreach (var value in header)
        {
            checksum += value;
        }

        for (var i = 0; i < 6; i++)
        {
            header[148 + i] = (byte)('0' + ((checksum >> (3 * (5 - i))) & 7));
        }

        header[154] = 0;
    }

    /// <summary>Reads the metadata and up to <see cref="MaxArchiveEntryOutput"/> bytes of the content of an entry; returns the content when it is read to its end without error.</summary>
    private static byte[]? ExerciseEntry(ArchiveEntry entry, Func<Stream> open)
    {
        _ = entry.Name;
        _ = entry.LastWriteTime;
        _ = entry.CreationTime;
        _ = entry.LastAccessTime;
        _ = entry.Attributes;
        _ = entry.UnixFileMode;
        _ = entry.HardLinkTarget;
        try
        {
            _ = entry.LinkTarget;
        }
        catch (Exception ex) when (IsArchiveFuzzException(ex))
        {
        }

        if (entry.IsDirectory)
            return null;

        try
        {
            using var stream = open();
            using var content = new MemoryStream();
            var buffer = new byte[8192];
            while (content.Length < MaxArchiveEntryOutput)
            {
                var read = stream.Read(buffer);
                if (read is 0)
                {
                    if (entry.Length >= 0)
                    {
                        FuzzAssert.Equal(entry.Length, content.Length, $"The content of '{entry.FullName}' does not have the length of the entry");
                    }

                    return content.ToArray();
                }

                content.Write(buffer, 0, read);
            }

            return null;
        }
        catch (Exception ex) when (IsArchiveFuzzException(ex))
        {
            return null;
        }
    }

    private static ArchiveReaderOptions CreateArchiveOptions() => new() { Password = "password", MaxMemoryUsage = 1 << 20 };

    private static bool IsArchiveFuzzException(Exception ex) => ex is InvalidDataException or ArchivePasswordException or NotSupportedException;

    private static IEnumerable<(string Name, byte[] Data)> GetArchiveDetectSeeds()
    {
        foreach (var (name, data) in GetArchiveTestFiles())
        {
            yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArchiveReaderSeeds()
    {
        foreach (var (name, data) in GetArchiveTestFiles())
        {
            yield return (name, [0, .. data]);
            yield return (name + "-large-reads", [255, .. data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTarReaderSeeds()
    {
        foreach (var (name, data) in GetArchiveTestFiles())
        {
            if (name.EndsWith(".tar", StringComparison.Ordinal))
            {
                // (the rest of the archive is zeros, and the end of the archive is optional)
                var length = Math.Min(data.Length, data.AsSpan().LastIndexOfAnyExcept((byte)0) + 1 + 1024);
                yield return ("tar-" + name, [255, .. data.AsSpan(0, length)]);
            }
        }

        foreach (var format in new[] { TarEntryFormat.V7, TarEntryFormat.Ustar, TarEntryFormat.Pax, TarEntryFormat.Gnu })
        {
            var name = format switch
            {
                TarEntryFormat.V7 => "dir/a.txt",
                TarEntryFormat.Ustar => new string('d', 90) + "/a.txt",
                _ => new string('d', 120) + "/a.txt",
            };
            yield return ("tar-writer-" + format, [255, .. CreateTarWithOneFile(format, name)]);
        }
    }

    /// <summary>Creates a header of the ustar format, whose time is the Unix epoch, and its content.</summary>
    private static byte[] CreateTarRecord(char type, ReadOnlySpan<byte> content)
    {
        var record = new byte[512 + ((content.Length + 511) / 512 * 512)];
        "file"u8.CopyTo(record);
        Encoding.ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0'), record.AsSpan(124));
        "00000000000"u8.CopyTo(record.AsSpan(136));
        record[156] = (byte)type;
        "ustar\000"u8.CopyTo(record.AsSpan(257));
        WriteTarChecksum(record.AsSpan(0, 512));
        content.CopyTo(record.AsSpan(512));
        return record;
    }

    /// <summary>Creates a record of extended attributes of less than 100 bytes, whose length counts its own digits.</summary>
    private static byte[] CreatePaxRecord(string key, ReadOnlySpan<byte> value)
    {
        var length = key.Length + value.Length + 4;
        length += length >= 10 ? 1 : 0;
        return [.. Encoding.ASCII.GetBytes(FormattableString.Invariant($"{length} {key}=")), .. value, (byte)'\n'];
    }

    private static byte[] CreateTarWithOneFile(TarEntryFormat format, string name)
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, format, leaveOpen: true))
        {
            TarEntry entry = format switch
            {
                TarEntryFormat.V7 => new V7TarEntry(TarEntryType.V7RegularFile, name),
                TarEntryFormat.Ustar => new UstarTarEntry(TarEntryType.RegularFile, name),
                TarEntryFormat.Gnu => new GnuTarEntry(TarEntryType.RegularFile, name),
                _ => new PaxTarEntry(TarEntryType.RegularFile, name),
            };
            entry.DataStream = new MemoryStream("content"u8.ToArray());
            entry.ModificationTime = DateTimeOffset.UnixEpoch;
            writer.WriteEntry(entry);
        }

        return tar.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArchiveTestFiles()
    {
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ArchiveTestDataPrefix, StringComparison.Ordinal) || ArchiveSeedFiles.Contains(name, StringComparer.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var data = memory.ToArray();
            yield return ("archive-" + resourceName["TestData/".Length..].Replace('/', '-'), data);
            if (resourceName.EndsWith(".tar.zst", StringComparison.Ordinal))
            {
                yield return ("archive-skippable-frame.tar.zst", [0x50, 0x2A, 0x4D, 0x18, 0, 0, 0, 0, .. data]);
                yield return ("archive-skippable-frames.tar.zst", [0x50, 0x2A, 0x4D, 0x18, 0, 0, 0, 0, 0x5F, 0x2A, 0x4D, 0x18, 0xB0, 4, 0, 0, .. new byte[1200], .. data]);
            }
        }

        foreach (var format in new[] { TarEntryFormat.V7, TarEntryFormat.Ustar })
        {
            foreach (var name in new[] { "LZIP-notes.txt", "BZh9.txt" })
            {
                yield return ($"archive-{format}-{name}.tar", CreateTarWithOneFile(format, name));
            }
        }

        var file = CreateTarRecord('0', "content"u8);
        foreach (var time in new[] { "1700000000.5", "253402300799.5", "253402300800", "" })
        {
            var attributes = CreatePaxRecord("mtime", Encoding.ASCII.GetBytes(time));
            yield return ($"archive-pax-mtime-{time}.tar", [.. CreateTarRecord('x', attributes), .. file]);
            yield return ($"archive-pax-global-mtime-{time}.tar", [.. CreateTarRecord('g', attributes), .. file, .. CreateTarRecord('x', CreatePaxRecord("mtime", "1"u8)), .. file]);
        }

        byte[] times = [.. CreatePaxRecord("mtime", "1"u8), .. CreatePaxRecord("atime", "2"u8), .. CreatePaxRecord("ctime", "3"u8), .. CreatePaxRecord("LIBARCHIVE.creationtime", "4"u8)];
        yield return ("archive-pax-times.tar", [.. CreateTarRecord('x', times), .. file]);
        yield return ("archive-pax-global-times.tar", [.. CreateTarRecord('g', times), .. file, .. CreateTarRecord('g', CreatePaxRecord("mtime", "5"u8)), .. file, .. CreateTarRecord('x', CreatePaxRecord("mtime", default)), .. file]);
        yield return ("archive-pax-global-malformed.tar", [.. CreateTarRecord('g', "99 mtime=1\n"u8), .. file, .. CreateTarRecord('g', times)]);
    }

    /// <summary>A non-seekable stream over bytes, whose reads return at most a given number of bytes, and which may refuse the synchronous reads.</summary>
    private sealed class ForwardOnlyFuzzStream(byte[] data, int maxRead, bool asyncOnly = false) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            FuzzAssert.False(asyncOnly, "An asynchronous method reads the stream synchronously");
            return ReadData(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(ReadData(buffer.AsSpan(offset, count)));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(ReadData(buffer.Span));

        private int ReadData(Span<byte> buffer)
        {
            var count = Math.Min(Math.Min(buffer.Length, maxRead), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A seekable stream that refuses the synchronous reads, and returns at most 1,000 bytes per read.</summary>
    private sealed class SeekableAsyncOnlyFuzzStream(byte[] data) : MemoryStream(data, index: 0, data.Length, writable: false, publiclyVisible: true)
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous reads are not allowed");

        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("Synchronous reads are not allowed");

        public override int ReadByte() => throw new InvalidOperationException("Synchronous reads are not allowed");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Clamp(Length - Position, 0, Math.Min(buffer.Length, 1000));
            GetBuffer().AsMemory((int)Math.Min(Position, Length), count).CopyTo(buffer);
            Position += count;
            return new ValueTask<int>(count);
        }
    }
}
