using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression.Tests;

public sealed class ZpaqBlockTests
{
    private const long MaxMemoryUsage = 1L << 30;

    public static TheoryData<string> Archives =>
    [
        "level0", "level1", "level2", "level3", "level4", "level5", "streaming", "components",
        "method00", "method01", "method02", "method03", "method04", "method05", "method06", "method07", "method08", "method09", "method10", "method11",
    ];

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Decode_MatchesTheHashes(string name)
    {
        var bytes = ReadArchive(name);
        var segments = await ReadAllAsync(new MemoryStream(bytes), async: false, bufferSize: 81920);
        Assert.NotEmpty(segments);
        foreach (var segment in segments)
        {
            Assert.Equal(segment.Hash, ComputeHash(segment.Content));
            var length = segment.Comment.Split(' ')[0];
            if (name is not "streaming")
            {
                Assert.Equal(length, segment.Content.Length.ToString(CultureInfo.InvariantCulture));
            }
        }

        // The C# versions of the transforms do what the programs do
        var interpreted = await ReadAllAsync(new MemoryStream(bytes), async: false, bufferSize: 1000, useKnownTransforms: false);
        Assert.Equal(segments.Select(segment => segment.Content), interpreted.Select(segment => segment.Content));

        // The result does not depend on the sizes of the reads
        var other = await ReadAllAsync(new ScriptedReadStream(bytes) { ChunkSize = 7, AsyncOnly = true }, async: true, bufferSize: 13);
        Assert.HasCount(segments.Count, other);
        for (var i = 0; i < segments.Count; i++)
        {
            Assert.Equal(segments[i].Content, other[i].Content);
        }
    }

    [Theory]
    [InlineData("level1", typeof(ZpaqLz77Transform))]
    [InlineData("method01", typeof(ZpaqLz77Transform))]
    [InlineData("method02", typeof(ZpaqLz77Transform))]
    [InlineData("method03", typeof(ZpaqLz77Transform))]
    [InlineData("method04", typeof(ZpaqByteLz77Transform))]
    [InlineData("method05", typeof(ZpaqByteLz77Transform))]
    [InlineData("method06", typeof(ZpaqBwtTransform))]
    [InlineData("method07", typeof(ZpaqBwtTransform))]
    [InlineData("method08", typeof(ZpaqBwtTransform))]
    [InlineData("method09", typeof(ZpaqBwtTransform))]
    [InlineData("method10", typeof(ZpaqX86Transform))]
    public async Task Decode_UsesTheKnownTransform(string name, Type expected)
    {
        var types = new HashSet<Type>();
        using var reader = new ZpaqBlockReader(new MemoryStream(ReadArchive(name)));
        var buffer = new byte[81920];
        while (await reader.ReadBlockAsync(async: false, XunitCancellationToken))
        {
            var decoder = new ZpaqBlockDecoder(reader.Header, MaxMemoryUsage);
            while (await reader.ReadSegmentHeaderAsync(async: false, XunitCancellationToken) is not null)
            {
                decoder.StartSegment();
                while (await reader.ReadSegmentAsync(decoder, buffer, async: false, XunitCancellationToken) > 0)
                {
                }

                await reader.ReadSegmentEndAsync(async: false, XunitCancellationToken);
            }

            if (decoder.TransformType is { } type)
            {
                types.Add(type);
            }
        }

        Assert.Contains(expected, types);
    }

    [Theory]
    [InlineData("streaming")]
    [InlineData("components")]
    public async Task Decode_StreamingFiles(string name)
    {
        var segments = await ReadAllAsync(new MemoryStream(ReadArchive(name)), async: false, bufferSize: 81920);
        foreach (var segment in segments)
        {
            Assert.Equal(File.ReadAllBytes(GetPath("Files/" + segment.Name)), segment.Content);
        }
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Skip_FindsTheSameSegments(string name)
    {
        var bytes = ReadArchive(name);
        var expected = await ReadAllAsync(new MemoryStream(bytes), async: false, bufferSize: 81920);
        foreach (var stream in new Stream[] { new MemoryStream(bytes), new ScriptedReadStream(bytes) { ChunkSize = 50 } })
        {
            using var reader = new ZpaqBlockReader(stream);
            var index = 0;
            while (await reader.ReadBlockAsync(async: false, XunitCancellationToken))
            {
                while (await reader.ReadSegmentHeaderAsync(async: false, XunitCancellationToken) is { } header)
                {
                    await reader.SkipSegmentAsync(async: false, XunitCancellationToken);
                    Assert.Equal(expected[index].Name, Encoding.UTF8.GetString(header.Name));
                    Assert.Equal(expected[index].Hash, await reader.ReadSegmentEndAsync(async: false, XunitCancellationToken));
                    index++;
                }
            }

            Assert.Equal(expected.Count, index);
            Assert.Equal(bytes.Length, reader.Position);
        }
    }

    [Fact]
    public async Task ReadBlock_SkipsTheDataBeforeTheLocatorTag()
    {
        var bytes = ReadArchive("level1");
        byte[] data = [.. "A zPQ is not a block here. 7kSt"u8, .. ZpaqBlockReader.LocatorTag, 0, .. bytes];
        using var reader = new ZpaqBlockReader(new ScriptedReadStream(data) { ChunkSize = 5 });
        Assert.True(await reader.ReadBlockAsync(async: false, XunitCancellationToken));
        Assert.Equal(data.Length - bytes.Length, reader.BlockPosition);
    }

    [Fact]
    public async Task ReadBlock_WithoutLocatorTag()
    {
        // The minimal archive of the specification, twice
        byte[] block = [0x7A, 0x50, 0x51, 2, 1, 7, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0xFE, 0xFF];
        var segments = await ReadAllAsync(new MemoryStream([.. block, .. block]), async: false, bufferSize: 10);
        Assert.HasCount(2, segments);
        Assert.Empty(segments[0].Content);
        Assert.Null(segments[0].Hash);
    }

    [Fact]
    public void Tables_MatchTheSumsOfTheSpecification()
    {
        uint stretch = 0;
        for (var i = 32767; i >= 0; i--)
        {
            stretch = (stretch * 3) + (uint)ZpaqTables.Stretch[i];
        }

        uint squash = 0;
        for (var i = 4095; i >= 0; i--)
        {
            squash = (squash * 3) + ZpaqTables.Squash[i];
        }

        Assert.Equal(3887533746u, stretch);
        Assert.Equal(2278286169u, squash);
    }

    [Fact]
    public void Decode_MemoryLimit()
    {
        var header = ZpaqBlockHeader.Parse([9, 30, 0, 0, 1, 2, 30, 255, 0, 56, 0], level: 2);
        Assert.Equal((4.0 * 512) + (1L << 30) + 4 + 1 + (4L << 30), header.MemoryUsage);
        Assert.Throws<InvalidDataException>(() => new ZpaqBlockDecoder(header, MaxMemoryUsage));
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 0, 1, 10, 1, 0, 0 })] // unknown component
    [InlineData(new byte[] { 0, 0, 0, 0, 1, 5, 0, 0, 1, 0, 0 })] // input that follows
    [InlineData(new byte[] { 0, 0, 0, 0, 2, 1, 1, 7, 1, 0, 2, 1, 1, 0, 0 })] // too many inputs
    [InlineData(new byte[] { 0, 0, 0, 0, 3, 1, 1, 0, 0 })] // missing components
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0, 1 })] // no end
    [InlineData(new byte[] { 0, 0, 0 })]
    public void ParseHeader_Invalid(byte[] data)
    {
        Assert.Throws<InvalidDataException>(() => ZpaqBlockHeader.Parse(data, level: 2));
    }

    [Fact]
    public void ParseHeader_Level1RequiresAModel()
    {
        Assert.Throws<InvalidDataException>(() => ZpaqBlockHeader.Parse([0, 0, 0, 0, 0, 0, 0], level: 1));
    }

    [Theory]
    [InlineData(new byte[] { 63, 254 })] // JMP to itself
    [InlineData(new byte[] { 0 })]
    [InlineData(new byte[] { 5 })]
    [InlineData(new byte[] { 120 })]
    [InlineData(new byte[] { 255, 100, 0 })] // long jump after the end
    [InlineData(new byte[] { 63, 128 })] // jump before the start
    [InlineData(new byte[] { 1 })] // no HALT
    public void VirtualMachine_InvalidProgram(byte[] program)
    {
        Assert.Throws<InvalidDataException>(() => Run(program, [1]));
    }

    [Theory]
    [InlineData(new byte[] { 57, 56 }, new byte[] { 1, 2 }, new byte[] { 1, 2 })] // OUT
    [InlineData(new byte[] { 135, 255, 57, 56 }, new byte[] { 1 }, new byte[] { 0 })] // A+= 255
    [InlineData(new byte[] { 159, 0, 57, 56 }, new byte[] { 9 }, new byte[] { 0 })] // A/= 0
    [InlineData(new byte[] { 167, 4, 57, 56 }, new byte[] { 9 }, new byte[] { 1 })] // A%= 4
    [InlineData(new byte[] { 223, 2, 39, 1, 57, 56 }, new byte[] { 1, 2, 3 }, new byte[] { 1, 3 })] // A== 2 JT 1 OUT
    [InlineData(new byte[] { 223, 2, 47, 1, 57, 56 }, new byte[] { 1, 2, 3 }, new byte[] { 2 })] // A== 2 JF 1 OUT
    [InlineData(new byte[] { 32, 57, 56 }, new byte[] { 1, 2, 3 }, new byte[] { 0, 1, 2 })] // *B<>A
    [InlineData(new byte[] { 55, 3, 15, 3, 9, 65, 57, 56 }, new byte[] { 7 }, new byte[] { 8 })] // R=A 3 B=R 3 B++ A=B
    [InlineData(new byte[] { 255, 4, 0, 56, 57, 56 }, new byte[] { 7 }, new byte[] { 7 })] // LJ 4
    public void VirtualMachine_Run(byte[] program, byte[] input, byte[] expected)
    {
        Assert.Equal(expected, Run(program, input));
    }

    [Fact]
    public void VirtualMachine_SuspendsWhenTheOutputIsFull()
    {
        // B= 5, then OUT B times
        var machine = new ZpaqVirtualMachine([79, 5, 57, 10, 8, 223, 0, 8, 47, 248, 56], hashBits: 0, memoryBits: 0, hasOutput: true);
        var output = new byte[1];
        var written = 0;
        var count = 0;
        machine.Run(9, output, ref written);
        while (machine.IsSuspended)
        {
            Assert.Equal(9, output[0]);
            count++;
            written = 0;
            machine.Resume(output, ref written);
        }

        Assert.Equal(5, count + written);
    }

    private static byte[] Run(byte[] program, byte[] input)
    {
        var machine = new ZpaqVirtualMachine(program, hashBits: 2, memoryBits: 2, hasOutput: true);
        var output = new byte[100];
        var written = 0;
        foreach (var value in input)
        {
            machine.Run(value, output, ref written);
        }

        return output[..written];
    }

    private static CancellationToken XunitCancellationToken => TestContext.Current.CancellationToken;

    private static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Zpaq", name);

    private static byte[] ReadArchive(string name) => File.ReadAllBytes(GetPath(name + ".zpaq"));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "The format uses SHA-1")]
    private static byte[] ComputeHash(byte[] data) => SHA1.HashData(data);

    private static async Task<List<(string Name, string Comment, byte[] Content, byte[]? Hash)>> ReadAllAsync(Stream stream, bool async, int bufferSize, bool useKnownTransforms = true)
    {
        var result = new List<(string Name, string Comment, byte[] Content, byte[]? Hash)>();
        using var reader = new ZpaqBlockReader(stream);
        var buffer = new byte[bufferSize];
        while (await reader.ReadBlockAsync(async, XunitCancellationToken))
        {
            var decoder = new ZpaqBlockDecoder(reader.Header, MaxMemoryUsage, useKnownTransforms);
            while (await reader.ReadSegmentHeaderAsync(async, XunitCancellationToken) is { } header)
            {
                decoder.StartSegment();
                using var content = new MemoryStream();
                while (true)
                {
                    var read = await reader.ReadSegmentAsync(decoder, buffer, async, XunitCancellationToken);
                    if (read is 0)
                        break;

                    content.Write(buffer, 0, read);
                }

                var hash = await reader.ReadSegmentEndAsync(async, XunitCancellationToken);
                result.Add((Encoding.UTF8.GetString(header.Name), Encoding.UTF8.GetString(header.Comment), content.ToArray(), hash));
            }
        }

        return result;
    }
}
