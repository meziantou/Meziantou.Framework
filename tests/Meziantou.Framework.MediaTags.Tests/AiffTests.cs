using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class AiffTests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadTags_BasicAiff()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.aiff"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.Aiff, tags.Format);

        // basic.aiff carries a NAME chunk; without this assertion nothing proves the reader understands the
        // chunks a third-party encoder writes.
        Assert.Equal("Test Title", tags.Title);
    }

    [Fact]
    public void ReadTags_EmptyAiff()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("empty.aiff"));
        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
        Assert.Null(result.Value.Artist);
        Assert.Null(result.Value.Album);
    }

    [Fact]
    public void WriteTags_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".aiff";
        try
        {
            File.Copy(GetTestFilePath("basic.aiff"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "New AIFF Title",
                Artist = "New AIFF Artist",
                Album = "New AIFF Album",
                Year = 2025,
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("New AIFF Title", readResult.Value.Title);
            Assert.Equal("New AIFF Artist", readResult.Value.Artist);
            Assert.Equal("New AIFF Album", readResult.Value.Album);
            Assert.Equal(2025, readResult.Value.Year);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_FileWithExistingIsrcChunk_WritesTheNewIsrc()
    {
        var tempFile = Path.GetTempFileName() + ".aiff";
        try
        {
            File.WriteAllBytes(tempFile, CreateAiffWithIsrcChunk("OLDISRC00000"));
            Assert.Equal("OLDISRC00000", MediaFile.ReadTags(tempFile).Value.Isrc);

            var writeResult = MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title", Isrc = "NEWISRC99999" });
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);
            Assert.Equal("NEWISRC99999", readResult.Value.Isrc);
            Assert.Equal("Title", readResult.Value.Title);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private static byte[] CreateAiffWithIsrcChunk(string isrc)
    {
        var body = new MemoryStream();
        WriteChunk(body, "COMM", new byte[18]);
        WriteChunk(body, "ISRC", Encoding.ASCII.GetBytes(isrc));
        WriteChunk(body, "SSND", new byte[16]);

        var result = new MemoryStream();
        result.Write("FORM"u8);
        var formSize = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(formSize, (int)body.Length + 4);
        result.Write(formSize);
        result.Write("AIFF"u8);
        body.Position = 0;
        body.CopyTo(result);
        return result.ToArray();

        static void WriteChunk(Stream stream, string id, byte[] data)
        {
            var header = new byte[8];
            Encoding.ASCII.GetBytes(id, header);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), data.Length);
            stream.Write(header);
            stream.Write(data);
            if (data.Length % 2 != 0)
                stream.WriteByte(0);
        }
    }

    [Fact]
    public void WriteTags_PreservesFormHeader()
    {
        var tempFile = Path.GetTempFileName() + ".aiff";
        try
        {
            File.Copy(GetTestFilePath("basic.aiff"), tempFile, overwrite: true);

            var tags = new MediaTagInfo { Title = "Test" };
            MediaFile.WriteTags(tempFile, tags);

            // File should start with FORM....AIFF
            using var stream = File.OpenRead(tempFile);
            var header = new byte[12];
            stream.ReadExactly(header);
            Assert.Equal((byte)'F', header[0]);
            Assert.Equal((byte)'O', header[1]);
            Assert.Equal((byte)'R', header[2]);
            Assert.Equal((byte)'M', header[3]);
            Assert.Equal((byte)'A', header[8]);
            Assert.Equal((byte)'I', header[9]);
            Assert.Equal((byte)'F', header[10]);
            Assert.Equal((byte)'F', header[11]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_InvalidFile_ReturnsError()
    {
        using var stream = new MemoryStream([0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B]);
        var result = MediaFile.ReadTags(stream, MediaFormat.Aiff);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ReadTags_NegativeChunkSize_DoesNotLoopForever()
    {
        // A chunk size of -8 makes the next chunk position land back on the chunk header itself
        using var stream = new MemoryStream(CreateAiff(("SSND", -8, [1, 2, 3, 4])));

        var read = Task.Run(() => MediaFile.ReadTags(stream, MediaFormat.Aiff));
        var completed = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(30))) == read;

        Assert.True(completed, "ReadTags did not return; the chunk walk is stuck on the same chunk header.");
    }

    [Fact]
    public void ReadTags_ChunkSizeBeyondEndOfFile_DoesNotAllocateTheDeclaredSize()
    {
        // A 1 GB NAME chunk declared by a file only a few bytes long
        using var stream = new MemoryStream(CreateAiff(("NAME", 0x4000_0000, [1, 2, 3, 4])));

        // Read once so the measured read is not paying for JIT and first-use initialization.
        // ReadTags reads from the current position, so the stream is rewound before reading again.
        MediaFile.ReadTags(stream, MediaFormat.Aiff);
        stream.Position = 0;

        // Thread-scoped, because GC.GetTotalAllocatedBytes also counts what the other threads of the process allocate
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = MediaFile.ReadTags(stream, MediaFormat.Aiff);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
        Assert.True(allocated < 1024 * 1024, $"Reading a {stream.Length} byte file allocated {allocated} bytes.");
    }

    [Fact]
    public async Task WriteTags_NegativeChunkSize_DoesNotLoopForever()
    {
        var tempFile = Path.GetTempFileName() + ".aiff";
        try
        {
            File.WriteAllBytes(tempFile, CreateAiff(("SSND", -8, [1, 2, 3, 4])));

            var write = Task.Run(() => MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title" }));
            var completed = await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(30))) == write;

            Assert.True(completed, "WriteTags did not return; the chunk walk is stuck on the same chunk header.");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private static byte[] CreateAiff(params (string Id, int DeclaredSize, byte[] Data)[] chunks)
    {
        var body = new MemoryStream();
        foreach (var (id, declaredSize, data) in chunks)
        {
            var header = new byte[8];
            Encoding.ASCII.GetBytes(id, header);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), declaredSize);
            body.Write(header);
            body.Write(data);
        }

        var result = new MemoryStream();
        result.Write("FORM"u8);
        var formSize = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(formSize, (int)body.Length + 4);
        result.Write(formSize);
        result.Write("AIFF"u8);
        body.Position = 0;
        body.CopyTo(result);
        return result.ToArray();
    }

    [Fact]
    public void WriteTags_NotAnIffFile_IsRefused()
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(new string('X', 4096)));
        using var output = new MemoryStream();

        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.Aiff);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.UnsupportedFormat, result.Error);
    }

    [Fact]
    public void WriteTags_KeepsTheId3FramesItDoesNotRead()
    {
        var id3Tag = Mp3Id3v2Tests.BuildId3Tag(4, 0,
            ("TIT2", 0, Mp3Id3v2Tests.TextBody("Title")),
            ("TPUB", 0, Mp3Id3v2Tests.TextBody("Label")));
        byte[] paddedTag = id3Tag.Length % 2 == 0 ? id3Tag : [.. id3Tag, 0];
        var file = CreateAiff(("SSND", 8, new byte[8]), ("ID3 ", id3Tag.Length, paddedTag));

        using var input = new MemoryStream(file);
        var tags = MediaFile.ReadTags(input, MediaFormat.Aiff).Value;
        Assert.Equal("Title", tags.Title);
        tags.Title = "New title";

        // The stream overloads read from the current position
        input.Position = 0;
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(input, output, tags, MediaFormat.Aiff).IsSuccess);

        Assert.True(output.ToArray().AsSpan().IndexOf("Label"u8) >= 0);
        output.Position = 0;
        Assert.Equal("New title", MediaFile.ReadTags(output, MediaFormat.Aiff).Value.Title);
    }

    [Fact]
    public void ReadTags_Duration_ComesFromTheCommonChunk()
    {
        var file = File.ReadAllBytes(GetTestFilePath("basic.aiff"));
        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Aiff).Value;
        Assert.Equal(1d, tags.Duration!.Value.TotalSeconds, 0.001);

        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Aiff).IsSuccess);
        Assert.True(output.ToArray().AsSpan().IndexOf("TLEN"u8) < 0);
    }

    [Theory]
    [InlineData("ANNO", 10 * 1024 * 1024 + 2, false)]
    [InlineData("ANNO", 1024, true)]
    public void WriteTags_TagChunkTooLargeToBeRead_IsRefused(string id, int size, bool expected)
    {
        var original = File.ReadAllBytes(GetTestFilePath("empty.aiff"));
        var header = new byte[8];
        Encoding.ASCII.GetBytes(id, header);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size);
        byte[] file = [.. original[..12], .. header, .. Enumerable.Repeat((byte)'a', size), .. original[12..]];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(4), file.Length - 8);

        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Aiff).Value;
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Aiff);
        Assert.Equal(expected, result.IsSuccess);

        Assert.True(MediaFile.RemoveTags(new MemoryStream(file), new MemoryStream(), MediaFormat.Aiff).IsSuccess);
    }

    private static byte[] CreatePaddedAiff(params (string Id, byte[] Data)[] chunks)
        => CreateAiff([.. chunks.Select(chunk => (chunk.Id, chunk.Data.Length, chunk.Data.Length % 2 is 0 ? chunk.Data : [.. chunk.Data, (byte)0]))]);

    private static (MediaTagInfo Tags, byte[] File) Rewrite(byte[] file, Action<MediaTagInfo> update)
    {
        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Aiff).Value;
        update(tags);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Aiff);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        var written = output.ToArray();
        return (MediaFile.ReadTags(new MemoryStream(written), MediaFormat.Aiff).Value, written);
    }

    private static int CountOccurrences(byte[] file, string text)
    {
        var count = 0;
        var bytes = Encoding.Latin1.GetBytes(text);
        for (var span = file.AsSpan(); span.IndexOf(bytes) is >= 0 and var index; span = span[(index + 1)..])
        {
            count++;
        }

        return count;
    }

    [Fact]
    public void WriteTags_KeepsTheAdditionalAnnotations()
    {
        var file = CreatePaddedAiff(("NAME", "Title"u8.ToArray()), ("ANNO", []), ("ANNO", "First note"u8.ToArray()), ("ANNO", "Second note"u8.ToArray()), ("SSND", new byte[8]), ("ANNO", "Third"u8.ToArray()));
        Assert.Equal("First note", MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Aiff).Value.Comment);

        for (var i = 0; i < 3; i++)
        {
            (var tags, file) = Rewrite(file, tags => tags.Title = "Title " + i);
            Assert.Equal("Title " + i, tags.Title);
            Assert.Equal("First note", tags.Comment);
            Assert.Equal(1, CountOccurrences(file, "First note"));
            Assert.Equal(1, CountOccurrences(file, "Second note"));
            Assert.Equal(1, CountOccurrences(file, "Third"));
        }

        // The other annotations are kept with another comment, and removed without one, as the first of them would be read as the comment
        var (changedTags, changed) = Rewrite(file, tags => tags.Comment = "New note");
        Assert.Equal("New note", changedTags.Comment);
        Assert.Equal(0, CountOccurrences(changed, "First note"));
        Assert.Equal(1, CountOccurrences(changed, "Second note"));
        Assert.Null(Rewrite(file, tags => tags.Comment = null).Tags.Comment);

        using var removed = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(file), removed, MediaFormat.Aiff).IsSuccess);
        Assert.Equal(0, CountOccurrences(removed.ToArray(), "ANNO"));
        Assert.Equal(1, CountOccurrences(removed.ToArray(), "SSND"));
    }

    [Fact]
    public void WriteTags_KeepsTheAdditionalAnnotationsEqualToTheComment()
    {
        (string Id, byte[] Data)[] chunks = [("ANNO", "Note"u8.ToArray()), ("ANNO", "Note"u8.ToArray()), ("SSND", new byte[8]), ("ANNO", "Note"u8.ToArray())];
        var file = CreatePaddedAiff(chunks);

        // The first annotation is the comment, which moves to the ID3v2 tag
        Assert.Equal(2, CountOccurrences(Rewrite(file, tags => tags.Comment = "New").File, "ANNO"));
        for (var i = 0; i < 3; i++)
        {
            (var tags, file) = Rewrite(file, tags => tags.Title = "Title " + i);
            Assert.Equal("Note", tags.Comment);
            Assert.Equal(2, CountOccurrences(file, "ANNO"));
        }

        // The ID3v2 tag has the comment, so all the annotations are additional ones. The first equal one can be a copy of the comment
        var id3Tag = Mp3Id3v2Tests.BuildId3Tag(4, 0, ("COMM", 0, [3, .. "eng\0Note"u8]));
        file = CreatePaddedAiff([.. chunks, ("ID3 ", id3Tag)]);
        for (var i = 0; i < 2; i++)
        {
            (var tags, file) = Rewrite(file, tags => tags.Title = "Title " + i);
            Assert.Equal("Note", tags.Comment);
            Assert.Equal(3, CountOccurrences(file, "ANNO"));
        }

        var (changedTags, changed) = Rewrite(file, tags => tags.Comment = "New");
        Assert.Equal("New", changedTags.Comment);
        Assert.Equal(2, CountOccurrences(changed, "ANNO"));
        Assert.Equal(2, CountOccurrences(Rewrite(changed, tags => tags.Title = "Title").File, "ANNO"));
    }

    [Fact]
    public void ReadAndWriteTags_TextEndsAtTheFirstNullCharacter()
    {
        var file = CreatePaddedAiff(("NAME", "Title\0garbage"u8.ToArray()), ("ANNO", "Note\0garbage"u8.ToArray()), ("SSND", new byte[8]));
        var (tags, written) = Rewrite(file, tags =>
        {
            Assert.Equal("Title", tags.Title);
            Assert.Equal("Note", tags.Comment);
        });
        Assert.Equal("Title", tags.Title);
        Assert.Equal("Note", tags.Comment);
        Assert.Equal(0, CountOccurrences(written, "garbage"));
    }

    [Fact]
    public void WriteTags_AnnotationNextToTheCommentOfTheId3Tag()
    {
        var id3Tag = Mp3Id3v2Tests.BuildId3Tag(4, 0, ("COMM", 0, [3, .. "eng\0Tag comment"u8]));
        var file = CreatePaddedAiff(("ANNO", "Tag comment"u8.ToArray()), ("ANNO", "Other"u8.ToArray()), ("SSND", new byte[8]), ("ID3 ", id3Tag));

        var (tags, written) = Rewrite(file, tags =>
        {
            Assert.Equal("Tag comment", tags.Comment);
            tags.Comment = "New";
        });
        Assert.Equal("New", tags.Comment);
        Assert.Equal(0, CountOccurrences(written, "Tag comment"));
        Assert.Equal(1, CountOccurrences(written, "Other"));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(7, false)]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(7, true)]
    public void WriteTags_BytesAfterTheLastChunk_AreRefusedUnlessTheyArePadding(int count, bool isPadding)
    {
        // Only the last byte differs from a padding
        var end = new byte[count];
        end[^1] = isPadding ? (byte)0 : (byte)'x';
        byte[] file = [.. CreatePaddedAiff(("NAME", "Title"u8.ToArray()), ("SSND", new byte[8])), .. end];

        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Aiff).Value;
        Assert.Equal("Title", tags.Title);

        tags.Title = "New";
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Aiff);
        Assert.Equal(isPadding, result.IsSuccess);
        if (isPadding)
        {
            output.Position = 0;
            Assert.Equal("New", MediaFile.ReadTags(output, MediaFormat.Aiff).Value.Title);
        }
        else
        {
            Assert.Equal(MediaTagError.CorruptFile, result.Error);
            Assert.Equal(0, output.Length);
            Assert.Equal(MediaTagError.CorruptFile, MediaFile.RemoveTags(new MemoryStream(file), new MemoryStream(), MediaFormat.Aiff).Error);
        }
    }
}
