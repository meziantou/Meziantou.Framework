#if NET11_0_OR_GREATER
using System.IO.Compression;
#endif
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.Zstandard;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

// The target of the managed Zstandard decoder, which decodes the Zstandard data before .NET 11 and on the browser, and
// which Meziantou.Framework.Imaging, Meziantou.Framework.Geo.GeoParquet and Meziantou.Framework.WebPlatform share
public static partial class CompressionFuzzTargets
{
    // The magic numbers of a frame and of a skippable frame, frame header descriptors (one segment, with a checksum), the
    // header of a last raw block of 0 bytes and of a last RLE block of 2 bytes
    private static byte[][] ZstandardTokens => FuzzDictionary.Binary("(\u00B5/\u00FD", "P*M\u0018", "\u0020", "\u0024", "\u0001\u0000\u0000", "\u0013\u0000\u0000");

    private static int[] ZstandardLevels => [1, 3, 9, 19];

    /// <summary>
    /// <c>options, data</c>: when bit 0 of <c>options</c> is clear, <c>data</c> are Zstandard frames. When it is set (on .NET 11
    /// only), <c>ZstandardStream</c> compresses <c>data</c> (its first MiB) at the level <c>ZstandardLevels[(options &gt;&gt; 1) % 4]</c>; when
    /// bit 3 is set too, the 3 bytes before <c>data</c> corrupt the frame: the byte at the position of the first 2
    /// (little-endian, modulo the length of the frame) is XORed with the third. The decoder rejects invalid data with an
    /// <see cref="InvalidDataException"/>, decodes the same bytes into a buffer of their exact length as into a buffer that
    /// grows, returns the data that <c>ZstandardStream</c> compressed, and on .NET 11 returns the data that
    /// <c>ZstandardStream</c> decodes when both accept the frames.
    /// </summary>
    [FuzzTarget("zstd-decoder")]
    [FuzzSeedSource(nameof(GetZstdDecoderSeeds))]
    [FuzzDictionary(nameof(ZstandardTokens))]
    internal static void ZstdDecoderTarget(byte options, ReadOnlySpan<byte> data)
    {
        byte[] frames;
        byte[]? expected = null;
        if ((options & 1) is 0)
        {
            frames = data.ToArray();
        }
        else
        {
#if NET11_0_OR_GREATER
            var corrupt = (options & 8) is not 0;
            var position = corrupt ? FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8) : 0;
            var mask = corrupt ? FuzzReader.ReadByte(ref data) : (byte)0;

            // The decoder below returns at most MaxDecodedLength bytes
            if (data.Length > MaxDecodedLength)
            {
                data = data[..MaxDecodedLength];
            }

            using (var output = new MemoryStream())
            {
                using (var zstd = new ZstandardStream(output, new ZstandardCompressionOptions { Quality = ZstandardLevels[(options >> 1) % 4] }, leaveOpen: true))
                {
                    zstd.Write(data);
                }

                frames = output.ToArray();
            }

            if (corrupt)
            {
                frames[position % frames.Length] ^= mask;
            }
            else
            {
                expected = data.ToArray();
            }
#else
            return;
#endif
        }

        var decoder = new ZstdDecoder();
        byte[] decoded;
        try
        {
            decoded = decoder.DecompressWithRawDictionary(frames, [], MaxDecodedLength);
        }
        catch (InvalidDataException ex)
        {
            FuzzAssert.True(expected is null, $"The Zstandard decoder rejects the data of ZstandardStream: {ex.Message}");
            return;
        }

        if (expected is not null)
        {
            FuzzAssert.True(expected.AsSpan().SequenceEqual(decoded), "The Zstandard decoder does not return the data that ZstandardStream compressed");
        }

        // The decoder keeps its tables between calls: a second decoding must not depend on the first one
        var exact = new byte[decoded.Length];
        decoder.Decompress(frames, exact);
        FuzzAssert.True(decoded.AsSpan().SequenceEqual(exact), "The Zstandard decoder returns other bytes into a buffer of their exact length");

#if NET11_0_OR_GREATER
        // libzstd rejects some data the decoder accepts, such as a frame whose window is larger than its limit (an
        // IOException), and accepts some data the decoder rejects, such as bytes after the last frame
        byte[] referenceOutput;
        Exception? referenceError;
        try
        {
            using var reference = new ZstandardStream(new MemoryStream(frames), CompressionMode.Decompress);
            referenceOutput = ReadAll(reference, 81920, MaxDecodedLength + 1, out referenceError);
        }
        catch (IOException)
        {
            return;
        }

        if (referenceError is null)
        {
            FuzzAssert.True(referenceOutput.AsSpan().SequenceEqual(decoded), "The Zstandard decoder does not return what ZstandardStream decodes");
        }
#endif
    }

    /// <summary>
    /// <c>readSize, data</c>: Zstandard frames, decoded block by block by the stream of the library, within a memory limit of
    /// 1 MiB, from a stream whose reads return at most <c>1 + readSize * 64</c> bytes. The synchronous and the asynchronous
    /// reads return the same bytes and throw for the same data, an <see cref="InvalidDataException"/> only. The memory of the
    /// managed decoder does not depend on the length of the content, and its content is the one of <see cref="ZstdDecoder"/>,
    /// which decodes the same data at once. On .NET 11, the decoder of the runtime returns the same bytes when it accepts
    /// the data too.
    /// </summary>
    [FuzzTarget("zstd-stream")]
    [FuzzSeedSource(nameof(GetZstdStreamSeeds))]
    [FuzzDictionary(nameof(ZstandardTokens))]
    internal static void ZstdStreamTarget(byte readSizeByte, ReadOnlySpan<byte> data)
    {
        const int MemoryLimit = 1 << 20;
        var readSize = 1 + (readSizeByte * 64);
        var frames = data.ToArray();
        var content = new byte[MaxDecodedLength + 1];
        var asyncContent = new byte[MaxDecodedLength + 1];

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var length = ReadZstandardStream(ZstandardDecoderFactory.CreateManaged(new ForwardOnlyFuzzStream(frames, readSize), MemoryLimit, leaveOpen: false), content, readSize, useAsync: false);
        FuzzAssert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 8 * MemoryLimit, "The Zstandard stream uses more memory than its limit");

        var asyncLength = ReadZstandardStream(ZstandardDecoderFactory.CreateManaged(new ForwardOnlyFuzzStream(frames, readSize, asyncOnly: true), MemoryLimit, leaveOpen: false), asyncContent, readSize, useAsync: true);
        FuzzAssert.Equal(length, asyncLength, "The asynchronous reads of the Zstandard stream do not end as the synchronous ones");
        if (length >= 0)
        {
            FuzzAssert.True(content.AsSpan(0, length).SequenceEqual(asyncContent.AsSpan(0, length)), "The asynchronous reads of the Zstandard stream return other bytes");
        }

        // (the decoder rejects the data that have only skippable frames)
        if (length is > 0 and <= MaxDecodedLength)
        {
            var decoded = new ZstdDecoder().DecompressWithRawDictionary(frames, [], MaxDecodedLength);
            FuzzAssert.True(content.AsSpan(0, length).SequenceEqual(decoded), "The Zstandard stream does not return the bytes of the decoder");
        }

        // The decoder of the runtime from .NET 11, the managed one before
        var runtimeLength = ReadZstandardStream(ZstandardDecoderFactory.Create(new ForwardOnlyFuzzStream(frames, readSize), MemoryLimit, leaveOpen: false), asyncContent, readSize, useAsync: false);
        if (length >= 0 && runtimeLength >= 0)
        {
            FuzzAssert.Equal(length, runtimeLength, "The managed and the default Zstandard streams return a different number of bytes");
            FuzzAssert.True(content.AsSpan(0, length).SequenceEqual(asyncContent.AsSpan(0, length)), "The managed and the default Zstandard streams return different bytes");
        }
    }

    /// <summary>Reads a stream until its end or until the buffer is full. Returns the number of bytes, or -1 when the data are invalid.</summary>
    private static int ReadZstandardStream(Stream stream, byte[] buffer, int readSize, bool useAsync)
    {
        using (stream)
        {
            var length = 0;
            try
            {
                while (length < buffer.Length)
                {
                    var count = Math.Min(readSize, buffer.Length - length);
                    var read = useAsync ? stream.ReadAsync(buffer.AsMemory(length, count)).AsTask().GetAwaiter().GetResult() : stream.Read(buffer.AsSpan(length, count));
                    if (read is 0)
                        break;

                    length += read;
                }

                return length;
            }
            catch (InvalidDataException)
            {
                return -1;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZstdStreamSeeds()
    {
        foreach (var (name, data) in GetZstandardFrameSeeds())
        {
            yield return ("stream-" + name, [0, .. data]);
            yield return ("stream-" + name + "-large-reads", [255, .. data]);
        }

        // A window larger than the memory limit, a frame that declares a large window for a small content, and RLE blocks whose
        // content is longer than the window (1 KiB)
        byte[] magic = [0x28, 0xB5, 0x2F, 0xFD];
        yield return ("stream-zstd-large-window", [255, .. magic, 0, (31 - 10) << 3, 0x13, 0, 0, (byte)'a']);
        yield return ("stream-zstd-small-content-large-window", [255, .. magic, 0x80, (31 - 10) << 3, 2, 0, 0, 0, 0x13, 0, 0, (byte)'a']);
        yield return ("stream-zstd-small-window", [255, .. magic, 0, 0, 0x02, 0x20, 0, (byte)'a', 0x02, 0x20, 0, (byte)'b', 0x03, 0x20, 0, (byte)'c']);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZstdDecoderSeeds()
    {
        foreach (var (name, data) in GetZstandardFrameSeeds())
        {
            yield return (name, [0, .. data]);
        }

        // Data that ZstandardStream compresses (.NET 11): text (Huffman-coded literals, sequences), runs of short patterns
        // (matches that overlap the bytes they produce), and the text with a corrupted byte
        byte[] text = [.. "The literals, the sequences, the offsets and the matches of the blocks of the frames of the literals, the sequences."u8];
        var runs = new byte[600];
        for (var i = 0; i < runs.Length; i++)
        {
            var period = 1 + (i / 75);
            runs[i] = (byte)(i % period);
        }

        // Runs of patterns of 9 to 40 bytes: offsets copied as a repeated pattern (below 16) or by vectors that overlap the match
        var patterns = new byte[1600];
        for (var i = 0; i < patterns.Length; i++)
        {
            var period = 9 + (i / 50);
            patterns[i] = (byte)((i % period) * 7);
        }

        for (var level = 0; level < ZstandardLevels.Length; level++)
        {
            yield return ($"zstd-compress-text-{ZstandardLevels[level]}", [(byte)(1 | (level << 1)), .. text]);
            yield return ($"zstd-compress-runs-{ZstandardLevels[level]}", [(byte)(1 | (level << 1)), .. runs]);
            yield return ($"zstd-compress-patterns-{ZstandardLevels[level]}", [(byte)(1 | (level << 1)), .. patterns]);
        }

        yield return ("zstd-compress-corrupt", [1 | 8, 20, 0, 0x10, .. text]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZstandardFrameSeeds()
    {
        foreach (var (name, data) in GetCompressionTestFiles("Archive/", ".zst"))
        {
            yield return (name, data);
        }

        // The frames of the unit tests of the decoder (tests/Meziantou.Framework.Imaging.Exr.Tests/ExrCompressionTests.cs):
        // a raw block and an RLE block; a skippable frame before it; zstd -19 of 600 bytes (raw literals, repeated matches,
        // a checksum); zstd -3 --no-check of 2000 letters (Huffman-coded literals in four streams)
        byte[] rawAndRle = [0x28, 0xB5, 0x2F, 0xFD, 0x20, 7, 0x20, 0, 0, (byte)'a', (byte)'b', (byte)'c', (byte)'d', 0x1B, 0, 0, (byte)'z'];
        yield return ("zstd-raw-rle", rawAndRle);
        yield return ("zstd-skippable", [0x5A, 0x2A, 0x4D, 0x18, 2, 0, 0, 0, 1, 2, .. rawAndRle]);
        yield return ("zstd-repeated", Convert.FromHexString("28b52ffd6458015d0100b8616272616361646162726120303b203132333435363b200700ec6c5007c80764066401f20199156ed601dc2881c1"));
        yield return ("zstd-four-streams", Convert.FromHexString(
            ""
            + "28b52ffd60d00645130012c90a05e00f69b00e2c104ef765b666fcba6b8a0bf5133e57d6c2bd8852eadeca505b7a71b9591b382b05068405"
            + "8154a8f1eea6d0182104108481d65b3d11f0351ba50ebc004a105e636641a123ec94fd1e28714ea68cd984a153919a0dfa636f505367979b"
            + "a80bd862ba72837434d3496d732fe80071be2e493c0c9df1fc0163324a9a8eb3e44d84466ba446ccc9713e958a7cf564ac8e25f52ae5f774"
            + "cb0066d758033a5487239ef705fa163e2b8685d49b0fd2c37321c14eff2e3684b563554d2df4d59c498eaa8a2308519a8f77d7171180be46"
            + "49ed5921297d7222f43f479019e28c6469bbaa7007e3df9874f3fbbc38c524a20b052d5629a7f08e073eb34fc70e0d2a4e153b364b2be374"
            + "14b21f0dea6816d8b258fea9894c699c810979fddda27369463c56d601312eae6524e5376254fda7a34cf2bfd680c1187525f2155f9a0537"
            + "6857ae5f23840137a77858cf86baca2f965c84201217a074c46a5026b2f5038ca4d0ec1868f99d05023f440db47bb12b7a37e0510a706dd6"
            + "9c631089631d0a0e044c5dc41ab273edd3711508f4ac715a77ec5f73e61751326bd819811783b150e7a0125b341b8a927260d3724f26899d"
            + "cd128869a2192af6685e5b7cd87f240ebda38336928de2688ccf2d5b367ca613c0fa3079bf14e704a3be1bd8ada5bff29110c3aff52a82b0"
            + "7ed80716c24e44396d69893316246c6296f1b2c68810515d183ac7827d98e02b7505004524c8d6a35d5324428eb937e1a0226e9e9372e343"
            + "eecf8c5e8c17c1231957ae80c4525c09e6b8a0c9c05fd2077ea35a30ac7088a9d78039a0a6b4ac035455114246bf792aeab603b51c17d226"
            + "8c29d8d93901fd38d82a"));
    }
}
