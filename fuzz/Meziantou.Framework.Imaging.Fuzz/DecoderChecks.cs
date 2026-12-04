using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The properties every decoder must have, whatever the input (the properties of the oracle of
/// <c>Meziantou.Framework.Imaging.FuzzTests</c>, without its audit of the pooled buffers and its checks of the decoded images):
/// <list type="bullet">
/// <item><description>only <see cref="ImageException"/> and its subclasses escape;</description></item>
/// <item><description>the identification agrees with the decoding: a failed header identification means no decoding succeeds, a
/// failed full identification means no load succeeds, and a load reports the canvas, the pixel format, the frame count and the
/// poster of the identification;</description></item>
/// <item><description>the untyped and the <see cref="Rgba64"/> loads succeed together, and have as many frames;</description></item>
/// <item><description>the sequential reader returns the frames, the durations and the poster of the <see cref="Rgba64"/> load,
/// and fails when it fails (never a clean end on malformed data); the random-access formats refuse the reader;</description></item>
/// <item><description>a collection is the same from a span and from a stream, rejects the formats that store one image, and
/// its default entry is the image of the load;</description></item>
/// <item><description>the decoding options (frame limit, region, scale, target size), JPEG XL transcoding and the OpenEXR
/// options agree with the load (DecoderChecks.Options.cs).</description></item>
/// </list>
/// The way the reader reads (short reads, a destination image, the refinements of the frames, the poster) depends on the length
/// of the input. Half of the inputs, chosen by the parity of their bytes, are also decoded with the default limits of the sizes
/// and a small live-allocation limit (<see cref="CheckLargeSizes"/>).
/// </summary>
internal static partial class DecoderChecks
{
    private const int MaxDecodedEntries = 8;

    // Tight limits keep each input fast: a mutated size or count fails at the limits instead of allocating
    private static readonly ImageConfiguration Configuration = new()
    {
        Limits = new ImageResourceLimits
        {
            MaxWidth = 4096,
            MaxHeight = 4096,
            MaxFramePixels = 1 << 18,
            MaxFrames = 32,
            MaxTotalPixels = 1 << 21,
            MaxEncodedBytes = 1 << 20,
            MaxMetadataBytes = 1 << 20,
            MaxLiveAllocationBytes = 96L << 20,
        },
    };

    // The default limits of the sizes, which the tight limits stop long before: a mutated size reaches the arithmetic of the
    // strides, the offsets and the buffer lengths, and fails at the live-allocation charge instead of allocating
    private static readonly ImageConfiguration LargeSizeConfiguration = new()
    {
        Limits = new ImageResourceLimits
        {
            MaxEncodedBytes = 1 << 20,
            MaxMetadataBytes = 1 << 20,
            MaxLiveAllocationBytes = 16L << 20,
        },
    };

    private static readonly ImageDecodeOptions LargeSizeDecodeOptions = new()
    {
        Configuration = LargeSizeConfiguration,
        Conversion = new PixelConversionOptions { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip },
        CmykConversion = CmykConversionOptions.Default,
        CieLabConversion = CieLabConversionOptions.Default,
    };

    // Floating-point samples outside [0, 1] are clipped, so that the Rgba64 loads and the readers still compare them. The
    // CMYK and L*a*b* images are converted, so that the inputs reach the decoding of their samples
    private static readonly ImageDecodeOptions DecodeOptions = new()
    {
        Configuration = Configuration,
        Conversion = new PixelConversionOptions { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip },
        CmykConversion = CmykConversionOptions.Default,
        CieLabConversion = CieLabConversionOptions.Default,
    };

    private static readonly ImageReaderOptions ReaderOptions = new()
    {
        Configuration = Configuration,
        Conversion = DecodeOptions.Conversion,
        CmykConversion = DecodeOptions.CmykConversion,
        CieLabConversion = DecodeOptions.CieLabConversion,
    };

    /// <summary>Checks an input whose detected format is one of <paramref name="formats"/>; ignores the others.</summary>
    public static void Check(ReadOnlySpan<byte> data, ImageFormat[] formats)
    {
        var input = data.ToArray();
        var detected = Image.DetectFormat(input);
        if (Array.IndexOf(formats, detected) < 0)
            return;

        var header = Run(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = Configuration, Mode = ImageIdentifyMode.Header }));
        var full = Run(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = Configuration, Mode = ImageIdentifyMode.FullScan }));
        var eager = Run(() =>
        {
            using var image = Image.Load(input, DecodeOptions);
            return DecodedSummary.Capture(image);
        });
        var typed = Run(() =>
        {
            using var image = Image.Load<Rgba64>(input, DecodeOptions);
            return DecodedSummary.Capture(image);
        });
        var sequential = Run(() => ReadAll(input));

        // Identification versus decoding
        if (header.Exception is not null)
        {
            foreach (var (name, succeeded) in new[] { ("the full identification", full.Succeeded), ("the load", eager.Succeeded), ("the Rgba64 load", typed.Succeeded), ("the reader", sequential.Succeeded) })
            {
                FuzzAssert.False(succeeded, $"The header identification fails ({Describe(header.Exception)}) but {name} succeeds");
            }
        }
        else
        {
            // The detection of a file of the HEIF family only sees the brands of its first bytes, which can name both AVIF
            // and HEIC: the identification, which reads the codec of the image, decides
            FuzzAssert.True(header.Value!.Format == detected || (IsHeifFamily(header.Value.Format) && IsHeifFamily(detected)), $"The identification reports {header.Value.Format}, the detection {detected}");
        }

        // TIFF, ICO and CUR files are random-access containers, and the steps of an ANI file are located by a table: the
        // reader refuses them, whatever their content
        var isReadSequentially = detected is not (ImageFormat.Tiff or ImageFormat.Ico or ImageFormat.Cur or ImageFormat.Ani);
        FuzzAssert.True(isReadSequentially || sequential.Exception is UnsupportedImageFeatureException { Feature: "Sequential reading" }, $"The reader of a {detected} file {Describe(sequential.Exception)} instead of refusing the format");

        // The load of a TIFF document reads its first page, and its full identification every page
        var loadsFirstPageOnly = detected == ImageFormat.Tiff;
        if (full.Exception is not null && !IsLiveAllocationLimit(full.Exception) && !loadsFirstPageOnly)
        {
            FuzzAssert.False(eager.Succeeded, $"The full identification fails ({Describe(full.Exception)}) but the load succeeds");
            FuzzAssert.False(typed.Succeeded, $"The full identification fails ({Describe(full.Exception)}) but the Rgba64 load succeeds");
        }

        if (eager.Succeeded)
        {
            var decoded = eager.Value!;
            var info = full.Value;
            FuzzAssert.True(info is not null || loadsFirstPageOnly, $"The load succeeds but the full identification {Describe(full.Exception)}");
            FuzzAssert.True(info is null || (info.Width == decoded.Width && info.Height == decoded.Height && info.PixelFormat == decoded.PixelFormat && info.FrameCount == decoded.Frames.Count && (info.HasPosterFrame == true) == (decoded.Poster is not null)), $"The full identification ({Describe(info)}) disagrees with the load ({decoded})");
            FuzzAssert.True(header.Value!.Width == decoded.Width && header.Value.Height == decoded.Height && header.Value.PixelFormat == decoded.PixelFormat, $"The header identification ({Describe(header.Value)}) disagrees with the load ({decoded})");
        }

        // Typed versus untyped. Floating-point samples that an integer format cannot store are rejected by the Rgba64 load,
        // never clipped, and the chunks of a QOI file whose header declares three channels can encode alpha, which the
        // default pixel format of the file (Rgb24) does not drop
        var rejectsFloatingPointSamples = eager.Succeeded && PixelFormats.IsFloatingPoint(eager.Value!.PixelFormat)
            && typed.Exception is UnsupportedImageFeatureException { Feature: "Not-a-number samples" or "Out-of-range samples" };
        var rejectsQoiAlpha = detected == ImageFormat.Qoi && header.Value?.PixelFormat == PixelFormat.Rgb24 && typed.Succeeded
            && eager.Exception is UnsupportedImageFeatureException { Feature: "Alpha removal" };
        if (!rejectsFloatingPointSamples && !rejectsQoiAlpha && !IsLiveAllocationLimit(eager.Exception) && !IsLiveAllocationLimit(typed.Exception))
        {
            FuzzAssert.True(eager.Succeeded == typed.Succeeded, $"The load {Describe(eager.Exception)}, the Rgba64 load {Describe(typed.Exception)}");
        }

        if (eager.Succeeded && typed.Succeeded)
        {
            FuzzAssert.Equal(eager.Value!.Frames.Count, typed.Value!.Frames.Count, "The frame counts of the load and of the Rgba64 load");
        }

        // Eager versus sequential: the reader does not keep every frame alive, so only the live-allocation limit may differ
        if (isReadSequentially)
        {
            if (typed.Succeeded && sequential.Succeeded)
            {
                FuzzAssert.True(typed.Value!.Matches(sequential.Value!), $"The Rgba64 load ({typed.Value}) differs from the reader ({sequential.Value})");
            }
            else if (typed.Succeeded)
            {
                FuzzAssert.True(IsLiveAllocationLimit(sequential.Exception), $"The Rgba64 load succeeds ({typed.Value}) but the reader {Describe(sequential.Exception)}");
            }
            else if (sequential.Succeeded)
            {
                FuzzAssert.True(IsLiveAllocationLimit(typed.Exception), $"The Rgba64 load {Describe(typed.Exception)} but the reader ends cleanly after {sequential.Value}");
            }
        }

        CheckCollection(input, detected, eager, full);

        // The decoding options (DecoderChecks.Options.cs)
        if (eager.Succeeded)
        {
            CheckOptions(input, detected, eager.Value!);
        }

        if (detected is ImageFormat.Jpeg or ImageFormat.JpegXl)
        {
            CheckTranscoding(input, detected);
        }

        if (detected == ImageFormat.OpenExr)
        {
            CheckOpenExrOptions(input, eager);
        }

        var parity = 0;
        foreach (var value in input)
        {
            parity ^= value;
        }

        if ((parity & 1) == 0)
        {
            CheckLargeSizes(input);
        }
    }

    /// <summary>
    /// Decodes an input with the default limits of the sizes and a small live-allocation limit: only documented exceptions, a
    /// failed header identification means no load succeeds, and a load has the size of the identification.
    /// </summary>
    private static void CheckLargeSizes(byte[] input)
    {
        var header = Run(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = LargeSizeConfiguration, Mode = ImageIdentifyMode.Header }));
        _ = Run(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = LargeSizeConfiguration, Mode = ImageIdentifyMode.FullScan }));
        var eager = Run(() =>
        {
            using var image = Image.Load(input, LargeSizeDecodeOptions);
            return DecodedSummary.Capture(image);
        });
        var typed = Run(() =>
        {
            using var image = Image.Load<Rgba64>(input, LargeSizeDecodeOptions);
            return DecodedSummary.Capture(image);
        });
        foreach (var (name, outcome) in new[] { ("load", eager), ("Rgba64 load", typed) })
        {
            if (header.Exception is not null)
            {
                FuzzAssert.False(outcome.Succeeded, $"With the default size limits, the header identification fails ({Describe(header.Exception)}) but the {name} succeeds");
            }
            else if (outcome.Value is { } decoded)
            {
                FuzzAssert.True(header.Value!.Width == decoded.Width && header.Value.Height == decoded.Height, $"With the default size limits, the header identification ({Describe(header.Value)}) disagrees with the {name} ({decoded})");
            }
        }
    }

    private static void CheckCollection(byte[] input, ImageFormat detected, Outcome<DecodedSummary> eager, Outcome<ImageInfo> full)
    {
        var fromSpan = CollectionSummary.Load(() => ImageCollection.Load(input, Configuration), reverse: (input.Length & 16) != 0);
        using (var stream = new ShortReadStream(input, maxBytesPerRead: (input.Length & 1) != 0 ? 1 + (input.Length % 7) : 0, seekable: true))
        {
            var fromStream = CollectionSummary.Load(() => ImageCollection.Load(stream, Configuration), reverse: (input.Length & 16) != 0);
            FuzzAssert.True(fromSpan.ToString() == fromStream.ToString() || fromSpan.Exception is ImageResourceLimitException { Kind: ImageResourceLimitKind.EncodedBytes }, $"The collection loaded from a span is {fromSpan}, from a stream {fromStream}");
        }

        var isCollection = detected is ImageFormat.Tiff or ImageFormat.Ico or ImageFormat.Cur;
        switch (fromSpan.Exception)
        {
            case null:
                FuzzAssert.True(isCollection, $"A {detected} input is loaded as a collection {fromSpan}");
                break;

            case not UnsupportedImageFeatureException when !isCollection:
                FuzzAssert.Fail($"A {detected} input is rejected as a collection with {Describe(fromSpan.Exception)} instead of UnsupportedImageFeatureException");
                break;

            default:
                FuzzAssert.False(isCollection && eager.Succeeded && full.Succeeded, $"The load succeeds ({eager.Value}) but the collection {Describe(fromSpan.Exception)}");
                break;
        }

        // The collection and the full identification walk the same structure: every entry
        if (isCollection && fromSpan.Exception is not ImageResourceLimitException && full.Exception is not ImageResourceLimitException)
        {
            FuzzAssert.True(fromSpan.Succeeded == full.Succeeded, $"The full identification {Describe(full.Exception)} but the collection {Describe(fromSpan.Exception)}");
        }

        if (fromSpan.Exception is not null)
            return;

        FuzzAssert.Equal(detected, fromSpan.Format, "The format of the collection");
        if (full.Value?.CollectionEntryCount is { } count)
        {
            FuzzAssert.Equal(count, fromSpan.Entries.Count, "The entry count of the identification and of the collection");
        }

        if (fromSpan.Entries.Count == 0)
        {
            FuzzAssert.False(eager.Succeeded, $"The load succeeds ({eager.Value}) but the collection has no entry");
            return;
        }

        // The default entry: the first page, or the largest representation (then the deepest, which the description of an
        // entry does not tell apart from the other representations of that size)
        var largest = fromSpan.Entries.Max(entry => (long)entry.Width * entry.Height);
        List<int> candidates = detected is ImageFormat.Tiff ? [0] : [.. Enumerable.Range(0, fromSpan.Entries.Count).Where(index => (long)fromSpan.Entries[index].Width * fromSpan.Entries[index].Height == largest)];
        if (candidates.Exists(index => index >= MaxDecodedEntries))
            return;

        if (eager.Succeeded)
        {
            var decoded = eager.Value!;
            FuzzAssert.True(candidates.Exists(index => fromSpan.Entries[index].Decoded is { } entry && entry.Width == decoded.Width && entry.Height == decoded.Height && entry.PixelFormat == decoded.PixelFormat && entry.Frame.PixelHash == decoded.Frames[0].PixelHash), $"The load ({decoded}) is none of the entries {string.Join(", ", candidates)} of the collection {fromSpan}");
        }
        else if (candidates.Count == 1 && !IsLiveAllocationLimit(eager.Exception))
        {
            FuzzAssert.True(fromSpan.Entries[candidates[0]].Decoded is null, $"The load {Describe(eager.Exception)} but the entry {candidates[0]} of the collection decodes ({fromSpan})");
        }
    }

    private static DecodedSummary ReadAll(byte[] input)
    {
        var shortReads = (input.Length & 1) != 0;
        var useInto = (input.Length & 2) != 0;
        var readRefinements = (input.Length & 4) != 0;
        var readPoster = (input.Length & 8) == 0;
        using var stream = new ShortReadStream(input, maxBytesPerRead: shortReads ? 1 + (input.Length >> 4) % 7 : 0, seekable: !shortReads);
        using var reader = Image.OpenReader<Rgba64>(stream, ReaderOptions);
        var info = reader.Info;
        FrameSummary? poster = null;
        if (readPoster && info.HasPosterFrame == true)
        {
            using var posterImage = reader.ReadPosterFrame();
            poster = posterImage is null ? null : FrameSummary.Capture(posterImage.Frames[0]);
        }

        var frames = new List<FrameSummary>();
        if (readRefinements)
        {
            ReadRefinements(reader, frames);
        }

        Image<Rgba64>? destination = null;
        try
        {
            while (true)
            {
                if (useInto && destination is not null)
                {
                    if (!reader.ReadFrameInto(destination))
                        break;

                    frames.Add(FrameSummary.Capture(destination.Frames[0]));
                    continue;
                }

                var frame = reader.ReadFrame();
                if (frame is null)
                    break;

                frames.Add(FrameSummary.Capture(frame.Frames[0]));
                if (useInto)
                {
                    destination = frame;
                }
                else
                {
                    frame.Dispose();
                }
            }
        }
        finally
        {
            destination?.Dispose();
        }

        FuzzAssert.Equal(frames.Count, reader.FramesRead, "The number of frames the reader reports");

        // When the poster is not requested, the load still reports it: the reader skipped it
        return new DecodedSummary(info.Width, info.Height, PixelFormat.Rgba64, frames, readPoster ? poster : null, comparePoster: readPoster);
    }

    /// <summary>Reads every frame through every rendering of it, coarse ones included: the last one is the frame of the load.</summary>
    private static void ReadRefinements(ImageReader<Rgba64> reader, List<FrameSummary> frames)
    {
        using var destination = new Image<Rgba64>(reader.Info.Width, reader.Info.Height);
        while (true)
        {
            FrameRefinement? refinement;
            var renderings = 0;
            do
            {
                refinement = reader.ReadFrameRefinementInto(destination);
                FuzzAssert.True(refinement is null || (refinement.Downsampling >= 1 && refinement.CompletedPasses >= 0 && ++renderings <= 64), $"The refinement {renderings} has the downsampling {refinement?.Downsampling} and {refinement?.CompletedPasses} passes");
            }
            while (refinement is { IsFinal: false });

            if (refinement is null)
            {
                FuzzAssert.Equal(0, renderings, "The renderings of a frame that the reader ends without its final refinement");
                return;
            }

            frames.Add(FrameSummary.Capture(destination.Frames[0]));
        }
    }

    private static Outcome<T> Run<T>(Func<T> action)
        where T : class
    {
        try
        {
            return new Outcome<T>(action(), null);
        }
        catch (ImageException exception)
        {
            return new Outcome<T>(null, exception);
        }
    }

    private static bool IsHeifFamily(ImageFormat format) => format is ImageFormat.Avif or ImageFormat.Heic;

    private static bool IsLiveAllocationLimit(Exception? exception) => exception is ImageResourceLimitException { Kind: ImageResourceLimitKind.LiveAllocationBytes };

    private static string Describe(Exception? exception) => exception is null ? "succeeds" : $"throws {exception.GetType().Name}: {exception.Message}";

    private static string Describe(ImageInfo? info) => info is null ? "none" : FormattableString.Invariant($"{info.Format} {info.Width}x{info.Height} {info.PixelFormat} frames={info.FrameCount} poster={info.HasPosterFrame}");

    private sealed record Outcome<T>(T? Value, Exception? Exception)
        where T : class
    {
        public bool Succeeded => Exception is null;
    }

    /// <summary>What a collection describes and decodes, comparable as text.</summary>
    private sealed class CollectionSummary
    {
        public Exception? Exception { get; private init; }

        public ImageFormat Format { get; private init; }

        public bool Succeeded => Exception is null;

        public List<EntrySummary> Entries { get; } = [];

        /// <summary>Loads a collection and decodes its first entries, from the last one when <paramref name="reverse"/> is set.</summary>
        public static CollectionSummary Load(Func<ImageCollection> load, bool reverse)
        {
            ImageCollection collection;
            try
            {
                collection = load();
            }
            catch (ImageException exception)
            {
                return new CollectionSummary { Exception = exception };
            }

            using (collection)
            {
                var count = collection.Count;
                var decodedCount = Math.Min(count, MaxDecodedEntries);
                var outcomes = new (DecodedEntry? Decoded, string? Error)[decodedCount];
                for (var i = 0; i < decodedCount; i++)
                {
                    var index = reverse ? decodedCount - 1 - i : i;
                    try
                    {
                        using var image = collection[index].Decode(DecodeOptions);
                        FuzzAssert.True(image.Frames.Count == 1 && image.PosterFrame is null && !image.IsAnimated, $"The entry {index} decodes as {image.Frames.Count} frame(s), animated: {image.IsAnimated}");
                        outcomes[index] = (new DecodedEntry(image.Width, image.Height, image.PixelFormat, FrameSummary.Capture(image.Frames[0])), null);
                    }
                    catch (ImageException exception)
                    {
                        outcomes[index] = (null, exception.GetType().Name);
                    }
                }

                var result = new CollectionSummary { Format = collection.Format };
                for (var i = 0; i < count; i++)
                {
                    var entry = collection[i];
                    var description = FormattableString.Invariant($"{entry.Size.Width}x{entry.Size.Height} {entry.PixelFormat} {entry.ColorModel} {entry.BitsPerComponent} {entry.MayHaveTransparency} {entry.PayloadFormat} {entry.Hotspot}");
                    var (decoded, error) = i < decodedCount ? outcomes[i] : (null, "not decoded");
                    result.Entries.Add(new EntrySummary(entry.Size.Width, entry.Size.Height, description, decoded, error));
                }

                return result;
            }
        }

        public override string ToString()
            => Exception is not null ? Exception.GetType().Name : $"{Format} [{string.Join("; ", Entries)}]";
    }

    private sealed record EntrySummary(int Width, int Height, string Description, DecodedEntry? Decoded, string? Error)
    {
        public override string ToString() => $"{Description} -> {(Decoded is { } decoded ? $"{decoded.Width}x{decoded.Height} {decoded.PixelFormat} {decoded.Frame.PixelHash}" : Error)}";
    }

    private sealed record DecodedEntry(int Width, int Height, PixelFormat PixelFormat, FrameSummary Frame);

    private sealed record FrameSummary(int Width, int Height, FrameDuration Duration, string PixelHash)
    {
        public static FrameSummary Capture(ImageFrame frame)
        {
            var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
            frame.CopyPixelBytesTo(bytes);
            return new FrameSummary(frame.Width, frame.Height, frame.Metadata.Duration, Convert.ToHexString(SHA256.HashData(bytes))[..16]);
        }
    }

    private sealed class DecodedSummary(int width, int height, PixelFormat pixelFormat, IReadOnlyList<FrameSummary> frames, FrameSummary? poster, bool comparePoster)
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public PixelFormat PixelFormat { get; } = pixelFormat;

        public IReadOnlyList<FrameSummary> Frames { get; } = frames;

        public FrameSummary? Poster { get; } = poster;

        public bool ComparePoster { get; } = comparePoster;

        public static DecodedSummary Capture(Image image)
        {
            var frames = new List<FrameSummary>();
            foreach (var frame in image.Frames)
            {
                frames.Add(FrameSummary.Capture(frame));
            }

            return new DecodedSummary(image.Width, image.Height, image.PixelFormat, frames, image.PosterFrame is { } poster ? FrameSummary.Capture(poster) : null, comparePoster: true);
        }

        public bool Matches(DecodedSummary other)
        {
            if (Width != other.Width || Height != other.Height || PixelFormat != other.PixelFormat || !Frames.SequenceEqual(other.Frames))
                return false;

            return !ComparePoster || !other.ComparePoster || Equals(Poster, other.Poster);
        }

        public override string ToString()
            => FormattableString.Invariant($"{Width}x{Height} {PixelFormat}, {Frames.Count} frame(s) [{string.Join(", ", Frames.Select(frame => $"{frame.Duration}:{frame.PixelHash}"))}], poster {(ComparePoster ? Poster?.PixelHash ?? "none" : "not read")}");
    }

    /// <summary>A stream over bytes that returns at most a few bytes per read, and that can refuse to seek.</summary>
    internal sealed class ShortReadStream(byte[] data, int maxBytesPerRead, bool seekable) : Stream
    {
        private readonly MemoryStream _inner = new(data, writable: false);

        public override bool CanRead => true;

        public override bool CanSeek => seekable;

        public override bool CanWrite => false;

        public override long Length => seekable ? _inner.Length : throw new NotSupportedException();

        public override long Position
        {
            get => seekable ? _inner.Position : throw new NotSupportedException();
            set => _inner.Position = seekable ? value : throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) => _inner.Read(maxBytesPerRead > 0 && buffer.Length > maxBytesPerRead ? buffer[..maxBytesPerRead] : buffer);

        public override long Seek(long offset, SeekOrigin origin) => seekable ? _inner.Seek(offset, origin) : throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
