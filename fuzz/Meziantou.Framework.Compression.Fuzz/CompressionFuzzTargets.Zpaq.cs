using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.Zpaq;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

public static partial class CompressionFuzzTargets
{
    private const string ZpaqTestDataPrefix = "TestData/Zpaq/";

    // A model of 255 components runs for each bit: the targets decode at most 64 KiB, and the tables have at most 1 MiB
    private const long ZpaqMaxMemoryUsage = 1024 * 1024;
    private const int ZpaqMaxOutput = 64 * 1024;

    private static readonly Lazy<ZpaqCipher> ZpaqFuzzCipher = new(() => ZpaqCipher.Create("password", new byte[ZpaqCipher.SaltLength]));

    private static byte[][] ZpaqTokens =>
    FuzzDictionary.Binary([
        "7kSt\u00A01\u0083\u00D3\u008C\u00B2(\u00B0\u00D3zPQ", "zPQ\u0002\u0001", "zPQ\u0001\u0001", " jDC\u0001", "jDC20240102030405c0000000001",
        "jDC20240102030405d0000000001", "jDC20240102030405h0000000001", "jDC20240102030405i0000000001", "\u0000\u0000\u0000\u0000",
        "ÿÿÿÿÿÿÿÿ", "\u0000\u00FE\u00FF", "\u00FD", "\u00FE", "\u00FF", "\u0001", "\u0000", "\u0003\u0000\u0000\u0000u", "\u0005\u0000\u0000\u0000w",

        // The components, and some instructions
        "\u0001\u00A0", "\u0002\u0010\u00FF", "\u0003\u0010", "\u0004\u0010\u0010", "\u0005\u0000\u0000\u0080", "\u0006\u0008\u0000\u0001\u0018\u00FF",
        "\u0007\u0008\u0000\u0002\u0018\u00FF", "\u0008\u0010\u0000", "\u0009\u0008\u0000\u0020\u00FF", "'", "/", "?", "8", "9", ";", "<", "\u00FF",
    ]);

    /// <summary>
    /// <c>readSize, data</c>: blocks of ZPAQ, decoded with their post-processors. Invalid data are rejected with an
    /// <see cref="InvalidDataException"/> or a <see cref="NotSupportedException"/>. The result does not depend on the sizes of
    /// the reads, and the blocks that are decoded have the same structure when they are skipped.
    /// </summary>
    [FuzzTarget("zpaq-block", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetZpaqBlockSeeds))]
    [FuzzDictionary(nameof(ZpaqTokens))]
    internal static void ZpaqBlockTarget(byte readSize, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var expected = ReadZpaqBlocks(new MemoryStream(bytes), bufferSize: 16 * 1024, decode: true, out var error);
        var actual = ReadZpaqBlocks(new RarShortReadStream(bytes, 1 + readSize), bufferSize: 1 + (readSize * 7), decode: true, out var otherError);
        FuzzAssert.Equal(error?.GetType(), otherError?.GetType(), "The size of the reads changes the error");
        FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual), "The size of the reads changes the content");
        if (error is null)
        {
            var skipped = ReadZpaqBlocks(new MemoryStream(bytes), bufferSize: 1, decode: false, out otherError);
            FuzzAssert.Equal(null, otherError?.ToString(), "Skipping the blocks fails");
            FuzzAssert.Equal(string.Join('\n', expected.Select(segment => segment.Header)), string.Join('\n', skipped.Select(segment => segment.Header)), "Skipping the blocks finds other segments");
        }
    }

    /// <summary>
    /// <c>program, parameter, memoryBits, outputSize, data</c>: the data of a block whose transform is one that zpaq creates. The
    /// C# version gives what the interpreter of the program gives, unless it rejects the data: it does not support the content
    /// that is longer than the memory, and that the program overwrites.
    /// </summary>
    [FuzzTarget("zpaq-transform", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetZpaqTransformSeeds))]
    internal static void ZpaqTransformTarget(byte program, byte parameter, byte memoryBits, byte outputSize, ReadOnlySpan<byte> data)
    {
        var x86 = (program & 1) is not 0;
        var kind = (program >> 1) % 5;
        var bytes = kind switch
        {
            0 => ZpaqTransformPrograms.GetLz77(parameter % (ZpaqTransformPrograms.MaxLz77LowBits + 1), x86),
            1 => ZpaqTransformPrograms.GetByteLz77((byte)Math.Max(1, (int)parameter), x86),
            2 => ZpaqTransformPrograms.GetBwt(large: false, x86),
            3 => ZpaqTransformPrograms.GetBwt(large: true, x86),
            _ => ZpaqTransformPrograms.GetX86(),
        };
        var bits = kind is 4 ? 0 : memoryBits % 17;
        var known = ZpaqTransformPrograms.TryCreate(bytes, bits, bits);
        FuzzAssert.True(known is not null, "The program is not known");
        var actual = RunZpaqTransform(known, data, 1 + outputSize, out var error);
        var expected = RunZpaqTransform(new ZpaqInterpretedTransform(bytes, bits, bits), data, 4096, out var otherError);
        if (error is null)
        {
            FuzzAssert.Equal(null, otherError?.ToString(), "The interpreter rejects the data");
            FuzzAssert.Equal(Convert.ToHexString(expected), Convert.ToHexString(actual), "The interpreter gives another content");
        }
    }

    private static byte[] RunZpaqTransform(ZpaqTransform transform, ReadOnlySpan<byte> data, int outputSize, out Exception? error)
    {
        error = null;
        var result = new List<byte>();
        var buffer = new byte[outputSize];
        var written = 0;
        try
        {
            while (!data.IsEmpty)
            {
                var read = transform.Process(data, buffer, ref written);
                FuzzAssert.True(read > 0, "The transform does not read its input");
                data = data[read..];
                Flush(result);
            }

            transform.Complete(buffer, ref written);
            Flush(result);
        }
        catch (InvalidDataException ex)
        {
            error = ex;
        }

        return [.. result];

        void Flush(List<byte> result)
        {
            while (true)
            {
                result.AddRange(buffer.AsSpan(0, written));
                written = 0;
                if (result.Count > ZpaqMaxOutput)
                    throw new InvalidDataException("The output is too long for the target.");

                if (!transform.IsSuspended)
                    return;

                transform.Resume(buffer, ref written);
                FuzzAssert.True(written > 0 || !transform.IsSuspended, "The transform does not write its output");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZpaqTransformSeeds()
    {
        for (byte program = 0; program < 10; program++)
        {
            // A few codes of each transform: literals, an overlapping match, and an instruction to filter
            yield return ($"program-{program}", [program, 4, 16, 3, 12, .. "abcabcabcabc\u00E8\u0005\u0000\u0000"u8, 0x40, 0, 2, 3, 0xE8, 1, 0, 0, 0, 255, 255, 255, 255, 17, 200, 33, 7, 91, 128, 64]);
        }

        // The transform of "banana": the last column of its sorted suffixes, and the index of the end
        yield return ("bwt", [4, 0, 16, 1, .. "annb"u8, 255, .. "aa"u8, 4, 0, 0, 0]);
        yield return ("bwt-x86", [5, 0, 16, 1, .. "annb"u8, 255, .. "aa"u8, 4, 0, 0, 0]);
    }

    private static List<(string Header, string Content)> ReadZpaqBlocks(Stream stream, int bufferSize, bool decode, out Exception? error)
    {
        var result = new List<(string Header, string Content)>();
        error = null;
        try
        {
            using var reader = new ZpaqBlockReader(stream);
            var buffer = new byte[bufferSize];
            long total = 0;
            while (reader.ReadBlockAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult())
            {
                var decoder = decode ? new ZpaqBlockDecoder(reader.Header, ZpaqMaxMemoryUsage) : null;
                while (reader.ReadSegmentHeaderAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult() is { } header)
                {
                    var content = "";
                    if (decoder is null)
                    {
                        reader.SkipSegmentAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    }
                    else
                    {
                        decoder.StartSegment();
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        int read;
                        while ((read = reader.ReadSegmentAsync(decoder, buffer, async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult()) > 0)
                        {
                            hash.AppendData(buffer, 0, read);
                            total += read;
                            if (total > ZpaqMaxOutput)
                                throw new InvalidDataException("The output is too long for the target.");
                        }

                        content = Convert.ToHexString(hash.GetHashAndReset());
                    }

                    var end = reader.ReadSegmentEndAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    result.Add((string.Create(CultureInfo.InvariantCulture, $"{reader.Position} {Convert.ToHexString(header.Name)} {Convert.ToHexString(header.Comment)} {Convert.ToHexString(end ?? [])}"), content));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            error = ex;
        }

        return result;
    }

    /// <summary>
    /// <c>data</c>: a ZPAQ archive, read by <see cref="ZpaqArchive"/>. It rejects invalid data with an
    /// <see cref="InvalidDataException"/>, an <see cref="ArchivePasswordException"/> or a <see cref="NotSupportedException"/>. An
    /// asynchronous read gives the same result. An entry of a journaling archive has its length, each version can be opened, and
    /// the latest one is the one that is read by default.
    /// </summary>
    [FuzzTarget("zpaq-read", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetZpaqArchiveSeeds))]
    [FuzzDictionary(nameof(ZpaqTokens))]
    internal static void ZpaqReadTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var description = DescribeZpaqArchive(() => new ZpaqArchive(new MemoryStream(bytes), CreateZpaqOptions()), async: false, out var versionCount);
        var asyncDescription = DescribeZpaqArchive(() => ZpaqArchive.CreateAsync(new SeekableAsyncOnlyFuzzStream(bytes), CreateZpaqOptions()).GetAwaiter().GetResult(), async: true, out _);
        FuzzAssert.Equal(description, asyncDescription, "An asynchronous read gives another result");
        for (var version = Math.Max(1, versionCount - 2); version <= versionCount; version++)
        {
            var options = new ZpaqReaderOptions { Version = version };
            var versionDescription = DescribeZpaqArchive(() => new ZpaqArchive(new MemoryStream(bytes), CreateZpaqOptions(), options), async: false, out var otherVersionCount);
            FuzzAssert.Equal(versionCount, otherVersionCount, "The number of versions depends on the version that is opened");
            if (version == versionCount)
            {
                FuzzAssert.Equal(description, versionDescription, "The latest version is not the one that is read by default");
            }
        }
    }

    private static ArchiveReaderOptions CreateZpaqOptions() => new() { MaxMemoryUsage = ZpaqMaxMemoryUsage, MaxEntryCount = 10_000 };

    private static string DescribeZpaqArchive(Func<ZpaqArchive> open, bool async, out int versionCount)
    {
        versionCount = 0;
        var result = new StringBuilder();
        try
        {
            using var archive = open();
            versionCount = archive.Versions.Count;
            result.AppendJoin(',', archive.Versions).Append('\n');
            long total = 0;
            var buffer = new byte[16 * 1024];
            foreach (var entry in archive.Entries.Take(50))
            {
                FuzzAssert.True(archive.GetEntry(entry.FullName) == entry, "GetEntry does not return the entry");
                result.Append(CultureInfo.InvariantCulture, $"{entry.FullName} {entry.Length} {entry.LastWriteTime:O} {entry.Attributes} {entry.UnixFileMode}: ");
                if (total > ZpaqMaxOutput)
                    continue;

                long length = 0;
                var isCompleted = false;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                try
                {
                    using var stream = async ? entry.OpenAsync().GetAwaiter().GetResult() : entry.Open();
                    int read;
                    while ((read = async ? stream.ReadAsync(buffer).AsTask().GetAwaiter().GetResult() : stream.Read(buffer, 0, buffer.Length)) > 0 && total <= ZpaqMaxOutput)
                    {
                        hash.AppendData(buffer, 0, read);
                        length += read;
                        total += read;
                    }

                    isCompleted = read is 0;
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                {
                }

                if (!isCompleted)
                {
                    // The length of the reads changes how many bytes are returned before the limit, or before an error
                    result.Append("incomplete\n");
                    total = ZpaqMaxOutput + 1;
                    continue;
                }

                result.Append(Convert.ToHexString(hash.GetHashAndReset())).Append('\n');
                if (versionCount > 0 && entry.Length >= 0 && entry.Item.Segments is null)
                {
                    FuzzAssert.Equal(entry.Length, length, "The content does not have the length of the entry");
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArchivePasswordException)
        {
            result.Append(ex.GetType());
        }

        return result.ToString();
    }

    /// <summary>
    /// <c>position (4 bytes), split, data</c>: the encryption of ZPAQ at any position of an archive. Encrypting the data at once
    /// and in two parts gives the same result, and encrypting them again restores them.
    /// </summary>
    [FuzzTarget("zpaq-cipher", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetZpaqCipherSeeds))]
    internal static void ZpaqCipherTarget(uint position, byte split, ReadOnlySpan<byte> data)
    {
        var cipher = ZpaqFuzzCipher.Value;
        var expected = data.ToArray();
        cipher.Transform(expected, position);

        var actual = data.ToArray();
        var length = (int)(data.Length * (long)split / 255);
        cipher.Transform(actual.AsSpan(length), (long)position + length);
        cipher.Transform(actual.AsSpan(0, length), position);
        FuzzAssert.Equal(Convert.ToHexString(expected), Convert.ToHexString(actual), "Encrypting two parts gives another result");

        cipher.Transform(actual, position);
        FuzzAssert.Equal(Convert.ToHexString(data), Convert.ToHexString(actual), "Encrypting twice does not restore the data");
    }

    /// <summary>
    /// <c>level, kind, data</c>: the block of each compression method. Decoding it gives the data, with the C# version of its
    /// transform and with the interpreter.
    /// </summary>
    [FuzzTarget("zpaq-encode", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetZpaqEncodeSeeds))]
    internal static void ZpaqEncodeTarget(byte level, byte redundancy, byte kind, ReadOnlySpan<byte> data)
    {
        var block = ZpaqBlockEncoder.Encode("name", data.ToArray(), data.Length, level % 6, new ZpaqContentKind(redundancy, (kind & 1) is not 0, (kind & 2) is not 0), writeHash: true);
        foreach (var useKnownTransforms in new[] { true, false })
        {
            using var reader = new ZpaqBlockReader(new MemoryStream(block));
            FuzzAssert.True(reader.ReadBlockAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult(), "The block is not found");
            FuzzAssert.True(reader.ReadSegmentHeaderAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult() is not null, "The segment is not found");
            var decoder = new ZpaqBlockDecoder(reader.Header, long.MaxValue, useKnownTransforms);
            decoder.StartSegment();
            using var output = new MemoryStream();
            var buffer = new byte[1000];
            int read;
            while ((read = reader.ReadSegmentAsync(decoder, buffer, async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult()) > 0)
            {
                output.Write(buffer, 0, read);
                FuzzAssert.True(output.Length <= data.Length, "The decoded data are longer than the original data");
            }

            FuzzAssert.Equal(Convert.ToHexString(data), Convert.ToHexString(output.ToArray()), "The decoded data are not the original data");
            _ = reader.ReadSegmentEndAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            FuzzAssert.True(reader.ReadSegmentHeaderAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult() is null, "The block has another segment");
            FuzzAssert.Equal((long)block.Length, reader.Position, "The block has other data");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZpaqEncodeSeeds()
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 60).Select(i => string.Create(CultureInfo.InvariantCulture, $"line {i % 7} of the text, "))));
        byte[] code = [.. Enumerable.Range(0, 300).Select(i => (byte)(i % 11 is 0 ? 0xE8 : i % 11 is 4 ? 0 : i * 3))];
        for (byte level = 0; level < 6; level++)
        {
            foreach (var redundancy in new byte[] { 2, 9, 18, 100, 250 })
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"text-{level}-{redundancy}"), [level, redundancy, 1, .. content]);
                yield return (string.Create(CultureInfo.InvariantCulture, $"code-{level}-{redundancy}"), [level, redundancy, 2, .. code]);
            }

            yield return (string.Create(CultureInfo.InvariantCulture, $"empty-{level}"), [level, 100, 0]);
        }
    }

    /// <summary>
    /// <c>level, operations</c>: changes of an archive, each one being an operation, the number of an entry and the length of its
    /// content, which follows. A change of version updates the archive. Each version then has the entries that it had when it was
    /// written, and an update that is aborted does not change the archive.
    /// </summary>
    [FuzzTarget("zpaq-write", MaxLength = 4 * 1024)]
    [FuzzSeedSource(nameof(GetZpaqWriteSeeds))]
    internal static void ZpaqWriteTarget(byte level, ReadOnlySpan<byte> data)
    {
        var password = (level & 128) is not 0 ? "password" : null;
        var options = new ZpaqCompressionOptions { Level = (level & 127) % 5, Password = password, VersionDate = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var stream = new MemoryStream();
        var versions = new List<string>();
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
        var hasChanges = true;
        while (data.Length >= 3 && versions.Count < 8)
        {
            var (operation, number, length) = (data[0] % 5, data[1] % 8, Math.Min(data[2] * 4, data.Length - 3));
            data = data[3..];
            var name = string.Create(CultureInfo.InvariantCulture, $"entry{number}{(number is 7 ? "/" : "")}");
            switch (operation)
            {
                case 0 or 1:
                    var entry = archive.CreateEntry(name);
                    entries[name] = "";
                    hasChanges = true;
                    if (!entry.IsDirectory)
                    {
                        using var content = entry.Open();
                        content.Write(data[..length]);
                        entries[name] = Convert.ToHexString(data[..length]);
                    }

                    data = data[length..];
                    break;

                case 2 when archive.GetEntry(name) is { } existing:
                    existing.Delete();
                    entries.Remove(name);
                    hasChanges = true;
                    break;

                case 3 when archive.GetEntry(name) is { } existing:
                    existing.SetUnixFileMode(UnixFileMode.UserRead);
                    hasChanges = true;
                    break;

                case 4:
                    archive.Dispose();
                    AddVersion();
                    if (number is 1)
                    {
                        var previous = stream.ToArray();
                        archive = Update();
                        archive.CreateEntry("aborted");
                        archive.Abort();
                        archive.Dispose();
                        FuzzAssert.Equal(Convert.ToHexString(previous), Convert.ToHexString(stream.ToArray()), "An update that is aborted changes the archive");
                    }

                    archive = Update();
                    hasChanges = false;
                    break;
            }
        }

        archive.Dispose();
        AddVersion();
        var bytes = stream.ToArray();
        for (var i = 0; i < versions.Count; i++)
        {
            using var reader = new ZpaqArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = password }, new ZpaqReaderOptions { Version = i + 1 });
            var actual = new List<string>();
            foreach (var entry in reader.Entries.OrderBy(entry => entry.FullName, StringComparer.Ordinal))
            {
                using var content = entry.Open();
                using var memory = new MemoryStream();
                content.CopyTo(memory);
                actual.Add(entry.FullName + "=" + Convert.ToHexString(memory.ToArray()));
            }

            FuzzAssert.Equal(versions[i], string.Join('|', actual), "A version does not have its entries");

            // A deletion of an entry that the version added itself is not a change
            FuzzAssert.True(reader.Versions.Count <= versions.Count, "The archive has other versions");
        }

        ZpaqArchive Update()
        {
            stream.Position = 0;
            return new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, options);
        }

        void AddVersion()
        {
            stream.Position = 0;
            using var reader = new ZpaqArchive(stream, new ArchiveReaderOptions { Password = password }, leaveOpen: true);
            FuzzAssert.True(reader.Versions.Count == versions.Count || reader.Versions.Count == versions.Count + 1, "An update adds several versions");
            FuzzAssert.True(hasChanges || reader.Versions.Count == versions.Count, "An update without changes adds a version");
            var description = string.Join('|', entries.Select(entry => entry.Key + "=" + entry.Value));
            if (reader.Versions.Count > versions.Count)
            {
                versions.Add(description);
            }
            else
            {
                FuzzAssert.Equal(versions[^1], description, "An update that changes the entries does not add a version");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZpaqWriteSeeds()
    {
        byte[] operations = [0, 1, 2, .. "contents"u8, 0, 2, 2, .. "contents"u8, 0, 7, 0, 4, 1, 0, 1, 1, 1, .. "next"u8, 2, 2, 0, 3, 7, 0, 4, 0, 0, 4, 0, 0, 0, 3, 0, 2, 3, 0];
        for (byte level = 0; level < 5; level++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"level{level}"), [level, .. operations]);
        }

        yield return ("encrypted", [129, .. operations]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZpaqCipherSeeds()
    {
        yield return ("empty", [0, 0, 0, 0, 0]);
        yield return ("unaligned", [7, 0, 0, 0, 100, .. Enumerable.Range(0, 5000).Select(i => (byte)i)]);
        yield return ("large-position", [255, 255, 255, 255, 3, .. Enumerable.Range(0, 100).Select(i => (byte)i)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZpaqBlockSeeds()
    {
        foreach (var (name, data) in GetZpaqArchiveSeeds())
        {
            yield return (name, [100, .. data]);
        }

        // The minimal archive of the specification
        yield return ("minimal", [0, 0x7A, 0x50, 0x51, 2, 1, 7, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0xFE, 0xFF]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZpaqArchiveSeeds()
    {
        // The encrypted archives are noise, and a long input is slow to decode
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ZpaqTestDataPrefix, StringComparison.Ordinal) && name.EndsWith(".zpaq", StringComparison.Ordinal) && !name.Contains("enc", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            if (memory.Length < 32 * 1024)
            {
                yield return (resourceName[ZpaqTestDataPrefix.Length..], memory.ToArray());
            }
        }
    }
}
