using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// A VP8 decoder (RFC 6386): the key frames and the inter frames, with the last, golden and alternate reference frames. It is
/// a direct implementation of the specification, for the small videos of the tests; the tables of the key frames are the ones
/// of the WebP decoder of Meziantou.Framework.Imaging, which has no inter frame.
/// </summary>
internal sealed class Vp8VideoDecoder
{
    private const int DcPred = Vp8Tables.DcPred;
    private const int VPred = Vp8Tables.VPred;
    private const int HPred = Vp8Tables.HPred;
    private const int TmPred = Vp8Tables.TmPred;
    private const int BPred = Vp8Tables.BPred;

    // The modes of the inter macroblocks (RFC 6386, section 16.3)
    private const int ZeroMv = 5;
    private const int NearestMv = 6;
    private const int NearMv = 7;
    private const int NewMv = 8;
    private const int SplitMv = 9;

    private const int Left4x4 = 0;
    private const int Above4x4 = 1;
    private const int Zero4x4 = 2;

    private const int IntraFrame = 0;
    private const int LastFrame = 1;
    private const int GoldenFrame = 2;
    private const int AlternateFrame = 3;

    private static readonly sbyte[] KeyFrameYModeTree = [-BPred, 2, 4, 6, -DcPred, -VPred, -HPred, -TmPred];
    private static readonly sbyte[] YModeTree = [-DcPred, 2, 4, 6, -VPred, -HPred, -TmPred, -BPred];
    private static readonly sbyte[] UVModeTree = [-DcPred, 2, -VPred, 4, -HPred, -TmPred];
    private static readonly sbyte[] BModeTree =
    [
        -Vp8Tables.BDcPred, 2,
        -Vp8Tables.BTmPred, 4,
        -Vp8Tables.BVePred, 6,
        8, 12,
        -Vp8Tables.BHePred, 10,
        -Vp8Tables.BRdPred, -Vp8Tables.BVrPred,
        -Vp8Tables.BLdPred, 14,
        -Vp8Tables.BVlPred, 16,
        -Vp8Tables.BHdPred, -Vp8Tables.BHuPred,
    ];

    private static readonly sbyte[] SegmentTree = [2, 4, -0, -1, -2, -3];
    private static readonly sbyte[] MvReferenceTree = [-ZeroMv, 2, -NearestMv, 4, -NearMv, 6, -NewMv, -SplitMv];
    private static readonly sbyte[] SubMvReferenceTree = [-Left4x4, 2, -Above4x4, 4, -Zero4x4, -3];
    private static readonly sbyte[] SmallMvTree = [2, 8, 4, 6, -0, -1, -2, -3, 10, 12, -4, -5, -6, -7];

    // The partitions of the split macroblocks (section 16.3): top and bottom, left and right, quarters, 16 blocks
    private static readonly sbyte[] SplitMvTree = [-3, 2, -2, 4, -0, -1];
    private static readonly byte[] SplitMvProbabilities = [110, 111, 150];
    private static readonly byte[][] SplitMvPartitions =
    [
        [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1],
        [0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1],
        [0, 0, 1, 1, 0, 0, 1, 1, 2, 2, 3, 3, 2, 2, 3, 3],
        [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15],
    ];

    private static readonly byte[] DefaultYModeProbabilities = [112, 86, 140, 37];
    private static readonly byte[] DefaultUVModeProbabilities = [162, 101, 204];
    private static readonly byte[] DefaultBModeProbabilities = [120, 90, 79, 133, 87, 85, 80, 111, 151];

    private static readonly byte[][] ModeContexts =
    [
        [7, 1, 1, 143],
        [14, 18, 14, 107],
        [135, 64, 57, 68],
        [60, 56, 128, 65],
        [159, 134, 128, 34],
        [234, 188, 128, 28],
    ];

    private static readonly byte[][] SubMvReferenceProbabilities =
    [
        [147, 136, 18],
        [106, 145, 1],
        [179, 121, 1],
        [223, 1, 34],
        [208, 1, 1],
    ];

    // The probabilities of the motion vectors (section 17.2): the vertical component, then the horizontal one
    private static readonly byte[] DefaultMvProbabilities =
    [
        162, 128, 225, 146, 172, 147, 214, 39, 156, 128, 129, 132, 75, 145, 178, 206, 239, 254, 254,
        164, 128, 204, 170, 119, 235, 140, 230, 228, 128, 130, 130, 74, 148, 180, 203, 236, 254, 254,
    ];

    private static readonly byte[] MvUpdateProbabilities =
    [
        237, 246, 253, 253, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 250, 250, 252, 254, 254,
        231, 243, 245, 253, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 251, 251, 254, 254, 254,
    ];

    private static readonly int[][] SixTapFilters =
    [
        [0, 0, 128, 0, 0, 0],
        [0, -6, 123, 12, -1, 0],
        [2, -11, 108, 36, -8, 1],
        [0, -9, 93, 50, -6, 0],
        [3, -16, 77, 77, -16, 3],
        [0, -6, 50, 93, -9, 0],
        [1, -8, 36, 108, -11, 2],
        [0, -1, 12, 123, -6, 0],
    ];

    private readonly Frame?[] _references = new Frame?[4];
    private Probabilities _probabilities = new();
    private readonly int[] _segmentQuantizers = new int[4];
    private readonly int[] _segmentFilterLevels = new int[4];
    private readonly byte[] _segmentProbabilities = [255, 255, 255];
    private readonly int[] _referenceDeltas = new int[4];
    private readonly int[] _modeDeltas = new int[4];
    private readonly bool[] _signBias = new bool[4];
    private readonly short[] _coefficients = new short[25 * 16];
    private bool _segmentationEnabled;
    private bool _absoluteSegmentValues;
    private bool _filterDeltasEnabled;
    private int _version;
    private int _macroblockColumns;
    private int _macroblockRows;
    private byte[] _segments = [];
    private Macroblock[] _macroblocks = [];
    private byte[] _aboveNonZero = [];
    private readonly byte[] _leftNonZero = new byte[9];
    private Frame _current = new(16, 16);

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Decodes a frame, and returns whether it is shown.</summary>
    /// <exception cref="InvalidDataException">The frame is malformed, or it is an inter frame without reference frame.</exception>
    public bool Decode(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        if (span.Length < 3)
            throw new InvalidDataException("The VP8 frame has no frame tag");

        // The frame tag (section 9.1)
        var tag = span[0] | (span[1] << 8) | (span[2] << 16);
        var isKeyFrame = (tag & 1) == 0;
        var isShown = (tag & 16) != 0;
        var firstPartitionSize = tag >> 5;
        var offset = 3;
        _version = (tag >> 1) & 7;
        if (_version > 3)
            throw new InvalidDataException("The version of the VP8 frame is reserved");

        if (isKeyFrame)
        {
            if (span.Length < 10 || span[3] != 0x9D || span[4] != 0x01 || span[5] != 0x2A)
                throw new InvalidDataException("The start code of the VP8 key frame is invalid");

            Start(BinaryPrimitives.ReadUInt16LittleEndian(span[6..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(span[8..]) & 0x3FFF);
            offset = 10;
        }
        else if (_references[LastFrame] is null)
        {
            throw new InvalidDataException("The VP8 inter frame has no reference frame");
        }

        if (firstPartitionSize > span.Length - offset)
            throw new InvalidDataException("The first partition of the VP8 frame is truncated");

        var header = new BoolDecoder(data.Slice(offset, firstPartitionSize));
        if (isKeyFrame)
        {
            // The color space and the clamping type
            header.ReadLiteral(2);
        }

        var updateSegmentMap = ReadSegmentation(header);
        var simpleFilter = header.ReadBit();
        var filterLevel = header.ReadLiteral(6);
        var sharpness = header.ReadLiteral(3);
        ReadFilterDeltas(header);
        var partitions = ReadPartitions(data[(offset + firstPartitionSize)..], 1 << header.ReadLiteral(2));
        var quantizers = ReadQuantizers(header);

        var (refreshGolden, refreshAlternate, refreshLast) = (true, true, true);
        var (copyToGolden, copyToAlternate) = (0, 0);
        bool refreshProbabilities;
        if (isKeyFrame)
        {
            refreshProbabilities = header.ReadBit();
        }
        else
        {
            refreshGolden = header.ReadBit();
            refreshAlternate = header.ReadBit();
            copyToGolden = refreshGolden ? 0 : header.ReadLiteral(2);
            copyToAlternate = refreshAlternate ? 0 : header.ReadLiteral(2);
            _signBias[GoldenFrame] = header.ReadBit();
            _signBias[AlternateFrame] = header.ReadBit();
            refreshProbabilities = header.ReadBit();
            refreshLast = header.ReadBit();
        }

        var savedProbabilities = refreshProbabilities ? null : _probabilities.Clone();
        var updates = Vp8Tables.TokenUpdateProbabilities;
        for (var i = 0; i < _probabilities.Tokens.Length; i++)
        {
            if (header.ReadBool(updates[i]))
            {
                _probabilities.Tokens[i] = (byte)header.ReadLiteral(8);
            }
        }

        var modes = new ModeHeader { IsKeyFrame = isKeyFrame, UpdateSegmentMap = updateSegmentMap, SkipProbability = header.ReadBit() ? header.ReadLiteral(8) : null };
        if (!isKeyFrame)
        {
            modes.IntraProbability = header.ReadLiteral(8);
            modes.LastProbability = header.ReadLiteral(8);
            modes.GoldenProbability = header.ReadLiteral(8);
            UpdateModeProbabilities(header);
        }

        _current = new Frame(_macroblockColumns * 16, _macroblockRows * 16);
        _aboveNonZero.AsSpan().Clear();
        for (var row = 0; row < _macroblockRows; row++)
        {
            _leftNonZero.AsSpan().Clear();
            var tokens = partitions[row % partitions.Length];
            for (var column = 0; column < _macroblockColumns; column++)
            {
                ReadModes(header, modes, row, column);
                var macroblock = GetMacroblock(row, column);
                ReadCoefficients(tokens, macroblock, column, quantizers[_segmentationEnabled ? macroblock.Segment : 0]);
                if (macroblock.ReferenceFrame == IntraFrame)
                {
                    PredictIntra(macroblock, row, column);
                }
                else
                {
                    PredictInter(macroblock, row, column);
                }
            }
        }

        // The decoder reads zeros after the end of a partition: a truncated frame must not be output
        if (header.IsTruncated || Array.Exists(partitions, partition => partition.IsTruncated))
            throw new InvalidDataException("The VP8 frame is truncated");

        if (filterLevel > 0)
        {
            FilterFrame(simpleFilter, filterLevel, sharpness, isKeyFrame);
        }

        // The reference frames (section 9.7): a buffer is copied before the buffers are refreshed
        var (golden, alternate) = (_references[GoldenFrame], _references[AlternateFrame]);
        _references[GoldenFrame] = refreshGolden ? _current : copyToGolden switch { 1 => _references[LastFrame], 2 => alternate, _ => golden };
        _references[AlternateFrame] = refreshAlternate ? _current : copyToAlternate switch { 1 => _references[LastFrame], 2 => golden, _ => alternate };
        if (refreshLast)
        {
            _references[LastFrame] = _current;
        }

        if (savedProbabilities is not null)
        {
            _probabilities = savedProbabilities;
        }

        return isShown;
    }

    /// <summary>Returns the pixels of the last decoded frame (RGBX, BT.601 limited range, nearest chroma sample).</summary>
    public byte[] GetPixels()
    {
        var pixels = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var luma = 1.164 * (_current.Planes[0][(y * _current.Width) + x] - 16);
                var chroma = ((y / 2) * (_current.Width / 2)) + (x / 2);
                var u = _current.Planes[1][chroma] - 128;
                var v = _current.Planes[2][chroma] - 128;
                var offset = ((y * Width) + x) * 4;
                pixels[offset] = Clamp((int)Math.Round(luma + (1.596 * v), MidpointRounding.AwayFromZero));
                pixels[offset + 1] = Clamp((int)Math.Round(luma - (0.392 * u) - (0.813 * v), MidpointRounding.AwayFromZero));
                pixels[offset + 2] = Clamp((int)Math.Round(luma + (2.017 * u), MidpointRounding.AwayFromZero));
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }

    /// <summary>Returns the samples of a plane of the last decoded frame (whole macroblocks).</summary>
    public byte[] GetPlane(int plane) => _current.Planes[plane];

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    /// <summary>The macroblock at a position; the ones around the frame are intra macroblocks without coefficients.</summary>
    private Macroblock GetMacroblock(int row, int column) => _macroblocks[((row + 1) * (_macroblockColumns + 2)) + column + 1];

    private void Start(int width, int height)
    {
        if (width == 0 || height == 0)
            throw new InvalidDataException("The VP8 frame is empty");

        (Width, Height) = (width, height);
        _macroblockColumns = (width + 15) / 16;
        _macroblockRows = (height + 15) / 16;
        _segments = new byte[_macroblockColumns * _macroblockRows];
        _aboveNonZero = new byte[_macroblockColumns * 9];
        _macroblocks = new Macroblock[(_macroblockColumns + 2) * (_macroblockRows + 1)];
        for (var i = 0; i < _macroblocks.Length; i++)
        {
            _macroblocks[i] = new Macroblock();
        }

        // A key frame resets the state of the decoder (section 9.3 to 9.11)
        _probabilities = new Probabilities();
        _segmentationEnabled = false;
        _absoluteSegmentValues = false;
        _segmentQuantizers.AsSpan().Clear();
        _segmentFilterLevels.AsSpan().Clear();
        _referenceDeltas.AsSpan().Clear();
        _modeDeltas.AsSpan().Clear();
        _signBias.AsSpan().Clear();
    }

    private bool ReadSegmentation(BoolDecoder header)
    {
        _segmentationEnabled = header.ReadBit();
        if (!_segmentationEnabled)
            return false;

        var updateMap = header.ReadBit();
        if (header.ReadBit())
        {
            _absoluteSegmentValues = header.ReadBit();
            for (var i = 0; i < 4; i++)
            {
                _segmentQuantizers[i] = header.ReadBit() ? header.ReadSigned(7) : 0;
            }

            for (var i = 0; i < 4; i++)
            {
                _segmentFilterLevels[i] = header.ReadBit() ? header.ReadSigned(6) : 0;
            }
        }

        if (updateMap)
        {
            for (var i = 0; i < 3; i++)
            {
                _segmentProbabilities[i] = header.ReadBit() ? (byte)header.ReadLiteral(8) : (byte)255;
            }
        }

        return updateMap;
    }

    private void ReadFilterDeltas(BoolDecoder header)
    {
        _filterDeltasEnabled = header.ReadBit();
        if (!_filterDeltasEnabled || !header.ReadBit())
            return;

        for (var i = 0; i < 4; i++)
        {
            _referenceDeltas[i] = header.ReadBit() ? header.ReadSigned(6) : _referenceDeltas[i];
        }

        for (var i = 0; i < 4; i++)
        {
            _modeDeltas[i] = header.ReadBit() ? header.ReadSigned(6) : _modeDeltas[i];
        }
    }

    private static BoolDecoder[] ReadPartitions(ReadOnlyMemory<byte> data, int count)
    {
        var sizes = data.Span;
        var offset = 3 * (count - 1);
        if (sizes.Length < offset)
            throw new InvalidDataException("The partitions of the VP8 frame are truncated");

        var partitions = new BoolDecoder[count];
        for (var i = 0; i < count; i++)
        {
            var size = i == count - 1 ? sizes.Length - offset : sizes[i * 3] | (sizes[(i * 3) + 1] << 8) | (sizes[(i * 3) + 2] << 16);
            if (size > sizes.Length - offset)
                throw new InvalidDataException("A partition of the VP8 frame is truncated");

            partitions[i] = new BoolDecoder(data.Slice(offset, size));
            offset += size;
        }

        return partitions;
    }

    private Quantizer[] ReadQuantizers(BoolDecoder header)
    {
        var index = header.ReadLiteral(7);
        Span<int> deltas = stackalloc int[5];
        for (var i = 0; i < 5; i++)
        {
            deltas[i] = header.ReadBit() ? header.ReadSigned(4) : 0;
        }

        var quantizers = new Quantizer[4];
        for (var segment = 0; segment < 4; segment++)
        {
            var q = _segmentationEnabled ? (_absoluteSegmentValues ? _segmentQuantizers[segment] : index + _segmentQuantizers[segment]) : index;
            quantizers[segment] = new Quantizer(
                Dc(q + deltas[0]),
                Ac(q),
                Dc(q + deltas[1]) * 2,
                Math.Max(Ac(q + deltas[2]) * 155 / 100, 8),
                Math.Min(Dc(q + deltas[3]), 132),
                Ac(q + deltas[4]));
        }

        return quantizers;

        static int Dc(int q) => Vp8Tables.DcQuantizer[Math.Clamp(q, 0, 127)];
        static int Ac(int q) => Vp8Tables.AcQuantizer[Math.Clamp(q, 0, 127)];
    }

    private void UpdateModeProbabilities(BoolDecoder header)
    {
        if (header.ReadBit())
        {
            for (var i = 0; i < 4; i++)
            {
                _probabilities.YModes[i] = (byte)header.ReadLiteral(8);
            }
        }

        if (header.ReadBit())
        {
            for (var i = 0; i < 3; i++)
            {
                _probabilities.UVModes[i] = (byte)header.ReadLiteral(8);
            }
        }

        for (var i = 0; i < MvUpdateProbabilities.Length; i++)
        {
            if (header.ReadBool(MvUpdateProbabilities[i]))
            {
                var value = header.ReadLiteral(7);
                _probabilities.MotionVectors[i] = value == 0 ? (byte)1 : (byte)(value << 1);
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // The modes of the macroblocks (sections 10, 11 and 16)
    // ----------------------------------------------------------------------------------------------------------------

    private void ReadModes(BoolDecoder header, ModeHeader modes, int row, int column)
    {
        var macroblock = GetMacroblock(row, column);
        ref var segment = ref _segments[(row * _macroblockColumns) + column];
        if (modes.UpdateSegmentMap)
        {
            segment = (byte)header.ReadTree(SegmentTree, _segmentProbabilities);
        }

        macroblock.Segment = segment;
        macroblock.IsSkipped = modes.SkipProbability is { } skipProbability && header.ReadBool(skipProbability);
        macroblock.ReferenceFrame = IntraFrame;
        macroblock.MotionVectors.AsSpan().Clear();
        if (!modes.IsKeyFrame && header.ReadBool(modes.IntraProbability))
        {
            macroblock.ReferenceFrame = !header.ReadBool(modes.LastProbability) ? LastFrame : header.ReadBool(modes.GoldenProbability) ? AlternateFrame : GoldenFrame;
            ReadMotionVectors(header, macroblock, row, column);
            return;
        }

        macroblock.YMode = modes.IsKeyFrame
            ? header.ReadTree(KeyFrameYModeTree, Vp8Tables.KeyFrameYModeProbabilities)
            : header.ReadTree(YModeTree, _probabilities.YModes);
        if (macroblock.YMode == BPred)
        {
            var above = GetMacroblock(row - 1, column);
            var left = GetMacroblock(row, column - 1);
            for (var i = 0; i < 16; i++)
            {
                if (modes.IsKeyFrame)
                {
                    var aboveMode = i < 4 ? above.BModes[i + 12] : macroblock.BModes[i - 4];
                    var leftMode = i % 4 == 0 ? left.BModes[i + 3] : macroblock.BModes[i - 1];
                    macroblock.BModes[i] = header.ReadTree(BModeTree, Vp8Tables.KeyFrameBModeProbabilities.Slice(((aboveMode * 10) + leftMode) * 9, 9));
                }
                else
                {
                    macroblock.BModes[i] = header.ReadTree(BModeTree, DefaultBModeProbabilities);
                }
            }
        }
        else
        {
            // The block modes that the contexts of the next macroblocks read
            macroblock.BModes.AsSpan().Fill(macroblock.YMode switch { VPred => Vp8Tables.BVePred, HPred => Vp8Tables.BHePred, TmPred => Vp8Tables.BTmPred, _ => Vp8Tables.BDcPred });
        }

        macroblock.UVMode = header.ReadTree(UVModeTree, modes.IsKeyFrame ? Vp8Tables.KeyFrameUVModeProbabilities : _probabilities.UVModes);
    }

    private void ReadMotionVectors(BoolDecoder header, Macroblock macroblock, int row, int column)
    {
        // The vectors of the neighbors, and how many times they are used (section 16.3)
        Span<MotionVector> near = stackalloc MotionVector[4];
        Span<int> counts = stackalloc int[4];
        near.Clear();
        counts.Clear();
        var index = 0;
        Macroblock[] neighbors = [GetMacroblock(row - 1, column), GetMacroblock(row, column - 1), GetMacroblock(row - 1, column - 1)];
        ReadOnlySpan<int> weights = [2, 2, 1];
        for (var i = 0; i < 3; i++)
        {
            var neighbor = neighbors[i];
            if (neighbor.ReferenceFrame == IntraFrame)
                continue;

            var vector = neighbor.MotionVectors[15];
            if (vector == default)
            {
                counts[0] += weights[i];
                continue;
            }

            if (_signBias[neighbor.ReferenceFrame] != _signBias[macroblock.ReferenceFrame])
            {
                vector = new MotionVector(-vector.Row, -vector.Column);
            }

            if (index == 0 || vector != near[index])
            {
                near[++index] = vector;
            }

            counts[index] += weights[i];
        }

        // The three neighbors have different vectors: the last one may be the nearest one
        if (counts[3] > 0 && near[index] == near[1])
        {
            counts[1]++;
        }

        var splitCount = (neighbors[0].YMode == SplitMv && neighbors[0].ReferenceFrame != IntraFrame ? 2 : 0)
            + (neighbors[1].YMode == SplitMv && neighbors[1].ReferenceFrame != IntraFrame ? 2 : 0)
            + (neighbors[2].YMode == SplitMv && neighbors[2].ReferenceFrame != IntraFrame ? 1 : 0);
        counts[3] = splitCount;
        if (counts[2] > counts[1])
        {
            (counts[1], counts[2]) = (counts[2], counts[1]);
            (near[1], near[2]) = (near[2], near[1]);
        }

        if (counts[1] >= counts[0])
        {
            near[0] = near[1];
        }

        var best = ClampVector(near[0], row, column);
        ReadOnlySpan<byte> probabilities = [ModeContexts[counts[0]][0], ModeContexts[counts[1]][1], ModeContexts[counts[2]][2], ModeContexts[counts[3]][3]];
        macroblock.YMode = header.ReadTree(MvReferenceTree, probabilities);
        macroblock.UVMode = DcPred;
        macroblock.BModes.AsSpan().Clear();
        switch (macroblock.YMode)
        {
            case NearestMv:
                macroblock.MotionVectors.AsSpan().Fill(ClampVector(near[1], row, column));
                break;

            case NearMv:
                macroblock.MotionVectors.AsSpan().Fill(ClampVector(near[2], row, column));
                break;

            case NewMv:
                macroblock.MotionVectors.AsSpan().Fill(ReadVector(header, best));
                break;

            case SplitMv:
                ReadSplitVectors(header, macroblock, neighbors[0], neighbors[1], best);
                break;
        }
    }

    private void ReadSplitVectors(BoolDecoder header, Macroblock macroblock, Macroblock above, Macroblock left, MotionVector best)
    {
        var partition = SplitMvPartitions[header.ReadTree(SplitMvTree, SplitMvProbabilities)];
        for (var part = 0; part <= partition[15]; part++)
        {
            var block = Array.IndexOf(partition, (byte)part);
            var leftVector = block % 4 == 0 ? left.MotionVectors[block + 3] : macroblock.MotionVectors[block - 1];
            var aboveVector = block < 4 ? above.MotionVectors[block + 12] : macroblock.MotionVectors[block - 4];
            var context = leftVector == aboveVector ? (leftVector == default ? 4 : 3) : aboveVector == default ? 2 : leftVector == default ? 1 : 0;
            var vector = header.ReadTree(SubMvReferenceTree, SubMvReferenceProbabilities[context]) switch
            {
                Left4x4 => leftVector,
                Above4x4 => aboveVector,
                Zero4x4 => default,
                _ => ReadVector(header, best),
            };
            for (var i = 0; i < 16; i++)
            {
                if (partition[i] == part)
                {
                    macroblock.MotionVectors[i] = vector;
                }
            }
        }
    }

    private MotionVector ReadVector(BoolDecoder header, MotionVector best)
    {
        var row = ReadComponent(header, _probabilities.MotionVectors.AsSpan(0, 19));
        var column = ReadComponent(header, _probabilities.MotionVectors.AsSpan(19, 19));
        return new MotionVector(best.Row + row, best.Column + column);

        // Section 17.2: the units of the vectors are eighths of pixels, the encoded ones are quarters
        static int ReadComponent(BoolDecoder header, ReadOnlySpan<byte> probabilities)
        {
            const int Sign = 1;
            const int Short = 2;
            const int Long = 9;
            const int LongBits = 10;
            var value = 0;
            if (header.ReadBool(probabilities[0]))
            {
                for (var i = 0; i < 3; i++)
                {
                    value += header.ReadBool(probabilities[Long + i]) ? 1 << i : 0;
                }

                for (var i = LongBits - 1; i > 3; i--)
                {
                    value += header.ReadBool(probabilities[Long + i]) ? 1 << i : 0;
                }

                if ((value & 0xFFF0) == 0 || header.ReadBool(probabilities[Long + 3]))
                {
                    value += 8;
                }
            }
            else
            {
                value = header.ReadTree(SmallMvTree, probabilities.Slice(Short, 7));
            }

            return (value != 0 && header.ReadBool(probabilities[Sign]) ? -value : value) * 2;
        }
    }

    /// <summary>Clamps a vector so that the block it predicts from is at most one macroblock away from the frame.</summary>
    private MotionVector ClampVector(MotionVector vector, int row, int column)
        => new(
            Math.Clamp(vector.Row, -((row + 1) * 128), (_macroblockRows - row) * 128),
            Math.Clamp(vector.Column, -((column + 1) * 128), (_macroblockColumns - column) * 128));

    // ----------------------------------------------------------------------------------------------------------------
    // The coefficients (sections 13 and 14)
    // ----------------------------------------------------------------------------------------------------------------

    private void ReadCoefficients(BoolDecoder tokens, Macroblock macroblock, int column, Quantizer quantizer)
    {
        _coefficients.AsSpan().Clear();
        macroblock.HasCoefficients = false;
        var above = _aboveNonZero.AsSpan(column * 9, 9);
        var hasY2 = macroblock.YMode is not (BPred or SplitMv);
        if (macroblock.IsSkipped)
        {
            above[..8].Clear();
            _leftNonZero.AsSpan(0, 8).Clear();
            if (hasY2)
            {
                above[8] = 0;
                _leftNonZero[8] = 0;
            }

            return;
        }

        var lumaType = 3;
        if (hasY2)
        {
            var count = ReadBlock(tokens, 1, 0, above[8] + _leftNonZero[8], _coefficients.AsSpan(24 * 16, 16), quantizer.Y2Dc, quantizer.Y2Ac);
            above[8] = _leftNonZero[8] = count > 0 ? (byte)1 : (byte)0;
            macroblock.HasCoefficients |= count > 0;
            InverseWalshHadamard(_coefficients.AsSpan(24 * 16, 16), _coefficients);
            lumaType = 0;
        }

        for (var block = 0; block < 24; block++)
        {
            var isLuma = block < 16;
            var (contextColumn, contextRow) = isLuma ? (block % 4, block / 4) : (4 + ((block - 16) / 4 * 2) + (block % 2), 4 + ((block - 16) / 4 * 2) + (block / 2 % 2));
            var first = isLuma && hasY2 ? 1 : 0;
            var coefficients = _coefficients.AsSpan(block * 16, 16);
            var count = isLuma
                ? ReadBlock(tokens, lumaType, first, above[contextColumn] + _leftNonZero[contextRow], coefficients, quantizer.YDc, quantizer.YAc)
                : ReadBlock(tokens, 2, 0, above[contextColumn] + _leftNonZero[contextRow], coefficients, quantizer.UVDc, quantizer.UVAc);
            above[contextColumn] = _leftNonZero[contextRow] = count > first ? (byte)1 : (byte)0;
            macroblock.HasCoefficients |= count > first;
        }
    }

    /// <summary>Reads the tokens of a block, and returns the position after its last coefficient.</summary>
    private int ReadBlock(BoolDecoder tokens, int type, int first, int context, Span<short> coefficients, int dc, int ac)
    {
        var probabilities = _probabilities.Tokens.AsSpan(type * 8 * 3 * 11, 8 * 3 * 11);
        var position = first;
        var end = first;
        while (position < 16)
        {
            var p = probabilities.Slice(((Vp8Tables.Bands[position] * 3) + context) * 11, 11);

            // No end of block follows a zero
            if ((position == first || context != 0) && !tokens.ReadBool(p[0]))
                break;

            if (!tokens.ReadBool(p[1]))
            {
                context = 0;
                position++;
                continue;
            }

            int value;
            if (!tokens.ReadBool(p[2]))
            {
                value = 1;
            }
            else if (!tokens.ReadBool(p[3]))
            {
                value = !tokens.ReadBool(p[4]) ? 2 : tokens.ReadBool(p[5]) ? 4 : 3;
            }
            else if (!tokens.ReadBool(p[6]))
            {
                value = !tokens.ReadBool(p[7]) ? 5 + ReadExtra(tokens, [159]) : 7 + ReadExtra(tokens, [165, 145]);
            }
            else if (!tokens.ReadBool(p[8]))
            {
                value = !tokens.ReadBool(p[9]) ? 11 + ReadExtra(tokens, Vp8Tables.Cat3Probabilities) : 19 + ReadExtra(tokens, Vp8Tables.Cat4Probabilities);
            }
            else
            {
                value = !tokens.ReadBool(p[10]) ? 35 + ReadExtra(tokens, Vp8Tables.Cat5Probabilities) : 67 + ReadExtra(tokens, Vp8Tables.Cat6Probabilities);
            }

            context = value == 1 ? 1 : 2;
            coefficients[Vp8Tables.Zigzag[position]] = unchecked((short)((tokens.ReadBool(128) ? -value : value) * (position == 0 ? dc : ac)));
            position++;
            end = position;
        }

        // A block of zeros that has no end of block is as long as its zeros
        return position == 16 ? 16 : Math.Max(end, position);

        static int ReadExtra(BoolDecoder tokens, ReadOnlySpan<byte> probabilities)
        {
            var value = 0;
            foreach (var probability in probabilities)
            {
                value = (value << 1) | (tokens.ReadBool(probability) ? 1 : 0);
            }

            return value;
        }
    }

    /// <summary>Section 14.3: the DC coefficients of the luma blocks.</summary>
    private static void InverseWalshHadamard(ReadOnlySpan<short> input, short[] coefficients)
    {
        Span<int> temp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[12 + i];
            var b1 = input[4 + i] + input[8 + i];
            var c1 = input[4 + i] - input[8 + i];
            var d1 = input[i] - input[12 + i];
            temp[i] = a1 + b1;
            temp[4 + i] = c1 + d1;
            temp[8 + i] = a1 - b1;
            temp[12 + i] = d1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var row = temp.Slice(i * 4, 4);
            var a1 = row[0] + row[3];
            var b1 = row[1] + row[2];
            var c1 = row[1] - row[2];
            var d1 = row[0] - row[3];
            coefficients[((i * 4) + 0) * 16] = (short)((a1 + b1 + 3) >> 3);
            coefficients[((i * 4) + 1) * 16] = (short)((c1 + d1 + 3) >> 3);
            coefficients[((i * 4) + 2) * 16] = (short)((a1 - b1 + 3) >> 3);
            coefficients[((i * 4) + 3) * 16] = (short)((d1 - c1 + 3) >> 3);
        }
    }

    /// <summary>Section 14.4: adds the residue of a block to its prediction.</summary>
    private static void AddResidue(ReadOnlySpan<short> input, byte[] plane, int offset, int stride)
    {
        Span<int> temp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[8 + i];
            var b1 = input[i] - input[8 + i];
            var c1 = Multiply35468(input[4 + i]) - Multiply20091(input[12 + i]);
            var d1 = Multiply20091(input[4 + i]) + Multiply35468(input[12 + i]);
            temp[i] = a1 + d1;
            temp[12 + i] = a1 - d1;
            temp[4 + i] = b1 + c1;
            temp[8 + i] = b1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var row = temp.Slice(i * 4, 4);
            var a1 = row[0] + row[2];
            var b1 = row[0] - row[2];
            var c1 = Multiply35468(row[1]) - Multiply20091(row[3]);
            var d1 = Multiply20091(row[1]) + Multiply35468(row[3]);
            var pixels = plane.AsSpan(offset + (i * stride), 4);
            pixels[0] = Clamp(pixels[0] + ((a1 + d1 + 4) >> 3));
            pixels[3] = Clamp(pixels[3] + ((a1 - d1 + 4) >> 3));
            pixels[1] = Clamp(pixels[1] + ((b1 + c1 + 4) >> 3));
            pixels[2] = Clamp(pixels[2] + ((b1 - c1 + 4) >> 3));
        }

        static int Multiply20091(int value) => value + ((value * 20091) >> 16);
        static int Multiply35468(int value) => (value * 35468) >> 16;
    }

    private void AddResidues(int row, int column, bool luma)
    {
        for (var block = luma ? 0 : 16; block < 24; block++)
        {
            var coefficients = _coefficients.AsSpan(block * 16, 16);
            if (!coefficients.ContainsAnyExcept((short)0))
                continue;

            if (block < 16)
            {
                AddResidue(coefficients, _current.Planes[0], (((row * 16) + (block / 4 * 4)) * _current.Width) + (column * 16) + (block % 4 * 4), _current.Width);
            }
            else
            {
                var plane = block < 20 ? 1 : 2;
                AddResidue(coefficients, _current.Planes[plane], (((row * 8) + (block / 2 % 2 * 4)) * (_current.Width / 2)) + (column * 8) + (block % 2 * 4), _current.Width / 2);
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // The intra prediction (section 12)
    // ----------------------------------------------------------------------------------------------------------------

    private void PredictIntra(Macroblock macroblock, int row, int column)
    {
        if (macroblock.YMode == BPred)
        {
            PredictBlocks(macroblock, row, column);
        }
        else
        {
            PredictPlane(0, 16, macroblock.YMode, row, column);
        }

        PredictPlane(1, 8, macroblock.UVMode, row, column);
        PredictPlane(2, 8, macroblock.UVMode, row, column);
        AddResidues(row, column, luma: macroblock.YMode != BPred);
    }

    /// <summary>The pixel of a plane, or the one of its border: 127 above the frame, 129 on its left.</summary>
    private int GetPixel(int plane, int x, int y)
    {
        var width = plane == 0 ? _current.Width : _current.Width / 2;
        return y < 0 ? 127 : x < 0 ? 129 : _current.Planes[plane][(y * width) + x];
    }

    private void PredictPlane(int plane, int size, int mode, int row, int column)
    {
        var width = plane == 0 ? _current.Width : _current.Width / 2;
        var (x0, y0) = (column * size, row * size);
        Span<int> above = stackalloc int[size];
        Span<int> left = stackalloc int[size];
        for (var i = 0; i < size; i++)
        {
            above[i] = GetPixel(plane, x0 + i, y0 - 1);
            left[i] = GetPixel(plane, x0 - 1, y0 + i);
        }

        var corner = GetPixel(plane, x0 - 1, y0 - 1);
        var dc = 128;
        if (mode == DcPred && (row > 0 || column > 0))
        {
            // The DC prediction only uses the edges that are in the frame
            var sum = 0;
            for (var i = 0; i < size; i++)
            {
                sum += (row > 0 ? above[i] : 0) + (column > 0 ? left[i] : 0);
            }

            var count = row > 0 && column > 0 ? size * 2 : size;
            dc = (sum + (count / 2)) / count;
        }

        for (var y = 0; y < size; y++)
        {
            var target = _current.Planes[plane].AsSpan(((y0 + y) * width) + x0, size);
            for (var x = 0; x < size; x++)
            {
                target[x] = Clamp(mode switch
                {
                    VPred => above[x],
                    HPred => left[y],
                    TmPred => left[y] + above[x] - corner,
                    _ => dc,
                });
            }
        }
    }

    private void PredictBlocks(Macroblock macroblock, int row, int column)
    {
        // The edge of a block: 4 pixels on its left (from the bottom), the corner, 8 pixels above (and above on the right)
        Span<int> edge = stackalloc int[13];
        Span<int> aboveRight = stackalloc int[4];
        for (var i = 0; i < 4; i++)
        {
            // The pixels above and on the right of the macroblock are the ones of the row of macroblocks above
            aboveRight[i] = row > 0 && column == _macroblockColumns - 1 ? GetPixel(0, (column * 16) + 15, (row * 16) - 1) : GetPixel(0, (column * 16) + 16 + i, (row * 16) - 1);
        }

        for (var block = 0; block < 16; block++)
        {
            var (x0, y0) = ((column * 16) + (block % 4 * 4), (row * 16) + (block / 4 * 4));
            for (var i = 0; i < 4; i++)
            {
                edge[3 - i] = GetPixel(0, x0 - 1, y0 + i);
                edge[5 + i] = GetPixel(0, x0 + i, y0 - 1);
                edge[9 + i] = block % 4 == 3 ? aboveRight[i] : GetPixel(0, x0 + 4 + i, y0 - 1);
            }

            edge[4] = GetPixel(0, x0 - 1, y0 - 1);
            PredictBlock(macroblock.BModes[block], edge, _current.Planes[0].AsSpan((y0 * _current.Width) + x0), _current.Width);
            var coefficients = _coefficients.AsSpan(block * 16, 16);
            if (coefficients.ContainsAnyExcept((short)0))
            {
                AddResidue(coefficients, _current.Planes[0], (y0 * _current.Width) + x0, _current.Width);
            }
        }
    }

    private static void PredictBlock(int mode, ReadOnlySpan<int> edge, Span<byte> target, int stride)
    {
        var e = edge;
        var above = edge[5..];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                target[(y * stride) + x] = mode switch
                {
                    Vp8Tables.BDcPred => (byte)((e[0] + e[1] + e[2] + e[3] + above[0] + above[1] + above[2] + above[3] + 4) >> 3),
                    Vp8Tables.BTmPred => Clamp(e[3 - y] + above[x] - e[4]),
                    Vp8Tables.BVePred => Average3(e, 5 + x),
                    Vp8Tables.BHePred => y == 3 ? (byte)((e[1] + (3 * e[0]) + 2) >> 2) : Average3(e, 3 - y),
                    Vp8Tables.BLdPred => x + y == 6 ? (byte)((above[6] + (3 * above[7]) + 2) >> 2) : Average3(e, 6 + x + y),
                    Vp8Tables.BRdPred => Average3(e, 4 + x - y),
                    Vp8Tables.BVrPred => ((2 * x) - y) switch
                    {
                        -3 => Average3(e, 2),
                        -2 => Average3(e, 3),
                        -1 => Average3(e, 4),
                        var z when z % 2 == 0 => Average2(e, 4 + (z / 2)),
                        var z => Average3(e, 4 + ((z + 1) / 2)),
                    },
                    Vp8Tables.BVlPred => (x, y) switch
                    {
                        (3, 2) => Average3(e, 10),
                        (3, 3) => Average3(e, 11),
                        _ when y % 2 == 0 => Average2(e, 5 + x + (y / 2)),
                        _ => Average3(e, 6 + x + (y / 2)),
                    },
                    Vp8Tables.BHdPred => ((2 * y) - x) switch
                    {
                        -3 => Average3(e, 6),
                        -2 => Average3(e, 5),
                        -1 => Average3(e, 4),
                        var z when z % 2 == 0 => Average2(e, 3 - (z / 2)),
                        var z => Average3(e, 3 - (z / 2)),
                    },
                    _ => (x + (2 * y)) switch
                    {
                        > 5 => (byte)e[0],
                        5 => (byte)((e[1] + (3 * e[0]) + 2) >> 2),
                        var z when z % 2 == 0 => Average2(e, 2 - (z / 2)),
                        var z => Average3(e, 2 - (z / 2)),
                    },
                };
            }
        }

        static byte Average2(ReadOnlySpan<int> edge, int index) => (byte)((edge[index] + edge[index + 1] + 1) >> 1);
        static byte Average3(ReadOnlySpan<int> edge, int index) => (byte)((edge[index - 1] + (2 * edge[index]) + edge[index + 1] + 2) >> 2);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // The inter prediction (section 18)
    // ----------------------------------------------------------------------------------------------------------------

    private void PredictInter(Macroblock macroblock, int row, int column)
    {
        var reference = _references[macroblock.ReferenceFrame] ?? throw new InvalidDataException("The VP8 inter frame has no reference frame");
        if (macroblock.YMode != SplitMv)
        {
            var vector = macroblock.MotionVectors[0];
            PredictRectangle(reference, 0, column * 16, row * 16, 16, vector);

            // The chroma vectors are the halves of the luma ones, rounded away from zero
            var chroma = new MotionVector(Halve(vector.Row), Halve(vector.Column));
            PredictRectangle(reference, 1, column * 8, row * 8, 8, chroma);
            PredictRectangle(reference, 2, column * 8, row * 8, 8, chroma);
        }
        else
        {
            for (var block = 0; block < 16; block++)
            {
                PredictRectangle(reference, 0, (column * 16) + (block % 4 * 4), (row * 16) + (block / 4 * 4), 4, macroblock.MotionVectors[block]);
            }

            for (var block = 0; block < 4; block++)
            {
                // The vector of a chroma block is the average of the ones of its 4 luma blocks
                var first = (block / 2 * 8) + (block % 2 * 2);
                var vectors = macroblock.MotionVectors;
                var chroma = new MotionVector(
                    Average(vectors[first].Row + vectors[first + 1].Row + vectors[first + 4].Row + vectors[first + 5].Row),
                    Average(vectors[first].Column + vectors[first + 1].Column + vectors[first + 4].Column + vectors[first + 5].Column));
                PredictRectangle(reference, 1, (column * 8) + (block % 2 * 4), (row * 8) + (block / 2 * 4), 4, chroma);
                PredictRectangle(reference, 2, (column * 8) + (block % 2 * 4), (row * 8) + (block / 2 * 4), 4, chroma);
            }
        }

        AddResidues(row, column, luma: true);

        static int Average(int sum) => (sum + (sum < 0 ? -4 : 4)) / 8;
        static int Halve(int value) => (value + (value < 0 ? -1 : 1)) / 2;
    }

    /// <summary>Predicts a square block from a reference frame; the pixels outside of the frame are the ones of its edges.</summary>
    private void PredictRectangle(Frame reference, int plane, int x0, int y0, int size, MotionVector vector)
    {
        var width = plane == 0 ? reference.Width : reference.Width / 2;
        var height = plane == 0 ? reference.Height : reference.Height / 2;
        var source = reference.Planes[plane];
        var fullPixel = _version == 3 && plane != 0;
        var fractionX = fullPixel ? 0 : vector.Column & 7;
        var fractionY = fullPixel ? 0 : vector.Row & 7;
        var (sourceX, sourceY) = (x0 + (vector.Column >> 3), y0 + (vector.Row >> 3));

        // The horizontal filter, on the rows that the vertical one reads
        Span<int> rows = stackalloc int[(size + 5) * size];
        for (var y = 0; y < size + 5; y++)
        {
            var sourceRow = source.AsSpan(Math.Clamp(sourceY + y - 2, 0, height - 1) * width, width);
            for (var x = 0; x < size; x++)
            {
                var sum = 64;
                if (_version == 0)
                {
                    var filter = SixTapFilters[fractionX];
                    for (var tap = 0; tap < 6; tap++)
                    {
                        sum += filter[tap] == 0 ? 0 : filter[tap] * sourceRow[Math.Clamp(sourceX + x + tap - 2, 0, width - 1)];
                    }
                }
                else
                {
                    sum += ((8 - fractionX) * 16 * sourceRow[Math.Clamp(sourceX + x, 0, width - 1)]) + (fractionX * 16 * sourceRow[Math.Clamp(sourceX + x + 1, 0, width - 1)]);
                }

                rows[(y * size) + x] = Clamp(sum >> 7);
            }
        }

        for (var y = 0; y < size; y++)
        {
            var target = _current.Planes[plane].AsSpan(((y0 + y) * width) + x0, size);
            for (var x = 0; x < size; x++)
            {
                var sum = 64;
                if (_version == 0)
                {
                    var filter = SixTapFilters[fractionY];
                    for (var tap = 0; tap < 6; tap++)
                    {
                        sum += filter[tap] * rows[((y + tap) * size) + x];
                    }
                }
                else
                {
                    sum += ((8 - fractionY) * 16 * rows[((y + 2) * size) + x]) + (fractionY * 16 * rows[((y + 3) * size) + x]);
                }

                target[x] = Clamp(sum >> 7);
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // The loop filter (section 15)
    // ----------------------------------------------------------------------------------------------------------------

    private void FilterFrame(bool simple, int frameLevel, int sharpness, bool isKeyFrame)
    {
        for (var row = 0; row < _macroblockRows; row++)
        {
            for (var column = 0; column < _macroblockColumns; column++)
            {
                var macroblock = GetMacroblock(row, column);
                var level = GetFilterLevel(macroblock, frameLevel);
                if (level == 0)
                    continue;

                var interior = level >> (sharpness > 4 ? 2 : sharpness > 0 ? 1 : 0);
                if (sharpness > 0)
                {
                    interior = Math.Min(interior, 9 - sharpness);
                }

                interior = Math.Max(interior, 1);
                var threshold = isKeyFrame ? (level >= 40 ? 2 : level >= 15 ? 1 : 0) : (level >= 40 ? 3 : level >= 20 ? 2 : level >= 15 ? 1 : 0);
                var edgeLimit = ((level + 2) * 2) + interior;
                var innerLimit = (level * 2) + interior;
                var hasInnerEdges = macroblock.HasCoefficients || macroblock.YMode is BPred or SplitMv;
                for (var plane = 0; plane < (simple ? 1 : 3); plane++)
                {
                    var size = plane == 0 ? 16 : 8;
                    var stride = plane == 0 ? _current.Width : _current.Width / 2;
                    var pixels = _current.Planes[plane];
                    var offset = (row * size * stride) + (column * size);
                    if (column > 0)
                    {
                        FilterEdge(pixels, offset, 1, stride, size, simple, isMacroblockEdge: true, edgeLimit, interior, threshold);
                    }

                    for (var x = 4; hasInnerEdges && x < size; x += 4)
                    {
                        FilterEdge(pixels, offset + x, 1, stride, size, simple, isMacroblockEdge: false, innerLimit, interior, threshold);
                    }

                    if (row > 0)
                    {
                        FilterEdge(pixels, offset, stride, 1, size, simple, isMacroblockEdge: true, edgeLimit, interior, threshold);
                    }

                    for (var y = 4; hasInnerEdges && y < size; y += 4)
                    {
                        FilterEdge(pixels, offset + (y * stride), stride, 1, size, simple, isMacroblockEdge: false, innerLimit, interior, threshold);
                    }
                }
            }
        }
    }

    private int GetFilterLevel(Macroblock macroblock, int frameLevel)
    {
        var level = frameLevel;
        if (_segmentationEnabled)
        {
            level = Math.Clamp(_absoluteSegmentValues ? _segmentFilterLevels[macroblock.Segment] : level + _segmentFilterLevels[macroblock.Segment], 0, 63);
        }

        if (!_filterDeltasEnabled)
            return level;

        level += _referenceDeltas[macroblock.ReferenceFrame];
        if (macroblock.ReferenceFrame == IntraFrame)
        {
            level += macroblock.YMode == BPred ? _modeDeltas[0] : 0;
        }
        else
        {
            level += macroblock.YMode switch { ZeroMv => _modeDeltas[1], SplitMv => _modeDeltas[3], _ => _modeDeltas[2] };
        }

        return Math.Clamp(level, 0, 63);
    }

    private static void FilterEdge(byte[] pixels, int offset, int step, int stride, int length, bool simple, bool isMacroblockEdge, int edgeLimit, int interior, int threshold)
    {
        for (var i = 0; i < length; i++, offset += stride)
        {
            int p1 = pixels[offset - (2 * step)], p0 = pixels[offset - step], q0 = pixels[offset], q1 = pixels[offset + step];
            if ((Math.Abs(p0 - q0) * 2) + (Math.Abs(p1 - q1) >> 1) > edgeLimit)
                continue;

            if (simple)
            {
                ApplyCommonFilter(pixels, offset, step, useOuterTaps: true);
                continue;
            }

            int p3 = pixels[offset - (4 * step)], p2 = pixels[offset - (3 * step)], q2 = pixels[offset + (2 * step)], q3 = pixels[offset + (3 * step)];
            if (Math.Abs(p3 - p2) > interior || Math.Abs(p2 - p1) > interior || Math.Abs(p1 - p0) > interior || Math.Abs(q1 - q0) > interior || Math.Abs(q2 - q1) > interior || Math.Abs(q3 - q2) > interior)
                continue;

            var highVariance = Math.Abs(p1 - p0) > threshold || Math.Abs(q1 - q0) > threshold;
            if (!isMacroblockEdge)
            {
                var a = ApplyCommonFilter(pixels, offset, step, highVariance);
                if (!highVariance)
                {
                    a = (a + 1) >> 1;
                    pixels[offset + step] = ToPixel(ToSigned(q1) - a);
                    pixels[offset - (2 * step)] = ToPixel(ToSigned(p1) + a);
                }
            }
            else if (highVariance)
            {
                ApplyCommonFilter(pixels, offset, step, useOuterTaps: true);
            }
            else
            {
                var w = ClampSigned(ClampSigned(ToSigned(p1) - ToSigned(q1)) + (3 * (ToSigned(q0) - ToSigned(p0))));
                var a = ClampSigned(((27 * w) + 63) >> 7);
                pixels[offset] = ToPixel(ToSigned(q0) - a);
                pixels[offset - step] = ToPixel(ToSigned(p0) + a);
                a = ClampSigned(((18 * w) + 63) >> 7);
                pixels[offset + step] = ToPixel(ToSigned(q1) - a);
                pixels[offset - (2 * step)] = ToPixel(ToSigned(p1) + a);
                a = ClampSigned(((9 * w) + 63) >> 7);
                pixels[offset + (2 * step)] = ToPixel(ToSigned(q2) - a);
                pixels[offset - (3 * step)] = ToPixel(ToSigned(p2) + a);
            }
        }

        static int ApplyCommonFilter(byte[] pixels, int offset, int step, bool useOuterTaps)
        {
            var p0 = ToSigned(pixels[offset - step]);
            var q0 = ToSigned(pixels[offset]);
            var a = ClampSigned((useOuterTaps ? ClampSigned(ToSigned(pixels[offset - (2 * step)]) - ToSigned(pixels[offset + step])) : 0) + (3 * (q0 - p0)));
            var b = ClampSigned(a + 3) >> 3;
            a = ClampSigned(a + 4) >> 3;
            pixels[offset] = ToPixel(q0 - a);
            pixels[offset - step] = ToPixel(p0 + b);
            return a;
        }

        static int ToSigned(int value) => value - 128;
        static int ClampSigned(int value) => Math.Clamp(value, -128, 127);
        static byte ToPixel(int value) => (byte)(ClampSigned(value) + 128);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MotionVector(int Row, int Column);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Quantizer(int YDc, int YAc, int Y2Dc, int Y2Ac, int UVDc, int UVAc);

    private struct ModeHeader
    {
        public bool IsKeyFrame;
        public bool UpdateSegmentMap;
        public int? SkipProbability;
        public int IntraProbability;
        public int LastProbability;
        public int GoldenProbability;
    }

    private sealed class Macroblock
    {
        public int Segment;
        public int ReferenceFrame;
        public int YMode;
        public int UVMode;
        public bool IsSkipped;
        public bool HasCoefficients;

        public int[] BModes { get; } = new int[16];

        public MotionVector[] MotionVectors { get; } = new MotionVector[16];
    }

    private sealed class Frame(int width, int height)
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public byte[][] Planes { get; } = [new byte[width * height], new byte[width * height / 4], new byte[width * height / 4]];
    }

    /// <summary>The probabilities that persist between the frames.</summary>
    private sealed class Probabilities
    {
        public byte[] Tokens { get; private init; } = Vp8Tables.DefaultTokenProbabilities.ToArray();

        public byte[] YModes { get; private init; } = [.. DefaultYModeProbabilities];

        public byte[] UVModes { get; private init; } = [.. DefaultUVModeProbabilities];

        public byte[] MotionVectors { get; private init; } = [.. DefaultMvProbabilities];

        public Probabilities Clone() => new() { Tokens = [.. Tokens], YModes = [.. YModes], UVModes = [.. UVModes], MotionVectors = [.. MotionVectors] };
    }

    /// <summary>The boolean entropy decoder (section 7).</summary>
    private sealed class BoolDecoder
    {
        private readonly ReadOnlyMemory<byte> _data;
        private int _position;
        private uint _value;
        private uint _range = 255;
        private int _bitCount;

        public BoolDecoder(ReadOnlyMemory<byte> data)
        {
            _data = data;
            _value = (uint)(ReadByte() << 8) | ReadByte();
        }

        /// <summary>Whether more bytes were read than what the two-byte window of the decoder needs after the end of the data.</summary>
        public bool IsTruncated => _position > _data.Length + 2;

        public bool ReadBool(int probability)
        {
            var split = 1 + (((_range - 1) * (uint)probability) >> 8);
            var bigSplit = split << 8;
            var result = _value >= bigSplit;
            if (result)
            {
                _range -= split;
                _value -= bigSplit;
            }
            else
            {
                _range = split;
            }

            while (_range < 128)
            {
                _value <<= 1;
                _range <<= 1;
                if (++_bitCount == 8)
                {
                    _bitCount = 0;
                    _value |= ReadByte();
                }
            }

            return result;
        }

        public bool ReadBit() => ReadBool(128);

        public int ReadLiteral(int bits)
        {
            var value = 0;
            for (var i = 0; i < bits; i++)
            {
                value = (value << 1) | (ReadBit() ? 1 : 0);
            }

            return value;
        }

        public int ReadSigned(int bits)
        {
            var value = ReadLiteral(bits);
            return ReadBit() ? -value : value;
        }

        /// <summary>Reads a value of a tree: a node is the index of its two children, a leaf the opposite of its value.</summary>
        public int ReadTree(sbyte[] tree, ReadOnlySpan<byte> probabilities)
        {
            var index = 0;
            do
            {
                index = tree[index + (ReadBool(probabilities[index >> 1]) ? 1 : 0)];
            }
            while (index > 0);

            return -index;
        }

        private byte ReadByte()
        {
            var value = _position < _data.Length ? _data.Span[_position] : (byte)0;
            _position++;
            return value;
        }
    }
}
