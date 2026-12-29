using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.GZip;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

// The targets of the gzip data, which compress the .tar.gz archives
public static partial class CompressionFuzzTargets
{
    // The headers of a member without optional fields, with a name, and with an extra field, a comment and a CRC
    private static byte[][] GZipTokens =>
    FuzzDictionary.Binary([
        "\u001F\u008B\u0008\u0000\u0000\u0000\u0000\u0000\u0000\u00FF", "\u001F\u008B\u0008\u0008\u0000\u0000\u0000\u0000\u0000\u00FF", "\u001F\u008B\u0008\u0016",
        "\u001F\u008B", "name\u0000", "\u0003\u0000", "\u0003\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000", "\u0000\u0000\u0000\u0000",
    ]);

    /// <summary>
    /// <c>data</c>: gzip data. The decoder rejects invalid data with an <see cref="InvalidDataException"/>, and returns the same
    /// bytes when it is read 1 byte at a time, or asynchronously. When <see cref="GZipStream"/> also decodes the data that the
    /// decoder accepts, it returns the same bytes.
    /// </summary>
    [FuzzTarget("gzip-decode")]
    [FuzzSeedSource(nameof(GetGZipSeeds))]
    [FuzzDictionary(nameof(GZipTokens))]
    internal static void GZipDecodeTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        CheckDecoder(stream => new GZipDecoderStream(stream, leaveOpen: false), bytes, "gzip");

        using var decoder = new GZipDecoderStream(new MemoryStream(bytes), leaveOpen: false);
        var output = ReadAll(decoder, 81920, MaxDecodedLength, out var error);
        if (error is not null)
            return;

        // GZipStream rejects the incomplete Huffman codes, which the decoder accepts
        using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        var reference = ReadAll(gzip, 81920, MaxDecodedLength, out var referenceError);
        if (referenceError is null)
        {
            FuzzAssert.True(reference.AsSpan().SequenceEqual(output), "The gzip decoder does not return what GZipStream decodes");
        }
    }

    /// <summary>
    /// <c>options, cut, data</c>: a <c>.tar.gz</c> archive of 1 to 4 files (bits 0-1 of <c>options</c>), whose content is the data,
    /// compressed with a level (bits 2-3). The archive is read back, and the same archive, without its last bytes (<c>1 + cut</c>),
    /// is always rejected with an <see cref="InvalidDataException"/>: by the forward-only reader and by
    /// <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/>, and by their asynchronous methods.
    /// </summary>
    [FuzzTarget("tar-gzip-truncated")]
    [FuzzSeedSource(nameof(GetTarGZipTruncatedSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void TarGZipTruncatedTarget(byte options, ushort cut, ReadOnlySpan<byte> data)
    {
        var content = data.ToArray();
        var fileCount = 1 + (options & 3);
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, (CompressionLevel)((options >> 2) & 3), leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Ustar))
        {
            for (var i = 0; i < fileCount; i++)
            {
                var entry = new UstarTarEntry(TarEntryType.RegularFile, "file" + i.ToString(CultureInfo.InvariantCulture))
                {
                    ModificationTime = DateTimeOffset.UnixEpoch,
                    DataStream = new MemoryStream(content),
                };
                writer.WriteEntry(entry);
            }
        }

        var archive = compressed.ToArray();
        FuzzAssert.Equal(fileCount, CountTarGZipEntries(archive), "The complete archive does not have all its entries");
        FuzzAssert.Equal(fileCount, CountTarGZipEntriesAsync(archive).GetAwaiter().GetResult(), "The complete archive does not have all its entries when it is read asynchronously");

        var truncated = archive[..^(1 + (cut % archive.Length))];
        AssertTruncated(() => CountTarGZipEntries(truncated), "ArchiveReader");
        AssertTruncated(() => CountTarGZipEntriesAsync(truncated).GetAwaiter().GetResult(), "ArchiveReader (asynchronous)");
        AssertTruncated(() => ArchiveFile.Open(new MemoryStream(truncated)).Dispose(), "ArchiveFile.Open");
        AssertTruncated(() => ArchiveFile.OpenAsync(new SeekableAsyncOnlyFuzzStream(truncated)).GetAwaiter().GetResult().Dispose(), "ArchiveFile.OpenAsync");

        void AssertTruncated(Action read, string name)
        {
            try
            {
                read();
            }
            catch (InvalidDataException)
            {
                return;
            }

            FuzzAssert.True(condition: false, $"{name} accepts an archive of {archive.Length} bytes that is cut after {truncated.Length} bytes");
        }
    }

    private static int CountTarGZipEntries(byte[] data)
    {
        using var reader = ArchiveReader.Create(new ForwardOnlyFuzzStream(data, 100));
        var count = 0;
        while (reader.MoveToNextEntry())
        {
            count++;
        }

        return count;
    }

    private static async Task<int> CountTarGZipEntriesAsync(byte[] data)
    {
        await using var reader = await ArchiveReader.CreateAsync(new ForwardOnlyFuzzStream(data, 100, asyncOnly: true)).ConfigureAwait(false);
        var count = 0;
        while (await reader.MoveToNextEntryAsync().ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGZipSeeds()
    {
        foreach (var (name, data) in GetArchiveTestFiles())
        {
            if (name.EndsWith(".gz", StringComparison.Ordinal))
                yield return (name, data);
        }

        var text = CompressGZip("content"u8.ToArray());
        yield return ("gzip-text", text);

        // GZipStream writes nothing for an empty content before .NET 11
        byte[] empty = [0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 255, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        yield return ("gzip-empty", empty);
        yield return ("gzip-members", [.. text, .. empty, .. text]);
        yield return ("gzip-padding", [.. text, .. new byte[100]]);
        yield return ("gzip-truncated", text[..^8]);
        yield return ("gzip-truncated-member", [.. text, .. text[..5]]);

        // The extra field, the name and the comment
        yield return ("gzip-optional-fields", [0x1F, 0x8B, 8, 4 | 8 | 16, 0, 0, 0, 0, 0, 255, 2, 0, 1, 2, .. "name\0comment\0"u8, .. text.AsSpan(10)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTarGZipTruncatedSeeds()
    {
        for (byte options = 0; options < 16; options++)
        {
            yield return ("tar-gzip-truncated-" + options.ToString(CultureInfo.InvariantCulture), [options, options, 0, .. "content of the files"u8]);
        }
    }

    private static byte[] CompressGZip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }
}
