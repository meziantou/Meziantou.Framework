using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the image of an HEIC file, or the images of its sequence: decodes the HEVC bitstream of each coded item or
/// sample with the parameter sets of its configuration record, assembles the tiles of a grid, converts the planes to pixels
/// with the alpha plane, and writes the rows that the clean aperture keeps to the frame sink.
/// </summary>
/// <remarks>
/// Memory: the data of the items or of the samples that are not decoded yet (the walker), the decoded picture buffer of the
/// HEVC decoders, the planes of the color image and of the alpha plane, and three rows, all charged to the operation scope.
/// The planes of a grid without alpha plane hold one row of tiles: its rows are converted before the next row is decoded.
/// The decoder of a coded item is released before the next one is decoded, except that the tiles of a large grid are decoded
/// by up to <see cref="ImageConfiguration.MaxDegreeOfParallelism"/> workers, each holding a decoder and the picture of its
/// tile until the tiles of its batch are copied (the substreams of a picture that is not decoded by such a worker, its
/// tiles and its rows of the wavefront, are decoded by up to that many workers, <see cref="HevcDecoder.MaxDegreeOfParallelism"/>);
/// an image sequence keeps one decoder for the color
/// images and one for the alpha planes, and the pictures that they output before their turn: the samples are in decoding
/// order and the images are written in presentation order, so the pictures that wait are bounded by the size of the decoded
/// picture buffer, whatever the number of images.
/// </remarks>
internal sealed class HeicDecoder : HeifDecodeObserver
{
    // The tiles of a grid that is converted one row of tiles at a time are at least as high as the rows that a row of tiles
    // keeps for the next one
    private const int MinBandTileHeight = 4 * HeicPlanarImage.BandOverlap;

    private readonly ImageDecodeRequest _request;
    private readonly ImageCodecContext _context;
    private readonly Queue<HevcPicture> _colorPictures = new();
    private readonly Queue<HevcPicture> _alphaPictures = new();
    private HeifStructureParser? _structure;
    private DecodedFrameSink? _sink;
    private HevcDecoder? _colorDecoder;
    private HevcDecoder? _alphaDecoder;
    private readonly Dictionary<(int Offset, int Length), ItemTemplate> _itemTemplates = [];
    private readonly List<(int Offset, int Length)> _finishedItemTemplates = [];
    private HeifCodedImage? _itemTemplateImage;
    private Dictionary<(int Offset, int Length), int>? _itemTemplateLastUses;
    private HeifBitstreamFormat? _identifiedColorFormat;
    private HeifBitstreamFormat? _identifiedAlphaFormat;
    private bool _isMetadataUpdated;
    private int _metadataVersion;

    public HeicDecoder(ImageDecodeRequest request, ImageCodecContext context)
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
        var canvas = _request.GetRegion(structure.CanvasSize, ImageFormat.Heic).Size;
        _sink = DecodedFrameSink.Create(_context, _request, ImageFormat.Heic, canvas, structure.PixelFormat, structure.SourcePixelFormat, structure.Metadata.IccProfile);
    }

    public override void OnImageData(HeifStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        var plan = structure.Plan;
        var sink = _sink!;
        sink.BeginFrame(FrameDuration.Zero);
        if (_request.Region is null && plan.Alpha is null && plan.Color.IsGrid && plan.Color.TileSize.Height >= MinBandTileHeight)
        {
            DecodeGridByTileRows(structure, plan.Color, sink, plan.Crop);
        }
        else
        {
            // A region decodes the tiles of a grid that it needs, into planes that hold these tiles only, and the rows of an
            // image that is not a grid that it needs
            var area = GetOutputArea(_request, plan.Crop, ImageFormat.Heic);
            var window = GetGridWindow(plan, area);
            using var color = DecodeImage(structure, plan.Color, window, GetDecodeWindow(plan.Color, area));
            structure.SetBitstreamColorDescription(color.Format);
            using var alpha = plan.Alpha is null ? null : DecodeImage(structure, plan.Alpha, window, GetDecodeWindow(plan.Alpha, area));
            var codedSize = window.GetCodedSize(plan.Color);
            codedSize = new Size(codedSize.Width, Math.Min(codedSize.Height, Math.Min(color.Height, alpha?.Height ?? int.MaxValue)));
            HeifFrameWriter.WriteFrame(_context, sink, structure, color, alpha, codedSize, window.ToPlanes(plan.Color, area));
        }

        sink.UpdateMetadata(structure.Metadata);
        sink.EndImage();
    }

    // The samples are in decoding order: a picture is output once the pictures that precede it in output order are decoded
    public override void OnSequenceSample(HeifStructureParser structure, WebPPayloadBuffer color, WebPPayloadBuffer? alpha)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(color);
        var movie = structure.Movie ?? throw new InvalidOperationException("The HEIC file is not an image sequence.");
        _colorDecoder ??= CreateDecoder(movie.Color, color, out _identifiedColorFormat);
        DecodeSample(_colorDecoder, color, movie.Color, _colorPictures);
        if (alpha is not null)
        {
            _alphaDecoder ??= CreateDecoder(movie.Alpha!, alpha, out _identifiedAlphaFormat);
            DecodeSample(_alphaDecoder, alpha, movie.Alpha!, _alphaPictures);
        }
    }

    public override void OnSequenceEnd(HeifStructureParser structure)
    {
        if (_colorDecoder is { } color)
        {
            color.EndOfSequence();
            Drain(color, _colorPictures);
        }

        if (_alphaDecoder is { } alpha)
        {
            alpha.EndOfSequence();
            Drain(alpha, _alphaPictures);
        }
    }

    public override bool TryWriteSequenceFrame(HeifStructureParser structure, FrameDuration duration, out bool proceed)
    {
        ArgumentNullException.ThrowIfNull(structure);
        proceed = true;
        var movie = structure.Movie ?? throw new InvalidOperationException("The HEIC file is not an image sequence.");
        if (_colorPictures.Count is 0 || (movie.Alpha is not null && _alphaPictures.Count is 0))
            return false;

        var sink = _sink!;
        sink.BeginFrame(duration);
        using var colorImage = ToSequenceImage(_colorPictures.Dequeue(), movie.Color, ref _identifiedColorFormat);
        structure.SetBitstreamColorDescription(colorImage.Format);
        using var alphaImage = movie.Alpha is null ? null : ToSequenceImage(_alphaPictures.Dequeue(), movie.Alpha, ref _identifiedAlphaFormat);
        HeifFrameWriter.WriteFrame(_context, sink, structure, colorImage, alphaImage, movie.Color.Size, GetOutputArea(_request, movie.Color.Crop, ImageFormat.Heic));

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

    public override Image GetResult()
    {
        var structure = _structure ?? throw new InvalidOperationException("The HEIC file was not decoded.");
        return _sink!.Build(structure.Metadata, structure.Animation);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sink?.Dispose();
            _sink = null;
            ReleasePictures(_colorPictures);
            ReleasePictures(_alphaPictures);
            _colorDecoder?.Dispose();
            _colorDecoder = null;
            _alphaDecoder?.Dispose();
            _alphaDecoder = null;
            foreach (var template in _itemTemplates.Values)
            {
                template.Dispose();
            }

            _itemTemplates.Clear();
        }

        base.Dispose(disposing);
    }

    private static void ReleasePictures(Queue<HevcPicture> pictures)
    {
        while (pictures.TryDequeue(out var picture))
        {
            picture.Release();
        }
    }

    // The rows of an image that is not a grid that a region needs: the area of the coded image, when the request has a region
    // and the image has the size of the color image (an alpha plane may be smaller)
    private Rectangle? GetDecodeWindow(HeifCodedImage image, Rectangle area)
        => _request.Region is not null && !image.IsGrid && image.Size == _structure!.Plan.Color.Size ? area : null;

    // Decodes the coded items of an image into planes of the size of the image, or of the tiles of the window of a region.
    // An image that is not a grid is decoded down to the rows that the decode window needs, when it has one: its planes hold
    // these rows only
    private HeicPlanarImage DecodeImage(HeifStructureParser structure, HeifCodedImage image, HeifGridWindow window, Rectangle? decodeWindow = null)
    {
        if (!image.IsGrid)
        {
            ChargeDecoding(_context, structure, image, 0);
            var picture = DecodePreparedTile(image, PrepareTile(structure, image, 0), _context.Tracker, GetItemWorkerCount(image, image.Tiles.Length), out var format, decodeWindow);
            return HeicPlanarImage.FromPicture(_context.Scope, picture, format);
        }

        HeicPlanarImage? result = null;
        var canCopyTiles = HeifPlanarImage.CanCopyTiles(image);
        using var pending = new PendingTiles(canCopyTiles ? _context.Configuration.EffectiveMaxDegreeOfParallelism : 1);
        try
        {
            DecodeTiles(structure, image, (i, picture, format) =>
            {
                var (x, y) = GetPosition(i);
                pending.Add(picture, x, y);

                // The planes hold whole tiles: the tiles of the last row and column may exceed the image
                result ??= HeicPlanarImage.Create(_context.Scope, format, window.Columns * image.TileSize.Width, window.Rows * image.TileSize.Height);
            },
            endBatch: () => pending.CopyTo(result),
            canCopy: (_, _) => canCopyTiles,
            copy: (from, to, _) =>
            {
                pending.CopyTo(result);
                var (source, target) = (GetPosition(from), GetPosition(to));
                result!.CopyTile(source.X, source.Y, target.X, target.Y, image.TileSize);
            },
            window.IsAll(image) ? null : window.GetTiles(image));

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
    }

    // Decodes the tiles of a grid without alpha plane and writes the rows of the image as soon as the rows of tiles that
    // their conversion reads are decoded: the planes hold one row of tiles, and the last rows of the one above, which the
    // chroma of the last rows of the row above reads. The errors happen in the order of the decoding of the whole image
    // before its conversion: those of the conversion are thrown once every tile is decoded.
    private void DecodeGridByTileRows(HeifStructureParser structure, HeifCodedImage image, DecodedFrameSink sink, Rectangle crop)
    {
        HeicPlanarImage? band = null;
        HeifFrameWriter? writer = null;
        ExceptionDispatchInfo? conversionError = null;
        var tileHeight = image.TileSize.Height;
        var nextRow = 0;
        var canCopyTiles = HeifPlanarImage.CanCopyTiles(image);
        var workers = _context.Configuration.EffectiveMaxDegreeOfParallelism;
        using var pending = new PendingTiles(canCopyTiles ? workers : 1);
        try
        {
            DecodeTiles(structure, image, (i, picture, format) =>
            {
                var tileRow = i / image.Columns;
                pending.Add(picture, i % image.Columns * image.TileSize.Width, tileRow * tileHeight);
                band ??= HeicPlanarImage.CreateBand(_context.Scope, format, image.Columns * image.TileSize.Width, image.Rows * tileHeight, tileHeight);
                if (i % image.Columns is 0)
                {
                    band.BeginTileRow(tileRow * tileHeight);
                }

                EndTile(i, format);
            },
            endBatch: () => pending.CopyTo(band),

            // The band holds the tiles of one row
            canCopy: (from, to) => canCopyTiles && from / image.Columns == to / image.Columns,
            copy: (from, to, format) =>
            {
                pending.CopyTo(band);
                var y = to / image.Columns * tileHeight;
                band!.CopyTile(from % image.Columns * image.TileSize.Width, y, to % image.Columns * image.TileSize.Width, y, image.TileSize);
                EndTile(to, format);
            });

            structure.SetBitstreamColorDescription(band!.Format);
            conversionError?.Throw();

            // Writes the rows of the image that the last tile of a row of tiles completes
            void EndTile(int i, in HeifBitstreamFormat format)
            {
                if (i % image.Columns != image.Columns - 1)
                    return;

                pending.CopyTo(band);
                if (conversionError is not null)
                    return;

                // The chroma of the last two luma rows of a row of tiles may be interpolated with the first chroma row of the
                // next row of tiles, when it is subsampled vertically
                var tileRow = i / image.Columns;
                var end = tileRow == image.Rows - 1 ? crop.Height : Math.Min(crop.Height, ((tileRow + 1) * tileHeight) - (format.SubsamplingY is 0 ? 0 : HeicPlanarImage.BandOverlap) - crop.Y);
                if (end <= nextRow)
                    return;

                try
                {
                    writer ??= new HeifFrameWriter(_context, structure, format, alpha: null, image.Size, crop);
                    writer.WriteRows(sink, band, alpha: null, nextRow, end, workers);
                    nextRow = end;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    conversionError = ExceptionDispatchInfo.Capture(ex);
                }
            }
        }
        finally
        {
            writer?.Dispose();
            band?.Dispose();
        }
    }

    // Decodes the tiles of a grid and hands their pictures to consume, on the calling thread and in the order of the tiles:
    // consume owns each picture, which is released when endBatch returns at the latest, and copy places a tile whose item was already placed (HeifGridTiles). With several workers (ImageConfiguration.MaxDegreeOfParallelism), up to that many
    // consecutive tiles that share a configuration record are decoded at once: the decoders of a batch copy the parameter
    // sets of the same template. The pictures, the checks and the errors are those of a sequential decoding.
    private void DecodeTiles(HeifStructureParser structure, HeifCodedImage image, Action<int, HevcPicture, HeifBitstreamFormat> consume, Action endBatch, Func<int, int, bool> canCopy, Action<int, int, HeifBitstreamFormat> copy, int[]? selection = null)
    {
        HeifBitstreamFormat? first = null;
        var itemWorkers = GetItemWorkerCount(image, selection?.Length ?? image.Tiles.Length);
        HeifGridTiles.Decode(
            _context,
            image,
            index => ChargeDecoding(_context, structure, image, index),
            index => PrepareTile(structure, image, index),
            (tile, tracker) => new DecodedTile(DecodePreparedTile(image, tile, tracker, itemWorkers, out var format), format),
            static tile => tile.Picture.Release(),
            (index, tile) =>
            {
                if (first is { } expected && expected != tile.Format)
                {
                    tile.Picture.Release();
                    throw CreateMixedTileFormatsException();
                }

                first ??= tile.Format;
                consume(index, tile.Picture, tile.Format);
            },
            canCopy,
            (from, to) =>
            {
                copy(from, to, first!.Value);
                FinishItemTemplate(image, to);
            },
            (start, index) => image.ConfigurationRecords[start] == image.ConfigurationRecords[index],
            endBatch,
            selection);
    }

    // The workers of the HEVC decoder of a coded item: the configured number, unless the tiles of a grid are decoded by
    // several workers, which already share the threads
    private int GetItemWorkerCount(HeifCodedImage image, int tileCount)
        => HeifGridTiles.GetWorkerCount(_context, image, tileCount) is 1 ? _context.Configuration.EffectiveMaxDegreeOfParallelism : 1;

    private static InvalidImageContentException CreateMixedTileFormatsException() => HeicBinding.Instance.Invalid("the tiles of a grid do not have the same sample format.");

    // Reads what the decoding of a coded item needs from the structure parser, on the calling thread
    private PreparedTile PrepareTile(HeifStructureParser structure, HeifCodedImage image, int index)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        structure.GetItemBuffer(image.Tiles[index], out var data, out var length);
        var configuration = structure.GetConfigurationRecord(image, index);
        var template = GetItemTemplate(image, index, configuration);
        var lengthSize = HeicConfigurationRecord.GetNalUnitLengthSize(configuration);

        // What the identification of the file checks: the sequence parameter set of the configuration record, or else the
        // first one of the data. The parameter set of the picture, checked by DecodePreparedTile, is another one when the
        // data replace the one of the record.
        var identified = template.Format ?? HeicBinding.ReadDataBitstreamFormat(_context.Scope, lengthSize, data.AsSpan(0, length));
        HeifStructureParser.EnsureMatchesConfiguration(image, identified);
        return new PreparedTile(data, length, lengthSize, identified, template.Decoder);
    }

    // The parameter sets of a configuration record, and its sequence parameter set, are read once for the items that share
    // it: the tiles of a grid would otherwise each pay for the whole record, whose size is not bounded by the size of a tile,
    // even when the tiles of two records alternate. A template is kept until the last tile that uses it is decoded: the
    // template of a record whose last tile was prepared is released when another record is needed, since the tiles of a
    // batch share one record
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The template is kept by the decoder, which disposes it.")]
    private ItemTemplate GetItemTemplate(HeifCodedImage image, int index, ReadOnlySpan<byte> configuration)
    {
        var record = image.ConfigurationRecords[index];
        if (!ReferenceEquals(_itemTemplateImage, image))
        {
            _itemTemplateImage = image;
            _itemTemplateLastUses = [];
            for (var i = 0; i < image.ConfigurationRecords.Length; i++)
            {
                _itemTemplateLastUses[image.ConfigurationRecords[i]] = i;
            }
        }

        if (!_itemTemplates.TryGetValue(record, out var template))
        {
            foreach (var finished in _finishedItemTemplates)
            {
                if (_itemTemplates.Remove(finished, out var released))
                {
                    released.Dispose();
                }
            }

            _finishedItemTemplates.Clear();
            var format = HeicBinding.ReadConfigurationBitstreamFormat(_context.Scope, configuration);
            template = new ItemTemplate(CreateDecoder(configuration), format);
            _itemTemplates.Add(record, template);
        }

        FinishItemTemplate(image, index);
        return template;
    }

    // Marks the template of the configuration record of a tile as not needed any more when the tile is the last one that uses it
    private void FinishItemTemplate(HeifCodedImage image, int index)
    {
        var record = image.ConfigurationRecords[index];
        if (_itemTemplateLastUses!.TryGetValue(record, out var lastUse) && lastUse == index)
        {
            _finishedItemTemplates.Add(record);
        }
    }

    // Decodes a prepared coded item and checks the picture against the file. It uses no state of the decoder but the
    // template, which it only reads: the tiles of a grid are decoded on several threads.
    private HevcPicture DecodePreparedTile(HeifCodedImage image, in PreparedTile tile, InputResourceTracker tracker, int itemWorkers, out HeifBitstreamFormat format, Rectangle? decodeWindow = null)
    {
        var picture = DecodeCodedItem(tile, tracker, itemWorkers, decodeWindow);
        try
        {
            format = HeicBinding.ToBitstreamFormat(picture.Sps);
            EnsureIsIdentifiedFormat(format, tile.Identified);
            HeifStructureParser.EnsureMatchesConfiguration(image, format);
            if (picture.Sps.OutputWidth != image.TileSize.Width || picture.Sps.OutputHeight != image.TileSize.Height)
                throw HeicBinding.Instance.Invalid("the size of an HEVC image does not match its 'ispe' property.");
        }
        catch
        {
            picture.Release();
            throw;
        }

        return picture;
    }

    // Decodes the picture of a coded item: the decoder is released, the picture is kept by the caller. With a decode window,
    // an item that is not a single intra picture is decoded again, whole
    private HevcPicture DecodeCodedItem(in PreparedTile tile, InputResourceTracker tracker, int maxDegreeOfParallelism, Rectangle? decodeWindow = null)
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

    private HevcPicture DecodeCodedItemCore(in PreparedTile tile, InputResourceTracker tracker, int maxDegreeOfParallelism, Rectangle? decodeWindow)
    {
        using var decoder = new HevcDecoder(_context.Scope, tracker) { MaxDegreeOfParallelism = maxDegreeOfParallelism, DecodeWindow = decodeWindow };
        decoder.CopyParameterSetsFrom(tile.Template);
        decoder.SetInput(tile.Data, 0, tile.Length, tile.NalLengthSize);
        var picture = decoder.DecodeNextOutputPicture(_context.CancellationToken);
        if (picture is null)
        {
            decoder.EndOfSequence();
            picture = decoder.DecodeNextOutputPicture(_context.CancellationToken) ?? throw HeicBinding.Instance.Invalid("an HEVC image has no picture.");
        }

        HevcPicture? extra;
        try
        {
            extra = decoder.DecodeNextOutputPicture(_context.CancellationToken);
            if (extra is null)
            {
                decoder.EndOfSequence();
                extra = decoder.DecodeNextOutputPicture(_context.CancellationToken);
            }
        }
        catch
        {
            picture.Release();
            throw;
        }

        if (extra is not null)
        {
            extra.Release();
            picture.Release();
            throw HeicBinding.Instance.Invalid("an HEVC image has several pictures.");
        }

        return picture;
    }

    // The decoder of a track, whose first sample is checked as the identification of the file checks it: its sequence
    // parameter set, the one of the configuration record or else the first one of the sample, matches the record
    private HevcDecoder CreateDecoder(HeifTrack track, WebPPayloadBuffer firstSample, out HeifBitstreamFormat? identified)
    {
        var format = HeicBinding.Instance.ReadBitstreamFormat(_context.Scope, track.ConfigurationRecord, firstSample.Data.AsSpan(0, firstSample.Length), operatingPoint: 0);
        HeifStructureParser.EnsureMatchesConfiguration(HeicBinding.Instance, track, format);
        identified = format;
        return CreateDecoder(track.ConfigurationRecord);
    }

    // The identification of a file describes its images with the sequence parameter set of the configuration record, or
    // else with the first one of the data: the picture that is decoded has that sample format and that color description,
    // whichever parameter set its slices refer to
    private static void EnsureIsIdentifiedFormat(in HeifBitstreamFormat format, in HeifBitstreamFormat identified)
    {
        if (format != identified)
            throw HeicBinding.Instance.Invalid("the sequence parameter set of an HEVC picture does not describe it as the one of its configuration record.");
    }

    // A decoder that has the parameter sets and the supplemental information of a configuration record
    private HevcDecoder CreateDecoder(ReadOnlySpan<byte> configuration)
    {
        var decoder = new HevcDecoder(_context.Scope, _context.Tracker) { MaxDegreeOfParallelism = _context.Configuration.EffectiveMaxDegreeOfParallelism };
        try
        {
            var position = default(HeicConfigurationRecord.Position);
            while (HeicConfigurationRecord.TryReadNalUnit(configuration, ref position, out var nalUnit))
            {
                // forbidden_zero_bit, then the six bits of nal_unit_type; the arrays of a record may hold other NAL units,
                // which no decoding process needs
                if (((nalUnit[0] >> 1) & 0x3F) is HevcConstants.NalVps or HevcConstants.NalSps or HevcConstants.NalPps or HevcConstants.NalPrefixSei or HevcConstants.NalSuffixSei)
                    decoder.AddParameterSet(nalUnit);
            }

            return decoder;
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }

    // Decodes the access unit of a sample: the decoder keeps the pictures that the next ones refer to, and outputs the
    // pictures whose turn has come
    private void DecodeSample(HevcDecoder decoder, WebPPayloadBuffer sample, HeifTrack track, Queue<HevcPicture> pictures)
    {
        decoder.SetInput(sample.Data, 0, sample.Length, HeicConfigurationRecord.GetNalUnitLengthSize(track.ConfigurationRecord));
        Drain(decoder, pictures);
    }

    private void Drain(HevcDecoder decoder, Queue<HevcPicture> pictures)
    {
        while (decoder.DecodeNextOutputPicture(_context.CancellationToken) is { } picture)
        {
            pictures.Enqueue(picture);
        }
    }

    // The planes of a picture of a sequence, which is released with the image
    private HeicPlanarImage ToSequenceImage(HevcPicture picture, HeifTrack track, ref HeifBitstreamFormat? identified)
    {
        HeifBitstreamFormat format;
        try
        {
            format = HeicBinding.ToBitstreamFormat(picture.Sps);
            if (identified is { } expected)
            {
                // The first picture of the track
                identified = null;
                EnsureIsIdentifiedFormat(format, expected);
            }

            HeifStructureParser.EnsureMatchesConfiguration(HeicBinding.Instance, track, format);
            if (picture.Sps.OutputWidth != track.Size.Width || picture.Sps.OutputHeight != track.Size.Height)
                throw HeicBinding.Instance.Unsupported("An image of the HEIC sequence does not have the size of the sequence.", "image size changes inside a sequence");
        }
        catch
        {
            picture.Release();
            throw;
        }

        return HeicPlanarImage.FromPicture(_context.Scope, picture, format);
    }

    // A coded item whose data, parameter sets and identified format are read: its decoding needs nothing else
    private readonly record struct PreparedTile(byte[] Data, int Length, int NalLengthSize, HeifBitstreamFormat Identified, HevcDecoder Template);

    // The decoder that has the parameter sets of a configuration record, and the format of its sequence parameter set
    private sealed class ItemTemplate(HevcDecoder decoder, HeifBitstreamFormat? format) : IDisposable
    {
        public HevcDecoder Decoder { get; } = decoder;

        public HeifBitstreamFormat? Format { get; } = format;

        public void Dispose() => Decoder.Dispose();
    }

    // The decoded tiles whose samples are not in the planes of the image yet: they are copied at once by several workers, when
    // there are enough of them, then released. The tiles do not share any sample
    private sealed class PendingTiles(int maxDegreeOfParallelism) : IDisposable
    {
        // The luma samples that a worker copies at least (about 20 microseconds)
        private const long MinPixelsPerWorker = 256 * 1024;

        private readonly List<(HevcPicture Picture, int X, int Y)> _tiles = [];

        // Takes the ownership of a picture, to copy at a position in luma samples
        public void Add(HevcPicture picture, int x, int y) => _tiles.Add((picture, x, y));

        public void CopyTo(HeicPlanarImage? image)
        {
            if (_tiles.Count is 0)
                return;

            var target = image ?? throw new InvalidOperationException("The planes of the tiles were not created.");
            var sps = _tiles[0].Picture.Sps;
            var workers = (int)Math.Clamp((long)sps.OutputWidth * sps.OutputHeight * _tiles.Count / MinPixelsPerWorker, 1, Math.Min(maxDegreeOfParallelism, _tiles.Count));
            if (workers is 1)
            {
                foreach (var tile in _tiles)
                {
                    target.CopyPicture(tile.Picture, tile.X, tile.Y);
                }
            }
            else
            {
                RowBands.RunParallelInItemOrder(_tiles.Count, workers, (k, _) => target.CopyPicture(_tiles[k].Picture, _tiles[k].X, _tiles[k].Y));
            }

            Dispose();
        }

        public void Dispose()
        {
            foreach (var tile in _tiles)
            {
                tile.Picture.Release();
            }

            _tiles.Clear();
        }
    }

    // The picture of a tile and its sample format
    private readonly record struct DecodedTile(HevcPicture Picture, HeifBitstreamFormat Format);
}
