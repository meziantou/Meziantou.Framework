using System.Text;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

/// <summary>The 7z writer: the updates of an archive, its filter chains, its asynchronous methods and its failures.</summary>
public static partial class CompressionFuzzTargets
{
    private static readonly SevenZipFilter[] SevenZipChainFilters = [.. Enum.GetValues<SevenZipFilter>().Where(filter => filter is not (SevenZipFilter.Auto or SevenZipFilter.None))];

    /// <summary>The methods that this version of .NET can write.</summary>
    private static readonly SevenZipCompressionMethod[] SevenZipWriterMethods =
#if NET11_0_OR_GREATER
        Enum.GetValues<SevenZipCompressionMethod>();
#else
        [.. Enum.GetValues<SevenZipCompressionMethod>().Where(method => method is not SevenZipCompressionMethod.Zstandard)];
#endif

    private static readonly DateTimeOffset SevenZipWriterTime = new(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);

    /// <summary>
    /// <c>method, flags, filters, distance, failure, operations</c>: operations separated by <c>FF</c>, each <c>kind, name, 00,
    /// content</c> (kind 0: a file of the archive, 1: a directory of the archive, 2: a file added by the update, 3: a deletion
    /// and 4: a change of time of the entry whose index is the first byte of the name). The archive is created, then updated,
    /// and holds the expected entries after each step. Creating it again asynchronously gives the same bytes. When the write
    /// number <c>failure</c> of an update that appends to the archive fails, the archive is still the previous one. Bits of
    /// <c>flags</c>: 0 solid, 1 encrypted, 2 encrypted headers, 3 uncompressed headers, 4 the update appends to the archive,
    /// 5 the update changes the password, 6-7 the number of filters.
    /// </summary>
    [FuzzTarget("7z-update", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetSevenZipUpdateSeeds))]
    [FuzzDictionary(nameof(SevenZipTokens))]
    internal static void SevenZipUpdateTarget(byte methodIndex, byte flags, byte filtersByte, byte distance, byte failure, ReadOnlySpan<byte> data)
    {
        var encrypted = (flags & 2) is not 0;
        var appends = (flags & 0x10) is not 0;
        var options = new SevenZipCompressionOptions
        {
            Method = FuzzReader.Pick(SevenZipWriterMethods, methodIndex),
            Level = 1,
            Solid = (flags & 1) is not 0,
            Password = encrypted ? SevenZipPassword : null,
            EncryptHeaders = encrypted && (flags & 4) is not 0,
            CompressHeaders = (flags & 8) is 0,
            Filters = GetSevenZipFilters(flags >> 6, filtersByte),
            DeltaDistance = distance + 1,
            DictionarySize = 64 * 1024,
            FixedLastWriteTime = SevenZipWriterTime,
        };

        var entries = new List<SevenZipFuzzEntry>();
        var added = new List<SevenZipFuzzEntry>();
        var edits = new List<(bool IsDeletion, byte Index)>();
        foreach (var part in Split(data, 0xFF))
        {
            ReadOnlySpan<byte> span = part;
            var kind = FuzzReader.ReadByte(ref span) % 5;
            var nameBytes = FuzzReader.ReadUntil(ref span, 0);
            if (kind is 3 or 4)
            {
                edits.Add((kind is 3, nameBytes.IsEmpty ? (byte)0 : nameBytes[0]));
                continue;
            }

            var name = SanitizeName(Encoding.Latin1.GetString(nameBytes));
            (kind is 2 ? added : entries).Add(new SevenZipFuzzEntry(kind is 1 ? name + "/" : name, kind is 1 ? null : span.ToArray(), SevenZipWriterTime));
        }

        var bytes = CreateSevenZip(entries, options);
        AssertSevenZipEntries(bytes, entries, options.Password);
        if (!encrypted)
        {
            var asyncBytes = CreateSevenZipAsync(entries, options).GetAwaiter().GetResult();
            FuzzAssert.True(asyncBytes.AsSpan().SequenceEqual(bytes), "The asynchronous methods write another archive");
        }

        // The encryption is kept when the options of the update have no password
        var password = options.Password;
        options.Password = null;
        options.EncryptHeaders = false;
        if ((flags & 0x20) is not 0)
        {
            options.Password = encrypted ? "" : null;
        }

        var expected = new List<SevenZipFuzzEntry>(entries);
        if (appends)
        {
            using var failing = new SevenZipFuzzFailingStream(bytes);
            using var archive = UpdateSevenZip(failing, expected, added, edits, appends, password, options);
            failing.WritesBeforeFailure = failure % 16;
            try
            {
                archive.Dispose();
            }
            catch (IOException) when (failing.HasFailed)
            {
                // An update that does not append can overwrite a part of the archive: it is only checked when nothing is deleted
                if (!edits.Exists(edit => edit.IsDeletion) && options.Password is null)
                {
                    AssertSevenZipEntries(failing.ToArray(), entries, password);
                }
            }

            expected = [.. entries];
        }

        using var stream = new SevenZipFuzzFailingStream(bytes);
        UpdateSevenZip(stream, expected, added, edits, appends, password, options).Dispose();
        expected.AddRange(added);
        AssertSevenZipEntries(stream.ToArray(), expected, options.Password is "" ? null : password);
    }

    /// <summary>Gets a chain of filters. BCJ2 can only be the last one.</summary>
    private static SevenZipFilter[] GetSevenZipFilters(int count, byte value)
    {
        var filters = Enumerable.Range(0, count).Select(i => FuzzReader.Pick(SevenZipChainFilters, (byte)(value >> (i * 2)))).ToArray();
        return [.. filters.Where((filter, i) => filter is not SevenZipFilter.Bcj2 || i == count - 1)];
    }

    /// <summary>Opens an archive, and applies the changes to it and to the expected entries. The caller disposes the archive.</summary>
    private static SevenZipArchive UpdateSevenZip(Stream stream, List<SevenZipFuzzEntry> expected, List<SevenZipFuzzEntry> added, List<(bool IsDeletion, byte Index)> edits, bool appends, string? password, SevenZipCompressionOptions options)
    {
        var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, new ArchiveReaderOptions { Password = password }, options) { AppendsToSmallArchives = appends };
        foreach (var (isDeletion, position) in edits)
        {
            if (expected.Count is 0)
                break;

            var index = position % expected.Count;
            if (isDeletion)
            {
                archive.Entries[index].Delete();
                expected.RemoveAt(index);
            }
            else
            {
                var time = SevenZipWriterTime.AddDays(position);
                archive.Entries[index].SetLastWriteTime(time);
                expected[index] = expected[index] with { Time = time };
            }
        }

        AddSevenZipEntries(archive, added);
        return archive;
    }

    private static byte[] CreateSevenZip(List<SevenZipFuzzEntry> entries, SevenZipCompressionOptions options)
    {
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            AddSevenZipEntries(archive, entries);
        }

        return stream.ToArray();
    }

    private static void AddSevenZipEntries(SevenZipArchive archive, List<SevenZipFuzzEntry> entries)
    {
        foreach (var entry in entries)
        {
            var created = archive.CreateEntry(entry.Name);
            if (entry.Content is not null)
            {
                using var stream = created.Open();
                stream.Write(entry.Content);
            }
        }
    }

    private static async Task<byte[]> CreateSevenZipAsync(List<SevenZipFuzzEntry> entries, SevenZipCompressionOptions options)
    {
        using var stream = new MemoryStream();
        var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
        await using (archive.ConfigureAwait(false))
        {
            foreach (var entry in entries)
            {
                var created = archive.CreateEntry(entry.Name);
                if (entry.Content is not null)
                {
                    var content = created.Open();
                    await using (content.ConfigureAwait(false))
                    {
                        await content.WriteAsync(entry.Content).ConfigureAwait(false);
                    }
                }
            }
        }

        return stream.ToArray();
    }

    private static void AssertSevenZipEntries(byte[] bytes, List<SevenZipFuzzEntry> expected, string? password)
    {
        using var archive = new SevenZipArchive(new MemoryStream(bytes, writable: false), SevenZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = password }, compressionOptions: null);
        FuzzAssert.Equal(expected.Count, archive.Entries.Count, "The archive does not have the expected number of entries");
        for (var i = 0; i < expected.Count; i++)
        {
            var entry = archive.Entries[i];
            FuzzAssert.Equal(expected[i].Name, entry.FullName, "The name of an entry changes");
            FuzzAssert.Equal(expected[i].Time, entry.LastWriteTime, "The time of an entry changes");
            if (expected[i].Content is not { } content)
                continue;

            FuzzAssert.Equal(password is not null && content.Length > 0, entry.Crc32 is not null && entry.IsEncrypted, "The encryption of an entry changes");
            using var stream = entry.Open();
            using var actual = new MemoryStream();
            stream.CopyTo(actual);
            FuzzAssert.True(actual.ToArray().AsSpan().SequenceEqual(content), $"The content of the entry '{entry.FullName}' changes");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSevenZipUpdateSeeds()
    {
        byte[] operations =
        [
            0, .. "a.txt"u8, 0, .. "Hello, 7z! Hello, 7z!"u8, 0xFF,
            1, .. "dir"u8, 0, 0xFF,
            0, .. "dir/empty.txt"u8, 0, 0xFF,
            0, .. "app.exe"u8, 0, 0xE8, 1, 2, 3, 4, 0x90, 0xE8, 1, 2, 3, 4, 0xFF,
            2, .. "new.txt"u8, 0, .. "The content of a new file"u8, 0xFF,
            4, 2, 0, 0xFF,
        ];
        byte[] deletion = [3, 1, 0, 0xFF, 3, 0, 0, 0xFF];
        var methods = SevenZipWriterMethods;
        for (var i = 0; i < methods.Length; i++)
        {
            yield return ($"{methods[i]}-append", [(byte)i, 0x01 | 0x10 | 0x40, (byte)i, 3, (byte)i, .. operations]);
            yield return ($"{methods[i]}-delete-encrypted", [(byte)i, 0x01 | 0x02 | 0x04 | 0x80, (byte)(i * 5), 0, 0, .. operations, .. deletion]);
        }

        var bcj2 = (byte)Array.IndexOf(SevenZipChainFilters, SevenZipFilter.Bcj2);
        yield return ("bcj2", [0, 0x01 | 0x10 | 0x40, bcj2, 0, 2, .. operations]);
        yield return ("bcj2-encrypted", [1, 0x02 | 0x04 | 0x40, bcj2, 0, 0, .. operations, .. deletion]);
        yield return ("bcj2-chain", [5, 0x80, (byte)(bcj2 << 2), 1, 0, .. operations]);
        yield return ("append-encrypted", [0, 0x02 | 0x04 | 0x10, 0, 0, 5, .. operations]);
        yield return ("append-uncompressed-headers", [5, 0x08 | 0x10, 0, 0, 3, .. operations]);
        yield return ("remove-encryption", [0, 0x02 | 0x04 | 0x20 | 0xC0, 0x1B, 1, 0, .. operations]);
        yield return ("empty", [0, 0, 0, 0, 0]);
    }

    /// <summary>An entry of the archive: a directory has no content.</summary>
    private sealed record SevenZipFuzzEntry(string Name, byte[]? Content, DateTimeOffset Time);

    /// <summary>A stream that fails once.</summary>
    private sealed class SevenZipFuzzFailingStream : MemoryStream
    {
        public SevenZipFuzzFailingStream(byte[] content)
        {
            base.Write(content, 0, content.Length);
        }

        public int WritesBeforeFailure { get; set; } = -1;

        public bool HasFailed { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (WritesBeforeFailure >= 0 && WritesBeforeFailure-- is 0)
            {
                HasFailed = true;
                throw new IOException("The stream is full");
            }

            base.Write(buffer, offset, count);
        }
    }
}
