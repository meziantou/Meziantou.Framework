namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlSerializerStreamTests
{
    [Fact]
    public void Serialize_Stream_ShouldWriteYamlAndLeaveStreamOpen()
    {
        using var stream = new MemoryStream();

        YamlSerializer.Serialize(stream, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 });

        Assert.True(stream.CanRead);
        stream.Position = 0;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var yaml = reader.ReadToEnd();

        Assert.Contains("a:", yaml);
        Assert.Contains("1", yaml);
    }

    [Fact]
    public void Deserialize_Stream_ShouldReadYamlAndLeaveStreamOpen()
    {
        var data = Encoding.UTF8.GetBytes("a: 1\n");
        using var stream = new MemoryStream(data);

        var dict = YamlSerializer.Deserialize<Dictionary<string, int>>(stream);

        Assert.NotNull(dict);
        Assert.Equal(1, dict["a"]);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void SerializeAndDeserialize_Stream_WithContext()
    {
        var context = new TestYamlSerializerContext();
        var person = new GeneratedPerson { FirstName = "Bob", Age = 42 };

        using var stream = new MemoryStream();
        YamlSerializer.Serialize(stream, person, context);

        Assert.True(stream.CanRead);
        stream.Position = 0;

        var roundtripped = YamlSerializer.Deserialize<GeneratedPerson>(stream, context);

        Assert.NotNull(roundtripped);
        Assert.Equal("Bob", roundtripped.FirstName);
        Assert.Equal(42, roundtripped.Age);
    }

    [Fact]
    public void Deserialize_StreamWithInvalidUtf8_ThrowsYamlException()
    {
        byte[] payload = [(byte)'a', (byte)':', (byte)' ', 0xFF, (byte)'\n'];

        // The bytes are read as is: the error has the location of the invalid byte
        var exception = Assert.Throws<SyntaxErrorException>(() => YamlSerializer.Deserialize<Dictionary<string, string>>(new MemoryStream(payload)));
        Assert.Contains("UTF-8", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, exception.Start.Line);
        Assert.Equal(3, exception.Start.Column);
        Assert.False(YamlSerializer.TryDeserialize<Dictionary<string, string>>(new MemoryStream(payload), out _));
        Assert.False(YamlSerializer.TryDeserialize(new MemoryStream(payload), typeof(Dictionary<string, string>), out _));
    }

    // A UTF-16 or UTF-32 stream is decoded strictly, like a UTF-8 stream: an unpaired surrogate is not replaced with U+FFFD
    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0, 0x3A, 0, 0x20, 0, 0, 0xD8, 0x0A, 0 })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0, 0x61, 0, 0x3A, 0, 0x20, 0xDC, 0, 0, 0x0A })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0, 0x3A, 0, 0x20, 0, 0x61 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0, 0, 0x61, 0, 0, 0, 0x3A, 0, 0, 0, 0x20, 0, 0, 0, 0, 0xD8, 0, 0, 0x0A, 0, 0, 0 })]
    [InlineData(new byte[] { 0, 0, 0xFE, 0xFF, 0, 0, 0, 0x61, 0, 0, 0, 0x3A, 0, 0, 0, 0x20, 0, 0x11, 0, 0, 0, 0, 0, 0x0A })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0, 0, 0x61, 0 })] // The byte order mark of UTF-32, not a NUL after the one of UTF-16
    public void Deserialize_StreamWithInvalidUtf16OrUtf32_ThrowsYamlException(byte[] payload)
    {
        Assert.Throws<SyntaxErrorException>(() => YamlSerializer.Deserialize<Dictionary<string, string>>(new MemoryStream(payload)));
        Assert.Throws<SyntaxErrorException>(() => YamlSerializer.Deserialize<Dictionary<string, string>>(new ParserTests.TrickleStream(payload)));
        Assert.False(YamlSerializer.TryDeserialize<Dictionary<string, string>>(new MemoryStream(payload), out _));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    public void Deserialize_StreamWithByteOrderMark_DetectsTheEncoding(string encodingName)
    {
        var encoding = encodingName switch
        {
            "utf-8" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            "utf-8-bom" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            "utf-16" => Encoding.Unicode,
            "utf-16BE" => Encoding.BigEndianUnicode,
            _ => Encoding.UTF32,
        };
        var payload = encoding.GetPreamble().Concat(encoding.GetBytes("a: é😀\nb: [1, 2]\n")).ToArray();

        // A stream that returns a few bytes per read: the byte order mark and the characters are split between reads
        using var stream = new ParserTests.TrickleStream(payload);
        var value = YamlSerializer.Deserialize<Dictionary<string, object>>(stream);

        Assert.NotNull(value);
        Assert.Equal("é😀", value["a"]);
    }

    [Fact]
    public void Deserialize_StreamReadByFewBytes_ReadsTheSameValueAsTheString()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 300; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"- name: item-{i} é\n  # comment {i}\n  text: |\n    line {i} 😀\n  flow: [a, {{ k: \"v{i}\" }}]\n");
        }

        var yaml = builder.ToString();
        var expected = YamlSerializer.Deserialize<List<Dictionary<string, object>>>(yaml);
        using var stream = new ParserTests.TrickleStream(Encoding.UTF8.GetBytes(yaml));
        var actual = YamlSerializer.Deserialize<List<Dictionary<string, object>>>(stream);

        Assert.Equal(YamlSerializer.Serialize(expected), YamlSerializer.Serialize(actual));
    }

    // The buffers of the blocks are pooled: a value longer than a block makes them grow, and the next read, which rents the
    // buffers that the first one gave back, does not see its bytes
    [Fact]
    public void Deserialize_ValuesLongerThanABlock_ReadsTheSameValuesByEveryInput()
    {
        var yaml = "a: " + new string('x', 40_000) + "\nb: \"" + string.Concat(Enumerable.Repeat("é😀\\u0041", 8_000)) + "\"\nc: |\n  " + new string('y', 70_000) + "\nd: 1\n";
        var expected = YamlSerializer.Serialize(YamlSerializer.Deserialize<Dictionary<string, object>>(yaml));
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(yaml)).ToArray();
        for (var i = 0; i < 2; i++)
        {
            using var trickle = new ParserTests.TrickleStream(utf8);
            Assert.Equal(expected, YamlSerializer.Serialize(YamlSerializer.Deserialize<Dictionary<string, object>>(trickle)));
            using var utf16Stream = new ParserTests.TrickleStream(utf16);
            Assert.Equal(expected, YamlSerializer.Serialize(YamlSerializer.Deserialize<Dictionary<string, object>>(utf16Stream)));
            using var reader = new StreamReader(new MemoryStream(utf8), Encoding.UTF8);
            Assert.Equal(expected, YamlSerializer.Serialize(YamlSerializer.Deserialize<Dictionary<string, object>>(reader)));
            Assert.Equal(expected, YamlSerializer.Serialize(YamlSerializer.Deserialize<Dictionary<string, object>>(new StringReader(yaml))));
            Assert.Equal(expected, YamlSerializer.Serialize(YamlSerializer.Deserialize<Dictionary<string, object>>(new MemoryStream(utf8))));
        }
    }

    // A stream or a text reader is read with pooled buffers: a small payload does not allocate a block
    [Fact]
    public void Deserialize_SmallPayloadFromStreamOrTextReader_DoesNotAllocateABlock()
    {
        var utf8 = "Name: name\nCount: 42\n"u8.ToArray();
        long Measure(Func<Stream> createStream)
        {
            var allocated = long.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                using var stream = createStream();
                var before = GC.GetAllocatedBytesForCurrentThread();
                Assert.Equal(42, YamlSerializer.Deserialize<Dictionary<string, object>>(stream)!["Count"]);
                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return allocated;
        }

        long MeasureReader()
        {
            var allocated = long.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var reader = new StringReader("Name: name\nCount: 42\n");
                var before = GC.GetAllocatedBytesForCurrentThread();
                Assert.Equal(42, YamlSerializer.Deserialize<Dictionary<string, object>>(reader)!["Count"]);
                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return allocated;
        }

        Assert.True(Measure(() => new MemoryStream(utf8)) < 8192, "A seekable stream allocated a block");
        Assert.True(Measure(() => new ParserTests.TrickleStream(utf8)) < 8192, "A stream read by blocks allocated a block");
        Assert.True(MeasureReader() < 8192, "A text reader allocated a block");
    }

    [Fact]
    public void Deserialize_ConversionErrorBeforeASyntaxError_IsReportedFirstByEveryInput()
    {
        // The tokens are read by batches: an error of the reader must not be reported before the tokens that come before it
        var builder = new StringBuilder("- first_name: a\n  Age: not a number\n");
        for (var i = 0; i < 200; i++)
        {
            builder.Append("- Age: 1\n");
        }

        builder.Append("- [unterminated\n");
        var yaml = builder.ToString();
        var utf8 = Encoding.UTF8.GetBytes(yaml);

        var expected = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<GeneratedPerson>>(yaml));
        Assert.Equal(1, expected.Start.Line);
        Assert.Equal(expected.Message, Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<GeneratedPerson>>(utf8.AsSpan())).Message);
        Assert.Equal(expected.Message, Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<GeneratedPerson>>(new StringReader(yaml))).Message);
        using var stream = new ParserTests.TrickleStream(utf8);
        Assert.Equal(expected.Message, Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<GeneratedPerson>>(stream)).Message);
    }

    // Every overload that reads an input applies its limits, the exact value included
    [Fact]
    public async Task Deserialize_InputLimits()
    {
        const string Yaml = "a: é\nb: !!str c\n";
        await Check(new YamlSerializerOptions { MaxInputLength = 17 }, new YamlSerializerOptions { MaxInputLength = 16 });
        await Check(new YamlSerializerOptions { MaxNodeCount = 5 }, new YamlSerializerOptions { MaxNodeCount = 4 });
        await Check(new YamlSerializerOptions { MaxTagLength = 21 }, new YamlSerializerOptions { MaxTagLength = 20 });

        static async Task Check(YamlSerializerOptions accepted, YamlSerializerOptions rejected)
        {
            var utf8 = Encoding.UTF8.GetBytes(Yaml);
            byte[] utf8WithByteOrderMark = [0xEF, 0xBB, 0xBF, .. utf8];
            byte[] utf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Yaml)];
            Func<YamlSerializerOptions, Dictionary<string, string>?>[] reads =
            [
                options => YamlSerializer.Deserialize<Dictionary<string, string>>(Yaml, options),
                options => YamlSerializer.Deserialize<Dictionary<string, string>>(utf8, options),
                options => YamlSerializer.Deserialize<Dictionary<string, string>>(new StringReader(Yaml), options),
                options => YamlSerializer.Deserialize<Dictionary<string, string>>(new StreamReader(new MemoryStream(utf8)), options),
                options => YamlSerializer.TryDeserialize<Dictionary<string, string>>(Yaml, out var value, options) ? value : throw new YamlException("TryDeserialize"),
            ];
            foreach (var read in reads)
            {
                Assert.Equal("é", read(accepted)!["a"]);
                Assert.Throws<YamlException>(() => read(rejected));
            }

            foreach (var bytes in (byte[][])[utf8, utf8WithByteOrderMark, utf16])
            {
                foreach (var createStream in (Func<Stream>[])[() => new MemoryStream(bytes), () => new ParserTests.TrickleStream(bytes)])
                {
                    Assert.Equal("é", YamlSerializer.Deserialize<Dictionary<string, string>>(createStream(), accepted)!["a"]);
                    Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Dictionary<string, string>>(createStream(), rejected));
                    Assert.Equal("é", (await YamlSerializer.DeserializeAsync<Dictionary<string, string>>(createStream(), accepted))!["a"]);
                    await Assert.ThrowsAsync<YamlException>(async () => await YamlSerializer.DeserializeAsync<Dictionary<string, string>>(createStream(), rejected));
                }
            }
        }
    }

    // The first reads can return a part of the byte order mark
    [Fact]
    public async Task Deserialize_InputLimits_IgnoreASplitByteOrderMark()
    {
        var options = new YamlSerializerOptions { MaxInputLength = 1 };
        foreach (var encoding in (Encoding[])[new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32])
        {
            byte[] accepted = [.. encoding.GetPreamble(), .. encoding.GetBytes("1")];
            byte[] rejected = [.. encoding.GetPreamble(), .. encoding.GetBytes("12")];

            using (var stream = new ParserTests.TrickleStream(accepted, readLength: 2))
            {
                Assert.Equal(1, YamlSerializer.Deserialize<int>(stream, options));
            }

            using (var stream = new ParserTests.TrickleStream(accepted, readLength: 2))
            {
                Assert.Equal(1, await YamlSerializer.DeserializeAsync<int>(stream, options));
            }

            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<int>(new ParserTests.TrickleStream(rejected, readLength: 2), options));
            await Assert.ThrowsAsync<YamlException>(async () => await YamlSerializer.DeserializeAsync<int>(new ParserTests.TrickleStream(rejected, readLength: 2), options));
        }

        await Assert.ThrowsAsync<YamlException>(async () => await YamlSerializer.DeserializeAsync<int>(new ParserTests.TrickleStream("12"u8.ToArray()), options));
    }

    [Fact]
    public async Task Deserialize_MaxInputLength_StopsReadingAnEndlessStream()
    {
        var options = new YamlSerializerOptions { MaxInputLength = 100_000 };
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<object>(new EndlessStream(), options));
        await Assert.ThrowsAsync<YamlException>(async () => await YamlSerializer.DeserializeAsync<object>(new EndlessStream(), options));
        Assert.Throws<YamlException>(() => YamlDocument.Parse(new EndlessStream(), new Utf8YamlReaderOptions { MaxInputLength = 100_000 }));
        Assert.Throws<YamlException>(() => Meziantou.Framework.Yaml.Nodes.YamlStream.Load(new StreamReader(new EndlessStream()), options));
    }

    [Fact]
    public void Options_NegativeInputLimits_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new YamlSerializerOptions { MaxInputLength = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new YamlSerializerOptions { MaxNodeCount = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new YamlSerializerOptions { MaxTagLength = -1 });
    }

    [Fact]
    public async Task SerializeAndDeserializeAsync()
    {
        #region YamlSerializer_Async
        using var stream = new MemoryStream();
        await YamlSerializer.SerializeAsync(stream, new Dictionary<string, int> { ["http"] = 80, ["https"] = 443 });

        stream.Position = 0;
        var ports = await YamlSerializer.DeserializeAsync<Dictionary<string, int>>(stream);
        Assert.Equal(443, ports!["https"]);
        #endregion
    }

    [Fact]
    public async Task SerializeAndDeserializeAsync_EveryOverload_GivesTheResultOfTheSynchronousOne()
    {
        var context = new TestYamlSerializerContext();
        var person = new GeneratedPerson { FirstName = "Zoé", Age = 42 };
        var options = new YamlSerializerOptions { PropertyNamingPolicy = YamlNamingPolicy.CamelCase };
        (Action<Stream> Serialize, Func<Stream, Task> SerializeAsync)[] writes =
        [
            (stream => YamlSerializer.Serialize(stream, person, options), stream => YamlSerializer.SerializeAsync(stream, person, options)),
            (stream => YamlSerializer.Serialize(stream, person, context), stream => YamlSerializer.SerializeAsync(stream, person, context)),
            (stream => YamlSerializer.Serialize(stream, person, typeof(GeneratedPerson), options), stream => YamlSerializer.SerializeAsync(stream, person, typeof(GeneratedPerson), options)),
            (stream => YamlSerializer.Serialize(stream, person, typeof(GeneratedPerson), context), stream => YamlSerializer.SerializeAsync(stream, person, typeof(GeneratedPerson), context)),
            (stream => YamlSerializer.Serialize(stream, person, context.GeneratedPerson), stream => YamlSerializer.SerializeAsync(stream, person, context.GeneratedPerson)),
            (stream => YamlSerializer.Serialize(stream, person, (YamlTypeInfo)context.GeneratedPerson), stream => YamlSerializer.SerializeAsync(stream, person, (YamlTypeInfo)context.GeneratedPerson)),
        ];
        foreach (var (serialize, serializeAsync) in writes)
        {
            using var expected = new MemoryStream();
            using var actual = new MemoryStream();
            serialize(expected);
            await serializeAsync(actual);
            Assert.Equal(expected.ToArray(), actual.ToArray());
            Assert.True(actual.CanWrite);
        }

        var utf8 = "first_name: Zoé\nAge: 42\n"u8.ToArray();
        Func<Stream, Task<object?>>[] reads =
        [
            async stream => await YamlSerializer.DeserializeAsync<GeneratedPerson>(stream),
            async stream => await YamlSerializer.DeserializeAsync<GeneratedPerson>(stream, context),
            async stream => await YamlSerializer.DeserializeAsync(stream, typeof(GeneratedPerson)),
            async stream => await YamlSerializer.DeserializeAsync(stream, typeof(GeneratedPerson), context),
            async stream => await YamlSerializer.DeserializeAsync(stream, context.GeneratedPerson),
            async stream => await YamlSerializer.DeserializeAsync(stream, (YamlTypeInfo)context.GeneratedPerson),
        ];
        foreach (var read in reads)
        {
            using var memoryStream = new MemoryStream(utf8);
            using var trickleStream = new ParserTests.TrickleStream(utf8);
            foreach (var stream in (Stream[])[memoryStream, trickleStream])
            {
                var value = Assert.IsType<GeneratedPerson>(await read(stream));
                Assert.Equal(("Zoé", 42), (value.FirstName, value.Age));
                Assert.True(stream.CanRead);
            }
        }
    }

    [Fact]
    public async Task Async_ReadsAndWritesTheStreamAsynchronously()
    {
        using var stream = new AsyncOnlyStream();
        await YamlSerializer.SerializeAsync(stream, new string('x', 100_000));
        stream.Position = 0;
        Assert.Equal(new string('x', 100_000), await YamlSerializer.DeserializeAsync<string>(stream));
    }

    [Fact]
    public async Task Async_CanceledToken_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var stream = new MemoryStream("a: 1\n"u8.ToArray());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await YamlSerializer.DeserializeAsync<object>(stream, cancellationToken: cancellation.Token));
        using var output = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => YamlSerializer.SerializeAsync(output, 1, cancellationToken: cancellation.Token));
        Assert.Equal(0, output.Length);
    }

    // The arguments are validated by the call, not when the task is awaited
    [Fact]
    public void Async_InvalidArguments_ThrowSynchronously()
    {
        Assert.Throws<ArgumentNullException>(() => { _ = YamlSerializer.SerializeAsync(null!, 1); });
        Assert.Throws<ArgumentNullException>(() => { _ = YamlSerializer.SerializeAsync(Stream.Null, 1, inputType: null!); });
        Assert.Throws<ArgumentNullException>(() => { _ = YamlSerializer.DeserializeAsync<int>(null!).AsTask(); });
        Assert.Throws<ArgumentNullException>(() => { _ = YamlSerializer.DeserializeAsync(Stream.Null, returnType: null!).AsTask(); });
    }

    [Fact]
    public async Task DeserializeAsync_InvalidYaml_ReportsTheErrorOfTheSynchronousMethod()
    {
        var utf8 = "a: [1\n"u8.ToArray();
        var expected = Assert.ThrowsAny<YamlException>(() => YamlSerializer.Deserialize<object>(new MemoryStream(utf8)));
        var actual = await Assert.ThrowsAnyAsync<YamlException>(async () => await YamlSerializer.DeserializeAsync<object>(new MemoryStream(utf8)));
        Assert.Equal(expected.Message, actual.Message);
    }

    private sealed class AsyncOnlyStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(Span<byte> buffer) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var length = (int)Math.Min(Math.Min(buffer.Length, 1000), Length - Position);
            GetBuffer().AsMemory((int)Position, length).CopyTo(buffer);
            Position += length;
            return length;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            base.Write(buffer.ToArray(), 0, buffer.Length);
        }
    }

    // A stream of items that never ends, and that fails when it is read much more than the limit of the tests
    private sealed class EndlessStream : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position > 2_000_000)
                throw new InvalidOperationException("The stream is read after the limit");

            for (var i = 0; i < count; i++)
            {
                buffer[offset + i] = "- a\n"u8[(int)(_position++ % 4)];
            }

            return count;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Deserialize_Utf8Bytes()
    {
        #region YamlSerializer_DeserializeUtf8
        // The bytes are parsed as is, without being decoded to a string first
        var ports = YamlSerializer.Deserialize<Dictionary<string, int>>("http: 80\nhttps: 443\n"u8);
        Assert.Equal(443, ports!["https"]);
        #endregion

        Assert.Equal("Bob", YamlSerializer.Deserialize<GeneratedPerson>("first_name: Bob"u8)!.FirstName);

        var context = new TestYamlSerializerContext();
        Assert.Equal(42, YamlSerializer.Deserialize<GeneratedPerson>("Age: 42"u8, context)!.Age);
        Assert.Equal(42, ((GeneratedPerson)YamlSerializer.Deserialize("Age: 42"u8, typeof(GeneratedPerson), context)!).Age);
        Assert.Equal(42, ((GeneratedPerson)YamlSerializer.Deserialize("Age: 42"u8, typeof(GeneratedPerson))!).Age);
        Assert.Equal(42, YamlSerializer.Deserialize("Age: 42"u8, context.GeneratedPerson)!.Age);
        Assert.Equal(42, ((GeneratedPerson)YamlSerializer.Deserialize("Age: 42"u8, (YamlTypeInfo)context.GeneratedPerson)!).Age);
        Assert.Equal([1, 2], YamlSerializer.Deserialize<int[]>("\uFEFF[1, 2]"u8));
        Assert.Equal(0, YamlSerializer.Deserialize<int>(""u8));

        Assert.True(YamlSerializer.TryDeserialize<int[]>("[1]"u8, out var array));
        Assert.Equal([1], array);
        Assert.False(YamlSerializer.TryDeserialize<int[]>("[1"u8, out _));
        Assert.False(YamlSerializer.TryDeserialize<int[]>([(byte)'[', 0xFF, (byte)']'], out _));
        Assert.False(YamlSerializer.TryDeserialize("[1"u8, typeof(int[]), out _));
        Assert.False(YamlSerializer.TryDeserialize<GeneratedPerson>("Age: ["u8, context, out _));
        Assert.False(YamlSerializer.TryDeserialize("Age: ["u8, typeof(GeneratedPerson), context, out _));
    }
}
