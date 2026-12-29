using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using Meziantou.Framework.Compression.Internals.GZip;

namespace Meziantou.Framework.Compression.Tests;

public sealed class GZipDecoderStreamTests
{
    private const byte HeaderCrcFlag = 2;
    private const byte ExtraFlag = 4;
    private const byte NameFlag = 8;
    private const byte CommentFlag = 16;

    private static readonly byte[] Text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 200).Select(i => $"line {i} of the content\n")));

    /// <summary>A member without content.</summary>
    internal static byte[] EmptyMember => [0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 255, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    private static byte[] Compress(byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        // GZipStream writes nothing for an empty content before .NET 11
        if (data.Length is 0)
            return EmptyMember;

        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, level, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>Replaces the header of a member, whose optional fields and flags are given.</summary>
    private static byte[] CreateMember(byte[] data, byte flags, byte[] fields)
    {
        byte[] header = [0x1F, 0x8B, 8, flags, 1, 2, 3, 4, 0, 255, .. fields];
        if ((flags & HeaderCrcFlag) is not 0)
        {
            var crc = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(crc, (ushort)Crc32.HashToUInt32(header));
            header = [.. header, .. crc];
        }

        // The header written by GZipStream has no optional field
        return [.. header, .. Compress(data).AsSpan(10)];
    }

    /// <summary>Decodes the data with synchronous and asynchronous reads, by parts of several sizes, and checks that the results are the same.</summary>
    private static async Task<byte[]> DecodeAsync(byte[] compressed)
    {
        byte[]? expected = null;
        foreach (var chunkSize in new[] { 1, 7, int.MaxValue })
        {
            foreach (var asyncOnly in new[] { false, true })
            {
                await using var decoder = new GZipDecoderStream(new ScriptedReadStream(compressed) { ChunkSize = chunkSize, AsyncOnly = asyncOnly }, leaveOpen: false);
                using var output = new MemoryStream();
                if (asyncOnly)
                {
                    await decoder.CopyToAsync(output, TestContext.Current.CancellationToken);
                }
                else
                {
                    decoder.CopyTo(output);
                }

                expected ??= output.ToArray();
                Assert.Equal(expected, output.ToArray());
            }
        }

        return expected!;
    }

    private static async Task AssertInvalidAsync(byte[] compressed)
    {
        foreach (var chunkSize in new[] { 1, int.MaxValue })
        {
            using var decoder = new GZipDecoderStream(new ScriptedReadStream(compressed) { ChunkSize = chunkSize }, leaveOpen: false);
            Assert.Throws<InvalidDataException>(() => decoder.CopyTo(Stream.Null));

            // The error is not followed by a normal end
            Assert.Throws<InvalidDataException>(() => decoder.ReadByte());

            await using var asyncDecoder = new GZipDecoderStream(new ScriptedReadStream(compressed) { ChunkSize = chunkSize, AsyncOnly = true }, leaveOpen: false);
            await Assert.ThrowsAsync<InvalidDataException>(() => asyncDecoder.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Fastest)]
    [InlineData(CompressionLevel.Optimal)]
    [InlineData(CompressionLevel.SmallestSize)]
    public async Task Decompress(CompressionLevel level)
    {
        foreach (var length in new[] { 0, 1, 100, 40_000, 200_000 })
        {
            var data = new byte[length];
            for (var i = 0; i < length; i++)
            {
                data[i] = Text[(i + (i / 1000)) % Text.Length];
            }

            Assert.Equal(data, await DecodeAsync(Compress(data, level)));
        }
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public async Task Truncated_EveryCutThrows(CompressionLevel level)
    {
        var data = Compress(Text.AsSpan(0, 300).ToArray(), level);
        for (var length = 0; length < data.Length; length++)
        {
            await AssertInvalidAsync(data[..length]);
        }
    }

    [Fact]
    public async Task Truncated_EveryCutOfTheOptionalFieldsThrows()
    {
        byte[] fields = [3, 0, 1, 0, 2, .. "name.tar\0"u8, .. "comment\0"u8];
        var data = CreateMember("content"u8.ToArray(), HeaderCrcFlag | ExtraFlag | NameFlag | CommentFlag, fields);
        Assert.Equal("content"u8.ToArray(), await DecodeAsync(data));
        for (var length = 0; length < data.Length; length++)
        {
            await AssertInvalidAsync(data[..length]);
        }
    }

    [Fact]
    public async Task Truncated_ReturnsTheDataBeforeTheCut()
    {
        // The footer is missing: the content is returned before the exception
        var data = Compress(Text);
        await using var decoder = new GZipDecoderStream(new MemoryStream(data[..^8]), leaveOpen: false);
        var content = new byte[Text.Length];
        await decoder.ReadExactlyAsync(content, TestContext.Current.CancellationToken);
        Assert.Equal(Text, content);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.ReadAsync(content, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OptionalFields()
    {
        var content = "content"u8.ToArray();
        Assert.Equal(content, await DecodeAsync(CreateMember(content, flags: 0, [])));

        // The flag of the text files is only a hint
        Assert.Equal(content, await DecodeAsync(CreateMember(content, flags: 1, [])));
        Assert.Equal(content, await DecodeAsync(CreateMember(content, HeaderCrcFlag, [])));
        Assert.Equal(content, await DecodeAsync(CreateMember(content, ExtraFlag, [0, 0])));
        Assert.Equal(content, await DecodeAsync(CreateMember(content, NameFlag, [0])));
        Assert.Equal(content, await DecodeAsync(CreateMember(content, CommentFlag, [.. "comment\0"u8])));

        // Fields that are larger than the input buffer
        Assert.Equal(content, await DecodeAsync(CreateMember(content, HeaderCrcFlag | ExtraFlag | NameFlag, [0xFF, 0xFF, .. new byte[0xFFFF], .. Enumerable.Repeat((byte)'a', 100_000), 0])));
    }

    [Fact]
    public async Task InvalidHeaderOrFooter()
    {
        var content = "content"u8.ToArray();
        await AssertInvalidAsync([]);
        await AssertInvalidAsync("not a gzip file"u8.ToArray());
        await AssertInvalidAsync(CreateMember(content, flags: 0x20, []));
        await AssertInvalidAsync(CreateMember(content, flags: 0x80, []));

        // The method, the CRC of the header, the CRC of the content, and its length
        foreach (var index in new Index[] { 2, 10, ^8, ^4 })
        {
            var data = CreateMember(content, HeaderCrcFlag, []);
            data[index] ^= 1;
            await AssertInvalidAsync(data);
        }
    }

    [Fact]
    public async Task ConcatenatedMembers()
    {
        var first = Compress(Text);
        var second = CreateMember("second"u8.ToArray(), HeaderCrcFlag | NameFlag, [.. "name\0"u8]);
        var empty = Compress([]);
        byte[] expected = [.. Text, .. "second"u8];
        Assert.Equal(expected, await DecodeAsync([.. first, .. second]));
        Assert.Equal(expected, await DecodeAsync([.. empty, .. first, .. empty, .. empty, .. second, .. empty]));
        Assert.Empty(await DecodeAsync([.. empty, .. empty]));

        // A cut between the members gives a complete file: any other one is an error
        byte[] both = [.. empty, .. second];
        for (var length = empty.Length + 1; length < both.Length; length++)
        {
            await AssertInvalidAsync(both[..length]);
        }

        Assert.Empty(await DecodeAsync(both[..empty.Length]));
    }

    [Fact]
    public async Task MemberCannotReferToThePreviousOne()
    {
        // A block with the fixed codes, whose first symbol is a match of 3 bytes at the distance 1
        var writer = new ZipLegacyMethodsTests.LsbBitWriter();
        writer.Write(1, 1);
        writer.Write(2, 1);
        writer.WriteCode(7, 1);
        writer.WriteCode(5, 0);
        writer.WriteCode(7, 0);
        var footer = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(footer, Crc32.HashToUInt32("aaa"u8));
        footer[4] = 3;
        await AssertInvalidAsync([.. Compress("aaaa"u8.ToArray()), 0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 255, .. writer.ToArray(), .. footer]);
    }

    [Fact]
    public async Task DataAfterTheLastMember_AreIgnored()
    {
        var data = Compress(Text);
        Assert.Equal(Text, await DecodeAsync([.. data, 0]));
        Assert.Equal(Text, await DecodeAsync([.. data, .. new byte[100_000]]));
        Assert.Equal(Text, await DecodeAsync([.. data, .. "other data"u8]));
        Assert.Equal(Text, await DecodeAsync([.. data, 0x1F, 0]));

        // As with gzip, a member after padding is not read
        Assert.Equal(Text, await DecodeAsync([.. data, .. new byte[4], .. data]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaveOpen(bool leaveOpen)
    {
        using var stream = new MemoryStream(Compress(Text));
        var decoder = new GZipDecoderStream(stream, leaveOpen);
        decoder.CopyTo(Stream.Null);
        decoder.Dispose();
        Assert.Equal(leaveOpen, stream.CanRead);
        Assert.Throws<ObjectDisposedException>(() => decoder.ReadByte());

        using var asyncStream = new MemoryStream(Compress(Text));
        await new GZipDecoderStream(asyncStream, leaveOpen).DisposeAsync();
        Assert.Equal(leaveOpen, asyncStream.CanRead);
    }

    [Fact]
    public async Task OpenConnection_ReturnsCompleteData()
    {
        await BZip2StreamTests.AssertReadFromOpenConnectionAsync(Compress(Text), Text, stream => new GZipDecoderStream(stream, leaveOpen: false));
    }

    [Fact]
    public async Task ReadAsync_CanBeCanceledThenContinued()
    {
        await BZip2StreamTests.AssertReadCanBeCanceledAsync(Compress(Text), Text, stream => new GZipDecoderStream(stream, leaveOpen: false));
    }
}
