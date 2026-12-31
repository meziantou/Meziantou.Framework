using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the three color channels of a frame coded with VarDCT (ISO/IEC 18181-1, annex I and sections C.4 to C.9): the
/// LF image (one value per block of 8x8 samples), the transform and the quantization of each block, the coefficients of
/// each pass, then the samples.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Channels: X, Y and B, in that order everywhere in this class (for a frame stored as YCbCr: Cb, Y, Cr). The bit stream
/// codes Y first, because the two others are predicted from it (chroma from luma).
/// </description></item>
/// <item><description>
/// Order of the calls: <see cref="ReadLfGlobal"/>; for each LF group <see cref="ReadLfCoefficients"/> then
/// <see cref="ReadHfMetadata"/>; <see cref="FinishLf"/>; <see cref="ReadHfGlobal"/>; <see cref="AllocateSamples"/>, unless
/// the groups are decoded by the copies of <see cref="CreateRowWorker"/>; then for each group
/// <see cref="BeginGroup"/>, <see cref="ReadGroupPass"/> for each pass, and <see cref="FinishGroup"/>. The coefficients
/// are only kept for the group that is being decoded.
/// </description></item>
/// <item><description>
/// The samples are float32 values computed in a fixed order of operations: the format defines them in real numbers, and
/// the reference decoders agree within rounding.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class JpegXlVarDctDecoder : IDisposable
{
    // The units (WorkBudget) of the coefficient orders of a frame that are not charged, per pixel: a frame that stores the
    // orders of the shapes of its transforms has some coefficients of each
    private const int FreeOrderUnitsPerPixel = 64;

    /// <summary>The side of a group of a VarDCT frame, in blocks.</summary>
    private const int GroupBlocks = JpegXlCoefficientContexts.GroupBlocks;

    /// <summary>The side of the rectangles that share the factors of the chroma from luma prediction, in blocks.</summary>
    private const int ColorTileBlocks = 8;

    private const int MaxQuantField = 256;
    private const int MaxBlockContexts = 16;
    private const int MaxLfAndQuantContexts = 64;
    private const int SharpnessCount = 8;

    /// <summary>The unit of the factors of the chroma from luma prediction of a frame that holds a recompressed JPEG file.</summary>
    private const float JpegColorScale = 1f / 84;

    /// <summary>The number that divides the inverse of the quantization values of a recompressed JPEG file: its samples have 8 bits, and its DCT is scaled by 8.</summary>
    private const float JpegQuantizationDenominator = 1f / (8 * 255);

    /// <summary>The number of fractional bits of the chroma from luma prediction of the coefficients of a JPEG file.</summary>
    private const int JpegChromaPrecision = 11;

    private const byte BlockEmpty = 0;
    private const byte BlockCovered = 1;
    private const byte BlockFirst = 2;

    private readonly JpegXlImageHeader _image;
    private readonly JpegXlFrameHeader _frame;
    private readonly WorkBudget _budget;
    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private readonly int _blocksWide;
    private readonly int _blocksHigh;
    private readonly int _tilesWide;
    private readonly int _tilesHigh;
    private readonly int[] _horizontalShift = new int[3];
    private readonly int[] _verticalShift = new int[3];
    private readonly bool _is444;
    private readonly bool _usesLfFrame;
    private readonly JpegXlImageBuffer? _lfFrame;
    private readonly bool _captureJpegCoefficients;

    // LfGlobal
    private readonly float[] _lfQuant = [1f / 4096, 1f / 512, 1f / 256];
    private readonly float[] _lfFactor = new float[3];
    private readonly int[][] _lfThresholds = [[], [], []];
    private int _globalScale;
    private uint[] _quantThresholds = [];
    private byte[] _blockContextMap = [.. JpegXlVarDctTables.DefaultBlockContextMap];
    private int _blockContextCount = 15;
    private int _lfContextCount = 1;
    private float _colorScale = 1f / 84;
    private float _baseCorrelationX;
    private float _baseCorrelationB = 1;
    private int _xFactorLf;
    private int _bFactorLf;

    // One value per block of the frame
    private readonly Av1PooledArray<float>?[] _lf = new Av1PooledArray<float>?[3];
    private Av1PooledArray<byte>? _lfIndex;
    private Av1PooledArray<byte>? _blockInfo;
    private Av1PooledArray<byte>? _sharpness;
    private Av1PooledArray<ushort>? _quantField;
    private Av1PooledArray<sbyte>? _xFromY;
    private Av1PooledArray<sbyte>? _bFromY;
    private int _largestTransformSize = 64;

    // HfGlobal
    private JpegXlDequantMatrices? _matrices;
    private JpegXlCoefficientOrders? _orders;
    private JpegXlEntropyCode?[] _codes = [];
    private int _presetCount = 1;

    // The group that is being decoded
    private readonly Av1PooledArray<float>?[] _planes = new Av1PooledArray<float>?[3];
    private Av1PooledArray<int>? _coefficients;
    private Av1PooledArray<int>? _blockOffsets;
    private Av1PooledArray<byte>? _nonZeros;

    // For each block of the group, in the coordinates of each channel, a bit per channel set when a pass gives it a
    // non-zero coefficient
    private Av1PooledArray<byte>? _codedChannels;
    private Av1PooledArray<float>? _work;

    // The rows of groups that receive the samples of the groups, instead of the planes of the frame (CreateRowWorker)
    private JpegXlRowPlanes? _rowPlanes;
    private int _groupX;
    private int _groupY;
    private int _groupWidth;
    private int _groupHeight;

    // A copy of the decoder that decodes groups next to others (CreateGroupWorker): it shares the state of the frame and
    // has its own memory for the group it decodes
    private bool _isWorker;

    /// <param name="image">The image header.</param>
    /// <param name="frame">The frame header.</param>
    /// <param name="lfFrame">The LF frame that holds the LF image of the frame, when the frame does not store it itself.</param>
    /// <param name="budget">The budget of the work that the input repeats.</param>
    /// <param name="scope">The scope of the samples and of the working memory.</param>
    /// <param name="cancellationToken">The token checked between rows and groups.</param>
    /// <param name="captureJpegCoefficients"><see langword="true"/> to keep the quantized coefficients of a frame that holds a recompressed JPEG file, instead of computing its samples.</param>
    public JpegXlVarDctDecoder(JpegXlImageHeader image, JpegXlFrameHeader frame, JpegXlImageBuffer? lfFrame, WorkBudget budget, AllocationScope scope, CancellationToken cancellationToken, bool captureJpegCoefficients = false)
    {
        _captureJpegCoefficients = captureJpegCoefficients;
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(scope);
        _image = image;
        _frame = frame;
        _lfFrame = lfFrame;
        _usesLfFrame = (frame.Flags & JpegXlFrameHeader.FlagUseLfFrame) != 0;
        if (_usesLfFrame && lfFrame is null)
            throw JpegXlFormat.Invalid("a frame takes its LF image from an LF frame that does not exist.");

        _budget = budget;
        _scope = scope;
        _cancellationToken = cancellationToken;

        // A channel that is not subsampled has the largest sampling factor of the frame
        ReadOnlySpan<int> horizontalFactors = [0, 1, 1, 0];
        ReadOnlySpan<int> verticalFactors = [0, 1, 0, 1];
        ReadOnlySpan<int> modes = [frame.ChromaSubsampling.First, frame.ChromaSubsampling.Second, frame.ChromaSubsampling.Third];
        var maxHorizontal = 0;
        var maxVertical = 0;
        foreach (var mode in modes)
        {
            maxHorizontal = Math.Max(maxHorizontal, horizontalFactors[mode]);
            maxVertical = Math.Max(maxVertical, verticalFactors[mode]);
        }

        for (var c = 0; c < 3; c++)
        {
            _horizontalShift[c] = maxHorizontal - horizontalFactors[modes[c]];
            _verticalShift[c] = maxVertical - verticalFactors[modes[c]];
        }

        // The channels of a frame are subsampled relatively to each other: a frame whose channels all have the same sampling
        // factors has none that is, whatever the factors (a JPEG file may declare the same factors for every component)
        _is444 = _horizontalShift.All(shift => shift == 0) && _verticalShift.All(shift => shift == 0);
        _blocksWide = (int)(((frame.CodedWidth + (8u << maxHorizontal) - 1) / (8u << maxHorizontal)) << maxHorizontal);
        _blocksHigh = (int)(((frame.CodedHeight + (8u << maxVertical) - 1) / (8u << maxVertical)) << maxVertical);
        _tilesWide = (_blocksWide + ColorTileBlocks - 1) / ColorTileBlocks;
        _tilesHigh = (_blocksHigh + ColorTileBlocks - 1) / ColorTileBlocks;
    }

    /// <summary>
    /// Gets the quantized coefficients of a frame that holds a recompressed JPEG file, when they are kept: for each channel
    /// (Cb, Y, Cr; or red, green, blue), the coefficients of each block in the order of the rows of a JPEG block.
    /// </summary>
    public JpegCoefficientStore? JpegCoefficients { get; private set; }

    /// <summary>Gets the quantization table of each channel of a frame that holds a recompressed JPEG file, in the order of the rows of a JPEG block.</summary>
    public ushort[][] JpegQuantization { get; } = [new ushort[64], new ushort[64], new ushort[64]];

    /// <summary>Gives the quantized coefficients to the caller, which disposes them.</summary>
    public JpegCoefficientStore DetachJpegCoefficients()
    {
        var store = JpegCoefficients ?? throw new InvalidOperationException("The coefficients were not kept.");
        JpegCoefficients = null;
        return store;
    }

    /// <summary>Decodes a Modular image that is stored in the frame with the given sub-bitstream index, and undoes its transforms.</summary>
    public delegate void ModularReader(JpegXlModularImage image, int streamIndex);

    /// <summary>Gets the width of the frame, in blocks of 8 samples.</summary>
    public int BlocksWide => _blocksWide;

    /// <summary>Gets the height of the frame, in blocks of 8 samples.</summary>
    public int BlocksHigh => _blocksHigh;

    /// <summary>Gets a value indicating whether no channel is subsampled.</summary>
    public bool Is444 => _is444;

    /// <summary>Gets the sharpness of the edge-preserving filter of each block of the frame, in rows of <see cref="BlocksWide"/> values.</summary>
    private ReadOnlySpan<byte> Sharpness => _sharpness is null ? default : _sharpness.Span[..(_blocksWide * _blocksHigh)];

    /// <summary>Gets the quantization factor of each block of the frame (1 to 256), in rows of <see cref="BlocksWide"/> values.</summary>
    private ReadOnlySpan<ushort> QuantField => _quantField is null ? default : _quantField.Span[..(_blocksWide * _blocksHigh)];

    /// <summary>Gets the quantization factor of the LF image.</summary>
    public int QuantLf { get; private set; }

    /// <summary>Gets the base factor of the prediction of X from Y.</summary>
    public float BaseCorrelationX => _baseCorrelationX;

    /// <summary>Gets the base factor of the prediction of B from Y.</summary>
    public float BaseCorrelationB => _baseCorrelationB;

    /// <summary>Gets the factors of the LF dequantization of the channels X, Y and B, which also scale the samples of a Modular frame stored in XYB.</summary>
    public ReadOnlySpan<float> LfQuant => _lfQuant;

    /// <summary>Gets the number of bits by which the samples of a channel (X, Y, B) are subsampled horizontally.</summary>
    public int GetHorizontalShift(int channel) => _horizontalShift[channel];

    /// <summary>Gets the number of bits by which the samples of a channel (X, Y, B) are subsampled vertically.</summary>
    public int GetVerticalShift(int channel) => _verticalShift[channel];

    /// <summary>Gets the width of the samples of a channel, a multiple of 8 that covers the frame.</summary>
    public int GetPlaneWidth(int channel) => (_blocksWide >> _horizontalShift[channel]) * 8;

    /// <summary>Gets the height of the samples of a channel, a multiple of 8 that covers the frame.</summary>
    public int GetPlaneHeight(int channel) => (_blocksHigh >> _verticalShift[channel]) * 8;

    /// <summary>Gets the samples of a channel (X, Y, B), in rows of <see cref="GetPlaneWidth"/> values.</summary>
    public Span<float> GetPlane(int channel) => _planes[channel]!.Span[..(GetPlaneWidth(channel) * GetPlaneHeight(channel))];

    /// <summary>Gives the samples of a channel to the caller, which disposes them.</summary>
    public Av1PooledArray<float> DetachPlane(int channel)
    {
        var plane = _planes[channel] ?? throw new InvalidOperationException("The channel was not decoded.");
        _planes[channel] = null;
        return plane;
    }

    /// <summary>
    /// Gives the LF image of a channel (X, Y, B) to the caller, which disposes it: one sample per block of 8x8 samples, in
    /// rows of <see cref="BlocksWide"/> values, once <see cref="FinishLf"/> has run. A block of a DCT of 8x8 samples whose
    /// other coefficients are zero has the samples of its LF value.
    /// </summary>
    public Av1PooledArray<float> DetachLf(int channel)
    {
        var lf = _lf[channel] ?? throw new InvalidOperationException("The LF image of the channel was not decoded.");
        _lf[channel] = null;
        return lf;
    }

    /// <summary>Reads the parameters of the LF dequantization, which every frame stores at the start of <c>LfGlobal</c>.</summary>
    public void ReadLfDequantization(JpegXlBitReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.ReadBool())
            return;

        for (var c = 0; c < 3; c++)
        {
            var value = reader.ReadF16() * (1f / 128);
            if (!(value >= 1e-8f) || !float.IsFinite(value))
                throw JpegXlFormat.Invalid("a factor of the LF dequantization is not valid.");

            _lfQuant[c] = value;
        }
    }

    /// <summary>Reads the part of <c>LfGlobal</c> that only a VarDCT frame has: the quantizer, the block contexts and the chroma from luma parameters.</summary>
    public void ReadLfGlobal(JpegXlBitReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _globalScale = (int)reader.ReadU32(1, 11, 2049, 11, 4097, 12, 8193, 16);
        QuantLf = (int)reader.ReadU32(16, 0, 1, 5, 1, 8, 1, 16);
        for (var c = 0; c < 3; c++)
        {
            _lfFactor[c] = _lfQuant[c] * (65536f / _globalScale / QuantLf);
        }

        if (!reader.ReadBool())
        {
            _lfContextCount = 1;
            for (var c = 0; c < 3; c++)
            {
                _lfThresholds[c] = new int[reader.ReadBits(4)];
                _lfContextCount *= _lfThresholds[c].Length + 1;
                for (var i = 0; i < _lfThresholds[c].Length; i++)
                {
                    _lfThresholds[c][i] = JpegXlBitReader.UnpackSigned(reader.ReadU32(0, 4, 16, 8, 272, 16, 65808, 32));
                }
            }

            _quantThresholds = new uint[reader.ReadBits(4)];
            for (var i = 0; i < _quantThresholds.Length; i++)
            {
                _quantThresholds[i] = reader.ReadU32(0, 2, 4, 3, 12, 5, 44, 8) + 1;
            }

            if (_lfContextCount * (_quantThresholds.Length + 1) > MaxLfAndQuantContexts)
                throw JpegXlFormat.Invalid("a frame has too many block contexts.");

            _blockContextMap = new byte[3 * JpegXlVarDctTables.OrderCount * _lfContextCount * (_quantThresholds.Length + 1)];
            _blockContextCount = JpegXlEntropyCode.ReadContextMap(reader, _blockContextMap, _scope);
            if (_blockContextCount > MaxBlockContexts)
                throw JpegXlFormat.Invalid("a frame has too many clusters of block contexts.");
        }

        if (!reader.ReadBool())
        {
            _colorScale = 1f / reader.ReadU32(84, 0, 256, 0, 2, 8, 258, 16);
            _baseCorrelationX = reader.ReadF16();
            _baseCorrelationB = reader.ReadF16();
            if (!(MathF.Abs(_baseCorrelationX) <= 4) || !(MathF.Abs(_baseCorrelationB) <= 4))
                throw JpegXlFormat.Invalid("a base correlation of the chroma from luma prediction is out of range.");

            _xFactorLf = (int)reader.ReadBits(8) - 128;
            _bFactorLf = (int)reader.ReadBits(8) - 128;
        }

        reader.EnsureNotOverrun();
        AllocateFrameArrays();
        if (_captureJpegCoefficients)
        {
            // The coefficients of a JPEG file are integers: nothing may be added to them that is not one
            if (_usesLfFrame || (_is444 && (_baseCorrelationX != 0 || _baseCorrelationB != 0 || _xFactorLf != 0 || _bFactorLf != 0 || _colorScale != JpegColorScale)))
                throw NotAJpegFrame();

            Span<int> blocksWide = [_blocksWide >> _horizontalShift[0], _blocksWide >> _horizontalShift[1], _blocksWide >> _horizontalShift[2]];
            Span<int> blocksHigh = [_blocksHigh >> _verticalShift[0], _blocksHigh >> _verticalShift[1], _blocksHigh >> _verticalShift[2]];
            JpegCoefficients = new JpegCoefficientStore(blocksWide, blocksHigh, _scope);
        }

        if (_usesLfFrame)
        {
            // The LF image is the samples of the LF frame, which has one sample per block
            var lfFrame = _lfFrame!;
            if (!_is444 || lfFrame.Width != _blocksWide || lfFrame.Height != _blocksHigh || lfFrame.ColorChannelCount != 3)
                throw JpegXlFormat.Invalid("a frame takes its LF image from an LF frame of another size.");

            for (var c = 0; c < 3; c++)
            {
                for (var y = 0; y < _blocksHigh; y++)
                {
                    lfFrame.GetRow(c, y).CopyTo(_lf[c]!.Span.Slice(y * _blocksWide, _blocksWide));
                }
            }
        }
    }

    /// <summary>Reads the LF coefficients of an LF group: a Modular image of three channels, Y first.</summary>
    /// <param name="reader">The reader, in the section of the LF group.</param>
    /// <param name="lfGroup">The index of the LF group.</param>
    /// <param name="readModular">Decodes the Modular image.</param>
    public void ReadLfCoefficients(JpegXlBitReader reader, int lfGroup, ModularReader readModular)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(readModular);
        if (_usesLfFrame)
            return;

        GetLfGroupRectangle(lfGroup, out var x0, out var y0, out var width, out var height);
        var extraPrecision = (int)reader.ReadBits(2);
        using var image = new JpegXlModularImage(_image.BitDepth.BitsPerSample);

        // The channels of the image: Y, X, B
        ReadOnlySpan<int> order = [1, 0, 2];
        foreach (var c in order)
        {
            image.AddChannel(width >> _horizontalShift[c], height >> _verticalShift[c], 0, 0);
        }

        readModular(image, 1 + lfGroup);
        if (image.Channels.Count != 3)
            throw JpegXlFormat.Invalid("the LF coefficients do not have three channels.");

        var scale = 1f / (1 << extraPrecision);
        for (var i = 0; i < 3; i++)
        {
            var c = order[i];
            var channel = image.Channels[i];
            var channelWidth = width >> _horizontalShift[c];
            var channelHeight = height >> _verticalShift[c];
            if (channel.Width != channelWidth || channel.Height != channelHeight)
                throw JpegXlFormat.Invalid("the LF coefficients do not have the size of their LF group.");

            if (JpegCoefficients is { } store)
            {
                // The LF value of a block is its DC coefficient
                if (extraPrecision != 0)
                    throw NotAJpegFrame();

                for (var y = 0; y < channelHeight; y++)
                {
                    var values = channel.GetRow(y);
                    for (var x = 0; x < channelWidth; x++)
                    {
                        if (values[x] is < short.MinValue or > short.MaxValue)
                            throw NotAJpegFrame();

                        store.GetBlock(c, (x0 >> _horizontalShift[c]) + x, (y0 >> _verticalShift[c]) + y)[0] = (short)values[x];
                    }
                }
            }

            var factor = _lfFactor[c] * scale;
            var stride = _blocksWide >> _horizontalShift[c];
            var target = _lf[c]!.Span;
            for (var y = 0; y < channelHeight; y++)
            {
                var source = channel.GetRow(y);
                var row = target.Slice((((y0 >> _verticalShift[c]) + y) * stride) + (x0 >> _horizontalShift[c]), channelWidth);
                for (var x = 0; x < channelWidth; x++)
                {
                    row[x] = source[x] * factor;
                }
            }
        }

        if (_is444)
        {
            // The LF of X and B are predicted from the one of Y
            var kx = _baseCorrelationX + (_xFactorLf * _colorScale);
            var kb = _baseCorrelationB + (_bFactorLf * _colorScale);
            for (var y = 0; y < height; y++)
            {
                var offset = ((y0 + y) * _blocksWide) + x0;
                var rowX = _lf[0]!.Span.Slice(offset, width);
                var rowY = _lf[1]!.Span.Slice(offset, width);
                var rowB = _lf[2]!.Span.Slice(offset, width);
                for (var x = 0; x < width; x++)
                {
                    rowX[x] += kx * rowY[x];
                    rowB[x] += kb * rowY[x];
                }
            }
        }

        if (_lfContextCount > 1)
        {
            // The context of the coefficients of a block depends on the range of its quantized LF values
            var lfIndex = _lfIndex!.Span;
            var channelX = image.Channels[1];
            var channelY = image.Channels[0];
            var channelB = image.Channels[2];
            for (var y = 0; y < height; y++)
            {
                var rowX = channelX.GetRow(y >> _verticalShift[0]);
                var rowY = channelY.GetRow(y >> _verticalShift[1]);
                var rowB = channelB.GetRow(y >> _verticalShift[2]);
                var row = lfIndex.Slice(((y0 + y) * _blocksWide) + x0, width);
                for (var x = 0; x < width; x++)
                {
                    var bucket = CountAbove(_lfThresholds[0], rowX[x >> _horizontalShift[0]]);
                    bucket = (bucket * (_lfThresholds[2].Length + 1)) + CountAbove(_lfThresholds[2], rowB[x >> _horizontalShift[2]]);
                    bucket = (bucket * (_lfThresholds[1].Length + 1)) + CountAbove(_lfThresholds[1], rowY[x >> _horizontalShift[1]]);
                    row[x] = (byte)bucket;
                }
            }
        }
    }

    /// <summary>
    /// Reads the HF metadata of an LF group: a Modular image that holds the factors of the chroma from luma prediction, the
    /// transform and the quantization factor of each block that starts a transform, and the sharpness of the
    /// edge-preserving filter. Several workers may read different LF groups at the same time (and their LF coefficients,
    /// <see cref="ReadLfCoefficients"/>): each one writes the blocks of its LF group only.
    /// </summary>
    public void ReadHfMetadata(JpegXlBitReader reader, int lfGroup, ModularReader readModular)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(readModular);
        GetLfGroupRectangle(lfGroup, out var x0, out var y0, out var width, out var height);
        var blockCount = (int)reader.ReadBits(JpegXlHybridUintConfig.CeilingLog2(width * height)) + 1;
        var tileX = x0 / ColorTileBlocks;
        var tileY = y0 / ColorTileBlocks;
        var tileWidth = (width + ColorTileBlocks - 1) / ColorTileBlocks;
        var tileHeight = (height + ColorTileBlocks - 1) / ColorTileBlocks;
        using var image = new JpegXlModularImage(_image.BitDepth.BitsPerSample);
        image.AddChannel(tileWidth, tileHeight, 3, 3);
        image.AddChannel(tileWidth, tileHeight, 3, 3);
        image.AddChannel(blockCount, 2, 0, 0);
        image.AddChannel(width, height, 0, 0);
        readModular(image, 1 + (2 * (int)_frame.LfGroupCount) + lfGroup);
        if (image.Channels.Count != 4
            || image.Channels[0].Width != tileWidth || image.Channels[0].Height != tileHeight
            || image.Channels[1].Width != tileWidth || image.Channels[1].Height != tileHeight
            || image.Channels[2].Width != blockCount || image.Channels[2].Height != 2
            || image.Channels[3].Width != width || image.Channels[3].Height != height)
        {
            throw JpegXlFormat.Invalid("the HF metadata do not have the size of their LF group.");
        }

        for (var y = 0; y < tileHeight; y++)
        {
            var sourceX = image.Channels[0].GetRow(y);
            var sourceB = image.Channels[1].GetRow(y);
            var targetX = _xFromY!.Span.Slice(((tileY + y) * _tilesWide) + tileX, tileWidth);
            var targetB = _bFromY!.Span.Slice(((tileY + y) * _tilesWide) + tileX, tileWidth);
            for (var x = 0; x < tileWidth; x++)
            {
                targetX[x] = (sbyte)Math.Clamp(sourceX[x], sbyte.MinValue, sbyte.MaxValue);
                targetB[x] = (sbyte)Math.Clamp(sourceB[x], sbyte.MinValue, sbyte.MaxValue);
            }
        }

        // The blocks are given in the order of the first block, in raster order, that no transform covers yet
        var transforms = image.Channels[2].GetRow(0);
        var factors = image.Channels[2].GetRow(1);
        var blockInfo = _blockInfo!.Span;
        var quantField = _quantField!.Span;
        var sharpness = _sharpness!.Span;
        var largestTransformSize = 0;
        var next = 0;
        for (var y = 0; y < height; y++)
        {
            var sourceSharpness = image.Channels[3].GetRow(y);
            for (var x = 0; x < width; x++)
            {
                if ((uint)sourceSharpness[x] >= SharpnessCount)
                    throw JpegXlFormat.Invalid("the sharpness of a block is out of range.");

                var position = ((y0 + y) * _blocksWide) + x0 + x;
                sharpness[position] = (byte)sourceSharpness[x];
                if (blockInfo[position] != BlockEmpty)
                    continue;

                if (next >= blockCount)
                    throw JpegXlFormat.Invalid("the HF metadata describe fewer transforms than the blocks need.");

                var transform = transforms[next];
                if ((uint)transform >= JpegXlVarDctTables.TransformCount)
                    throw JpegXlFormat.Invalid("a block has a transform that does not exist.");

                var blocksWide = JpegXlVarDctTables.BlocksWide[transform];
                var blocksHigh = JpegXlVarDctTables.BlocksHigh[transform];
                if (!_is444 && (blocksWide > 1 || blocksHigh > 1))
                    throw JpegXlFormat.Invalid("a transform of several blocks is used with subsampled channels.");

                // A transform stays in its group, and in the frame
                var blockX = x0 + x;
                var blockY = y0 + y;
                if (blockX + blocksWide > Math.Min(_blocksWide, ((blockX / GroupBlocks) + 1) * GroupBlocks)
                    || blockY + blocksHigh > Math.Min(_blocksHigh, ((blockY / GroupBlocks) + 1) * GroupBlocks))
                {
                    throw JpegXlFormat.Invalid("a transform crosses the boundary of its group.");
                }

                for (var by = 0; by < blocksHigh; by++)
                {
                    var row = blockInfo.Slice(((blockY + by) * _blocksWide) + blockX, blocksWide);
                    if (row.ContainsAnyExcept(BlockEmpty))
                        throw JpegXlFormat.Invalid("two transforms overlap.");

                    row.Fill(BlockCovered);
                }

                // Every block of the transform has its quantization factor, which the edge-preserving filter reads
                var factor = (ushort)(1 + Math.Clamp(factors[next], 0, MaxQuantField - 1));
                for (var by = 0; by < blocksHigh; by++)
                {
                    quantField.Slice(((blockY + by) * _blocksWide) + blockX, blocksWide).Fill(factor);
                }

                blockInfo[position] = (byte)(BlockFirst + transform);
                largestTransformSize = Math.Max(largestTransformSize, blocksWide * blocksHigh * 64);
                next++;
            }
        }

        // The LF groups may be read at the same time: the size is the largest one of all of them
        var current = Volatile.Read(ref _largestTransformSize);
        while (largestTransformSize > current)
        {
            current = Interlocked.CompareExchange(ref _largestTransformSize, largestTransformSize, current);
        }
    }

    /// <summary>
    /// Smooths the LF image once every LF group is read (section I.2.7): where a sample is close to the weighted average of
    /// its neighbors, compared with the quantization step, it is moved towards it. The border is kept. The three channels
    /// of a frame whose channels are not subsampled are smoothed together; the channels of another frame are smoothed one
    /// by one, each at its own size, as libjxl 0.13 and the other decoders do (the specification only describes the first
    /// case; libjxl writes the second one for a recompressed JPEG file with subsampled chroma since that version).
    /// </summary>
    public void FinishLf()
    {
        if ((_frame.Flags & JpegXlFrameHeader.FlagSkipAdaptiveLfSmoothing) != 0 || _usesLfFrame)
            return;

        if (_blocksWide <= 2 || _blocksHigh <= 2)
            return;

        if (_is444)
        {
            SmoothLf(firstChannel: 0, channelCount: 3, _blocksWide, _blocksHigh);
            return;
        }

        for (var c = 0; c < 3; c++)
        {
            SmoothLf(c, channelCount: 1, _blocksWide >> _horizontalShift[c], _blocksHigh >> _verticalShift[c]);
        }
    }

    /// <summary>Smooths channels of the LF image that have the same size: a sample moves less when the sample of any of them is far from the average of its neighbors.</summary>
    /// <param name="firstChannel">The first channel (X, Y, B).</param>
    /// <param name="channelCount">The number of channels.</param>
    /// <param name="width">The width of the channels, in blocks.</param>
    /// <param name="height">The height of the channels, in blocks.</param>
    private void SmoothLf(int firstChannel, int channelCount, int width, int height)
    {
        if (width <= 2 || height <= 2)
            return;

        // The filter reads the samples before they are smoothed: two rows of each channel are kept
        using var saved = Av1PooledArray<float>.Rent(_scope, 2L * channelCount * width, clear: false);
        using var gaps = Av1PooledArray<float>.Rent(_scope, width, clear: false);
        var gap = gaps.Span[..(width - 2)];
        for (var i = 0; i < channelCount; i++)
        {
            _lf[firstChannel + i]!.Span[..width].CopyTo(saved.Span.Slice(((i * 2) + 1) * width, width));
        }

        for (var y = 1; y < height - 1; y++)
        {
            if ((y & 63) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            // The saved rows alternate: the one of the row above, then the one of this row
            var above = (y & 1) != 0 ? 1 : 0;
            gap.Fill(0.5f);
            for (var i = 0; i < channelCount; i++)
            {
                var plane = _lf[firstChannel + i]!.Span;
                var row = plane.Slice(y * width, width);
                var middle = saved.Span.Slice(((i * 2) + (above ^ 1)) * width, width);
                row.CopyTo(middle);
                SmoothLfRow(saved.Span.Slice(((i * 2) + above) * width, width), middle, plane.Slice((y + 1) * width, width), _lfFactor[firstChannel + i], gap, row);
            }

            for (var i = 0; i < channelCount; i++)
            {
                BlendSmoothedLfRow(saved.Span.Slice(((i * 2) + (above ^ 1)) * width, width), gap, _lf[firstChannel + i]!.Span.Slice(y * width, width));
            }
        }
    }

    /// <summary>Smooths the samples of a row of an LF channel but the first and the last ones.</summary>
    /// <param name="top">The row above.</param>
    /// <param name="middle">The row.</param>
    /// <param name="bottom">The row below.</param>
    /// <param name="factor">The quantization step of the channel.</param>
    /// <param name="gaps">Keeps, for each smoothed sample, the largest change in steps of the channels.</param>
    /// <param name="output">Receives the smoothed samples, from the second one.</param>
    internal static void SmoothLfRow(ReadOnlySpan<float> top, ReadOnlySpan<float> middle, ReadOnlySpan<float> bottom, float factor, Span<float> gaps, Span<float> output)
    {
        const float SideWeight = 0.20345139757231578f;
        const float CornerWeight = 0.0334829185968739f;
        const float CenterWeight = 1f - (4f * (SideWeight + CornerWeight));

        var count = gaps.Length;
        if (top.Length < count + 2 || middle.Length < count + 2 || bottom.Length < count + 2 || output.Length < count + 2)
            throw new ArgumentOutOfRangeException(nameof(gaps));

        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= count - 4; x += 4)
            {
                var corners = Load(top, x) + Load(top, x + 2) + Load(bottom, x) + Load(bottom, x + 2);
                var center = Load(middle, x + 1);
                var sides = Load(middle, x) + Load(middle, x + 2) + Load(top, x + 1) + Load(bottom, x + 1);
                var smoothed = (corners * Vector128.Create(CornerWeight)) + ((sides * Vector128.Create(SideWeight)) + (center * Vector128.Create(CenterWeight)));
                var gap = Vector128.Max(Load(gaps, x), Vector128.Abs((center - smoothed) / Vector128.Create(factor)));
                gap.CopyTo(gaps.Slice(x, 4));
                smoothed.CopyTo(output.Slice(x + 1, 4));
            }
        }

        for (; x < count; x++)
        {
            var corners = top[x] + top[x + 2] + bottom[x] + bottom[x + 2];
            var sides = middle[x] + middle[x + 2] + top[x + 1] + bottom[x + 1];
            var smoothed = (corners * CornerWeight) + ((sides * SideWeight) + (middle[x + 1] * CenterWeight));
            gaps[x] = MathF.Max(gaps[x], MathF.Abs((middle[x + 1] - smoothed) / factor));
            output[x + 1] = smoothed;
        }

        static Vector128<float> Load(ReadOnlySpan<float> values, int index) => Vector128.Create(values.Slice(index, 4));
    }

    /// <summary>Moves the smoothed samples of a row back to their value, the more the larger the change of the channels is.</summary>
    /// <param name="middle">The row before it was smoothed.</param>
    /// <param name="gaps">The gaps computed by <see cref="SmoothLfRow"/> on all the channels.</param>
    /// <param name="output">The smoothed samples, from the second one.</param>
    internal static void BlendSmoothedLfRow(ReadOnlySpan<float> middle, ReadOnlySpan<float> gaps, Span<float> output)
    {
        middle = middle.Slice(1, gaps.Length);
        output = output.Slice(1, gaps.Length);
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= gaps.Length - 4; x += 4)
            {
                var factor = Vector128.Max(Vector128<float>.Zero, Vector128.Create(3f) - (Vector128.Create(4f) * Vector128.Create(gaps.Slice(x, 4))));
                var sample = Vector128.Create(middle.Slice(x, 4));
                var target = output.Slice(x, 4);
                (((Vector128.Create<float>(target) - sample) * factor) + sample).CopyTo(target);
            }
        }

        for (; x < gaps.Length; x++)
        {
            var factor = MathF.Max(0, 3f - (4f * gaps[x]));
            output[x] = ((output[x] - middle[x]) * factor) + middle[x];
        }
    }

    /// <summary>Reads <c>HfGlobal</c>: the dequantization matrices, the number of presets, then for each pass the coefficient orders and the entropy code of the coefficients.</summary>
    /// <param name="reader">The reader, in the section of <c>HfGlobal</c>.</param>
    /// <param name="readRawTable">Reads the Modular image of a quantization table stored by its values.</param>
    public void ReadHfGlobal(JpegXlBitReader reader, JpegXlDequantMatrices.RawTableReader readRawTable)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _matrices = JpegXlDequantMatrices.Read(reader, readRawTable, _scope);
        var groupCount = checked((int)_frame.GroupCount);
        _presetCount = (int)reader.ReadBits(JpegXlHybridUintConfig.CeilingLog2(groupCount)) + 1;
        reader.EnsureNotOverrun();

        _orders = new JpegXlCoefficientOrders(_frame.PassCount, _scope, new JpegXlWorkMeter(_budget, (long)_frame.CodedWidth * _frame.CodedHeight * FreeOrderUnitsPerPixel));
        _codes = new JpegXlEntropyCode?[_frame.PassCount];
        var contextCount = checked(JpegXlVarDctTables.ContextsPerBlockContext * _blockContextCount * _presetCount);
        for (var pass = 0; pass < _frame.PassCount; pass++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _orders.ReadPass(reader, pass);
            _codes[pass] = JpegXlEntropyCode.Read(reader, contextCount, _scope);
            reader.EnsureNotOverrun();
        }

        if (_captureJpegCoefficients)
        {
            // The quantization tables of the file, stored by their values: a table is the transposition of the one of JPEG
            if (!_matrices.TryGetRawTable(JpegXlVarDctTables.QuantTable[JpegXlVarDctTables.TransformDct8], out var tables, out var denominator) || MathF.Abs(denominator - JpegQuantizationDenominator) > 1e-6f)
                throw NotAJpegFrame();

            for (var c = 0; c < 3; c++)
            {
                for (var k = 0; k < 64; k++)
                {
                    var value = tables[c][k];
                    if (value is <= 0 or > ushort.MaxValue)
                        throw NotAJpegFrame();

                    JpegQuantization[c][((k & 7) * 8) + (k >> 3)] = (ushort)value;
                }
            }
        }
    }

    /// <summary>Rents the samples of the frame and the memory of the group that is decoded, once <see cref="ReadHfGlobal"/> has run.</summary>
    public void AllocateSamples()
    {
        if (!_captureJpegCoefficients)
        {
            for (var c = 0; c < 3; c++)
            {
                _planes[c] = Av1PooledArray<float>.Rent(_scope, (long)GetPlaneWidth(c) * GetPlaneHeight(c), clear: false);
            }
        }

        AllocateGroup();
    }

    /// <summary>
    /// Computes the tables that the groups read and that are computed on first use (the matrices and the orders of the
    /// transforms of the frame), so that several workers can decode groups (<see cref="CreateGroupWorker"/>).
    /// </summary>
    public void PrepareGroups()
    {
        Span<bool> used = stackalloc bool[JpegXlVarDctTables.TransformCount];
        foreach (var info in _blockInfo!.Span[..(_blocksWide * _blocksHigh)])
        {
            if (info >= BlockFirst)
            {
                used[info - BlockFirst] = true;
            }
        }

        for (var transform = 0; transform < used.Length; transform++)
        {
            if (!used[transform])
                continue;

            _matrices!.GetMatrix(JpegXlVarDctTables.QuantTable[transform]);
            for (var pass = 0; pass < _frame.PassCount; pass++)
            {
                for (var c = 0; c < 3; c++)
                {
                    _orders!.GetOrder(pass, JpegXlVarDctTables.Order[transform], c);
                }
            }
        }
    }

    /// <summary>
    /// Creates a worker that decodes groups (<see cref="BeginGroup"/>, <see cref="ReadGroupPass"/>, <see cref="FinishGroup"/>)
    /// next to the decoder and to other workers, once <see cref="PrepareGroups"/> is called: a copy that shares the state of
    /// the frame, whose planes it writes in the rectangle of its groups, and has its own memory for the group it decodes.
    /// Disposing it returns that memory only.
    /// </summary>
    public JpegXlVarDctDecoder CreateGroupWorker()
    {
        var worker = (JpegXlVarDctDecoder)MemberwiseClone();
        worker._isWorker = true;
        worker._coefficients = null;
        worker._blockOffsets = null;
        worker._nonZeros = null;
        worker._codedChannels = null;
        worker._work = null;
        try
        {
            worker.AllocateGroup();
            return worker;
        }
        catch
        {
            worker.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a worker (<see cref="CreateGroupWorker"/>) that writes the samples of its groups to <paramref name="planes"/>
    /// instead of the planes of the frame, whose channels are not subsampled.
    /// </summary>
    public JpegXlVarDctDecoder CreateRowWorker(JpegXlRowPlanes planes)
    {
        var worker = CreateGroupWorker();
        worker._rowPlanes = planes;
        return worker;
    }

    /// <summary>Creates the restoration filters of the rows that are written to <see cref="JpegXlRowPlanes"/>.</summary>
    public RowFilter CreateRowFilter() => new(this);

    /// <summary>Rents the memory of the group that is decoded.</summary>
    private void AllocateGroup()
    {
        _coefficients = Av1PooledArray<int>.Rent(_scope, 3L * GroupBlocks * GroupBlocks * 64, clear: false);
        _blockOffsets = Av1PooledArray<int>.Rent(_scope, GroupBlocks * GroupBlocks, clear: false);
        _nonZeros = Av1PooledArray<byte>.Rent(_scope, 3L * GroupBlocks * GroupBlocks, clear: false);
        _codedChannels = Av1PooledArray<byte>.Rent(_scope, GroupBlocks * GroupBlocks, clear: false);
        _work = Av1PooledArray<float>.Rent(_scope, (3L * _largestTransformSize) + JpegXlInverseTransform.ScratchLength, clear: false);
    }

    /// <summary>Starts a group: its coefficients are zero until its passes are read.</summary>
    public void BeginGroup(int group)
    {
        _groupX = (int)(group % _frame.GroupColumns) * GroupBlocks;
        _groupY = (int)(group / _frame.GroupColumns) * GroupBlocks;
        _groupWidth = Math.Min(GroupBlocks, _blocksWide - _groupX);
        _groupHeight = Math.Min(GroupBlocks, _blocksHigh - _groupY);
        _coefficients!.Span[..(3 * _groupWidth * _groupHeight * 64)].Clear();
        _codedChannels!.Span.Clear();

        // The coefficients of the transforms follow each other in the order of their first block
        var offsets = _blockOffsets!.Span;
        var blockInfo = _blockInfo!.Span;
        var offset = 0;
        for (var y = 0; y < _groupHeight; y++)
        {
            var row = blockInfo.Slice(((_groupY + y) * _blocksWide) + _groupX, _groupWidth);
            for (var x = 0; x < _groupWidth; x++)
            {
                if (row[x] < BlockFirst)
                {
                    if (row[x] == BlockEmpty)
                        throw JpegXlFormat.Invalid("a block has no transform.");

                    continue;
                }

                var transform = row[x] - BlockFirst;
                offsets[(y * GroupBlocks) + x] = offset;
                offset += JpegXlVarDctTables.BlocksWide[transform] * JpegXlVarDctTables.BlocksHigh[transform] * 64;
            }
        }
    }

    /// <summary>Reads the coefficients that a pass adds to the group that was begun (the start of a <c>PassGroup</c> section).</summary>
    public void ReadGroupPass(JpegXlBitReader reader, int pass)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var preset = (int)reader.ReadBits(JpegXlHybridUintConfig.CeilingLog2(_presetCount));
        if (preset >= _presetCount)
            throw JpegXlFormat.Invalid("a group uses a preset that does not exist.");

        var code = _codes[pass]!;
        var contextOffset = JpegXlVarDctTables.ContextsPerBlockContext * _blockContextCount * preset;
        var shift = _frame.PassShifts[pass];
        var groupArea = _groupWidth * _groupHeight * 64;
        var blockInfo = _blockInfo!.Span;
        var quantField = _quantField!.Span;
        var lfIndex = _lfIndex!.Span;
        var offsets = _blockOffsets!.Span;
        var coefficients = _coefficients!.Span;
        var nonZeros = _nonZeros!.Span;
        var codedChannels = _codedChannels!.Span;
        var orders = _orders!;
        var quantContextCount = _quantThresholds.Length + 1;
        using var decoder = new JpegXlEntropyDecoder(code, _scope);
        decoder.Begin(reader);

        // Y is coded first, then X and B
        ReadOnlySpan<int> channelOrder = [1, 0, 2];
        for (var y = 0; y < _groupHeight; y++)
        {
            if ((y & 7) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                reader.EnsureNotOverrun();
            }

            for (var x = 0; x < _groupWidth; x++)
            {
                var position = ((_groupY + y) * _blocksWide) + _groupX + x;
                if (blockInfo[position] < BlockFirst)
                    continue;

                var transform = blockInfo[position] - BlockFirst;
                var blocksWide = JpegXlVarDctTables.BlocksWide[transform];
                var blocksHigh = JpegXlVarDctTables.BlocksHigh[transform];
                var blockCount = blocksWide * blocksHigh;
                var logBlockCount = BitOperations.Log2((uint)blockCount);
                var size = blockCount * 64;
                var order = JpegXlVarDctTables.Order[transform];
                var quantIndex = CountAbove(_quantThresholds, quantField[position]);
                foreach (var c in channelOrder)
                {
                    var hs = _horizontalShift[c];
                    var vs = _verticalShift[c];
                    var cx = x >> hs;
                    var cy = y >> vs;
                    if ((cx << hs) != x || (cy << vs) != y)
                        continue;

                    // The block context: the channel (Y, X, B), the order, the range of the quantization factor and of the LF
                    var blockContext = _blockContextMap[JpegXlCoefficientContexts.GetBlockContextIndex(c, order, quantContextCount, quantIndex, _lfContextCount, lfIndex[position])];

                    // The number of non-zero coefficients is predicted from the blocks above and on the left, in the group
                    var channelNonZeros = nonZeros.Slice(c * GroupBlocks * GroupBlocks, GroupBlocks * GroupBlocks);
                    var index = (cy * GroupBlocks) + cx;
                    var predicted = JpegXlCoefficientContexts.PredictNonZeros(channelNonZeros, cx, cy);
                    var nonZeroContext = JpegXlCoefficientContexts.GetNonZeroContext(predicted, _blockContextCount, blockContext);
                    var nonZeroCount = (int)decoder.Read(reader, contextOffset + nonZeroContext);
                    if ((uint)nonZeroCount > (uint)(size - blockCount))
                        throw JpegXlFormat.Invalid("a block has more non-zero coefficients than coefficients.");

                    var stored = JpegXlCoefficientContexts.GetStoredNonZeros(nonZeroCount, blockCount, logBlockCount);
                    for (var by = 0; by < blocksHigh; by++)
                    {
                        channelNonZeros.Slice(index + (by * GroupBlocks), blocksWide).Fill(stored);
                    }

                    if (nonZeroCount == 0)
                        continue;

                    codedChannels[index] |= (byte)(1 << c);
                    var block = coefficients.Slice((c * groupArea) + offsets[(y * GroupBlocks) + x], size);
                    var coefficientOrder = orders.GetOrder(pass, order, c);
                    var coefficientContext = contextOffset + JpegXlCoefficientContexts.GetCoefficientContextOffset(_blockContextCount, blockContext);
                    var previous = JpegXlCoefficientContexts.GetInitialPrevious(nonZeroCount, size);
                    for (var k = blockCount; k < size && nonZeroCount != 0; k++)
                    {
                        // The contexts are defined for the counts a block can still hold
                        if (nonZeroCount > size - k)
                            throw JpegXlFormat.Invalid("a block has more non-zero coefficients left than coefficients.");

                        var context = coefficientContext + JpegXlCoefficientContexts.GetCoefficientContext(nonZeroCount, k, blockCount, logBlockCount, previous);
                        var value = decoder.Read(reader, context);
                        block[coefficientOrder[k]] += JpegXlBitReader.UnpackSigned(value) << shift;
                        previous = value != 0 ? 1 : 0;
                        nonZeroCount -= previous;
                    }

                    if (nonZeroCount != 0)
                        throw JpegXlFormat.Invalid("a block has fewer coefficients than its number of non-zero coefficients.");
                }
            }
        }

        reader.EnsureNotOverrun();
        decoder.EnsureFinalState();
    }

    /// <summary>
    /// Keeps the coefficients of the group that was begun, once its passes are read, as the coefficients of the JPEG file
    /// the frame holds: the transposition of each block, to which the prediction of the chroma from the luma is added with
    /// integers, as the encoder subtracted it.
    /// </summary>
    public void CaptureJpegGroup()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var store = JpegCoefficients ?? throw new InvalidOperationException("The coefficients are not kept.");
        var groupArea = _groupWidth * _groupHeight * 64;
        var blockInfo = _blockInfo!.Span;
        var offsets = _blockOffsets!.Span;
        var coefficients = _coefficients!.Span;
        Span<int> ratios = stackalloc int[64];
        for (var y = 0; y < _groupHeight; y++)
        {
            for (var x = 0; x < _groupWidth; x++)
            {
                var blockX = _groupX + x;
                var blockY = _groupY + y;
                var position = (blockY * _blocksWide) + blockX;
                if (blockInfo[position] != BlockFirst + JpegXlVarDctTables.TransformDct8)
                    throw NotAJpegFrame();

                var offset = offsets[(y * GroupBlocks) + x];
                var luma = coefficients.Slice(groupArea + offset, 64);
                for (var c = 0; c < 3; c++)
                {
                    var hs = _horizontalShift[c];
                    var vs = _verticalShift[c];
                    if (((blockX >> hs) << hs) != blockX || ((blockY >> vs) << vs) != blockY)
                        continue;

                    var source = coefficients.Slice((c * groupArea) + offset, 64);
                    var target = store.GetBlock(c, blockX >> hs, blockY >> vs);
                    var factor = 0;
                    if (_is444 && c != 1)
                    {
                        var tile = ((blockY / ColorTileBlocks) * _tilesWide) + (blockX / ColorTileBlocks);
                        factor = c == 0 ? _xFromY!.Span[tile] : _bFromY!.Span[tile];
                    }

                    if (factor != 0)
                    {
                        // In fixed point, with 11 fractional bits: the factor, in units of 1/84, times the ratio of the
                        // quantization steps of the two channels
                        var scaledFactor = factor * (1 << JpegChromaPrecision) / 84;
                        for (var k = 1; k < 64; k++)
                        {
                            var transposed = ((k & 7) * 8) + (k >> 3);
                            var ratio = (1 << JpegChromaPrecision) * JpegQuantization[1][transposed] / JpegQuantization[c][transposed];
                            ratios[k] = ((ratio * scaledFactor) + (1 << (JpegChromaPrecision - 1))) >> JpegChromaPrecision;
                        }
                    }

                    for (var k = 1; k < 64; k++)
                    {
                        var value = source[k];
                        if (factor != 0)
                        {
                            value += ((luma[k] * ratios[k]) + (1 << (JpegChromaPrecision - 1))) >> JpegChromaPrecision;
                        }

                        if (value is < short.MinValue or > short.MaxValue)
                            throw NotAJpegFrame();

                        target[((k & 7) * 8) + (k >> 3)] = (short)value;
                    }
                }
            }
        }
    }

    private static InvalidImageContentException NotAJpegFrame()
        => JpegXlFormat.Invalid("the frame that the JPEG reconstruction data describe does not hold the coefficients of a JPEG file.");

    /// <summary>Computes the samples of the group that was begun, from the coefficients of its passes.</summary>
    public void FinishGroup()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var groupArea = _groupWidth * _groupHeight * 64;
        var blockInfo = _blockInfo!.Span;
        var quantField = _quantField!.Span;
        var offsets = _blockOffsets!.Span;
        var coefficients = _coefficients!.Span;
        var codedChannels = _codedChannels!.Span;
        var work = _work!.Span;
        var scratch = work.Slice(3 * _largestTransformSize, JpegXlInverseTransform.ScratchLength);
        var matrices = _matrices!;
        var transformData = _image.TransformData;
        var biasX = transformData.QuantBias[0];
        var biasY = transformData.QuantBias[1];
        var biasB = transformData.QuantBias[2];
        var biasNumerator = transformData.QuantBiasNumerator;

        // The X and B channels have their own scale of the quantization: a power of 0.8
        var scaleX = (float)Math.Pow(0.8f, _frame.XqmScale - 2);
        var scaleB = (float)Math.Pow(0.8f, _frame.BqmScale - 2);
        var inverseGlobalScale = 65536f / _globalScale;

        // The samples of channels that are not subsampled may be those of rows of groups: their first row is the one of the group
        var planeY = _rowPlanes is null ? _groupY : 0;
        for (var y = 0; y < _groupHeight; y++)
        {
            for (var x = 0; x < _groupWidth; x++)
            {
                var blockX = _groupX + x;
                var blockY = _groupY + y;
                var position = (blockY * _blocksWide) + blockX;
                if (blockInfo[position] < BlockFirst)
                    continue;

                var transform = blockInfo[position] - BlockFirst;
                var blocksWide = JpegXlVarDctTables.BlocksWide[transform];
                var blocksHigh = JpegXlVarDctTables.BlocksHigh[transform];
                var size = blocksWide * blocksHigh * 64;
                var matrix = matrices.GetMatrix(JpegXlVarDctTables.QuantTable[transform]);
                var offset = offsets[(y * GroupBlocks) + x];
                var quantized = coefficients.Slice(offset, groupArea - offset);
                var scale = inverseGlobalScale / quantField[position];
                var dequantizedX = work[..size];
                var dequantizedY = work.Slice(_largestTransformSize, size);
                var dequantizedB = work.Slice(2 * _largestTransformSize, size);
                if (_is444)
                {
                    // A DCT of 8x8 samples whose channel has no coefficient (nor Y, from which X and B are predicted) has
                    // the samples of its LF value
                    var constantChannels = transform == JpegXlVarDctTables.TransformDct8 ? GetConstantChannels(codedChannels[(y * GroupBlocks) + x], position) : 0;
                    if (constantChannels == 0b111)
                    {
                        for (var c = 0; c < 3; c++)
                        {
                            var planeWidth = _blocksWide * 8;
                            JpegXlInverseTransform.FillConstantBlock(_lf[c]!.Span[position], GetGroupPlane(c)[(((planeY + y) * 8 * planeWidth) + (blockX * 8))..], planeWidth);
                        }

                        continue;
                    }

                    var tile = ((blockY / ColorTileBlocks) * _tilesWide) + (blockX / ColorTileBlocks);
                    var kx = _baseCorrelationX + (_xFromY!.Span[tile] * _colorScale);
                    var kb = _baseCorrelationB + (_bFromY!.Span[tile] * _colorScale);
                    var quantizedX = quantized[..size];
                    var quantizedY = coefficients.Slice(groupArea + offset, size);
                    var quantizedB = coefficients.Slice((2 * groupArea) + offset, size);
                    var matrixX = matrix[..size];
                    var matrixY = matrix.Slice(size, size);
                    var matrixB = matrix.Slice(2 * size, size);
                    var steps = new DequantizationSteps(scale, scale * scaleX, scale * scaleB, kx, kb, biasX, biasY, biasB, biasNumerator);
                    var codedLines = JpegXlInverseTransform.MaxSize;
                    if (size == 64)
                    {
                        Dequantize(quantizedX, quantizedY, quantizedB, matrixX, matrixY, matrixB, steps, dequantizedX, dequantizedY, dequantizedB);
                    }
                    else
                    {
                        codedLines = DequantizeCodedArea(codedChannels[(y * GroupBlocks) + x], Math.Min(blocksWide, blocksHigh), Math.Max(blocksWide, blocksHigh), quantizedX, quantizedY, quantizedB, matrixX, matrixY, matrixB, steps, dequantizedX, dequantizedY, dequantizedB);
                    }

                    for (var c = 0; c < 3; c++)
                    {
                        var planeWidth = _blocksWide * 8;
                        var output = GetGroupPlane(c)[(((planeY + y) * 8 * planeWidth) + (blockX * 8))..];
                        if ((constantChannels & (1 << c)) != 0)
                        {
                            JpegXlInverseTransform.FillConstantBlock(_lf[c]!.Span[position], output, planeWidth);
                            continue;
                        }

                        var block = work.Slice(c * _largestTransformSize, size);
                        JpegXlInverseTransform.SetLowestFrequencies(_lf[c]!.Span[position..], _blocksWide, blocksHigh, blocksWide, block, scratch);
                        JpegXlInverseTransform.Apply(transform, block, output, planeWidth, scratch, codedLines);
                    }
                }
                else
                {
                    // Subsampled channels: every transform is one block, and a channel has a block where its samples start
                    for (var c = 0; c < 3; c++)
                    {
                        var hs = _horizontalShift[c];
                        var vs = _verticalShift[c];
                        if (((blockX >> hs) << hs) != blockX || ((blockY >> vs) << vs) != blockY)
                            continue;

                        var channelBlocksWide = _blocksWide >> hs;
                        var channelX = blockX >> hs;
                        var channelY = blockY >> vs;
                        var planeWidth = channelBlocksWide * 8;
                        var output = _planes[c]!.Span[((channelY * 8 * planeWidth) + (channelX * 8))..];
                        var lowestFrequency = _lf[c]!.Span[(channelY * channelBlocksWide) + channelX];
                        if (transform == JpegXlVarDctTables.TransformDct8 && (codedChannels[((y >> vs) * GroupBlocks) + (x >> hs)] & (1 << c)) == 0 && JpegXlInverseTransform.IsConstantBlockExact(lowestFrequency))
                        {
                            JpegXlInverseTransform.FillConstantBlock(lowestFrequency, output, planeWidth);
                            continue;
                        }

                        var channelStep = c switch
                        {
                            0 => scale * scaleX,
                            1 => scale,
                            _ => scale * scaleB,
                        };
                        var bias = transformData.QuantBias[c];
                        var source = coefficients.Slice((c * groupArea) + offset, size);
                        var channelMatrix = matrix.Slice(c * size, size);
                        var block = work[..size];
                        Dequantize(source, channelMatrix, channelStep, bias, biasNumerator, block);
                        block[0] = lowestFrequency;
                        JpegXlInverseTransform.Apply(transform, block, output, planeWidth, scratch);
                    }
                }
            }
        }
    }

    private Span<float> GetGroupPlane(int channel) => _rowPlanes is { } rows ? rows.GetGroupRow(channel, _groupY / GroupBlocks) : _planes[channel]!.Span;

    /// <summary>
    /// Computes the samples of the groups of which no pass is received, from the LF image upsampled by 8 as an upsampled frame
    /// is: smooth, where the transforms without coefficients are blocks of one value. The LF image is read and smoothed
    /// (<see cref="FinishLf"/>), and the channels are not subsampled.
    /// </summary>
    /// <param name="passCounts">The number of passes received of each group.</param>
    public void UpsampleLf(ReadOnlySpan<int> passCounts)
    {
        var kernels = JpegXlUpsampler.CreateKernels(8, _image.TransformData);
        var width = _blocksWide * 8;
        var height = _blocksHigh * 8;
        for (var c = 0; c < 3; c++)
        {
            using var upsampled = Av1PooledArray<float>.Rent(_scope, (long)width * height, clear: false);
            JpegXlUpsampler.Upsample(_lf[c]!.Span, _blocksWide, _blocksWide, _blocksHigh, 8, kernels, upsampled.Span, width, height, _cancellationToken);
            var plane = _planes[c] ??= Av1PooledArray<float>.Rent(_scope, (long)width * height, clear: false);
            for (var group = 0; group < passCounts.Length; group++)
            {
                if (passCounts[group] != 0)
                    continue;

                var dimension = GroupBlocks * 8;
                var left = (int)(group % _frame.GroupColumns) * dimension;
                var top = (int)(group / _frame.GroupColumns) * dimension;
                var groupWidth = Math.Min(dimension, width - left);
                var groupHeight = Math.Min(dimension, height - top);
                for (var y = top; y < top + groupHeight; y++)
                {
                    upsampled.Span.Slice((y * width) + left, groupWidth).CopyTo(plane.Span[((y * width) + left)..]);
                }
            }
        }
    }

    /// <summary>
    /// Gets the channels of a DCT of 8x8 samples of a frame whose channels are not subsampled that have the samples of
    /// their LF value, one bit per channel: the channels without coefficient whose LF value gives them exactly, when Y has
    /// no coefficient either (X and B add a prediction from the coefficients of Y).
    /// </summary>
    /// <remarks>
    /// The dequantization of a zero coefficient is a zero, whatever its sign, since the quantization tables, the steps
    /// and the correlations are finite.
    /// </remarks>
    private int GetConstantChannels(byte codedChannels, int position)
    {
        if ((codedChannels & 0b010) != 0)
            return 0;

        var result = 0;
        for (var c = 0; c < 3; c++)
        {
            if ((codedChannels & (1 << c)) == 0 && JpegXlInverseTransform.IsConstantBlockExact(_lf[c]!.Span[position]))
            {
                result |= 1 << c;
            }
        }

        return result;
    }

    /// <summary>
    /// Brings the subsampled channels to the size of the frame, once every group is decoded (section I.2.8): each sample
    /// becomes two, three quarters of itself and one quarter of its neighbor on that side, horizontally then vertically.
    /// </summary>
    public void UpsampleChroma()
    {
        if (_is444)
            return;

        var frameWidth = (int)_frame.CodedWidth;
        var frameHeight = (int)_frame.CodedHeight;
        var fullWidth = _blocksWide * 8;
        var fullHeight = _blocksHigh * 8;
        for (var c = 0; c < 3; c++)
        {
            var hs = _horizontalShift[c];
            var vs = _verticalShift[c];
            if (hs == 0 && vs == 0)
                continue;

            _cancellationToken.ThrowIfCancellationRequested();
            var sourceStride = GetPlaneWidth(c);
            var width = (frameWidth + (1 << hs) - 1) >> hs;
            var height = (frameHeight + (1 << vs) - 1) >> vs;
            var outputWidth = Math.Min(width << hs, fullWidth);
            Av1PooledArray<float>? owned = null;
            try
            {
                owned = Av1PooledArray<float>.Rent(_scope, (long)fullWidth * fullHeight, clear: false);
                using var rows = Av1PooledArray<float>.Rent(_scope, 3L * outputWidth, clear: false);
                var source = _planes[c]!.Span;
                var target = owned.Span;
                var above = rows.Span[..outputWidth];
                var current = rows.Span.Slice(outputWidth, outputWidth);
                var below = rows.Span.Slice(2 * outputWidth, outputWidth);

                // The rows of the channel, at the width of the frame: the one above and the one below are needed
                Widen(source, sourceStride, width, height, hs, 0, current);
                current.CopyTo(above);
                for (var y = 0; y < height; y++)
                {
                    Widen(source, sourceStride, width, height, hs, y + 1, below);
                    if (vs == 0)
                    {
                        current.CopyTo(target.Slice(y * fullWidth, outputWidth));
                    }
                    else
                    {
                        var first = target.Slice(2 * y * fullWidth, outputWidth);
                        for (var x = 0; x < outputWidth; x++)
                        {
                            first[x] = (above[x] * 0.25f) + (current[x] * 0.75f);
                        }

                        if ((2 * y) + 1 < fullHeight)
                        {
                            var second = target.Slice(((2 * y) + 1) * fullWidth, outputWidth);
                            for (var x = 0; x < outputWidth; x++)
                            {
                                second[x] = (below[x] * 0.25f) + (current[x] * 0.75f);
                            }
                        }
                    }

                    // The rows rotate: the current one becomes the one above
                    var recycled = above;
                    above = current;
                    current = below;
                    below = recycled;
                }

                _planes[c]!.Dispose();
                _planes[c] = owned;
                owned = null;
                _horizontalShift[c] = 0;
                _verticalShift[c] = 0;
            }
            finally
            {
                owned?.Dispose();
            }
        }
    }

    /// <summary>Copies a row of a channel, doubling its width when the channel is subsampled horizontally; a row outside the channel is the nearest one.</summary>
    private static void Widen(ReadOnlySpan<float> source, int sourceStride, int width, int height, int horizontalShift, int y, Span<float> destination)
    {
        var row = source.Slice(Math.Clamp(y, 0, height - 1) * sourceStride, width);
        if (horizontalShift == 0)
        {
            row.CopyTo(destination);
            return;
        }

        for (var x = 0; x < width; x++)
        {
            var scaled = row[x] * 0.75f;
            var left = (0.25f * row[Math.Max(x - 1, 0)]) + scaled;
            var right = (0.25f * row[Math.Min(x + 1, width - 1)]) + scaled;
            if (2 * x < destination.Length)
            {
                destination[2 * x] = left;
            }

            if ((2 * x) + 1 < destination.Length)
            {
                destination[(2 * x) + 1] = right;
            }
        }
    }

    /// <summary>Applies the restoration filters of the frame to the samples, once every group is decoded and the channels have the size of the frame.</summary>
    /// <param name="maxDegreeOfParallelism">The largest number of bands of rows filtered at the same time.</param>
    public void ApplyRestorationFilters(int maxDegreeOfParallelism)
    {
        var filter = _frame.RestorationFilter;
        if (!filter.IsGaborEnabled && filter.EpfIterations == 0)
            return;

        var width = (int)_frame.CodedWidth;
        var height = (int)_frame.CodedHeight;
        var stride = _blocksWide * 8;
        ReadOnlySpan<Av1PooledArray<float>> planes = [_planes[0]!, _planes[1]!, _planes[2]!];
        using var inverseSigma = filter.EpfIterations > 0 ? Av1PooledArray<float>.Rent(_scope, (long)_blocksWide * _blocksHigh, clear: false) : null;
        var blocks = inverseSigma is null ? default : inverseSigma.Span[..(_blocksWide * _blocksHigh)];
        if (inverseSigma is not null)
        {
            JpegXlRestorationFilters.ComputeInverseSigma(filter, _globalScale, QuantField, Sharpness, blocks);
        }

        // The Gabor-like filter and the steps of the edge-preserving filter, in one pass over the rows
        var bands = JpegXlRestorationFilters.GetBandCount(width, height, maxDegreeOfParallelism);
        JpegXlRestorationFilters.Apply(planes, stride, width, height, filter, blocks, _blocksWide, bands, _scope, _cancellationToken);
    }

    public void Dispose()
    {
        if (_isWorker)
        {
            _coefficients?.Dispose();
            _coefficients = null;
            _blockOffsets?.Dispose();
            _blockOffsets = null;
            _nonZeros?.Dispose();
            _nonZeros = null;
            _codedChannels?.Dispose();
            _codedChannels = null;
            _work?.Dispose();
            _work = null;
            return;
        }

        for (var c = 0; c < 3; c++)
        {
            _lf[c]?.Dispose();
            _lf[c] = null;
            _planes[c]?.Dispose();
            _planes[c] = null;
        }

        _lfIndex?.Dispose();
        _blockInfo?.Dispose();
        _sharpness?.Dispose();
        _quantField?.Dispose();
        _xFromY?.Dispose();
        _bFromY?.Dispose();
        _matrices?.Dispose();
        _orders?.Dispose();
        foreach (var code in _codes)
        {
            code?.Dispose();
        }

        _codes = [];
        _coefficients?.Dispose();
        _blockOffsets?.Dispose();
        _nonZeros?.Dispose();
        _codedChannels?.Dispose();
        _work?.Dispose();
        JpegCoefficients?.Dispose();
        JpegCoefficients = null;
        _lfIndex = null;
        _blockInfo = null;
        _sharpness = null;
        _quantField = null;
        _xFromY = null;
        _bFromY = null;
        _matrices = null;
        _orders = null;
        _coefficients = null;
        _blockOffsets = null;
        _nonZeros = null;
        _codedChannels = null;
        _work = null;
    }

    /// <summary>The restoration filters of a frame, applied to rows whose groups are decoded (<see cref="JpegXlRowPlanes"/>).</summary>
    public sealed class RowFilter : IDisposable
    {
        private readonly JpegXlRestorationFilter _filter;
        private readonly Av1PooledArray<float>? _inverseSigma;
        private readonly int _width;
        private readonly int _height;
        private readonly int _blocksWide;

        internal RowFilter(JpegXlVarDctDecoder decoder)
        {
            _filter = decoder._frame.RestorationFilter;
            _width = (int)decoder._frame.CodedWidth;
            _height = (int)decoder._frame.CodedHeight;
            _blocksWide = decoder._blocksWide;
            Reach = JpegXlRestorationFilters.GetReach(_filter);
            MemoryLength = JpegXlRestorationFilters.GetMemoryLength(_filter, _width);
            if (_filter.EpfIterations > 0)
            {
                _inverseSigma = Av1PooledArray<float>.Rent(decoder._scope, (long)_blocksWide * decoder._blocksHigh, clear: false);
                JpegXlRestorationFilters.ComputeInverseSigma(_filter, decoder._globalScale, decoder.QuantField, decoder.Sharpness, _inverseSigma.Span);
            }
        }

        /// <summary>Gets the number of rows that a filtered row depends on, above and below it.</summary>
        public int Reach { get; }

        /// <summary>Gets the number of values of the working memory of <see cref="Apply"/>.</summary>
        public long MemoryLength { get; }

        /// <summary>Filters the rows from <paramref name="start"/> to <paramref name="end"/> and gives them to <paramref name="output"/>, in order.</summary>
        /// <param name="planes">The samples before the filters, with the rows around the filtered ones (<see cref="Reach"/>).</param>
        /// <param name="start">The first row.</param>
        /// <param name="end">The row after the last one.</param>
        /// <param name="memory">Working memory of <see cref="MemoryLength"/> values.</param>
        /// <param name="rows">Working memory of three rows.</param>
        /// <param name="output">Receives each row; it may overwrite it.</param>
        /// <param name="cancellationToken">The token checked between rows.</param>
        public void Apply(JpegXlRowPlanes planes, int start, int end, Span<float> memory, Span<float> rows, JpegXlRestorationFilters.RowOutput output, CancellationToken cancellationToken)
            => JpegXlRestorationFilters.ApplyToRows(planes, _width, _height, _filter, _inverseSigma is null ? default : _inverseSigma.Span, _blocksWide, start, end, memory, rows, output, cancellationToken);

        public void Dispose() => _inverseSigma?.Dispose();
    }

    /// <summary>The factors of the dequantization of the three channels of a block: steps, chroma from luma correlations and biases.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct DequantizationSteps(float StepY, float StepX, float StepB, float CorrelationX, float CorrelationB, float BiasX, float BiasY, float BiasB, float BiasNumerator);

    /// <summary>
    /// Dequantizes the three channels of a block of several blocks of 8x8 samples, most of whose coefficients are zeros: only
    /// the first lines and columns, up to the last ones that hold a coefficient in any channel, go through
    /// <see cref="Dequantize(ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{float}, ReadOnlySpan{float}, ReadOnlySpan{float}, in DequantizationSteps, Span{float}, Span{float}, Span{float})"/>.
    /// The others are positive zeros, as it computes them, like every coefficient of the channels that are not coded: the
    /// factors of the matrix and the steps are positive and finite, and the prediction from a zero of Y, of either sign, plus
    /// a positive zero is a positive zero. The numbers of lines and of columns are in blocks of 8 coefficients.
    /// </summary>
    /// <returns>The first line from which every coefficient is zero, at least the number of lines of the lowest frequencies, which are not coded.</returns>
    internal static int DequantizeCodedArea(
        byte codedChannels,
        int blockLines,
        int blockColumns,
        ReadOnlySpan<int> quantizedX,
        ReadOnlySpan<int> quantizedY,
        ReadOnlySpan<int> quantizedB,
        ReadOnlySpan<float> matrixX,
        ReadOnlySpan<float> matrixY,
        ReadOnlySpan<float> matrixB,
        in DequantizationSteps steps,
        Span<float> dequantizedX,
        Span<float> dequantizedY,
        Span<float> dequantizedB)
    {
        var lineLength = blockColumns * 8;
        var lines = blockLines;
        var columns = blockColumns;
        if ((codedChannels & 0b001) != 0)
        {
            ExtendCodedArea(quantizedX, lineLength, ref lines, ref columns);
        }

        if ((codedChannels & 0b010) != 0)
        {
            ExtendCodedArea(quantizedY, lineLength, ref lines, ref columns);
        }

        if ((codedChannels & 0b100) != 0)
        {
            ExtendCodedArea(quantizedB, lineLength, ref lines, ref columns);
        }

        // Whole vectors of eight columns: a line has a multiple of eight
        columns = (columns + 7) & ~7;
        for (var line = 0; line < lines; line++)
        {
            var start = line * lineLength;
            Dequantize(
                quantizedX.Slice(start, columns),
                quantizedY.Slice(start, columns),
                quantizedB.Slice(start, columns),
                matrixX.Slice(start, columns),
                matrixY.Slice(start, columns),
                matrixB.Slice(start, columns),
                steps,
                dequantizedX.Slice(start, columns),
                dequantizedY.Slice(start, columns),
                dequantizedB.Slice(start, columns));
            dequantizedX[(start + columns)..(start + lineLength)].Clear();
            dequantizedY[(start + columns)..(start + lineLength)].Clear();
            dequantizedB[(start + columns)..(start + lineLength)].Clear();
        }

        dequantizedX[(lines * lineLength)..].Clear();
        dequantizedY[(lines * lineLength)..].Clear();
        dequantizedB[(lines * lineLength)..].Clear();
        return lines;
    }

    /// <summary>Extends a number of lines and a number of columns to those that hold the coefficients of a channel that are not zero.</summary>
    private static void ExtendCodedArea(ReadOnlySpan<int> quantized, int lineLength, ref int lines, ref int columns)
    {
        // The last line that is not zero, then, in each line up to it, only the columns that are not known to be needed
        var last = quantized.LastIndexOfAnyExcept(0);
        if (last < 0)
            return;

        var lastLine = last / lineLength;
        lines = Math.Max(lines, lastLine + 1);
        for (var line = 0; line <= lastLine; line++)
        {
            columns += quantized.Slice((line * lineLength) + columns, lineLength - columns).LastIndexOfAnyExcept(0) + 1;
        }
    }

    /// <summary>
    /// Dequantizes the three channels of a block of a frame whose channels are not subsampled: the Y coefficients, then the
    /// X and B coefficients, each plus its prediction from Y (chroma from luma).
    /// </summary>
    internal static void Dequantize(
        ReadOnlySpan<int> quantizedX,
        ReadOnlySpan<int> quantizedY,
        ReadOnlySpan<int> quantizedB,
        ReadOnlySpan<float> matrixX,
        ReadOnlySpan<float> matrixY,
        ReadOnlySpan<float> matrixB,
        in DequantizationSteps steps,
        Span<float> dequantizedX,
        Span<float> dequantizedY,
        Span<float> dequantizedB)
    {
        // The loads and the stores below are not checked again: every span has the length of the output
        var size = dequantizedY.Length;
        if (quantizedX.Length < size || quantizedY.Length < size || quantizedB.Length < size || matrixX.Length < size || matrixY.Length < size || matrixB.Length < size || dequantizedX.Length < size || dequantizedB.Length < size)
            throw new ArgumentOutOfRangeException(nameof(dequantizedY));

        ref var sourceX = ref unsafe(MemoryMarshal.GetReference(quantizedX));
        ref var sourceY = ref unsafe(MemoryMarshal.GetReference(quantizedY));
        ref var sourceB = ref unsafe(MemoryMarshal.GetReference(quantizedB));
        ref var factorX = ref unsafe(MemoryMarshal.GetReference(matrixX));
        ref var factorY = ref unsafe(MemoryMarshal.GetReference(matrixY));
        ref var factorB = ref unsafe(MemoryMarshal.GetReference(matrixB));
        ref var targetX = ref unsafe(MemoryMarshal.GetReference(dequantizedX));
        ref var targetY = ref unsafe(MemoryMarshal.GetReference(dequantizedY));
        ref var targetB = ref unsafe(MemoryMarshal.GetReference(dequantizedB));
        var k = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var stepY = Vector256.Create(steps.StepY);
            var stepX = Vector256.Create(steps.StepX);
            var stepB = Vector256.Create(steps.StepB);
            var correlationX = Vector256.Create(steps.CorrelationX);
            var correlationB = Vector256.Create(steps.CorrelationB);
            var numerator = Vector256.Create(steps.BiasNumerator);
            var biasX = Vector256.Create(steps.BiasX);
            var biasY = Vector256.Create(steps.BiasY);
            var biasB = Vector256.Create(steps.BiasB);
            var negativeBiasX = Vector256.Create(-steps.BiasX);
            var negativeBiasY = Vector256.Create(-steps.BiasY);
            var negativeBiasB = Vector256.Create(-steps.BiasB);
            for (; k <= size - Vector256<float>.Count; k += Vector256<float>.Count)
            {
                unsafe
                {
                    var i = (nuint)k;
                    var valueY = AdjustBias(Vector256.LoadUnsafe(ref sourceY, i), biasY, negativeBiasY, numerator) * (Vector256.LoadUnsafe(ref factorY, i) * stepY);
                    valueY.StoreUnsafe(ref targetY, i);
                    var valueX = (correlationX * valueY) + (AdjustBias(Vector256.LoadUnsafe(ref sourceX, i), biasX, negativeBiasX, numerator) * (Vector256.LoadUnsafe(ref factorX, i) * stepX));
                    valueX.StoreUnsafe(ref targetX, i);
                    var valueB = (correlationB * valueY) + (AdjustBias(Vector256.LoadUnsafe(ref sourceB, i), biasB, negativeBiasB, numerator) * (Vector256.LoadUnsafe(ref factorB, i) * stepB));
                    valueB.StoreUnsafe(ref targetB, i);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // The operations of the scalar loop, lane by lane; each case of the bias is a selection
            var stepY = Vector128.Create(steps.StepY);
            var stepX = Vector128.Create(steps.StepX);
            var stepB = Vector128.Create(steps.StepB);
            var correlationX = Vector128.Create(steps.CorrelationX);
            var correlationB = Vector128.Create(steps.CorrelationB);
            var numerator = Vector128.Create(steps.BiasNumerator);
            var biasX = Vector128.Create(steps.BiasX);
            var biasY = Vector128.Create(steps.BiasY);
            var biasB = Vector128.Create(steps.BiasB);
            var negativeBiasX = Vector128.Create(-steps.BiasX);
            var negativeBiasY = Vector128.Create(-steps.BiasY);
            var negativeBiasB = Vector128.Create(-steps.BiasB);
            for (; k <= size - Vector128<float>.Count; k += Vector128<float>.Count)
            {
                unsafe
                {
                    var i = (nuint)k;
                    var valueY = AdjustBias(Vector128.LoadUnsafe(ref sourceY, i), biasY, negativeBiasY, numerator) * (Vector128.LoadUnsafe(ref factorY, i) * stepY);
                    valueY.StoreUnsafe(ref targetY, i);
                    var valueX = (correlationX * valueY) + (AdjustBias(Vector128.LoadUnsafe(ref sourceX, i), biasX, negativeBiasX, numerator) * (Vector128.LoadUnsafe(ref factorX, i) * stepX));
                    valueX.StoreUnsafe(ref targetX, i);
                    var valueB = (correlationB * valueY) + (AdjustBias(Vector128.LoadUnsafe(ref sourceB, i), biasB, negativeBiasB, numerator) * (Vector128.LoadUnsafe(ref factorB, i) * stepB));
                    valueB.StoreUnsafe(ref targetB, i);
                }
            }
        }

        DequantizeScalar(quantizedX[k..], quantizedY[k..], quantizedB[k..], matrixX[k..], matrixY[k..], matrixB[k..], steps, dequantizedX[k..], dequantizedY[k..], dequantizedB[k..]);
    }

    /// <summary>The scalar reference of <see cref="Dequantize(ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{float}, ReadOnlySpan{float}, ReadOnlySpan{float}, in DequantizationSteps, Span{float}, Span{float}, Span{float})"/>.</summary>
    internal static void DequantizeScalar(
        ReadOnlySpan<int> quantizedX,
        ReadOnlySpan<int> quantizedY,
        ReadOnlySpan<int> quantizedB,
        ReadOnlySpan<float> matrixX,
        ReadOnlySpan<float> matrixY,
        ReadOnlySpan<float> matrixB,
        in DequantizationSteps steps,
        Span<float> dequantizedX,
        Span<float> dequantizedY,
        Span<float> dequantizedB)
    {
        for (var k = 0; k < dequantizedY.Length; k++)
        {
            var valueY = AdjustBias(quantizedY[k], steps.BiasY, steps.BiasNumerator) * (matrixY[k] * steps.StepY);
            dequantizedY[k] = valueY;
            dequantizedX[k] = (steps.CorrelationX * valueY) + (AdjustBias(quantizedX[k], steps.BiasX, steps.BiasNumerator) * (matrixX[k] * steps.StepX));
            dequantizedB[k] = (steps.CorrelationB * valueY) + (AdjustBias(quantizedB[k], steps.BiasB, steps.BiasNumerator) * (matrixB[k] * steps.StepB));
        }
    }

    /// <summary>Dequantizes the coefficients of one channel of a block.</summary>
    internal static void Dequantize(ReadOnlySpan<int> quantized, ReadOnlySpan<float> matrix, float step, float bias, float biasNumerator, Span<float> dequantized)
    {
        var k = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var stepVector = Vector128.Create(step);
            var biasVector = Vector128.Create(bias);
            var negativeBias = Vector128.Create(-bias);
            var numerator = Vector128.Create(biasNumerator);
            for (; k <= dequantized.Length - Vector128<float>.Count; k += Vector128<float>.Count)
            {
                var value = AdjustBias(Vector128.Create(quantized.Slice(k, 4)), biasVector, negativeBias, numerator) * (Vector128.Create(matrix.Slice(k, 4)) * stepVector);
                value.CopyTo(dequantized.Slice(k, 4));
            }
        }

        DequantizeScalar(quantized[k..], matrix[k..], step, bias, biasNumerator, dequantized[k..]);
    }

    /// <summary>The scalar reference of <see cref="Dequantize(ReadOnlySpan{int}, ReadOnlySpan{float}, float, float, float, Span{float})"/>.</summary>
    internal static void DequantizeScalar(ReadOnlySpan<int> quantized, ReadOnlySpan<float> matrix, float step, float bias, float biasNumerator, Span<float> dequantized)
    {
        for (var k = 0; k < dequantized.Length; k++)
        {
            dequantized[k] = AdjustBias(quantized[k], bias, biasNumerator) * (matrix[k] * step);
        }
    }

    /// <summary><see cref="AdjustBias(int, float, float)"/> on eight coefficients: each case is a selection.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> AdjustBias(Vector256<int> quantized, Vector256<float> bias, Vector256<float> negativeBias, Vector256<float> biasNumerator)
    {
        var value = Vector256.ConvertToSingle(quantized);
        var result = value - (biasNumerator / value);
        result = Vector256.ConditionalSelect(Vector256.Equals(quantized, Vector256<int>.One).AsSingle(), bias, result);
        result = Vector256.ConditionalSelect(Vector256.Equals(quantized, Vector256<int>.AllBitsSet).AsSingle(), negativeBias, result);
        return Vector256.ConditionalSelect(Vector256.Equals(quantized, Vector256<int>.Zero).AsSingle(), Vector256<float>.Zero, result);
    }

    /// <summary><see cref="AdjustBias(int, float, float)"/> on four coefficients: each case is a selection.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> AdjustBias(Vector128<int> quantized, Vector128<float> bias, Vector128<float> negativeBias, Vector128<float> biasNumerator)
    {
        var value = Vector128.ConvertToSingle(quantized);
        var result = value - (biasNumerator / value);
        result = Vector128.ConditionalSelect(Vector128.Equals(quantized, Vector128<int>.One).AsSingle(), bias, result);
        result = Vector128.ConditionalSelect(Vector128.Equals(quantized, Vector128<int>.AllBitsSet).AsSingle(), negativeBias, result);
        return Vector128.ConditionalSelect(Vector128.Equals(quantized, Vector128<int>.Zero).AsSingle(), Vector128<float>.Zero, result);
    }

    /// <summary>
    /// The value of a quantized coefficient before it is multiplied by its quantization step: a coefficient of magnitude 1
    /// is brought towards zero by the bias of its channel, and a larger one by a bias inversely proportional to it.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static float AdjustBias(int quantized, float bias, float biasNumerator)
    {
        if (quantized == 0)
            return 0;

        if (quantized == 1)
            return bias;

        if (quantized == -1)
            return -bias;

        float value = quantized;
        return value - (biasNumerator / value);
    }

    private static int CountAbove(ReadOnlySpan<int> thresholds, int value)
    {
        var count = 0;
        foreach (var threshold in thresholds)
        {
            count += value > threshold ? 1 : 0;
        }

        return count;
    }

    private static int CountAbove(ReadOnlySpan<uint> thresholds, uint value)
    {
        var count = 0;
        foreach (var threshold in thresholds)
        {
            count += value > threshold ? 1 : 0;
        }

        return count;
    }

    private void AllocateFrameArrays()
    {
        var blockCount = (long)_blocksWide * _blocksHigh;
        for (var c = 0; c < 3; c++)
        {
            _lf[c] = Av1PooledArray<float>.Rent(_scope, (long)(_blocksWide >> _horizontalShift[c]) * (_blocksHigh >> _verticalShift[c]), clear: true);
        }

        _lfIndex = Av1PooledArray<byte>.Rent(_scope, blockCount, clear: true);
        _blockInfo = Av1PooledArray<byte>.Rent(_scope, blockCount, clear: true);
        _sharpness = Av1PooledArray<byte>.Rent(_scope, blockCount, clear: true);
        _quantField = Av1PooledArray<ushort>.Rent(_scope, blockCount, clear: true);
        _xFromY = Av1PooledArray<sbyte>.Rent(_scope, (long)_tilesWide * _tilesHigh, clear: true);
        _bFromY = Av1PooledArray<sbyte>.Rent(_scope, (long)_tilesWide * _tilesHigh, clear: true);
    }

    private void GetLfGroupRectangle(int lfGroup, out int x0, out int y0, out int width, out int height)
    {
        // An LF group has the side of a group, in blocks instead of samples
        var dimension = (int)_frame.GroupDimension;
        x0 = (int)(lfGroup % _frame.LfGroupColumns) * dimension;
        y0 = (int)(lfGroup / _frame.LfGroupColumns) * dimension;
        width = Math.Min(dimension, _blocksWide - x0);
        height = Math.Min(dimension, _blocksHigh - y0);
        if (width <= 0 || height <= 0)
            throw JpegXlFormat.Invalid("an LF group is outside the frame.");
    }
}
