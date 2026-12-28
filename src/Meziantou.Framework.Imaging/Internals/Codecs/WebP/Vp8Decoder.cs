using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The VP8 key-frame decoder of WebP lossy images (RFC 6386, "VP8 Data Format and Decoding Guide"; WebP only uses key
/// frames): frame header, segmentation, loop-filter and quantizer settings, token probability updates, per-macroblock intra
/// modes, DCT/WHT token decoding with dequantization, intra prediction, the inverse transforms, and the normal and simple loop
/// filters. The output is the reconstructed Y'CbCr 4:2:0 planes (<see cref="Vp8Planes"/>), bit-exact by definition of the
/// format; the RGB conversion is a separate step (<see cref="WebPYuvConverter"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Rejected as <see cref="UnsupportedImageFeatureException"/>: interframes and frames that are not shown (a WebP image is a
/// shown key frame). Rejected as <see cref="InvalidImageContentException"/>: a wrong start code, a version above 3, empty
/// dimensions, a first partition or partition table extending past the chunk, and a partition read more than
/// <see cref="MaxOverrunBytes"/> bytes past its end (truncated data).
/// </description></item>
/// <item><description>
/// The color space and clamping bits and the upscaling bits of the dimensions are informative and ignored: reconstruction
/// always clamps (identical for streams that declare clamping unnecessary), and no upscaling is applied.
/// </description></item>
/// <item><description>
/// Intra prediction uses the unfiltered reconstruction: a macroblock row is filtered once the next one is reconstructed (it
/// reads only the last pixel row of the row above it), and the result is the one of filtering the whole frame once it is
/// reconstructed, in macroblock order. Edges outside the frame are 127 above (and above-left on the first row) and 129 on
/// the left;
/// sub-blocks on the right column of a macroblock take their above-right pixels from the macroblock row above, the last
/// macroblock of a row replicating its above neighbor's last pixel.
/// </description></item>
/// <item><description>
/// Dequantized coefficients are stored as 16-bit values (as in the reference decoders), and the inner edges of a
/// macroblock are filtered when it is predicted per sub-block or has at least one decoded non-zero coefficient.
/// </description></item>
/// <item><description>
/// <see cref="Decode"/> and <see cref="DecodePartial"/> return planes of the whole frame. <see cref="Open"/> decodes into a
/// window of <see cref="WindowMacroblockRows"/> macroblock rows and 24 rows above them, and <see cref="DecodeRows"/> gives
/// the pixel rows as soon as they are final, the loop filter of the next macroblock row and the chroma rows of their
/// upsampling included: a pixel row is final 7 rows (and one macroblock row) after its macroblock row is reconstructed.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class Vp8Decoder : IDisposable
{
    /// <summary>The length of the key-frame header before the first partition: 3-byte frame tag, start code, dimensions.</summary>
    public const int FrameHeaderLength = 10;

    /// <summary>
    /// The number of zero bytes a partition may be read past its end. A decision compares the 8 bits of its window, which must
    /// be in the partition, and then consumes up to 7 bits: the second byte the decoder holds is the only one that may follow
    /// the end.
    /// </summary>
    public const int MaxOverrunBytes = 1;

    /// <summary>The number of macroblock rows decoded between two moves of the window of <see cref="Open"/>.</summary>
    public const int WindowMacroblockRows = 8;

    // The luma rows kept above the macroblock row being reconstructed when the window moves: 8 rows of the macroblock row
    // above the previous one (not converted yet, and read and changed by the loop filter of the previous one) and the
    // previous one (not filtered yet)
    private const int WindowContextRows = 24;

    // The probabilities of a (block type, coefficient position): 3 contexts of 11 nodes; the dequantization factors of a segment:
    // 16 positions (in zigzag order) of the luma, Y2 and chroma blocks
    private const int PositionProbabilities = 3 * Vp8Tables.TokenNodes;
    private const int TypeProbabilities = 17 * PositionProbabilities;
    private const int LumaFactors = 0;
    private const int Y2Factors = 16;
    private const int ChromaFactors = 32;
    private const int SegmentFactors = 48;

    // The probabilities of the extra bits of DCT_CAT3 to DCT_CAT6 (Vp8Tables.Cat3Probabilities to Cat6Probabilities), each
    // followed by a zero in its ExtraBitsStride entries
    private const int ExtraBitsStride = 12;

    private static ReadOnlySpan<byte> ExtraBits =>
    [
        173, 148, 140, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        176, 155, 140, 135, 0, 0, 0, 0, 0, 0, 0, 0,
        180, 157, 141, 134, 130, 0, 0, 0, 0, 0, 0, 0,
        254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129, 0,
    ];

    // The index of the above and of the left non-zero flag of each block (0-15 luma, 16-19 U, 20-23 V, 24 Y2)
    private static ReadOnlySpan<byte> AboveContextIndexes => [0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 4, 5, 4, 5, 6, 7, 6, 7, 8];

    private static ReadOnlySpan<byte> LeftContextIndexes => [0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8];

    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private readonly byte[] _data;
    private readonly short[] _coefficients = new short[25 * 16];
    private readonly byte[] _subModes = new byte[16];

    // The token probabilities of each block type and coefficient position (the ones of the band of the position), then 33 zeros
    // per block type for the position 16; the dequantization factors of each segment. The token loop moves by fixed steps in
    // these tables instead of looking the band and the kind of coefficient (DC or AC) up
    private readonly byte[] _positionProbabilities = new byte[4 * TypeProbabilities];
    private readonly short[] _factors = new short[4 * SegmentFactors];
    private readonly byte[] _segmentFilterLevels = new byte[4];
    private readonly int[] _segmentQuantizers = new int[4];
    private readonly int[] _segmentLoopFilters = new int[4];
    private readonly byte[] _segmentProbabilities = [255, 255, 255];
    private readonly int[] _referenceDeltas = new int[4];
    private readonly int[] _modeDeltas = new int[4];
    private readonly List<PooledBuffer> _buffers = [];
    private Vp8BoolDecoder _header;
    private Vp8BoolDecoder[] _partitions = [];
    private bool[] _truncatedPartitions = [];

    // Frame settings
    private int _width;
    private int _height;
    private int _mbWidth;
    private int _mbHeight;
    private bool _segmentationEnabled;
    private bool _updateSegmentMap;
    private bool _absoluteSegmentValues;
    private bool _simpleFilter;
    private int _filterLevel;
    private int _sharpness;
    private bool _filterDeltasEnabled;
    private bool _skipEnabled;
    private int _skipProbability;

    // Contexts
    private byte[] _aboveModes = [];
    private readonly byte[] _leftModes = new byte[4];
    private byte[] _aboveNonZero = [];
    private readonly byte[] _leftNonZero = new byte[9];

    // Per-macroblock loop-filter information: level (bits 0-5) and the inner-edge flag (bit 7)
    private byte[] _filterInfo = [];

    // Blocks of the current macroblock (bit i: block i, bit 24: Y2) that may have a non-zero coefficient (DC included), that
    // may have a non-zero AC coefficient, and whose coefficients were written by the token decoder; whether the inverse WHT
    // wrote the DC of the luma blocks
    private uint _blocksWithCoefficients;
    private uint _blocksWithAc;
    private uint _blocksWritten;
    private bool _lumaDcWritten;

    // Whether the luma coefficients of the macroblock, predicted per sub-block, are in the range of the 16-bit inverse DCT
    private bool _lumaFitsInt16;

    private Vp8Planes? _planes;

    // The frame row of the first luma row of the planes (a multiple of 8), the next macroblock row of DecodeRows (the
    // macroblock row count when only the filter of the last one is left, more once every row is given) and the pixel rows
    // given so far
    private int _lumaOrigin;
    private int _nextMacroblockRow;
    private int _rowsDone;

    private Vp8Decoder(AllocationScope scope, byte[] data, CancellationToken cancellationToken)
    {
        _scope = scope;
        _data = data;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Parses the 10-byte key-frame header (frame tag, start code, dimensions).</summary>
    /// <param name="data">At least the first 10 bytes of the payload.</param>
    /// <param name="payloadLength">The payload length (the first partition must fit in it).</param>
    /// <exception cref="InvalidImageContentException">The header is invalid.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The frame is an interframe or is not shown.</exception>
    public static Vp8FrameHeader ReadFrameHeader(ReadOnlySpan<byte> data, long payloadLength)
    {
        if (data.Length < FrameHeaderLength || payloadLength < FrameHeaderLength)
            throw Invalid("The WebP lossy (VP8) chunk is shorter than its 10-byte key-frame header.");

        var tag = data[0] | (data[1] << 8) | (data[2] << 16);
        var isKeyFrame = (tag & 1) == 0;
        var version = (tag >> 1) & 7;
        var showFrame = ((tag >> 4) & 1) != 0;
        var firstPartitionSize = tag >> 5;
        if (!isKeyFrame)
            throw new UnsupportedImageFeatureException("The WebP lossy (VP8) frame is an interframe; WebP images are key frames.", ImageFormat.WebP, "VP8 interframe");

        if (version > 3)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The VP8 version {version} is not defined (0 to 3)."));

        if (!showFrame)
            throw new UnsupportedImageFeatureException("The WebP lossy (VP8) frame is not shown.", ImageFormat.WebP, "VP8 hidden frame");

        if (data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A)
            throw Invalid("The VP8 key-frame start code is invalid.");

        var width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF;
        var height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF;
        if (width == 0 || height == 0)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The VP8 frame size {width}x{height} is empty."));

        if (firstPartitionSize > payloadLength - FrameHeaderLength)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The VP8 first partition ({firstPartitionSize} bytes) extends past the end of the chunk."));

        return new Vp8FrameHeader(width, height, firstPartitionSize);
    }

    /// <summary>Gets the planes of a decoder from <see cref="Open"/>: a window of the frame rows from <see cref="LumaOrigin"/>.</summary>
    public Vp8Planes Planes => _planes ?? throw new ObjectDisposedException(nameof(Vp8Decoder));

    /// <summary>Gets the frame row of the first luma row of <see cref="Planes"/> (a multiple of 8; half of it for chroma).</summary>
    public int LumaOrigin => _lumaOrigin;

    /// <summary>Decodes a VP8 chunk payload into Y'CbCr planes.</summary>
    /// <returns>The planes; the caller disposes them.</returns>
    public static Vp8Planes Decode(AllocationScope scope, byte[] data, int offset, int length, CancellationToken cancellationToken)
    {
        using var decoder = new Vp8Decoder(scope, data, cancellationToken);
        return decoder.DecodeFrame(offset, length, length, out _)!;
    }

    /// <summary>
    /// Parses the headers of a VP8 chunk payload and rents a window of planes; <see cref="DecodeRows"/> then decodes the
    /// frame, macroblock row after macroblock row.
    /// </summary>
    /// <returns>The decoder; the caller disposes it.</returns>
    public static Vp8Decoder Open(AllocationScope scope, byte[] data, int offset, int length, CancellationToken cancellationToken)
    {
        var decoder = new Vp8Decoder(scope, data, cancellationToken);
        try
        {
            var paddedHeight = decoder.Start(offset, length, length) * 16;
            var rows = Math.Min(paddedHeight, WindowContextRows + (WindowMacroblockRows * 16));
            decoder._planes = Vp8Planes.Create(scope, decoder._width, decoder._height, rows);
            return decoder;
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Decodes the next macroblock row (or applies the loop filter to the last one) and gives the pixel rows that became
    /// final: <see cref="Planes"/> holds them (with the chroma rows they need) until the next call.
    /// </summary>
    /// <param name="firstRow">The first final pixel row.</param>
    /// <param name="endRow">The row after the last final pixel row (<paramref name="firstRow"/> when no row became final).</param>
    /// <returns><see langword="false"/> once every row was given.</returns>
    /// <exception cref="InvalidImageContentException">The data is truncated.</exception>
    public bool DecodeRows(out int firstRow, out int endRow)
    {
        firstRow = endRow = _rowsDone;
        var mbY = _nextMacroblockRow;
        if (mbY > _mbHeight)
            return false;

        _cancellationToken.ThrowIfCancellationRequested();
        int end;
        if (mbY < _mbHeight)
        {
            var planes = Planes;
            if ((mbY * 16) + 16 - _lumaOrigin > planes.Rows)
            {
                // Move the rows that are still needed to the top of the window
                var origin = (mbY * 16) - WindowContextRows;
                planes.Y.Slice((origin - _lumaOrigin) * planes.YStride, WindowContextRows * planes.YStride).CopyTo(planes.Y);
                planes.U.Slice(((origin - _lumaOrigin) / 2) * planes.UVStride, (WindowContextRows / 2) * planes.UVStride).CopyTo(planes.U);
                planes.V.Slice(((origin - _lumaOrigin) / 2) * planes.UVStride, (WindowContextRows / 2) * planes.UVStride).CopyTo(planes.V);
                _lumaOrigin = origin;
            }

            if (!DecodeMacroblockRow(mbY))
                throw Invalid("The VP8 data is truncated (a partition ends before the last macroblock that uses it).");

            // Until the loop filter of this row: the last 3 luma rows of the row above, and the chroma rows of the luma rows
            // after the 7 last ones
            FilterMacroblockRow(mbY - 1);
            end = mbY == 0 ? 0 : (mbY * 16) - 7;
        }
        else
        {
            FilterMacroblockRow(mbY - 1);
            end = _height;
        }

        _nextMacroblockRow = mbY + 1;
        endRow = Math.Max(firstRow, Math.Min(end, _height));
        _rowsDone = endRow;
        return true;
    }

    /// <summary>
    /// Decodes the macroblock rows of a VP8 chunk payload received in part whose data was all received (the first
    /// partition must be complete), and applies the loop filter to them.
    /// </summary>
    /// <param name="scope">The scope charged with the planes.</param>
    /// <param name="data">The payload.</param>
    /// <param name="offset">The offset of the payload in <paramref name="data"/>.</param>
    /// <param name="receivedLength">The number of bytes of the payload that were received.</param>
    /// <param name="length">The declared length of the payload.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="decodedRows">The number of pixel rows that were decoded.</param>
    /// <returns>The planes, the caller disposes them; <see langword="null"/> when no macroblock row could be decoded.</returns>
    public static Vp8Planes? DecodePartial(AllocationScope scope, byte[] data, int offset, int receivedLength, int length, CancellationToken cancellationToken, out int decodedRows)
    {
        using var decoder = new Vp8Decoder(scope, data, cancellationToken);
        return decoder.DecodeFrame(offset, length, receivedLength, out decodedRows);
    }

    public void Dispose()
    {
        foreach (var buffer in _buffers)
        {
            buffer.Dispose();
        }

        _buffers.Clear();
        _planes?.Dispose();
        _planes = null;
    }

    private Vp8Planes? DecodeFrame(int offset, int length, int receivedLength, out int decodedRows)
    {
        decodedRows = 0;
        var mbHeight = Start(offset, length, receivedLength);
        if (mbHeight == 0)
            return null;

        _planes = Vp8Planes.Create(_scope, _width, _height);
        var mbRows = mbHeight;
        for (var mbY = 0; mbY < mbHeight; mbY++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!DecodeMacroblockRow(mbY))
            {
                if (receivedLength == length)
                    throw Invalid("The VP8 data is truncated (a partition ends before the last macroblock that uses it).");

                mbRows = mbY;
                break;
            }

            FilterMacroblockRow(mbY - 1);
        }

        if (mbRows == 0)
            return null;

        _cancellationToken.ThrowIfCancellationRequested();
        FilterMacroblockRow(mbRows - 1);
        decodedRows = Math.Min(_height, mbRows * 16);
        var planes = _planes;
        _planes = null;
        return planes;
    }

    /// <summary>Parses the frame header and the partitions, and rents the per-frame state (not the planes).</summary>
    /// <returns>The number of macroblock rows; 0 when the headers or the sizes of the token partitions were not received.</returns>
    private int Start(int offset, int length, int receivedLength)
    {
        var isPartial = receivedLength < length;
        if (isPartial && receivedLength < FrameHeaderLength)
            return 0;

        var frame = ReadFrameHeader(_data.AsSpan(offset, Math.Min(length, FrameHeaderLength)), length);
        if (isPartial && receivedLength < FrameHeaderLength + frame.FirstPartitionSize)
            return 0;

        _width = frame.Width;
        _height = frame.Height;
        _mbWidth = (_width + 15) >> 4;
        _mbHeight = (_height + 15) >> 4;
        _header = new Vp8BoolDecoder(_data, offset + FrameHeaderLength, frame.FirstPartitionSize);
        ParseFrameHeader();

        // The sizes of the token partitions follow the first partition: none is read before it is received
        if (isPartial && receivedLength < FrameHeaderLength + frame.FirstPartitionSize + (3 * (_partitions.Length - 1)))
            return 0;

        SetupPartitions(offset + FrameHeaderLength + frame.FirstPartitionSize, length - FrameHeaderLength - frame.FirstPartitionSize, offset + receivedLength);
        _aboveModes = new byte[_mbWidth * 4];
        _aboveNonZero = new byte[_mbWidth * 9];
        var filterBuffer = _scope.Rent(_mbWidth * _mbHeight, AllocationKind.DecoderState, clear: true);
        _buffers.Add(filterBuffer);
        _filterInfo = filterBuffer.RawBuffer;
        return _mbHeight;
    }

    /// <summary>Decodes and reconstructs a macroblock row (not filtered).</summary>
    /// <returns>
    /// <see langword="false"/> when the row read past the end of a partition (a partition received in part has no byte past
    /// what was received): the row is reconstructed, but its data is truncated.
    /// </returns>
    private bool DecodeMacroblockRow(int mbY)
    {
        var partition = mbY & (_partitions.Length - 1);
        ref var tokens = ref _partitions[partition];
        Array.Clear(_leftModes);
        Array.Clear(_leftNonZero);
        for (var mbX = 0; mbX < _mbWidth; mbX++)
        {
            DecodeMacroblock(mbX, mbY, ref tokens);
        }

        return _header.OverrunBytes <= MaxOverrunBytes && tokens.OverrunBytes <= (_truncatedPartitions[partition] ? 0 : MaxOverrunBytes);
    }

    /// <summary>Applies the loop filter to a reconstructed macroblock row (nothing for -1), once the next one is reconstructed or none follows.</summary>
    private void FilterMacroblockRow(int mbY)
    {
        if (_filterLevel != 0 && mbY >= 0)
        {
            Vp8LoopFilter.ApplyRow(_planes!, _filterInfo.AsSpan(mbY * _mbWidth, _mbWidth), mbY, _lumaOrigin, _simpleFilter, _sharpness);
        }
    }

    private void ParseFrameHeader()
    {
        ref var d = ref _header;
        _ = d.ReadBit(); // color space: 0 is BT.601 (the only defined value)
        _ = d.ReadBit(); // clamping type: reconstruction always clamps
        _segmentationEnabled = d.ReadBit() != 0;
        if (_segmentationEnabled)
        {
            _updateSegmentMap = d.ReadBit() != 0;
            var updateData = d.ReadBit() != 0;
            if (updateData)
            {
                _absoluteSegmentValues = d.ReadBit() != 0;
                for (var i = 0; i < 4; i++)
                {
                    _segmentQuantizers[i] = d.ReadOptionalSigned(7);
                }

                for (var i = 0; i < 4; i++)
                {
                    _segmentLoopFilters[i] = d.ReadOptionalSigned(6);
                }
            }

            if (_updateSegmentMap)
            {
                for (var i = 0; i < 3; i++)
                {
                    _segmentProbabilities[i] = d.ReadBit() != 0 ? (byte)d.ReadLiteral(8) : (byte)255;
                }
            }
        }

        _simpleFilter = d.ReadBit() != 0;
        _filterLevel = d.ReadLiteral(6);
        _sharpness = d.ReadLiteral(3);
        _filterDeltasEnabled = d.ReadBit() != 0;
        if (_filterDeltasEnabled && d.ReadBit() != 0)
        {
            for (var i = 0; i < 4; i++)
            {
                _referenceDeltas[i] = d.ReadOptionalSigned(6);
            }

            for (var i = 0; i < 4; i++)
            {
                _modeDeltas[i] = d.ReadOptionalSigned(6);
            }
        }

        var partitionCount = 1 << d.ReadLiteral(2);
        _partitions = new Vp8BoolDecoder[partitionCount];
        ParseQuantizers();
        _ = d.ReadBit(); // refresh_entropy_probs: irrelevant for a single key frame
        Span<byte> probabilities = stackalloc byte[4 * 8 * PositionProbabilities];
        Vp8Tables.DefaultTokenProbabilities.CopyTo(probabilities);
        var update = Vp8Tables.TokenUpdateProbabilities;
        for (var i = 0; i < probabilities.Length; i++)
        {
            if (d.ReadBool(update[i]))
            {
                probabilities[i] = (byte)d.ReadLiteral(8);
            }
        }

        for (var type = 0; type < 4; type++)
        {
            for (var position = 0; position < 16; position++)
            {
                probabilities.Slice(((type * 8) + Vp8Tables.Bands[position]) * PositionProbabilities, PositionProbabilities)
                    .CopyTo(_positionProbabilities.AsSpan((type * TypeProbabilities) + (position * PositionProbabilities)));
            }
        }

        _skipEnabled = d.ReadBit() != 0;
        _skipProbability = _skipEnabled ? d.ReadLiteral(8) : 0;
        if (d.OverrunBytes > MaxOverrunBytes)
            throw Invalid("The VP8 frame header is truncated.");

        ComputeFilterLevels();
    }

    private void ParseQuantizers()
    {
        ref var d = ref _header;
        var yAc = d.ReadLiteral(7);
        var yDcDelta = d.ReadOptionalSigned(4);
        var y2DcDelta = d.ReadOptionalSigned(4);
        var y2AcDelta = d.ReadOptionalSigned(4);
        var uvDcDelta = d.ReadOptionalSigned(4);
        var uvAcDelta = d.ReadOptionalSigned(4);
        for (var segment = 0; segment < 4; segment++)
        {
            var q = yAc;
            if (_segmentationEnabled)
            {
                q = _absoluteSegmentValues ? _segmentQuantizers[segment] : q + _segmentQuantizers[segment];
            }

            var factors = _factors.AsSpan(segment * SegmentFactors, SegmentFactors);
            Fill(factors.Slice(LumaFactors, 16), Vp8Tables.DcQuantizer[Clamp127(q + yDcDelta)], Vp8Tables.AcQuantizer[Clamp127(q)]);
            Fill(factors.Slice(Y2Factors, 16), Vp8Tables.DcQuantizer[Clamp127(q + y2DcDelta)] * 2, Math.Max(8, Vp8Tables.AcQuantizer[Clamp127(q + y2AcDelta)] * 155 / 100));
            Fill(factors.Slice(ChromaFactors, 16), Math.Min(132, (int)Vp8Tables.DcQuantizer[Clamp127(q + uvDcDelta)]), Vp8Tables.AcQuantizer[Clamp127(q + uvAcDelta)]);
        }

        static int Clamp127(int value) => Math.Clamp(value, 0, 127);

        static void Fill(Span<short> factors, int dc, int ac)
        {
            factors.Fill((short)ac);
            factors[0] = (short)dc;
        }
    }

    private void ComputeFilterLevels()
    {
        for (var segment = 0; segment < 4; segment++)
        {
            var level = _filterLevel;
            if (_segmentationEnabled)
            {
                level = _absoluteSegmentValues ? _segmentLoopFilters[segment] : level + _segmentLoopFilters[segment];
            }

            _segmentFilterLevels[segment] = (byte)Math.Clamp(level, 0, 63);
        }
    }

    private void SetupPartitions(int start, int length, int receivedEnd)
    {
        var count = _partitions.Length;
        _truncatedPartitions = new bool[count];
        var tableLength = 3 * (count - 1);
        if (length < tableLength)
            throw Invalid("The VP8 partition size table extends past the end of the chunk.");

        var position = start + tableLength;
        var end = start + length;
        for (var i = 0; i < count; i++)
        {
            int size;
            if (i < count - 1)
            {
                var entry = start + (3 * i);
                size = _data[entry] | (_data[entry + 1] << 8) | (_data[entry + 2] << 16);
                if (size > end - position)
                    throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The VP8 token partition {i} ({size} bytes) extends past the end of the chunk."));
            }
            else
            {
                size = end - position;
                if (size <= 0)
                    throw Invalid("The last VP8 token partition is empty: the data is truncated.");
            }

            // The bytes of the partition that were received
            var received = Math.Clamp(receivedEnd - position, 0, size);
            _truncatedPartitions[i] = received < size;
            _partitions[i] = new Vp8BoolDecoder(_data, Math.Min(position, receivedEnd), received);
            position += size;
        }
    }

    private void DecodeMacroblock(int mbX, int mbY, ref Vp8BoolDecoder tokens)
    {
        ParseModes(mbX, out var segment, out var skip, out var yMode, out var uvMode);

        // Residuals: the coefficients are all zero here (the blocks written by the previous macroblock were cleared)
        var coefficients = _coefficients.AsSpan();
        _blocksWithCoefficients = 0;
        _blocksWithAc = 0;
        _blocksWritten = 0;
        _lumaDcWritten = false;
        _lumaFitsInt16 = true;
        var hasY2 = yMode != Vp8Tables.BPred;
        var nonZero = false;
        var aboveNonZero = _aboveNonZero.AsSpan(mbX * 9, 9);
        var leftNonZero = _leftNonZero.AsSpan();
        if (!skip)
        {
            nonZero = DecodeResiduals(ref tokens, segment, hasY2, aboveNonZero, leftNonZero);
        }
        else
        {
            // Contexts of a skipped macroblock: no coefficient, except that a B_PRED macroblock leaves the Y2 contexts unchanged
            aboveNonZero[..8].Clear();
            leftNonZero[..8].Clear();
            if (hasY2)
            {
                aboveNonZero[8] = 0;
                leftNonZero[8] = 0;
            }
        }

        // Loop-filter level and inner-edge flag of the macroblock
        var level = (int)_segmentFilterLevels[segment];
        if (_filterDeltasEnabled)
        {
            level += _referenceDeltas[0]; // intra frame
            if (!hasY2)
            {
                level += _modeDeltas[0]; // B_PRED
            }

            level = Math.Clamp(level, 0, 63);
        }

        var inner = !hasY2 || nonZero;
        _filterInfo[(mbY * _mbWidth) + mbX] = (byte)(level | (inner ? 0x80 : 0));

        Vp8Reconstruction.ReconstructMacroblock(_planes!, mbX, mbY, _mbWidth, yMode, _subModes, uvMode, coefficients, _blocksWithCoefficients, _blocksWithAc, _lumaOrigin, _lumaFitsInt16);

        // Clear only what was written, for the next macroblock
        for (var written = _blocksWritten; written != 0; written &= written - 1)
        {
            coefficients.Slice(BitOperations.TrailingZeroCount(written) * 16, 16).Clear();
        }

        if (_lumaDcWritten)
        {
            for (var i = 0; i < 16; i++)
            {
                coefficients[i * 16] = 0;
            }
        }
    }

    /// <summary>Decodes the segment, the skip flag and the intra modes (the sub-block modes into <c>_subModes</c>) of a macroblock.</summary>
    /// <remarks>
    /// <para>
    /// The state of the header decoder is in locals and the method is not inlined, so that it stays in registers. The trees
    /// are walked by branches: the probability of each node is at a fixed offset, so that its load does not wait for the
    /// previous decision (a table walk loads the next node index first).
    /// </para>
    /// <para>
    /// A decision consumes at most 7 bits, 2 with the constant probabilities, and a refill allows 33: the longest paths
    /// between two refills are 3 decisions from the start, and 4 decisions then the first one of the next sub-block, whose
    /// window is read before the refill.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ParseModes(int mbX, out int segment, out bool skip, out int yMode, out int uvMode)
    {
        var state = _header.Load();
        ref var data = ref state.Data;
        var value = state.Value;
        var range = state.Range;
        var bits = state.Bits;
        var position = state.Position;
        var end = state.End;
        Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
        segment = 0;
        if (_updateSegmentMap)
        {
            var probabilities = _segmentProbabilities;
            segment = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, probabilities[0])
                ? (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, probabilities[2]) ? 3 : 2)
                : (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, probabilities[1]) ? 1 : 0);
        }

        skip = _skipEnabled && Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, _skipProbability);
        Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
        var aboveModes = _aboveModes.AsSpan(mbX * 4, 4);
        var leftModes = _leftModes.AsSpan(0, 4);
        if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameYModeProbabilities[0]))
        {
            yMode = Vp8Tables.BPred;

            // Each sub-block mode selects 9 probabilities of the 10 x 10 x 9 table by the above and left modes (below 10). The
            // spans have 4, 4 and 16 elements, and x and y are below 4
            ref var probabilities = ref unsafe(MemoryMarshal.GetReference(Vp8Tables.KeyFrameBModeProbabilities));
            ref var above = ref unsafe(MemoryMarshal.GetReference(aboveModes));
            ref var leftStart = ref unsafe(MemoryMarshal.GetReference(leftModes));
            ref var subModes = ref unsafe(MemoryMarshal.GetReference(_subModes.AsSpan(0, 16)));
            for (var y = 0; y < 4; y++)
            {
                int mode = unsafe(Unsafe.Add(ref leftStart, y));
                for (var x = 0; x < 4; x++)
                {
                    int aboveMode = unsafe(Unsafe.Add(ref above, x));
                    ref var p = ref unsafe(Unsafe.Add(ref probabilities, ((aboveMode * 10) + mode) * 9));
                    var window = value >> Vp8BoolDecoder.WindowShift;
                    Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
                    var split = Vp8BoolDecoder.Split(range, p);
                    if (Vp8BoolDecoder.IsFalse(window, split))
                    {
                        Vp8BoolDecoder.Normalize(ref value, ref range, ref bits, split);
                        mode = Vp8Tables.BDcPred;
                        goto Done;
                    }

                    Vp8BoolDecoder.TakeTrue(ref value, ref range, ref bits, split, p);
                    if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 1))))
                    {
                        mode = Vp8Tables.BTmPred;
                        goto Done;
                    }

                    if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 2))))
                    {
                        mode = Vp8Tables.BVePred;
                        goto Done;
                    }

                    Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
                    if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 3))))
                    {
                        if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 4))))
                        {
                            mode = Vp8Tables.BHePred;
                            goto Done;
                        }

                        mode = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 5))) ? Vp8Tables.BVrPred : Vp8Tables.BRdPred;
                        goto Done;
                    }

                    if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 6))))
                    {
                        mode = Vp8Tables.BLdPred;
                        goto Done;
                    }

                    if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 7))))
                    {
                        mode = Vp8Tables.BVlPred;
                        goto Done;
                    }

                    mode = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 8))) ? Vp8Tables.BHuPred : Vp8Tables.BHdPred;

                Done:
                    unsafe
                    {
                        Unsafe.Add(ref subModes, (y * 4) + x) = (byte)mode;
                        Unsafe.Add(ref above, x) = (byte)mode;
                    }
                }

                unsafe { Unsafe.Add(ref leftStart, y) = (byte)mode; }
            }
        }
        else
        {
            // The implied sub-block mode of a 16x16 mode, for the contexts of later B_PRED macroblocks
            int implied;
            if (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameYModeProbabilities[1]))
            {
                (yMode, implied) = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameYModeProbabilities[3]) ? (Vp8Tables.TmPred, Vp8Tables.BTmPred) : (Vp8Tables.HPred, Vp8Tables.BHePred);
            }
            else
            {
                (yMode, implied) = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameYModeProbabilities[2]) ? (Vp8Tables.VPred, Vp8Tables.BVePred) : (Vp8Tables.DcPred, Vp8Tables.BDcPred);
            }

            aboveModes.Fill((byte)implied);
            leftModes.Fill((byte)implied);
        }

        Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
        uvMode = !Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameUVModeProbabilities[0]) ? Vp8Tables.DcPred
            : !Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameUVModeProbabilities[1]) ? Vp8Tables.VPred
            : !Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, Vp8Tables.KeyFrameUVModeProbabilities[2]) ? Vp8Tables.HPred
            : Vp8Tables.TmPred;
        state.Value = value;
        state.Range = range;
        state.Bits = bits;
        state.Position = position;
        _header.Store(in state);
    }

    /// <summary>
    /// Decodes the residual tokens of a macroblock into dequantized coefficients and applies the inverse WHT of the Y2 block,
    /// updating the non-zero contexts and the block masks.
    /// </summary>
    /// <remarks>
    /// The blocks are decoded in the order of the bitstream: Y2 first when present, then the 16 luma, 4 U and 4 V blocks. The
    /// inverse WHT of the Y2 block runs after the tokens: the luma blocks of a macroblock with Y2 start at position 1 and
    /// never write their DC.
    /// </remarks>
    /// <returns><see langword="true"/> when at least one block has a decoded non-zero coefficient.</returns>
    private bool DecodeResiduals(ref Vp8BoolDecoder tokens, int segment, bool hasY2, Span<byte> above, Span<byte> left)
    {
        var factors = _factors.AsSpan(segment * SegmentFactors, SegmentFactors);
        uint withCoefficients;
        var y2End = 0;
        var state = tokens.Load();
        if (hasY2)
        {
            withCoefficients = DecodeBlocks(ref state, type: 1, 24, 25, first: 0, factors.Slice(Y2Factors, 16), above, left, out _);
            y2End = (int)(withCoefficients >> 24) + (int)(_blocksWithAc >> 24);
            withCoefficients |= DecodeBlocks(ref state, type: 0, 0, 16, first: 1, factors.Slice(LumaFactors, 16), above, left, out _);
        }
        else
        {
            withCoefficients = DecodeBlocks(ref state, type: 3, 0, 16, first: 0, factors.Slice(LumaFactors, 16), above, left, out var largeLevels);

            // The coefficients are at most this product, or one factor when every level is 1
            _lumaFitsInt16 = Math.Max(largeLevels, 1) * Math.Max(factors[LumaFactors], factors[LumaFactors + 1]) < Vp8Transforms.Int16CoefficientLimit;
        }

        withCoefficients |= DecodeBlocks(ref state, type: 2, 16, 24, first: 0, factors.Slice(ChromaFactors, 16), above, left, out _);
        tokens.Store(in state);
        var nonZero = withCoefficients != 0;
        _blocksWritten = withCoefficients;
        if (y2End > 0)
        {
            // The Y2 block holds the DC of the 16 luma blocks: inverse WHT into coefficient 0 of each block. Without Y2
            // coefficient the luma DCs stay zero; with a Y2 DC only, the transform gives (dc + 3) >> 3 everywhere
            var coefficients = _coefficients.AsSpan();
            var y2 = coefficients.Slice(24 * 16, 16);
            if (y2End == 1)
            {
                var dc = (short)((y2[0] + 3) >> 3);
                for (var i = 0; i < 16; i++)
                {
                    coefficients[i * 16] = dc;
                }
            }
            else
            {
                Vp8Transforms.InverseWalshHadamard(y2, coefficients);
            }

            withCoefficients |= 0xFFFF;
            _lumaDcWritten = true;
        }

        _blocksWithCoefficients = withCoefficients;
        return nonZero;
    }

    /// <summary>
    /// Decodes the tokens (RFC 6386 section 13) of the blocks <paramref name="block"/> to <paramref name="blockEnd"/> - 1 into
    /// dequantized coefficients in raster order, and adds the blocks that may have an AC coefficient to <c>_blocksWithAc</c>.
    /// </summary>
    /// <param name="state">The state of the decoder of the partition.</param>
    /// <param name="type">The block type of the token probabilities (0 to 3).</param>
    /// <param name="block">The first block (0-15 luma, 16-19 U, 20-23 V, 24 Y2).</param>
    /// <param name="blockEnd">The end of the blocks (at most 25).</param>
    /// <param name="first">The first coefficient position of the blocks (0 or 1).</param>
    /// <param name="factors">The 16 dequantization factors.</param>
    /// <param name="above">The 9 non-zero flags of the blocks above.</param>
    /// <param name="left">The 9 non-zero flags of the blocks on the left.</param>
    /// <param name="largeLevels">The bitwise OR of the levels above 1 (at least the largest one).</param>
    /// <returns>The blocks with at least one token before the end of block, one bit per block.</returns>
    /// <remarks>
    /// <para>
    /// The state stays in registers: the method is not inlined, and it calls nothing. Each outcome of a decision leads to its
    /// own code, so that a decision takes one branch. The window of a decision that follows a refill is read before it: the
    /// comparison does not wait for the refill.
    /// </para>
    /// <para>
    /// A decision consumes at most 7 bits (2 with the constant probabilities of DCT_CAT1 and DCT_CAT2, 1 for a sign) and needs
    /// a whole window, and a refill allows 33 bits. The longest paths from a refill are: end of block, zero, one, sign, then
    /// the window of the next token (22 bits); four large-value nodes then a refill (28 bits), or three nodes, the 2 bits of
    /// DCT_CAT2, the sign and the next window (26 bits); one extra bit, the sign and the next window (8 bits).
    /// </para>
    /// <para>
    /// The tables are addressed by reference. A block moves one row of probabilities and one factor per coefficient position,
    /// and stops at the position 16 before it reads its factor or its zigzag index; the row 16 exists and no probability of it
    /// is used. The contexts are 0 to 2, the sum of two flags that are 0 or 1.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint DecodeBlocks(ref Vp8BoolDecoder.State state, int type, int block, int blockEnd, int first, ReadOnlySpan<short> factors, Span<byte> above, Span<byte> left, out int largeLevels)
    {
        const int Zero = 1;
        const int One = 2;
        const int ContextSize = Vp8Tables.TokenNodes;
        ref var aboveIndexes = ref unsafe(MemoryMarshal.GetReference(AboveContextIndexes));
        ref var leftIndexes = ref unsafe(MemoryMarshal.GetReference(LeftContextIndexes));
        ref var aboveFlags = ref unsafe(MemoryMarshal.GetReference(above[..9]));
        ref var leftFlags = ref unsafe(MemoryMarshal.GetReference(left[..9]));
        ref var zigzag = ref unsafe(MemoryMarshal.GetReference(Vp8Tables.Zigzag));
        ref var factorStart = ref unsafe(MemoryMarshal.GetReference(factors[..16]));
        ref var blocks = ref unsafe(MemoryMarshal.GetReference(_coefficients.AsSpan(0, 25 * 16)));
        ref var probabilities = ref unsafe(MemoryMarshal.GetReference(_positionProbabilities.AsSpan(type * TypeProbabilities, TypeProbabilities)));
        ref var data = ref state.Data;
        var value = state.Value;
        var range = state.Range;
        var bits = state.Bits;
        var position = state.Position;
        var end = state.End;
        var withCoefficients = 0u;
        var withAc = 0u;
        var levels = 0;
        do
        {
            ref var aboveFlag = ref unsafe(Unsafe.Add(ref aboveFlags, Unsafe.Add(ref aboveIndexes, block)));
            ref var leftFlag = ref unsafe(Unsafe.Add(ref leftFlags, Unsafe.Add(ref leftIndexes, block)));
            ref var coefficients = ref unsafe(Unsafe.Add(ref blocks, block * 16));
            var i = (nint)first;

            // The probabilities of the position (its 3 contexts), and the ones of the token
            ref var row = ref unsafe(Unsafe.Add(ref probabilities, first * PositionProbabilities));
            ref var p = ref unsafe(Unsafe.Add(ref row, (aboveFlag + leftFlag) * ContextSize));
            while (true)
            {
                var window = value >> Vp8BoolDecoder.WindowShift;
                Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
                var split = Vp8BoolDecoder.Split(range, p);
                if (Vp8BoolDecoder.IsFalse(window, split))
                {
                    Vp8BoolDecoder.Normalize(ref value, ref range, ref bits, split);
                    break;
                }

                Vp8BoolDecoder.TakeTrue(ref value, ref range, ref bits, split, p);
                window = value >> Vp8BoolDecoder.WindowShift;
                while (true)
                {
                    split = Vp8BoolDecoder.Split(range, unsafe(Unsafe.Add(ref p, Zero)));
                    if (!Vp8BoolDecoder.IsFalse(window, split))
                        break;

                    // DCT_0: the next token cannot be an end of block
                    Vp8BoolDecoder.Normalize(ref value, ref range, ref bits, split);
                    if (++i == 16)
                        goto EndOfBlock;

                    row = ref unsafe(Unsafe.Add(ref row, PositionProbabilities));
                    p = ref row;
                    window = value >> Vp8BoolDecoder.WindowShift;
                    Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
                }

                Vp8BoolDecoder.TakeTrue(ref value, ref range, ref bits, split, unsafe(Unsafe.Add(ref p, Zero)));
                split = Vp8BoolDecoder.Split(range, unsafe(Unsafe.Add(ref p, One)));
                row = ref unsafe(Unsafe.Add(ref row, PositionProbabilities));
                int coefficient;
                if (Vp8BoolDecoder.IsFalse(value >> Vp8BoolDecoder.WindowShift, split))
                {
                    Vp8BoolDecoder.Normalize(ref value, ref range, ref bits, split);
                    coefficient = 1;
                    p = ref unsafe(Unsafe.Add(ref row, ContextSize));
                }
                else
                {
                    Vp8BoolDecoder.TakeTrue(ref value, ref range, ref bits, split, unsafe(Unsafe.Add(ref p, One)));
                    Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
                    if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 3))))
                    {
                        coefficient = 2;
                        if (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 4))))
                        {
                            coefficient = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 5))) ? 4 : 3;
                        }
                    }
                    else if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 6))))
                    {
                        if (!Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 7))))
                        {
                            coefficient = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, 159) ? 6 : 5; // DCT_CAT1
                        }
                        else
                        {
                            coefficient = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, 165) ? 9 : 7; // DCT_CAT2: 7-10
                            coefficient += Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, 145) ? 1 : 0;
                        }
                    }
                    else
                    {
                        // DCT_CAT3 to DCT_CAT6 (0 to 3) and their extra bits
                        var category = Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 8)))
                            ? (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 10))) ? 3 : 2)
                            : (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, unsafe(Unsafe.Add(ref p, 9))) ? 1 : 0);
                        ref var extra = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(ExtraBits), category * ExtraBitsStride));
                        coefficient = 0;
                        do
                        {
                            Vp8BoolDecoder.Refill(ref data, ref value, ref bits, ref position, end);
                            coefficient = (coefficient << 1) | (Vp8BoolDecoder.ReadBool(ref value, ref range, ref bits, extra) ? 1 : 0);
                            extra = ref unsafe(Unsafe.Add(ref extra, 1));
                        }
                        while (extra != 0);
                        coefficient += 3 + (8 << category);
                    }

                    levels |= coefficient;
                    p = ref unsafe(Unsafe.Add(ref row, 2 * ContextSize));
                }

                coefficient = Vp8BoolDecoder.ReadSigned(ref value, ref range, ref bits, coefficient);
                unsafe
                {
                    Unsafe.Add(ref coefficients, Unsafe.Add(ref zigzag, i)) = (short)(coefficient * Unsafe.Add(ref factorStart, i));
                }

                if (++i == 16)
                    break;
            }

        EndOfBlock:
            var hasCoefficients = i > first;
            aboveFlag = leftFlag = hasCoefficients ? (byte)1 : (byte)0;
            withCoefficients |= (hasCoefficients ? 1u : 0u) << block;
            withAc |= (i > 1 ? 1u : 0u) << block;
        }
        while (++block < blockEnd);

        state.Value = value;
        state.Range = range;
        state.Bits = bits;
        state.Position = position;
        largeLevels = levels;
        _blocksWithAc |= withAc;
        return withCoefficients;
    }

    private static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.WebP);
}
