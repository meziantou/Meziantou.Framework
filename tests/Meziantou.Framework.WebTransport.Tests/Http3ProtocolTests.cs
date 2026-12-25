using System.Text;
using Meziantou.Framework.WebTransport.Http3;

namespace Meziantou.Framework.WebTransport.Tests;

public sealed class Http3ProtocolTests
{
    // RFC 9000, Appendix A.1
    [Theory]
    [InlineData("c2197c5eff14e88c", 151288809941952652L)]
    [InlineData("9d7f3e7d", 494878333L)]
    [InlineData("7bbd", 15293L)]
    [InlineData("25", 37L)]
    [InlineData("4025", 37L)]
    public void VariableLengthInteger_Read(string hex, long expected)
    {
        var bytes = Convert.FromHexString(hex);
        Assert.True(VariableLengthInteger.TryRead(bytes, out var value, out var length));
        Assert.Equal(expected, value);
        Assert.Equal(bytes.Length, length);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(63L)]
    [InlineData(64L)]
    [InlineData(16383L)]
    [InlineData(16384L)]
    [InlineData(1073741823L)]
    [InlineData(1073741824L)]
    [InlineData((1L << 62) - 1)]
    public void VariableLengthInteger_RoundTrip(long value)
    {
        var buffer = new byte[8];
        var length = VariableLengthInteger.Write(buffer, value);
        Assert.Equal(VariableLengthInteger.GetEncodedLength(value), length);
        Assert.True(VariableLengthInteger.TryRead(buffer.AsSpan(0, length), out var read, out var readLength));
        Assert.Equal(value, read);
        Assert.Equal(length, readLength);
        Assert.False(VariableLengthInteger.TryRead(buffer.AsSpan(0, length - 1), out _, out _));
    }

    // RFC 7541, Appendix C.4
    [Theory]
    [InlineData("www.example.com", "f1e3c2e5f23a6ba0ab90f4ff")]
    [InlineData("no-cache", "a8eb10649cbf")]
    [InlineData("custom-key", "25a849e95ba97d7f")]
    [InlineData("custom-value", "25a849e95bb8e8b4bf")]
    public void Huffman_RoundTrip(string value, string hex)
    {
        var encoded = new List<byte>();
        Huffman.Encode(Encoding.ASCII.GetBytes(value), encoded);
        Assert.Equal(hex, Convert.ToHexStringLower([.. encoded]));
        Assert.Equal(value, Encoding.ASCII.GetString(Huffman.Decode(Convert.FromHexString(hex))));
    }

    [Fact]
    public async Task FrameReader_ReadAheadInProgressDoesNotDelayTheData()
    {
        var pipe = new System.IO.Pipelines.Pipe();
        var reader = new Http3FrameReader(pipe.Reader.AsStream());
        await pipe.Writer.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, "first"u8));
        var endOfStream = reader.ReadAheadAsync();

        Assert.Equal("first"u8.ToArray(), await ReadFrameAsync());
        Assert.False(endOfStream.IsCompleted);

        await pipe.Writer.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, "second"u8));
        Assert.Equal("second"u8.ToArray(), await ReadFrameAsync());
        await pipe.Writer.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, "third"u8));
        Assert.Equal("third"u8.ToArray(), await ReadFrameAsync());
        Assert.False(await endOfStream);

        async Task<byte[]> ReadFrameAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var header = await reader.ReadFrameHeaderAsync(timeout.Token);
            return await reader.ReadPayloadAsync(header!.Value.Length, 100, timeout.Token);
        }
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(100_000, false)] // More than the buffer: the end of the stream is not reached
    public async Task FrameReader_ReadAheadKeepsTheData(int length, bool endOfStream)
    {
        var payload = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
        using var stream = new MemoryStream([.. Http3FrameReader.EncodeFrame(Http3FrameType.Data, "first"u8), .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, payload)]);
        var reader = new Http3FrameReader(stream);
        var header = await reader.ReadFrameHeaderAsync(CancellationToken.None);
        Assert.Equal("first"u8.ToArray(), await reader.ReadPayloadAsync(header!.Value.Length, 100, CancellationToken.None));

        Assert.Equal(endOfStream, await reader.ReadAheadAsync());

        header = await reader.ReadFrameHeaderAsync(CancellationToken.None);
        Assert.Equal((long)length, header!.Value.Length);
        Assert.Equal(payload, await reader.ReadPayloadAsync(length, length, CancellationToken.None));
        Assert.Null(await reader.ReadFrameHeaderAsync(CancellationToken.None));
    }

    [Fact]
    public void Huffman_AllBytes()
    {
        var value = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var encoded = new List<byte>();
        Huffman.Encode(value, encoded);
        Assert.HasCount(Huffman.GetEncodedLength(value), encoded);
        Assert.Equal(value, Huffman.Decode([.. encoded]));
    }

    [Theory]
    [InlineData("ff")] // 8 bits of padding
    [InlineData("f1e3c2e5f23a6ba0ab90f4fe")] // padding with a 0 bit
    [InlineData("fffffffc")] // EOS (30 bits of ones)
    public void Huffman_Invalid(string hex)
    {
        Assert.Throws<Http3ProtocolException>(() => Huffman.Decode(Convert.FromHexString(hex)));
    }

    // RFC 9204, Appendix B.1
    [Fact]
    public void QPack_DecodeLiteralWithNameReference()
    {
        var fields = QPackDecoder.Decode(Convert.FromHexString("0000510b2f696e6465782e68746d6c"), 1024);
        Assert.Equal([new QPackField(":path", "/index.html")], fields);
    }

    [Fact]
    public void QPack_RoundTrip()
    {
        QPackField[] fields =
        [
            new(":method", "CONNECT"), // exact match in the static table
            new(":protocol", "webtransport"),
            new(":scheme", "https"),
            new(":authority", "example.com:4433"), // name match
            new(":path", "/echo?query=1"),
            new("origin", "https://example.com"),
            new("x-custom", "value with spaces"), // literal name
            new("wt-available-protocols", "\"a\", \"b\""),
            new("empty", ""),
        ];

        var encoded = QPackEncoder.Encode(fields);
        Assert.Equal(0xC0 | 15, encoded[2]); // :method CONNECT is the entry 15 of the static table
        Assert.Equal(fields, QPackDecoder.Decode(encoded, 64 * 1024));
    }

    [Theory]
    [InlineData("0100")] // Required Insert Count 1
    [InlineData("000080")] // Indexed field line, dynamic table
    [InlineData("000010")] // Indexed field line with post-base index
    [InlineData("000040")] // Literal field line with dynamic name reference
    [InlineData("0000ff3f")] // Static index out of range (63 + 63 = 126)
    [InlineData("0000510b2f696e64")] // Truncated value
    [InlineData("0000ffffffffffffffffff7f")] // Static index whose 9th continuation byte overflows a 64-bit integer
    [InlineData("000027ffffffffffffffff7f")] // Literal name length whose 9th continuation byte overflows a 64-bit integer
    public void QPack_Invalid(string hex)
    {
        Assert.Throws<Http3ProtocolException>(() => QPackDecoder.Decode(Convert.FromHexString(hex), 1024));
    }

    [Theory]
    [InlineData("", "value")] // empty name
    [InlineData("X-Custom", "value")] // uppercase
    [InlineData("x custom", "value")] // space in the name
    [InlineData("x:custom", "value")] // ':' in the name
    [InlineData("é", "value")] // not ASCII
    [InlineData(":", "value")] // pseudo-header without a name
    [InlineData(":Path", "/")] // uppercase pseudo-header
    [InlineData("x-custom", "a\r\nx-injected: 1")]
    [InlineData("x-custom", "a\nb")]
    [InlineData("x-custom", "a\0b")]
    [InlineData("x-custom", " value")]
    [InlineData("x-custom", "value\t")]
    public void QPack_EncodeInvalidField(string name, string value)
    {
        Assert.Throws<ArgumentException>(() => QPackEncoder.Encode([new QPackField(name, value)]));
    }

    [Theory]
    [InlineData("x-custom", "value with spaces and \t tabs")]
    [InlineData("!#$%&'*+-.^_`|~09az", "")]
    [InlineData(":status", "200")]
    public void QPack_EncodeValidField(string name, string value)
    {
        var encoded = QPackEncoder.Encode([new QPackField(name, value)]);
        Assert.Equal([new QPackField(name, value)], QPackDecoder.Decode(encoded, 1024));
    }

    [Fact]
    public async Task ReadHeaders_SkipsUnknownFrames()
    {
        var unknownFrame = Http3FrameReader.EncodeFrame(0x21, new byte[100]); // reserved frame type 0x1f * N + 0x21
        var headersFrame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, QPackEncoder.Encode([new QPackField(":status", "200")]));
        var reader = new Http3FrameReader(new MemoryStream([.. unknownFrame, .. unknownFrame, .. headersFrame]));

        var fields = await Http3Connection.ReadHeadersAsync(reader, firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None);
        Assert.Equal([new QPackField(":status", "200")], fields);
    }

    [Theory]
    [InlineData(1, 100_000)] // one large frame
    [InlineData(40_000, 0)] // many empty frames
    public async Task ReadHeaders_TooManyUnknownFrames(int frameCount, int frameLength)
    {
        var unknownFrame = Http3FrameReader.EncodeFrame(0x21, new byte[frameLength]);
        var headersFrame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, QPackEncoder.Encode([new QPackField(":status", "200")]));
        var stream = new MemoryStream();
        for (var i = 0; i < frameCount; i++)
        {
            stream.Write(unknownFrame);
        }

        stream.Write(headersFrame);
        stream.Position = 0;

        var exception = await Assert.ThrowsAsync<Http3ProtocolException>(() => Http3Connection.ReadHeadersAsync(new Http3FrameReader(stream), firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None));
        Assert.Equal(Http3ErrorCode.ExcessiveLoad, exception.ErrorCode);
    }

    [Fact]
    public async Task ReadHeaders_UnknownFramesCountAsEncoded()
    {
        // An empty frame of a reserved type whose type and length use 8 bytes each: 5,000 of them are 80,000 bytes, but
        // only 10,000 bytes in their shortest encoding
        byte[] unknownFrame = [0xC0, 0, 0, 0, 0, 0, 0, 0x21, 0xC0, 0, 0, 0, 0, 0, 0, 0];
        var headersFrame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, QPackEncoder.Encode([new QPackField(":status", "200")]));
        var stream = new MemoryStream();
        for (var i = 0; i < 5_000; i++)
        {
            stream.Write(unknownFrame);
        }

        stream.Write(headersFrame);
        stream.Position = 0;

        var exception = await Assert.ThrowsAsync<Http3ProtocolException>(() => Http3Connection.ReadHeadersAsync(new Http3FrameReader(stream), firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None));
        Assert.Equal(Http3ErrorCode.ExcessiveLoad, exception.ErrorCode);
    }

    [Fact]
    public async Task ReadHeaders_FirstFrameTypeCounts()
    {
        // The caller read the type of the first frame: its length counts toward the limit
        var payload = new byte[Http3Connection.MaxSkippedBytesBeforeHeaders - 1 - 4];
        var frame = Http3FrameReader.EncodeFrame(0x21, payload).AsSpan(1).ToArray(); // without the type (1 byte); the length takes 4 bytes
        var headersFrame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, QPackEncoder.Encode([new QPackField(":status", "200")]));

        var fields = await Http3Connection.ReadHeadersAsync(new Http3FrameReader(new MemoryStream([.. frame, .. headersFrame])), firstFrameType: 0x21, firstFrameTypeLength: 1, CancellationToken.None);
        Assert.Equal([new QPackField(":status", "200")], fields);

        var exception = await Assert.ThrowsAsync<Http3ProtocolException>(() => Http3Connection.ReadHeadersAsync(new Http3FrameReader(new MemoryStream([.. frame, .. headersFrame])), firstFrameType: 0x21, firstFrameTypeLength: 2, CancellationToken.None));
        Assert.Equal(Http3ErrorCode.ExcessiveLoad, exception.ErrorCode);
    }

    [Theory]
    [InlineData("x custom", "value")]
    [InlineData("X-Custom", "value")]
    [InlineData("x-custom", "a\r\nb")]
    [InlineData("x-custom", "a\0b")]
    [InlineData("connection", "close")]
    [InlineData("transfer-encoding", "chunked")]
    [InlineData("te", "gzip")]
    public async Task ReadHeaders_MalformedField(string name, string value)
    {
        // The encoder does not write these fields: the field line is written by hand (literal name, no Huffman encoding)
        var headersFrame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, EncodeRawField(name, value));
        var reader = new Http3FrameReader(new MemoryStream(headersFrame));

        var exception = await Assert.ThrowsAsync<Http3ProtocolException>(() => Http3Connection.ReadHeadersAsync(reader, firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None));
        Assert.Equal(Http3ErrorCode.MessageError, exception.ErrorCode);
    }

    [Theory]
    [InlineData("x-custom", " value with whitespace ")] // the received values are only checked for NUL, CR and LF
    [InlineData("te", "trailers")]
    [InlineData("te", "Trailers")] // the token is case-insensitive
    public async Task ReadHeaders_ValidField(string name, string value)
    {
        var headersFrame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, EncodeRawField(name, value));
        var reader = new Http3FrameReader(new MemoryStream(headersFrame));

        var fields = await Http3Connection.ReadHeadersAsync(reader, firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None);
        Assert.Equal([new QPackField(name, value)], fields);
    }

    // A field section with one literal field line with a literal name (RFC 9204, section 4.5.6), without validation
    internal static byte[] EncodeRawField(string name, string value)
    {
        var result = new List<byte> { 0, 0 };
        var nameBytes = Encoding.Latin1.GetBytes(name);
        var valueBytes = Encoding.Latin1.GetBytes(value);
        QPackEncoder.WritePrefixedInteger(result, 0x20, prefixBits: 3, nameBytes.Length);
        result.AddRange(nameBytes);
        QPackEncoder.WritePrefixedInteger(result, 0, prefixBits: 7, valueBytes.Length);
        result.AddRange(valueBytes);
        return [.. result];
    }

    [Fact]
    public void QPack_FieldSectionTooLarge()
    {
        var encoded = QPackEncoder.Encode([new QPackField("x-large", new string('a', 100))]);
        var exception = Assert.Throws<Http3ProtocolException>(() => QPackDecoder.Decode(encoded, 100));
        Assert.Equal(Http3ErrorCode.ExcessiveLoad, exception.ErrorCode);
    }

    [Theory]
    [InlineData(0u, 0x52E4A40FA8DBL)]
    [InlineData(0x1Du, 0x52E4A40FA8DBL + 0x1D)]
    [InlineData(0x1Eu, 0x52E4A40FA8DBL + 0x1F)]
    [InlineData(uint.MaxValue, 0x52E5AC983162L)]
    public void WebTransportErrorCode_Mapping(uint errorCode, long http3ErrorCode)
    {
        Assert.Equal(http3ErrorCode, Http3ErrorCode.FromWebTransportErrorCode(errorCode));
        Assert.Equal(errorCode, Http3ErrorCode.ToWebTransportErrorCode(http3ErrorCode));
    }

    [Fact]
    public void WebTransportErrorCode_SkipsReservedCodes()
    {
        for (var errorCode = 0u; errorCode < 1000; errorCode++)
        {
            var http3ErrorCode = Http3ErrorCode.FromWebTransportErrorCode(errorCode);
            Assert.NotEqual(0, (http3ErrorCode - 0x21) % 0x1F);
            Assert.Equal(errorCode, Http3ErrorCode.ToWebTransportErrorCode(http3ErrorCode));
        }

        Assert.Null(Http3ErrorCode.ToWebTransportErrorCode(0x52E4A40FA8DBL + 0x1E)); // reserved: 0x1f * N + 0x21
        Assert.Null(Http3ErrorCode.ToWebTransportErrorCode(Http3ErrorCode.NoError));
        Assert.Null(Http3ErrorCode.ToWebTransportErrorCode(0x52E5AC983163L));
    }

    [Fact]
    public void StructuredFieldStrings_RoundTrip()
    {
        var serialized = StructuredFieldStrings.SerializeList(["a", "b c", "quote\"backslash\\"]);
        Assert.Equal("\"a\", \"b c\", \"quote\\\"backslash\\\\\"", serialized);
        Assert.Equal(["a", "b c", "quote\"backslash\\"], StructuredFieldStrings.ParseList(serialized));
        Assert.Equal("proto", StructuredFieldStrings.ParseItem(" \"proto\";param=1 "));

        // A comma or an escaped quote inside a quoted parameter value does not end the member
        Assert.Equal(["echo", "other"], StructuredFieldStrings.ParseList("\"echo\";label=\"a,b\", \"other\""));
        Assert.Equal(["echo", "other"], StructuredFieldStrings.ParseList("\"echo\";label=\"a\\\",b\";x=1, \"other\""));
        Assert.Equal("echo", StructuredFieldStrings.ParseItem("\"echo\";label=\"a,b\""));
        Assert.Null(StructuredFieldStrings.ParseItem("token"));
        Assert.Null(StructuredFieldStrings.ParseList("\"a\","));
        Assert.Empty(StructuredFieldStrings.ParseList("")!);
    }

    [Fact]
    public void Capsule_Close()
    {
        var encoded = Capsule.EncodeClose(42, "bye");
        var capsules = new List<Capsule>();

        // A truncated capsule is not read until it is complete
        Assert.Equal(0, Capsule.ReadCapsules(encoded.AsSpan(0, encoded.Length - 1), capsules, 1024));
        Assert.Equal(encoded.Length, Capsule.ReadCapsules(encoded, capsules, 1024));
        var capsule = Assert.Single(capsules);
        Assert.Equal(Capsule.CloseWebTransportSession, capsule.Type);
        Assert.Equal((42u, "bye"), Capsule.DecodeClose(capsule.Value.Span));

        Assert.Throws<ArgumentException>(() => Capsule.EncodeClose(0, new string('a', 1025)));

        // A malformed capsule is a malformed message (RFC 9297, section 3.3)
        Assert.Equal(Http3ErrorCode.MessageError, Assert.Throws<Http3ProtocolException>(() => Capsule.DecodeClose([0, 0, 0])).ErrorCode);
        Assert.Equal(Http3ErrorCode.MessageError, Assert.Throws<Http3ProtocolException>(() => Capsule.DecodeClose([0, 0, 0, 0, 0xFF])).ErrorCode);
    }

    [Fact]
    public void GoAway_Decode()
    {
        Assert.Equal(4L, Http3Connection.DecodeGoAway([0x04], isServer: false));
        Assert.Equal(4L, Http3Connection.DecodeGoAway([0x40, 0x04], isServer: false));
        Assert.Equal(3L, Http3Connection.DecodeGoAway([0x03], isServer: true));
        Assert.Equal(Http3ErrorCode.IdError, Assert.Throws<Http3ProtocolException>(() => Http3Connection.DecodeGoAway([0x03], isServer: false)).ErrorCode);
        Assert.Equal(Http3ErrorCode.FrameError, Assert.Throws<Http3ProtocolException>(() => Http3Connection.DecodeGoAway([], isServer: false)).ErrorCode);
        Assert.Equal(Http3ErrorCode.FrameError, Assert.Throws<Http3ProtocolException>(() => Http3Connection.DecodeGoAway([0x40], isServer: false)).ErrorCode);
        Assert.Equal(Http3ErrorCode.FrameError, Assert.Throws<Http3ProtocolException>(() => Http3Connection.DecodeGoAway([0x04, 0x00], isServer: false)).ErrorCode);
    }

    [Fact]
    public void Settings_Parse()
    {
        var settings = Http3Settings.EncodeLocalSettings(1000, maxSessions: 10);
        Assert.True(VariableLengthInteger.TryRead(settings, out var type, out var typeLength));
        Assert.Equal(Http3FrameType.Settings, type);
        Assert.True(VariableLengthInteger.TryRead(settings.AsSpan(typeLength), out var length, out var lengthLength));
        var parsed = Http3Settings.Parse(settings.AsSpan(typeLength + lengthLength, (int)length));
        Assert.True(parsed.SupportsWebTransport);
        Assert.Equal(1000, parsed.Get(Http3SettingsIdentifier.MaxFieldSectionSize));
        Assert.Equal(10, parsed.Get(Http3SettingsIdentifier.WebTransportMaxSessionsDraft07));
        Assert.Null(parsed.Get(Http3SettingsIdentifier.WebTransportMaxSessions));

        // Duplicate and reserved settings
        Assert.Throws<Http3ProtocolException>(() => Http3Settings.Parse([0x06, 0x01, 0x06, 0x02]));
        Assert.Throws<Http3ProtocolException>(() => Http3Settings.Parse([0x02, 0x01]));

        // Boolean settings other than 0 or 1
        Assert.Equal(Http3ErrorCode.SettingsError, Assert.Throws<Http3ProtocolException>(() => Http3Settings.Parse([0x33, 0x02])).ErrorCode);
        Assert.Equal(Http3ErrorCode.SettingsError, Assert.Throws<Http3ProtocolException>(() => Http3Settings.Parse([0x08, 0x02])).ErrorCode);
        Assert.False(Http3Settings.Parse([]).SupportsWebTransport);
    }
}
