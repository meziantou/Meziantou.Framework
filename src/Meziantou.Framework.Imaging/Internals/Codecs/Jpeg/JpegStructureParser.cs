using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Incremental JPEG marker walker (ITU-T T.81, JFIF, EXIF, ICC.1 Annex B): bounded marker segments (at most 65,535 bytes
/// are buffered), the frame header, scan headers, and the boundaries of entropy-coded segments (byte stuffing and restart
/// markers). It never decodes entropy-coded data or allocates coefficients.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Header walk: stops before the first SOS marker (not consumed); a frame header must precede it.</description></item>
/// <item><description>Full scan: walks every scan to EOI; metadata after the first scan (for example COM) is included.</description></item>
/// <item><description>Decode: like a full scan, with every segment and entropy-coded byte delivered to a <see cref="JpegDecodeObserver"/>.</description></item>
/// </list>
/// Supported: baseline (SOF0), extended sequential (SOF1, or SOF9 with arithmetic coding) and progressive (SOF2, or
/// SOF10 with arithmetic coding) frames of 8-bit or
/// 12-bit samples, and lossless frames (SOF3, or SOF11 with arithmetic coding) of 2-bit to 16-bit samples, with 1, 3 or 4 components (a
/// 4-component frame is CMYK or YCCK: it is identified here, and decoded only
/// with a color conversion, see <see cref="JpegDecoder"/>). A baseline frame only has 8-bit samples by definition; a
/// 12-bit one is read as an extended sequential frame, as common decoders do. Recognized and rejected with
/// <see cref="UnsupportedImageFeatureException"/>: other precisions than 8 and 12 bits of the frames that are not lossless, DNL-defined heights, other component counts and sampling factors that do not divide the largest factors.
/// Malformed or misplaced markers and segments, a missing frame header or scan, interleaved scans of more than 10 blocks
/// per MCU, progressive scans with invalid spectral selection, successive approximation or coefficient progression (see
/// <see cref="ValidateProgressiveScan"/>), a lossless frame whose precision is not between 2 and 16 bits, lossless scans
/// with an invalid predictor or point transform (see <see cref="ValidateLosslessScan"/>), and truncation (including a
/// missing EOI) are
/// <see cref="InvalidImageContentException"/>. Table contents (DQT/DHT/DAC) are validated by the decoder only.
/// <para>
/// Hierarchical images (T.81 Annex J, B.3): a DHP segment gives the size, the precision and the components of the image,
/// then a non-differential frame (of any other process) codes a reduced image, and each differential frame (SOF5-7,
/// SOF13-15) the difference from the reconstruction of the previous one, expanded by 2 horizontally or vertically as the
/// EXP segment before it says. Each frame codes every component of the DHP segment, with its sampling factors, at the
/// precision of the image; it has the size of the previous frame expanded, and the last one has the size of the image.
/// A frame that codes other components is <see cref="UnsupportedImageFeatureException"/>; the other inconsistencies are
/// <see cref="InvalidImageContentException"/>. <see cref="FrameMarker"/>, <see cref="Components"/>,
/// <see cref="FrameWidth"/> and <see cref="FrameHeight"/> describe the current frame, <see cref="Width"/> and
/// <see cref="Height"/> the image.
/// </para>
/// <para>
/// JPEG-LS (ITU-T T.87): a frame of the SOF55 marker (0xF7) of 2-bit to 16-bit samples, whose scans give the NEAR
/// parameter and the interleave mode (see <see cref="ValidateJpegLsScan"/>), and whose entropy-coded data stuffs a zero
/// bit after each byte 0xFF instead of a zero byte: a byte below 0x80 after 0xFF is data. LSE segments (0xF8) of preset
/// coding parameters are read by the decoder; mapping tables (palettes), the dimensions of LSE segments of type 4, the
/// extensions of T.870 are <see cref="UnsupportedImageFeatureException"/>, and so are the HP color transforms (APP8
/// <c>mrfx</c>) other than 1, 2 and 3 of three 8-bit components of the same size, a transform that changes after the
/// first scan, and a JPEG-LS frame in a hierarchical image, which T.87 does not define.
/// </para>
/// <para>
/// Lenient decoding (<see cref="ImageCodecContext.IsLenient"/>, JPEG files only): the input may end without EOI marker, or
/// with its first byte only, once the frame is complete (<see cref="IsFrameComplete"/>). The walk then ends the last scan
/// (<see cref="JpegDecodeObserver.OnScanEndAtEndOfInput"/>, which checks that it has all its MCUs) and the image as at
/// EOI. libjpeg-turbo, FFmpeg and Apple ImageIO decode such a file to the pixels of the file with its EOI marker.
/// Bytes between two segments that do not start a marker are skipped up to the next 0xFF byte, as libjpeg-turbo does
/// (strict decoding rejects them: ITU-T T.81, B.1.1.2, has every segment start with a marker).
/// </para>
/// </remarks>
internal sealed class JpegStructureParser : ImageParser<ImageInfo>
{
    private const byte MarkerSof0 = 0xC0;
    private const byte MarkerSof1 = 0xC1;
    private const byte MarkerSof2 = 0xC2;
    private const byte MarkerSof3 = 0xC3;
    private const byte MarkerSof9 = 0xC9;
    private const byte MarkerSof10 = 0xCA;
    private const byte MarkerSof11 = 0xCB;
    private const byte MarkerSof5 = 0xC5;
    private const byte MarkerSof6 = 0xC6;
    private const byte MarkerSof7 = 0xC7;
    private const byte MarkerSof13 = 0xCD;
    private const byte MarkerSof14 = 0xCE;
    private const byte MarkerSof15 = 0xCF;
    private const byte MarkerDht = 0xC4;
    private const byte MarkerJpg = 0xC8;
    private const byte MarkerDac = 0xCC;
    private const byte MarkerSoi = 0xD8;
    private const byte MarkerEoi = 0xD9;
    private const byte MarkerSos = 0xDA;
    private const byte MarkerDqt = 0xDB;
    private const byte MarkerDnl = 0xDC;
    private const byte MarkerDri = 0xDD;
    private const byte MarkerDhp = 0xDE;
    private const byte MarkerExp = 0xDF;
    private const byte MarkerApp0 = 0xE0;
    private const byte MarkerApp1 = 0xE1;
    private const byte MarkerApp2 = 0xE2;
    private const byte MarkerApp8 = 0xE8;
    private const byte MarkerApp14 = 0xEE;
    private const byte MarkerJpegLsFrame = 0xF7;
    private const byte MarkerJpegLsExtension = 0xF8;
    private const byte MarkerCom = 0xFE;

    private static ReadOnlySpan<byte> XmpSignature => "http://ns.adobe.com/xap/1.0/\0"u8;

    private static ReadOnlySpan<byte> IccSignature => "ICC_PROFILE\0"u8;

    private readonly ImageCodecContext _context;
    private readonly StructureWalk _walk;
    private readonly JpegDecodeObserver? _observer;
    private readonly DecodedMetadataBuilder _metadata;
    private readonly bool _lenient;

    private State _state;
    private int _scanCount;
    private bool _firstScanReached;

    // Hierarchical images: the components of the DHP segment, and the expansion of the EXP segment for the next frame
    private JpegComponent[]? _imageComponents;
    private (bool Horizontal, bool Vertical) _pendingExpansion;

    // Whether the first frame is lossless: a differential frame of a hierarchical image may use another process
    private bool _isFirstFrameLossless;

    // The components coded by a scan (bit i for the component i of the frame header)
    private int _scannedComponents;
    private SortedDictionary<int, byte[]>? _iccChunks;
    private int _iccChunkCount;
    private bool _iccInvalid;
    private ImageInfo? _result;

    // Progressive frames: the successive approximation state of each coefficient of each component (64 per component, in
    // zig-zag order): -1 before its first scan, then the Al of the last scan that coded it
    private sbyte[]? _coefficientBits;

    public JpegStructureParser(ImageCodecContext context, StructureWalk walk, JpegDecodeObserver? observer = null)
        : base(ImageFormat.Jpeg)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (walk == StructureWalk.Decode)
        {
            ArgumentNullException.ThrowIfNull(observer);
        }

        _context = context;
        _walk = walk;
        _observer = walk == StructureWalk.Decode ? observer : null;
        _metadata = new DecodedMetadataBuilder(context.Tracker, ImageFormat.Jpeg);
        _lenient = context.IsLenient && _observer is not { IsEmbedded: true };
    }

    private enum State
    {
        StartOfImage,
        Marker,
        EntropyCodedData,
        Done,
    }

    /// <summary>
    /// Gets the SOF marker of the frame (0xC0 baseline, 0xC1 extended sequential, 0xC2 progressive, 0xC3 lossless, 0xC9,
    /// 0xCA and 0xCB the extended sequential, progressive and lossless ones with arithmetic coding), or 0 before the frame
    /// header.
    /// </summary>
    public byte FrameMarker { get; private set; }

    public bool IsProgressive => FrameMarker is MarkerSof2 or MarkerSof10 or MarkerSof6 or MarkerSof14;

    /// <summary>Gets a value indicating whether the scans are arithmetic coded rather than Huffman coded.</summary>
    public bool IsArithmetic => FrameMarker is MarkerSof9 or MarkerSof10 or MarkerSof11 or MarkerSof13 or MarkerSof14 or MarkerSof15;

    /// <summary>
    /// Gets a value indicating whether the frame is lossless (T.81 Annex H): its scans code the samples themselves, from
    /// their prediction, instead of the coefficients of their transform.
    /// </summary>
    public bool IsLossless => FrameMarker is MarkerSof3 or MarkerSof11 or MarkerSof7 or MarkerSof15;

    /// <summary>Gets a value indicating whether the image is hierarchical (a DHP segment precedes its frames).</summary>
    public bool IsHierarchical { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the current frame is a differential frame of a hierarchical image (T.81 J.1.3): it
    /// codes the difference from the reconstruction of the previous frame, without DC prediction or sample prediction.
    /// </summary>
    public bool IsDifferential => FrameMarker is MarkerSof5 or MarkerSof6 or MarkerSof7 or MarkerSof13 or MarkerSof14 or MarkerSof15;

    /// <summary>Gets the width of the current frame: the width of the image, or of a frame of a hierarchical image.</summary>
    public int FrameWidth { get; private set; }

    /// <summary>Gets the height of the current frame.</summary>
    public int FrameHeight { get; private set; }

    /// <summary>Gets a value indicating whether the reference of the current differential frame is expanded horizontally (EXP).</summary>
    public bool ExpandsHorizontally { get; private set; }

    /// <summary>Gets a value indicating whether the reference of the current differential frame is expanded vertically (EXP).</summary>
    public bool ExpandsVertically { get; private set; }

    /// <summary>Gets the number of frames that have started (one, or more in a hierarchical image).</summary>
    public int FrameCount { get; private set; }

    /// <summary>Gets a value indicating whether the frame is a JPEG-LS frame (ITU-T T.87, SOF55).</summary>
    public bool IsJpegLs => FrameMarker == MarkerJpegLsFrame;

    /// <summary>
    /// Gets the HP color transform of a JPEG-LS frame (APP8 <c>mrfx</c>, from the LOCO-I implementation of HP, which CharLS
    /// writes): 0 for none, or 1, 2 or 3, which the decoder undoes.
    /// </summary>
    public byte JpegLsColorTransform { get; private set; }

    /// <summary>Gets the number of bits of a sample (8 or 12, or 2 to 16 for a lossless frame), or 0 before the frame header.</summary>
    public int Precision { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public Size Size => new(Width, Height);

    /// <summary>Gets the frame components, in frame-header order.</summary>
    public IReadOnlyList<JpegComponent> Components { get; private set; } = [];

    /// <summary>Gets a value indicating whether a JFIF APP0 segment was found.</summary>
    public bool HasJfif { get; private set; }

    /// <summary>Gets the Adobe APP14 color transform (0: none/RGB, 1: YCbCr, 2: YCCK), or <see langword="null"/>.</summary>
    public byte? AdobeTransform { get; private set; }

    /// <summary>Gets the color model of the encoded samples.</summary>
    /// <remarks>
    /// Four components are inks. The Adobe APP14 segment (Adobe Technical Note #5116, "Supporting the DCT Filters in
    /// PostScript Level 2", section 18) says whether the first three are coded as luma and chroma: transform 0 is CMYK
    /// and transform 2 is YCCK. Without the segment nothing was transformed (CMYK); the value 1 is defined for three
    /// components only and is read as YCCK, as common decoders do for any nonzero value.
    /// <para>
    /// Three components that no segment describes are YCbCr, unless their identifiers are 'R', 'G' and 'B' or the frame is
    /// lossless with the sampling factors 1x1 for every component: libjpeg-turbo, FFmpeg and the browsers read the latter
    /// as RGB, which its encoders write (a conversion to YCbCr would lose the samples). FFmpeg, which writes lossless YCbCr
    /// frames without any segment, gives them other factors, 1x2 for every component when none is subsampled.
    /// </para>
    /// </remarks>
    public ImageColorModel ColorModel
    {
        get
        {
            if (Components.Count == 1)
                return ImageColorModel.Grayscale;

            if (Components.Count == 4)
                return AdobeTransform is null or 0 ? ImageColorModel.Cmyk : ImageColorModel.Ycck;

            // JFIF implies YCbCr: the Adobe transform is read only without a JFIF segment, as libjpeg-turbo does
            // (default_decompress_parms)
            if (AdobeTransform is { } transform && !HasJfif)
                return transform == 0 ? ImageColorModel.Rgb : ImageColorModel.YCbCr;

            // T.87 defines no color transform: the components of a JPEG-LS file are the samples, which is what its
            // encoders write (CharLS, FFmpeg, the ISO reference software)
            if (IsJpegLs)
                return ImageColorModel.Rgb;

            if (!HasJfif && Components.Count == 3 && Components[0].Id == 'R' && Components[1].Id == 'G' && Components[2].Id == 'B')
                return ImageColorModel.Rgb;

            if (!HasJfif && _isFirstFrameLossless && Components.All(component => component is { HorizontalSampling: 1, VerticalSampling: 1 }))
                return ImageColorModel.Rgb;

            return ImageColorModel.YCbCr;
        }
    }

    /// <summary>Gets the metadata collected so far.</summary>
    public ImageMetadata Metadata => _metadata.Metadata;

    /// <summary>Gets the default working representation.</summary>
    public PixelFormat DefaultPixelFormat => DefaultPixelFormats.ForJpeg(Components.Count, Precision);

    public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
    {
        consumed = 0;
        while (true)
        {
            var remaining = buffer[consumed..];
            switch (_state)
            {
                case State.StartOfImage:
                    if (remaining.Length < 2)
                        return ParseStatus.NeedMoreData(2);

                    if (remaining[0] != 0xFF || remaining[1] != MarkerSoi)
                        throw Invalid("The JPEG data does not start with an SOI marker.");

                    consumed += 2;
                    _state = State.Marker;
                    break;

                case State.Marker:
                {
                    if (remaining.Length < 2)
                    {
                        if (!CanEndWithoutEndOfImage(remaining))
                            return ParseStatus.NeedMoreData(2);

                        if (!isEndOfInput)
                            return ParseStatus.NeedMoreDataOrEnd(2);

                        // Lenient decoding: the input ends where the EOI marker is expected
                        consumed += remaining.Length;
                        OnEndOfImage();
                        return ParseStatus.Complete;
                    }

                    if (remaining[0] != 0xFF && _lenient)
                    {
                        // Lenient decoding: bytes between segments are skipped up to the next marker, as libjpeg-turbo
                        // does (next_marker, "extraneous bytes before marker")
                        var next = remaining.IndexOf((byte)0xFF);
                        consumed += next < 0 ? remaining.Length : next;
                        break;
                    }

                    if (remaining[0] != 0xFF)
                        throw Invalid(string.Create(CultureInfo.InvariantCulture, $"A JPEG marker was expected, found 0x{remaining[0]:X2}."));

                    var marker = remaining[1];
                    if (marker == 0xFF)
                    {
                        // Fill byte before a marker
                        consumed++;
                        break;
                    }

                    if (marker == MarkerEoi)
                    {
                        consumed += 2;
                        OnEndOfImage();
                        return ParseStatus.Complete;
                    }

                    if (marker == 0x01)
                    {
                        // TEM: no length
                        consumed += 2;
                        break;
                    }

                    if (marker is 0x00 or MarkerSoi or (>= 0xD0 and <= 0xD7))
                        throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG marker 0xFF{marker:X2} is not valid here."));

                    if (marker == MarkerSos && !_firstScanReached)
                    {
                        if (!OnFirstScan())
                            return ParseStatus.Complete;

                        // Sequential readers: yield before the first SOS segment, which the next call processes
                        if (TryYield())
                            return ParseStatus.Complete;
                    }

                    if (remaining.Length < 4)
                        return ParseStatus.NeedMoreData(4);

                    var length = BinaryPrimitives.ReadUInt16BigEndian(remaining[2..]);
                    if (length < 2)
                        throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG segment 0xFF{marker:X2} has an invalid length {length}."));

                    var total = 2 + length;
                    if (remaining.Length < total)
                        return ParseStatus.NeedMoreData(total);

                    var payload = remaining.Slice(4, length - 2);
                    ProcessSegment(marker, payload);
                    _observer?.OnSegment(marker, payload);
                    consumed += total;
                    if (marker == MarkerSos)
                    {
                        _scanCount++;
                        _state = State.EntropyCodedData;
                    }

                    break;
                }

                case State.EntropyCodedData:
                {
                    if (remaining.IsEmpty)
                    {
                        if (!CanEndWithoutEndOfImage(remaining))
                            return ParseStatus.NeedMoreData(1);

                        if (!isEndOfInput)
                            return ParseStatus.NeedMoreDataOrEnd(1);

                        if (!EndScanAtEndOfInput())
                            return ParseStatus.Complete;

                        break;
                    }

                    var index = remaining.IndexOf((byte)0xFF);
                    if (index != 0)
                    {
                        var data = index < 0 ? remaining : remaining[..index];
                        _observer?.OnEntropyData(data);
                        consumed += data.Length;
                        break;
                    }

                    if (remaining.Length < 2)
                    {
                        if (!CanEndWithoutEndOfImage(remaining))
                            return ParseStatus.NeedMoreData(2);

                        if (!isEndOfInput)
                            return ParseStatus.NeedMoreDataOrEnd(2);

                        // The first byte of the EOI marker
                        consumed++;
                        if (!EndScanAtEndOfInput())
                            return ParseStatus.Complete;

                        break;
                    }

                    var next = remaining[1];
                    if (next == 0x00 || next is >= 0xD0 and <= 0xD7 || (next < 0x80 && IsJpegLs))
                    {
                        // Stuffed 0xFF or restart marker: part of the entropy-coded segment. In JPEG-LS data, a zero bit
                        // is stuffed after 0xFF: any byte below 0x80 follows it
                        _observer?.OnEntropyData(remaining[..2]);
                        consumed += 2;
                        break;
                    }

                    if (next == 0xFF)
                    {
                        consumed++;
                        break;
                    }

                    _state = State.Marker;
                    if (_observer?.OnScanEnd() == false)
                    {
                        _state = State.Done;
                        return ParseStatus.Complete;
                    }

                    if (TryYield())
                        return ParseStatus.Complete;

                    break;
                }

                default:
                    return ParseStatus.Complete;
            }
        }
    }

    public override ImageInfo GetResult() => _result ?? throw new InvalidOperationException("The JPEG structure was not parsed.");

    private bool OnFirstScan()
    {
        if (FrameMarker == 0)
            throw Invalid("The JPEG scan is not preceded by a frame header (SOF).");

        if (IsJpegLs && JpegLsColorTransform != 0)
        {
            // The transforms of three components of the same size, modulo 2^8
            if (JpegLsColorTransform > 3 || Components.Count != 3 || Precision != 8 || Components.Any(component => component.HorizontalSampling != Components[0].HorizontalSampling || component.VerticalSampling != Components[0].VerticalSampling))
                throw Unsupported(string.Create(CultureInfo.InvariantCulture, $"The HP color transform {JpegLsColorTransform} of JPEG-LS (APP8 mrfx) is only supported for the transforms 1, 2 and 3 of three 8-bit components of the same size."), "JPEG-LS HP color transform");
        }

        _firstScanReached = true;

        // The ICC chunks found before the first scan form the profile that labels the decoded pixels
        CompleteIccProfile();
        if (_walk == StructureWalk.Header)
        {
            _result = CreateInfo(ImageIdentifyMode.Header);
            _state = State.Done;
            return false;
        }

        if (_walk == StructureWalk.FullScan)
        {
            _context.Tracker.ChargeScannedFrame();
        }

        _context.Sequential?.OnHeader(CreateInfo(ImageIdentifyMode.Header));
        _observer?.OnHeaderComplete(this);
        return true;
    }

    private bool TryYield() => _walk == StructureWalk.Decode && _context.TryConsumeYield();

    /// <summary>
    /// Gets a value indicating whether every coefficient of every component is coded: each component by a scan of a
    /// sequential or lossless frame, or to its last bit (<c>Al = 0</c>) by the scans of a progressive frame. Arithmetic
    /// coding never is: its decoder reads missing bytes as zeros (T.81 D.2.6), so a cut in its last scan would not be
    /// detected.
    /// </summary>
    private bool IsFrameComplete()
    {
        if (IsArithmetic || Components.Count == 0 || IsHierarchical)
            return false;

        if (_coefficientBits is not null)
            return !_coefficientBits.AsSpan().ContainsAnyExcept((sbyte)0);

        return _scannedComponents == (1 << Components.Count) - 1;
    }

    /// <summary>
    /// Gets a value indicating whether the input may end here, before the EOI marker (lenient decoding): what remains is
    /// nothing or the first byte of a marker, and the frame is complete.
    /// </summary>
    private bool CanEndWithoutEndOfImage(ReadOnlySpan<byte> remaining) => _lenient && remaining is [] or [0xFF] && IsFrameComplete();

    /// <summary>Ends the last scan where the input ends (lenient decoding); the walk then reaches the end of the image.</summary>
    /// <returns><see langword="false"/> when the walk stops.</returns>
    private bool EndScanAtEndOfInput()
    {
        _state = State.Marker;
        if (_observer?.OnScanEndAtEndOfInput() == false)
        {
            _state = State.Done;
            return false;
        }

        return !TryYield();
    }

    private void OnEndOfImage()
    {
        if (_scanCount == 0)
            throw Invalid("The JPEG data has no scan.");

        if (IsHierarchical && (FrameWidth != Width || FrameHeight != Height))
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The last frame of the hierarchical JPEG image is {FrameWidth}x{FrameHeight}, not the {Width}x{Height} of the image."));

        _state = State.Done;
        _result = CreateInfo(ImageIdentifyMode.FullScan);
        _observer?.OnEnd(this);
    }

    private void ProcessSegment(byte marker, ReadOnlySpan<byte> payload)
    {
        switch (marker)
        {
            case MarkerSof0:
            case MarkerSof1:
            case MarkerSof2:
            case MarkerSof3:
            case MarkerSof9:
            case MarkerSof10:
            case MarkerSof11:
            case MarkerSof5 or MarkerSof6 or MarkerSof7 or MarkerSof13 or MarkerSof14 or MarkerSof15:
            case MarkerDhp:
                ProcessFrameHeader(marker, payload);
                break;

            case MarkerExp:
                ProcessExpansion(payload);
                break;

            case MarkerJpg:
                throw Unsupported("The JPEG extension marker JPG (0xFFC8) is not supported.", "JPEG extensions");

            case MarkerJpegLsFrame:
                ProcessFrameHeader(marker, payload);
                break;

            case MarkerJpegLsExtension:
                ProcessJpegLsExtension(payload);
                break;

            case MarkerApp8:
                if (payload.Length >= 5 && payload.StartsWith("mrfx"u8))
                {
                    ProcessJpegLsColorTransform(payload[4]);
                }

                break;

            case MarkerSos:
                ProcessScanHeader(payload);
                break;

            case MarkerDri:
                if (payload.Length != 2)
                    throw Invalid("The JPEG DRI segment must be 4 bytes long.");

                break;

            case MarkerDht or MarkerDqt or MarkerDac or MarkerDnl:
                // Tables are parsed by the decoder; they are bounded segments
                break;

            case MarkerApp0:
                if (payload.Length >= 12 && payload.StartsWith("JFIF\0"u8))
                {
                    HasJfif = true;
                    _metadata.TrySetResolution(ResolutionConversion.FromJfifDensity(payload[7], BinaryPrimitives.ReadUInt16BigEndian(payload[8..]), BinaryPrimitives.ReadUInt16BigEndian(payload[10..])));
                }

                break;

            case MarkerApp1:
                if (payload.StartsWith("Exif\0\0"u8))
                {
                    _metadata.TryAdoptExif(payload[6..]);
                }
                else if (payload.StartsWith(XmpSignature))
                {
                    _metadata.TryAdoptXmp(payload[XmpSignature.Length..]);
                }

                break;

            case MarkerApp2:
                if (payload.StartsWith(IccSignature))
                {
                    AddIccChunk(payload[IccSignature.Length..]);
                }

                break;

            case MarkerApp14:
                if (payload.Length >= 12 && payload.StartsWith("Adobe"u8))
                {
                    AdobeTransform ??= payload[11];
                }

                break;

            case MarkerCom:
                _metadata.Charge(payload.Length);
                _metadata.AddText(ImageTextEntry.CommentKeyword, Encoding.Latin1.GetString(payload));
                break;

            case <= 0xBF:
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG marker 0xFF{marker:X2} is reserved."));
        }
    }

    /// <summary>
    /// Reads the HP color transform of an APP8 <c>mrfx</c> segment. The transform applies to the whole frame and is
    /// validated when the first scan starts: it cannot change after it.
    /// </summary>
    private void ProcessJpegLsColorTransform(byte transform)
    {
        if (!_firstScanReached)
        {
            JpegLsColorTransform = transform;
            return;
        }

        if (IsJpegLs && transform != JpegLsColorTransform)
            throw Unsupported("A JPEG-LS HP color transform (APP8 mrfx) that changes after the first scan is not supported.", "JPEG-LS HP color transform");
    }

    /// <summary>Reads an EXP segment (T.81 B.3.3): the expansion of the reference of the next differential frame.</summary>
    private void ProcessExpansion(ReadOnlySpan<byte> payload)
    {
        if (!IsHierarchical || FrameCount == 0)
            throw Invalid("A JPEG EXP segment is not between the frames of a hierarchical image.");

        if (payload.Length != 1)
            throw Invalid("The JPEG EXP segment must be 3 bytes long.");

        var horizontal = payload[0] >> 4;
        var vertical = payload[0] & 0x0F;
        if (horizontal > 1 || vertical > 1)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG EXP segment expands by Eh = {horizontal}, Ev = {vertical}; each is 0 or 1."));

        _pendingExpansion = (horizontal == 1, vertical == 1);
    }

    private void ProcessFrameHeader(byte marker, ReadOnlySpan<byte> payload)
    {
        var differential = marker is MarkerSof5 or MarkerSof6 or MarkerSof7 or MarkerSof13 or MarkerSof14 or MarkerSof15;
        if (marker == MarkerJpegLsFrame && IsHierarchical)
            throw Unsupported("JPEG-LS frames in a hierarchical JPEG image are not supported.", "JPEG-LS hierarchical");

        if (marker == MarkerDhp)
        {
            if (IsHierarchical || FrameMarker != 0)
                throw Invalid("The JPEG DHP segment is not the only one, before the frames.");
        }
        else if (differential && !IsHierarchical)
            throw Invalid("A differential JPEG frame is not in a hierarchical image (no DHP segment precedes it).");
        else if (FrameMarker != 0 && !IsHierarchical)
            throw Invalid("The JPEG data has several frame headers.");

        if (payload.Length < 6)
            throw Invalid("The JPEG frame header is truncated.");

        var precision = payload[0];
        var height = BinaryPrimitives.ReadUInt16BigEndian(payload[1..]);
        var width = BinaryPrimitives.ReadUInt16BigEndian(payload[3..]);
        var count = payload[5];
        if (count == 0 || payload.Length != 6 + (3 * count))
            throw Invalid("The JPEG frame header length does not match its component count.");

        var components = new JpegComponent[count];
        for (var i = 0; i < count; i++)
        {
            var entry = payload.Slice(6 + (3 * i), 3);
            var component = new JpegComponent(entry[0], (byte)(entry[1] >> 4), (byte)(entry[1] & 0x0F), entry[2]);
            if (component.HorizontalSampling is < 1 or > 4 || component.VerticalSampling is < 1 or > 4)
                throw Invalid("A JPEG sampling factor is not between 1 and 4.");

            if (component.QuantizationTable > 3)
                throw Invalid("A JPEG quantization table selector is greater than 3.");

            for (var j = 0; j < i; j++)
            {
                if (components[j].Id == component.Id)
                    throw Invalid("The JPEG frame header has duplicate component identifiers.");
            }

            components[i] = component;
        }

        if (width == 0)
            throw Invalid("The JPEG frame width is zero.");

        if (marker is MarkerSof3 or MarkerSof11 or MarkerSof7 or MarkerSof15 or MarkerJpegLsFrame or MarkerDhp)
        {
            if (precision is < 2 or > 16)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The precision of the lossless JPEG frame is {precision} bits; it must be between 2 and 16."));
        }
        else if (precision is not (8 or 12))
            throw Unsupported(string.Create(CultureInfo.InvariantCulture, $"{precision}-bit JPEG precision is not supported (only 8-bit and 12-bit samples)."), "JPEG " + precision.ToString(CultureInfo.InvariantCulture) + "-bit precision");

        if (height == 0)
            throw Unsupported("JPEG images whose height is defined by a DNL marker are not supported.", "JPEG DNL height");

        // The container of a lossless datastream may take its stored samples whatever their number (DNG)
        if (count is not (1 or 3 or 4) && !(count == 2 && marker == MarkerSof3 && _observer is { AcceptsTwoComponentLosslessFrames: true }))
            throw Unsupported(string.Create(CultureInfo.InvariantCulture, $"JPEG images with {count} components are not supported."), "JPEG " + count.ToString(CultureInfo.InvariantCulture) + " components");

        if (count > 1)
        {
            // Chroma upsampling by integral factors only (T.81 allows any factors; fractional ratios are a recognized unsupported mode)
            var maxHorizontal = components.Max(component => component.HorizontalSampling);
            var maxVertical = components.Max(component => component.VerticalSampling);
            if (components.Any(component => maxHorizontal % component.HorizontalSampling != 0 || maxVertical % component.VerticalSampling != 0))
                throw Unsupported("JPEG images whose sampling factors do not divide the largest factors (non-integral sampling ratios) are not supported.", "JPEG non-integral sampling ratios");
        }

        if (marker == MarkerDhp)
        {
            // The image: its frames follow
            IsHierarchical = true;
            Precision = precision;
            Width = width;
            Height = height;
            Components = components;
            _context.Limits.EnsureCanvasWithinLimits(Width, Height);
            return;
        }

        if (IsHierarchical)
        {
            ValidateHierarchicalFrame(differential, precision, width, height, components);
            FrameMarker = marker;
            if (FrameCount == 0)
            {
                _isFirstFrameLossless = IsLossless;
            }

            FrameWidth = width;
            FrameHeight = height;
            (ExpandsHorizontally, ExpandsVertically) = _pendingExpansion;
            _pendingExpansion = default;
            Components = components;
            FrameCount++;
            _scannedComponents = 0;
            _coefficientBits = null;
            if (IsProgressive)
            {
                _coefficientBits = new sbyte[64 * count];
                _coefficientBits.AsSpan().Fill(-1);
            }

            return;
        }

        FrameMarker = marker;
        FrameCount = 1;
        _isFirstFrameLossless = IsLossless;
        Precision = precision;
        Width = width;
        Height = height;
        FrameWidth = width;
        FrameHeight = height;
        Components = components;
        if (marker is MarkerSof2 or MarkerSof10)
        {
            _coefficientBits = new sbyte[64 * count];
            _coefficientBits.AsSpan().Fill(-1);
        }

        _context.Limits.EnsureCanvasWithinLimits(Width, Height);
    }

    /// <summary>
    /// Validates a frame of a hierarchical image against the DHP segment and the previous frame: the precision and the
    /// components of the image, a non-differential first frame and differential other frames, and the size of the
    /// previous frame expanded as the EXP segment says.
    /// </summary>
    private void ValidateHierarchicalFrame(bool differential, int precision, int width, int height, JpegComponent[] components)
    {
        if (precision != Precision)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"A frame of the hierarchical JPEG image has {precision}-bit samples; the image has {Precision}-bit samples."));

        var image = _imageComponents ??= [.. Components];
        if (components.Length != image.Length || components.Where((component, i) => component.Id != image[i].Id || component.HorizontalSampling != image[i].HorizontalSampling || component.VerticalSampling != image[i].VerticalSampling).Any())
            throw Unsupported("The frames of a hierarchical JPEG image that do not code every component of the image, with its sampling factors, are not supported.", "JPEG hierarchical partial frames");

        if (FrameCount == 0 && differential)
            throw Invalid("The first frame of the hierarchical JPEG image is a differential frame.");

        if (FrameCount > 0 && !differential)
            throw Invalid("A frame after the first one of the hierarchical JPEG image is not a differential frame.");

        if (width > Width || height > Height)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"A frame of the hierarchical JPEG image is {width}x{height}, larger than the {Width}x{Height} of the image."));

        if (FrameCount > 0)
        {
            // The reference is the previous frame, expanded by 2 in the directions of the EXP segment
            var (horizontal, vertical) = _pendingExpansion;
            if ((horizontal ? (width + 1) / 2 : width) != FrameWidth || (vertical ? (height + 1) / 2 : height) != FrameHeight)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The differential frame of {width}x{height} does not have the size of its reference, a frame of {FrameWidth}x{FrameHeight}{(horizontal || vertical ? " expanded" : "")}."));
        }
    }

    private void ProcessScanHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
            throw Invalid("The JPEG scan header is empty.");

        var count = payload[0];
        if (count is < 1 or > 4 || payload.Length != 1 + (2 * count) + 3)
            throw Invalid("The JPEG scan header length does not match its component count.");

        for (var i = 0; i < count; i++)
        {
            var id = payload[1 + (2 * i)];
            var found = false;
            for (var index = 0; index < Components.Count; index++)
            {
                if (Components[index].Id == id)
                {
                    found = true;
                    _scannedComponents |= 1 << index;
                }
            }

            if (!found)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG scan refers to the unknown component {id}."));

            for (var j = 0; j < i; j++)
            {
                if (payload[1 + (2 * j)] == id)
                    throw Invalid("The JPEG scan header has duplicate components.");
            }
        }

        if (count > 1 && !IsJpegLs)
        {
            // T.81 B.2.3: an interleaved MCU has at most 10 blocks
            var blocks = 0;
            for (var i = 0; i < count; i++)
            {
                var id = payload[1 + (2 * i)];
                var component = Components.First(component => component.Id == id);
                blocks += component.HorizontalSampling * component.VerticalSampling;
            }

            if (blocks > 10)
                throw Invalid("The JPEG interleaved scan has more than 10 blocks per MCU.");
        }

        if (_coefficientBits is not null)
        {
            ValidateProgressiveScan(payload, count);
        }
        else if (IsLossless)
        {
            ValidateLosslessScan(payload, count);
        }
        else if (IsJpegLs)
        {
            ValidateJpegLsScan(payload, count);
        }
    }

    /// <summary>
    /// Validates the parameters of a JPEG-LS scan (ITU-T T.87 C.2.3): the interleave mode <c>ILV</c> is 0 (one component),
    /// 1 (lines) or 2 (samples, of components of the same size). <c>NEAR</c> is checked by the decoder, against MAXVAL. A
    /// mapping table selector and a point transform are <see cref="UnsupportedImageFeatureException"/>.
    /// </summary>
    private void ValidateJpegLsScan(ReadOnlySpan<byte> payload, int count)
    {
        var parameters = payload[(1 + (2 * count))..];
        var interleave = parameters[1];
        if (interleave > 2)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG-LS interleave mode {interleave} is not 0, 1 or 2."));

        if (interleave == 0 && count != 1)
            throw Invalid("A JPEG-LS scan of several components is not interleaved (ILV = 0).");

        if ((parameters[2] & 0x0F) != 0)
            throw Unsupported("The point transform of JPEG-LS scans is not supported.", "JPEG-LS point transform");

        for (var i = 0; i < count; i++)
        {
            if (payload[2 + (2 * i)] != 0)
                throw Unsupported("JPEG-LS mapping tables (palettes) are not supported.", "JPEG-LS mapping tables");
        }

        if (interleave == 2 && Components.Count > 1)
        {
            // The samples of the components are coded in turn: they have the same size
            var firstId = payload[1];
            var first = Components.First(component => component.Id == firstId);
            for (var i = 1; i < count; i++)
            {
                var id = payload[1 + (2 * i)];
                var component = Components.First(component => component.Id == id);
                if (component.HorizontalSampling != first.HorizontalSampling || component.VerticalSampling != first.VerticalSampling)
                    throw Invalid("A sample-interleaved JPEG-LS scan (ILV = 2) codes components of different sizes.");
            }
        }
    }

    /// <summary>
    /// Validates a JPEG-LS preset parameters segment (LSE, ITU-T T.87 C.2.4.1): the coding parameters (type 1, read by the
    /// decoder) are accepted; mapping tables (types 2 and 3), oversize dimensions (type 4) and the types of T.870 are
    /// <see cref="UnsupportedImageFeatureException"/>.
    /// </summary>
    private void ProcessJpegLsExtension(ReadOnlySpan<byte> payload)
    {
        if (FrameMarker != 0 && !IsJpegLs)
            throw Invalid("A JPEG-LS LSE segment is in a frame that is not a JPEG-LS frame.");

        if (payload.IsEmpty)
            throw Invalid("The JPEG-LS LSE segment is empty.");

        switch (payload[0])
        {
            case 1:
                if (payload.Length != 11)
                    throw Invalid("The JPEG-LS LSE segment of preset coding parameters must be 13 bytes long.");

                break;

            case 2 or 3:
                throw Unsupported("JPEG-LS mapping tables (palettes) are not supported.", "JPEG-LS mapping tables");

            case 4:
                throw Unsupported("JPEG-LS images whose dimensions are given by an LSE segment are not supported.", "JPEG-LS oversize dimensions");

            default:
                throw Unsupported(string.Create(CultureInfo.InvariantCulture, $"The JPEG-LS LSE segment of type {payload[0]} (ITU-T T.870 extensions) is not supported."), "JPEG-LS extensions");
        }
    }

    /// <summary>
    /// Validates the parameters of a scan of a lossless frame (ITU-T T.81 B.2.3 and H.1.2): <c>Ss</c> selects a predictor,
    /// 1 to 7 (0 is for the differential frames of the hierarchical mode), and <c>Al</c> is the point transform, which
    /// leaves at least one bit of the samples. <c>Se</c> and <c>Ah</c> have no meaning and are ignored, like the
    /// parameters of the scans of a sequential frame.
    /// </summary>
    private void ValidateLosslessScan(ReadOnlySpan<byte> payload, int count)
    {
        var parameters = payload[(1 + (2 * count))..];
        var predictor = parameters[0];
        var pointTransform = parameters[2] & 0x0F;
        if (IsDifferential)
        {
            // T.81 J.1.3: the differences of a differential frame are coded without prediction
            if (predictor != 0)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG differential lossless scan selects the predictor {predictor}; it must be 0."));

            if (pointTransform != 0)
                throw Unsupported("The point transform of the differential lossless frames of hierarchical JPEG images is not supported.", "JPEG hierarchical point transform");
        }
        else if (predictor is < 1 or > 7)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG lossless scan selects the predictor {predictor}; it must be between 1 and 7."));

        if (pointTransform >= Precision)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The point transform of the JPEG lossless scan ({pointTransform}) leaves no bit of the {Precision}-bit samples."));
    }

    /// <summary>
    /// Validates the spectral selection and successive approximation of a progressive scan (ITU-T T.81 G.1.1.1) and tracks
    /// the progression of every coefficient: a DC scan codes only the DC coefficient (<c>Ss = Se = 0</c>, possibly
    /// interleaved), an AC scan one component and a band <c>1 &lt;= Ss &lt;= Se &lt;= 63</c>; <c>Ah</c> and <c>Al</c> are at most
    /// 13 and a refinement (<c>Ah &gt; 0</c>) lowers the bit position by one (<c>Al = Ah - 1</c>). A first scan (<c>Ah = 0</c>)
    /// codes only coefficients no scan coded yet, a refinement only coefficients whose last scan had <c>Al = Ah</c>, and AC
    /// coefficients follow the component's first DC scan. Every accepted scan advances the state of each coefficient of its
    /// band, which can advance at most 14 times: the scan work is bounded (at most 64 x 14 passes per component).
    /// </summary>
    private void ValidateProgressiveScan(ReadOnlySpan<byte> payload, int count)
    {
        var parameters = payload[(1 + (2 * count))..];
        var start = parameters[0];
        var end = parameters[1];
        var high = parameters[2] >> 4;
        var low = parameters[2] & 0x0F;
        if (start > end || end > 63)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG progressive scan has an invalid spectral selection (Ss = {start}, Se = {end})."));

        if (start == 0 && end != 0)
            throw Invalid("A JPEG progressive scan codes the DC and AC coefficients together (Ss = 0, Se > 0).");

        if (start > 0 && count != 1)
            throw Invalid("A JPEG progressive AC scan codes several components.");

        if (high > 13 || low > 13)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG successive approximation bit position is greater than 13 (Ah = {high}, Al = {low})."));

        if (high != 0 && low != high - 1)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"A JPEG refinement scan must refine one bit (Ah = {high}, Al = {low})."));

        for (var i = 0; i < count; i++)
        {
            var id = payload[1 + (2 * i)];
            var index = 0;
            while (Components[index].Id != id)
            {
                index++;
            }

            var bits = _coefficientBits.AsSpan(64 * index, 64);
            if (start > 0 && bits[0] < 0)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG progressive scan codes AC coefficients of the component {id} before its DC coefficient."));

            for (var k = start; k <= end; k++)
            {
                if (high == 0 && bits[k] >= 0)
                    throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The coefficient {k} of the JPEG component {id} is coded by several first scans (Ah = 0)."));

                if (high != 0 && bits[k] != high)
                    throw Invalid(bits[k] < 0
                        ? string.Create(CultureInfo.InvariantCulture, $"The JPEG refinement scan of the coefficient {k} of the component {id} precedes its first scan.")
                        : string.Create(CultureInfo.InvariantCulture, $"The JPEG refinement scan of the coefficient {k} of the component {id} expects Al = {high} from the previous scan, which had Al = {bits[k]}."));

                bits[k] = (sbyte)low;
            }
        }
    }

    private void AddIccChunk(ReadOnlySpan<byte> data)
    {
        // ICC.1 Annex B: 1-based sequence number, total count, then the chunk bytes
        if (_iccInvalid || _metadata.Metadata.IccProfile is not null)
            return;

        if (data.Length < 2 || data[0] == 0 || data[1] == 0 || data[0] > data[1] || (_iccChunkCount != 0 && _iccChunkCount != data[1]))
        {
            _iccInvalid = true;
            _iccChunks = null;
            return;
        }

        _iccChunkCount = data[1];
        _iccChunks ??= [];
        if (!_iccChunks.TryAdd(data[0], []))
        {
            _iccInvalid = true;
            _iccChunks = null;
            return;
        }

        _metadata.Charge(data.Length - 2);
        _iccChunks[data[0]] = data[2..].ToArray();
    }

    private void CompleteIccProfile()
    {
        if (_iccChunks is null || _iccChunks.Count != _iccChunkCount)
            return;

        var length = 0;
        foreach (var chunk in _iccChunks.Values)
        {
            length += chunk.Length;
        }

        var profile = new byte[length];
        var offset = 0;
        foreach (var chunk in _iccChunks.Values)
        {
            chunk.CopyTo(profile, offset);
            offset += chunk.Length;
        }

        _iccChunks = null;
        _metadata.TryAdoptIccProfile(profile, Components.Count switch
        {
            1 => IccProfileColorSpace.Gray,
            4 => IccProfileColorSpace.Cmyk,
            _ => IccProfileColorSpace.Rgb,
        });
    }

    private ImageInfo CreateInfo(ImageIdentifyMode mode)
    {
        CompleteIccProfile();
        return new ImageInfo(
            ImageFormat.Jpeg,
            Size,
            DefaultPixelFormat,
            ColorModel,
            bitsPerComponent: Precision,
            frameCount: 1,
            isAnimated: false,
            hasPosterFrame: false,
            mayHaveTransparency: false,
            animation: null,
            _metadata.Metadata,
            mode);
    }

    private static UnsupportedImageFeatureException Unsupported(string message, string feature) => new(message, ImageFormat.Jpeg, feature);

    private static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.Jpeg);
}
