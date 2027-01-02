using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Encodes the frames of an AV1 coded video sequence into open bitstream units (AV1 specification, sections 5 and 6). The
/// caller fills the planes of <see cref="GetSourcePlane"/>, starts a frame with <see cref="BeginFrame"/>, then calls
/// <see cref="Encode"/> until it returns <see langword="true"/>: <see cref="Payload"/> is then the temporal unit of the
/// frame, without temporal delimiter, which is the form of an item or of a sample of an AVIF file.
/// </summary>
/// <remarks>
/// <para>
/// The encoder shares the state of the decoder (<see cref="Av1FrameCodingState"/>) and its reconstruction and filtering
/// processes: <see cref="Reconstruction"/> is, by construction, the frame that a decoder outputs for
/// <see cref="Payload"/>.
/// </para>
/// <para>
/// Every buffer is rented when the encoder is created, apart from the buffers that grow with the encoded data. After an
/// exception the state of the encoder is undefined: it must be disposed.
/// </para>
/// </remarks>
internal sealed class Av1Encoder : IDisposable
{
    // The number of superblocks of 64x64 samples from which a frame of screen content looks for blocks to copy
    private const int MinBlockCopySuperblocks = 16;

    // The layout of AvifEncoder.AutoTiling: a tile of at least 512x512 pixels, and at most 8 tiles, which is 4x2 tiles
    // for 3840x2160 pixels, like the --autotiling option of libavif
    private const int MinAutoTileArea = 512 * 512;
    private const int MaxAutoTiles = 8;

    private readonly AllocationScope _scope;
    private readonly Av1EncoderSettings _settings;
    private readonly Av1FrameCodingState _coding;
    private readonly Av1EncoderWorkspace _workspace;
    private readonly Av1SymbolEncoder _symbols = new();
    private readonly PooledPayloadWriter _tileData;
    private readonly PooledPayloadWriter _frameData;
    private readonly PooledPayloadWriter _payload;
    private Av1EncoderDecisions _decisions;
    private Av1EncoderDecisions _refinedDecisions;
    private Av1EncoderDecisions _surveyDecisions;
    private int _quantizerIndex;
    private Av1SequenceHeader _sequence;
    private byte[] _sequenceHeader;
    private Av1FrameHeader? _syntax;
    private Av1FrameBuffer? _reconstruction;
    private int[] _tileSizes = [];
    private long[] _tapeEnds = [];
    private long[] _tapeStarts = [];
    private int[] _tapeOwners = [];
    private int[] _dataOwners = [];
    private int[] _dataOffsets = [];
    private TileWorker?[] _tileWorkers = [];
    private PooledPayloadWriter? _firstWorkerData;
    private int _workers = 1;
    private bool _defersSymbols;
    private Phase _phase = Phase.Idle;

    // How much of the next frame looks like the content of a screen, when DetectScreenContent was called for it
    private ScreenContent? _screenContent;
    private int _tile;
    private int _row;
    private int _frameIndex = -1;

    private enum Phase
    {
        Idle,
        Start,
        Tiles,
        Finish,
        Done,
    }

    /// <summary>Creates an encoder whose buffers are rented from <paramref name="scope"/>.</summary>
    /// <exception cref="ImageResourceLimitException">The buffers exceed the live-allocation limit.</exception>
    public Av1Encoder(AllocationScope scope, in Av1EncoderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.Width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(settings.Width, 65536);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.Height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(settings.Height, 65536);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.Quality, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(settings.Quality, 100);
        ArgumentOutOfRangeException.ThrowIfNegative(settings.KeyFrameInterval);
        _scope = scope;
        _settings = settings;
        _decisions = Av1EncoderDecisions.Create(settings.Effort, isLossyStillPicture: settings.StillPicture && !settings.Lossless, out _refinedDecisions, out _surveyDecisions);
        if (!settings.Lossless)
        {
            SetQuantizer(GetQuantizerIndex(settings.Quality, _decisions.ThoroughLevelOptimization));
        }
        else
        {
            // A lossless frame has no distortion: the motion search finds the prediction with the smallest residual
            _decisions.MotionLambda = 1 << 8;
            if (settings.StillPicture && !settings.LossyImageAlpha)
                _decisions.SetLosslessStillPicture(settings.Effort);
        }

        _coding = new Av1FrameCodingState(scope);
        _tileData = new PooledPayloadWriter(scope);
        _frameData = new PooledPayloadWriter(scope);
        _payload = new PooledPayloadWriter(scope);
        try
        {
            WriteSequenceHeader();
            _workspace = new Av1EncoderWorkspace(scope, _sequence, settings.Width, settings.Height, searchesFilters: !settings.Lossless, weighsErrors: _decisions.WeighsErrors);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the sequence header of the encoded frames. The size of the superblocks of a still picture is chosen when its encoding starts.</summary>
    public Av1SequenceHeader Sequence => _sequence;

    /// <summary>Gets the payload of the sequence header OBU: what the AV1 configuration of an AVIF file describes.</summary>
    public ReadOnlySpan<byte> SequenceHeaderPayload => _sequenceHeader;

    /// <summary>Gets the units of the last encoded frame; valid until the next frame starts.</summary>
    public ReadOnlyMemory<byte> Payload => _phase is Phase.Done ? _payload.WrittenMemory : throw new InvalidOperationException("No frame is encoded.");

    /// <summary>
    /// Gets whether the last encoded frame is a key frame: a frame that a decoder can start from, which is a sync sample of
    /// an image sequence.
    /// </summary>
    public bool IsKeyFrame { get; private set; }

    /// <summary>
    /// Gets or sets whether the syntax elements of every frame are kept and written when the frame is complete, which a
    /// frame with loop restoration does by itself. The output is the same either way: a test compares both.
    /// </summary>
    public bool DefersSymbols { get; set; }

    /// <summary>Gets the number of loop restoration units of the last encoded frame that have a filter, in every plane.</summary>
    public int RestoredUnitCount { get; private set; }

    /// <summary>Gets the last encoded frame as a decoder reconstructs it; valid until the next frame starts.</summary>
    public Av1FrameBuffer Reconstruction => _reconstruction ?? throw new InvalidOperationException("No frame is encoded.");

    /// <summary>
    /// Gets the plane <paramref name="index"/> of the frame to encode (0 for Y, 1 for U, 2 for V): the caller writes the
    /// <see cref="Av1Plane.Width"/> x <see cref="Av1Plane.Height"/> samples of the frame before <see cref="BeginFrame"/>.
    /// </summary>
    public Av1Plane GetSourcePlane(int index) => _workspace.GetSource(index);

    /// <summary>Starts the encoding of the frame whose samples are in the source planes.</summary>
    public void BeginFrame()
    {
        if (_phase is not (Phase.Idle or Phase.Done))
            throw new InvalidOperationException("The previous frame is not complete.");

        if (_settings.StillPicture && _frameIndex >= 0)
            throw new InvalidOperationException("A still picture has a single frame.");

        _frameIndex++;
        _reconstruction?.Release();
        _reconstruction = null;
        for (var plane = 0; plane < _sequence.PlaneCount; plane++)
        {
            ExtendPlane(_workspace.GetSource(plane));
        }

        _phase = Phase.Start;
    }

    /// <summary>
    /// Looks for the content of a screen in the samples that the source planes hold now, rather than in the ones that they hold
    /// when the next frame is encoded: for a caller that changes the samples of a picture before it calls
    /// <see cref="BeginFrame"/>, which may give more values to an area of few colors.
    /// </summary>
    public void DetectScreenContent() => _screenContent = GetScreenContent(_workspace.GetSource(0), _sequence.BitDepth);

    /// <summary>
    /// Forgets the frames that were encoded, so that the next frame starts a new stream: the first frame of a sequence,
    /// or another still picture of the same size and format (the tiles of a grid are coded one after the other by one
    /// encoder). The payload of the last frame is no longer valid.
    /// </summary>
    public void Reset()
    {
        if (_phase is not (Phase.Idle or Phase.Done))
            throw new InvalidOperationException("The previous frame is not complete.");

        _reconstruction?.Release();
        _reconstruction = null;
        _coding.ReleaseSlots();
        _frameIndex = -1;
        _screenContent = null;
        _phase = Phase.Idle;
    }

    /// <summary>Encodes a part of the frame: a row of superblocks, or the end of the frame.</summary>
    /// <returns><see langword="true"/> when the frame is complete.</returns>
    /// <exception cref="ImageResourceLimitException">A buffer exceeds the live-allocation limit.</exception>
    /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
    public bool Encode(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (_phase)
        {
            case Phase.Start:
                StartFrame();
                _phase = Phase.Tiles;
                return false;
            case Phase.Tiles:
                if (_workers > 1)
                {
                    EncodeTiles(cancellationToken);
                    _phase = Phase.Finish;
                }
                else if (EncodeSuperblockRow(cancellationToken))
                {
                    _phase = Phase.Finish;
                }

                return false;
            case Phase.Finish:
                FinishFrame(cancellationToken);
                _phase = Phase.Done;
                return true;
            default:
                throw new InvalidOperationException("No frame is being encoded.");
        }
    }

    public void Dispose()
    {
        _reconstruction?.Release();
        _reconstruction = null;
        _coding.Dispose();
        foreach (var worker in _tileWorkers)
        {
            worker?.Dispose();
        }

        _tileWorkers = [];
        _firstWorkerData?.Dispose();
        _firstWorkerData = null;
        _workspace?.Dispose();
        _tileData.Dispose();
        _frameData.Dispose();
        _payload.Dispose();
        _phase = Phase.Idle;
    }

    /// <summary>
    /// Returns the <c>base_q_idx</c> of a quality, 0 (the coarsest quantizer) to 100 (the finest one that is not lossless):
    /// the quantizer index 0 with no delta is the lossless coding, which is selected on its own.
    /// </summary>
    /// <param name="quality">The quality.</param>
    /// <param name="isThorough">
    /// Whether the levels are optimized thoroughly. That search gives a better image with the same quantizer, for about the
    /// same size: a slightly coarser one gives a smaller file of about the quality that the lower efforts have for the same
    /// setting. The coarsest quantizers do not need it, since their Lagrange multiplier is raised.
    /// </param>
    public static int GetQuantizerIndex(int quality, bool isThorough)
    {
        var index = Math.Clamp(((100 - quality) * 255 + 50) / 100, 1, 255);
        return isThorough ? index + Math.Max(0, Math.Min(index / 48, (204 - index) / 8)) : index;
    }

    /// <summary>
    /// Returns the tile layout that <c>AvifEncoder.AutoTiling</c> asks for, as the base 2 logarithms of the numbers of tile
    /// columns and rows (<see cref="Av1EncoderSettings.MinTileColsLog2"/>, <see cref="Av1EncoderSettings.MinTileRowsLog2"/>):
    /// the largest power of two of tiles, up to <see cref="MaxAutoTiles"/>, that leaves <see cref="MinAutoTileArea"/>
    /// pixels to each tile, split along the longer side of the tiles first, and never more tiles along a side than its
    /// superblocks. The layout depends on the size of the frame only, never on the number of workers.
    /// </summary>
    public static (int ColsLog2, int RowsLog2) GetAutoTileLayout(int width, int height)
    {
        var tiles = Math.Min((long)width * height / MinAutoTileArea, MaxAutoTiles);
        var tilesLog2 = tiles > 0 ? BitOperations.Log2((ulong)tiles) : 0;
        var superblockCols = (width + 63) >> 6;
        var superblockRows = (height + 63) >> 6;
        var colsLog2 = 0;
        var rowsLog2 = 0;
        for (var i = 0; i < tilesLog2; i++)
        {
            var canSplitCols = (2 << colsLog2) <= superblockCols;
            var canSplitRows = (2 << rowsLog2) <= superblockRows;
            if (canSplitCols && (!canSplitRows || (width >> colsLog2) >= (height >> rowsLog2)))
            {
                colsLog2++;
            }
            else if (canSplitRows)
            {
                rowsLog2++;
            }
            else
            {
                break;
            }
        }

        return (colsLog2, rowsLog2);
    }

    // Returns whether the frame looks like the content of a screen rather than like a photograph: such a frame is coded with
    // palettes (allow_screen_content_tools), which cost a flag in every block that could have one. The luma plane is
    // divided into blocks of 16x16 samples: the frame qualifies when a tenth of the blocks that are not flat have at most
    // 8 values, or two values that three quarters of their samples have (the edges of text blend two colors), and these
    // values are not close to one another (a smooth area of a photograph has few values too, but close ones). Half of the
    // blocks qualify in a page of text, and less in a page of photographs with captions
    private static ScreenContent GetScreenContent(Av1Plane plane, int bitDepth)
    {
        const int BlockSize = 16;
        const int MaxValues = 64;
        var samples = plane.Samples;
        var stride = plane.Stride;
        var contrast = 1 << (bitDepth - 3);
        Span<ushort> values = stackalloc ushort[MaxValues];
        Span<int> counts = stackalloc int[MaxValues];

        // The index plus one of each value of the block in values, 0 for a value that the block does not have yet: the values
        // keep the order in which the block has them. The entries of the values of a block are cleared after the block
        Span<byte> positions = stackalloc byte[1 << bitDepth];
        var blocks = 0;
        var qualified = 0;
        for (var y0 = 0; y0 < plane.Height; y0 += BlockSize)
        {
            var height = Math.Min(BlockSize, plane.Height - y0);
            for (var x0 = 0; x0 < plane.Width; x0 += BlockSize)
            {
                var width = Math.Min(BlockSize, plane.Width - x0);
                var count = 0;
                var tooMany = false;
                for (var y = 0; y < height && !tooMany; y++)
                {
                    foreach (var sample in samples.Slice(((y0 + y) * stride) + x0, width))
                    {
                        var index = positions[sample] - 1;
                        if (index < 0)
                        {
                            if (count is MaxValues)
                            {
                                tooMany = true;
                                break;
                            }

                            index = count++;
                            values[index] = sample;
                            counts[index] = 0;
                            positions[sample] = (byte)count;
                        }

                        counts[index]++;
                    }
                }

                foreach (var value in values[..count])
                {
                    positions[value] = 0;
                }

                if (count < 2)
                    continue;

                blocks++;
                if (tooMany)
                    continue;

                // The two most frequent values, and the range of the values
                var first = 0;
                var second = -1;
                var min = values[0];
                var max = values[0];
                for (var i = 1; i < count; i++)
                {
                    min = Math.Min(min, values[i]);
                    max = Math.Max(max, values[i]);
                    if (counts[i] > counts[first])
                    {
                        second = first;
                        first = i;
                    }
                    else if (second < 0 || counts[i] > counts[second])
                    {
                        second = i;
                    }
                }

                var hasFewValues = count <= Av1Constants.PaletteColors && max - min >= contrast;
                var hasTwoMainValues = (counts[first] + counts[second]) * 4 >= width * height * 3 && Math.Abs(values[first] - values[second]) >= contrast;
                if (hasFewValues || hasTwoMainValues)
                    qualified++;
            }
        }

        if (qualified is 0 || qualified * 10 < blocks)
            return ScreenContent.None;

        return qualified * 2 >= blocks ? ScreenContent.Most : ScreenContent.Part;
    }

    // The samples beyond the frame, which the blocks that cross its right and bottom edges predict and code: they repeat
    // the last column and the last row, which costs the fewest bits
    private static void ExtendPlane(Av1Plane plane)
    {
        var samples = plane.Samples;
        var stride = plane.Stride;
        for (var y = 0; y < plane.Height; y++)
        {
            var row = samples.Slice(y * stride, stride);
            row[plane.Width..].Fill(row[plane.Width - 1]);
        }

        var last = samples.Slice((plane.Height - 1) * stride, stride);
        for (var y = plane.Height; y < plane.AllocatedHeight; y++)
        {
            last.CopyTo(samples.Slice(y * stride, stride));
        }
    }

    // Writes the sequence header to _payload, and keeps it with its model, which is the one a decoder derives from the header
    [MemberNotNull(nameof(_sequence), nameof(_sequenceHeader))]
    private void WriteSequenceHeader()
    {
        var parameters = new Av1SequenceParameters(
            _settings.Width,
            _settings.Height,
            _settings.BitDepth,
            _settings.Monochrome,
            _settings.Monochrome ? 1 : _settings.SubsamplingX,
            _settings.Monochrome ? 1 : _settings.SubsamplingY,
            _settings.ColorPrimaries,
            _settings.TransferCharacteristics,
            _settings.MatrixCoefficients,
            _settings.FullRange,
            _settings.ChromaSamplePosition,
            _settings.StillPicture,
            Use128x128Superblock: false,
            EnableCdef: !_settings.Lossless,
            EnableRestoration: !_settings.Lossless && _decisions.LoopRestoration,
            Av1Levels.GetLevelIndex(_settings.Width, _settings.Height));
        _payload.Reset();
        Av1HeaderWriter.WriteSequenceHeader(_payload, parameters);
        _sequenceHeader = _payload.WrittenSpan.ToArray();
        _payload.Reset();
        _sequence = Av1SequenceHeader.Parse(_sequenceHeader, operatingPoint: 0);
    }

    // Sets the quantizer of the next frames, and the limits of the search that depend on it
    private void SetQuantizer(int quantizerIndex)
    {
        _quantizerIndex = quantizerIndex;

        // The Lagrange multiplier of the high resolution approximation, 0.12 times the square of the quantizer step.
        // The coefficients of AV1 have 3 fractional bits, so that the step of a quantizer q is q / 8 sample units
        long quantizer = Av1Reconstruction.GetAcQuantizer(_quantizerIndex, _settings.BitDepth);
        _decisions.Lambda = Math.Max(1, (123 * quantizer * quantizer) / 64);
        _decisions.QuantizerRounding = Av1EncoderDecisions.DefaultQuantizerRounding;
        if (_decisions.ThoroughLevelOptimization)
        {
            // The optimization lowers the levels itself: it starts from the nearest ones, and gives its best with 0.85
            // times the multiplier. The coarsest quantizers, which no quantizer follows, raise it by up to a half, so
            // that the lowest qualities keep getting smaller
            _decisions.QuantizerRounding = 128;
            _decisions.Lambda = Math.Max(1, _decisions.Lambda * 85 / 100);
            _decisions.Lambda += _decisions.Lambda * Math.Max(0, _quantizerIndex - 191) / 128;
        }

        // The multiplier of a sum of absolute differences is the square root of the one of a squared error: 0.35 times
        // the quantizer step
        _decisions.MotionLambda = Math.Max(1, 11 * quantizer);

        // The second search of the blocks optimizes the levels as above, with a lower multiplier: the blocks that it
        // starts from were chosen without the optimization, and a quality keeps its error with 0.75 times the multiplier
        _refinedDecisions.Lambda = Math.Max(1, _decisions.Lambda * 75 / 100);
        _refinedDecisions.MotionLambda = _decisions.MotionLambda;
        _refinedDecisions.QuantizerRounding = 128;

        if (_decisions.SurveyMargin > 0)
        {
            _surveyDecisions.Lambda = _decisions.Lambda;
            _surveyDecisions.MotionLambda = _decisions.MotionLambda;
            _surveyDecisions.QuantizerRounding = Av1EncoderDecisions.DefaultQuantizerRounding;

            // The search that follows the survey leaves out some of the candidates that would save bits: with 0.9 times the
            // multiplier, its files are 0.4% smaller at equal PSNR
            _decisions.Lambda = Math.Max(1, _decisions.Lambda * 90 / 100);
        }
    }

    private bool AllowsBlockCopy(ScreenContent screenContent) => screenContent switch
    {
        ScreenContent.None => false,
        ScreenContent.Part => _settings.Lossless || (_decisions.LossyBlockCopy && _decisions.MixedBlockCopy),
        _ => _settings.Lossless || _decisions.LossyBlockCopy,
    };

    private void StartFrame()
    {
        // A frame that is not a key frame is predicted from the frame that precedes it, which every reference slot holds:
        // the distributions it starts with are the ones that the previous frame ended with
        var isKeyFrame = _frameIndex is 0 || (_settings.KeyFrameInterval > 0 && _frameIndex % _settings.KeyFrameInterval is 0);
        var screenContent = _screenContent ?? GetScreenContent(_workspace.GetSource(0), _sequence.BitDepth);
        _screenContent = null;

        // Intra block copy turns the in-loop filters off: it is for the lossless frames, which have none, and for the lossy
        // pages of few colors, where the copies save much more than the filters. Below the highest effort, a page that is
        // mostly photographs keeps its filters, without which the edges of their blocks show at low quality. A block copies
        // samples that are five superblocks behind it: a frame of a few superblocks has few of them, and the flag that
        // each of its blocks would code costs more than its rare copies save (measured on the avif-quality report)
        var superblocks = (long)((_settings.Width + 63) >> 6) * ((_settings.Height + 63) >> 6);
        var allowsBlockCopy = isKeyFrame && _decisions.IntraBlockCopy && AllowsBlockCopy(screenContent) && superblocks >= MinBlockCopySuperblocks;
        if (_decisions.RefinesBlocks)
        {
            // The copies and the palettes of the second search repeat the samples of a page for few bits, where the first one
            // alone kept them nearly exact at every quality: a finer quantizer keeps the error that a quality had, for
            // nearly the same size at equal quality
            var quantizerIndex = GetQuantizerIndex(_settings.Quality, _decisions.ThoroughLevelOptimization);
            SetQuantizer(allowsBlockCopy ? Math.Max(1, quantizerIndex * 92 / 100) : quantizerIndex);
        }

        // The fewest tiles that the limits allow, unless the settings ask for more
        var limits = Av1FrameHeaderParser.ComputeTileLimits(_sequence.Use128x128Superblock, 2 * ((_settings.Width + 7) >> 3), 2 * ((_settings.Height + 7) >> 3));
        var tileColsLog2 = Math.Clamp(_settings.MinTileColsLog2, limits.MinLog2TileCols, limits.MaxLog2TileCols);
        var syntax = new Av1FrameHeader
        {
            FrameType = isKeyFrame ? Av1Constants.KeyFrame : Av1Constants.InterFrame,
            ShowFrame = true,
            PrimaryRefFrame = isKeyFrame ? Av1Constants.PrimaryRefNone : 0,
            RefreshFrameFlags = (1 << Av1Constants.NumRefFrames) - 1,
            InterpolationFilter = Av1Constants.Eighttap,
            AllowScreenContentTools = screenContent is not ScreenContent.None,
            AllowIntrabc = allowsBlockCopy,
            OrderHint = _sequence.EnableOrderHint ? _frameIndex & ((1 << _sequence.OrderHintBits) - 1) : 0,
            TileColsLog2 = tileColsLog2,
            TileRowsLog2 = Math.Clamp(_settings.MinTileRowsLog2, Math.Max(limits.MinLog2Tiles - tileColsLog2, 0), limits.MaxLog2TileRows),
            TileSizeBytes = 4,
            BaseQIdx = _quantizerIndex,
            TxMode = !_settings.Lossless && (_decisions.TransformSizeDepth > 0 || _decisions.RefinesBlocks) ? Av1Constants.TxModeSelect : Av1Constants.TxModeLargest,

            // The damping of CDEF grows with the quantizer: 3 to 6
            CdefDamping = 3 + Math.Min(3, _quantizerIndex >> 6),
        };

        if (_sequence.EnableRestoration)
        {
            // Every unit of every plane may have a Wiener filter, which is chosen when the frame is filtered. The units
            // are the largest ones: their coefficients are a few bytes, which a small unit seldom pays back
            for (var plane = 0; plane < _sequence.PlaneCount; plane++)
            {
                syntax.FrameRestorationType[plane] = (byte)Av1Constants.RestoreWiener;
                syntax.LoopRestorationSize[plane] = Av1Constants.RestorationTilesizeMax;
            }
        }

        _workspace.UpdateDistortionWeights(_settings.BitDepth);
        _syntax = syntax;
        IsKeyFrame = syntax.FrameType is Av1Constants.KeyFrame;
        var header = ParseFrameHeader(syntax);
        _coding.BeginFrame(_sequence, header);
        if (_tileSizes.Length < header.TileCount)
        {
            _tileSizes = new int[header.TileCount];
            _tapeEnds = new long[header.TileCount];
        }

        // The units of the loop restoration and the strengths of the 64x64 blocks of CDEF are coded with the superblocks, and
        // chosen after the last one: the syntax elements of the frame are kept, and written once the frame is filtered
        _defersSymbols = header.UsesLr || DefersSymbols || (_decisions.BlockCdefStrengths && _sequence.EnableCdef && !header.CodedLossless && !header.AllowIntrabc);
        _workspace.Tape.Reset();
        _tileData.Reset();
        _tile = 0;

        // A frame of intra block copy codes its tiles on one worker: the table of the blocks that a block may copy has an
        // entry per sample of the frame
        _workers = header.AllowIntrabc ? 1 : Av1TileWorkers.GetWorkerCount(_settings.MaxDegreeOfParallelism, header.TileCount, (long)_settings.Width * _settings.Height);
        if (_workers > 1)
        {
            PrepareTileWorkers(header);
        }
        else
        {
            BeginTile(header);
        }
    }

    // Rents what the workers of the tiles need, on the calling thread and before any tile starts: the first worker is the
    // encoder, with a tile output of its own, and the other ones keep their state from one frame to the next
    private void PrepareTileWorkers(Av1FrameHeader header)
    {
        if (_tapeStarts.Length < header.TileCount)
        {
            _tapeStarts = new long[header.TileCount];
            _tapeOwners = new int[header.TileCount];
            _dataOwners = new int[header.TileCount];
            _dataOffsets = new int[header.TileCount];
        }

        _firstWorkerData ??= new PooledPayloadWriter(_scope);
        // A worker that cannot be rented leaves the ones before it to Dispose
        if (_tileWorkers.Length < _workers - 1)
        {
            var created = _tileWorkers.Length;
            Array.Resize(ref _tileWorkers, _workers - 1);
            for (var i = created; i < _tileWorkers.Length; i++)
            {
                _tileWorkers[i] = new TileWorker(_scope, _workspace, header.MiCols);
            }
        }

        var predicts = !header.FrameIsIntra || header.AllowIntrabc;
        for (var i = 0; i < _workers - 1; i++)
        {
            var worker = _tileWorkers[i]!;
            if (predicts)
                worker.InterScratch ??= new Av1InterScratch(_scope);

            worker.Workspace.Tape.Reset();
        }
    }

    // Encodes the tiles of the frame by several workers, each taking the next tile that is left, in its own workspace,
    // with its own distributions and its own output: the tiles are the same whichever worker codes them, and are appended
    // to the tile data in the order of the tiles
    private void EncodeTiles(CancellationToken cancellationToken)
    {
        var frame = _coding.CurrentFrame!;
        var header = frame.Header;
        var sbSize4 = _sequence.Use128x128Superblock ? 32 : 16;
        ResetTileOutputs();
        Av1TileWorkers.Run(_workers, header.TileCount, (worker, tile) =>
        {
            var state = GetTileWorker(worker);
            var context = state.Context;
            var tileRow = tile / header.TileCols;
            var tileCol = tile % header.TileCols;
            _coding.BeginTile(context);
            if (_defersSymbols)
            {
                _tapeOwners[tile] = worker;
                _tapeStarts[tile] = state.Workspace.Tape.Position;
            }
            else
            {
                _dataOwners[tile] = worker;
                _dataOffsets[tile] = state.Output.Length;
                state.Symbols.Initialize(state.Output, header.DisableCdfUpdate);
            }

            for (var row = header.MiRowStarts[tileRow]; row < header.MiRowStarts[tileRow + 1]; row += sbSize4)
            {
                var coder = new Av1TileCoder(frame, _coding.State, state.Workspace, state.Symbols, state.Scratch, _coding.References, state.InterScratch, context, cancellationToken);
                coder.SetDecisions(_decisions, _refinedDecisions, _surveyDecisions);
                coder.SetDeferred(_defersSymbols);
                coder.EncodeSuperblockRow(tileRow, tileCol, row);
            }

            if (_defersSymbols)
            {
                _tapeEnds[tile] = state.Workspace.Tape.Position;
            }
            else
            {
                _tileSizes[tile] = state.Symbols.Finish();
                _coding.EndTile(header, tile, context);
            }
        });

        if (!_defersSymbols)
        {
            AppendTileOutputs(header.TileCount);
            _coding.EndTiles(header);
        }
    }

    // Writes the tiles of a frame whose syntax elements were kept by the workers of its tiles, like WriteDeferredTiles
    private void WriteDeferredTilesInParallel(CancellationToken cancellationToken)
    {
        var frame = _coding.CurrentFrame!;
        var header = frame.Header;
        ResetTileOutputs();
        Av1TileWorkers.Run(_workers, header.TileCount, (worker, tile) =>
        {
            var state = GetTileWorker(worker);
            var context = state.Context;
            _coding.BeginTile(context);
            _dataOwners[tile] = worker;
            _dataOffsets[tile] = state.Output.Length;
            state.Symbols.Initialize(state.Output, header.DisableCdfUpdate);
            var tape = GetTileWorker(_tapeOwners[tile]).Workspace.Tape.Read(_tapeStarts[tile], _tapeEnds[tile]);
            var coder = new Av1TileCoder(frame, _coding.State, state.Workspace, state.Symbols, state.Scratch, _coding.References, state.InterScratch, context, cancellationToken);
            coder.ReplayTape(tile / header.TileCols, tile % header.TileCols, tape);
            _tileSizes[tile] = state.Symbols.Finish();
            _coding.EndTile(header, tile, context);
        });

        AppendTileOutputs(header.TileCount);
        _coding.EndTiles(header);
    }

    private void ResetTileOutputs()
    {
        _firstWorkerData!.Reset();
        for (var i = 0; i < _workers - 1; i++)
        {
            _tileWorkers[i]!.Output.Reset();
        }
    }

    // The tiles in the order of the tiles, in the tile data of the frame
    private void AppendTileOutputs(int tileCount)
    {
        _tileData.Reset();
        for (var tile = 0; tile < tileCount; tile++)
        {
            var output = _dataOwners[tile] is 0 ? _firstWorkerData! : _tileWorkers[_dataOwners[tile] - 1]!.Output;
            _tileData.Write(output.WrittenSpan.Slice(_dataOffsets[tile], _tileSizes[tile]));
        }
    }

    // The state of a worker of the tiles: the one of the encoder for the first one
    private TileWorkerState GetTileWorker(int worker)
    {
        if (worker is 0)
            return new TileWorkerState(_workspace, _symbols, _firstWorkerData!, _coding.Scratch!, _coding.InterScratch, _coding.TileContext);

        var state = _tileWorkers[worker - 1]!;
        return new TileWorkerState(state.Workspace, state.Symbols, state.Output, state.Scratch, state.InterScratch, state.Context.Span);
    }

    // Writes the header and reads it back: the derived variables of the frame are the ones of a decoder
    private Av1FrameHeader ParseFrameHeader(Av1FrameHeader syntax)
    {
        _frameData.Reset();
        var writer = new Av1BitWriter(_frameData);
        Av1HeaderWriter.WriteFrameHeader(ref writer, _sequence, syntax);
        writer.WriteTrailingBits();
        var data = _frameData.WrittenSpan;
        var reader = new Av1BitReader(data);
        var obu = new Av1ObuHeader(Av1Constants.ObuFrameHeader, HasExtension: false, TemporalId: 0, SpatialId: 0, HeaderLength: 0, data.Length);
        return Av1FrameHeaderParser.Parse(ref reader, _sequence, obu, _coding.Slots, _coding.RefValid);
    }

    private void BeginTile(Av1FrameHeader header)
    {
        _coding.BeginTile();
        if (!_defersSymbols)
            _symbols.Initialize(_tileData, header.DisableCdfUpdate);

        _row = header.MiRowStarts[_tile / header.TileCols];
    }

    // Returns whether the last row of the last tile is encoded
    private bool EncodeSuperblockRow(CancellationToken cancellationToken)
    {
        var frame = _coding.CurrentFrame!;
        var header = frame.Header;
        var tileRow = _tile / header.TileCols;
        var tileCol = _tile % header.TileCols;
        var coder = new Av1TileCoder(frame, _coding.State, _workspace, _symbols, _coding.Scratch!, _coding.References, _coding.InterScratch, _coding.TileContext, cancellationToken);
        coder.SetDecisions(_decisions, _refinedDecisions, _surveyDecisions);
        coder.SetDeferred(_defersSymbols);
        coder.EncodeSuperblockRow(tileRow, tileCol, _row);
        _row += _sequence.Use128x128Superblock ? 32 : 16;
        if (_row < header.MiRowStarts[tileRow + 1])
            return false;

        if (_defersSymbols)
        {
            _tapeEnds[_tile] = _workspace.Tape.Position;
        }
        else
        {
            _tileSizes[_tile] = _symbols.Finish();
            _coding.EndTile(header, _tile);
        }

        _tile++;
        if (_tile < header.TileCount)
        {
            BeginTile(header);
            return false;
        }

        if (!_defersSymbols)
            _coding.EndTiles(header);

        return true;
    }

    // Writes the tiles of a frame whose syntax elements were kept: each tile again from the distributions of the frame,
    // with the loop restoration units of each superblock. The distributions that the frame ends with are the ones of
    // this pass, which adapt to the units too
    private void WriteDeferredTiles(CancellationToken cancellationToken)
    {
        var frame = _coding.CurrentFrame!;
        var header = frame.Header;
        var tape = _workspace.Tape;
        var start = 0L;
        for (var tile = 0; tile < header.TileCount; tile++)
        {
            _coding.BeginTile();
            _symbols.Initialize(_tileData, header.DisableCdfUpdate);
            var coder = new Av1TileCoder(frame, _coding.State, _workspace, _symbols, _coding.Scratch!, _coding.References, _coding.InterScratch, _coding.TileContext, cancellationToken);
            coder.ReplayTape(tile / header.TileCols, tile % header.TileCols, tape.Read(start, _tapeEnds[tile]));
            start = _tapeEnds[tile];
            _tileSizes[tile] = _symbols.Finish();
            _coding.EndTile(header, tile);
        }

        _coding.EndTiles(header);
    }

    private void FinishFrame(CancellationToken cancellationToken)
    {
        var frame = _coding.CurrentFrame!;
        var header = frame.Header;
        var syntax = _syntax!;
        RestoredUnitCount = 0;
        if (header.CodedLossless || header.AllowIntrabc)
        {
            // A lossless frame has no filter, and neither has a frame with intra block copy
            _coding.PostFilter.Apply(_scope, frame, _coding.State, Av1InLoopFilters.All, cancellationToken);
        }
        else
        {
            Av1FilterSearch.Run(_scope, _coding.PostFilter, frame, _coding.State, _workspace, syntax, _decisions, cancellationToken);
            if (header.UsesLr)
            {
                Av1RestorationSearch.Run(_scope, _coding.PostFilter, frame, _coding.State, _workspace, _decisions, syntax, cancellationToken);
                _coding.PostFilter.Apply(_scope, frame, _coding.State, Av1InLoopFilters.Restoration, cancellationToken, boundariesSaved: true);
                for (var plane = 0; plane < frame.PlaneCount; plane++)
                {
                    var units = _coding.State.GetLoopRestorationUnits(plane);
                    for (var i = 0; i < units.Length; i += Av1FrameState.LoopRestorationUnitLength)
                    {
                        if (units[i] is not Av1Constants.RestoreNone)
                            RestoredUnitCount++;
                    }
                }
            }
        }

        if (_defersSymbols)
        {
            if (_workers > 1)
            {
                WriteDeferredTilesInParallel(cancellationToken);
            }
            else
            {
                WriteDeferredTiles(cancellationToken);
            }
        }

        _reconstruction = _coding.StoreFrame();

        // The size of a tile is coded with the fewest bytes that hold the largest one
        var tileCount = header.TileCount;
        var tileSizeBytes = 1;
        for (var i = 0; i < tileCount - 1; i++)
        {
            while (tileSizeBytes < 4 && (uint)(_tileSizes[i] - 1) >= 1u << (8 * tileSizeBytes))
            {
                tileSizeBytes++;
            }
        }

        syntax.TileSizeBytes = tileSizeBytes;

        // Section 5.10 "Frame OBU syntax": the frame header, then the tile group (section 5.11.1)
        _frameData.Reset();
        var writer = new Av1BitWriter(_frameData);
        Av1HeaderWriter.WriteFrameHeader(ref writer, _sequence, syntax);
        writer.ByteAlign();
        if (tileCount > 1)
        {
            writer.WriteFlag(false); // tile_start_and_end_present_flag
            writer.ByteAlign();
        }

        var tiles = _tileData.WrittenSpan;
        var offset = 0;
        for (var i = 0; i < tileCount; i++)
        {
            if (i < tileCount - 1)
                writer.WriteLittleEndian((uint)(_tileSizes[i] - 1), tileSizeBytes); // tile_size_minus_1

            _frameData.Write(tiles.Slice(offset, _tileSizes[i]));
            offset += _tileSizes[i];
        }

        // A key frame starts with the sequence header, so that a decoder can start from it
        _payload.Reset();
        if (IsKeyFrame)
            Av1ObuWriter.Write(_payload, Av1Constants.ObuSequenceHeader, _sequenceHeader);

        Av1ObuWriter.Write(_payload, Av1Constants.ObuFrame, _frameData.WrittenSpan);
    }

    // The state of a worker of the tiles, the encoder or a TileWorker
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct TileWorkerState(Av1EncoderWorkspace workspace, Av1SymbolEncoder symbols, PooledPayloadWriter output, Av1TileScratch scratch, Av1InterScratch? interScratch, Span<ushort> context)
    {
        public Av1EncoderWorkspace Workspace { get; } = workspace;

        public Av1SymbolEncoder Symbols { get; } = symbols;

        public PooledPayloadWriter Output { get; } = output;

        public Av1TileScratch Scratch { get; } = scratch;

        public Av1InterScratch? InterScratch { get; } = interScratch;

        public Span<ushort> Context { get; } = context;
    }

    // What a worker that encodes tiles at the same time as the encoder has of its own: the search state, the symbol
    // encoder and the output of its tiles, the distributions of its tile and the working buffers of the blocks (above
    // context included) and of the inter prediction. The source planes are the ones of the encoder
    private sealed class TileWorker : IDisposable
    {
        public TileWorker(AllocationScope scope, Av1EncoderWorkspace shared, int miCols)
        {
            try
            {
                Workspace = new Av1EncoderWorkspace(scope, shared);
                Output = new PooledPayloadWriter(scope);
                Scratch = new Av1TileScratch(scope);
                Scratch.PrepareAboveContext(scope, miCols);
                Context = Av1PooledArray<ushort>.Rent(scope, Av1CdfLayout.TotalLength, clear: false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public Av1EncoderWorkspace Workspace { get; }

        public Av1SymbolEncoder Symbols { get; } = new();

        public PooledPayloadWriter Output { get; }

        public Av1TileScratch Scratch { get; }

        public Av1InterScratch? InterScratch { get; set; }

        public Av1PooledArray<ushort> Context { get; }

        public void Dispose()
        {
            Workspace?.Dispose();
            Output?.Dispose();
            Scratch?.Dispose();
            InterScratch?.Dispose();
            Context?.Dispose();
        }
    }
}
