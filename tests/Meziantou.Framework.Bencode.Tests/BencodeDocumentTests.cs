using System.Buffers;
using System.IO.Pipelines;
using System.Numerics;

namespace Meziantou.Framework.Bencode.Tests;

public sealed class BencodeDocumentTests
{
    [Fact]
    public async Task ReadmeExample_ParseAndWrite()
    {
        #region BencodeDocument_ParseAndWrite
        var data = "d3:cow3:moo4:spam4:eggse"u8.ToArray();
        var document = BencodeDocument.Parse(data);

        // Parse from a stream, such as File.OpenRead("input.bencode")
        await using var input = new MemoryStream(data);
        var pipeReader = PipeReader.Create(input);
        var streamedDocument = await BencodeDocument.ParseAsync(pipeReader);
        await pipeReader.CompleteAsync();
        Assert.IsType<BencodeDictionary>(streamedDocument.Root);

        var dictionary = (BencodeDictionary)document.Root;
        var cow = (BencodeString)dictionary[new BencodeString("cow"u8.ToArray())];
        Assert.Equal("moo", cow.ToUtf8String());

        var encoded = dictionary.ToUtf8ByteArray();
        Assert.Equal("d3:cow3:moo4:spam4:eggse"u8.ToArray(), encoded);

        // Write to a stream, such as File.Create("output.bencode")
        await using var stream = new MemoryStream();
        await dictionary.WriteToAsync(stream);
        #endregion

        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void ReadmeExample_Writer()
    {
        #region BencodeWriter_Write
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);

        writer.WriteStartDictionary();
        writer.WriteUtf8Key("cow");
        writer.WriteUtf8String("moo");
        writer.WriteEndDictionary();
        writer.Complete();

        var data = buffer.WrittenSpan.ToArray();
        Assert.Equal("d3:cow3:mooe"u8.ToArray(), data);
        #endregion
    }

    [Fact]
    public void Documentation_ReadValues()
    {
        #region BencodeDocument_ReadValues
        var document = BencodeDocument.Parse("d4:name5:Alice3:agei30e4:tagsl3:dev3:opsee"u8);
        var root = (BencodeDictionary)document.Root;

        var name = (BencodeString)root[new BencodeString("name"u8.ToArray())];
        Assert.Equal("Alice", name.ToUtf8String());

        Assert.True(root.TryGetValue(new BencodeString("age"u8.ToArray()), out var age));
        Assert.Equal(30, ((BencodeInteger)age).Value);

        var tags = (BencodeList)root[new BencodeString("tags"u8.ToArray())];
        Assert.Equal(["dev", "ops"], tags.Cast<BencodeString>().Select(tag => tag.ToUtf8String()));

        // The entries keep the order of the data
        Assert.Equal(["string Alice", "integer 30", "list of 2"], root.Values.Select(Describe));

        static string Describe(BencodeValue value) => value switch
        {
            BencodeInteger integer => $"integer {integer.Value}",
            BencodeString text => $"string {text}",
            BencodeList list => $"list of {list.Count}",
            BencodeDictionary dictionary => $"dictionary of {dictionary.Count}",
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
        #endregion
    }

    [Fact]
    public void Documentation_BuildValues()
    {
        #region BencodeValue_Build
        var dictionary = new BencodeDictionary
        {
            { new BencodeString("zebra"u8.ToArray()), new BencodeInteger(1) },
            { new BencodeString("apple"u8.ToArray()), new BencodeList([new BencodeString("x"u8.ToArray()), new BencodeInteger(-2)]) },
        };

        // By default, the keys are sorted by their bytes (canonical bencode)
        Assert.Equal("d5:applel1:xi-2ee5:zebrai1ee"u8.ToArray(), dictionary.ToUtf8ByteArray());

        // canonical: false keeps the insertion order
        Assert.Equal("d5:zebrai1e5:applel1:xi-2eee"u8.ToArray(), dictionary.ToUtf8ByteArray(canonical: false));
        #endregion
    }

    [Fact]
    public void Documentation_BinaryStrings()
    {
        #region BencodeString_BinaryData
        var value = new BencodeString(new byte[] { 0xFF, 0x00, 0x10 });

        // The bytes are always available
        Assert.Equal([0xFF, 0x00, 0x10], value.Value.ToArray());

        // ToString is for diagnostics: it shows bytes that are not UTF-8 as hexadecimal
        Assert.Equal("0xFF0010", value.ToString());

        // ToUtf8String throws when the bytes are not valid UTF-8
        Assert.Throws<DecoderFallbackException>(() => value.ToUtf8String());
        #endregion
    }

    [Fact]
    public void Documentation_InvalidData()
    {
        #region BencodeDocument_InvalidData
        Assert.Throws<FormatException>(() => BencodeDocument.Parse("d3:cow3:moo"u8));   // unterminated dictionary
        Assert.Throws<FormatException>(() => BencodeDocument.Parse("i03e"u8));          // leading zero
        Assert.Throws<FormatException>(() => BencodeDocument.Parse("i1ei2e"u8));        // two root values
        Assert.Throws<FormatException>(() => BencodeDocument.Parse("d1:ai1e1:ai2ee"u8)); // duplicate key
        #endregion
    }

    [Fact]
    public void Parse_Dictionary()
    {
        var data = Encoding.ASCII.GetBytes("d3:cow3:moo4:spam4:eggse");

        var document = BencodeDocument.Parse(data);

        var dictionary = Assert.IsType<BencodeDictionary>(document.Root);
        Assert.Equal("moo", Assert.IsType<BencodeString>(dictionary[Utf8Key("cow")]).ToUtf8String());
        Assert.Equal("eggs", Assert.IsType<BencodeString>(dictionary[Utf8Key("spam")]).ToUtf8String());
    }

    [Fact]
    public void Parse_Dictionary_WithNonUtf8Key()
    {
        var data = new byte[] { (byte)'d', (byte)'1', (byte)':', 0xFF, (byte)'3', (byte)':', (byte)'a', (byte)'b', (byte)'c', (byte)'e' };

        var document = BencodeDocument.Parse(data);

        var dictionary = Assert.IsType<BencodeDictionary>(document.Root);
        Assert.True(dictionary.TryGetValue(new BencodeString(new byte[] { 0xFF }), out var value));
        Assert.Equal("abc", Assert.IsType<BencodeString>(value).ToUtf8String());
    }

    [Fact]
    public async Task ParseAsync_FromStream()
    {
        await using var stream = new MemoryStream(Encoding.ASCII.GetBytes("li1e3:abce"));

        var document = await BencodeDocument.ParseAsync(stream);

        var list = Assert.IsType<BencodeList>(document.Root);
        Assert.Equal(2, list.Count);
        Assert.Equal(1, Assert.IsType<BencodeInteger>(list[0]).Value);
        Assert.Equal("abc", Assert.IsType<BencodeString>(list[1]).ToUtf8String());
    }

    [Fact]
    public async Task ParseAsync_FromPipeReader()
    {
        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader).AsTask();

        await pipe.Writer.WriteAsync("li1e3:a"u8.ToArray());
        await pipe.Writer.WriteAsync("bce"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        var document = await parseTask;

        var list = Assert.IsType<BencodeList>(document.Root);
        Assert.Equal(2, list.Count);
        Assert.Equal(1, Assert.IsType<BencodeInteger>(list[0]).Value);
        Assert.Equal("abc", Assert.IsType<BencodeString>(list[1]).ToUtf8String());

        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_FromPipeReader_WithTrailingData_Throws()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("i1ee"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        await Assert.ThrowsAsync<FormatException>(() => BencodeDocument.ParseAsync(pipe.Reader).AsTask());

        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task WriteToAsync_Stream()
    {
        var document = BencodeDocument.Parse(Encoding.ASCII.GetBytes("d1:ai1ee"));

        await using var stream = new MemoryStream();
        await document.WriteToAsync(stream);
        var content = Encoding.ASCII.GetString(stream.ToArray());

        Assert.Equal("d1:ai1ee", content);
    }

    [Fact]
    public void ToArray_CanonicalDictionaryOrdering()
    {
        var value = new BencodeDictionary
        {
            { Utf8Key("b"), new BencodeInteger(1) },
            { Utf8Key("a"), new BencodeInteger(2) },
        };

        var document = new BencodeDocument(value);
        var content = Encoding.ASCII.GetString(document.ToArray());

        Assert.Equal("d1:ai2e1:bi1ee", content);
    }

    [Fact]
    public void ReadmeSample_ParseThenEncodeADictionary()
    {
        var data = "d3:cow3:moo4:spam4:eggse"u8.ToArray();
        var document = BencodeDocument.Parse(data);

        var dictionary = (BencodeDictionary)document.Root;
        var cow = (BencodeString)dictionary[new BencodeString("cow"u8.ToArray())];
        Assert.Equal("moo", cow.ToUtf8String());

        var encoded = dictionary.ToUtf8ByteArray();
        Assert.Equal("d3:cow3:moo4:spam4:eggse", Encoding.ASCII.GetString(encoded));
    }

    [Fact]
    public void BencodeValueToArray_CanonicalFalse_PreservesInsertionOrder()
    {
        BencodeValue value = new BencodeDictionary
        {
            { Utf8Key("b"), new BencodeInteger(1) },
            { Utf8Key("a"), new BencodeInteger(2) },
        };

        var content = Encoding.ASCII.GetString(value.ToUtf8ByteArray(canonical: false));

        Assert.Equal("d1:bi1e1:ai2ee", content);
    }

    [Fact]
    public async Task BencodeValueWriteToAsync_Stream()
    {
        BencodeValue value = new BencodeList([new BencodeInteger(1), new BencodeString("abc"u8.ToArray())]);

        await using var stream = new MemoryStream();
        await value.WriteToAsync(stream);

        Assert.Equal("li1e3:abce", Encoding.ASCII.GetString(stream.ToArray()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(16 * 1024 - 1)]
    [InlineData(16 * 1024)]
    [InlineData(64 * 1024)]
    [InlineData(64 * 1024 + 1)]
    [InlineData(300_000)]
    public async Task WriteToAsync_WritesTheSameBytesAsToUtf8ByteArray(int length)
    {
        var bytes = Enumerable.Range(0, length).Select(index => (byte)(index * 7)).ToArray();
        var text = new BencodeString(bytes);
        var otherKey = new BencodeString((byte[])[.. bytes, 0]);
        BencodeValue[] values =
        [
            text,
            new BencodeList([text, new BencodeInteger(1), text]),
            new BencodeDictionary { { otherKey, text }, { Utf8Key("b"), new BencodeList() }, { text, new BencodeDictionary { { Utf8Key("z"), text }, { Utf8Key("y"), text } } } },
            new BencodeList(Enumerable.Range(0, length / 10).Select(value => new BencodeInteger(value))),
            new CustomValue(writer => writer.WriteString(bytes)),
            new BencodeList([new CustomValue(writer => writer.WriteString(bytes)), text, new CustomValue(WriteList)]),
        ];

        foreach (var value in values)
        {
            foreach (var canonical in new[] { true, false })
            {
                await using var stream = new MemoryStream();
                await value.WriteToAsync(stream, canonical);

                Assert.Equal(value.ToUtf8ByteArray(canonical), stream.ToArray());
                Assert.True(stream.CanWrite);
            }
        }

        void WriteList(BencodeWriter writer)
        {
            writer.WriteStartList();
            writer.WriteString(bytes);
            writer.WriteEndList();
        }
    }

    [Fact]
    public async Task WriteToAsync_StreamThatCompletesAsynchronously()
    {
        var value = new BencodeDictionary
        {
            { Utf8Key("b"), new BencodeString(new byte[200_000]) },
            { Utf8Key("a"), new BencodeList(Enumerable.Range(0, 20_000).Select(value => new BencodeInteger(value))) },
        };
        await using var stream = new CountingStream(isAsynchronous: true);

        await value.WriteToAsync(stream);

        Assert.Equal(value.ToUtf8ByteArray().Length, stream.TotalLength);
        Assert.True(stream.MaxWriteLength <= 64 * 1024);
    }

    [Theory]
    [InlineData("string")]
    [InlineData("list")]
    [InlineData("dictionary")]
    public async Task WriteToAsync_LargeValue_DoesNotAllocateTheWholeOutput(string kind)
    {
        BencodeValue value = kind switch
        {
            "string" => new BencodeString(new byte[8 * 1024 * 1024]),
            "list" => new BencodeList(Enumerable.Repeat(new BencodeString(new byte[1000]), 8000)),
            _ => new BencodeDictionary(Enumerable.Range(0, 1000).Select(key => KeyValuePair.Create(Utf8Key(key.ToString(CultureInfo.InvariantCulture)), (BencodeValue)new BencodeString(new byte[8000])))),
        };

        // Run the code once, so that what it allocates the first time, such as static fields, does not count
        await using (var warmupStream = new CountingStream())
        {
            await value.WriteToAsync(warmupStream);
        }

        await using var stream = new CountingStream();

        // The stream completes synchronously, so the whole operation runs on this thread
        var before = GC.GetAllocatedBytesForCurrentThread();
        var task = value.WriteToAsync(stream);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(task.IsCompletedSuccessfully);
        await task;

        Assert.True(stream.TotalLength >= 8_000_000);
        Assert.True(stream.MaxWriteLength <= 64 * 1024);
        Assert.True(allocated < 1_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public async Task WriteToAsync_DeeplyNestedValue_DoesNotOverflowTheStack()
    {
        const int Depth = 100_000;
        BencodeValue value = new BencodeInteger(1);
        for (var i = 0; i < Depth; i++)
        {
            value = new BencodeList([value]);
        }

        await using var stream = new MemoryStream();
        await value.WriteToAsync(stream);

        Assert.Equal(new string('l', Depth) + "i1e" + new string('e', Depth), Encoding.ASCII.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task WriteToAsync_CanceledToken_WritesNothing()
    {
        await using var stream = new CountingStream();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await new BencodeInteger(1).WriteToAsync(stream, cancellationToken: new CancellationToken(canceled: true)));

        Assert.Equal(0, stream.TotalLength);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteToAsync_CanceledWhileWriting_Stops(bool isString)
    {
        BencodeValue value = isString ? new BencodeString(new byte[1_000_000]) : new BencodeList(Enumerable.Repeat(new BencodeString(new byte[1000]), 1000));
        using var cancellationTokenSource = new CancellationTokenSource();
        await using var stream = new CountingStream { OnWrite = cancellationTokenSource.Cancel };

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await value.WriteToAsync(stream, cancellationToken: cancellationTokenSource.Token));

        Assert.True(stream.TotalLength is > 0 and < 100_000);
    }

    [Fact]
    public async Task WriteToAsync_ValueModifiedWhileWriting_Throws()
    {
        var value = new BencodeList(Enumerable.Repeat(new BencodeString(new byte[1000]), 1000));
        await using var stream = new CountingStream { OnWrite = () => value.Add(new BencodeInteger(1)) };

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await value.WriteToAsync(stream));
    }

    [Fact]
    public async Task WriteToAsync_CustomValueThatDoesNotWriteAValue_Throws()
    {
        BencodeValue[] values =
        [
            new CustomValue(_ => { }),
            new CustomValue(writer => writer.WriteStartList()),
            new BencodeDictionary { { Utf8Key("a"), new CustomValue(_ => { }) } },
        ];

        foreach (var value in values)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await value.WriteToAsync(Stream.Null));
        }
    }

    private sealed class CustomValue(Action<BencodeWriter> write) : BencodeValue
    {
        public override BencodeValueKind Kind => BencodeValueKind.String;

        public override void WriteTo(BencodeWriter writer, bool canonical) => write(writer);
    }

    [Fact]
    public void Parse_DeeplyNestedLists_ThrowsInsteadOfOverflowingTheStack()
    {
        var data = new byte[200_000];
        Array.Fill(data, (byte)'l');

        var exception = Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
        Assert.Contains("nested too deeply", exception.Message);
    }

    [Fact]
    public async Task ParseAsync_DeeplyNestedLists_ThrowsInsteadOfOverflowingTheStack()
    {
        var data = new byte[200_000];
        Array.Fill(data, (byte)'l');

        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader).AsTask();
        await pipe.Writer.WriteAsync(data);
        await pipe.Writer.CompleteAsync();

        var exception = await Assert.ThrowsAsync<FormatException>(() => parseTask);
        Assert.Contains("nested too deeply", exception.Message);
    }

    [Fact]
    public async Task ParseAsync_DeclaredStringLengthIsNotAllocatedBeforeTheDataArrives()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("2000000000:"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        // Every byte is already buffered, so the parse runs synchronously on this thread and the counter is reliable.
        var before = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            await BencodeDocument.ParseAsync(pipe.Reader);
            Assert.Fail("Expected a FormatException.");
        }
        catch (FormatException)
        {
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1024 * 1024, $"An 11-byte document allocated {allocated} bytes.");

        await pipe.Reader.CompleteAsync();
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void Parse_NestingDepthBoundary(int depth, bool expectedSuccess)
    {
        var data = Encoding.ASCII.GetBytes(new string('l', depth) + new string('e', depth));

        if (expectedSuccess)
        {
            Assert.IsType<BencodeList>(BencodeDocument.Parse(data).Root);
        }
        else
        {
            Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
        }
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public async Task ParseAsync_NestingDepthBoundary(int depth, bool expectedSuccess)
    {
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("d1:a", depth)) + "1:b" + new string('e', depth));

        await using var stream = new MemoryStream(data);
        if (expectedSuccess)
        {
            Assert.IsType<BencodeDictionary>((await BencodeDocument.ParseAsync(stream)).Root);
        }
        else
        {
            await Assert.ThrowsAsync<FormatException>(async () => await BencodeDocument.ParseAsync(stream));
        }
    }

    [Fact]
    public async Task ParseAsync_CancelPendingRead_StopsTheParse()
    {
        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader).AsTask();
        await pipe.Writer.WriteAsync("l"u8.ToArray());

        pipe.Reader.CancelPendingRead();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parseTask.WaitAsync(TimeSpan.FromSeconds(30)));

        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_UnterminatedIntegerDigits_AreRejectedInsteadOfBuffered()
    {
        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader).AsTask();

        // More digits than the maximum supported, so the decoder cannot be waiting for the terminator
        var digits = new byte[5000];
        Array.Fill(digits, (byte)'1');
        await pipe.Writer.WriteAsync("i"u8.ToArray());
        await pipe.Writer.WriteAsync(digits);

        await Assert.ThrowsAsync<FormatException>(() => parseTask.WaitAsync(TimeSpan.FromSeconds(30)));

        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_CancellationToken_StopsTheParse()
    {
        using var cts = new CancellationTokenSource();
        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader, cts.Token).AsTask();
        await pipe.Writer.WriteAsync("l"u8.ToArray());

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parseTask.WaitAsync(TimeSpan.FromSeconds(30)));

        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_UnterminatedStringLengthDigits_AreRejectedInsteadOfBuffered()
    {
        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader).AsTask();

        // More digits than the maximum supported, so the decoder cannot be waiting for the terminator
        var digits = new byte[5000];
        Array.Fill(digits, (byte)'1');
        await pipe.Writer.WriteAsync(digits);

        await Assert.ThrowsAsync<FormatException>(() => parseTask.WaitAsync(TimeSpan.FromSeconds(30)));

        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_StringSpanningMultipleReads_IsReadCompletely()
    {
        var payload = new byte[300_000];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i % 256);
        }

        var pipe = new Pipe();
        var parseTask = BencodeDocument.ParseAsync(pipe.Reader).AsTask();

        await pipe.Writer.WriteAsync(Encoding.ASCII.GetBytes(payload.Length + ":"));
        for (var offset = 0; offset < payload.Length; offset += 10_000)
        {
            await pipe.Writer.WriteAsync(payload.AsMemory(offset, Math.Min(10_000, payload.Length - offset)));
        }

        await pipe.Writer.CompleteAsync();

        var value = Assert.IsType<BencodeString>((await parseTask).Root);
        Assert.True(value.Value.Span.SequenceEqual(payload));

        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_TruncatedStringData_Throws()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("10:abc"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        await Assert.ThrowsAsync<FormatException>(async () => await BencodeDocument.ParseAsync(pipe.Reader));

        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task ParseAsync_EmptyString_IsSupported()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("0:"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        var value = Assert.IsType<BencodeString>((await BencodeDocument.ParseAsync(pipe.Reader)).Root);
        Assert.True(value.Value.IsEmpty);

        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public void Parse_InvalidData_Throws()
    {
        var data = Encoding.ASCII.GetBytes("i-0e");

        Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
    }

    [Fact]
    public void BencodeInteger_ImplementsValueEqualityAndToString()
    {
        var left = new BencodeInteger(42);
        var equal = new BencodeInteger(42);
        var different = new BencodeInteger(-1);

#pragma warning disable MFAS0033, MFAS0034 // Preserve the Equals overload validation
        Assert.True(left.Equals(equal));
        Assert.True(left.Equals((object)equal));
        Assert.False(left.Equals(different));
#pragma warning restore MFAS0033, MFAS0034
        Assert.Equal(left.GetHashCode(), equal.GetHashCode());
        Assert.Equal("42", left.ToString());
        Assert.Equal("-1", different.ToString());
    }

    [Fact]
    public void BencodeString_ToString_ValidUtf8_ReturnsTheText()
    {
        var value = new BencodeString("caf\u00e9"u8.ToArray());

        Assert.Equal("caf\u00e9", value.ToString());
    }

    [Fact]
    public void BencodeString_ToString_NonUtf8_ReturnsHexadecimalInsteadOfThrowing()
    {
        var value = new BencodeString(new byte[] { 0xFF, 0x00, 0x9A });

        Assert.Equal("0xFF009A", value.ToString());
    }

    [Fact]
    public void BencodeString_ToString_LongBinaryValue_IsTruncated()
    {
        var bytes = new byte[100];
        Array.Fill(bytes, (byte)0xFF);

        var text = new BencodeString(bytes).ToString();

        Assert.Equal("0x" + new string('F', 64) + "... (100 bytes)", text);
    }

    [Fact]
    public void BencodeString_ToUtf8String_NonUtf8_StillThrows()
    {
        var value = new BencodeString(new byte[] { 0xFF });

        Assert.Throws<DecoderFallbackException>(() => value.ToUtf8String());
    }

    [Fact]
    public void BencodeString_ToString_ParsedBinaryValue_DoesNotThrow()
    {
        var data = new List<byte>("d6:pieces20:"u8.ToArray());
        data.AddRange([0x00, 0x01, 0x02, 0xFF, 0xFE]);
        data.AddRange("0123456789abcde"u8.ToArray());
        data.Add((byte)'e');

        var dictionary = Assert.IsType<BencodeDictionary>(BencodeDocument.Parse(data.ToArray()).Root);
        var pieces = dictionary[new BencodeString("pieces"u8.ToArray())];

        Assert.Equal("0x000102FFFE303132333435363738396162636465", pieces.ToString());
    }

    [Fact]
    public void BencodeDictionary_TryGetValue_MissingKey_ReportsNoValue()
    {
        var dictionary = new BencodeDictionary
        {
            { Utf8Key("a"), new BencodeInteger(1) },
        };

        Assert.False(dictionary.TryGetValue(Utf8Key("b"), out var missing));
        Assert.Null(missing);

        Assert.True(dictionary.TryGetValue(Utf8Key("a"), out var found));
        Assert.Equal(BencodeValueKind.Integer, found.Kind);
    }

    [Fact]
    public void BencodeWriter_WriteDictionary()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);

        writer.WriteStartDictionary();
        writer.WriteUtf8Key("cow");
        writer.WriteUtf8String("moo");
        writer.WriteUtf8Key("spam");
        writer.WriteStartList();
        writer.WriteInteger(1);
        writer.WriteUtf8String("abc");
        writer.WriteEndList();
        writer.WriteEndDictionary();
        writer.Complete();

        Assert.Equal("d3:cow3:moo4:spamli1e3:abcee", Encoding.ASCII.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void BencodeDictionary_DuplicateBinaryKey_Throws()
    {
        var dictionary = new BencodeDictionary();
        dictionary.Add(new BencodeString(new byte[] { 0xFF }), new BencodeInteger(1));

        var exception = Assert.Throws<ArgumentException>(() => dictionary.Add(new BencodeString(new byte[] { 0xFF }), new BencodeInteger(2)));
        Assert.Equal("key", exception.ParamName);
        Assert.Equal(1, dictionary.Count);
        Assert.Equal(new BencodeInteger(1), dictionary[new BencodeString(new byte[] { 0xFF })]);
    }

    [Fact]
    public void BencodeDictionary_Add_CopiesTheKey()
    {
        var keyBytes = "key"u8.ToArray();
        var dictionary = new BencodeDictionary();
        dictionary.Add(new BencodeString(keyBytes), new BencodeInteger(1));

        keyBytes[0] = (byte)'K';

        Assert.Contains(new BencodeString("key"u8.ToArray()), dictionary);
        Assert.DoesNotContain(new BencodeString(keyBytes), dictionary);
        Assert.Equal("key"u8.ToArray(), dictionary.Keys.Single().Value.ToArray());
    }

    [Fact]
    public void BencodeDictionary_Add_KeyIsASliceOfALargerBuffer_KeepsOnlyTheKeyBytes()
    {
        var buffer = "1234key5678"u8.ToArray();
        var dictionary = new BencodeDictionary();
        dictionary.Add(new BencodeString(buffer.AsMemory(4, 3)), new BencodeInteger(1));

        buffer.AsSpan().Fill((byte)'x');

        Assert.Equal("key"u8.ToArray(), dictionary.Keys.Single().Value.ToArray());
        Assert.Contains(new BencodeString("key"u8.ToArray()), dictionary);
    }

    [Theory]
    [InlineData("d1:ai1e1:ai2ee")]
    [InlineData("d1:ai1e1:bi2e1:ai3ee")]
    [InlineData("d0:i1e0:i2ee")]
    [InlineData("d1:ai1e1:xd1:ai1e1:ai2eee")]
    [InlineData("ld1:ai1e1:ai2eee")]
    [InlineData("d1:xd1:ai1e1:ai2eee")]
    public async Task Parse_DuplicateKey_ThrowsFormatException(string text)
    {
        var data = Encoding.ASCII.GetBytes(text);

        var exception = Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
        Assert.Equal("Duplicate bencode dictionary key.", exception.Message);
        var innerException = Assert.IsType<ArgumentException>(exception.InnerException);
        Assert.Equal("key", innerException.ParamName);

        await using var reader = new BencodeReader(new MemoryStream(data));
        await reader.ReadAsync();
        var readerException = await Assert.ThrowsAsync<FormatException>(async () => await reader.ReadValueAsync());
        Assert.Equal("Duplicate bencode dictionary key.", readerException.Message);
        Assert.IsType<ArgumentException>(readerException.InnerException);
    }

    [Fact]
    public void Parse_DictionaryKeys_DoNotReferenceTheInput()
    {
        var data = "d3:keyi1e5:otheri2ee"u8.ToArray();
        var dictionary = (BencodeDictionary)BencodeDocument.Parse(data).Root;

        data.AsSpan().Fill((byte)'x');

        Assert.Equal(["key", "other"], dictionary.Keys.Select(key => key.ToUtf8String()));
        Assert.Equal(new BencodeInteger(1), dictionary[new BencodeString("key"u8.ToArray())]);
        Assert.Equal(new BencodeInteger(2), dictionary[new BencodeString("other"u8.ToArray())]);
    }

    [Fact]
    public async Task ReadValueAsync_DictionaryKeys_AreIndependentOfEachOther()
    {
        await using var reader = new BencodeReader(new MemoryStream("d3:keyi1e5:otherd3:keyi2eee"u8.ToArray()));
        await reader.ReadAsync();
        var dictionary = (BencodeDictionary)await reader.ReadValueAsync();

        Assert.Equal(["key", "other"], dictionary.Keys.Select(key => key.ToUtf8String()));
        Assert.Equal(new BencodeInteger(1), dictionary[new BencodeString("key"u8.ToArray())]);
        var nested = (BencodeDictionary)dictionary[new BencodeString("other"u8.ToArray())];
        Assert.Equal(new BencodeInteger(2), nested[new BencodeString("key"u8.ToArray())]);
    }

    [Theory]
    [InlineData("2147483648:a", "Invalid bencode string length.")]
    [InlineData("4294967296:a", "Invalid bencode string length.")]
    [InlineData("99999999999999999999:a", "Invalid bencode string length.")]
    [InlineData("d2147483648:ai1ee", "Invalid bencode string length.")]
    [InlineData("2147483647:a", "Unexpected end of bencode string data.")]
    [InlineData("02:ab", "Bencode string length cannot have leading zeroes.")]
    [InlineData("2a:ab", "Invalid bencode string length format.")]
    public async Task Parse_StringLengthOutOfRange_ThrowsFormatException(string text, string message)
    {
        var data = Encoding.ASCII.GetBytes(text);

        var exception = Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
        Assert.Equal(message, exception.Message);

        await using var stream = new MemoryStream(data);
        await Assert.ThrowsAsync<FormatException>(async () => await BencodeDocument.ParseAsync(stream));
    }

    [Theory]
    [InlineData("0:", "")]
    [InlineData("1:a", "a")]
    [InlineData("10:0123456789", "0123456789")]
    public void Parse_StringLength(string text, string expected)
    {
        var value = Assert.IsType<BencodeString>(BencodeDocument.Parse(Encoding.ASCII.GetBytes(text)).Root);
        Assert.Equal(expected, value.ToUtf8String());
    }

    [Fact]
    public void BencodeWriter_WriteDictionary_UsingSpanKeysAndValues()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);

        writer.WriteStartDictionary();
        writer.WriteKey("cow"u8);
        writer.WriteString("moo"u8);
        writer.WriteKey("spam"u8);
        writer.WriteStartList();
        writer.WriteInteger(1);
        writer.WriteString("abc"u8);
        writer.WriteEndList();
        writer.WriteEndDictionary();
        writer.Complete();

        Assert.Equal("d3:cow3:moo4:spamli1e3:abcee", Encoding.ASCII.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void BencodeWriter_WriteValueInDictionaryWithoutKey_Throws()
    {
        var writer = new BencodeWriter(new ArrayBufferWriter<byte>());
        writer.WriteStartDictionary();

        Assert.Throws<InvalidOperationException>(() => writer.WriteInteger(1));
    }

    [Fact]
    public void BencodeWriter_WriteEndDictionaryWhileExpectingValue_Throws()
    {
        var writer = new BencodeWriter(new ArrayBufferWriter<byte>());
        writer.WriteStartDictionary();
        writer.WriteUtf8Key("a");

        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDictionary());
    }

    [Fact]
    public void BencodeWriter_WriteEndDictionaryWhileExpectingValue_LeavesTheDictionaryOpen()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);
        writer.WriteStartDictionary();
        writer.WriteUtf8Key("a");

        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDictionary());

        writer.WriteInteger(1);
        writer.WriteEndDictionary();
        writer.Complete();

        Assert.Equal("d1:ai1ee", Encoding.ASCII.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void BencodeWriter_WriteEndListWhileInsideADictionary_LeavesTheDictionaryOpen()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);
        writer.WriteStartDictionary();
        writer.WriteUtf8Key("a");
        writer.WriteInteger(1);

        Assert.Throws<InvalidOperationException>(() => writer.WriteEndList());

        writer.WriteEndDictionary();
        writer.Complete();

        Assert.Equal("d1:ai1ee", Encoding.ASCII.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void BencodeWriter_WriteEndDictionaryWithoutAnOpenContainer_Throws()
    {
        var writer = new BencodeWriter(new ArrayBufferWriter<byte>());

        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDictionary());
    }

    [Fact]
    public void BencodeWriter_WriteMultipleRootValues_Throws()
    {
        var writer = new BencodeWriter(new ArrayBufferWriter<byte>());
        writer.WriteInteger(1);

        Assert.Throws<InvalidOperationException>(() => writer.WriteInteger(2));
    }

    [Fact]
    public void BencodeWriter_CompleteWithOpenContainer_Throws()
    {
        var writer = new BencodeWriter(new ArrayBufferWriter<byte>());
        writer.WriteStartList();
        writer.WriteInteger(1);

        Assert.Throws<InvalidOperationException>(() => writer.Complete());
    }

    [Fact]
    public async Task Documentation_ReadTokens()
    {
        #region BencodeReader_ReadTokens
        var data = "d4:name5:Alice6:scoresli10ei20eee"u8.ToArray();

        // Read from a stream, such as File.OpenRead("input.bencode")
        await using var stream = new MemoryStream(data);
        await using var reader = new BencodeReader(stream);

        var tokens = new List<string>();
        while (await reader.ReadAsync())
        {
            tokens.Add(reader.TokenType switch
            {
                BencodeTokenType.Key => "key " + reader.GetUtf8String(),
                BencodeTokenType.String => "string " + reader.GetUtf8String(),
                BencodeTokenType.Integer => "integer " + reader.GetInt64(),
                _ => reader.TokenType.ToString(),
            });
        }

        Assert.Equal(["StartDictionary", "key name", "string Alice", "key scores", "StartList", "integer 10", "integer 20", "EndList", "EndDictionary"], tokens);
        #endregion
    }

    [Fact]
    public async Task Documentation_ReadSelectedValues()
    {
        #region BencodeReader_ReadValue
        var data = "d5:large12:skipped data4:metad7:versioni2eee"u8.ToArray();

        await using var stream = new MemoryStream(data);
        await using var reader = new BencodeReader(stream);

        BencodeValue? meta = null;
        await reader.ReadAsync(); // StartDictionary
        while (await reader.ReadAsync() && reader.TokenType is BencodeTokenType.Key)
        {
            var key = reader.GetUtf8String();
            await reader.ReadAsync(); // The first token of the value
            if (key is "meta")
            {
                // Read the whole value as a BencodeValue
                meta = await reader.ReadValueAsync();
            }
            else
            {
                // Skip the content of a list or a dictionary; a string or an integer is already read
                await reader.SkipAsync();
            }
        }

        var version = (BencodeInteger)((BencodeDictionary)meta!)[new BencodeString("version"u8.ToArray())];
        Assert.Equal(2, version.Value);
        #endregion
    }

    [Fact]
    public void Documentation_LargeIntegers()
    {
        #region BencodeInteger_BigInteger
        var document = BencodeDocument.Parse("li42ei123456789012345678901234567890ee"u8);
        var list = (BencodeList)document.Root;

        var small = (BencodeInteger)list[0];
        Assert.True(small.IsInt64);
        Assert.Equal(42, small.Value);

        // An integer that does not fit in a long
        var large = (BencodeInteger)list[1];
        Assert.False(large.IsInt64);
        Assert.Equal(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture), large.BigIntegerValue);
        Assert.False(large.TryGetInt64(out _));

        // Write a large integer
        Assert.Equal("i-98765432109876543210e"u8.ToArray(), new BencodeInteger(BigInteger.Parse("-98765432109876543210", CultureInfo.InvariantCulture)).ToUtf8ByteArray());
        #endregion
    }

    [Theory]
    [InlineData("i9223372036854775807e", true)]
    [InlineData("i-9223372036854775808e", true)]
    [InlineData("i9223372036854775808e", false)]
    [InlineData("i-9223372036854775809e", false)]
    [InlineData("i99999999999999999999999999999e", false)]
    public async Task Parse_IntegerOutsideInt64_IsABigInteger(string text, bool isInt64)
    {
        var data = Encoding.ASCII.GetBytes(text);
        var expected = BigInteger.Parse(text[1..^1], CultureInfo.InvariantCulture);

        var integer = (BencodeInteger)BencodeDocument.Parse(data).Root;
        Assert.Equal(isInt64, integer.IsInt64);
        Assert.Equal(expected, integer.BigIntegerValue);
        Assert.Equal(data, integer.ToUtf8ByteArray());
        Assert.Equal(text[1..^1], integer.ToString());

        await using var stream = new MemoryStream(data);
        var streamed = (BencodeInteger)(await BencodeDocument.ParseAsync(stream)).Root;
        Assert.Equal(integer, streamed);
    }

    [Fact]
    public void BencodeInteger_OutsideInt64_ValueThrows()
    {
        var integer = new BencodeInteger(new BigInteger(long.MaxValue) + 1);

        Assert.Throws<InvalidOperationException>(() => integer.Value);
    }

    [Fact]
    public void BencodeInteger_EqualityDoesNotDependOnTheConstructor()
    {
        var fromLong = new BencodeInteger(42);
        var fromBigInteger = new BencodeInteger(new BigInteger(42));

        Assert.True(fromLong.IsInt64 && fromBigInteger.IsInt64);
        Assert.Equal(fromLong, fromBigInteger);
        Assert.Equal(fromLong.GetHashCode(), fromBigInteger.GetHashCode());
        Assert.Equal(new BencodeInteger(BigInteger.Pow(10, 30)), new BencodeInteger(BigInteger.Pow(10, 30)));
        Assert.NotEqual(new BencodeInteger(BigInteger.Pow(10, 30)), new BencodeInteger(BigInteger.Pow(10, 30) + 1));
    }

    [Theory]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    public async Task Parse_IntegerDigitLimit(int digitCount, bool expectedSuccess)
    {
        foreach (var sign in (string[])["", "-"])
        {
            var data = Encoding.ASCII.GetBytes("i" + sign + new string('9', digitCount) + "e");
            await using var stream = new MemoryStream(data);
            if (expectedSuccess)
            {
                Assert.Equal(data, BencodeDocument.Parse(data).Root.ToUtf8ByteArray());
                Assert.Equal(data, (await BencodeDocument.ParseAsync(stream)).Root.ToUtf8ByteArray());
            }
            else
            {
                Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
                await Assert.ThrowsAsync<FormatException>(async () => await BencodeDocument.ParseAsync(stream));
            }
        }
    }

    [Fact]
    public void BencodeWriter_WriteBigInteger_OverTheDigitLimitOfTheReader()
    {
        var value = BigInteger.Pow(10, 4096);
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);
        writer.WriteInteger(value);
        writer.Complete();

        var data = buffer.WrittenSpan.ToArray();
        Assert.Equal(Encoding.ASCII.GetBytes("i1" + new string('0', 4096) + "e"), data);
        Assert.Equal(data, new BencodeInteger(value).ToUtf8ByteArray());
        Assert.Throws<FormatException>(() => BencodeDocument.Parse(data));
    }

    [Fact]
    public void BencodeWriter_WriteBigInteger()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);
        writer.WriteStartList();
        writer.WriteInteger(BigInteger.Pow(2, 100));
        writer.WriteInteger(BigInteger.MinusOne);
        writer.WriteEndList();
        writer.Complete();

        Assert.Equal("li1267650600228229401496703205376ei-1ee"u8.ToArray(), buffer.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData(long.MinValue, "i-9223372036854775808e")]
    [InlineData(long.MaxValue, "i9223372036854775807e")]
    [InlineData(0, "i0e")]
    [InlineData(-1, "i-1e")]
    public void BencodeWriter_WriteInteger_BufferOfTheRequestedLength(long value, string expected)
    {
        var buffer = new ExactBufferWriter();
        var writer = new BencodeWriter(buffer);
        writer.WriteInteger(value);
        writer.Complete();

        Assert.Equal(expected, buffer.ToString());
    }

    [Fact]
    public void BencodeWriter_WriteDictionary_BufferOfTheRequestedLength()
    {
        var buffer = new ExactBufferWriter();
        var writer = new BencodeWriter(buffer);
        writer.WriteStartDictionary();
        writer.WriteKey("a"u8);
        writer.WriteString("0123456789"u8);
        writer.WriteUtf8Key("");
        writer.WriteUtf8String("");
        writer.WriteUtf8Key("caf\u00E9");
        writer.WriteUtf8String("\u20AC\uD83D\uDE00");
        writer.WriteEndDictionary();
        writer.Complete();

        Assert.Equal("d1:a10:01234567890:0:5:caf\u00E97:\u20AC\uD83D\uDE00e", buffer.ToString());
    }

    [Fact]
    public void BencodeWriter_WriteUtf8_LoneSurrogate_ThrowsAndWritesNothing()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);
        writer.WriteStartDictionary();
        Assert.Throws<EncoderFallbackException>(() => writer.WriteUtf8Key("a\uD800"));
        Assert.Equal("d"u8.ToArray(), buffer.WrittenSpan.ToArray());

        writer.WriteUtf8Key("a");
        Assert.Throws<EncoderFallbackException>(() => writer.WriteUtf8String("\uDC00b"));
        Assert.Equal("d1:a"u8.ToArray(), buffer.WrittenSpan.ToArray());

        // The writer still expects the value
        writer.WriteUtf8String("b");
        writer.WriteEndDictionary();
        writer.Complete();
        Assert.Equal("d1:a1:be"u8.ToArray(), buffer.WrittenSpan.ToArray());
    }

    [Fact]
    public void BencodeWriter_WriteUtf8_InvalidCallWritesNothing()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new BencodeWriter(buffer);
        Assert.Throws<InvalidOperationException>(() => writer.WriteUtf8Key("a"));
        Assert.Equal(0, buffer.WrittenCount);

        writer.WriteStartDictionary();
        Assert.Throws<InvalidOperationException>(() => writer.WriteUtf8String("a"));
        Assert.Throws<InvalidOperationException>(() => writer.WriteInteger(1));
        writer.WriteUtf8Key("a");
        Assert.Throws<InvalidOperationException>(() => writer.WriteUtf8Key("b"));
        writer.WriteUtf8String("c");
        writer.WriteEndDictionary();
        Assert.Throws<InvalidOperationException>(() => writer.WriteUtf8String("d"));
        writer.Complete();

        Assert.Equal("d1:a1:ce"u8.ToArray(), buffer.WrittenSpan.ToArray());
    }

    [Fact]
    public async Task BencodeReader_ReportsDepthAndBytesConsumed()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("ld1:ai1eee"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        var reader = new BencodeReader(pipe.Reader);
        await using (reader)
        {
            var tokens = new List<(BencodeTokenType, int, long)>();
            while (await reader.ReadAsync())
            {
                tokens.Add((reader.TokenType, reader.CurrentDepth, reader.BytesConsumed));
            }

            Assert.Equal(
                [
                    (BencodeTokenType.StartList, 0, 1L),
                    (BencodeTokenType.StartDictionary, 1, 2L),
                    (BencodeTokenType.Key, 2, 5L),
                    (BencodeTokenType.Integer, 2, 8L),
                    (BencodeTokenType.EndDictionary, 1, 9L),
                    (BencodeTokenType.EndList, 0, 10L),
                ],
                tokens);
            Assert.Equal(BencodeTokenType.None, reader.TokenType);
            Assert.False(await reader.ReadAsync());
        }

        // The reader was created from a PipeReader, which it does not complete
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task BencodeReader_TrailingData_Throws()
    {
        await using var reader = new BencodeReader(new MemoryStream("i1ei2e"u8.ToArray()));

        Assert.True(await reader.ReadAsync());
        await Assert.ThrowsAsync<FormatException>(async () => await reader.ReadAsync());
    }

    [Theory]
    [InlineData("di1ei2ee")]
    [InlineData("dlei2ee")]
    [InlineData("d1:ae")]
    [InlineData("l")]
    [InlineData("i1")]
    [InlineData("x")]
    [InlineData("")]
    public async Task BencodeReader_InvalidData_Throws(string text)
    {
        await using var reader = new BencodeReader(new MemoryStream(Encoding.ASCII.GetBytes(text)));

        await Assert.ThrowsAsync<FormatException>(async () =>
        {
            while (await reader.ReadAsync())
            {
            }
        });
    }

    [Fact]
    public async Task BencodeReader_DuplicateKeys_AreReportedByReadValueAsync()
    {
        var data = "d1:ai1e1:ai2ee"u8.ToArray();

        await using (var reader = new BencodeReader(new MemoryStream(data)))
        {
            var keys = 0;
            while (await reader.ReadAsync())
            {
                if (reader.TokenType is BencodeTokenType.Key)
                {
                    keys++;
                }
            }

            Assert.Equal(2, keys);
        }

        await using (var reader = new BencodeReader(new MemoryStream(data)))
        {
            await reader.ReadAsync();
            await Assert.ThrowsAsync<FormatException>(async () => await reader.ReadValueAsync());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BencodeReader_CanceledRead_TheNextReadReturnsTheWholeToken(bool cancelPendingRead)
    {
        // The strings hold bencode, which must not be read as tokens
        var data = "d8:i1e2:abe20:i2ei3ei4ei5e123456784:listli-12e5:i6ei7l0:eee"u8.ToArray();
        string[] expected = ["StartDictionary", "Key i1e2:abe", "String i2ei3ei4ei5e12345678", "Key list", "StartList", "Integer -12", "String i6ei7", "StartList", "String ", "EndList", "EndList", "EndDictionary"];

        // Cancel the read that waits after each byte
        for (var position = 0; position <= data.Length; position++)
        {
            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(data.AsMemory(0, position));
            await using var reader = new BencodeReader(pipe.Reader);
            var tokens = new List<string>();
            while (true)
            {
                using var cancellationTokenSource = new CancellationTokenSource();
                var task = reader.ReadAsync(cancellationTokenSource.Token).AsTask();
                if (!task.IsCompleted)
                {
                    if (cancelPendingRead)
                    {
                        pipe.Reader.CancelPendingRead();
                    }
                    else
                    {
                        await cancellationTokenSource.CancelAsync();
                    }

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(30)));
                    break;
                }

                Assert.True(await task);
                tokens.Add(Describe(reader));
            }

            Assert.Equal(BencodeTokenType.None, reader.TokenType);
            Assert.Throws<InvalidOperationException>(() => reader.GetBytes());

            await pipe.Writer.WriteAsync(data.AsMemory(position));
            await pipe.Writer.CompleteAsync();
            while (await reader.ReadAsync())
            {
                tokens.Add(Describe(reader));
            }

            Assert.Equal(expected, tokens);
            Assert.Equal(data.Length, reader.BytesConsumed);
        }

        static string Describe(BencodeReader reader) => reader.TokenType switch
        {
            BencodeTokenType.Key or BencodeTokenType.String => $"{reader.TokenType} {reader.GetUtf8String()}",
            BencodeTokenType.Integer => $"Integer {reader.GetInt64().ToString(CultureInfo.InvariantCulture)}",
            _ => reader.TokenType.ToString(),
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BencodeReader_CanceledSkipOrReadValue_CannotBeResumed(bool skip)
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("ll1:a5:he"u8.ToArray());
        await using var reader = new BencodeReader(pipe.Reader);
        await reader.ReadAsync();
        await reader.ReadAsync();

        using var cancellationTokenSource = new CancellationTokenSource();
        var task = ReadInnerListAsync(cancellationTokenSource.Token);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(30)));

        // The start of the list is already read, so continuing would return a part of the value, or skip nothing
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadInnerListAsync(CancellationToken.None));

        await pipe.Writer.WriteAsync("lloee"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("hello", reader.GetUtf8String());
        Assert.Equal(2, reader.CurrentDepth);
        Assert.True(await reader.ReadAsync());
        Assert.Equal(BencodeTokenType.EndList, reader.TokenType);
        Assert.True(await reader.ReadAsync());
        Assert.False(await reader.ReadAsync());

        async Task ReadInnerListAsync(CancellationToken cancellationToken)
        {
            if (skip)
            {
                await reader.SkipAsync(cancellationToken);
            }
            else
            {
                await reader.ReadValueAsync(cancellationToken);
            }
        }
    }

    [Theory]
    [InlineData("lxi1ee")]
    [InlineData("l01:i1ee")]
    [InlineData("li01ei1ee")]
    [InlineData("d1:ai1e1:ai2ei3ee")]
    [InlineData("lei1e")]
    public async Task BencodeReader_ReadAfterInvalidData_Throws(string text)
    {
        await using var reader = new BencodeReader(new MemoryStream(Encoding.ASCII.GetBytes(text)));
        await reader.ReadAsync();
        await Assert.ThrowsAsync<FormatException>(async () =>
        {
            await reader.ReadValueAsync();
            await reader.ReadAsync();
        });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.ReadAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.ReadValueAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.SkipAsync());
    }

    [Fact]
    public async Task BencodeReader_GetValueOfTheWrongToken_Throws()
    {
        await using var reader = new BencodeReader(new MemoryStream("li99999999999999999999ee"u8.ToArray()));

        Assert.Throws<InvalidOperationException>(() => reader.GetBytes());
        await reader.ReadAsync();
        Assert.Throws<InvalidOperationException>(() => reader.GetBytes());
        Assert.Throws<InvalidOperationException>(() => reader.GetInt64());
        await reader.ReadAsync();
        Assert.Throws<OverflowException>(() => reader.GetInt64());
        Assert.False(reader.TryGetInt64(out _));
        Assert.Equal(BigInteger.Parse("99999999999999999999", CultureInfo.InvariantCulture), reader.GetBigInteger());
        await reader.ReadAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.ReadValueAsync());
    }

    [Fact]
    public async Task BencodeReader_SkipAsync_SkipsNestedContainers()
    {
        await using var reader = new BencodeReader(new MemoryStream("ll1:ad1:bli1eeeei2ee"u8.ToArray()));

        await reader.ReadAsync(); // l
        await reader.ReadAsync(); // l
        await reader.SkipAsync();
        Assert.Equal(BencodeTokenType.EndList, reader.TokenType);
        Assert.Equal(1, reader.CurrentDepth);

        await reader.ReadAsync();
        Assert.Equal(2, reader.GetInt64());
        await reader.SkipAsync();
        Assert.Equal(BencodeTokenType.Integer, reader.TokenType);
    }

    [Fact]
    public async Task BencodeReader_Dispose_LeavesTheRemainingBytesToThePipeReader()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("i1eXYZ"u8.ToArray());

        var reader = new BencodeReader(pipe.Reader);
        await reader.ReadAsync();
        await reader.DisposeAsync();

        // The remaining bytes are returned without waiting for another write
        var result = await pipe.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("XYZ"u8.ToArray(), result.Buffer.ToArray());
        pipe.Reader.AdvanceTo(result.Buffer.End);

        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task BencodeReader_DisposeAfterInvalidData_ReleasesAWaitingWriter()
    {
        // More than the pause threshold of the pipe, so the write waits for the reader to make room
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        var data = new byte[4096];
        Array.Fill(data, (byte)'x');
        var writeTask = pipe.Writer.WriteAsync(data).AsTask();

        var reader = new BencodeReader(pipe.Reader);
        await Assert.ThrowsAsync<FormatException>(async () => await reader.ReadAsync());
        await reader.DisposeAsync();

        await writeTask.WaitAsync(TimeSpan.FromSeconds(30));
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task BencodeReader_LeaveOpen()
    {
        var stream = new MemoryStream("i1e"u8.ToArray());
        await using (var reader = new BencodeReader(stream, leaveOpen: true))
        {
            await reader.ReadAsync();
        }

        Assert.True(stream.CanRead);

        await using (var reader = new BencodeReader(stream))
        {
        }

        Assert.False(stream.CanRead);
    }

    [Fact]
    public void PublicApi_DoesNotExposeSyncStreamMethods()
    {
        Assert.Null(typeof(BencodeDocument).GetMethod(nameof(BencodeDocument.Parse), [typeof(Stream)]));
        Assert.Null(typeof(BencodeDocument).GetMethod("WriteTo", [typeof(Stream)]));
        Assert.Null(typeof(BencodeValue).GetMethod(nameof(BencodeValueExtensions.ToUtf8ByteArray), [typeof(bool)]));
        Assert.Null(typeof(BencodeValue).GetMethod(nameof(BencodeValueExtensions.WriteToAsync), [typeof(Stream), typeof(bool), typeof(CancellationToken)]));
    }

    private static BencodeString Utf8Key(string value) => new(Encoding.UTF8.GetBytes(value));

    /// <summary>Returns buffers of exactly the requested length (at least 1 byte), so writing more than what was requested fails.</summary>
    private sealed class ExactBufferWriter : IBufferWriter<byte>
    {
        private readonly List<byte> _written = [];
        private byte[] _current = [];

        public void Advance(int count)
        {
            _written.AddRange(_current[..count]);
            _current = [];
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            _current = new byte[Math.Max(1, sizeHint)]; // A hint of 0 requests a non-empty buffer
            return _current;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public byte[] ToArray() => [.. _written];

        public override string ToString() => Encoding.UTF8.GetString(ToArray());
    }
}
