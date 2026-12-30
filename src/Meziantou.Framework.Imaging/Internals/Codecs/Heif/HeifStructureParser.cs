using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Walks the top-level boxes of a file of the HEIF family, forward only (ISO/IEC 14496-12 and ISO/IEC 23008-12): validates the
/// file type, resolves the image from the <c>meta</c> box, or the image sequence from the <c>moov</c> box of a file with the
/// brand of the sequences, then captures the data of the items or of the samples as their bytes go by. The same walk
/// identifies a file (header or full scan) and feeds the pixel decoder. What depends on the codec of the images comes from
/// the <see cref="HeifCodecBinding"/> of the format.
/// </summary>
/// <remarks>
/// <para>
/// The data of the items and of the samples is located by offsets in the file. When the box that locates them comes first,
/// which is the usual layout, only the bytes that are needed are kept: the items of the image, or the samples of the images
/// of a sequence that are not decoded yet. Media data that precede this box are kept until it is parsed, because what they
/// hold is not known yet; a header identification keeps nothing.
/// </para>
/// <para>
/// The walk ends after the last byte of the last needed item or sample: the boxes that follow are not read. An image sequence
/// takes its color description from its track, and its Exif and XMP items from the <c>meta</c> box of the track, or else
/// from the <c>meta</c> box of the file when it precedes the <c>moov</c> box.
/// </para>
/// </remarks>
internal sealed class HeifStructureParser : ImageParser<ImageInfo>
{
    private const int BoxHeaderLength = 8;
    private const int LargeBoxHeaderLength = 16;
    private const int MaxFileTypeLength = 64 * 1024;

    // The number of bytes of the first coded item, or of the first sample, that a header walk reads to find the sequence
    // header of the bitstream: the largest sequence header has less than 300 bytes
    private const int HeaderProbeLength = 1024;

    // The memory of the capture of a sample without its data: the object, its buffer and its places in the lists
    private const int SampleCaptureBytes = 160;

    // The captures that are not charged to the live allocations, as the other small objects of an operation
    private const int UnchargedSampleCaptures = 1024;

    // The work of locating a sample that is not shown and following its capture, in units of the work budget
    private const int HiddenSampleUnits = 512;

    private readonly ImageCodecContext _context;
    private readonly StructureWalk _walk;
    private readonly HeifDecodeObserver? _observer;

    // The item that is presented instead of the primary item or the image sequence, or null
    private readonly uint? _itemId;

    // The format of the file: the one of the codec that detected it until the file type box is read, then the first format
    // that its brands declare. A file whose brands declare a second format has the format of the codec of its images
    private HeifCodecBinding _binding;
    private HeifCodecBinding? _alternateBinding;
    private DecodedMetadataBuilder _metadata;
    private readonly CaptureList _captures = new();
    private AllocationCharge? _sampleCaptures;

    // The captures that the media data can still reach, by their offset, and the ones that receive bytes: a piece of the
    // media data goes to the captures it reaches only, however many items and boxes the file has
    private readonly List<Capture> _feedOrder = [];
    private readonly List<Capture> _feedActive = [];
    private int _feedNext;
    private int _feedVersion = -1;

    // The captures of each item, and the first capture of each kind that may not be complete: completion does not go back
    private Dictionary<HeifItem, (Capture First, int Count)>? _itemCaptures;
    private int _itemCapturesVersion = -1;
    private readonly int[] _incompleteHints = new int[3];
    private readonly int[] _incompleteHintVersions = [-1, -1, -1];

    // The formats of the bitstreams that were read, of each coded item and of each configuration record: several images, and
    // several tiles, may use the same ones, and their sizes are not bounded by the ones of the images
    private readonly Dictionary<HeifItem, HeifBitstreamFormat> _itemFormats = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(int Offset, int Length), HeifBitstreamFormat?> _recordFormats = [];

    // The extents of the items beyond the first one of each: the data of an item is usually one extent
    private const int MaxExtraExtents = 1024;
    private int _extraExtents;
    private readonly List<(long Offset, WebPPayloadBuffer Data)> _retained = [];
    private State _state;
    private long _position;
    private long _boxRemaining;
    private bool _seenFileType;
    private WebPPayloadBuffer? _meta;
    private bool _isRetaining;
    private HeifImagePlan? _plan;
    private bool _isSequence;
    private WebPPayloadBuffer? _movieData;
    private HeifMovieBox? _movie;
    private CicpColorDescription? _nclx;
    private int? _bitstreamMatrix;
    private int _nextFrame;

    // A movie fragment of a fragmented image sequence: the payload of its 'moof' box and the offset of the box, the
    // encoded bytes of the samples that were scheduled, and whether the input ended on a box boundary (a fragmented
    // sequence ends with the file, since nothing tells how many fragments it has)
    private WebPPayloadBuffer? _fragmentData;
    private long _fragmentOffset;
    private long _scheduledBytes;
    private bool _isAtEndOfInput;

    // The images that were shown so far, and how the next image of the track is shown (read once: the timeline is sequential)
    private long _shownFrames;
    private bool _hasFrameTiming;
    private bool _isFrameShown;
    private FrameDuration _frameDuration;
    private int _nextSample;
    private int _maxSequenceFrames;
    private bool _isSequenceEnded;
    private readonly List<Capture> _fedSamples = [];
    private bool _isProbingHeader;
    private long _probedLength = -1;
    private HeifItem? _sequenceExif;
    private HeifItem? _sequenceXmp;
    private bool _hasPendingSequenceMetadata;
    private ImageInfo? _result;
    private bool _returnNow;

    public HeifStructureParser(ImageCodecContext context, HeifCodecBinding binding, StructureWalk walk, HeifDecodeObserver? observer = null, uint? itemId = null)
        : base(binding.Format)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _binding = binding;
        _walk = walk;
        _observer = observer;
        _itemId = itemId;
        _metadata = new DecodedMetadataBuilder(context.Tracker, binding.Format);
    }

    private enum State
    {
        BoxHeader,
        Meta,
        Movie,
        Fragment,
        Media,
        Done,
    }

    /// <summary>Gets the format of the file, which knows the codec of its images; final once the image or the image sequence is resolved.</summary>
    public HeifCodecBinding Binding => _binding;

    /// <summary>Gets the image of the file; available once the <c>meta</c> box of a file that is not an image sequence is parsed.</summary>
    public HeifImagePlan Plan => _plan ?? throw new InvalidOperationException("The 'meta' box was not parsed.");

    /// <summary>Gets the image sequence of the file, or <see langword="null"/> when the file presents its primary item.</summary>
    public HeifMovieBox? Movie => _movie;

    /// <summary>Gets the size of the images that the file presents.</summary>
    public Size CanvasSize => _movie is { } movie ? new Size(movie.Color.Crop.Width, movie.Color.Crop.Height) : Plan.Size;

    /// <summary>Gets the pixel format of an untyped load.</summary>
    public PixelFormat PixelFormat => _movie is { } movie
        ? _binding.GetDefaultPixelFormat(movie.Color.IsMonochrome, movie.Alpha is not null, Math.Max(movie.Color.BitDepth, movie.Alpha?.BitDepth ?? 0))
        : Plan.PixelFormat;

    /// <summary>Gets the layout of the rows that the decoder produces: <see cref="PixelFormat"/>, as RGBA for the gray formats with alpha and 16-bit RGB.</summary>
    public PixelFormat SourcePixelFormat => PixelFormatWidening.GetWidenedFormat(PixelFormat);

    /// <summary>Gets a value indicating whether the color samples of the images are multiplied by the alpha of their pixel.</summary>
    public bool IsPremultiplied => _movie?.IsPremultiplied ?? Plan.IsPremultiplied;

    /// <summary>Gets the color description that the container gives to the images, or <see langword="null"/>.</summary>
    public CicpColorDescription? ContainerColorDescription => _nclx;

    /// <summary>Gets the animation settings of an image sequence of several images, or <see langword="null"/>.</summary>
    public AnimationMetadata? Animation => _movie is { } movie && (movie.FrameCount > 1 || (movie.IsFragmented && !_isAtEndOfInput)) ? new AnimationMetadata { TotalPlays = movie.TotalPlays } : null;

    /// <summary>Gets the metadata collected so far.</summary>
    public ImageMetadata Metadata => _metadata.Metadata;

    /// <summary>Gets a number that changes when <see cref="Metadata"/> does after the header: the decoder then gives the new metadata to its sink.</summary>
    public int MetadataVersion { get; private set; }

    /// <summary>Gets the operation the walk belongs to.</summary>
    public ImageCodecContext Context => _context;

    public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
    {
        consumed = 0;
        while (true)
        {
            var remaining = buffer[consumed..];
            switch (_state)
            {
                case State.BoxHeader:
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                    if (_returnNow)
                    {
                        _returnNow = false;
                        return ParseStatus.Complete;
                    }

                    _isAtEndOfInput = isEndOfInput && remaining.IsEmpty;
                    if (IsResolved && TryFinish())
                        return ParseStatus.Complete;

                    // A header walk that looks for the bitstream ends with the input: what it found is all there is
                    if (_isProbingHeader && isEndOfInput && remaining.Length < BoxHeaderLength)
                    {
                        FinishHeaderWalk();
                        return ParseStatus.Complete;
                    }

                    var status = ReadBoxHeader(remaining, ref consumed);
                    if (!status.IsComplete)
                    {
                        // A fragmented sequence ends with the file, after any of its fragments: the end of the input is
                        // an answer to the request for the next box
                        return _movie is { IsFragmented: true } && !isEndOfInput && remaining.IsEmpty ? ParseStatus.NeedMoreDataOrEnd(status.RequiredBytes) : status;
                    }

                    break;
                }

                case State.Meta:
                {
                    if (_boxRemaining is 0)
                    {
                        // The 'meta' box of an image sequence is kept for the 'moov' box, which may refer to its metadata items
                        if (!_isSequence)
                            ProcessMeta();

                        if (_state is State.Done)
                            return ParseStatus.Complete;

                        _state = State.BoxHeader;
                        break;
                    }

                    if (remaining.IsEmpty)
                        return ParseStatus.NeedMoreData(1);

                    var piece = remaining[..(int)Math.Min(remaining.Length, _boxRemaining)];
                    _meta!.Append(piece);
                    Advance(ref consumed, piece.Length);
                    break;
                }

                case State.Movie:
                {
                    if (_boxRemaining is 0)
                    {
                        ProcessMovie();
                        if (_state is State.Done)
                            return ParseStatus.Complete;

                        _state = State.BoxHeader;
                        break;
                    }

                    if (remaining.IsEmpty)
                        return ParseStatus.NeedMoreData(1);

                    var piece = remaining[..(int)Math.Min(remaining.Length, _boxRemaining)];
                    _movieData!.Append(piece);
                    Advance(ref consumed, piece.Length);
                    break;
                }

                case State.Fragment:
                {
                    if (_boxRemaining is 0)
                    {
                        ProcessFragment();
                        _state = State.BoxHeader;
                        break;
                    }

                    if (remaining.IsEmpty)
                        return ParseStatus.NeedMoreData(1);

                    var piece = remaining[..(int)Math.Min(remaining.Length, _boxRemaining)];
                    _fragmentData!.Append(piece);
                    Advance(ref consumed, piece.Length);
                    break;
                }

                case State.Media:
                {
                    if (_boxRemaining is 0)
                    {
                        _isRetaining = false;
                        _state = State.BoxHeader;
                        break;
                    }

                    if (IsResolved && TryFinish())
                        return ParseStatus.Complete;

                    if (remaining.IsEmpty)
                    {
                        if (_isProbingHeader && isEndOfInput)
                        {
                            FinishHeaderWalk();
                            return ParseStatus.Complete;
                        }

                        return ParseStatus.NeedMoreData(1);
                    }

                    var piece = remaining[..(int)Math.Min(remaining.Length, _boxRemaining)];
                    if (_isRetaining)
                    {
                        _retained[^1].Data.Append(piece);
                    }
                    else if (_isProbingHeader)
                    {
                        // A header walk stops after the sequence header of the bitstream: the bytes that follow are not consumed
                        var probe = _captures[0];
                        Feed(_position, piece);
                        if (_binding.TryLocateBitstreamHeaderInData(ColorConfiguration, probe.Buffer.Span, out var end) is true && probe.Offset + end - _position < piece.Length)
                            piece = piece[..(int)Math.Max(probe.Offset + end - _position, 0)];
                    }
                    else if (IsResolved)
                    {
                        Feed(_position, piece);
                    }

                    Advance(ref consumed, piece.Length);
                    break;
                }

                default:
                    return ParseStatus.Complete;
            }
        }
    }

    public override Exception CreateTruncatedException(long position) => CreateTruncation(_binding.Format, position);

    public override ImageInfo GetResult() => _result ?? throw new InvalidOperationException("The structure was not parsed.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _meta?.Dispose();
            _meta = null;
            _movieData?.Dispose();
            _movieData = null;
            _movie?.Dispose();
            _movie = null;
            _fragmentData?.Dispose();
            _fragmentData = null;
            ReleaseRetained();
            foreach (var capture in _captures)
            {
                capture.Dispose();
            }

            _captures.Clear();
            _sampleCaptures?.Dispose();
            _sampleCaptures = null;
        }

        base.Dispose(disposing);
    }

    private void Advance(ref int consumed, int count)
    {
        consumed += count;
        _position += count;
        if (_boxRemaining != long.MaxValue)
            _boxRemaining -= count;
    }

    private ParseStatus ReadBoxHeader(ReadOnlySpan<byte> remaining, ref int consumed)
    {
        if (remaining.Length < BoxHeaderLength)
            return ParseStatus.NeedMoreData(BoxHeaderLength);

        ulong size = BinaryPrimitives.ReadUInt32BigEndian(remaining);
        var type = BinaryPrimitives.ReadUInt32BigEndian(remaining[4..]);
        var headerLength = BoxHeaderLength;
        if (size is 1)
        {
            if (remaining.Length < LargeBoxHeaderLength)
                return ParseStatus.NeedMoreData(LargeBoxHeaderLength);

            size = BinaryPrimitives.ReadUInt64BigEndian(remaining[8..]);
            headerLength = LargeBoxHeaderLength;
        }

        // A size of 0 is a box that extends to the end of the file
        long payloadLength;
        if (size is 0)
        {
            payloadLength = long.MaxValue;
        }
        else if (size < (ulong)headerLength || size > long.MaxValue)
        {
            throw _binding.Invalid($"the box '{HeifFormat.ToText(type)}' has a size that is not valid.");
        }
        else
        {
            payloadLength = (long)size - headerLength;
        }

        if (!_seenFileType)
        {
            if (type is not HeifFormat.Ftyp)
                throw _binding.Invalid("the file does not start with a file type box.");

            if (payloadLength > MaxFileTypeLength)
                throw _binding.Invalid("the file type box is too large.");

            var total = headerLength + (int)payloadLength;
            if (remaining.Length < total)
                return ParseStatus.NeedMoreData(total);

            ProcessFileType(remaining.Slice(headerLength, (int)payloadLength));
            _seenFileType = true;
            _boxRemaining = total;
            Advance(ref consumed, total);
            return ParseStatus.Complete;
        }

        if (type is HeifFormat.Ftyp)
            throw _binding.Invalid("the file has two file type boxes.");

        var boxOffset = _position;
        _boxRemaining = headerLength;
        Advance(ref consumed, headerLength);
        _boxRemaining = payloadLength;

        // A movie fragment describes more images of an image sequence whose movie announces fragments. A file that
        // presents its primary item has no use for it
        if (type is HeifFormat.Moof && _isSequence)
        {
            var binding = _binding;
            if (_movie is null)
                throw binding.Unsupported($"The {binding.Name} image sequence has a movie fragment before its 'moov' box.", "fragmented image sequence without movie");

            if (!_movie.IsFragmented)
                throw binding.Invalid("the file has a movie fragment that its 'moov' box does not announce.");

            if (payloadLength is long.MaxValue)
                throw binding.Unsupported($"The {binding.Name} 'moof' box has no size.", "moof box without size");

            _fragmentData?.Dispose();
            _fragmentData = new WebPPayloadBuffer(_context.Scope, payloadLength);
            _fragmentOffset = boxOffset;
            _state = State.Fragment;
            return ParseStatus.Complete;
        }

        if (type is HeifFormat.Moov && _isSequence)
        {
            if (_movieData is not null || _movie is not null)
                throw _binding.Invalid("the file has two 'moov' boxes.");

            if (payloadLength is long.MaxValue)
                throw _binding.Unsupported($"The {_binding.Name} 'moov' box has no size.", "moov box without size");

            _movieData = new WebPPayloadBuffer(_context.Scope, payloadLength);
            _state = State.Movie;
            return ParseStatus.Complete;
        }

        // The 'meta' box of an image sequence only matters before the 'moov' box, and for a walk that reads metadata items
        if (type is HeifFormat.Meta && (!_isSequence || (_movie is null && _walk is not StructureWalk.Header)))
        {
            if (_meta is not null)
                throw _binding.Invalid("the file has two 'meta' boxes.");

            if (payloadLength is long.MaxValue)
                throw _binding.Unsupported($"The {_binding.Name} 'meta' box has no size.", "meta box without size");

            _meta = new WebPPayloadBuffer(_context.Scope, payloadLength);
            _state = State.Meta;
            return ParseStatus.Complete;
        }

        // Media data that precede the 'meta' box, or the 'moov' box of an image sequence, are kept until the items or the
        // samples they hold are known. A box that extends to the end of the file is not kept: no 'meta' or 'moov' box can
        // follow it. A box larger than a buffer cannot be kept (the buffer throws ImageResourceLimitException)
        if (type is HeifFormat.Mdat && !IsResolved && _walk is not StructureWalk.Header && payloadLength is not long.MaxValue)
        {
            _retained.Add((_position, new WebPPayloadBuffer(_context.Scope, payloadLength)));
            _isRetaining = true;
        }

        _state = State.Media;
        return ParseStatus.Complete;
    }

    // ISO/IEC 14496-12, section 4.3 "File Type Box": the brands tell the formats that the file conforms to
    private void ProcessFileType(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8 || payload.Length % 4 is not 0)
            throw _binding.Invalid("the file type box is not valid.");

        HeifCodecBinding? first = null;
        HeifCodecBinding? second = null;
        var isSequence = false;
        foreach (var candidate in HeifCodecBinding.GetCandidates(_binding))
        {
            var isImage = false;
            var isCandidateSequence = false;
            for (var i = 0; i < payload.Length; i += 4)
            {
                // The second field is the minor version of the major brand
                if (i is 4)
                    continue;

                var brand = BinaryPrimitives.ReadUInt32BigEndian(payload[i..]);
                isImage |= candidate.IsImageBrand(brand);
                isCandidateSequence |= candidate.IsSequenceBrand(brand);
            }

            if (!isImage && !isCandidateSequence)
                continue;

            isSequence |= isCandidateSequence;
            if (first is null)
            {
                first = candidate;
            }
            else
            {
                second = candidate;
            }
        }

        if (first is null)
            throw new UnknownImageFormatException("The file is an ISO base media file that is neither an AVIF nor a HEIC image.");

        SetBinding(first);
        _alternateBinding = second;

        // A file with the brand of the image sequences presents its sequence, not its primary item, unless another item of
        // its 'meta' box is requested
        _isSequence = isSequence && _itemId is null;
    }

    // Nothing is collected before the format of the file is known
    private void SetBinding(HeifCodecBinding binding)
    {
        if (ReferenceEquals(binding, _binding))
            return;

        _binding = binding;
        _metadata = new DecodedMetadataBuilder(_context.Tracker, binding.Format);
    }

    private bool IsResolved => _plan is not null || _movie is not null;

    private void ProcessMeta()
    {
        var payload = _meta!.Span;
        var meta = HeifMetaBox.Parse(payload, _binding, _context.CancellationToken);
        if (_alternateBinding is { } alternate && HeifImagePlan.IsCodedWith(alternate, meta, _itemId))
            SetBinding(alternate);

        var plan = HeifImagePlan.Create(_binding, meta, payload, _context.Limits, _context.CancellationToken, _itemId);
        _plan = plan;

        var metadata = _metadata.Metadata;
        _nclx = plan.Nclx;
        // (the coded images of an image that is built were checked with their own color description)
        if (plan.Nclx is { } nclx && plan.Root is null)
            HeifYuvConverter.EnsureSupported(_binding, nclx.MatrixCoefficients, plan.Color.IsMonochrome, plan.Color.SubsamplingX, plan.Color.SubsamplingY, nclx.ColorPrimaries, nclx.TransferCharacteristics);

        metadata.Orientation = plan.Orientation;
        metadata.Cicp = plan.Nclx;
        metadata.PixelAspectRatio = plan.PixelAspectRatio;
        metadata.ContentLightLevel = plan.ContentLightLevel;
        metadata.MasteringDisplay = plan.MasteringDisplay;
        if (plan.IccProfile.Length > 0)
        {
            _metadata.Charge(plan.IccProfile.Length);
            _metadata.TryAdoptIccProfile(payload.Slice(plan.IccProfile.Offset, plan.IccProfile.Length).ToArray(), plan.Root is null && plan.Color.IsMonochrome);
        }

        if (_walk is StructureWalk.Header)
        {
            // Without 'colr' box, the color description is the one of the bitstream: the walk goes on to its first bytes
            // (those of the first coded image of an image that is built from other images)
            var first = plan.Color.Tiles[0];
            // (those of the first coded image of an image that is built from other images)
            var needsBitstream = plan.Nclx is null && (plan.Root is not null || !plan.Color.IsMonochrome);
            if (needsBitstream && _binding.TryLocateBitstreamHeader(ColorConfiguration, default, out _) is true)
            {
                // The configuration record has the header of the bitstream
                ProbeBitstream(default);
            }
            else if (needsBitstream && first.HasLocation && first.Extents.Count > 0 && first.ConstructionMethod <= 1)
            {
                var (offset, length) = first.Extents[0];
                if (first.ConstructionMethod is 1)
                {
                    var idat = payload.Slice(meta.ItemData.Offset, meta.ItemData.Length);
                    if (offset <= idat.Length)
                        ProbeBitstream(idat[(int)offset..]);
                }
                else if (offset >= _position)
                {
                    _captures.Add(new Capture(_context.Scope, first, offset, length is 0 ? HeaderProbeLength : Math.Min(length, HeaderProbeLength), isItemData: false));
                    _isProbingHeader = true;
                    return;
                }
            }

            FinishHeaderWalk();
            return;
        }

        Schedule(meta, plan, payload);
        if (_walk is StructureWalk.Decode)
        {
            _context.Sequential?.OnHeader(CreateInfo(ImageIdentifyMode.Header));
            _observer!.OnHeaderComplete(this);
            _returnNow = _context.TryConsumeYield();
        }
    }

    // The items whose data the walk captures: the coded items and the grid descriptors of the color image and of the alpha
    // plane, and the Exif and XMP items
    private void Schedule(HeifMetaBox meta, HeifImagePlan plan, ReadOnlySpan<byte> metaPayload)
    {
        var items = new HashSet<HeifItem>(ReferenceEqualityComparer.Instance);
        if (plan.Root is { } root)
        {
            // An image that is built: every coded image with its alpha plane, and the descriptors of the grids and of the
            // overlays
            root.ForEachCoded(node =>
            {
                AddImage(node.Image);
                if (node.Alpha is not null)
                    AddImage(node.Alpha);
            });
            root.ForEachDescriptor(node => AddItem(node.Image.Item, isMetadata: false));
        }
        else
        {
            AddImage(plan.Color);
            if (plan.Alpha is not null)
                AddImage(plan.Alpha);
        }

        if (plan.Exif is not null)
            AddItem(plan.Exif, isMetadata: true);

        if (plan.Xmp is not null)
            AddItem(plan.Xmp, isMetadata: true);

        // Compared before each addition: the extents of several items may add up past the largest length
        long total = 0;
        foreach (var capture in _captures)
        {
            if (capture.Length > _context.Limits.MaxEncodedBytes - total)
                throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, _context.Limits.MaxEncodedBytes, capture.Length > long.MaxValue - total ? null : total + capture.Length);

            total += capture.Length;
        }

        FillItemData(meta, metaPayload);

        // The media data that came before the 'meta' box
        foreach (var (offset, data) in _retained)
        {
            Feed(offset, data.Span);
        }

        ReleaseRetained();

        void AddImage(HeifCodedImage image)
        {
            if (image.IsGrid)
                AddItem(image.Item, isMetadata: false);

            foreach (var tile in image.Tiles)
            {
                AddItem(tile, isMetadata: false);
            }
        }

        void AddItem(HeifItem item, bool isMetadata)
        {
            // Identical tiles may share an item
            if (!items.Add(item))
                return;

            AddItemCaptures(meta, item, isMetadata);
        }
    }

    // Schedules the capture of the extents of an item
    private void AddItemCaptures(HeifMetaBox meta, HeifItem item, bool isMetadata)
    {
        if (!item.HasLocation || item.Extents.Count is 0)
            throw _binding.Invalid("an item has no data.");

        if (item.ConstructionMethod > 1)
            throw _binding.Unsupported($"The data of an {_binding.Name} item is built from other items.", "item construction method");

        if (isMetadata)
            _context.Tracker.ChargeMetadataBytes(item.DataLength);

        _extraExtents += item.Extents.Count - 1;
        if (_extraExtents > MaxExtraExtents)
            throw _binding.Unsupported($"The data of the {_binding.Name} items have more than {MaxExtraExtents} extents beyond the first one of each item.", "item extents");

        foreach (var (offset, length) in item.Extents)
        {
            var extentLength = length;
            if (extentLength is 0)
            {
                // Metadata may be partly removed: the other extents of the item have data
                if (isMetadata && item.ConstructionMethod is 0)
                    continue;

                // The whole 'idat' box; a file extent without length has no end
                if (item.ConstructionMethod is not 1 || item.Extents.Count is not 1)
                    throw _binding.Invalid("an item has no data.");

                extentLength = meta.ItemData.Length - offset;
                if (extentLength <= 0)
                    throw _binding.Invalid("an item has no data.");
            }

            _captures.Add(new Capture(_context.Scope, item, offset, extentLength, item.ConstructionMethod is 1));
        }
    }

    // Copies the data of the items that are stored in the 'idat' box of their 'meta' box
    private void FillItemData(HeifMetaBox meta, ReadOnlySpan<byte> metaPayload)
    {
        var idat = metaPayload.Slice(meta.ItemData.Offset, meta.ItemData.Length);
        foreach (var capture in _captures)
        {
            if (capture.IsItemData && !capture.IsComplete)
            {
                if (capture.Offset > idat.Length || capture.Length > idat.Length - capture.Offset)
                    throw _binding.Invalid("the data of an item is outside the 'idat' box.");

                capture.Buffer.Append(idat.Slice((int)capture.Offset, (int)capture.Length));
            }
        }
    }

    // Adopts the Exif and XMP items whose data are captured
    private void AdoptItemMetadata(HeifItem? exif, HeifItem? xmp)
    {
        if (exif is not null)
        {
            // ISO/IEC 23008-12, annex A.2.1: the offset of the TIFF header, then the Exif data
            var data = GetItemData(exif);
            if (data.Length >= 4)
            {
                var headerOffset = BinaryPrimitives.ReadUInt32BigEndian(data);
                if (headerOffset <= (uint)(data.Length - 4))
                    _metadata.TryAdoptExif(data[(4 + (int)headerOffset)..], adoptOrientation: false, alreadyCharged: true);
            }
        }

        if (xmp is not null)
            _metadata.TryAdoptXmp(GetItemData(xmp), alreadyCharged: true);
    }

    // Copies the bytes of the file at offset to the extents that include them
    // The pieces of the media data come in the order of the file until the captures change: a capture that a piece reaches
    // is active until it is complete or a piece goes past its next byte, and is visited again only when captures are added:
    // the ones that are removed are complete
    private void Feed(long offset, ReadOnlySpan<byte> data)
    {
        if (_feedVersion != _captures.AdditionVersion)
        {
            _feedVersion = _captures.AdditionVersion;
            _feedOrder.Clear();
            _feedActive.Clear();
            _feedNext = 0;
            foreach (var capture in _captures)
            {
                if (!capture.IsItemData && !capture.IsComplete)
                {
                    _feedOrder.Add(capture);
                }
            }

            _feedOrder.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
        }

        var end = offset + data.Length;
        while (_feedNext < _feedOrder.Count && _feedOrder[_feedNext].Offset < end)
        {
            _feedActive.Add(_feedOrder[_feedNext]);
            _feedNext++;
        }

        for (var i = 0; i < _feedActive.Count; i++)
        {
            // An extent is captured in order: its next byte follows the ones that were received
            var capture = _feedActive[i];
            var next = capture.Offset + capture.ReceivedLength;
            if (next >= offset && next < end)
            {
                var available = data[(int)(next - offset)..];
                var count = (int)Math.Min(available.Length, capture.Length - capture.ReceivedLength);
                capture.Append(available[..count]);
                next += count;
            }

            if (capture.IsComplete || next < end)
            {
                _feedActive[i] = _feedActive[^1];
                _feedActive.RemoveAt(_feedActive.Count - 1);
                i--;
            }
        }
    }

    // Returns whether the captures of a kind are complete: the item captures, the sample captures, or all of them
    private bool AreCapturesComplete(CaptureKind kind)
    {
        var hint = (int)kind;
        if (_incompleteHintVersions[hint] != _captures.Version)
        {
            _incompleteHintVersions[hint] = _captures.Version;
            _incompleteHints[hint] = 0;
        }

        var index = _incompleteHints[hint];
        while (index < _captures.Count)
        {
            var capture = _captures[index];
            var isOfKind = kind switch
            {
                CaptureKind.Item => capture.Item is not null,
                CaptureKind.Sample => capture.Track is not null,
                _ => true,
            };
            if (isOfKind && !capture.IsComplete)
                break;

            index++;
        }

        _incompleteHints[hint] = index;
        return index == _captures.Count;
    }

    private bool TryFinish()
    {
        if (_walk is StructureWalk.Header)
        {
            // The walk goes on until the sequence header is whole, cannot be found, or the probe is full. The probe is searched
            // again only when it has received bytes: the walk comes here at every box header
            if (!_isProbingHeader)
                return false;

            var probe = _captures[0];
            if (!probe.IsComplete)
            {
                if (probe.ReceivedLength == _probedLength)
                    return false;

                _probedLength = probe.ReceivedLength;
                if (_binding.TryLocateBitstreamHeaderInData(ColorConfiguration, probe.Buffer.Span, out _) is null)
                    return false;
            }

            FinishHeaderWalk();
            return true;
        }

        if (_movie is not null)
            return TryAdvanceSequence();

        if (!AreCapturesComplete(CaptureKind.All))
            return false;

        var plan = _plan!;
        AdoptItemMetadata(plan.Exif, plan.Xmp);
        if (plan.Root is { } root)
        {
            var binding = _binding;
            root.ForEachCoded(node =>
            {
                if (node.Image.IsGrid)
                    node.Image.ReadGridDescriptor(GetItemData(node.Image.Item));

                if (node.Alpha is { IsGrid: true } nodeAlpha)
                    nodeAlpha.ReadGridDescriptor(GetItemData(nodeAlpha.Item));
            });

            // A coded image without color description in the boxes has the one of its bitstream, which converts its
            // samples and which must be the one of the image, like a description of the boxes. When no box describes
            // the image, it is described by the bitstream of its first coded image, which a header walk reads
            var declared = plan.Nclx;
            var isFirst = true;
            root.ForEachCoded(node =>
            {
                var describesImage = isFirst && declared is null;
                isFirst = false;
                if (node.Nclx is not null)
                    return;

                var sequence = GetBitstreamFormat(node.Image, 0);
                HeifYuvConverter.EnsureSupported(binding, sequence.MatrixCoefficients, sequence.IsMonochrome, sequence.SubsamplingX, sequence.SubsamplingY, sequence.ColorPrimaries, sequence.TransferCharacteristics);
                if (!sequence.ColorDescriptionPresent)
                    return;

                if (describesImage)
                    declared = new CicpColorDescription((byte)sequence.ColorPrimaries, (byte)sequence.TransferCharacteristics, 0, fullRange: true);

                if (declared is null || sequence.ColorPrimaries != declared.ColorPrimaries || sequence.TransferCharacteristics != declared.TransferCharacteristics)
                    throw binding.Unsupported($"The images that the {binding.Name} image is built from do not have the same color primaries and transfer characteristics.", "derived image of several color spaces");
            });
            _metadata.Metadata.Cicp ??= declared;

            // The descriptors of the grids and of the overlays. The fill color of an overlay is an sRGB color: where it
            // shows, the image must be an sRGB one, since nothing converts colors. Black is the same color in every
            // color space, and a transparent canvas has no color
            var isSrgb = _metadata.Metadata.IccProfile is { } profile ? SrgbProfileRecognition.IsSrgb(profile, PixelFormat.Rgba32) : declared is null || MetadataWritePlan.IsSrgbEquivalent(declared);
            root.ForEachDescriptor(node =>
            {
                node.ReadDescriptor(GetItemData(node.Image.Item));
                if (node.Kind is HeifImageNodeKind.Overlay && node.Fill[3] is not 0 && (node.Fill[0] | node.Fill[1] | node.Fill[2]) is not 0 && !isSrgb)
                    throw binding.Unsupported($"The canvas of the {binding.Name} overlay is filled with an sRGB color and the image is not an sRGB one.", "overlay fill color in another color space");
            });
        }
        else
        {
            if (plan.Color.IsGrid)
                plan.Color.ReadGridDescriptor(GetItemData(plan.Color.Item));

            if (plan.Alpha is { IsGrid: true } alpha)
                alpha.ReadGridDescriptor(GetItemData(alpha.Item));
        }

        if (_walk is StructureWalk.Decode)
        {
            _observer!.OnImageData(this);
        }
        else
        {
            _context.Tracker.ChargeScannedFrame();
            if (plan.Root is { } tree)
            {
                tree.ForEachCoded(node =>
                {
                    InspectCodedItems(node.Image);
                    if (node.Alpha is not null)
                        InspectCodedItems(node.Alpha);
                });
            }
            else
            {
                InspectCodedItems(plan.Color);
                if (plan.Alpha is not null)
                    InspectCodedItems(plan.Alpha);
            }
        }

        _result = CreateInfo(ImageIdentifyMode.FullScan);
        _state = State.Done;
        return true;
    }

    // Ends a header walk with what it read of the bitstream, if anything
    private void FinishHeaderWalk()
    {
        // The only capture of a header walk holds the first bytes of the bitstream
        if (_isProbingHeader)
        {
            ProbeBitstream(_captures[0].Buffer.Span);
            _isProbingHeader = false;
        }

        _result = CreateInfo(ImageIdentifyMode.Header);
        _state = State.Done;
    }

    // Reads the color description of the bitstream from the first bytes of a coded item or of a sample. These bytes are a
    // prefix: when they do not hold the whole header of the bitstream, the color description stays unknown, and the bitstream
    // is validated by a full scan or by a load
    private void ProbeBitstream(ReadOnlySpan<byte> prefix)
    {
        var configuration = ColorConfiguration;
        if (_binding.TryLocateBitstreamHeader(configuration, prefix, out var end) is not true)
            return;

        HeifBitstreamFormat format;
        try
        {
            format = _binding.ReadBitstreamFormat(_context.Scope, configuration, prefix[..end], operatingPoint: 0);
        }
        catch (ImageException)
        {
            return;
        }

        SetBitstreamColorDescription(format);
    }

    // A full scan verifies that the bitstream of each coded item has the sample format of its configuration record
    private void InspectCodedItems(HeifCodedImage image)
    {
        for (var i = 0; i < image.Tiles.Length; i++)
        {
            // The operating point that the item selects must exist, as a load requires
            var format = GetBitstreamFormat(image, i);
            EnsureMatchesConfiguration(image, format);
            if (ReferenceEquals(image, _plan!.Color) && _plan.Root is null)
                SetBitstreamColorDescription(format);
        }
    }

    /// <summary>Gets the list that a full scan adds the duration of each image of a sequence that is shown to, when a caller needs them.</summary>
    public List<FrameDuration>? FrameDurations { get; init; }

    /// <summary>Gets the number of coded items whose bitstream the walk read the headers of: a diagnostic.</summary>
    public int InspectedItemCount { get; private set; }

    // Reads the format of the bitstream of a coded item, whose operating point and configuration record are properties of
    // the item, once whatever the number of images and tiles that use it
    private HeifBitstreamFormat GetBitstreamFormat(HeifCodedImage image, int tile)
    {
        var item = image.Tiles[tile];
        if (_itemFormats.TryGetValue(item, out var format))
            return format;

        InspectedItemCount++;
        _context.CancellationToken.ThrowIfCancellationRequested();
        var configuration = GetConfigurationRecord(image, tile);
        var record = image.ConfigurationRecords[tile];
        if (!_recordFormats.TryGetValue(record, out var recordFormat))
        {
            recordFormat = _binding.ReadBitstreamFormatOfRecord(_context.Scope, configuration);
            _recordFormats.Add(record, recordFormat);
        }

        format = recordFormat ?? _binding.ReadBitstreamFormatOfData(_context.Scope, configuration, GetItemData(item), image.OperatingPoints[tile]);
        _itemFormats.Add(item, format);
        return format;
    }

    /// <summary>Verifies that the bitstream of a coded item has the sample format that its configuration record declares.</summary>
    public static void EnsureMatchesConfiguration(HeifCodedImage image, in HeifBitstreamFormat format)
    {
        if (!image.HasSampleFormat(format))
            throw image.Binding.Invalid($"the bitstream of an {image.Binding.CodecName} image does not match its configuration record.");
    }

    /// <summary>Verifies that the bitstream of a track has the sample format that its configuration record declares.</summary>
    public static void EnsureMatchesConfiguration(HeifCodecBinding binding, HeifTrack track, in HeifBitstreamFormat format)
    {
        if (!format.HasSampleFormat(track.BitDepth, track.IsMonochrome, track.SubsamplingX, track.SubsamplingY))
            throw binding.Invalid($"the bitstream of an {binding.CodecName} track does not match its configuration record.");
    }

    /// <summary>
    /// Sets the color description of the image from the header of its bitstream, unless a <c>colr</c> property describes it.
    /// </summary>
    public void SetBitstreamColorDescription(in HeifBitstreamFormat format)
    {
        if (_nclx is not null)
            return;

        // Without 'colr' box, the matrix coefficients of the bitstream convert the samples
        HeifYuvConverter.EnsureSupported(_binding, format.MatrixCoefficients, format.IsMonochrome, format.SubsamplingX, format.SubsamplingY, format.ColorPrimaries, format.TransferCharacteristics);
        _bitstreamMatrix = format.MatrixCoefficients;
        if (!format.ColorDescriptionPresent)
            return;

        // The pixels of an image that is built from other images are red, green and blue samples in full range
        _metadata.Metadata.Cicp ??= _plan is { Root: not null }
            ? new CicpColorDescription((byte)format.ColorPrimaries, (byte)format.TransferCharacteristics, 0, fullRange: true)
            : new CicpColorDescription((byte)format.ColorPrimaries, (byte)format.TransferCharacteristics, (byte)format.MatrixCoefficients, format.FullRange);
    }

    /// <summary>Gets the configuration record of a coded item of an image: the payload of its box, in the <c>meta</c> box.</summary>
    public ReadOnlySpan<byte> GetConfigurationRecord(HeifCodedImage image, int tile)
    {
        var (offset, length) = image.ConfigurationRecords[tile];
        return _meta is { } meta ? meta.Span.Slice(offset, length) : default;
    }

    // The configuration record of the color image or of the color track, where the header of the bitstream may be
    private ReadOnlySpan<byte> ColorConfiguration => _movie is { } movie ? movie.Color.ConfigurationRecord : _plan is { } plan ? GetConfigurationRecord(plan.Color, 0) : default;

    /// <summary>Gets the data of a captured item.</summary>
    public ReadOnlySpan<byte> GetItemData(HeifItem item)
    {
        GetItemBuffer(item, out var data, out var length);
        return data.AsSpan(0, length);
    }

    /// <summary>Gets the buffer that holds the data of a captured item, which starts at index 0.</summary>
    public void GetItemBuffer(HeifItem item, out byte[] data, out int length)
    {
        // The captures of the items, found once until the captures change: each tile of a grid looks for its own
        if (_itemCaptures is null || _itemCapturesVersion != _captures.Version)
        {
            _itemCaptures ??= new(ReferenceEqualityComparer.Instance);
            _itemCaptures.Clear();
            _itemCapturesVersion = _captures.Version;
            foreach (var capture in _captures)
            {
                if (capture.Item is { } owner)
                {
                    _itemCaptures[owner] = _itemCaptures.TryGetValue(owner, out var found) ? (found.First, found.Count + 1) : (capture, 1);
                }
            }
        }

        if (!_itemCaptures.TryGetValue(item, out var captures))
            throw new InvalidOperationException("The item was not captured.");

        var (first, count) = captures;

        if (count > 1)
            first = Merge(item, first);

        data = first.Buffer.Data;
        length = first.Buffer.Length;
    }

    // Concatenates the extents of an item into its first capture
    private Capture Merge(HeifItem item, Capture first)
    {
        long total = 0;
        foreach (var capture in _captures)
        {
            if (ReferenceEquals(capture.Item, item))
                total += capture.Buffer.Length;
        }

        var merged = new Capture(_context.Scope, item, first.Offset, total, first.IsItemData);
        var index = -1;
        for (var i = 0; i < _captures.Count; i++)
        {
            var capture = _captures[i];
            if (!ReferenceEquals(capture.Item, item))
                continue;

            merged.Buffer.Append(capture.Buffer.Span);
            capture.Dispose();
            if (index < 0)
            {
                index = i;
            }
            else
            {
                _captures.RemoveAt(i);
                i--;
            }
        }

        _captures[index] = merged;
        return merged;
    }

    private void ReleaseRetained()
    {
        foreach (var (_, data) in _retained)
        {
            data.Dispose();
        }

        _retained.Clear();
        _isRetaining = false;
    }

    private ImageInfo CreateInfo(ImageIdentifyMode mode)
    {
        bool isMonochrome;
        bool hasAlpha;
        int bitDepth;
        int? frameCount = 1;
        if (_movie is { } movie)
        {
            isMonochrome = movie.Color.IsMonochrome;
            hasAlpha = movie.Alpha is not null;
            bitDepth = movie.Color.BitDepth;

            // The images of a fragmented sequence are counted when the file was read to its end
            frameCount = movie.IsFragmented && (mode is ImageIdentifyMode.Header || !_isAtEndOfInput) ? null : (int)Math.Min(movie.FrameCount, int.MaxValue);
        }
        else
        {
            var plan = _plan!;
            isMonochrome = plan.Root is null && plan.Color.IsMonochrome;
            hasAlpha = plan.HasAlpha;
            bitDepth = plan.Root is null ? plan.Color.BitDepth : plan.RootBitDepth;
        }

        // The matrix coefficients come from the 'colr' box, or else from the bitstream, which a header walk does not read
        var matrix = _nclx?.MatrixCoefficients ?? _bitstreamMatrix;
        ImageColorModel colorModel;
        if (_plan is { Root: not null })
        {
            // An image that is built from other images is made of red, green and blue pixels with alpha
            colorModel = ImageColorModel.Rgba;
        }
        else if (isMonochrome)
        {
            colorModel = hasAlpha ? ImageColorModel.GrayscaleAlpha : ImageColorModel.Grayscale;
        }
        else if (matrix is null)
        {
            colorModel = ImageColorModel.Unknown;
        }
        else if (matrix is Av1Constants.McIdentity)
        {
            colorModel = hasAlpha ? ImageColorModel.Rgba : ImageColorModel.Rgb;
        }
        else
        {
            colorModel = ImageColorModel.YCbCr;
        }

        // The file has the format of its items, which only the walk tells: the codec may be there for the other format of the family
        ImageDecoderSwitches.ThrowIfDisabled(_binding.Format);
        return new ImageInfo(
            _binding.Format,
            CanvasSize,
            PixelFormat,
            colorModel,
            bitDepth,
            frameCount,
            isAnimated: frameCount is { } count ? count > 1 : Animation is not null,
            hasPosterFrame: false,
            mayHaveTransparency: hasAlpha,
            Animation,
            _metadata.Metadata,
            mode);
    }

    // ISO/IEC 14496-12, section 8.2.1 "Movie Box": the image sequence of the file
    private void ProcessMovie()
    {
        var payload = _movieData!.Span;
        // A header walk locates the first sample only, where the sequence header of the bitstream is
        // A codec that reorders its images needs the samples that follow the one of an image to output it
        var reordered = Math.Max(_binding.MaxReorderedSamples, _alternateBinding?.MaxReorderedSamples ?? 0);
        _maxSequenceFrames = (int)Math.Min(_context.Limits.MaxFrames + 1L, int.MaxValue);
        var maxSamples = _walk is StructureWalk.Header ? 1 : (int)Math.Min((long)_maxSequenceFrames + reordered, int.MaxValue);

        var movie = HeifMovieBox.Parse(_binding, _alternateBinding, payload, _context.Scope, maxSamples);
        if (movie.Timeline is not null && maxSamples > 1 && movie.Color.LocatedSampleCount < movie.SampleCount)
        {
            // An edit list that selects parts of the media may show images that are not the first ones of the track,
            // after images that it leaves out: every sample is located (their tables are charged to the scope), and the
            // frame limit applies to the images that are shown. A sample takes no byte of the sample table when all of them
            // have the same size: the samples beyond the frame limit are charged to the work of the input, which bounds the
            // ones that are left out
            var hiddenSamples = (movie.SampleCount - movie.Color.LocatedSampleCount) * (movie.Alpha is null ? 1L : 2L);
            movie.Dispose();
            _context.Tracker.Work.Charge(HiddenSampleUnits * hiddenSamples);
            movie = HeifMovieBox.Parse(_binding, _alternateBinding, payload, _context.Scope, int.MaxValue);
        }

        _movie = movie;
        SetBinding(movie.Binding);
        var color = movie.Color;
        _context.Limits.EnsureCanvasWithinLimits(color.Size.Width, color.Size.Height);
        _nclx = color.Nclx;
        if (color.Nclx is { } nclx)
            HeifYuvConverter.EnsureSupported(_binding, nclx.MatrixCoefficients, color.IsMonochrome, color.SubsamplingX, color.SubsamplingY, nclx.ColorPrimaries, nclx.TransferCharacteristics);

        _metadata.Metadata.Cicp = color.Nclx;
        _metadata.Metadata.Orientation = color.Orientation;
        _metadata.Metadata.PixelAspectRatio = color.PixelAspectRatio;
        _metadata.Metadata.ContentLightLevel = color.ContentLightLevel;
        _metadata.Metadata.MasteringDisplay = color.MasteringDisplay;
        if (color.IccProfile.Length > 0)
        {
            _metadata.Charge(color.IccProfile.Length);
            _metadata.TryAdoptIccProfile(payload.Slice(color.IccProfile.Offset, color.IccProfile.Length).ToArray(), color.IsMonochrome);
        }

        if (_walk is StructureWalk.Header)
        {
            _movieData.Dispose();
            _movieData = null;

            // Without 'colr' box, the color description is the one of the bitstream: the walk goes on to its first bytes
            var needsBitstream = color.Nclx is null && !color.IsMonochrome;
            if (needsBitstream && _binding.TryLocateBitstreamHeader(ColorConfiguration, default, out _) is true)
            {
                // The configuration record has the header of the bitstream
                ProbeBitstream(default);
            }
            else if (needsBitstream && color.LocatedSampleCount > 0 && color.GetSampleOffset(0) >= _position)
            {
                _captures.Add(new Capture(_context.Scope, item: null, color.GetSampleOffset(0), Math.Min(color.GetSampleSize(0), HeaderProbeLength), isItemData: false));
                _isProbingHeader = true;
                return;
            }

            FinishHeaderWalk();
            return;
        }

        ScheduleSequenceMetadata(color, payload);

        // A full scan counts the images, and walks their samples without keeping more than the first one of each track
        if (_walk is StructureWalk.FullScan)
        {
            for (long i = 0; i < movie.FrameCount; i++)
            {
                _context.Tracker.ChargeScannedFrame();
            }

            AddFrameDurations(movie, 0);
        }

        // The samples whose data the walk captures
        ChargeSampleCaptures((long)color.LocatedSampleCount + (movie.Alpha?.LocatedSampleCount ?? 0));
        for (var i = 0; i < color.LocatedSampleCount; i++)
        {
            ScheduleSample(color, i);
            if (movie.Alpha is { } alpha && i < alpha.LocatedSampleCount)
                ScheduleSample(alpha, i);
        }

        foreach (var (offset, data) in _retained)
        {
            Feed(offset, data.Span);
        }

        ReleaseRetained();
        _movieData.Dispose();
        _movieData = null;
        _meta?.Dispose();
        _meta = null;
        if (_walk is StructureWalk.Decode)
        {
            _context.Sequential?.OnHeader(CreateInfo(ImageIdentifyMode.Header));
            _observer!.OnHeaderComplete(this);
            _returnNow = _context.TryConsumeYield();
        }

    }

    // Adds the durations of the images that were described from an index of the track. Every sample is located: the frame
    // limit applies to the samples of a track without timeline
    private void AddFrameDurations(HeifMovieBox movie, long first)
    {
        if (FrameDurations is not { } durations)
            return;

        for (var i = first; i < movie.SampleCount; i++)
        {
            if (movie.TryGetNextDuration((int)i, out var duration))
            {
                durations.Add(duration);
            }
        }
    }

    // Charges the captures of the samples that are scheduled and of the ones that will be, before they are created
    private void ChargeSampleCaptures(long additionalCount)
    {
        _sampleCaptures?.Dispose();
        _sampleCaptures = null;
        var count = _captures.Count + additionalCount - UnchargedSampleCaptures;
        if (count > 0)
        {
            _sampleCaptures = _context.Scope.Charge(SampleCaptureBytes * count, AllocationKind.DecoderState);
        }
    }

    // Schedules the capture of a sample of an image sequence
    private void ScheduleSample(HeifTrack track, int index)
    {
        var size = track.GetSampleSize(index);
        _scheduledBytes += size;
        if (_scheduledBytes > _context.Limits.MaxEncodedBytes)
            throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, _context.Limits.MaxEncodedBytes, _scheduledBytes);

        var storesData = _walk is StructureWalk.Decode || index is 0;
        _captures.Add(new Capture(_context.Scope, item: null, track.GetSampleOffset(index), size, isItemData: false, storesData) { Track = track, SampleIndex = index });
    }

    // ISO/IEC 14496-12, section 8.8 "Movie Fragments": the samples of the fragment follow the samples that are known. Their
    // data follow the 'moof' box, where the walk captures them as they go by
    private void ProcessFragment()
    {
        var movie = _movie!;
        var color = movie.Color;
        var alpha = movie.Alpha;
        var (colorCount, alphaCount) = (color.LocatedSampleCount, alpha?.LocatedSampleCount ?? 0);
        var samplesBefore = color.SampleCount;

        // A full scan keeps the first sample of each track, which it verifies at the end, and forgets the other ones
        // once they went by; a decoding walk released the samples of the images it produced
        var firstNeeded = _walk is StructureWalk.Decode ? _nextFrame : color.LocatedSampleCount;
        if (_walk is not StructureWalk.Decode)
        {
            for (var i = _captures.Count - 1; i >= 0; i--)
            {
                if (_captures[i] is { Track: not null, SampleIndex: > 0, IsComplete: true } capture)
                {
                    _captures.RemoveAt(i);
                    capture.Dispose();
                }
            }
        }

        var maxSamples = (int)Math.Min(_context.Limits.MaxFrames + 1L, int.MaxValue);
        HeifMovieFragment.Parse(_fragmentData!.Span, _fragmentOffset, movie, _context.Scope, firstNeeded, maxSamples);
        _fragmentData.Dispose();
        _fragmentData = null;
        if (_walk is StructureWalk.FullScan)
        {
            for (var i = samplesBefore; i < color.SampleCount; i++)
            {
                _context.Tracker.ChargeScannedFrame();
            }

            AddFrameDurations(movie, samplesBefore);
        }

        ChargeSampleCaptures((long)color.LocatedSampleCount - colorCount + (alpha is null ? 0 : (long)alpha.LocatedSampleCount - alphaCount));

        // The data of a fragment follow its description: what is behind the position of the walk is gone
        for (var i = colorCount; i < color.LocatedSampleCount; i++)
        {
            EnsureAhead(color, i);
            ScheduleSample(color, i);
        }

        if (alpha is not null)
        {
            for (var i = alphaCount; i < alpha.LocatedSampleCount; i++)
            {
                EnsureAhead(alpha, i);
                ScheduleSample(alpha, i);
            }
        }

        void EnsureAhead(HeifTrack track, int index)
        {
            if (track.GetSampleOffset(index) < _position)
                throw _binding.Unsupported($"The samples of a fragment of the {_binding.Name} image sequence precede the fragment.", "fragmented image sequence whose data precede their fragment");
        }
    }

    // The Exif and XMP items of an image sequence are the ones of the 'meta' box of its track, or else of the 'meta' box
    // of the file when it precedes the 'moov' box. They are data of the file, located as the items of a still image are
    private void ScheduleSequenceMetadata(HeifTrack color, ReadOnlySpan<byte> moviePayload)
    {
        ReadOnlySpan<byte> metaPayload;
        if (color.Meta.Length > 0)
        {
            metaPayload = moviePayload.Slice(color.Meta.Offset, color.Meta.Length);
        }
        else if (_meta is not null)
        {
            metaPayload = _meta.Span;
        }
        else
        {
            return;
        }

        var meta = HeifMetaBox.Parse(metaPayload, _binding, _context.CancellationToken);
        foreach (var item in meta.Items.Values.OrderBy(item => item.Id))
        {
            // An item whose metadata were removed
            if (item.IsEmpty)
                continue;

            if (item.Type is HeifFormat.Exif)
            {
                _sequenceExif ??= item;
            }
            else if (item.IsXmp)
            {
                _sequenceXmp ??= item;
            }
        }

        if (_sequenceExif is not null)
            AddItemCaptures(meta, _sequenceExif, isMetadata: true);

        if (_sequenceXmp is not null)
            AddItemCaptures(meta, _sequenceXmp, isMetadata: true);

        FillItemData(meta, metaPayload);
        _hasPendingSequenceMetadata = _sequenceExif is not null || _sequenceXmp is not null;
    }

    // Adopts the metadata items of the sequence once their data went by
    private bool TryAdoptSequenceMetadata()
    {
        if (!_hasPendingSequenceMetadata)
            return true;

        if (!AreCapturesComplete(CaptureKind.Item))
            return false;

        AdoptItemMetadata(_sequenceExif, _sequenceXmp);
        _hasPendingSequenceMetadata = false;
        MetadataVersion++;
        return true;
    }

    // Produces the images of the sequence whose samples are captured, in order
    private bool TryAdvanceSequence()
    {
        var movie = _movie!;
        if (_walk is not StructureWalk.Decode)
        {
            // A full scan ends when every sample went by; it verifies the first sample of each track. The samples of a
            // fragmented sequence go by until the end of the file
            if (!AreCapturesComplete(CaptureKind.All))
                return false;

            if (movie.IsFragmented)
            {
                if (!_isAtEndOfInput)
                    return false;

                EnsureFragmentsAreWhole(movie);
            }

            TryAdoptSequenceMetadata();
            var first = FindSample(movie.Color, 0);
            var format = _binding.ReadBitstreamFormat(_context.Scope, movie.Color.ConfigurationRecord, first.Buffer.Span, operatingPoint: 0);
            EnsureMatchesConfiguration(_binding, movie.Color, format);
            SetBitstreamColorDescription(format);
            if (movie.Alpha is { } alphaTrack)
                EnsureMatchesConfiguration(_binding, alphaTrack, _binding.ReadBitstreamFormat(_context.Scope, alphaTrack.ConfigurationRecord, FindSample(alphaTrack, 0).Buffer.Span, operatingPoint: 0));

            _result = CreateInfo(ImageIdentifyMode.FullScan);
            _state = State.Done;
            return true;
        }

        while (true)
        {
            // The images of the track are read in their order. The ones that the edit list leaves out are decoded too:
            // the images that follow may refer to them, and a file is read to the last of its samples, so that one that is
            // cut short never reads as a whole one
            if (_nextFrame >= movie.SampleCount)
            {
                // The decoder may have given every image before its last samples: they are read all the same, as a full
                // scan reads them, so that a file that cuts them short fails both
                if (!AreCapturesComplete(CaptureKind.Sample))
                    return false;

                // The images of a fragmented sequence come with its fragments, until the end of the file
                if (movie.IsFragmented)
                {
                    if (!_isAtEndOfInput)
                        return false;

                    EnsureFragmentsAreWhole(movie);
                }

                _result = CreateInfo(ImageIdentifyMode.FullScan);
                _state = State.Done;
                return true;
            }

            // The alpha plane of an image of a fragmented sequence may be described by a later fragment
            if (movie.Alpha is { } pendingAlpha && _nextFrame >= pendingAlpha.SampleCount)
            {
                if (_isAtEndOfInput)
                    throw _binding.Invalid("the alpha track does not have the number of images of the color track.");

                return false;
            }

            if (!_hasFrameTiming)
            {
                _isFrameShown = movie.TryGetNextDuration(_nextFrame, out _frameDuration);
                _hasFrameTiming = true;
            }

            // The metadata items are adopted as soon as their data went by, and the last image waits for them: the images
            // that follow their data have them, at the latest the last one
            if (!TryAdoptSequenceMetadata() && _isFrameShown && _shownFrames == movie.FrameCount - 1)
                return false;

            // The samples beyond the frame limit of the operation are not located: the limit was reported before. Every
            // sample of a sequence whose edit list selects parts of its media is located
            var locatedFrames = movie.Timeline is null ? Math.Min(movie.Color.LocatedSampleCount, _maxSequenceFrames) : movie.Color.LocatedSampleCount;
            if (_nextFrame >= locatedFrames)
                throw new ImageResourceLimitException(ImageResourceLimitKind.Frames, _context.Limits.MaxFrames, _nextFrame + 1L);

            // The samples are in decoding order: the decoder is given samples until it has the next image to present,
            // which is written, or decoded only when the edit list leaves it out
            bool proceed;
            while (!(_isFrameShown ? _observer!.TryWriteSequenceFrame(this, _frameDuration, out proceed) : _observer!.TrySkipSequenceFrame(this, out proceed)))
            {
                if (_nextSample >= movie.Color.LocatedSampleCount)
                {
                    if (_isSequenceEnded)
                        throw _binding.Invalid("the image sequence has fewer images than samples.");

                    _isSequenceEnded = true;
                    _observer.OnSequenceEnd(this);
                    continue;
                }

                var color = FindSample(movie.Color, _nextSample);
                var alpha = movie.Alpha is null ? null : FindSample(movie.Alpha, _nextSample);
                if (!color.IsComplete || alpha is { IsComplete: false })
                    return false;

                _observer.OnSequenceSample(this, color.Buffer, alpha?.Buffer);
                _fedSamples.Add(color);
                if (alpha is not null)
                    _fedSamples.Add(alpha);

                _nextSample++;
            }

            // The samples that the decoder was given are not needed any more
            foreach (var capture in _fedSamples)
            {
                Release(capture);
            }

            _fedSamples.Clear();
            _nextFrame++;
            _hasFrameTiming = false;
            if (_isFrameShown)
                _shownFrames++;

            if (!proceed)
            {
                _result = CreateInfo(ImageIdentifyMode.FullScan);
                _state = State.Done;
                return true;
            }

            if (_context.TryConsumeYield())
                return true;
        }

        static void EnsureFragmentsAreWhole(HeifMovieBox movie)
        {
            var binding = movie.Binding;
            if (movie.SampleCount is 0)
                throw binding.Invalid("the image sequence has no image.");

            if (movie.Alpha is { } alpha && alpha.SampleCount != movie.SampleCount)
                throw binding.Invalid("the alpha track does not have the number of images of the color track.");
        }

        Capture FindSample(HeifTrack track, int index)
        {
            foreach (var capture in _captures)
            {
                if (ReferenceEquals(capture.Track, track) && capture.SampleIndex == index)
                    return capture;
            }

            throw new InvalidOperationException("The sample was not scheduled.");
        }

        void Release(Capture capture)
        {
            _captures.Remove(capture);
            capture.Dispose();
        }
    }

    private enum CaptureKind
    {
        All,
        Item,
        Sample,
    }

    // The captures, with a version that changes when one is added, removed or replaced, and one that does not change when one
    // is removed. The samples of a sequence are removed in their order, from the start of the list. The unused places of the
    // array are null
    private sealed class CaptureList
    {
        private Capture[] _items = new Capture[16];
        private int _start;

        public int Version { get; private set; }

        public int AdditionVersion { get; private set; }

        public int Count { get; private set; }

        public Capture this[int index]
        {
            get => _items[_start + index];
            set
            {
                _items[_start + index] = value;
                Version++;
                AdditionVersion++;
            }
        }

        public void Add(Capture capture)
        {
            if (_start + Count == _items.Length)
            {
                // The places before the start are used again when they are at least half of the list
                var items = _start >= _items.Length / 2 ? _items : new Capture[checked(_items.Length * 2)];
                _items.AsSpan(_start, Count).CopyTo(items);
                if (ReferenceEquals(items, _items))
                    items.AsSpan(Count).Clear();

                _items = items;
                _start = 0;
            }

            _items[_start + Count] = capture;
            Count++;
            Version++;
            AdditionVersion++;
        }

        public void RemoveAt(int index)
        {
            var items = _items.AsSpan(_start, Count);
            if (index < Count / 2)
            {
                items[..index].CopyTo(items[1..]);
                items[0] = null!;
                _start++;
            }
            else
            {
                items[(index + 1)..].CopyTo(items[index..]);
                items[^1] = null!;
            }

            Count--;
            Version++;
        }

        public void Remove(Capture capture) => RemoveAt(_items.AsSpan(_start, Count).IndexOf(capture));

        public void Clear()
        {
            _items.AsSpan().Clear();
            _start = 0;
            Count = 0;
            Version++;
            AdditionVersion++;
        }

        public ReadOnlySpan<Capture>.Enumerator GetEnumerator() => ((ReadOnlySpan<Capture>)_items.AsSpan(_start, Count)).GetEnumerator();
    }

    private sealed class Capture(AllocationScope scope, HeifItem? item, long offset, long length, bool isItemData, bool storesData = true) : IDisposable
    {
        private long _skippedLength;

        // A sequence schedules many samples: the buffer of a sample is created when its first bytes come
        private WebPPayloadBuffer? _buffer = item is null ? null : new(scope, storesData ? length : 0);

        /// <summary>Gets the item that the extent belongs to, or <see langword="null"/> for a sample of an image sequence.</summary>
        public HeifItem? Item { get; } = item;

        /// <summary>Gets the track of a sample of an image sequence.</summary>
        public HeifTrack? Track { get; init; }

        /// <summary>Gets the index of a sample in its track.</summary>
        public int SampleIndex { get; init; }

        /// <summary>Gets the offset of the extent: in the file, or in the <c>idat</c> box.</summary>
        public long Offset { get; } = offset;

        public long Length { get; } = length;

        public bool IsItemData { get; } = isItemData;

        /// <summary>Gets the bytes of the extent; empty when the walk only verifies that they are present.</summary>
        public WebPPayloadBuffer Buffer => _buffer ??= new(scope, storesData ? Length : 0);

        /// <summary>Gets the number of bytes of the extent that went by.</summary>
        public long ReceivedLength => storesData ? _buffer?.Length ?? 0 : _skippedLength;

        public bool IsComplete => ReceivedLength == Length;

        public void Append(ReadOnlySpan<byte> data)
        {
            if (storesData)
            {
                Buffer.Append(data);
            }
            else
            {
                _skippedLength += data.Length;
            }
        }

        public void Dispose() => _buffer?.Dispose();
    }
}
