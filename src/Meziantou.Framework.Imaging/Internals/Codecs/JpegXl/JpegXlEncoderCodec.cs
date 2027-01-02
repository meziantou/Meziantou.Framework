using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The JPEG XL encoder: a lossless Modular codestream or a lossy VarDCT one (ISO/IEC 18181-1), bare or, when EXIF or XMP
/// metadata are written or when the codestream exceeds level 5, in the container (ISO/IEC 18181-2).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Lossless layout: grayscale pixel formats are one gray channel, the others three color channels; a pixel format with
/// alpha adds an alpha channel of the same depth. Every frame is a regular Modular frame that covers the image and
/// replaces it, in groups of 256 samples: a frame of one group is a single section, otherwise each group is a section.
/// Below the effort 3 (<see cref="JpegXlLosslessFrameEncoder.MinEffort"/>), each group holds its own tree and its own
/// codes, so that a frame is compressed group by group; from it, one tree and one code learned from the whole frame are
/// in <c>LfGlobal</c> (<see cref="JpegXlLosslessFrameEncoder"/>), and a frame of one group is also coded the first way, the
/// smaller of the two being kept.
/// </description></item>
/// <item><description>
/// Lossy layout: the image is stored in XYB and every frame is a VarDCT frame (<see cref="JpegXlVarDctEncoder"/>); the
/// alpha channel is a lossless Modular channel of the frame, in the global Modular data when it fits a group, otherwise
/// in the groups of the last pass (<see cref="JpegXlAlphaEncoder"/>).
/// </description></item>
/// <item><description>
/// Container: the signature and file type boxes, the level box when the codestream needs level 10 (samples of more than
/// 8 bits, which do not fit the 16-bit buffers of level 5; more than 2^18 samples on a side or 2^28 in the image; an ICC
/// profile of more than 4 MiB), a first part of the codestream that holds the image header and the ICC profile, the
/// <c>Exif</c> and <c>xml </c> boxes, then one part per frame. Every size is known when it is written: the
/// output is never patched and does not have to be seekable.
/// </description></item>
/// <item><description>
/// A frame header tells whether the frame is the last one, which a writer only knows when it is completed: a frame is
/// compressed when it is given and written when the next one or the completion arrives.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class JpegXlEncoderCodec : ImageEncoderCodec
{
    /// <summary>The largest side of an image of level 10: 2^30 samples.</summary>
    public const int MaxDimension = 1 << 30;

    /// <summary>The largest side of an image of level 5: 2^18 samples.</summary>
    private const int MaxLevel5Dimension = 1 << 18;

    /// <summary>The largest number of pixels of an image of level 5.</summary>
    private const long MaxLevel5PixelCount = 1L << 28;

    /// <summary>The largest ICC profile of a codestream of level 5.</summary>
    private const int MaxLevel5IccProfileLength = 1 << 22;

    public static JpegXlEncoderCodec Instance { get; } = new();

    public override ImageFormat Format => ImageFormat.JpegXl;

    public override ImageEncoderSession CreateSession(ImageEncoderSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Session(options, layers: null);
    }

    /// <summary>
    /// Creates the session of a still image made of layers: frame <c>i</c> given to the session is written with
    /// <paramref name="layers"/>[i], at the size of the frame; the frames may have any size.
    /// </summary>
    /// <param name="options">The options of a still image.</param>
    /// <param name="layers">The layout of each frame: its position, its blending and the slots it uses.</param>
    /// <returns>The session.</returns>
    public static ImageEncoderSession CreateLayeredSession(ImageEncoderSessionOptions options, IReadOnlyList<JpegXlFrameLayout> layers)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(layers);
        return new Session(options, layers);
    }

    private sealed class Session : ImageEncoderSession
    {
        private const int EmitPieceLength = 64 * 1024;
        private const int GroupDimension = 128 << JpegXlHeaderWriter.GroupSizeShift;

        // The slot that holds the previous frame of an animation whose frames are the regions that change
        private const int ReferenceSlot = 1;

        private readonly JpegXlEncoder _encoder;
        private readonly PixelFormat _sourceFormat;
        private readonly int _width;
        private readonly int _height;
        private readonly bool _isAnimated;
        private readonly bool _isGray;
        private readonly bool _hasAlpha;
        private readonly int _bitsPerSample;
        private readonly bool _useContainer;
        private readonly bool _needsLevel10;
        private readonly JpegXlEncoderColor _color;
        private readonly float _intensityTarget;
        private readonly bool _isLossy;
        private readonly JpegXlFrameSettings _frameSettings;
        private JpegXlImageHeader? _imageHeader;
        private readonly byte[]? _icc;
        private readonly byte[]? _exif;
        private readonly byte[]? _xmp;
        private readonly List<ReadOnlyMemory<byte>> _pieces = [];
        private readonly IReadOnlyList<JpegXlFrameLayout>? _layers;
        private readonly bool _optimizeFrames;
        private ImageFrame? _frame;
        private int _frameIndex;
        private PooledBuffer? _displayed;
        private EncodedFrame? _pending;
        private EncodedFrame? _emitting;
        private Step _step;
        private int _pieceIndex;
        private int _pieceOffset;
        private bool _prefixWritten;
        private uint _partIndex;

        public Session(ImageEncoderSessionOptions options, IReadOnlyList<JpegXlFrameLayout>? layers)
            : base(options)
        {
            _encoder = (JpegXlEncoder)options.Encoder;
            _layers = layers;
            _sourceFormat = options.PixelFormat;
            _width = options.CanvasSize.Width;
            _height = options.CanvasSize.Height;
            _isAnimated = options.Capabilities.IsAnimated && layers is null;
            _optimizeFrames = _isAnimated && _encoder.OptimizeFrames;
            _isGray = PixelFormats.IsGrayscale(_sourceFormat);
            _hasAlpha = PixelFormats.HasAlpha(_sourceFormat);
            _bitsPerSample = PixelFormats.GetBitsPerComponent(_sourceFormat);
            var metadata = options.Metadata;
            _icc = metadata.IccProfile?.Data.ToArray();
            _exif = metadata.Exif;
            _xmp = metadata.XmpProfile?.Data.ToArray();
            _needsLevel10 = _bitsPerSample > 8
                || _width > MaxLevel5Dimension
                || _height > MaxLevel5Dimension
                || (long)_width * _height > MaxLevel5PixelCount
                || (layers?.Any(layer => layer.HasCrop && (layer.Width > MaxLevel5Dimension || layer.Height > MaxLevel5Dimension || (long)layer.Width * layer.Height > MaxLevel5PixelCount)) ?? false)
                || _icc is { Length: > MaxLevel5IccProfileLength };
            _useContainer = _needsLevel10 || _exif is not null || _xmp is not null;
            if (_icc is not null)
            {
                _color = JpegXlEncoderColor.IccProfile;
            }
            else if (metadata.Cicp is { } cicp && JpegXlEncoderColor.FromCicp(cicp) is { } enumerated)
            {
                _color = enumerated;
            }
            else
            {
                _color = metadata.TransferFunction == Metadata.ColorTransferFunction.Linear ? JpegXlEncoderColor.LinearSrgb : JpegXlEncoderColor.Srgb;
            }

            // Only the light levels that the intensity target stores are left in the plan
            _intensityTarget = metadata.ContentLightLevel?.MaxContentLightLevel ?? JpegXlImageHeader.DefaultIntensityTarget;
            _isLossy = _encoder.Compression == JpegXlCompression.Lossy;
            _frameSettings = JpegXlFrameSettings.Lossless;
            if (_isLossy)
            {
                // A lossy image is stored in XYB: a decoder converts it to the color space the image declares, which it only
                // knows for an enumerated encoding and for an sRGB profile
                if (metadata.IccProfile is { } profile && !SrgbProfileRecognition.IsSrgb(profile, _sourceFormat))
                    throw new UnsupportedImageFeatureException("Lossy JPEG XL output stores the image in the XYB color space, which requires an sRGB profile or no ICC profile: convert the image with ConvertColorProfile, describe its colors with a CICP description, or use lossless compression.", ImageFormat.JpegXl, "lossy JPEG XL encoding with an ICC profile that is not sRGB");

                if (_color.TransferFunction is JpegXlColorEncoding.TransferPq or JpegXlColorEncoding.TransferHlg)
                    throw new UnsupportedImageFeatureException("Lossy JPEG XL output is not implemented for the PQ and HLG transfer functions: use lossless compression.", ImageFormat.JpegXl, "lossy JPEG XL encoding of PQ or HLG samples");

                // The decoder does not smooth the frame with the Gabor-like filter: measured with SSIMULACRA 2, the sharpening
                // that prepares it made the files 8 % larger at equal quality
                var epfIterations = JpegXlVarDctEncoder.GetEpfIterations(_encoder.Quality);
                var firstPassSigmaScale = JpegXlVarDctEncoder.GetEpfFirstPassSigmaScale(_encoder.Quality);
                _frameSettings = _encoder.Progressive
                    ? new JpegXlFrameSettings { PassShifts = [0, 0, 0], PassDownsampleShifts = [2, 1], PassDownsampleLastPasses = [0, 1], EpfIterations = epfIterations, EpfFirstPassSigmaScale = firstPassSigmaScale }
                    : new JpegXlFrameSettings { EpfIterations = epfIterations, EpfFirstPassSigmaScale = firstPassSigmaScale };
            }
            else if (_encoder.Progressive)
            {
                _frameSettings = new JpegXlFrameSettings { IsModular = true, PassShifts = [0, 0, 0], PassDownsampleShifts = [2, 1], PassDownsampleLastPasses = [0, 1] };
            }
        }

        private enum Step
        {
            None,
            Compress,
            Complete,
            Emit,
        }

        public override void ValidateFrame(ImageFrame frame, bool isPoster)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (!_isAnimated)
                return;

            // Throws UnsupportedImageFeatureException for durations that cannot be stored (strict mode, or above 2^32 - 1 ms)
            var ticks = AnimationTiming.ToJpegXlDuration(frame.Metadata.Duration, _encoder.DurationRounding);
            if (ticks == 0 && Options.ExpectedFrameCount != 1)
                throw new UnsupportedImageFeatureException("A frame of a JPEG XL animation must have a duration: the format defines a frame without duration as a layer of the next frame, which would not be shown as an image.", ImageFormat.JpegXl, "JPEG XL frame without duration");
        }

        public override void BeginPosterFrame(ImageFrame frame) => throw new InvalidOperationException("JPEG XL output has no poster frame.");

        public override void BeginFrame(ImageFrame frame, int index)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (_layers is not null)
            {
                if (index >= _layers.Count)
                    throw new InvalidOperationException("The JPEG XL image has more frames than layers.");
            }
            else if (!_isAnimated && index != 0)
            {
                throw new InvalidOperationException("A still JPEG XL image stores a single frame.");
            }

            _frame = frame;
            _frameIndex = index;
            _step = Step.Compress;
        }

        public override void BeginComplete(int frameCount) => _step = Step.Complete;

        public override bool Encode(ImageOutputBuffer output)
        {
            ArgumentNullException.ThrowIfNull(output);
            switch (_step)
            {
                case Step.Compress:
                {
                    // The previous frame is written now that it is known not to be the last one; this one waits for the next step
                    _pieces.Clear();
                    AddPrefix();
                    AddPendingFrame(isLast: false);
                    _pending = CompressFrame(_frame!);
                    _frame = null;
                    StartEmit();
                    return false;
                }

                case Step.Complete:
                    _pieces.Clear();
                    AddPrefix();
                    AddPendingFrame(isLast: true);
                    StartEmit();
                    return false;

                case Step.Emit:
                    break;

                default:
                    throw new InvalidOperationException("No JPEG XL operation was begun.");
            }

            // Bounded pieces: the writer flushes between calls
            var budget = EmitPieceLength;
            while (budget > 0 && _pieceIndex < _pieces.Count)
            {
                var piece = _pieces[_pieceIndex].Span[_pieceOffset..];
                var count = Math.Min(budget, piece.Length);
                output.Write(piece[..count]);
                budget -= count;
                _pieceOffset += count;
                if (_pieceOffset == _pieces[_pieceIndex].Length)
                {
                    _pieceIndex++;
                    _pieceOffset = 0;
                }
            }

            if (_pieceIndex < _pieces.Count)
                return false;

            _step = Step.None;
            _pieces.Clear();
            _emitting?.Dispose();
            _emitting = null;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pending?.Dispose();
                _pending = null;
                _emitting?.Dispose();
                _emitting = null;
                _pieces.Clear();
                _frame = null;
                _displayed?.Dispose();
                _displayed = null;
            }

            base.Dispose(disposing);
        }

        private void StartEmit()
        {
            _step = Step.Emit;
            _pieceIndex = 0;
            _pieceOffset = 0;
        }

        /// <summary>Queues what precedes the frames, once: the boxes that start a container, the image header with the ICC profile, and the metadata boxes.</summary>
        private void AddPrefix()
        {
            if (_prefixWritten)
                return;

            _prefixWritten = true;
            using var writer = new LsbBitWriter(Options.Scope);
            var animation = _isAnimated ? Options.Animation ?? new Metadata.AnimationMetadata() : null;
            JpegXlHeaderWriter.WriteImageHeader(writer, Options.CanvasSize, _isGray, _bitsPerSample, _hasAlpha, Options.Metadata.Orientation, animation, _color, _isLossy, _intensityTarget);
            if (_isLossy || _encoder.Progressive)
            {
                // The headers are parsed back by the reader of the decoder: the encoder derives nothing from them itself
                using var copy = new LsbBitWriter(Options.Scope);
                JpegXlHeaderWriter.WriteImageHeader(copy, Options.CanvasSize, _isGray, _bitsPerSample, _hasAlpha, Options.Metadata.Orientation, animation, _color, _isLossy, _intensityTarget);
                copy.ZeroPadToByte();
                var bytes = copy.WrittenSpan.ToArray();
                _imageHeader = JpegXlImageHeader.Read(new JpegXlBitReader(bytes, 0, bytes.Length));
            }

            if (_icc is not null)
            {
                JpegXlIccEncoder.Write(writer, _icc, Options.Scope);
            }

            writer.ZeroPadToByte();
            var header = writer.WrittenSpan.ToArray();
            if (!_useContainer)
            {
                _pieces.Add(header);
                return;
            }

            _pieces.Add(JpegXlFormat.ContainerSignature.ToArray());
            _pieces.Add(CreateBoxHeader(JpegXlFormat.FileTypeBox, 12));
            _pieces.Add("jxl \0\0\0\0jxl "u8.ToArray());
            if (_needsLevel10)
            {
                _pieces.Add(CreateBoxHeader(JpegXlFormat.LevelBox, 1));
                _pieces.Add(new byte[] { 10 });
            }

            AddCodestreamPart(header, header.Length, isLast: false);
            if (_exif is not null)
            {
                // The payload starts with the offset of the TIFF header: none
                _pieces.Add(CreateBoxHeader(JpegXlFormat.ExifBox, 4L + _exif.Length));
                _pieces.Add(new byte[4]);
                _pieces.Add(_exif);
            }

            if (_xmp is not null)
            {
                _pieces.Add(CreateBoxHeader(JpegXlFormat.XmlBox, _xmp.Length));
                _pieces.Add(_xmp);
            }
        }

        private void AddPendingFrame(bool isLast)
        {
            if (_pending is not { } frame)
            {
                if (isLast)
                    throw new InvalidOperationException("A JPEG XL image has at least one frame.");

                return;
            }

            _pending = null;
            _emitting?.Dispose();
            _emitting = frame;

            using var writer = new LsbBitWriter(Options.Scope);
            JpegXlHeaderWriter.WriteFrameHeader(writer, _frameSettings, _isLossy, _hasAlpha, _isAnimated ? frame.Duration : null, isLast, frame.Layout, Options.CanvasSize, frame.Atlas is null ? 0 : JpegXlFrameHeader.FlagPatches);
            JpegXlHeaderWriter.WriteToc(writer, CollectionsMarshal.AsSpan(frame.SectionSizes));

            // The atlas of the patches is a hidden frame, in front of the frame
            byte[] header = frame.Atlas is null ? writer.WrittenSpan.ToArray() : [.. frame.Atlas, .. writer.WrittenSpan];
            if (_useContainer)
            {
                AddCodestreamPart(header, header.Length + frame.Sections.Sum(sections => (long)sections.Length), isLast);
            }
            else
            {
                _pieces.Add(header);
            }

            foreach (var sections in frame.Sections)
            {
                _pieces.Add(sections.WrittenMemory);
            }
        }

        /// <summary>Queues the header of a <c>jxlp</c> box and the first bytes of its payload.</summary>
        private void AddCodestreamPart(byte[] firstBytes, long payloadLength, bool isLast)
        {
            var index = _partIndex++ | (isLast ? JpegXlFormat.LastPartFlag : 0);
            var header = new byte[JpegXlFormat.BoxHeaderLength + 4];
            WriteBoxHeader(header, JpegXlFormat.PartialCodestreamBox, 4 + payloadLength);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(JpegXlFormat.BoxHeaderLength), index);
            _pieces.Add(header);
            _pieces.Add(firstBytes);
        }

        private static byte[] CreateBoxHeader(uint type, long payloadLength)
        {
            var header = new byte[JpegXlFormat.BoxHeaderLength];
            WriteBoxHeader(header, type, payloadLength);
            return header;
        }

        private static void WriteBoxHeader(Span<byte> header, uint type, long payloadLength)
        {
            var size = JpegXlFormat.BoxHeaderLength + payloadLength;
            if (size > uint.MaxValue)
                throw new UnsupportedImageFeatureException("A box of the JPEG XL output is larger than 4 GiB.", ImageFormat.JpegXl, "JPEG XL box size");

            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)size);
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], type);
        }

        /// <summary>
        /// Compresses a frame: its sections, one after the other, and their sizes. A layer is the whole frame, at the
        /// position of its layout; a frame of an animation with <see cref="JpegXlEncoder.OptimizeFrames"/> is the rectangle
        /// that changes, blended over the previous frame.
        /// </summary>
        private EncodedFrame CompressFrame(ImageFrame frame)
        {
            uint duration = 0;
            if (_isAnimated)
            {
                duration = AnimationTiming.ToJpegXlDuration(frame.Metadata.Duration, _encoder.DurationRounding);
            }

            var storage = frame.GetStorage();
            var region = new Rectangle(0, 0, storage.Width, storage.Height);
            var layout = JpegXlFrameLayout.Full;
            if (_layers is not null)
            {
                layout = _layers[_frameIndex];
            }
            else if (_optimizeFrames)
            {
                (region, layout) = PlanAnimationFrame(storage);
            }

            if (_isLossy)
                return CompressLossyFrame(frame, region, layout, duration);

            if (_encoder.Progressive)
                return CompressProgressiveFrame(frame, region, layout, duration);

            var scope = Options.Scope;
            var columns = (region.Width + GroupDimension - 1) / GroupDimension;
            var rows = (region.Height + GroupDimension - 1) / GroupDimension;
            var lfDimension = GroupDimension * 8;
            var lfGroupCount = ((region.Width + lfDimension - 1) / lfDimension) * ((region.Height + lfDimension - 1) / lfDimension);
            var colorChannelCount = _isGray ? 1 : 3;
            LsbBitWriter? owned = null;
            try
            {
                var writer = owned = new LsbBitWriter(scope);
                var sizes = new List<int>();
                var total = 0;
                using var lease = frame.GetStorage().AcquireLease();

                // LfGlobal starts with the default LF dequantization
                writer.WriteBool(true);
                if (_encoder.Effort >= JpegXlLosslessFrameEncoder.MinEffort)
                {
                    var pixels = lease.Storage;
                    using var encoder = new JpegXlLosslessFrameEncoder(region.Width, region.Height, colorChannelCount, _hasAlpha, _bitsPerSample, _encoder.Effort, Options.Configuration.EffectiveMaxDegreeOfParallelism, (image, x, y, width, height) => LoadChannels(image, pixels, region.X + x, region.Y + y, width, height), scope, CancellationToken);
                    encoder.Encode(writer, sizes, ref total, EndSection);
                    if (columns * rows == 1)
                    {
                        // The tree, the transform and the code of the learned frame cost a few dozen bytes: a small image can
                        // be smaller with a leaf per channel, which is cheap to try on a single group
                        LsbBitWriter? simple = new LsbBitWriter(scope);
                        try
                        {
                            simple.WriteBool(true);
                            simple.WriteBool(false);
                            EncodeGroup(simple, lease.Storage, region, 0, 0, colorChannelCount);
                            simple.ZeroPadToByte();
                            if (simple.Length < writer.Length)
                            {
                                writer.Dispose();
                                writer = owned = simple;
                                simple = null;
                                sizes.Clear();
                                sizes.Add(writer.Length);
                            }
                        }
                        finally
                        {
                            simple?.Dispose();
                        }
                    }
                }
                else if (columns * rows == 1)
                {
                    // A single group: no global tree, the global Modular data are the whole image, and the frame is one section
                    writer.WriteBool(false);
                    EncodeGroup(writer, lease.Storage, region, 0, 0, colorChannelCount);
                    EndSection(writer, sizes, ref total);
                }
                else
                {
                    // The global Modular data have no channel: every channel is larger than a group, and each group codes its part
                    // with its own tree. They use a global tree of one leaf, so that every decoder agrees on what they hold
                    writer.WriteBool(true);
                    JpegXlModularEncoder.WriteUnusedGlobalTree(writer, scope);
                    JpegXlModularEncoder.WriteGlobalTreeHeader(writer);
                    EndSection(writer, sizes, ref total);

                    // The LF groups and HfGlobal are empty
                    for (var i = 0; i <= lfGroupCount; i++)
                    {
                        sizes.Add(0);
                    }

                    EncodeGroups(writer, sizes, ref total, lease.Storage, region, columns, rows, colorChannelCount);
                }

                owned = null;
                return new EncodedFrame(writer, sizes, duration, layout);
            }
            finally
            {
                owned?.Dispose();
            }
        }

        /// <summary>
        /// Chooses how a frame of an animation is written with <see cref="JpegXlEncoder.OptimizeFrames"/>: the bounding box
        /// of the pixels that differ from the previous frame, which replaces them over that frame (saved in slot 1), and
        /// keeps a copy of the frame for the next one. The first frame, and a frame whose changes reach every edge of
        /// the image, cover the image.
        /// </summary>
        private (Rectangle Region, JpegXlFrameLayout Layout) PlanAnimationFrame(PixelStorage storage)
        {
            var width = storage.Width;
            var height = storage.Height;
            var rowLength = width * storage.BytesPerPixel;
            var full = new Rectangle(0, 0, width, height);
            var fullLayout = new JpegXlFrameLayout { SaveAsReference = ReferenceSlot };
            if ((long)rowLength * height > Array.MaxLength)
                return (full, JpegXlFrameLayout.Full);

            using var lease = storage.AcquireLease();
            if (_displayed is null)
            {
                _displayed = Options.Scope.Rent(rowLength * height, AllocationKind.CompositorState, clear: false);
                CopyRows(lease.Storage, _displayed.RawBuffer, rowLength, height);
                return (full, fullLayout);
            }

            var displayed = _displayed.RawBuffer;
            int left = width, top = height, right = -1, bottom = -1;
            var bytesPerPixel = storage.BytesPerPixel;
            for (var y = 0; y < height; y++)
            {
                var row = lease.Storage.GetRowSpanCore(y)[..rowLength];
                var previous = displayed.AsSpan(y * rowLength, rowLength);
                var first = row.CommonPrefixLength(previous);
                if (first == rowLength)
                    continue;

                var last = rowLength - 1;
                while (row[last] == previous[last])
                {
                    last--;
                }

                left = Math.Min(left, first / bytesPerPixel);
                right = Math.Max(right, last / bytesPerPixel);
                top = Math.Min(top, y);
                bottom = y;
            }

            CopyRows(lease.Storage, displayed, rowLength, height);

            // A frame equal to the previous one still has a pixel; a frame that changes the whole box covers the image
            if (right < 0)
            {
                (left, top, right, bottom) = (0, 0, 0, 0);
            }

            var region = new Rectangle(left, top, right - left + 1, bottom - top + 1);
            if (region == full)
                return (full, fullLayout);

            return (region, new JpegXlFrameLayout
            {
                HasCrop = true,
                X0 = region.X,
                Y0 = region.Y,
                Width = region.Width,
                Height = region.Height,
                Source = ReferenceSlot,
                SaveAsReference = ReferenceSlot,
            });

            static void CopyRows(PixelStorage source, byte[] destination, int rowLength, int height)
            {
                for (var y = 0; y < height; y++)
                {
                    source.GetRowSpanCore(y)[..rowLength].CopyTo(destination.AsSpan(y * rowLength, rowLength));
                }
            }
        }

        /// <summary>Gets the header of a frame as the decoder reads it: the geometry of the frame is the one the decoder derives from it.</summary>
        private JpegXlFrameHeader ReadFrameHeader(uint duration, JpegXlFrameLayout layout)
        {
            using var writer = new LsbBitWriter(Options.Scope);
            JpegXlHeaderWriter.WriteFrameHeader(writer, _frameSettings, _isLossy, _hasAlpha, _isAnimated ? duration : null, isLast: true, layout, Options.CanvasSize);
            writer.ZeroPadToByte();
            var bytes = writer.WrittenSpan.ToArray();
            return JpegXlFrameHeader.Read(new JpegXlBitReader(bytes, 0, bytes.Length), _imageHeader!, isPreview: false);
        }

        /// <summary>
        /// Compresses a lossless frame that a reader can show before it has all of it: the whole image is one Modular image
        /// that is squeezed, each step halving a direction, and each resolution is coded where the format expects it (the
        /// coarsest channels in <c>LfGlobal</c>, those reduced by 8 or more in the LF groups, the others in the groups of
        /// the pass of their resolution). A large image is squeezed group by group
        /// (<see cref="CompressProgressiveFrameByGroup"/>), with the same result.
        /// </summary>
        private EncodedFrame CompressProgressiveFrame(ImageFrame frame, Rectangle region, JpegXlFrameLayout layout, uint duration)
        {
            var header = ReadFrameHeader(duration, layout);
            var scope = Options.Scope;
            var colorChannelCount = _isGray ? 1 : 3;
            using (var squeeze = JpegXlWindowedSqueeze.TryCreate(region.Width, region.Height, colorChannelCount + (_hasAlpha ? 1 : 0), _bitsPerSample, (int)header.GroupDimension, scope))
            {
                if (squeeze is not null)
                    return CompressProgressiveFrameByGroup(squeeze, header, frame, region, layout, duration);
            }

            LsbBitWriter? owned = null;
            try
            {
                var writer = owned = new LsbBitWriter(scope);
                var sizes = new List<int>();
                var total = 0;
                using var image = new JpegXlModularImage(_bitsPerSample);
                using (var lease = frame.GetStorage().AcquireLease())
                {
                    LoadProgressiveChannels(image, lease.Storage, region);
                }

                CancellationToken.ThrowIfCancellationRequested();
                JpegXlModularTransform.ApplyDefaultSqueeze(image, scope);
                var first = EncodeCoarseSections(writer, image, header, sizes, ref total);
                var groupDimension = (int)header.GroupDimension;
                for (var pass = 0; pass < header.PassCount; pass++)
                {
                    var (minShift, maxShift) = header.GetModularShiftBracket(pass);
                    for (var group = 0; group < (int)header.GroupCount; group++)
                    {
                        EncodeRegion(writer, image, image, default, first, (long)(group % header.GroupColumns) * groupDimension, (long)(group / header.GroupColumns) * groupDimension, groupDimension, minShift, maxShift);
                        EndSection(writer, sizes, ref total);
                    }
                }

                owned = null;
                return new EncodedFrame(writer, sizes, duration, layout);
            }
            finally
            {
                owned?.Dispose();
            }
        }

        /// <summary>
        /// Compresses the frame of <see cref="CompressProgressiveFrame"/> without squeezing the whole image at once: each
        /// group is squeezed from its own samples, and its passes are coded before the next group. The sections of a pass are
        /// in a writer of their own, since they follow each other in the file, after the channels that all the groups give.
        /// </summary>
        private EncodedFrame CompressProgressiveFrameByGroup(JpegXlWindowedSqueeze squeeze, JpegXlFrameHeader header, ImageFrame frame, Rectangle region, JpegXlFrameLayout layout, uint duration)
        {
            var scope = Options.Scope;
            var groupDimension = (int)header.GroupDimension;
            var writers = new LsbBitWriter[1 + header.PassCount];
            var passSizes = new List<int>[header.PassCount];
            var passTotals = new int[header.PassCount];
            for (var i = 0; i < writers.Length; i++)
            {
                writers[i] = new LsbBitWriter(scope);
            }

            for (var pass = 0; pass < passSizes.Length; pass++)
            {
                passSizes[pass] = [];
            }

            var isComplete = false;
            try
            {
                using (var lease = frame.GetStorage().AcquireLease())
                {
                    for (var group = 0; group < (int)header.GroupCount; group++)
                    {
                        CancellationToken.ThrowIfCancellationRequested();
                        var x = (int)(group % header.GroupColumns) * groupDimension;
                        var y = (int)(group / header.GroupColumns) * groupDimension;
                        var bounds = squeeze.GetWindow(x, y);
#pragma warning disable CA2000 // The declaration disposes the image
                        using var window = new JpegXlModularImage(_bitsPerSample);
#pragma warning restore CA2000
                        LoadProgressiveChannels(window, lease.Storage, new Rectangle(region.X + bounds.X, region.Y + bounds.Y, bounds.Width, bounds.Height));
                        squeeze.SqueezeGroup(window, x, y, scope);
                        for (var pass = 0; pass < header.PassCount; pass++)
                        {
                            var (minShift, maxShift) = header.GetModularShiftBracket(pass);
                            EncodeRegion(writers[1 + pass], squeeze.Image, window, new Point(bounds.X, bounds.Y), squeeze.FirstResidual, x, y, groupDimension, minShift, maxShift);
                            EndSection(writers[1 + pass], passSizes[pass], ref passTotals[pass]);
                        }
                    }
                }

                squeeze.Complete(scope);
                var sizes = new List<int>();
                var total = 0;
                EncodeCoarseSections(writers[0], squeeze.Image, header, sizes, ref total);
                foreach (var pass in passSizes)
                {
                    sizes.AddRange(pass);
                }

                isComplete = true;
                return new EncodedFrame(writers, sizes, duration, layout);
            }
            finally
            {
                if (!isComplete)
                {
                    foreach (var writer in writers)
                    {
                        writer.Dispose();
                    }
                }
            }
        }

        /// <summary>Loads the channels of a rectangle of the frame that are squeezed: the colors after the reversible color transform, then alpha.</summary>
        private void LoadProgressiveChannels(JpegXlModularImage image, PixelStorage storage, Rectangle rectangle)
        {
            var colorChannelCount = _isGray ? 1 : 3;
            for (var i = 0; i < colorChannelCount + (_hasAlpha ? 1 : 0); i++)
            {
                image.AddChannel(rectangle.Width, rectangle.Height, 0, 0);
                image.Channels[i].Allocate(Options.Scope);
            }

            LoadChannels(image, storage, rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
            if (colorChannelCount == 3)
            {
                JpegXlModularEncoder.ApplyYCgCo(image);
            }
        }

        /// <summary>
        /// Compresses the sections of a squeezed image that come before its groups, and returns the index of the first channel
        /// that is not in <c>LfGlobal</c>.
        /// </summary>
        private int EncodeCoarseSections(LsbBitWriter writer, JpegXlModularImage image, JpegXlFrameHeader header, List<int> sizes, ref int total)
        {
            // LfGlobal: the default LF dequantization, no global tree, then the channels that fit a group, up to the first one
            // that does not: an empty channel longer than a group ends them too, as in libjxl since 0.12
            var groupDimension = (int)header.GroupDimension;
            var first = 0;
            while (first < image.Channels.Count && image.Channels[first].Width <= groupDimension && image.Channels[first].Height <= groupDimension)
            {
                first++;
            }

            writer.WriteBool(true);
            writer.WriteBool(false);
            JpegXlModularEncoder.WriteSqueezeHeader(writer, hasColorTransform: !_isGray);
            JpegXlModularEncoder.EncodeChannels(writer, image.Channels.GetRange(0, first), _encoder.Effort, Options.Scope, CancellationToken);
            EndSection(writer, sizes, ref total);

            var lfDimension = groupDimension * 8;
            for (var group = 0; group < (int)header.LfGroupCount; group++)
            {
                EncodeRegion(writer, image, image, default, first, (long)(group % header.LfGroupColumns) * lfDimension, (long)(group / header.LfGroupColumns) * lfDimension, lfDimension, minShift: 3, maxShift: int.MaxValue);
                EndSection(writer, sizes, ref total);
            }

            // HfGlobal is empty for a Modular frame
            sizes.Add(0);
            return first;
        }

        /// <summary>Compresses what a group codes of the channels of a squeezed image: the rectangle of the group in each channel of its resolutions.</summary>
        /// <param name="writer">The writer.</param>
        /// <param name="full">The channels of the image.</param>
        /// <param name="samples">The samples of these channels, in the same order: <paramref name="full"/> itself, or the channels of a window of the image.</param>
        /// <param name="origin">The first sample of the image that is in <paramref name="samples"/>.</param>
        /// <param name="first">The first channel that the groups code.</param>
        /// <param name="x0">The first column of the group.</param>
        /// <param name="y0">The first row of the group.</param>
        /// <param name="dimension">The side of the group.</param>
        /// <param name="minShift">The smallest shift of the channels of the group.</param>
        /// <param name="maxShift">The largest shift of the channels of the group.</param>
        private void EncodeRegion(LsbBitWriter writer, JpegXlModularImage full, JpegXlModularImage samples, Point origin, int first, long x0, long y0, int dimension, int minShift, int maxShift)
        {
            CancellationToken.ThrowIfCancellationRequested();
            using var region = new JpegXlModularImage(full.BitDepth);
            for (var i = first; i < full.Channels.Count; i++)
            {
                var source = full.Channels[i];
                if (!JpegXlFrameDecoder.TryGetGroupRectangle(source, x0, y0, dimension, minShift, maxShift, out var x, out var y, out var width, out var height))
                    continue;

                region.AddChannel(width, height, source.HorizontalShift, source.VerticalShift);
                var target = region.Channels[^1];
                target.Allocate(Options.Scope);
                for (var row = 0; row < height; row++)
                {
                    samples.Channels[i].GetRow(y + row - (origin.Y >> source.VerticalShift)).Slice(x - (origin.X >> source.HorizontalShift), width).CopyTo(target.GetRow(row));
                }
            }

            if (region.Channels.Count == 0)
                return;

            JpegXlModularEncoder.WriteHeader(writer);
            JpegXlModularEncoder.EncodeChannels(writer, region.Channels, _encoder.Effort, Options.Scope, CancellationToken);
        }

        /// <summary>Compresses a frame with VarDCT: a rectangle that is not the whole frame is copied to an image of its own first.</summary>
        private EncodedFrame CompressLossyFrame(ImageFrame frame, Rectangle region, JpegXlFrameLayout layout, uint duration)
        {
            var header = ReadFrameHeader(duration, layout);
            Image? copy = null;
            try
            {
                var storage = frame.GetStorage();
                if (region.Width != storage.Width || region.Height != storage.Height)
                {
                    copy = Image.CreateForDecoder(_sourceFormat, Options.Configuration, region.Size, Options.Scope);
                    using var sourceLease = storage.AcquireLease();
                    using var targetLease = copy.Frames[0].GetStorage().AcquireLease();
                    var bytesPerPixel = storage.BytesPerPixel;
                    for (var y = 0; y < region.Height; y++)
                    {
                        sourceLease.Storage.GetRowSpanCore(region.Y + y).Slice(region.X * bytesPerPixel, region.Width * bytesPerPixel).CopyTo(targetLease.Storage.GetRowSpanCore(y));
                    }

                    storage = copy.Frames[0].GetStorage();
                }

                using var lease = storage.AcquireLease();
                try
                {
                    using var patches = JpegXlPatchEncoder.TryCreate(lease.Storage, _sourceFormat, () => new JpegXlForwardColor(_imageHeader!, _bitsPerSample, Options.Scope), JpegXlVarDctEncoder.GetDistance(_encoder.Quality), Options.Scope, CancellationToken);
                    if (patches is not null)
                        return CompressWithPatches(lease.Storage, header, patches, duration, layout);
                }
                catch (ImageResourceLimitException)
                {
                    // The patches need memory that the frame alone does not
                }

                return CompressVarDctFrame(lease.Storage, header, patches: null, duration, layout);
            }
            finally
            {
                copy?.Dispose();
            }
        }

        /// <summary>Compresses a frame whose shapes are patches, and the hidden frame that holds them: neither depends on the other.</summary>
        private EncodedFrame CompressWithPatches(PixelStorage pixels, JpegXlFrameHeader header, JpegXlPatchEncoder patches, uint duration, JpegXlFrameLayout layout)
        {
            EncodedFrame? frame = null;
            byte[]? atlas = null;
            try
            {
                var workers = JpegXlGroupWorkers.GetWorkerCount(Options.Configuration.EffectiveMaxDegreeOfParallelism, groupCount: 2, (long)pixels.Width * pixels.Height);
                JpegXlGroupWorkers.Run(workers, 2, part =>
                {
                    if (part == 0)
                    {
                        frame = CompressVarDctFrame(pixels, header, patches, duration, layout);
                    }
                    else
                    {
                        atlas = CompressAtlas(patches);
                    }
                });

                frame!.Atlas = atlas;
                return frame;
            }
            catch
            {
                frame?.Dispose();
                throw;
            }
        }

        private EncodedFrame CompressVarDctFrame(PixelStorage pixels, JpegXlFrameHeader header, JpegXlPatchEncoder? patches, uint duration, JpegXlFrameLayout layout)
        {
            LsbBitWriter? owned = null;
            try
            {
                var writer = owned = new LsbBitWriter(Options.Scope);
                var sizes = new List<int>();
                using var encoder = new JpegXlVarDctEncoder(_imageHeader!, header, _sourceFormat, _encoder.Quality, _encoder.Effort, Options.Configuration.EffectiveMaxDegreeOfParallelism, Options.Scope, CancellationToken) { Patches = patches };
                using var alpha = _hasAlpha ? new JpegXlAlphaEncoder(pixels, _bitsPerSample, _encoder.Effort, header.PassCount, Options.Configuration.EffectiveMaxDegreeOfParallelism, Options.Scope, CancellationToken) : null;
                encoder.Encode(pixels, writer, sizes, alpha);
                owned = null;
                return new EncodedFrame(writer, sizes, duration, layout);
            }
            finally
            {
                owned?.Dispose();
            }
        }

        /// <summary>Compresses the hidden frame that holds the patches of a frame: its header and its sections.</summary>
        private byte[] CompressAtlas(JpegXlPatchEncoder patches)
        {
            using var sections = new LsbBitWriter(Options.Scope);
            var sizes = new List<int>();
            patches.EncodeAtlas(sections, sizes, _hasAlpha, _encoder.Effort, Options.Configuration.EffectiveMaxDegreeOfParallelism, EndSection);
            using var header = new LsbBitWriter(Options.Scope);
            JpegXlHeaderWriter.WriteReferenceFrameHeader(header, _hasAlpha, patches.AtlasSize, JpegXlPatchEncoder.Slot);
            JpegXlHeaderWriter.WriteToc(header, CollectionsMarshal.AsSpan(sizes));
            return [.. header.WrittenSpan, .. sections.WrittenSpan];
        }

        private static void EndSection(LsbBitWriter writer, List<int> sizes, ref int total)
        {
            writer.ZeroPadToByte();
            sizes.Add(writer.Length - total);
            total = writer.Length;
        }

        /// <summary>
        /// Compresses the groups of a frame, each as a section, by up to <see cref="ImageConfiguration.MaxDegreeOfParallelism"/>
        /// workers: each worker writes a group in a writer of its own, and the sections, which start at a byte boundary, are
        /// appended in order, so the bytes do not depend on the workers.
        /// </summary>
        private void EncodeGroups(LsbBitWriter writer, List<int> sizes, ref int total, PixelStorage pixels, Rectangle region, int columns, int rows, int colorChannelCount)
        {
            var groupCount = columns * rows;
            var workers = JpegXlGroupWorkers.GetWorkerCount(Options.Configuration.EffectiveMaxDegreeOfParallelism, groupCount, (long)region.Width * region.Height);
            if (workers == 1)
            {
                for (var group = 0; group < groupCount; group++)
                {
                    EncodeGroup(writer, pixels, region, group % columns * GroupDimension, group / columns * GroupDimension, colorChannelCount);
                    EndSection(writer, sizes, ref total);
                }

                return;
            }

            var sections = new LsbBitWriter?[groupCount];
            try
            {
                var scope = Options.Scope;
                JpegXlGroupWorkers.Run(workers, groupCount, group =>
                {
                    var section = sections[group] = new LsbBitWriter(scope);
                    EncodeGroup(section, pixels, region, group % columns * GroupDimension, group / columns * GroupDimension, colorChannelCount);
                    section.ZeroPadToByte();
                });

                foreach (var section in sections)
                {
                    writer.WriteAlignedBytes(section!.WrittenSpan);
                    EndSection(writer, sizes, ref total);
                }
            }
            finally
            {
                foreach (var section in sections)
                {
                    section?.Dispose();
                }
            }
        }

        /// <summary>Compresses the samples of one group of a rectangle of the frame as a Modular sub-bitstream.</summary>
        private void EncodeGroup(LsbBitWriter writer, PixelStorage pixels, Rectangle region, int x0, int y0, int colorChannelCount)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var width = Math.Min(GroupDimension, region.Width - x0);
            var height = Math.Min(GroupDimension, region.Height - y0);
            var scope = Options.Scope;
            using var image = new JpegXlModularImage(_bitsPerSample);
            var channelCount = colorChannelCount + (_hasAlpha ? 1 : 0);
            for (var i = 0; i < channelCount; i++)
            {
                image.AddChannel(width, height, 0, 0);
                image.Channels[i].Allocate(scope);
            }

            LoadChannels(image, pixels, region.X + x0, region.Y + y0, width, height);
            JpegXlModularEncoder.Encode(writer, image, colorChannelCount, _encoder.Effort, scope, CancellationToken);
        }

        /// <summary>Copies the samples of a rectangle of the frame to the channels of an image: the color channels, then the alpha channel.</summary>
        private void LoadChannels(JpegXlModularImage image, PixelStorage storage, int x0, int y0, int width, int height)
        {
            for (var y = 0; y < height; y++)
            {
                var source = storage.GetRowSpanCore(y0 + y);
                var first = image.Channels[0].GetRow(y);
                switch (_sourceFormat)
                {
                    case PixelFormat.Gray8:
                        for (var x = 0; x < width; x++)
                        {
                            first[x] = source[x0 + x];
                        }

                        break;

                    case PixelFormat.Gray16:
                    {
                        var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(source)).Slice(x0, width);
                        for (var x = 0; x < width; x++)
                        {
                            first[x] = samples[x];
                        }

                        break;
                    }

                    case PixelFormat.Rgb24:
                    {
                        var second = image.Channels[1].GetRow(y);
                        var third = image.Channels[2].GetRow(y);
                        var pixels = source.Slice(x0 * 3, width * 3);
                        for (var x = 0; x < width; x++)
                        {
                            first[x] = pixels[x * 3];
                            second[x] = pixels[(x * 3) + 1];
                            third[x] = pixels[(x * 3) + 2];
                        }

                        break;
                    }

                    case PixelFormat.Rgba32 or PixelFormat.Bgra32:
                    {
                        var second = image.Channels[1].GetRow(y);
                        var third = image.Channels[2].GetRow(y);
                        var alpha = image.Channels[3].GetRow(y);
                        var pixels = source.Slice(x0 * 4, width * 4);
                        var redOffset = _sourceFormat == PixelFormat.Bgra32 ? 2 : 0;
                        for (var x = 0; x < width; x++)
                        {
                            first[x] = pixels[(x * 4) + redOffset];
                            second[x] = pixels[(x * 4) + 1];
                            third[x] = pixels[(x * 4) + 2 - redOffset];
                            alpha[x] = pixels[(x * 4) + 3];
                        }

                        break;
                    }

                    default:
                    {
                        var second = image.Channels[1].GetRow(y);
                        var third = image.Channels[2].GetRow(y);
                        var alpha = image.Channels[3].GetRow(y);
                        var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(source)).Slice(x0 * 4, width * 4);
                        for (var x = 0; x < width; x++)
                        {
                            first[x] = samples[x * 4];
                            second[x] = samples[(x * 4) + 1];
                            third[x] = samples[(x * 4) + 2];
                            alpha[x] = samples[(x * 4) + 3];
                        }

                        break;
                    }
                }
            }
        }

        /// <summary>A compressed frame that waits to be written: its sections and their sizes.</summary>
        private sealed class EncodedFrame : IDisposable
        {
            public EncodedFrame(LsbBitWriter sections, List<int> sectionSizes, uint duration, JpegXlFrameLayout layout)
                : this([sections], sectionSizes, duration, layout)
            {
            }

            public EncodedFrame(LsbBitWriter[] sections, List<int> sectionSizes, uint duration, JpegXlFrameLayout layout)
            {
                Sections = sections;
                SectionSizes = sectionSizes;
                Duration = duration;
                Layout = layout;
            }

            /// <summary>Gets the sections, one after the other, in writers that follow each other.</summary>
            public LsbBitWriter[] Sections { get; }

            public List<int> SectionSizes { get; }

            public uint Duration { get; }

            public JpegXlFrameLayout Layout { get; }

            /// <summary>Gets or sets the hidden frame that holds the patches of the frame, or <see langword="null"/>.</summary>
            public byte[]? Atlas { get; set; }

            public void Dispose()
            {
                foreach (var sections in Sections)
                {
                    sections.Dispose();
                }
            }
        }
    }
}
