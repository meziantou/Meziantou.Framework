using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The JPEG XR encoder registration: one still image per output.</summary>
internal sealed class JpegXrEncoderCodec : ImageEncoderCodec
{
    public static JpegXrEncoderCodec Instance { get; } = new();

    public override ImageFormat Format => ImageFormat.JpegXr;

    public override ImageEncoderSession CreateSession(ImageEncoderSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Session(options);
    }

    /// <summary>The encoding state of one JPEG XR output.</summary>
    /// <remarks>
    /// The image is encoded one row of macroblocks at a time into memory, with the alpha channel in a codestream of its own,
    /// which is always lossless. Nothing is written before both codestreams are complete: their lengths are then known, and the
    /// output needs no seek. It is then written in pieces of at most 64 KiB.
    /// </remarks>
    private sealed class Session : ImageEncoderSession
    {
        private const int BytesPerCall = 64 * 1024;

        private readonly PixelFormat _pixelFormat;
        private readonly JpegXrCodestreamHeader _header;
        private readonly byte _fileFormat;
        private readonly bool _requiresFiniteSamples;
        private readonly Codestream?[] _codestreams = new Codestream?[2];
        private ReadOnlyMemory<byte>[]? _pieces;
        private ImageFrame? _frame;
        private int _row;
        private int _piece;
        private int _pieceOffset;

        public Session(ImageEncoderSessionOptions options)
            : base(options)
        {
            var encoder = (JpegXrEncoder)options.Encoder;
            _pixelFormat = options.PixelFormat;
            var isLossy = encoder.Compression == JpegXrCompression.Lossy;
            var (colorFormat, bitDepth, fileFormat) = GetLayout(_pixelFormat);
            if (bitDepth == JpegXrBitDepth.Float && !isLossy)
                throw JpegXrFormat.Unsupported($"JPEG XR cannot store single-precision samples without loss. Use {nameof(JpegXrEncoder)}.{nameof(JpegXrEncoder.Compression)} = {nameof(JpegXrCompression.Lossy)}, or convert the image to {nameof(PixelFormat.RgbaHalf)} pixels.", "JPEG XR lossless single-precision samples");

            _fileFormat = fileFormat;
            _requiresFiniteSamples = bitDepth is JpegXrBitDepth.Float or JpegXrBitDepth.Half && isLossy;
            var internalFormat = colorFormat switch
            {
                JpegXrOutputColorFormat.Gray => JpegXrInternalColorFormat.Gray,
                JpegXrOutputColorFormat.Cmyk => JpegXrInternalColorFormat.Yuvk,
                _ => GetChromaFormat(encoder, isLossy),
            };
            var componentCount = internalFormat switch
            {
                JpegXrInternalColorFormat.Gray => 1,
                JpegXrInternalColorFormat.Yuvk => 4,
                _ => 3,
            };

            // The factor of the parameter 0 is 1: nothing is lost. The computations of single-precision samples have no bits to spare
            var (lowFrequency, highPass) = isLossy ? JpegXrQualityTable.Get(encoder.Quality, bitDepth, internalFormat, componentCount) : (new byte[componentCount], new byte[componentCount]);
            var plane = JpegXrPlaneHeader.Create(internalFormat, isScaled: isLossy && bitDepth != JpegXrBitDepth.Float, lowFrequency, highPass);
            _header = CreateHeader(plane, colorFormat);
            var alphaHeader = PixelFormats.HasAlpha(_pixelFormat) ? CreateHeader(JpegXrPlaneHeader.Create(JpegXrInternalColorFormat.Gray, isScaled: false, [0], [0]), JpegXrOutputColorFormat.Gray) : null;

            // Every buffer that does not depend on the coded bytes is rented before any output
            try
            {
                _codestreams[0] = new Codestream(_header, _pixelFormat, isAlpha: false, options.Scope);
                if (alphaHeader is not null)
                {
                    _codestreams[1] = new Codestream(alphaHeader, _pixelFormat, isAlpha: true, options.Scope);
                }
            }
            catch
            {
                Dispose(disposing: true);
                throw;
            }

            JpegXrCodestreamHeader CreateHeader(JpegXrPlaneHeader planeHeader, JpegXrOutputColorFormat format)
            {
                var overlap = encoder.Overlap switch
                {
                    JpegXrOverlap.None => 0,
                    JpegXrOverlap.OneLevel => 1,
                    JpegXrOverlap.TwoLevels => 2,
                    _ => isLossy ? 1 : 0,
                };

                // The filters of the second level of subsampled chroma need two macroblocks
                if (overlap == 2 && planeHeader.IsSubsampled && options.CanvasSize.Width <= JpegXrFormat.MacroblockSize)
                {
                    overlap = 1;
                }

                var header = JpegXrCodestreamHeader.Create(options.CanvasSize, format, bitDepth, overlap, encoder.TileWidth / JpegXrFormat.MacroblockSize, encoder.TileHeight / JpegXrFormat.MacroblockSize, planeHeader);
                if (header.TileColumns.Length - 1 > JpegXrFormat.MaxTileCount || header.TileRows.Length - 1 > JpegXrFormat.MaxTileCount)
                    throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"A JPEG XR image has at most {JpegXrFormat.MaxTileCount} columns and {JpegXrFormat.MaxTileCount} rows of tiles; tiles of {encoder.TileWidth}x{encoder.TileHeight} pixels cut this image into {header.TileColumns.Length - 1} columns and {header.TileRows.Length - 1} rows. Set a larger TileWidth or TileHeight."), nameof(options));

                return header;
            }
        }

        public override void ValidateFrame(ImageFrame frame, bool isPoster)
        {
            if (!_requiresFiniteSamples)
                return;

            using var lease = frame.GetStorage().AcquireLease();
            for (var y = 0; y < lease.Height; y++)
            {
                if (!AreFinite(lease.GetRowBytes(y)[..(Options.CanvasSize.Width * PixelFormats.GetBytesPerPixel(_pixelFormat))], isHalf: _header.BitDepth == JpegXrBitDepth.Half))
                    throw JpegXrFormat.Unsupported("A lossy JPEG XR image cannot store samples that are infinite or not numbers: the error would spread to their neighbors.", "JPEG XR lossy samples that are not finite");
            }
        }

        public override void BeginPosterFrame(ImageFrame frame) => throw new InvalidOperationException("JPEG XR output has no poster frame.");

        public override void BeginFrame(ImageFrame frame, int index)
        {
            if (index != 0)
                throw new InvalidOperationException("A JPEG XR file stores a single frame.");

            _frame = frame;
        }

        public override void BeginComplete(int frameCount) => _frame = null;

        public override bool Encode(ImageOutputBuffer output)
        {
            if (_frame is null)
                return true;

            if (_pieces is null)
            {
                EncodeRow(_frame);
                return false;
            }

            var piece = _pieces[_piece].Span[_pieceOffset..];
            var length = Math.Min(piece.Length, BytesPerCall);
            output.Write(piece[..length]);
            _pieceOffset += length;
            if (length == piece.Length)
            {
                _piece++;
                _pieceOffset = 0;
            }

            if (_piece < _pieces.Length)
                return false;

            _frame = null;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var codestream in _codestreams)
                {
                    codestream?.Dispose();
                }

                _codestreams.AsSpan().Clear();
                _pieces = null;
                _frame = null;
            }

            base.Dispose(disposing);
        }

        private void EncodeRow(ImageFrame frame)
        {
            var isEnd = _row == _header.MacroblockRows;
            using (var lease = frame.GetStorage().AcquireLease())
            {
                foreach (var codestream in _codestreams)
                {
                    if (!isEnd)
                    {
                        codestream?.Reader.Read(lease, _row, codestream.Encoder);
                    }

                    codestream?.Encoder.EncodeRow(_row);
                }
            }

            _row++;
            if (!isEnd)
                return;

            var color = _codestreams[0]!.Encoder;
            var alpha = _codestreams[1]?.Encoder;
            var alphaLength = alpha is null ? 0 : (long)alpha.HeaderBytes.Length + alpha.Packets.Length;
            var container = JpegXrFileWriter.CreateHeader(Options.CanvasSize, _fileFormat, Options.Metadata, (long)color.HeaderBytes.Length + color.Packets.Length, alphaLength);
            _pieces = alpha is null ? [container, color.HeaderBytes, color.Packets] : [container, color.HeaderBytes, color.Packets, alpha.HeaderBytes, alpha.Packets];
        }

        private static JpegXrInternalColorFormat GetChromaFormat(JpegXrEncoder encoder, bool isLossy)
        {
            if (!isLossy)
                return JpegXrInternalColorFormat.Yuv444;

            return encoder.ChromaSubsampling switch
            {
                JpegXrChromaSubsampling.Ratio420 => JpegXrInternalColorFormat.Yuv420,
                JpegXrChromaSubsampling.Ratio422 => JpegXrInternalColorFormat.Yuv422,
                _ => JpegXrInternalColorFormat.Yuv444,
            };
        }

        /// <summary>Gets the color format and the type of the samples of a pixel format, and the last byte of the GUID of the file.</summary>
        private static (JpegXrOutputColorFormat ColorFormat, JpegXrBitDepth BitDepth, byte FileFormat) GetLayout(PixelFormat format) => format switch
        {
            PixelFormat.Gray8 => (JpegXrOutputColorFormat.Gray, JpegXrBitDepth.UInt8, 0x08),
            PixelFormat.Gray16 => (JpegXrOutputColorFormat.Gray, JpegXrBitDepth.UInt16, 0x0B),
            PixelFormat.GrayHalf => (JpegXrOutputColorFormat.Gray, JpegXrBitDepth.Half, 0x3E),
            PixelFormat.GrayFloat => (JpegXrOutputColorFormat.Gray, JpegXrBitDepth.Float, 0x11),

            // The order of the bytes of 8-bit pixels does not change the codestream: these formats are the ones that every reader knows
            PixelFormat.Rgb24 => (JpegXrOutputColorFormat.Rgb, JpegXrBitDepth.UInt8, 0x0C),
            PixelFormat.Rgba32 or PixelFormat.Bgra32 => (JpegXrOutputColorFormat.Rgb, JpegXrBitDepth.UInt8, 0x0F),
            PixelFormat.Rgb48 => (JpegXrOutputColorFormat.Rgb, JpegXrBitDepth.UInt16, 0x15),
            PixelFormat.Rgba64 => (JpegXrOutputColorFormat.Rgb, JpegXrBitDepth.UInt16, 0x16),
            PixelFormat.RgbaHalf => (JpegXrOutputColorFormat.Rgb, JpegXrBitDepth.Half, 0x3A),
            PixelFormat.RgbaFloat => (JpegXrOutputColorFormat.Rgb, JpegXrBitDepth.Float, 0x19),
            PixelFormat.Cmyk32 => (JpegXrOutputColorFormat.Cmyk, JpegXrBitDepth.UInt8, 0x1C),
            PixelFormat.Cmyk64 => (JpegXrOutputColorFormat.Cmyk, JpegXrBitDepth.UInt16, 0x1F),
            _ => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The JPEG XR encoder does not write {format} pixels.")),
        };

        private static bool AreFinite(ReadOnlySpan<byte> row, bool isHalf)
        {
            if (isHalf)
            {
                foreach (var value in unsafe(MemoryMarshal.Cast<byte, Half>(row)))
                {
                    if (!Half.IsFinite(value))
                        return false;
                }

                return true;
            }

            foreach (var value in unsafe(MemoryMarshal.Cast<byte, float>(row)))
            {
                if (!float.IsFinite(value))
                    return false;
            }

            return true;
        }

        /// <summary>A codestream, and what gives its samples.</summary>
        private sealed class Codestream : IDisposable
        {
            public Codestream(JpegXrCodestreamHeader header, PixelFormat pixelFormat, bool isAlpha, AllocationScope scope)
            {
                Reader = new JpegXrSampleReader(header, pixelFormat, isAlpha, scope);
                try
                {
                    Encoder = new JpegXrCodestreamEncoder(header, scope);
                }
                catch
                {
                    Reader.Dispose();
                    throw;
                }
            }

            public JpegXrSampleReader Reader { get; }

            public JpegXrCodestreamEncoder Encoder { get; }

            public void Dispose()
            {
                Reader.Dispose();
                Encoder.Dispose();
            }
        }
    }
}
