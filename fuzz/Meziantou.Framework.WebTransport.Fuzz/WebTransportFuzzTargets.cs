using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebTransport.Http3;

namespace Meziantou.Framework.WebTransport.Fuzz;

/// <summary>
/// The decoders of the HTTP/3 layer of WebTransport read what the peer sends: the frames of a stream, QPACK field
/// sections and their Huffman strings, capsules, SETTINGS frames, variable-length integers and the structured fields of
/// the protocol negotiation.
/// They reject invalid input with an <c>Http3ProtocolException</c> only, and what they accept round-trips through the
/// encoders.
/// </summary>
public static partial class WebTransportFuzzTargets
{
    private const int MaxFieldSectionSize = 64 * 1024;
    private const int MaxFramePayloadLength = 1024;

    private static readonly SearchValues<char> FieldNameChars = SearchValues.Create("!#$%&'*+-.^_`|~0123456789abcdefghijklmnopqrstuvwxyz");

    private static readonly string[] FieldTokens =
    [
        ":status", ":path", "x-custom", "connection", "keep-alive", "proxy-connection", "transfer-encoding", "upgrade", "te",
        "trailers", "\r", "\n", "\0", "\t", " ", ":", "\"", "\u00e9", "A", "Z",
    ];

    // The size of the buffer of Http3FrameReader
    private const int ReaderBufferLength = 16 * 1024;

    private static readonly string[] Tokens =
    [
        ":method", ":protocol", ":scheme", ":authority", ":path", ":status", "CONNECT", "webtransport", "https", "200", "404",
        "origin", "wt-available-protocols", "wt-protocol", "\"", "\\", ",", ";", " ",
    ];

    /// <summary>
    /// The first byte gives the size of the chunks (1 to 16 bytes) a stream returns the rest of the input in, and the frame
    /// (1 to 15, or 0 for none) before which the reader reads the stream ahead. The frames the reader reads from it are the ones of a parse of the whole input: same types, lengths and payloads (frames of an odd
    /// type are skipped). The input ends between two frames, or the reader fails with H3_FRAME_ERROR for a truncated frame
    /// and H3_EXCESSIVE_LOAD for a payload over the limit.
    /// </summary>
    [FuzzTarget("webtransport-frame-reader")]
    [FuzzSeedSource(nameof(GetFrameReaderSeeds))]
    internal static void FrameReaderTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var content = data[1..].ToArray();
        var reader = new Http3FrameReader(new ChunkedStream(content, chunkSize: (data[0] & 0x0F) + 1));
        var readAheadFrame = data[0] >> 4;
        var position = 0;
        for (var frame = 1; ; frame++)
        {
            if (frame == readAheadFrame)
            {
                // The end of the input is reached unless the rest of it fills the buffer of the reader
                var endOfStream = Wait(new ValueTask<bool>(reader.ReadAheadAsync()));
                FuzzAssert.Equal(content.Length - position < ReaderBufferLength, endOfStream, "The read-ahead reported the wrong end of the input");
            }

            // The header of the next frame, parsed from the whole input
            var lengthLength = 0;
            var expectedLength = 0L;
            var hasHeader = VariableLengthInteger.TryRead(content.AsSpan(position), out var expectedType, out var typeLength)
                && VariableLengthInteger.TryRead(content.AsSpan(position + typeLength), out expectedLength, out lengthLength);

            (long Type, long Length)? header;
            try
            {
                header = Wait(reader.ReadFrameHeaderAsync(CancellationToken.None));
            }
            catch (Http3ProtocolException ex)
            {
                FuzzAssert.False(hasHeader, "A complete frame header was rejected");
                FuzzAssert.True(position < content.Length, "The end of the input between two frames was rejected");
                FuzzAssert.Equal(Http3ErrorCode.FrameError, ex.ErrorCode, "A truncated frame header has the wrong error");
                return;
            }

            if (header is null)
            {
                FuzzAssert.Equal(content.Length, position, "The reader ended before the end of the input");
                return;
            }

            FuzzAssert.True(hasHeader, "A truncated frame header was read");
            FuzzAssert.Equal((expectedType, expectedLength), header.Value, "The frame header differs from the input");
            position += typeLength + lengthLength;

            var isTruncated = expectedLength > content.Length - position;
            try
            {
                if ((expectedType & 1) == 0)
                {
                    var payload = Wait(reader.ReadPayloadAsync(expectedLength, MaxFramePayloadLength, CancellationToken.None));
                    FuzzAssert.True(expectedLength <= MaxFramePayloadLength && !isTruncated, "A payload over the limit or truncated was read");
                    FuzzAssert.True(payload.AsSpan().SequenceEqual(content.AsSpan(position, (int)expectedLength)), "The payload differs from the input");
                }
                else
                {
                    Wait(reader.SkipAsync(expectedLength, CancellationToken.None));
                    FuzzAssert.False(isTruncated, "A truncated payload was skipped");
                }
            }
            catch (Http3ProtocolException ex)
            {
                var expectedError = (expectedType & 1) == 0 && expectedLength > MaxFramePayloadLength ? Http3ErrorCode.ExcessiveLoad : Http3ErrorCode.FrameError;
                FuzzAssert.True(expectedError == Http3ErrorCode.ExcessiveLoad || isTruncated, "A complete payload was rejected");
                FuzzAssert.Equal(expectedError, ex.ErrorCode, "The payload was rejected with the wrong error");
                return;
            }

            position += (int)expectedLength;
        }
    }

    // The reads of the chunked stream complete synchronously
    private static T Wait<T>(ValueTask<T> task) => task.AsTask().GetAwaiter().GetResult();

    private static void Wait(ValueTask task) => task.AsTask().GetAwaiter().GetResult();

    // A stream that returns its content in chunks of at most chunkSize bytes, as a network stream does
    private sealed class ChunkedStream(byte[] content, int chunkSize) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = Math.Min(Math.Min(buffer.Length, chunkSize), content.Length - _position);
            content.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A decoded field section whose fields HTTP/3 allows is re-encoded, and decodes to the same fields. The encoder rejects
    /// the other ones with an <see cref="ArgumentException"/>.
    /// </summary>
    [FuzzTarget("webtransport-qpack-decoder")]
    [FuzzSeedSource(nameof(GetQPackSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void QPackDecoderTarget(ReadOnlySpan<byte> data)
    {
        List<QPackField> fields;
        try
        {
            fields = QPackDecoder.Decode(data, MaxFieldSectionSize);
        }
        catch (Http3ProtocolException)
        {
            return;
        }

        FuzzAssert.True(fields.Sum(field => field.Size) <= MaxFieldSectionSize, "The field section exceeds the limit");
        var isValid = fields.All(field => HttpFieldValidation.IsValidName(field.Name, allowPseudoHeader: true) && HttpFieldValidation.IsValidValue(field.Value));
        byte[] encoded;
        try
        {
            encoded = QPackEncoder.Encode(fields);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isValid, "The encoder rejected a valid field");
            return;
        }

        FuzzAssert.True(isValid, "The encoder accepted an invalid field");
        var decoded = QPackDecoder.Decode(encoded, int.MaxValue);
        FuzzAssert.True(fields.SequenceEqual(decoded), "The re-encoded field section does not decode to the same fields");
    }

    /// <summary>
    /// The first byte is the length of the field name, in the rest of the input; the rest is the value. The encoder writes the
    /// field only when its name is a lowercase token (or a ':' followed by one) and its value has no NUL, CR or LF and no
    /// whitespace around it; the decoder then reads the same field, which the checks of the received fields accept unless it
    /// is connection-specific. The headers an application adds are tokens in any case and never pseudo-headers: they are
    /// lowercased, and the encoder accepts them.
    /// </summary>
    [FuzzTarget("webtransport-field-validation")]
    [FuzzSeedSource(nameof(GetFieldSeeds))]
    [FuzzDictionary(nameof(FieldTokens))]
    internal static void FieldValidationTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var nameLength = Math.Min(data[0], data.Length - 1);
        var name = Encoding.Latin1.GetString(data.Slice(1, nameLength));
        var value = Encoding.Latin1.GetString(data[(1 + nameLength)..]);
        var nameToken = name.AsSpan(name is [':', ..] ? 1 : 0);
        var isValidName = !nameToken.IsEmpty && !nameToken.ContainsAnyExcept(FieldNameChars);
        var isValidValue = !value.AsSpan().ContainsAny('\0', '\r', '\n') && (value.Length == 0 || (value[0] is not (' ' or '\t') && value[^1] is not (' ' or '\t')));

        byte[]? encoded = null;
        try
        {
            encoded = QPackEncoder.Encode([new QPackField(name, value)]);
            FuzzAssert.True(isValidName && isValidValue, "The encoder accepted an invalid field");
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isValidName && isValidValue, "The encoder rejected a valid field");
        }

        if (encoded is not null)
        {
            var decoded = QPackDecoder.Decode(encoded, int.MaxValue);
            FuzzAssert.True(decoded.SequenceEqual([new QPackField(name, value)]), "The encoded field does not decode to the same field");
            try
            {
                HttpFieldValidation.ValidateReceivedFields(decoded);
                FuzzAssert.False(HttpFieldValidation.IsConnectionSpecific(name, value), "A connection-specific field was accepted");
            }
            catch (Http3ProtocolException ex)
            {
                FuzzAssert.Equal(Http3ErrorCode.MessageError, ex.ErrorCode, "A received field was rejected with the wrong error");
                FuzzAssert.True(HttpFieldValidation.IsConnectionSpecific(name, value), "A field the encoder wrote was rejected when received");
            }
        }

        var headers = new List<QPackField>();
        try
        {
            HttpFieldValidation.AddHeaders(headers, [KeyValuePair.Create(name, value)], "headers");
        }
        catch (ArgumentException)
        {
            FuzzAssert.Equal(0, headers.Count, "A rejected header was added");
            return;
        }

        FuzzAssert.Equal(1, headers.Count, "The header was not added");
        var header = headers[0];
        FuzzAssert.True(header.Name is not [':', ..], "A header that is a pseudo-header was added");
        FuzzAssert.Equal(name.ToLowerInvariant(), header.Name, "The header name is not lowercased");
        FuzzAssert.Equal(value, header.Value, "The header value changed");
        FuzzAssert.False(HttpFieldValidation.IsConnectionSpecific(header.Name, header.Value), "A connection-specific header was added");
        _ = QPackEncoder.Encode(headers);
    }

    /// <summary>
    /// The first byte gives the size of the chunks (1 to 16 bytes) a stream returns the rest of the input in. The reader reads
    /// the frames of a request up to its HEADERS frame: the fields it returns are valid HTTP/3 fields, it skips at most
    /// 64 KiB of unknown frames, and it fails with an <c>Http3ProtocolException</c> only.
    /// </summary>
    [FuzzTarget("webtransport-request-headers")]
    [FuzzSeedSource(nameof(GetRequestHeadersSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RequestHeadersTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var content = data[1..].ToArray();
        var reader = new Http3FrameReader(new ChunkedStream(content, chunkSize: (data[0] & 0x0F) + 1));
        List<QPackField> fields;
        try
        {
            fields = Http3Connection.ReadHeadersAsync(reader, firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Http3ProtocolException ex)
        {
            FuzzAssert.True(ex.ErrorCode is Http3ErrorCode.FrameError or Http3ErrorCode.FrameUnexpected or Http3ErrorCode.ExcessiveLoad or Http3ErrorCode.QPackDecompressionFailed or Http3ErrorCode.MessageError or Http3ErrorCode.RequestIncomplete, "The headers were rejected with an unexpected error");
            return;
        }

        foreach (var field in fields)
        {
            FuzzAssert.True(HttpFieldValidation.IsValidName(field.Name, allowPseudoHeader: true), "A field with an invalid name was returned");
            FuzzAssert.False(field.Value.AsSpan().ContainsAny('\0', '\r', '\n'), "A field value with NUL, CR or LF was returned");
            FuzzAssert.False(HttpFieldValidation.IsConnectionSpecific(field.Name, field.Value), "A connection-specific field was returned");
        }
    }

    /// <summary>
    /// The input decodes to bytes whose encoding is the input (the code is prefix-free and the padding is canonical), and the
    /// encoding of the input decodes to the input.
    /// </summary>
    [FuzzTarget("webtransport-huffman")]
    [FuzzSeedSource(nameof(GetHuffmanSeeds))]
    internal static void HuffmanTarget(ReadOnlySpan<byte> data)
    {
        var encoded = new List<byte>();
        Huffman.Encode(data, encoded);
        FuzzAssert.Equal(Huffman.GetEncodedLength(data), encoded.Count, "The encoded length is wrong");
        FuzzAssert.True(Huffman.Decode([.. encoded]).AsSpan().SequenceEqual(data), "The encoding does not decode to the input");

        byte[] decoded;
        try
        {
            decoded = Huffman.Decode(data);
        }
        catch (Http3ProtocolException)
        {
            return;
        }

        var reencoded = new List<byte>();
        Huffman.Encode(decoded, reencoded);
        FuzzAssert.True(reencoded.SequenceEqual(data.ToArray()), "Re-encoding the decoded string does not give the input");
    }

    /// <summary>
    /// The capsules read from the input use a prefix of it, and re-encoding them gives capsules that read the same. A
    /// CLOSE_WEBTRANSPORT_SESSION capsule that decodes re-encodes to the same code and reason.
    /// </summary>
    [FuzzTarget("webtransport-capsules")]
    [FuzzSeedSource(nameof(GetCapsuleSeeds))]
    internal static void CapsulesTarget(ReadOnlySpan<byte> data)
    {
        var capsules = new List<Capsule>();
        int consumed;
        try
        {
            consumed = Capsule.ReadCapsules(data, capsules, maxCapsuleSize: 4096);
        }
        catch (Http3ProtocolException)
        {
            return;
        }

        FuzzAssert.True(consumed >= 0 && consumed <= data.Length, "The consumed length is out of bounds");
        var reencoded = capsules.SelectMany(capsule => Capsule.Encode(capsule.Type, capsule.Value.Span)).ToArray();
        var reread = new List<Capsule>();
        FuzzAssert.Equal(reencoded.Length, Capsule.ReadCapsules(reencoded, reread, maxCapsuleSize: 4096), "The re-encoded capsules are not read entirely");
        FuzzAssert.Equal(capsules.Count, reread.Count, "The re-encoded capsules differ");
        for (var i = 0; i < capsules.Count; i++)
        {
            FuzzAssert.Equal(capsules[i].Type, reread[i].Type, "The re-encoded capsule type differs");
            FuzzAssert.True(capsules[i].Value.Span.SequenceEqual(reread[i].Value.Span), "The re-encoded capsule value differs");
            if (capsules[i].Type == Capsule.CloseWebTransportSession)
            {
                (uint ErrorCode, string Reason) close;
                try
                {
                    close = Capsule.DecodeClose(capsules[i].Value.Span);
                }
                catch (Http3ProtocolException)
                {
                    continue;
                }

                var capsule = Capsule.EncodeClose(close.ErrorCode, close.Reason);
                var closeCapsules = new List<Capsule>();
                Capsule.ReadCapsules(capsule, closeCapsules, maxCapsuleSize: 4096);
                FuzzAssert.Equal(close, Capsule.DecodeClose(closeCapsules[0].Value.Span), "The CLOSE capsule does not round-trip");
            }
        }
    }

    /// <summary>
    /// The first byte gives the size of the chunks (1 to 16 bytes) a stream returns the rest of the input in. The reads of a
    /// CONNECT stream do not depend on these chunks: the datagrams, the requests to drain, the code and the reason that close
    /// the session and the error are the ones of a stream that returns the whole input at once.
    /// </summary>
    [FuzzTarget("webtransport-connect-stream")]
    [FuzzSeedSource(nameof(GetConnectStreamSeeds))]
    internal static void ConnectStreamTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var content = data[1..].ToArray();
        var expected = ReadConnectStream(content, chunkSize: int.MaxValue);
        var actual = ReadConnectStream(content, chunkSize: (data[0] & 0x0F) + 1);
        FuzzAssert.Equal(expected.CloseInfo, actual.CloseInfo, "The close code or reason depends on the chunks");
        FuzzAssert.Equal(expected.HasMoreData, actual.HasMoreData, "The data after the CLOSE capsule depends on the chunks");
        FuzzAssert.Equal(expected.DrainCount, actual.DrainCount, "The number of DRAIN capsules depends on the chunks");
        FuzzAssert.Equal(expected.Error, actual.Error, "The error depends on the chunks");
        FuzzAssert.True(expected.Datagrams.SequenceEqual(actual.Datagrams), "The datagrams depend on the chunks");
        if (expected.Error is { } error)
        {
            FuzzAssert.True(error is Http3ErrorCode.FrameError or Http3ErrorCode.FrameUnexpected or Http3ErrorCode.MessageError or Http3ErrorCode.ExcessiveLoad, "The stream was rejected with an unexpected error");
        }
    }

    /// <summary>
    /// The first byte gives the capacity of the queue (1 to 16 datagrams). Then a byte 0 reads a datagram, and any other one
    /// adds a datagram whose size grows with it, up to 65025 bytes. The queue keeps the last datagrams that fit in its
    /// capacity and in its size, and at least the last one.
    /// </summary>
    [FuzzTarget("webtransport-datagram-queue")]
    [FuzzSeedSource(nameof(GetDatagramQueueSeeds))]
    internal static void DatagramQueueTarget(byte capacityByte, ReadOnlySpan<byte> data)
    {
        var capacity = (capacityByte & 0x0F) + 1;
        var queue = new DatagramQueue(capacity);
        var expected = new List<ReadOnlyMemory<byte>>();
        foreach (var value in data)
        {
            if (value is not 0)
            {
                ReadOnlyMemory<byte> datagram = new byte[value * value];
                queue.Add(datagram);
                expected.Add(datagram);
                while (expected.Count > 1 && (expected.Count > capacity || expected.Sum(item => (long)item.Length) > capacity * DatagramQueue.PacketSize))
                {
                    expected.RemoveAt(0);
                }
            }
            else if (expected.Count > 0)
            {
                var read = queue.ReadAsync(CancellationToken.None).AsTask();
                FuzzAssert.True(read.IsCompletedSuccessfully, "A datagram is available");
                FuzzAssert.True(read.GetAwaiter().GetResult().Equals(expected[0]), "The oldest datagram must be read first");
                expected.RemoveAt(0);
            }

            FuzzAssert.Equal(expected.Count, queue.Count, "The queue does not have the expected number of datagrams");
            FuzzAssert.Equal(expected.Sum(item => (long)item.Length), queue.Size, "The queue does not have the expected size");
        }
    }

    private static (WebTransportCloseInfo? CloseInfo, bool HasMoreData, int DrainCount, List<string> Datagrams, long? Error) ReadConnectStream(byte[] content, int chunkSize)
    {
        var drainCount = 0;
        var datagrams = new List<string>();
        try
        {
            var reader = new Http3FrameReader(new ChunkedStream(content, chunkSize));
            var (closeInfo, hasMoreData) = WebTransportSession.ReadCapsulesAsync(reader, () => drainCount++, payload => datagrams.Add(Convert.ToHexString(payload.Span))).GetAwaiter().GetResult();
            return (closeInfo, hasMoreData, drainCount, datagrams, Error: null);
        }
        catch (Http3ProtocolException ex)
        {
            return (null, false, drainCount, datagrams, ex.ErrorCode);
        }
    }

    /// <summary>A SETTINGS frame that parses has unique, non-reserved identifiers.</summary>
    [FuzzTarget("webtransport-settings")]
    [FuzzSeedSource(nameof(GetSettingsSeeds))]
    internal static void SettingsTarget(ReadOnlySpan<byte> data)
    {
        try
        {
            var settings = Http3Settings.Parse(data);
            _ = settings.SupportsWebTransport;
        }
        catch (Http3ProtocolException)
        {
        }
    }

    /// <summary>
    /// A GOAWAY frame that decodes holds one variable-length integer, which the client only accepts when it identifies a
    /// request. The other ones are rejected with H3_FRAME_ERROR or H3_ID_ERROR.
    /// </summary>
    [FuzzTarget("webtransport-goaway")]
    [FuzzSeedSource(nameof(GetVariableLengthIntegerSeeds))]
    internal static void GoAwayTarget(ReadOnlySpan<byte> data)
    {
        var isValid = VariableLengthInteger.TryRead(data, out var expectedId, out var length) && length == data.Length;
        foreach (var isServer in (ReadOnlySpan<bool>)[true, false])
        {
            var isValidId = isServer || expectedId % 4 == 0;
            try
            {
                FuzzAssert.Equal(expectedId, Http3Connection.DecodeGoAway(data, isServer), "The identifier is wrong");
                FuzzAssert.True(isValid && isValidId, "An invalid GOAWAY frame was accepted");
            }
            catch (Http3ProtocolException ex)
            {
                FuzzAssert.False(isValid && isValidId, "A valid GOAWAY frame was rejected");
                FuzzAssert.Equal(isValid ? Http3ErrorCode.IdError : Http3ErrorCode.FrameError, ex.ErrorCode, "The frame was rejected with the wrong error");
            }
        }
    }

    /// <summary>A variable-length integer that reads re-encodes in at most as many bytes, to the same value.</summary>
    [FuzzTarget("webtransport-variable-length-integer")]
    [FuzzSeedSource(nameof(GetVariableLengthIntegerSeeds))]
    internal static void VariableLengthIntegerTarget(ReadOnlySpan<byte> data)
    {
        if (!VariableLengthInteger.TryRead(data, out var value, out var length))
        {
            FuzzAssert.True(data.IsEmpty || VariableLengthInteger.GetLength(data[0]) > data.Length, "A complete integer was not read");
            return;
        }

        FuzzAssert.True(value is >= 0 and <= VariableLengthInteger.MaxValue, "The value is out of range");
        var buffer = new byte[8];
        var written = VariableLengthInteger.Write(buffer, value);
        FuzzAssert.True(written <= length, "The minimal encoding is longer than the input");
        FuzzAssert.True(VariableLengthInteger.TryRead(buffer.AsSpan(0, written), out var reread, out _) && reread == value, "The integer does not round-trip");
    }

    /// <summary>A list of strings (wt-available-protocols) or a string (wt-protocol) that parses round-trips through serialization.</summary>
    [FuzzTarget("webtransport-structured-fields")]
    [FuzzSeedSource(nameof(GetStructuredFieldSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void StructuredFieldsTarget(string text)
    {
        if (StructuredFieldStrings.ParseList(text) is { } list)
        {
            FuzzAssert.True(list.SequenceEqual(StructuredFieldStrings.ParseList(StructuredFieldStrings.SerializeList(list)) ?? []), "The list does not round-trip");
        }

        if (StructuredFieldStrings.ParseItem(text) is { } item)
        {
            FuzzAssert.Equal(item, StructuredFieldStrings.ParseItem(StructuredFieldStrings.SerializeString(item)), "The string does not round-trip");
        }
    }

    // The hexadecimal vectors of the unit tests
    private static IEnumerable<byte[]> GetTestVectors()
    {
        var source = FuzzResources.ReadText(typeof(WebTransportFuzzTargets).Assembly, "Http3ProtocolTests.cs");
        foreach (Match match in HexStringRegex().Matches(source))
        {
            yield return Convert.FromHexString(match.Groups["hex"].Value);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQPackSeeds()
    {
        var index = 0;
        foreach (var vector in GetTestVectors())
        {
            yield return ("vector-" + index++, vector);
        }

        yield return ("connect-request", QPackEncoder.Encode(
        [
            new(":method", "CONNECT"),
            new(":protocol", "webtransport"),
            new(":scheme", "https"),
            new(":authority", "example.com:4433"),
            new(":path", "/echo?query=1"),
            new("origin", "https://example.com"),
            new("wt-available-protocols", "\"a\", \"b\""),
        ]));
        yield return ("response", QPackEncoder.Encode([new(":status", "200"), new("wt-protocol", "\"a\"")]));
    }

    // The first byte is the length of the name
    private static IEnumerable<(string Name, byte[] Data)> GetFieldSeeds()
    {
        (string Name, string Value)[] fields =
        [
            ("x-custom", "value with spaces and \t tabs"),
            ("!#$%&'*+-.^_`|~09az", ""),
            (":status", "200"),
            (":path", "/echo?query=1"),
            ("X-Custom", "value"),
            ("x custom", "value"),
            ("x-custom", "a\r\nx-injected: 1"),
            ("x-custom", "a\0b"),
            ("x-custom", " value"),
            ("connection", "close"),
            ("te", "trailers"),
            ("te", "gzip"),
        ];
        foreach (var (name, value) in fields)
        {
            yield return (name + "=" + value.Length.ToString(CultureInfo.InvariantCulture), [(byte)name.Length, .. Encoding.Latin1.GetBytes(name), .. Encoding.Latin1.GetBytes(value)]);
        }
    }

    // The first byte is the size of the chunks, minus 1
    private static IEnumerable<(string Name, byte[] Data)> GetRequestHeadersSeeds()
    {
        var request = QPackEncoder.Encode([new(":method", "CONNECT"), new(":protocol", "webtransport"), new(":scheme", "https"), new(":authority", "example.com"), new(":path", "/"), new("origin", "https://example.com")]);
        var headers = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, request);
        var unknown = Http3FrameReader.EncodeFrame(0x21, "reserved"u8);
        yield return ("request", [0, .. headers]);
        yield return ("unknown-frames-and-request", [3, .. unknown, .. unknown, .. headers]);
        yield return ("large-unknown-frame", [15, 0x21, 0x80, 0x01, 0x00, 0x01]);
        yield return ("data-before-headers", [0, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, "x"u8), .. headers]);
        yield return ("crlf-in-value", [1, 0x01, 0x09, 0x00, 0x00, 0x21, (byte)'x', 0x04, (byte)'a', (byte)'\r', (byte)'\n', (byte)'b']);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHuffmanSeeds()
    {
        string[] values = ["www.example.com", "no-cache", "custom-key", "custom-value", "webtransport", "https://example.com"];
        foreach (var value in values)
        {
            var encoded = new List<byte>();
            Huffman.Encode(Encoding.ASCII.GetBytes(value), encoded);
            yield return (value, encoded.ToArray());
        }
    }

    // The first byte is the size of the chunks, minus 1
    private static IEnumerable<(string Name, byte[] Data)> GetFrameReaderSeeds()
    {
        var settings = Http3Settings.EncodeLocalSettings(MaxFieldSectionSize, maxSessions: 100);
        var headers = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, QPackEncoder.Encode([new(":status", "200")]));
        var data = Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(42, "bye"));
        var unknown = Http3FrameReader.EncodeFrame(0x21, "reserved"u8);
        yield return ("settings", [0, .. settings]);
        yield return ("headers-and-data", [2, .. headers, .. unknown, .. data]);
        yield return ("truncated-payload", [15, .. data.AsSpan(0, data.Length - 1)]);
        yield return ("truncated-header", [0, 0x40]);
        yield return ("payload-over-the-limit", [3, 0x00, 0x48, 0x00]);
        yield return ("read-ahead", [0x1F, .. headers, .. data]);
        yield return ("read-ahead-second-frame", [0x22, .. headers, .. unknown, .. data]);
        yield return ("read-ahead-truncated-payload", [0x2F, .. headers, .. data.AsSpan(0, data.Length - 1)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCapsuleSeeds()
    {
        yield return ("close", Capsule.EncodeClose(42, "bye"));
        yield return ("drain", Capsule.Encode(Capsule.DrainWebTransportSession, []));
        yield return ("datagram-and-close", [.. Capsule.Encode(Capsule.Datagram, "payload"u8), .. Capsule.EncodeClose(0, "")]);
    }

    // The first byte is the size of the chunks, minus 1
    private static IEnumerable<(string Name, byte[] Data)> GetConnectStreamSeeds()
    {
        var close = Capsule.EncodeClose(42, "bye");
        var datagram = Capsule.Encode(Capsule.Datagram, "payload"u8);
        var drain = Capsule.Encode(Capsule.DrainWebTransportSession, []);
        byte[] oversized = [0x00, 0xBF, 0xFF, 0xFF, 0xFF];
        yield return ("datagram-drain-and-close", [0, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, [.. datagram, .. drain, .. close])]);
        yield return ("close-in-two-frames", [2, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, close.AsSpan(0, 5)), .. Http3FrameReader.EncodeFrame(0x21, "reserved"u8), .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, close.AsSpan(5))]);
        yield return ("data-after-close", [0, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, [.. close, .. datagram])]);
        yield return ("invalid-capsule-after-close", [0, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, [.. close, .. oversized])]);
        yield return ("invalid-capsule-after-datagram", [0, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, [.. datagram, .. oversized])]);
        yield return ("truncated-capsule", [15, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, close.AsSpan(0, 6))]);
        yield return ("settings", [0, .. Http3FrameReader.EncodeFrame(Http3FrameType.Settings, [])]);
    }

    // The first byte is the capacity, minus 1
    private static IEnumerable<(string Name, byte[] Data)> GetDatagramQueueSeeds()
    {
        yield return ("small-datagrams", [2, 1, 2, 3, 4, 5, 0, 0, 0, 0]);
        yield return ("large-datagrams", [3, 0xFE, 0xFD, 0xFE, 0, 0xFF, 0xFF, 0, 0]);
        yield return ("mixed", [1, 1, 0xFF, 1, 2, 0, 0x80, 0x90, 3, 0, 0]);
        yield return ("one-packet", [0, 0x91, 0x92, 0x93, 0x94, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSettingsSeeds()
    {
        var frame = Http3Settings.EncodeLocalSettings(MaxFieldSectionSize, maxSessions: 100);
        VariableLengthInteger.TryRead(frame, out _, out var typeLength);
        VariableLengthInteger.TryRead(frame.AsSpan(typeLength), out _, out var lengthLength);
        yield return ("local-settings", frame[(typeLength + lengthLength)..]);
        yield return ("duplicate", [0x06, 0x01, 0x06, 0x02]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetVariableLengthIntegerSeeds()
    {
        string[] vectors = ["c2197c5eff14e88c", "9d7f3e7d", "7bbd", "25", "4025"];
        return vectors.Select(vector => (vector, Convert.FromHexString(vector)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStructuredFieldSeeds()
    {
        yield return FuzzSeed.FromText("list", "\"a\", \"b c\", \"quote\\\"backslash\\\\\"");
        yield return FuzzSeed.FromText("item", " \"proto\";param=1 ");
        yield return FuzzSeed.FromText("token", "token");
    }

    [GeneratedRegex("\"(?<hex>(?:[0-9a-f]{2}){2,})\"", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10000)]
    private static partial Regex HexStringRegex();
}
