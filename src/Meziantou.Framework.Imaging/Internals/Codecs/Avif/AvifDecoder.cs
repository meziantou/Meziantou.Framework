namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the image of an AVIF file, or the images of its sequence: decodes the AV1 bitstream of each coded item or sample,
/// assembles the tiles of a grid, applies the film grain, converts the planes to pixels with the alpha plane, and writes the
/// rows that the clean aperture keeps to the frame sink.
/// </summary>
/// <remarks>
/// Memory: the data of the items or of the samples that are not decoded yet (the walker), the reference state of the AV1
/// decoders, the planes of the color image and of the alpha plane, and three rows, all charged to the operation scope. The
/// decoder of a coded item is released before the next one is decoded, except that the tiles of a large grid are decoded by
/// up to <see cref="ImageConfiguration.MaxDegreeOfParallelism"/> workers, each holding a decoder and the frame of its tile
/// until the tiles of its batch are copied; an image sequence keeps one decoder for the color images and one for the alpha
/// planes, whose state does not depend on the number of images.
/// </remarks>
internal sealed partial class AvifDecoder : HeifDecodeObserver
{
    private readonly ImageDecodeRequest _request;
    private readonly ImageCodecContext _context;
    private HeifStructureParser? _structure;
    private DecodedFrameSink? _sink;
    private Av1Decoder? _colorDecoder;
    private Av1Decoder? _alphaDecoder;
    private WebPPayloadBuffer? _colorSample;
    private WebPPayloadBuffer? _alphaSample;
    private bool _isMetadataUpdated;
    private int _metadataVersion;

    public AvifDecoder(ImageDecodeRequest request, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        _request = request;
        _context = context;
    }

    public override void OnHeaderComplete(HeifStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        _structure = structure;
        // An opaque 8-bit image loaded as Rgba32 is converted to Rgba32 rows, which the sink stores as they are, instead of Rgb24
        // rows that it would widen
        var source = structure.SourcePixelFormat is PixelFormat.Rgb24 && _request.PixelFormat is PixelFormat.Rgba32 ? PixelFormat.Rgba32 : structure.SourcePixelFormat;
        var canvas = _request.GetRegion(structure.CanvasSize, ImageFormat.Avif).Size;
        _sink = DecodedFrameSink.Create(_context, _request, ImageFormat.Avif, canvas, structure.PixelFormat, source, structure.Metadata.IccProfile);
    }

    public override void OnImageData(HeifStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        var plan = structure.Plan;
        var sink = _sink!;

        // Every row of an image that is not derived is written, or the decoding fails
        sink.BeginFrame(FrameDuration.Zero, isFullyWritten: plan.Root is null);
        if (plan.Root is { } root)
        {
            RenderDerivedImage(structure, plan, root);
            sink.UpdateMetadata(structure.Metadata);
            sink.EndImage();
            return;
        }

        // A region decodes the tiles of a grid that it needs, into planes that hold these tiles only, and the rows and the
        // AV1 tiles of an image that is not a grid that it needs
        var area = GetOutputArea(_request, plan.Crop, ImageFormat.Avif);
        var window = GetGridWindow(plan, area);
        using var color = DecodeImage(structure, plan.Color, window, GetDecodeWindow(plan, plan.Color, area));
        structure.SetBitstreamColorDescription(color.Format);
        using var alpha = plan.Alpha is null ? null : DecodeImage(structure, plan.Alpha, window, GetDecodeWindow(plan, plan.Alpha, area));
        var codedSize = window.GetCodedSize(plan.Color);
        codedSize = new Size(codedSize.Width, Math.Min(codedSize.Height, Math.Min(color.Height, alpha?.Height ?? int.MaxValue)));
        HeifFrameWriter.WriteFrame(_context, sink, structure, color, alpha, codedSize, window.ToPlanes(plan.Color, area));
        sink.UpdateMetadata(structure.Metadata);
        sink.EndImage();
    }

    // A temporal unit is one image: AV1 does not reorder the images that it outputs
    public override void OnSequenceSample(HeifStructureParser structure, WebPPayloadBuffer color, WebPPayloadBuffer? alpha)
    {
        ArgumentNullException.ThrowIfNull(color);
        _colorSample = color;
        _alphaSample = alpha;
    }

    public override bool TryWriteSequenceFrame(HeifStructureParser structure, FrameDuration duration, out bool proceed)
    {
        ArgumentNullException.ThrowIfNull(structure);
        proceed = true;
        if (_colorSample is not { } color)
            return false;

        var alpha = _alphaSample;
        _colorSample = null;
        _alphaSample = null;
        var movie = structure.Movie ?? throw new InvalidOperationException("The AVIF file is not an image sequence.");
        var sink = _sink!;
        sink.BeginFrame(duration);
        _colorDecoder ??= new Av1Decoder(_context.Scope, _context.Tracker) { MaxDegreeOfParallelism = _context.Configuration.EffectiveMaxDegreeOfParallelism };
        using var colorImage = DecodeSample(_colorDecoder, color, movie.Color);
        structure.SetBitstreamColorDescription(colorImage.Format);
        AvifPlanarImage? alphaImage = null;
        try
        {
            if (alpha is not null)
            {
                _alphaDecoder ??= new Av1Decoder(_context.Scope, _context.Tracker) { MaxDegreeOfParallelism = _context.Configuration.EffectiveMaxDegreeOfParallelism };
                alphaImage = DecodeSample(_alphaDecoder, alpha, movie.Alpha!);
            }

            HeifFrameWriter.WriteFrame(_context, sink, structure, colorImage, alphaImage, movie.Color.Size, GetOutputArea(_request, movie.Color.Crop, ImageFormat.Avif));
        }
        finally
        {
            alphaImage?.Dispose();
        }

        // The color description of the bitstream is known once the first image is decoded, and the metadata items once
        // their data went by
        if (!_isMetadataUpdated || _metadataVersion != structure.MetadataVersion)
        {
            sink.UpdateMetadata(structure.Metadata);
            _isMetadataUpdated = true;
            _metadataVersion = structure.MetadataVersion;
        }

        proceed = sink.EndImage();
        return true;
    }

    public override bool TrySkipSequenceFrame(HeifStructureParser structure, out bool proceed)
    {
        ArgumentNullException.ThrowIfNull(structure);
        proceed = true;
        if (_colorSample is not { } color)
            return false;

        var alpha = _alphaSample;
        _colorSample = null;
        _alphaSample = null;
        var movie = structure.Movie ?? throw new InvalidOperationException("The AVIF file is not an image sequence.");

        // An image that the edit list leaves out: it is decoded for the images that refer to it, and counts toward the
        // pixel limit like a frame of the bitstream that is not shown
        _colorDecoder ??= new Av1Decoder(_context.Scope, _context.Tracker) { MaxDegreeOfParallelism = _context.Configuration.EffectiveMaxDegreeOfParallelism };
        using var colorImage = DecodeSample(_colorDecoder, color, movie.Color);
        structure.SetBitstreamColorDescription(colorImage.Format);
        if (alpha is not null)
        {
            _alphaDecoder ??= new Av1Decoder(_context.Scope, _context.Tracker) { MaxDegreeOfParallelism = _context.Configuration.EffectiveMaxDegreeOfParallelism };
            using var alphaImage = DecodeSample(_alphaDecoder, alpha, movie.Alpha!);
        }

        var pixels = (long)movie.Color.Size.Width * movie.Color.Size.Height;
        _context.Tracker?.ChargeHiddenPixels(alpha is null ? pixels : 2 * pixels);
        return true;
    }

    public override Image GetResult()
    {
        var structure = _structure ?? throw new InvalidOperationException("The AVIF file was not decoded.");
        return _sink!.Build(structure.Metadata, structure.Animation);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sink?.Dispose();
            _sink = null;
            _colorDecoder?.Dispose();
            _colorDecoder = null;
            _alphaDecoder?.Dispose();
            _alphaDecoder = null;
            ReleaseKeptImages();
        }

        base.Dispose(disposing);
    }

    // Decodes the coded items of an image into planes of the size of the image, or of the tiles of the window of a region.
    // With several workers (ImageConfiguration.MaxDegreeOfParallelism), up to that many tiles of a grid are decoded at once,
    // each by a decoder of its own; the tiles are checked against each other and copied in the order
    // of the tiles, on one worker at a time or by several of them, so the planes and the errors are those of a sequential decoding.
    // An image that is not a grid is decoded down to the rows, and the AV1 tiles, that the decode window needs when it has one:
    // its planes hold these rows only
    private AvifPlanarImage DecodeImage(HeifStructureParser structure, HeifCodedImage image, HeifGridWindow window, Rectangle? decodeWindow = null)
    {
        AvifPlanarImage? result = null;
        var selection = !image.IsGrid || window.IsAll(image) ? null : window.GetTiles(image);
        var workers = HeifGridTiles.CreateWorkers(_context, image, selection?.Length ?? image.Tiles.Length);
        var canCopyTiles = HeifPlanarImage.CanCopyTiles(image);
        using var pending = new HeifPendingTiles<Av1FrameBuffer>(canCopyTiles ? workers : null, (frame, x, y) => CopyTile(frame, filmGrain: null, result!, x, y), static frame => frame.Release());
        try
        {
            if (!image.IsGrid)
            {
                ChargeDecoding(_context, structure, image, 0);
                var frame = DecodePreparedTile(image, PrepareTile(structure, image, 0), _context.Tracker, _context.Configuration.EffectiveMaxDegreeOfParallelism, decodeWindow);
                if (frame.Header.FilmGrain is null)
                {
                    try
                    {
                        return AvifPlanarImage.FromFrame(frame);
                    }
                    finally
                    {
                        frame.Release();
                    }
                }

                ConsumeTile(0, frame);
            }
            else
            {
                // The tiles decoded at once filter their frames on their own worker: the threads would multiply otherwise
                var filterWorkers = workers is null ? _context.Configuration.EffectiveMaxDegreeOfParallelism : 1;
                HeifGridTiles.Decode(
                    _context,
                    image,
                    index => ChargeDecoding(_context, structure, image, index),
                    index => PrepareTile(structure, image, index),
                    (tile, tracker) => DecodePreparedTile(image, tile, tracker, filterWorkers),
                    static frame => frame.Release(),
                    ConsumeTile,
                    canCopy: (_, _) => canCopyTiles,
                    copy: (from, to) =>
                    {
                        pending.Copy();
                        var (source, target) = (GetPosition(from), GetPosition(to));
                        result!.CopyTile(source.X, source.Y, target.X, target.Y, image.TileSize);
                    },
                    workers,
                    selection: selection);
                pending.Copy();
            }

            var planes = result!;
            result = null;
            return planes;
        }
        finally
        {
            result?.Dispose();
        }

        // The position of a tile in the planes
        (int X, int Y) GetPosition(int index)
            => (((index % image.Columns) - window.FirstColumn) * image.TileSize.Width, ((index / image.Columns) - window.FirstRow) * image.TileSize.Height);

        // Copies a tile to the planes, and releases it: at once with the next ones when the workers share the copy
        void ConsumeTile(int index, Av1FrameBuffer frame)
        {
            var isPending = false;
            try
            {
                if (result is not null && !result.Sequence.IsSameSequence(frame.Sequence))
                    throw AvifBinding.Instance.Invalid("the tiles of a grid do not have the same sequence header.");

                // The planes hold whole tiles: the tiles of the last row and column may exceed the image. An image that is not a
                // grid holds the rows of its frame, which a decode window may limit
                result ??= workers is null ? CreatePlanes() : workers.Allocate(CreatePlanes);
                var (x, y) = GetPosition(index);
                if (frame.Header.FilmGrain is { } filmGrain)
                {
                    CopyTile(frame, filmGrain, result, x, y);
                    return;
                }

                isPending = true;
                pending.Add(frame, x, y);
            }
            finally
            {
                if (!isPending)
                {
                    frame.Release();
                }
            }

            AvifPlanarImage CreatePlanes()
                => AvifPlanarImage.Create(_context.Scope, frame.Sequence, window.Columns * image.TileSize.Width, image.IsGrid ? window.Rows * image.TileSize.Height : frame.DecodedHeight);
        }
    }

    // The area of an image that is not a grid that a region needs, when the request has a region and the image has the size
    // of the color image (an alpha plane may be smaller)
    private Rectangle? GetDecodeWindow(HeifImagePlan plan, HeifCodedImage image, Rectangle area)
        => _request.Region is not null && !image.IsGrid && image.Size == plan.Color.Size ? area : null;

    // Reads the data of a coded item, on one thread at a time
    private PreparedTile PrepareTile(HeifStructureParser structure, HeifCodedImage image, int index)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        structure.GetItemBuffer(image.Tiles[index], out var data, out var length);
        return new PreparedTile(data, length, image.OperatingPoints[index], image.Layers[index]);
    }

    // Decodes a prepared coded item and checks its frame against the file. It uses no state of the decoder: the tiles of a
    // grid are decoded on several threads.
    private Av1FrameBuffer DecodePreparedTile(HeifCodedImage image, in PreparedTile tile, InputResourceTracker tracker, int maxDegreeOfParallelism, Rectangle? decodeWindow = null)
    {
        var frame = DecodeCodedItem(tile, tracker, maxDegreeOfParallelism, decodeWindow);
        try
        {
            // A frame decoded for a window holds its first rows only
            var plane = frame.GetPlane(0);
            HeifStructureParser.EnsureMatchesConfiguration(image, AvifBinding.ToBitstreamFormat(frame.Sequence));
            if (plane.Width != image.TileSize.Width || frame.Header.FrameHeight != image.TileSize.Height)
                throw AvifBinding.Instance.Invalid("the size of an AV1 image does not match its 'ispe' property.");
        }
        catch
        {
            frame.Release();
            throw;
        }

        return frame;
    }

    // Decodes the temporal unit of an image of a sequence: the decoder keeps the frames that the next images refer to
    private AvifPlanarImage DecodeSample(Av1Decoder decoder, WebPPayloadBuffer sample, HeifTrack track)
    {
        decoder.SetInput(sample.Data, 0, sample.Length);
        var frame = decoder.DecodeNextOutputFrame(_context.CancellationToken) ?? throw AvifBinding.Instance.Invalid("a sample of the image sequence has no image.");
        try
        {
            if (decoder.DecodeNextOutputFrame(_context.CancellationToken) is { } extra)
            {
                extra.Release();
                throw AvifBinding.Instance.Invalid("a sample of the image sequence has several images.");
            }

            HeifStructureParser.EnsureMatchesConfiguration(AvifBinding.Instance, track, AvifBinding.ToBitstreamFormat(frame.Sequence));
            var plane = frame.GetPlane(0);
            if (plane.Width != track.Size.Width || plane.Height != track.Size.Height)
                throw AvifBinding.Instance.Unsupported("An image of the AVIF sequence does not have the size of the sequence.", "image size changes inside a sequence");

            var filmGrain = frame.Header.FilmGrain;
            if (filmGrain is null)
                return AvifPlanarImage.FromFrame(frame);

            AvifPlanarImage? result = null;
            try
            {
                result = AvifPlanarImage.Create(_context.Scope, frame.Sequence, plane.Width, plane.Height);
                CopyTile(frame, filmGrain, result, 0, 0);
                var image = result;
                result = null;
                return image;
            }
            finally
            {
                result?.Dispose();
            }
        }
        finally
        {
            frame.Release();
        }
    }

    // Decodes the frame of a coded item: the reference state of the decoder is released, the frame is kept by the caller.
    // A layered item holds a frame per spatial layer: the frame of the selected layer is the image, or the frame of the
    // highest layer of the operating point, which the lower layers only help to decode or to show progressively
    // With a decode window, an item that is not a single shown intra frame is decoded again, whole.
    private Av1FrameBuffer DecodeCodedItem(in PreparedTile tile, InputResourceTracker tracker, int maxDegreeOfParallelism, Rectangle? decodeWindow = null)
    {
        if (decodeWindow is not null)
        {
            try
            {
                return DecodeCodedItemCore(tile, tracker, maxDegreeOfParallelism, decodeWindow);
            }
            catch (DecodeWindowNotApplicableException)
            {
            }
        }

        return DecodeCodedItemCore(tile, tracker, maxDegreeOfParallelism, decodeWindow: null);
    }

    private Av1FrameBuffer DecodeCodedItemCore(in PreparedTile tile, InputResourceTracker tracker, int maxDegreeOfParallelism, Rectangle? decodeWindow)
    {
        var layer = tile.Layer;
        using var decoder = new Av1Decoder(_context.Scope, tracker, tile.OperatingPoint) { MaxDegreeOfParallelism = maxDegreeOfParallelism, DecodeWindow = decodeWindow };
        if (layer is { } selected)
            decoder.MaxSpatialLayer = selected;

        decoder.SetInput(tile.Data, 0, tile.Length);
        var frame = decoder.DecodeNextOutputFrame(_context.CancellationToken) ?? throw AvifBinding.Instance.Invalid("an AV1 image has no frame.");
        if (layer is not null && decoder.OutputSpatialId != layer)
        {
            frame.Release();
            throw AvifBinding.Instance.Invalid("the bitstream of an AV1 image does not have the layer that the image selects.");
        }

        return frame;
    }

    private void CopyTile(Av1FrameBuffer frame, Av1FilmGrainParameters? filmGrain, AvifPlanarImage destination, int x, int y)
    {
        var sequence = frame.Sequence;
        var luma = frame.GetPlane(0);
        if (filmGrain is null)
        {
            for (var plane = 0; plane < frame.PlaneCount; plane++)
            {
                var subX = plane > 0 ? sequence.SubsamplingX : 0;
                var subY = plane > 0 ? sequence.SubsamplingY : 0;
                var source = frame.GetPlane(plane);
                var target = destination.GetPlane(plane);
                for (var row = 0; row < source.Height; row++)
                {
                    source.GetRow(row).CopyTo(target.Samples[((((y >> subY) + row) * target.Stride) + (x >> subX))..]);
                }
            }

            return;
        }

        using var grain = new Av1FilmGrain(_context.Scope, sequence, filmGrain, luma.Width, luma.Height);
        var targetY = destination.GetPlane(0);
        for (var stripe = 0; stripe < grain.StripeCount; stripe++)
        {
            var lumaRows = targetY.Samples[(((y + (stripe * Av1FilmGrain.StripeHeight)) * targetY.Stride) + x)..];
            Span<ushort> uRows = default;
            Span<ushort> vRows = default;
            var chromaStride = 0;
            if (frame.PlaneCount > 1)
            {
                var targetU = destination.GetPlane(1);
                var targetV = destination.GetPlane(2);
                chromaStride = targetU.Stride;
                var offset = ((((y >> sequence.SubsamplingY) + (stripe << (5 - sequence.SubsamplingY))) * chromaStride) + (x >> sequence.SubsamplingX));
                uRows = targetU.Samples[offset..];
                vRows = targetV.Samples[offset..];
            }

            grain.ApplyStripe(frame, stripe, lumaRows, targetY.Stride, uRows, vRows, chromaStride);
        }
    }

    // A coded item whose data are read: its decoding needs nothing else
    private readonly record struct PreparedTile(byte[] Data, int Length, int OperatingPoint, int? Layer);
}
