using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Encodings;
using Meziantou.Framework.WebPlatform.Html.Parsing;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Urls;
using Meziantou.Framework.WebPlatform.WebAssembly;
using Meziantou.Framework.WebPlatform.WebAudio.Decoding;
using Meziantou.Framework.WebPlatform.WebVtt;
using WebCompression = Meziantou.Framework.WebPlatform.Compression;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the decoders of bytes: an input split into chunks must decode as the whole input does, and the
/// decoders must agree with an independent implementation where there is one (the base class library for DEFLATE, the
/// specification for the event streams).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private static readonly WebCompression.CompressionFormat[] CompressionFormats =
    [
        WebCompression.CompressionFormat.Deflate,
        WebCompression.CompressionFormat.DeflateRaw,
        WebCompression.CompressionFormat.Gzip,
        WebCompression.CompressionFormat.Brotli,
    ];

    private static readonly string?[] TransportEncodingLabels = [null, "utf-8", "windows-1252", "shift_jis", "utf-16le", "x-unknown"];

    private static readonly string[] DefaultEncodings = ["windows-1252", "utf-8", "shift_jis", "windows-1251"];

    private static readonly float[] AudioSampleRates = [8000, 22050, 44100, 48000, 96000];

    private static readonly string[] FormDataMimeTypes =
    [
        "multipart/form-data; boundary=BOUNDARY",
        "application/x-www-form-urlencoded",
        "multipart/form-data; boundary=\"a b\"",
        "multipart/form-data",
        "text/plain",
    ];

    private static readonly string[] WasmExportNames = ["", "a", "f", "memory", "table", "inc", "\u00E9"];

    /// <summary>
    /// Decompresses the input (an option byte gives the format and the size of the chunks) in one call and in chunks, and
    /// compares the output with the decoders of the base class library. The input is also compressed and decompressed.
    /// </summary>
    [FuzzTarget("webplatform-inflate")]
    [FuzzSeedSource(nameof(GetInflateSeeds))]
    [FuzzDictionary(nameof(InflateTokens))]
    public static void Inflate(byte options, ReadOnlySpan<byte> data)
    {
        var format = CompressionFormats[options & 3];
        var chunkSeed = options >> 2;

        var whole = Decompress(format, data, [data.Length]);
        var chunked = Decompress(format, data, GetChunkSizes(data.Length, chunkSeed));
        FuzzAssert.Equal(whole.Error, chunked.Error, "Decompressing the input in chunks fails differently");
        FuzzAssert.Equal(whole.HasTrailingInput, chunked.HasTrailingInput, "Decompressing the input in chunks finds other trailing input");
        FuzzAssert.True(whole.Output.AsSpan().SequenceEqual(chunked.Output), "Decompressing the input in chunks gives another output");

        if (whole.Error is null && !whole.HasTrailingInput && format is not WebCompression.CompressionFormat.Brotli)
        {
            byte[] expected;
            try
            {
                expected = DecompressWithBaseClassLibrary(format, data);
            }
            catch (InvalidDataException ex)
            {
                FuzzAssert.Fail($"The base class library rejects the {format} data that the decoder accepts: {ex.Message}");
                return;
            }

            FuzzAssert.True(expected.AsSpan().SequenceEqual(whole.Output), $"The {format} data decompresses to another output than with the base class library ({expected.Length} bytes, {whole.Output.Length} bytes)");
        }

        // The base class library reports nothing when the data ends before zlib rejects it. The bytes added after the data make
        // zlib read everything that the decoder has read.
        if (whole.Error is { } error && !error.Contains("truncated", StringComparison.Ordinal) && format is not WebCompression.CompressionFormat.Brotli)
        {
            var extendedData = new byte[data.Length + 64];
            data.CopyTo(extendedData);
            extendedData.AsSpan(data.Length).Fill(0xFF);
            var isAccepted = true;
            try
            {
                DecompressWithBaseClassLibrary(format, extendedData);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                // zlib reports the data that require a preset dictionary with an IOException
                isAccepted = false;
            }

            FuzzAssert.False(isAccepted, $"The decoder rejects the {format} data that the base class library accepts: {error}");
        }

        // The compressed input decompresses to the input
        byte[] compressed;
        using (var compressor = new WebCompression.Compressor(format))
        {
            compressed = [.. compressor.Compress(data), .. compressor.Finish()];
        }

        var roundTrip = Decompress(format, compressed, GetChunkSizes(compressed.Length, chunkSeed));
        FuzzAssert.Equal(null, roundTrip.Error, $"The compressed input cannot be decompressed ({format})");
        FuzzAssert.False(roundTrip.HasTrailingInput, $"The compressed input has trailing input ({format})");
        FuzzAssert.True(roundTrip.Output.AsSpan().SequenceEqual(data), $"The compressed input decompresses to another output ({format})");
    }

    private static (string? Error, byte[] Output, bool HasTrailingInput) Decompress(WebCompression.CompressionFormat format, ReadOnlySpan<byte> data, List<int> chunkSizes)
    {
        using var decompressor = WebCompression.Decompressor.Create(format);
        var output = new List<byte>();
        var hasTrailingInput = false;
        try
        {
            var position = 0;
            foreach (var size in chunkSizes)
            {
                foreach (var chunk in decompressor.Decompress(data.Slice(position, size)))
                {
                    FuzzAssert.True(chunk.Length is > 0 and <= WebCompression.Decompressor.OutputChunkSize, $"The output has a chunk of {chunk.Length} bytes");
                    output.AddRange(chunk);
                }

                hasTrailingInput |= decompressor.HasTrailingInput;
                position += size;
            }

            FuzzAssert.Equal(0, decompressor.Finish().Count, "Finishing the decompression gives output");
            return (null, [.. output], hasTrailingInput);
        }
        catch (InvalidDataException ex)
        {
            return (ex.Message, [], false);
        }
    }

    private static byte[] DecompressWithBaseClassLibrary(WebCompression.CompressionFormat format, ReadOnlySpan<byte> data)
    {
        using var input = new MemoryStream(data.ToArray());
        using Stream stream = format switch
        {
            WebCompression.CompressionFormat.Deflate => new ZLibStream(input, CompressionMode.Decompress),
            WebCompression.CompressionFormat.DeflateRaw => new DeflateStream(input, CompressionMode.Decompress),
            _ => new GZipStream(input, CompressionMode.Decompress),
        };
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Splits a length into chunks whose sizes depend on a seed: the seed 0 gives a single chunk.</summary>
    private static List<int> GetChunkSizes(int length, int seed)
    {
        if (seed == 0)
            return [length];

        var sizes = new List<int>();
        for (var i = 0; length > 0; i++)
        {
            var size = Math.Min(length, 1 + ((seed * (i + 3)) % 23));
            sizes.Add(size);
            length -= size;
        }

        return sizes;
    }

    /// <summary>Reads the sections of a WebAssembly module, and looks up exports and imports.</summary>
    [FuzzTarget("webplatform-wasm")]
    [FuzzSeedSource(nameof(GetWasmSeeds))]
    [FuzzDictionary(nameof(WasmTokens))]
    public static void Wasm(ReadOnlySpan<byte> data)
    {
        var sections = WasmModuleSections.Read(data);
        foreach (var (name, offset, length) in sections.CustomSections)
        {
            FuzzAssert.True(name is not null, "A custom section has no name");
            FuzzAssert.True(offset >= 8 && length >= 0 && offset + length <= data.Length, $"The custom section '{name}' ({offset}, {length}) is outside the module ({data.Length} bytes)");
        }

        foreach (var name in WasmExportNames)
        {
            _ = sections.GetExportedFunctionIndex(name);
            _ = sections.GetExportedTable(name);
            _ = sections.GetReexportedImport(name);
        }

        for (var i = 0; i < 4; i++)
        {
            _ = sections.GetImportedTable(i);
        }
    }

    /// <summary>
    /// Determines the encoding of an HTML document (an option byte gives the transport encoding, the default encoding and
    /// the chunks): the prefixes that the sniffing algorithm says determine the encoding must give the encoding of the
    /// whole document, and the encoding detector must guess the same encoding from chunks.
    /// </summary>
    [FuzzTarget("webplatform-encoding-sniff")]
    [FuzzSeedSource(nameof(GetEncodingSniffSeeds))]
    public static void EncodingSniff(byte options, ReadOnlySpan<byte> data)
    {
        var transportEncoding = FuzzReader.Pick(TransportEncodingLabels, options);
        var defaultEncoding = FuzzReader.Pick(DefaultEncodings, (byte)(options >> 3));
        var chunkSeed = options >> 5;

        FuzzAssert.True(EncodingSniffer.TrySniff(data, isComplete: true, transportEncoding, out var expected, out var expectedLateDeclaration), "The sniffing of a whole document is not determined");
        var dataLength = data.Length;
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 64, 512, 1023, 1024, 1025, 4096, dataLength / 2, dataLength - 1 }.Where(length => length >= 0 && length < dataLength).Distinct())
        {
            if (EncodingSniffer.TrySniff(data[..length], isComplete: false, transportEncoding, out var result, out var lateDeclaration))
            {
                FuzzAssert.Equal(expected, result, $"The first {length} bytes determine another encoding than the document");
                FuzzAssert.Equal(expectedLateDeclaration, lateDeclaration, $"The first {length} bytes determine another late declaration than the document");
            }
        }

        _ = EncodingSniffer.IsIncompleteXmlDeclaration(data);
        _ = EncodingSniffer.ExtractCharacterEncodingFromMeta(Encoding.Latin1.GetString(data));

        // The detector is fed as the bytes arrive: the chunks do not change its guess
        var whole = new LegacyEncodingDetector();
        whole.Feed(data, last: true);
        var chunked = new LegacyEncodingDetector();
        var position = 0;
        var sizes = GetChunkSizes(data.Length, chunkSeed + 1);
        for (var i = 0; i < sizes.Count; i++)
        {
            chunked.Feed(data.Slice(position, sizes[i]), last: i == sizes.Count - 1);
            position += sizes[i];
        }

        if (sizes.Count == 0)
        {
            chunked.Feed([], last: true);
        }

        FuzzAssert.Equal(whole.NonAsciiSeen, chunked.NonAsciiSeen, "The detector fed with chunks sees other bytes");
        FuzzAssert.Equal(string.Join(", ", whole.GetScores()), string.Join(", ", chunked.GetScores()), "The detector fed with chunks scores the encodings differently");
        FuzzAssert.Equal(whole.Guess(allowUtf8: true), chunked.Guess(allowUtf8: true), "The detector fed with chunks guesses another encoding");
        FuzzAssert.Equal(whole.Guess(allowUtf8: false), chunked.Guess(allowUtf8: false), "The detector fed with chunks guesses another encoding than UTF-8");

        foreach (var isComplete in new[] { true, false })
        {
            if (EncodingDetector.Default.Detect(data, new EncodingDetectionContext(url: null, isComplete)) is { } detected)
            {
                FuzzAssert.True(WebEncodingRegistry.TryGetEncoding(detected, out _), $"The detector returns the unknown encoding '{detected}'");
            }
        }

        var document = new HtmlDocumentParser(new HtmlParserOptions { TransportEncoding = transportEncoding, DefaultEncoding = defaultEncoding }).Parse(data);
        if (expected is { Encoding: { } sniffedEncoding, Confidence: EncodingConfidence.Certain } && expectedLateDeclaration is null)
        {
            FuzzAssert.Equal(sniffedEncoding, document.Encoding, "The parser does not use the encoding that the sniffing algorithm determines");
        }

        _ = document.ToHtml();
    }

    /// <summary>
    /// Decodes a large UTF-8 input made of copies of the input (the cache of the decoded strings keeps only large inputs),
    /// then the same input with a byte changed (an option byte gives its position): the cached strings are the decodings of
    /// the inputs, as <see cref="Encoding.UTF8"/> gives them.
    /// </summary>
    [FuzzTarget("webplatform-decoded-text-cache")]
    [FuzzSeedSource(nameof(GetDecodedTextCacheSeeds))]
    public static void DecodedTextCacheTarget(byte options, byte value, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var input = new byte[DecodedTextCache.MinimumLength + data.Length];
        for (var position = 0; position < input.Length; position += data.Length)
        {
            data[..Math.Min(data.Length, input.Length - position)].CopyTo(input.AsSpan(position));
        }

        var expected = Encoding.UTF8.GetString(input);
        FuzzAssert.Equal(expected, DecodedTextCache.GetUtf8String(input), "The decoding of the large input is not the decoding of Encoding.UTF8");
        FuzzAssert.Equal(expected, DecodedTextCache.GetUtf8String(input), "The cached decoding of the large input is not the decoding of Encoding.UTF8");

        // A byte of the first copy, which the hash may not read
        input[options % data.Length] = value;
        FuzzAssert.Equal(Encoding.UTF8.GetString(input), DecodedTextCache.GetUtf8String(input), "The decoding of the changed input is not the decoding of Encoding.UTF8");
    }

    /// <summary>The tokens of the image metadata target: the signatures, the chunks and the blocks of the formats (ASCII only: the tokens are encoded in UTF-8).</summary>
    private static string[] ImageMetadataTokens =>
    [
        "GIF89a", "GIF87a", "\u000BNETSCAPE2.0", "!", ",", ";",
        "PNG\r\n\u001A\n", "IHDR", "acTL", "fcTL", "fdAT", "IDAT", "IEND", "eXIf",
        "RIFF", "WEBP", "VP8X", "VP8 ", "VP8L", "ANIM", "ANMF",
        "ftyp", "avis", "avif", "mif1", "msf1", "BM",
    ];

    /// <summary>
    /// Reads the metadata of an encoded image (whether it is animated, its repetition count, its orientation): a prefix of an
    /// animated image is never more animated than the whole image (the frames are only counted when their headers are complete,
    /// so a longer input only finds more frames). The natural size read from the header of the image is never negative.
    /// </summary>
    [FuzzTarget("webplatform-image-metadata")]
    [FuzzSeedSource(nameof(GetImageMetadataSeeds))]
    [FuzzDictionary(nameof(ImageMetadataTokens))]
    public static void ImageMetadataTarget(ReadOnlySpan<byte> data)
    {
        var isAnimated = ImageMetadata.IsAnimated(data);
        _ = ImageMetadata.GetAnimationRepetitionCount(data);
        _ = ImageMetadata.GetExifOrientation(data);
        FuzzAssert.True(!isAnimated || !ImageMetadata.IsStill(data), "The input is both an animated image and a still image");
        if (ImageHeaders.TryGetImageInfo(data, "image/png", out var naturalSize))
        {
            FuzzAssert.True(naturalSize.Width is null or >= 0 && naturalSize.Height is null or >= 0, $"The natural size {naturalSize} of the image is negative");
        }

        foreach (var length in new[] { 1, 8, 16, 32, data.Length / 2, data.Length - 1 })
        {
            if (length > 0 && length < data.Length && ImageMetadata.IsAnimated(data[..length]))
            {
                FuzzAssert.True(isAnimated, $"The first {length} bytes are an animated image, but not the whole input");
            }

            // What the start of an image shows as still cannot become an animation
            if (length > 0 && length < data.Length && ImageMetadata.IsStill(data[..length]))
            {
                FuzzAssert.True(!isAnimated, $"The first {length} bytes are a still image, but the whole input is an animated image");
            }
        }

        // An animated PNG image split into frames: each frame is in the image, and its PNG image has the size of the frame
        if (ApngImage.TryParse(data.ToArray()) is { } animation)
        {
            FuzzAssert.True(animation.Frames.Count > 0, "The animation has no frame");
            for (var i = 0; i < Math.Min(animation.Frames.Count, 4); i++)
            {
                var frame = animation.Frames[i];
                var png = animation.CreateFramePng(i);
                FuzzAssert.True(
                    png.AsSpan().StartsWith(ImageMetadata.PngSignature) && BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)) == (uint)frame.Width && BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)) == (uint)frame.Height,
                    $"The PNG image of the frame {i} does not have the size of the frame");
            }
        }
    }

    /// <summary>
    /// The seeds of the image metadata target: minimal images (headers and chunks without valid pixel data) of the animated
    /// formats, animated and still: GIF, PNG and APNG, WebP, AVIF.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetImageMetadataSeeds()
    {
        yield return ("gif-animated", CreateGif(frames: 2));
        yield return ("gif-still", CreateGif(frames: 1));
        yield return ("apng-animated", CreatePng(animationFrames: 2));
        yield return ("apng-one-frame", CreatePng(animationFrames: 1));
        yield return ("apng-frames", CreatePng(animationFrames: 2, frameControls: true));
        yield return ("png-still", CreatePng(animationFrames: null));
        yield return ("webp-animated", CreateWebP(animated: true));
        yield return ("webp-still", CreateWebP(animated: false));
        yield return ("avif-sequence", CreateFileType("avis", "avif", "msf1"));
        yield return ("avif-still", CreateFileType("avif", "mif1", "miaf"));

        // A BMP header whose width and height are int.MinValue
        yield return ("bmp-min-dimensions", [.. "BM"u8, .. new byte[16], 0, 0, 0, 0x80, 0, 0, 0, 0x80]);

        static byte[] CreateGif(int frames)
        {
            // The header, a 1x1 logical screen with a global color table of 2 colors, then the frames (a graphic control
            // extension, an image descriptor, the LZW code size and one sub-block of image data) and the trailer
            List<byte> bytes = [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255];
            for (var i = 0; i < frames; i++)
            {
                bytes.AddRange([0x21, 0xF9, 4, 0, 10, 0, 0, 0]);
                bytes.AddRange([0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0]);
            }

            bytes.Add(0x3B);
            return [.. bytes];
        }

        static byte[] CreatePng(int? animationFrames, bool frameControls = false)
        {
            List<byte> bytes = [.. ImageMetadata.PngSignature];
            AddChunk(bytes, "IHDR"u8, [0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0]);
            if (animationFrames is { } frames)
            {
                AddChunk(bytes, "acTL"u8, [0, 0, 0, (byte)frames, 0, 0, 0, 0]);
            }

            // The frame control chunks (fcTL) of 1x1 frames: the default image is the first frame, the next frames are fdAT chunks
            byte[] FrameControl(byte sequence) => [0, 0, 0, sequence, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 20, 0, 0];
            if (frameControls)
            {
                AddChunk(bytes, "tEXt"u8, "Comment\0shared"u8);
                AddChunk(bytes, "fcTL"u8, FrameControl(0));
            }

            AddChunk(bytes, "IDAT"u8, [0x78, 0x9C, 0x63, 0x60, 0, 0, 0, 2, 0, 1]);
            for (var i = 1; frameControls && i < animationFrames; i++)
            {
                AddChunk(bytes, "fcTL"u8, FrameControl((byte)((i * 2) - 1)));
                AddChunk(bytes, "fdAT"u8, [0, 0, 0, (byte)(i * 2), 0x78, 0x9C, 0x63, 0x60, 0, 0, 0, 2, 0, 1]);
            }

            AddChunk(bytes, "IEND"u8, []);
            return [.. bytes];

            static void AddChunk(List<byte> bytes, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
            {
                var length = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
                bytes.AddRange(length);
                bytes.AddRange(type);
                bytes.AddRange(data);
                bytes.AddRange([0, 0, 0, 0]);
            }
        }

        static byte[] CreateWebP(bool animated)
        {
            List<byte> chunks = [];
            AddChunk(chunks, "VP8X"u8, [(byte)(animated ? 0x02 : 0), 0, 0, 0, 0, 0, 0, 0, 0, 0]);
            if (animated)
            {
                AddChunk(chunks, "ANIM"u8, [0, 0, 0, 0, 0, 0]);
                AddChunk(chunks, "ANMF"u8, new byte[16]);
                AddChunk(chunks, "ANMF"u8, new byte[16]);
            }

            var size = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, chunks.Count + 4);
            return [.. "RIFF"u8, .. size, .. "WEBP"u8, .. chunks];

            static void AddChunk(List<byte> bytes, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
            {
                var length = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
                bytes.AddRange(type);
                bytes.AddRange(length);
                bytes.AddRange(data);
            }
        }

        static byte[] CreateFileType(string majorBrand, params string[] compatibleBrands)
        {
            // The ftyp box: its size, its type, the major brand, the minor version and the compatible brands
            List<byte> bytes = [0, 0, 0, (byte)(16 + (4 * compatibleBrands.Length)), .. "ftyp"u8, .. Encoding.ASCII.GetBytes(majorBrand), 0, 0, 0, 0];
            foreach (var brand in compatibleBrands)
            {
                bytes.AddRange(Encoding.ASCII.GetBytes(brand));
            }

            return [.. bytes];
        }
    }

    private static readonly Lazy<Document> WebVttDocument = new(() => HtmlDocumentParser.ParseDocument(""));

    /// <summary>The nesting depth of the internal node objects of a cue text.</summary>
    private static int GetWebVttNodeDepth(WebVttNode root)
    {
        var maxDepth = 0;
        var stack = new Stack<(WebVttNode Node, int Depth)>();
        stack.Push((root, 0));
        while (stack.TryPop(out var item))
        {
            maxDepth = Math.Max(maxDepth, item.Depth);
            foreach (var child in item.Node.Children)
            {
                if (!child.IsLeaf)
                {
                    stack.Push((child, item.Depth + 1));
                }
            }
        }

        return maxDepth;
    }

    /// <summary>Parses a WebVTT file (an option byte gives the chunks) in one call and in chunks, and the text of its cues.</summary>
    [FuzzTarget("webplatform-webvtt", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetWebVttFileSeeds))]
    public static void WebVttFile(byte chunkSeed, ReadOnlySpan<byte> data)
    {
        var cues = new List<VttCue>();
        var regions = new List<VttRegion>();
        var styleSheets = new List<string>();
        var isValid = WebVttParser.Parse(data, cues.Add, regions, styleSheets.Add);

        var chunkedCues = new List<VttCue>();
        var chunkedRegions = new List<VttRegion>();
        var chunkedStyleSheets = new List<string>();
        var parser = new WebVttParser(chunkedCues.Add, chunkedRegions, chunkedStyleSheets.Add);
        var position = 0;
        foreach (var size in GetChunkSizes(data.Length, chunkSeed))
        {
            parser.Append(data.Slice(position, size));
            position += size;
        }

        parser.Complete();
        FuzzAssert.Equal(isValid, !parser.HasFailed, "Parsing the file in chunks does not agree on the signature");
        FuzzAssert.Equal(string.Join("\n", cues.Select(FormatCue)), string.Join("\n", chunkedCues.Select(FormatCue)), "Parsing the file in chunks gives other cues");
        FuzzAssert.Equal(string.Join("\n", regions.Select(FormatRegion)), string.Join("\n", chunkedRegions.Select(FormatRegion)), "Parsing the file in chunks gives other regions");
        FuzzAssert.Equal(string.Join("\n", styleSheets), string.Join("\n", chunkedStyleSheets), "Parsing the file in chunks gives other style sheets");

        foreach (var cue in cues)
        {
            FuzzAssert.True(double.IsFinite(cue.StartTime) && cue.StartTime >= 0, $"The cue starts at {cue.StartTime}");
            var nodes = WebVttCueTextParser.Parse(cue.Text, "en");
            FuzzAssert.True(GetWebVttNodeDepth(nodes) <= WebVttCueTextParser.MaxNestingDepth, "The cue text nodes are nested deeper than the limit");
            _ = nodes.ToDocumentFragment(WebVttDocument.Value);

            // A timestamp written by the serializer of the cues reads as the same time
            if (cue.StartTime < 1e9)
            {
                var timestamp = WebVttNode.FormatTimestamp(cue.StartTime);
                var timestampPosition = 0;
                FuzzAssert.Equal(cue.StartTime, WebVttParser.CollectTimestamp(timestamp, ref timestampPosition), $"The timestamp '{timestamp}' does not read as the start of the cue");
                FuzzAssert.Equal(timestamp.Length, timestampPosition, $"The timestamp '{timestamp}' is not read to its end");
            }
        }
    }

    private static string FormatCue(VttCue cue)
        => string.Create(CultureInfo.InvariantCulture, $"{cue.Id}|{cue.StartTime:R}|{cue.EndTime:R}|{cue.Vertical}|{cue.SnapToLines}|{cue.Line}|{cue.LineAlign}|{cue.Position}|{cue.PositionAlign}|{cue.Size:R}|{cue.Align}|{cue.Region?.Id}|{cue.Text}");

    private static string FormatRegion(VttRegion region)
        => string.Create(CultureInfo.InvariantCulture, $"{region.Id}|{region.Width:R}|{region.Lines}|{region.RegionAnchorX:R}|{region.RegionAnchorY:R}|{region.ViewportAnchorX:R}|{region.ViewportAnchorY:R}|{region.Scroll}");

    /// <summary>Decodes an audio file (WAV or FLAC) at a sample rate an option byte gives.</summary>
    [FuzzTarget("webplatform-audio", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetAudioSeeds))]
    public static void Audio(byte sampleRateIndex, ReadOnlySpan<byte> data)
    {
        var sampleRate = FuzzReader.Pick(AudioSampleRates, sampleRateIndex);
        DecodedAudio decoded;
        try
        {
            decoded = AudioDecoder.Decode(data.ToArray(), sampleRate, codecs: null);
        }
        catch (InvalidDataException)
        {
            return;
        }

        FuzzAssert.Equal(sampleRate, decoded.SampleRate, "The audio is not resampled to the sample rate");
        FuzzAssert.True(decoded.Channels.Length is > 0 and <= 32, $"The audio has {decoded.Channels.Length} channels");
        var length = decoded.Channels[0].Length;
        FuzzAssert.True(length > 0, "The audio has no sample frame");
        FuzzAssert.True((long)length * decoded.Channels.Length * sizeof(float) <= AudioDecoder.DefaultMaxDecodedSize, $"The audio of {length} frames and {decoded.Channels.Length} channels is larger than the limit");

        // The samples of a FLAC file are integers; those of a WAV file can be floating-point numbers, NaN included
        var isFlac = !WavDecoder.IsWav(data);
        foreach (var channel in decoded.Channels)
        {
            FuzzAssert.Equal(length, channel.Length, "The channels have different lengths");
            if (isFlac)
            {
                FuzzAssert.True(Array.TrueForAll(channel, float.IsFinite), "A FLAC sample is not a finite number");
            }
        }
    }

    /// <summary>Parses the body of a request as a FormData: an option byte gives its MIME type.</summary>
    [FuzzTarget("webplatform-form-data")]
    [FuzzSeedSource(nameof(GetFormDataSeeds))]
    public static void FormDataBody(byte mimeTypeIndex, ReadOnlySpan<byte> data)
    {
        var mimeType = FuzzReader.Pick(FormDataMimeTypes, mimeTypeIndex);
        var bytes = data.ToArray();
        FormData formData;
        try
        {
            formData = FetchBodyParsing.ParseFormData(bytes, mimeType);
        }
        catch (TypeErrorException)
        {
            FuzzAssert.True(mimeType.StartsWith("multipart/", StringComparison.Ordinal) || mimeType == "text/plain", $"A body of type {mimeType} is rejected");
            return;
        }

        foreach (var (name, value) in formData.Entries)
        {
            FuzzAssert.True(name is not null && value.Value is not null, "An entry has no name or no value");
        }

        // A urlencoded body serializes to a body that parses to the same entries
        if (mimeType == "application/x-www-form-urlencoded")
        {
            var entries = FormUrlEncoded.Parse(bytes);
            var serialized = FormUrlEncoded.Serialize(entries);
            FuzzAssert.Equal(FormatEntries(entries), FormatEntries(FormUrlEncoded.ParseString(serialized)), "The serialized entries parse to other entries");
            FuzzAssert.Equal(entries.Count, formData.Entries.Count, "The FormData does not have the entries of the body");
        }
    }

    private static string FormatEntries(List<KeyValuePair<string, string>> entries) => string.Join("&", entries.Select(entry => FuzzAssert.Format(entry.Key) + "=" + FuzzAssert.Format(entry.Value)));

    /// <summary>
    /// Parses an event stream (an option byte gives the chunks and the initial last event ID) in one call and in chunks,
    /// and compares the events with an implementation of the specification.
    /// </summary>
    [FuzzTarget("webplatform-event-stream")]
    [FuzzSeedSource(nameof(GetEventStreamSeeds))]
    public static void EventStream(byte options, ReadOnlySpan<byte> data)
    {
        var lastEventId = (options & 1) != 0 ? "initial" : "";
        var whole = ParseEventStream(data, [data.Length], lastEventId);
        var chunked = ParseEventStream(data, GetChunkSizes(data.Length, options >> 1), lastEventId);
        FuzzAssert.Equal(whole, chunked, "Parsing the event stream in chunks gives other events");
        FuzzAssert.Equal(ParseEventStreamWithTheSpecification(data, lastEventId), whole, "The events are not those of the specification");
    }

    private static string ParseEventStream(ReadOnlySpan<byte> data, List<int> chunkSizes, string lastEventId)
    {
        var events = new StringBuilder();
        var parser = new EventStreamParser(lastEventId, message => events.Append("event ").Append(FuzzAssert.Format(message.Type)).Append(' ').Append(FuzzAssert.Format(message.Data)).Append(' ').Append(FuzzAssert.Format(message.LastEventId)).Append('\n'), retry => events.Append("retry ").Append(retry.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)).Append('\n'));
        var position = 0;
        foreach (var size in chunkSizes)
        {
            parser.Write(data.Slice(position, size));
            position += size;
        }

        events.Append("last ").Append(FuzzAssert.Format(parser.LastEventId));
        return events.ToString();
    }

    /// <summary>https://html.spec.whatwg.org/multipage/server-sent-events.html#event-stream-interpretation</summary>
    private static string ParseEventStreamWithTheSpecification(ReadOnlySpan<byte> data, string lastEventIdString)
    {
        // UTF-8 decode, without the leading byte order mark; the bytes after the last end of line are never processed
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            data = data[3..];
        }

        var text = Encoding.UTF8.GetString(data);
        var events = new StringBuilder();
        var dataBuffer = new StringBuilder();
        var eventType = "";
        var lastEventIdBuffer = lastEventIdString;
        var position = 0;
        while (true)
        {
            var end = text.AsSpan(position).IndexOfAny('\r', '\n');
            if (end < 0)
                break;

            var line = text.Substring(position, end);
            position += end + 1;
            if (text[position - 1] == '\r' && position < text.Length && text[position] == '\n')
            {
                position++;
            }

            if (line.Length == 0)
            {
                // Dispatch the event
                lastEventIdString = lastEventIdBuffer;
                if (dataBuffer.Length > 0)
                {
                    var eventData = dataBuffer.ToString(0, dataBuffer.Length - 1);
                    events.Append("event ").Append(FuzzAssert.Format(eventType.Length == 0 ? "message" : eventType)).Append(' ').Append(FuzzAssert.Format(eventData)).Append(' ').Append(FuzzAssert.Format(lastEventIdBuffer)).Append('\n');
                }

                dataBuffer.Clear();
                eventType = "";
                continue;
            }

            if (line[0] == ':')
                continue;

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.Length > 0 && value[0] == ' ')
            {
                value = value[1..];
            }

            switch (field)
            {
                case "event":
                    eventType = value;
                    break;

                case "data":
                    dataBuffer.Append(value).Append('\n');
                    break;

                case "id" when !value.Contains('\0', StringComparison.Ordinal):
                    lastEventIdBuffer = value;
                    break;

                case "retry" when value.Length > 0 && value.All(char.IsAsciiDigit):
                    var milliseconds = value.TrimStart('0').Length > 10 ? int.MaxValue : Math.Min(long.Parse(value, CultureInfo.InvariantCulture), int.MaxValue);
                    events.Append("retry ").Append(milliseconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    break;
            }
        }

        events.Append("last ").Append(FuzzAssert.Format(lastEventIdString));
        return events.ToString();
    }

    /// <summary>Parses a MIME type and a data: URL, and parses their serializations again.</summary>
    [FuzzTarget("webplatform-mime")]
    [FuzzSeedSource(nameof(GetMimeSeeds))]
    public static void Mime(string input)
    {
        if (MimeType.Parse(input) is { } mimeType)
        {
            var serialized = mimeType.ToString();
            FuzzAssert.Equal(mimeType.Essence.ToLowerInvariant(), mimeType.Essence, "The essence of the MIME type is not lowercase");
            FuzzAssert.Equal(serialized, MimeType.Parse(serialized)?.ToString(), "The serialization of the MIME type parses to another MIME type");
            _ = mimeType.IsJavaScript;
            _ = mimeType.IsXml;
        }

        // The decoder of the base class library, which does not ignore the form feeds, only decodes the usual data
        var bytes = GlobalScope.ForgivingBase64Decode(input);
        var expectedBytes = GlobalScope.ForgivingBase64Decode("\f" + input);
        FuzzAssert.Equal(expectedBytes is null ? null : Convert.ToHexString(expectedBytes), bytes is null ? null : Convert.ToHexString(bytes), $"The base64 data {FuzzAssert.Format(input)}");

        var dataUrl = input.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? input : "data:" + input;
        if (UrlParser.Parse(dataUrl, baseUrl: null) is { } url && DataUrl.Process(url) is var (dataMimeType, _))
        {
            FuzzAssert.Equal(dataMimeType, MimeType.Parse(dataMimeType)?.ToString(), $"The MIME type '{dataMimeType}' of the data: URL is not the serialization of a MIME type");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInflateSeeds()
    {
        byte[][] payloads =
        [
            [],
            "a"u8.ToArray(),
            "hello hello hello hello hello"u8.ToArray(),
            Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 200).Select(i => i.ToString(CultureInfo.InvariantCulture)))),
            [.. Enumerable.Range(0, 600).Select(i => (byte)((i * 7919) >> 3))],
            [.. Enumerable.Repeat((byte)0, 3000)],
        ];

        var index = 0;
        foreach (var payload in payloads)
        {
            foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.SmallestSize })
            {
                for (var format = 0; format < CompressionFormats.Length; format++)
                {
                    using var output = new MemoryStream();
                    using (Stream stream = CompressionFormats[format] switch
                    {
                        WebCompression.CompressionFormat.Deflate => new ZLibStream(output, level, leaveOpen: true),
                        WebCompression.CompressionFormat.DeflateRaw => new DeflateStream(output, level, leaveOpen: true),
                        WebCompression.CompressionFormat.Gzip => new GZipStream(output, level, leaveOpen: true),
                        _ => new BrotliStream(output, level, leaveOpen: true),
                    })
                    {
                        stream.Write(payload);
                    }

                    // The chunks vary with the seeds
                    byte[] seed = [(byte)(format | ((index % 9) << 2)), .. output.ToArray()];
                    yield return ($"{CompressionFormats[format]}-{level}-{index}", seed);
                    index++;
                }
            }
        }

        // Gzip members whose header has the optional fields (FEXTRA, FNAME, FCOMMENT and FHCRC), decoded at once and in chunks
        // of a few bytes
        byte[] member;
        using (var output = new MemoryStream())
        {
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write("expected output"u8);
            }

            member = output.ToArray();
        }

        byte[][] headers =
        [
            [31, 139, 8, 0x1E, 0, 0, 0, 0, 0, 3, 2, 0, (byte)'x', (byte)'y', (byte)'a', 0, (byte)'c', 0],
            [31, 139, 8, 0x0C, 0, 0, 0, 0, 0, 3, 0, 0, .. Enumerable.Repeat((byte)'n', 300), 0],
            [31, 139, 8, 0x10, 0, 0, 0, 0, 0, 3, .. Enumerable.Repeat((byte)'c', 70), 0],
        ];
        for (var i = 0; i < headers.Length; i++)
        {
            var header = headers[i];
            var headerCrc = System.IO.Hashing.Crc32.HashToUInt32(header);
            byte[] crc = (header[3] & 2) != 0 ? [(byte)headerCrc, (byte)(headerCrc >> 8)] : [];
            foreach (var chunkSeed in new[] { 0, 1, 5 })
            {
                yield return ($"Gzip-header-fields-{i}-{chunkSeed}", [(byte)(2 | (chunkSeed << 2)), .. header, .. crc, .. member.AsSpan(10)]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDecodedTextCacheSeeds()
    {
        // The option byte and the new value of the changed byte, then the bytes copied into the large input
        yield return ("ascii", [5, (byte)'#', .. "function test() { return 1; }\n"u8]);
        yield return ("multibyte", [3, 0xA2, .. "z\u00A2\u6C34\U0001D11E"u8]);
        yield return ("invalid", [0, 0x80, (byte)'a', 0xFF, 0xC2, (byte)'b', 0xE6, 0xB0, 0xF0, 0x9D, 0x84]);
        yield return ("truncated", [1, (byte)'x', 0xF0, 0x9D, 0x84, 0x9E, 0xE6]);
        yield return ("one-byte", [0, 0xC3, (byte)'a']);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEncodingSniffSeeds()
    {
        string[] documents =
        [
            "<!DOCTYPE html><meta charset=utf-8><p>\u00E9",
            "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=shift_jis\"><p>x",
            "<?xml version=\"1.0\" encoding=\"windows-1251\"?><html></html>",
            "<!-- comment --><meta charset='koi8-r'>",
            "<head><title>t</title>" + new string(' ', 1100) + "<meta charset=iso-8859-2></head><body>\u0141",
            "<meta content=\"charset=gbk\" http-equiv=\"content-type\"><body>",
            "<p>no declaration \u00E9\u00E8\u00E0</p>",
        ];

        var index = 0;
        foreach (var document in documents)
        {
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Latin1 })
            {
                yield return ($"document-{index++}", [(byte)index, .. encoding.GetBytes(document)]);
            }
        }

        // Byte order marks, and bytes of legacy encodings without declaration
        yield return ("utf-8-bom", [0, 0xEF, 0xBB, 0xBF, .. "<p>\u00E9"u8]);
        yield return ("utf-16le-bom", [1, .. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<p>\u00E9")]);
        yield return ("utf-16be-bom", [2, .. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("<p>\u00E9")]);
        yield return ("shift_jis", [3, .. "<p>"u8, 0x82, 0xA0, 0x82, 0xA2, 0x82, 0xA4, 0x93, 0xFA, 0x96, 0x7B]);
        yield return ("windows-1251", [4, .. "<p>"u8, 0xCF, 0xF0, 0xE8, 0xE2, 0xE5, 0xF2, 0x20, 0xEC, 0xE8, 0xF0]);
        yield return ("euc-kr", [5, .. "<p>"u8, 0xC7, 0xD1, 0xB1, 0xB9, 0xBE, 0xEE]);
        foreach (var seed in GetSeeds("html").Take(20))
        {
            yield return seed with { Name = "html-" + seed.Name, Data = (byte[])[(byte)index++, .. seed.Data] };
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAudioSeeds()
    {
        foreach (var seed in GetSeeds("audio"))
        {
            yield return seed with { Data = (byte[])[2, .. seed.Data] };
        }

        // WAV files: PCM of 8, 16, 24 and 32 bits, IEEE floating-point numbers, mono and stereo
        foreach (var (format, bits, channels) in new[] { (1, 8, 1), (1, 16, 2), (1, 24, 1), (1, 32, 2), (3, 32, 1), (3, 64, 2) })
        {
            yield return ($"wav-{format}-{bits}-{channels}", [(byte)(bits + channels), .. CreateWav(format, bits, channels, sampleRate: 22050, frames: 48)]);
        }

        // A FLAC stream (8000 Hz, mono, 16 bits) of a frame of 4 constant samples, then frames whose verbatim subframe of 65,536
        // samples is truncated
        byte[] streamInfo = [0, 4, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0x01, 0xF4, 0x00, 0xF0, 0, 0, 0, 0, .. new byte[16]];
        byte[] frame = [0xFF, 0xF8, 0x60, 0x08, 0x00, 0x03, 0x00, 0x00, 0x03, 0xE8, 0x00, 0x00];
        byte[] truncatedFrame = [0xFF, 0xF8, 0x70, 0x08, 0x01, 0xFF, 0xFF, 0x00, 0x02];
        yield return ("flac-truncated-frames", [2, .. "fLaC"u8, 0x80, 0, 0, 34, .. streamInfo, .. frame, .. truncatedFrame, .. truncatedFrame, .. truncatedFrame]);
    }

    private static byte[] CreateWav(int format, int bitsPerSample, int channels, int sampleRate, int frames)
    {
        var blockAlign = channels * bitsPerSample / 8;
        var dataLength = frames * blockAlign;
        var wav = new byte[44 + dataLength];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), 36 + dataLength);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), (short)format);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), sampleRate * blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), (short)blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), (short)bitsPerSample);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), dataLength);
        for (var i = 44; i < wav.Length; i++)
        {
            wav[i] = (byte)(i * 37);
        }

        return wav;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormDataSeeds()
    {
        (int MimeType, string Body)[] bodies =
        [
            (0, "--BOUNDARY\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\nvalue\r\n--BOUNDARY\r\nContent-Disposition: form-data; name=\"file\"; filename=\"f.txt\"\r\nContent-Type: text/plain\r\n\r\ncontent\r\n--BOUNDARY--\r\n"),
            (0, "--BOUNDARY--"),
            (0, "--BOUNDARY\r\nContent-Disposition: form-data; name=\"x%22y\"\r\n\r\n\r\n--BOUNDARY--  \r\nepilogue"),
            (2, "--a b\r\nContent-Disposition: form-data; name=n\r\n\r\nv\r\n--a b--"),
            (1, "a=1&b=%C3%A9&c+d=e+f&&=&%zz=%"),
            (1, "name=\u00E9t\u00E9&x"),
            (3, "--x--"),
            (4, "a=b"),
        ];
        return bodies.Select((body, index) => ($"form-data-{index}", (byte[])[(byte)body.MimeType, .. Encoding.UTF8.GetBytes(body.Body)]));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEventStreamSeeds()
    {
        string[] streams =
        [
            "data: hello\n\n",
            "event: update\ndata: line 1\ndata: line 2\nid: 42\n\n",
            ": comment\r\nretry: 3000\r\ndata:x\r\n\r\n",
            "\uFEFFdata: after a byte order mark\n\n",
            "id: a\0b\ndata: id ignored\n\nid\ndata\n\n",
            "retry: 99999999999999999999\nretry: -1\nretry: 1a\n\n",
            "data: unterminated",
            "data\rdata\r\rdata: \u00E9\u4E00\U0001F600\n\n",
        ];
        return streams.Select((stream, index) => ($"event-stream-{index}", (byte[])[(byte)index, .. Encoding.UTF8.GetBytes(stream)]));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeSeeds()
    {
        // The tests of WPT: the MIME types are the "input" of the objects of mime-types.json, the data: URLs the first item
        // of the arrays of data-urls.json
        foreach (var file in GetSeeds("mime"))
        {
            using var document = JsonDocument.Parse(file.Data);
            var index = 0;
            foreach (var test in document.RootElement.EnumerateArray())
            {
                var input = test.ValueKind switch
                {
                    JsonValueKind.Object => test.GetProperty("input").GetString(),
                    JsonValueKind.Array => test[0].GetString(),
                    _ => null,
                };

                if (input is not null)
                {
                    yield return FuzzSeed.FromText($"{Path.GetFileNameWithoutExtension(file.Name)}-{index++}", input);
                }
            }
        }
    }
}
