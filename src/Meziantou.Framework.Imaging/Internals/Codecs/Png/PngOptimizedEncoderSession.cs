using System.IO.Compression;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The encoding state of a static PNG or an APNG written at the effort 9 (<see cref="PngEncoder.Effort"/>): the candidate
/// encodings are compressed to a byte counter (<see cref="PngImageDataEncoder.StartSource"/>) and the smallest is written.
/// It also writes the still images of <see cref="PngPixelLayout.Narrowest"/> at the other efforts, which only chooses the layout, from the analysis
/// alone: the candidate with the smallest unfiltered data, compressed once with the filter strategy and the level of the
/// encoder.
/// </summary>
/// <remarks>
/// <para>
/// <b>Rendered pages</b> (<see cref="PngEncoder.ScreenContent"/>, still images with 8-bit samples). The layout is the one of
/// <see cref="PngPixelLayout.Narrowest"/>, except for an opaque page with more than 256 colors: RGB has a byte less per
/// pixel, but the deflater finds the repeated pixels of text better when a pixel has 4 bytes, so a sample of the page is
/// compressed with both (<see cref="PlanScreenContent"/>). The filters follow the content of the rows
/// (<see cref="PngRowContent"/>), and the level what the sample shows: a higher one where it pays for its time.
/// </para>
/// <para>
/// <b>Layout.</b> <see cref="ValidateFrame"/> analyzes every image given before the header (<see cref="PngLayoutAnalysis"/>):
/// every image of an eager save, the first image of a sequential writer. The first operation then compresses every known
/// image (<see cref="PlanFrames"/> gives the images of an eager save) with each candidate layout, with the filter strategy
/// that suits the layout, and keeps the layout of the smallest total (its <c>PLTE</c> and <c>tRNS</c> chunks included).
/// The frames of an eager save are compressed as the regions that differ from the previous frame, with SOURCE and, when
/// the layout has a transparent value and it is exact, OVER; the smallest counts. This is how the layouts that only add a
/// transparent value for the OVER frames (an unused color key, a transparent palette entry) are weighed.
/// Later frames are checked against it (<see cref="PngOptimizedLayout.FindMismatch"/>).
/// </para>
/// <para>
/// <b>Images.</b> A still image, the poster and frame zero without a poster cover the canvas: their filter strategy is the
/// smallest of the strategies allowed by <see cref="PngEncoder.Filter"/>. An APNG frame is a region of the canvas, and the
/// region, its blending and the disposal of the previous frame are chosen first: for each disposal (NONE, BACKGROUND, and
/// PREVIOUS unless the previous frame is frame zero, for which the specification makes it BACKGROUND), the region is the
/// bounding box of the pixels that differ from the canvas the disposal leaves, and OVER blending is possible when every
/// such pixel is opaque, or not fully transparent on a fully transparent canvas pixel (both give the source exactly), and
/// the layout has a transparent value for the unchanged pixels. The variants are compressed with the filter strategy of
/// the layout, then the other strategies with the smallest variant. Frame zero after a poster is drawn on the transparent
/// black canvas. An unchanged frame is a 1x1 region.
/// </para>
/// <para>
/// <b>Deferral.</b> The <c>fcTL</c> of a frame holds its disposal, which is chosen with the next frame: a frame that is not
/// the last one is written during the operation of the next frame, from private copies of wide pixels (<see cref="PngCanvas"/>):
/// the displayed frame, and the canvas it is drawn on (needed by PREVIOUS and by OVER). The last frame, the poster and a still
/// image are written in their own operation.
/// </para>
/// <para>
/// Every step does a bounded amount of work per <see cref="Encode"/> call: a band of scanlines of one candidate, of the
/// comparison of a frame with the canvas, or of a copy, so that the writer checks cancellation between them.
/// </para>
/// </remarks>
internal sealed class PngOptimizedEncoderSession : ImageEncoderSession
{
    private static readonly PngFilter[] AllFilters = [PngFilter.None, PngFilter.Sub, PngFilter.Up, PngFilter.Average, PngFilter.Paeth, PngFilter.Adaptive];

    // The settings that the default encoder chooses from with the adaptive filter (PngImageDataEncoder.ChooseStrategy): a search for matches, literals only, and runs
    private static readonly PngDataSettings[] DefaultSettings =
    [
        new(PngFilter.Adaptive, PngZlib.DefaultLevel),
        new(PngFilter.Adaptive, PngZlib.DefaultLevel, ZLibCompressionStrategy.HuffmanOnly, ByEntropy: true),
        new(PngFilter.Adaptive, PngZlib.DefaultLevel, ZLibCompressionStrategy.RunLengthEncoding, ByEntropy: true),
    ];

    // The filter strategies of a truecolor or grayscale image, the ones that are the smallest most often first, so that the next ones are abandoned sooner
    private static readonly (PngFilter Filter, bool ByEntropy)[] RankedFilters =
    [
        (PngFilter.Adaptive, true),
        (PngFilter.Adaptive, false),
        (PngFilter.Paeth, false),
        (PngFilter.Sub, false),
        (PngFilter.Average, false),
        (PngFilter.Up, false),
        (PngFilter.None, false),
    ];

    private readonly PngEncoder _encoder;
    private readonly bool _layoutOnly;
    private readonly bool _screenContent;
    private readonly bool _animated;
    private readonly int _expectedFrameCount;
    private readonly bool _isWide16;
    private readonly PixelFormat _wideFormat;
    private readonly Rectangle _canvasRegion;
    private readonly PngFilter[] _filters;
    private readonly PngMetadataWriter _metadata;
    private readonly List<Trial> _trials = [];

    // The SOURCE layout trials of the chosen layout, whose sizes the trials of the plan that follows reuse
    private readonly List<Trial> _layoutTrials = [];
    private readonly Diff[] _diffs = new Diff[3];
    private PngLayoutAnalysis? _analysis;
    private PngIndexedRows? _palette;
    private PngFrameRows? _rows;
    private PngFrameRows? _referenceRows;
    private (Rectangle Region, bool OverExact)[]? _plannedRegions;
    private PngRegionScanlines? _scanlines;
    private PngImageDataEncoder? _data;
    private PngCanvas? _displayed;
    private PngCanvas? _canvas;
    private PngOptimizedLayout? _layout;
    private List<PngOptimizedLayout>? _candidates;
    private PngOptimizedLayout? _unoptimizedLayout;
    private ImageFrame? _plannedPoster;
    private IReadOnlyList<ImageFrame>? _plannedFrames;

    private Step _step;
    private ImageFrame? _frame;
    private bool _isPoster;
    private int _index;
    private bool _lastImage;
    private (ushort Numerator, ushort Denominator)? _delay;
    private int _metadataIndex;
    private bool _headerWritten;
    private bool _posterWritten;
    private uint _sequenceNumber;
    private int _trialIndex;
    private bool _trialStarted;
    private FilterStage _filterStage;
    private ImageContent _content;
    private int _diffCount;
    private int _row;
    private bool _writeStarted;
    private int _screenContentLevel;
    private bool _filterFollowsContent;
    private PngDataSettings _photographSettings;
    private PngDataSettings _optimalSettings;
    private FramePlan _plan;

    // The datastream of the optimal trial of the image of the operation, then of its plan
    private PngOptimalData? _optimalData;
    private PendingFrame? _pending;

    public PngOptimizedEncoderSession(ImageEncoderSessionOptions options)
        : base(options)
    {
        _encoder = (PngEncoder)options.Encoder;
        _animated = options.Capabilities.IsAnimated;
        _screenContent = _encoder.ScreenContent && SupportsScreenContent(options);
        _layoutOnly = _screenContent || _encoder.Effort != PngZlib.SearchEffort;
        if (_layoutOnly && _animated)
            throw new ArgumentException("PngPixelLayout.Narrowest only applies to still images.", nameof(options));

        _expectedFrameCount = options.ExpectedFrameCount ?? throw new ArgumentException("PNG output requires an expected frame count.", nameof(options));
        if (!_animated && _expectedFrameCount != 1)
            throw new ArgumentException("A static PNG has a single frame.", nameof(options));

        _isWide16 = PixelFormats.GetBitsPerComponent(options.PixelFormat) == 16;
        _wideFormat = _isWide16 ? PixelFormat.Rgba64 : PixelFormat.Rgba32;
        _canvasRegion = new Rectangle(0, 0, options.CanvasSize.Width, options.CanvasSize.Height);
        _filters = _screenContent ? [PngFilter.Adaptive] : _encoder.Filter == PngFilter.Adaptive ? AllFilters : [_encoder.Filter];
        _metadata = new PngMetadataWriter(options.Metadata, _layoutOnly ? PngZlib.GetLevel(_encoder.Effort) : PngZlib.SmallestLevel, options.Scope);
        var width = options.CanvasSize.Width;
        try
        {
            // The colors of the opaque pixels serve the tRNS color key, which the layout analysis alone does not weigh
            var trackOpaqueColors = !_layoutOnly && (PixelFormats.HasAlpha(options.PixelFormat) || (_animated && _expectedFrameCount > 1));
            _analysis = new PngLayoutAnalysis(options.Scope, _isWide16, width, trackOpaqueColors, PixelFormats.HasAlpha(options.PixelFormat), !PixelFormats.IsGrayscale(options.PixelFormat));
            _rows = new PngFrameRows(options.Scope, _wideFormat, width);
            if (_animated && _expectedFrameCount > 1)
            {
                _referenceRows = new PngFrameRows(options.Scope, _wideFormat, width);
            }
            _scanlines = new PngRegionScanlines(options.Scope, width);

            // The longest scanline is the one of a full row of RGBA samples of the wide bit depth
            var maxScanlineLength = (long)width * PixelFormats.GetBytesPerPixel(_wideFormat);
            if (maxScanlineLength + 1 > CheckedSizes.MaxBufferLength)
                throw CheckedSizes.CreateOverflowException(options.Scope.Limits);

            _data = new PngImageDataEncoder(options.Scope, (int)maxScanlineLength, _encoder.Interlaced);
        }
        catch
        {
            DisposeState();
            throw;
        }
    }

    private enum Step
    {
        None,
        LayoutTrial,
        Header,
        Metadata,
        Compare,
        VariantTrials,
        FilterTrials,
        WritePending,
        WriteImage,
        Copy,
        Trailer,
    }

    /// <summary>The stages of <see cref="Step.FilterTrials"/> (<see cref="StartNextFilterTrials"/>).</summary>
    private enum FilterStage
    {
        Probe,
        Rank,
        Smallest,
        Optimal,
        Last,
        Done,
    }

    private enum ImageContent
    {
        Drawing,
        Photograph,
        NoisyPhotograph,
    }

    public override void ValidateFrame(ImageFrame frame, bool isPoster)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_animated && !isPoster)
        {
            _ = AnimationTiming.ToApngDelay(frame.Metadata.Duration, _encoder.DurationRounding);
        }

        var rows = _rows ?? throw new InvalidOperationException("Every image of the PNG output was already written.");
        rows.SetFrame(frame);
        try
        {
            if (_layout is null)
            {
                var status = _analysis!.Add(rows, !_screenContent && _encoder.PixelLayout == PngPixelLayout.Indexed, out var x, out var y);
                if (status != PngIndexedRowStatus.Ok)
                    throw CreateColorException(status, x, y);

                return;
            }

            for (var y = 0; y < rows.Height; y++)
            {
                var mismatch = _layout.FindMismatch(rows.GetRow(y), out var x);
                if (mismatch != PngLayoutMismatch.None)
                    throw CreateMismatchException(mismatch, x, y);
            }
        }
        finally
        {
            rows.SetFrame(null);
        }
    }

    public override void PlanFrames(ImageFrame? poster, IReadOnlyList<ImageFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (_layout is not null)
            return;

        _plannedPoster = poster;
        _plannedFrames = frames;
        if (_referenceRows is not { } previous || frames.Count < 2)
            return;

        // The layout trial compresses the frames as the regions that differ from the previous frame (the canvas the NONE
        // disposal leaves), with SOURCE and, where it is exact, OVER: what the frames cost with each candidate, the color key
        // or the transparent palette entry that only OVER frames use included
        var rows = _rows!;
        _plannedRegions = new (Rectangle Region, bool OverExact)[frames.Count];
        try
        {
            for (var i = 0; i < frames.Count; i++)
            {
                if (i == 0 && poster is null)
                {
                    _plannedRegions[i] = (_canvasRegion, false);
                    continue;
                }

                rows.SetFrame(frames[i]);
                previous.SetFrame(i == 0 ? null : frames[i - 1]);
                var diff = new Diff(new PngCanvasReference(i == 0 ? null : previous, Rectangle.Empty), PngFrameControl.DisposeNone);
                for (var y = 0; y < rows.Height; y++)
                {
                    CompareRow(rows.GetRow(y), y, ref diff);
                }

                _plannedRegions[i] = (diff.GetRegion(), diff.OverExact && i > 0);
            }
        }
        finally
        {
            rows.SetFrame(null);
            previous.SetFrame(null);
        }
    }

    public override void BeginPosterFrame(ImageFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!_animated)
            throw new InvalidOperationException("A static PNG has no poster frame.");

        if (_posterWritten || _headerWritten)
            throw new InvalidOperationException("The APNG poster frame is written once, before frame zero.");

        _posterWritten = true;
        Begin(frame, isPoster: true, index: -1, delay: null, lastImage: false);
    }

    public override void BeginFrame(ImageFrame frame, int index)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (index < 0 || index >= _expectedFrameCount)
            throw new InvalidOperationException(_animated ? "The frame index exceeds the expected frame count." : "A static PNG has a single frame.");

        var delay = _animated ? AnimationTiming.ToApngDelay(frame.Metadata.Duration, _encoder.DurationRounding) : ((ushort, ushort)?)null;
        Begin(frame, isPoster: false, index, delay, lastImage: index == _expectedFrameCount - 1);
    }

    public override void BeginComplete(int frameCount)
    {
        if (frameCount != _expectedFrameCount)
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{frameCount} frame(s) were written but the output declares {_expectedFrameCount}."));

        _step = Step.Trailer;
    }

    public override bool Encode(ImageOutputBuffer output)
    {
        ArgumentNullException.ThrowIfNull(output);
        switch (_step)
        {
            case Step.LayoutTrial:
                if (!RunLayoutTrial())
                    return false;

                _step = Step.Header;
                return false;

            case Step.Header:
                PngChunkWriter.WriteSignature(output);
                PngEncoderCodec.WriteHeader(output, Options.CanvasSize, _layout!.BitDepth, _layout.ColorType, _encoder.Interlaced);
                if (_animated)
                {
                    PngEncoderCodec.WriteAnimationControl(output, _expectedFrameCount, Options.Animation?.TotalPlays);
                }

                _headerWritten = true;
                _step = Step.Metadata;
                return false;

            case Step.Metadata:
                if (_metadataIndex < _metadata.Count)
                {
                    _metadata.Write(_metadataIndex++, output);
                    return false;
                }

                // PLTE and tRNS follow every metadata chunk (iCCP must precede PLTE) and precede the first image
                _layout!.WriteAncillaryChunks(output);
                _metadata.WriteChunks(PngChunkPosition.BeforeImageData, output);
                StartPlan();
                return false;

            case Step.Compare:
                if (!RunCompare())
                    return false;

                StartVariantTrials();
                return false;

            case Step.VariantTrials:
                if (!RunTrials())
                    return false;

                StartFilterTrials();
                return false;

            case Step.FilterTrials:
                if (!RunTrials() || StartNextFilterTrials())
                    return false;

                EndPlan();
                return false;

            case Step.WritePending:
                if (!WritePending(output))
                    return false;

                _step = WritesNow ? Step.WriteImage : Step.Copy;
                return false;

            case Step.WriteImage:
                if (!WriteImage(output))
                    return false;

                EndOperation();
                if (_lastImage)
                {
                    DisposeState();
                }

                return true;

            case Step.Copy:
                if (!Copy())
                    return false;

                EndOperation();
                return true;

            case Step.Trailer:
                _metadata.WriteChunks(PngChunkPosition.AfterImageData, output);
                PngChunkWriter.Write(output, PngChunkWriter.Iend, []);
                _step = Step.None;
                return true;

            default:
                throw new InvalidOperationException("No PNG encoding operation is in progress.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        DisposeState();
        base.Dispose(disposing);
    }

    /// <summary>Gets a value indicating whether the image of the operation is written in its own operation (not deferred).</summary>
    private bool WritesNow => !_animated || _isPoster || _lastImage;

    /// <summary>Gets the region of the deferred frame, or an empty rectangle.</summary>
    private Rectangle PreviousRegion => _pending?.Region ?? Rectangle.Empty;

    private static PngFilter GetNaturalFilter(PngOptimizedLayout layout, PngFilter[] filters)
        => filters.Length == 1 ? filters[0] : layout.SuitsAdaptiveFilter ? PngFilter.Adaptive : PngFilter.None;

    private void Begin(ImageFrame frame, bool isPoster, int index, (ushort Numerator, ushort Denominator)? delay, bool lastImage)
    {
        if (_data is null)
            throw new InvalidOperationException("Every image of the PNG output was already written.");

        _frame = frame;
        _isPoster = isPoster;
        _index = index;
        _delay = delay;
        _lastImage = lastImage;
        _step = Step.LayoutTrial;
        if (_headerWritten)
        {
            StartPlan();
        }
    }

    private void EndOperation()
    {
        _frame = null;
        _rows?.SetFrame(null);
        _step = Step.None;
    }

    /// <summary>Compresses the known images with every candidate layout, one band per call, and keeps the smallest.</summary>
    /// <returns><see langword="true"/> once the layout is chosen.</returns>
    private bool RunLayoutTrial()
    {
        if (_candidates is null)
        {
            var paletteOnly = !_screenContent && _encoder.PixelLayout == PngPixelLayout.Indexed;
            var addTransparency = _animated && _expectedFrameCount > 1;
            var profile = Options.Metadata.IccProfile;
            var allowGray = profile is null || ColorProfileCompatibility.IsCompatible(profile, PixelFormat.Gray8);
            var allowColor = profile is null || ColorProfileCompatibility.IsCompatible(profile, PixelFormat.Rgb24);
            // The frames of an animation are regions of the canvas, whose packed samples some decoders (FFmpeg, for one)
            // misplace: an animation uses 8-bit samples at least
            _candidates = _analysis!.CreateCandidates(paletteOnly, addTransparency, allImagesKnown: _plannedFrames is not null, allowGray, allowColor, allowPackedSamples: !addTransparency, PngColorReduction.GetMaxPaletteColors(_encoder));
            if (_layoutOnly)
            {
                _candidates = [GetSmallestUnfiltered(_candidates)];
            }

            // The layout of the pixel format, which the encoder writes without optimization: with the filter strategy and
            // the level of the default encoder among the trials, a still image is never larger than that output
            var unoptimized = PngOptimizedLayout.ForPixelFormat(Options.PixelFormat);
            _unoptimizedLayout = unoptimized;
            if (!paletteOnly && !_layoutOnly && !_candidates.Exists(candidate => candidate.IsSameAs(unoptimized)))
            {
                _candidates.Add(unoptimized);
            }

            if (_screenContent)
            {
                PlanScreenContent(_candidates);
            }
            else if (_candidates.Count > 1)
            {
                _trials.Clear();
                for (var candidate = 0; candidate < _candidates.Count; candidate++)
                {
                    AddLayoutTrials(candidate);
                }

                _trialIndex = 0;
            }
        }

        if (_candidates.Count > 1 && !RunTrials())
            return false;

        // The total of each candidate: its chunks, and the smallest trial of each image
        var best = 0;
        var bestSize = long.MaxValue;
        for (var candidate = 0; candidate < _candidates.Count && _candidates.Count > 1; candidate++)
        {
            var size = _candidates[candidate].GetAncillaryBytes();
            var group = -1;
            var groupSize = 0L;
            foreach (var trial in _trials)
            {
                if (trial.Tag != candidate)
                    continue;

                if (trial.Group != group)
                {
                    size += group < 0 ? 0 : groupSize;
                    (group, groupSize) = (trial.Group, trial.Size);
                }
                else
                {
                    groupSize = Math.Min(groupSize, trial.Size);
                }
            }

            size += groupSize;
            if (size < bestSize)
            {
                (best, bestSize) = (candidate, size);
            }
        }

        _layout = _candidates[best];
        foreach (var trial in _trials)
        {
            if (trial.Tag == best && trial.Over is null && trial.PreviousImage is null)
            {
                _layoutTrials.Add(trial);
            }
        }

        _palette = _analysis!.TakePalette(_layout.Palette);
        _candidates = null;
        _plannedPoster = null;
        _plannedFrames = null;
        _plannedRegions = null;
        _trials.Clear();
        _analysis.Dispose();
        _analysis = null;
        _referenceRows?.Dispose();
        _referenceRows = null;
        return true;
    }

    /// <summary>
    /// Gets the candidate of <see cref="PngPixelLayout.Narrowest"/>: the smallest unfiltered data (a filter type byte and
    /// the samples of each row) with the <c>PLTE</c> and <c>tRNS</c> chunks it adds; the first one on a tie, which puts
    /// the layouts without a palette and the smaller bit depths first.
    /// </summary>
    private PngOptimizedLayout GetSmallestUnfiltered(List<PngOptimizedLayout> candidates)
    {
        var size = Options.CanvasSize;
        var best = candidates[0];
        var bestBytes = long.MaxValue;
        foreach (var candidate in candidates)
        {
            var bytes = ((long)size.Height * (1 + candidate.GetScanlineLength(size.Width))) + candidate.GetAncillaryBytes();
            if (bytes < bestBytes)
            {
                (best, bestBytes) = (candidate, bytes);
            }
        }

        return best;
    }

    /// <summary>Gets a value indicating whether <see cref="PngEncoder.ScreenContent"/> applies to an output: a still image with 8-bit samples.</summary>
    internal static bool SupportsScreenContent(ImageEncoderSessionOptions options)
        => !options.Capabilities.IsAnimated && PixelFormats.GetBitsPerComponent(options.PixelFormat) == 8;

    /// <summary>
    /// Chooses the filters and the compression level of a rendered page from its layout and a sample of its rows, and adds the
    /// trials of RGB and RGBA when the layout is RGB and the page shows text or flat areas. The sample has the same size
    /// whatever the height of a tall page: a few parts of it, and in each one the band of rows with the most changes, since
    /// blank bands say nothing.
    /// </summary>
    /// <param name="candidates">The chosen layout, which the other one is added to.</param>
    private void PlanScreenContent(List<PngOptimizedLayout> candidates)
    {
        const int MaxParts = 4;
        const int MinPartHeight = 384;
        const int MaxRowsPerPart = 32;
        const int MinRowStep = 8;
        const int BandHeight = 16;

        // Over transparent pixels, the alpha channel of text changes as its colors do: the heuristic suits it
        var layout = candidates[0];
        _filterFollowsContent = layout.ColorType is not (4 or 6);

        // An index or a gray sample is a single byte per pixel: a higher level costs little
        _screenContentLevel = 5;
        if (layout.ColorType is not (2 or 6))
            return;

        var rows = _rows!;
        rows.SetFrame(_frame);
        var (width, height) = (rows.Width, rows.Height);
        var parts = Math.Clamp(height / MinPartHeight, 1, MaxParts);
        Span<int> bands = stackalloc int[MaxParts];
        var content = default(PngRowContent);
        using (var previous = Options.Scope.Rent(width * 4, AllocationKind.Temporary, clear: false))
        {
            for (var part = 0; part < parts; part++)
            {
                var start = (int)((long)height * part / parts);
                var end = (int)((long)height * (part + 1) / parts);
                var step = Math.Max(MinRowStep, (end - start) / MaxRowsPerPart);
                var (busiest, mostChanges) = (start, -1L);
                for (var y = start + 1; y < end; y += step)
                {
                    rows.GetRow(y - 1).CopyTo(previous.Span);
                    var changes = content.Changed;
                    content.Add(rows.GetRow(y), previous.Span, bytesPerPixel: 4);
                    changes = content.Changed - changes;
                    if (changes > mostChanges)
                    {
                        (busiest, mostChanges) = (y, changes);
                    }
                }

                bands[part] = Math.Max(0, Math.Min(busiest - (BandHeight / 2), height - BandHeight));
            }
        }

        // A longer search finds much better matches in gradients and shadows, and hardly any in photographs
        _screenContentLevel = content switch
        {
            { IsNoisy: true } => PngZlib.FastestLevel,
            { IsContinuousTone: true, IsBusy: false } => 4,
            _ => 3,
        };
        if (layout.ColorType == 6 || content.IsNoisy || content.IsContinuousTone)
            return;

        candidates.Add(PngOptimizedLayout.Truecolor(colorType: 6, bitDepth: 8, isWide16: false));
        _trials.Clear();
        for (var candidate = 0; candidate < candidates.Count; candidate++)
        {
            for (var part = 0; part < parts; part++)
            {
                var region = new Rectangle(0, bands[part], width, Math.Min(BandHeight, height));
                _trials.Add(new Trial(candidates[candidate], _frame!, region, over: null, new PngDataSettings(PngFilter.Adaptive, _screenContentLevel), tag: candidate) { Group = part });
            }
        }

        _trialIndex = 0;
    }

    /// <summary>Adds the trials of a candidate layout: one group per known image, whose smallest trial counts.</summary>
    private void AddLayoutTrials(int candidate)
    {
        var layout = _candidates![candidate];
        var filter = GetNaturalFilter(layout, _filters);
        if (_plannedFrames is null)
        {
            AddLevels(new Trial(layout, _frame!, _canvasRegion, over: null, new PngDataSettings(filter, PngZlib.SmallestLevel), tag: candidate) { Group = 0 });
            return;
        }

        var group = 0;
        if (_plannedPoster is not null)
        {
            AddLevels(new Trial(layout, _plannedPoster, _canvasRegion, over: null, new PngDataSettings(filter, PngZlib.SmallestLevel), tag: candidate) { Group = group++ });
        }

        for (var i = 0; i < _plannedFrames.Count; i++)
        {
            var (region, overExact) = _plannedRegions?[i] ?? (_canvasRegion, false);
            AddLevels(new Trial(layout, _plannedFrames[i], region, over: null, new PngDataSettings(filter, PngZlib.SmallestLevel), tag: candidate) { Group = group });
            if (overExact && layout.HasTransparentValue)
            {
                _trials.Add(new Trial(layout, _plannedFrames[i], region, over: null, new PngDataSettings(filter, PngZlib.SmallestLevel), tag: candidate) { Group = group, PreviousImage = _plannedFrames[i - 1] });
            }

            group++;
        }
    }

    /// <summary>
    /// Adds the layout trials of an image: at the zlib level 9, and with the settings that the default encoder chooses from
    /// for the layout of the pixel format, which it writes: the layout chosen is never larger than its output. The layouts
    /// that the adaptive filter suits all have the latter: in a noisy image, they are smaller than the level 9, which
    /// <see cref="RunTrials"/> skips then.
    /// </summary>
    private void AddLevels(Trial trial)
    {
        var filter = trial.Settings.Filter;
        if (filter == PngFilter.Adaptive)
        {
            foreach (var settings in DefaultSettings)
            {
                _trials.Add(trial.With(settings));
            }
        }
        else if (_unoptimizedLayout is { } unoptimized && trial.Layout.IsSameAs(unoptimized))
        {
            _trials.Add(trial.With(new PngDataSettings(filter, PngZlib.DefaultLevel)));
        }

        _trials.Add(trial);
    }

    /// <summary>Starts the choice of the encoding of the image of the operation.</summary>
    private void StartPlan()
    {
        _rows!.SetFrame(_frame);
        var coversCanvas = !_animated || _isPoster || (_index == 0 && !_posterWritten);
        if (coversCanvas)
        {
            _plan = new FramePlan(_canvasRegion, Over: null, new PngDataSettings(GetNaturalFilter(_layout!, _filters), PngZlib.SmallestLevel), PngFrameControl.DisposeNone, Rectangle.Empty, HasSize: false, Size: 0);
            if (_layoutOnly)
            {
                // Compressed once, with the settings of the encoder
                _plan = _plan with { Settings = _plan.Settings with { Level = _screenContent ? _screenContentLevel : PngZlib.GetLevel(_encoder.Effort) } };
                EndPlan();
                return;
            }

            StartFilterTrials();
            return;
        }

        // The canvases the disposal of the previous frame can leave
        _diffCount = 0;
        if (_pending is not { } pending)
        {
            // Frame zero after a poster: the canvas is transparent black
            _diffs[_diffCount++] = new Diff(new PngCanvasReference(Canvas: null, Rectangle.Empty), PngFrameControl.DisposeNone);
        }
        else
        {
            _diffs[_diffCount++] = new Diff(new PngCanvasReference(_displayed, Rectangle.Empty), PngFrameControl.DisposeNone);
            _diffs[_diffCount++] = new Diff(new PngCanvasReference(_displayed, pending.Region), PngFrameControl.DisposeBackground);
            if (pending.Index > 0)
            {
                _diffs[_diffCount++] = new Diff(new PngCanvasReference(_canvas, Rectangle.Empty), PngFrameControl.DisposePrevious);
            }
        }

        _row = 0;
        _step = Step.Compare;
    }

    /// <summary>Compares a band of rows of the frame with each canvas: the bounding box of the pixels that differ, and whether OVER is exact.</summary>
    /// <returns><see langword="true"/> once every row is compared.</returns>
    private bool RunCompare()
    {
        var rows = _rows!;
        long processed = 0;
        while (_row < rows.Height)
        {
            if (processed >= PngImageDataEncoder.BandBytes)
                return false;

            var y = _row++;
            var row = rows.GetRow(y);
            processed += row.Length;
            for (var d = 0; d < _diffCount; d++)
            {
                CompareRow(row, y, ref _diffs[d]);
            }
        }

        return true;
    }

    /// <summary>Compares a row of a frame with the same row of a canvas: the pixels that differ, and whether OVER stays exact.</summary>
    private void CompareRow(ReadOnlySpan<byte> row, int y, ref Diff diff)
    {
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(_wideFormat);
        var alphaOffset = _isWide16 ? 6 : 3;
        var alphaBytes = _isWide16 ? 2 : 1;
        var reference = diff.Reference.GetRow(y, out var clearedStart, out var clearedEnd);
        var width = row.Length / bytesPerPixel;
        for (var x = 0; x < width; x++)
        {
            var pixel = row.Slice(x * bytesPerPixel, bytesPerPixel);
            var transparentCanvas = x >= clearedStart && x < clearedEnd;
            var canvasPixel = transparentCanvas ? default : reference.Slice(x * bytesPerPixel, bytesPerPixel);
            if (transparentCanvas ? !pixel.ContainsAnyExcept((byte)0) : pixel.SequenceEqual(canvasPixel))
                continue;

            diff.Include(x, y);
            if (!diff.OverExact)
                continue;

            // OVER gives the source exactly for an opaque source, or for a visible source on a transparent canvas
            var alpha = pixel.Slice(alphaOffset, alphaBytes);
            var opaque = !alpha.ContainsAnyExcept(byte.MaxValue);
            var visible = alpha.ContainsAnyExcept((byte)0);
            var canvasTransparent = transparentCanvas || !canvasPixel.Slice(alphaOffset, alphaBytes).ContainsAnyExcept((byte)0);
            if (!opaque && !(visible && canvasTransparent))
            {
                diff.OverExact = false;
            }
        }
    }

    private void StartVariantTrials()
    {
        var layout = _layout!;
        var settings = new PngDataSettings(GetNaturalFilter(layout, _filters), PngZlib.SmallestLevel);
        var firstFrame = _pending is null;
        _trials.Clear();
        for (var d = 0; d < _diffCount; d++)
        {
            var diff = _diffs[d];
            var region = diff.GetRegion();
            _trials.Add(new Trial(layout, _frame!, region, over: null, settings, tag: d));

            // The first frame is composited with SOURCE whatever its blend_op
            if (diff.OverExact && layout.HasTransparentValue && !firstFrame)
            {
                _trials.Add(new Trial(layout, _frame!, region, diff.Reference, settings, tag: d));
            }
        }

        _trialIndex = 0;
        ReuseLayoutTrials();
        if (_trials.Count == 1)
        {
            var only = _trials[0];
            _plan = new FramePlan(only.Region, only.Over, settings, _diffs[only.Tag].DisposeOp, PreviousRegion, HasSize: false, Size: 0);
            StartFilterTrials();
            return;
        }

        _step = Step.VariantTrials;
    }

    /// <summary>Chooses the variant (when variants were compressed), then starts the compression of the other filter strategies.</summary>
    private void StartFilterTrials()
    {
        if (_step == Step.VariantTrials)
        {
            var best = _trials[0];
            foreach (var trial in _trials)
            {
                if (trial.Size < best.Size)
                {
                    best = trial;
                }
            }

            _plan = new FramePlan(best.Region, best.Over, best.Settings, _diffs[best.Tag].DisposeOp, PreviousRegion, HasSize: true, best.Size);
        }

        _trials.Clear();
        _content = ImageContent.Drawing;
        if (_filters.Length > 1 && _layout!.SuitsAdaptiveFilter)
        {
            _filterStage = FilterStage.Probe;
            foreach (var settings in DefaultSettings)
            {
                AddFilterTrial(settings);
            }
        }
        else
        {
            // Palette indexes and packed samples, or the filter of the encoder: every strategy at the smallest level, and the
            // settings of the default encoder, which a still image is never larger than
            _filterStage = FilterStage.Smallest;
            foreach (var filter in _filters)
            {
                AddFilterTrial(new PngDataSettings(filter, PngZlib.SmallestLevel));
            }

            AddFilterTrial(new PngDataSettings(GetNaturalFilter(_layout!, _filters), PngZlib.DefaultLevel));
        }

        // The layout trials of the image, at no cost (ReuseLayoutTrials)
        foreach (var known in _layoutTrials)
        {
            if (!known.IsAbandoned && known.Layout == _layout && known.Image == _frame && known.Region == _plan.Region && _plan.Over is null)
            {
                AddFilterTrial(known.Settings);
            }
        }

        _trialIndex = 0;
        ReuseLayoutTrials();
        _step = Step.FilterTrials;
    }

    /// <summary>
    /// Adds the trials of the next stage of the choice of the filters and of the compression. The settings of the default
    /// encoder tell what the image contains (<see cref="GetContent"/>):
    /// <list type="bullet">
    /// <item><description>In a drawing, no fast level tells which filter strategy the level 9 compresses best: it compresses them all.</description></item>
    /// <item><description>In a photograph, the order of the strategies is almost the same at every level: a fast one ranks them, and a higher one compares the best two when they are close.</description></item>
    /// </list>
    /// The scanlines of the best strategy are then compressed by the encoder of the library (<see cref="PngZlib.OptimalSettings"/>),
    /// and with the other settings of zlib if it saves too little.
    /// </summary>
    /// <returns><see langword="true"/> when trials were added.</returns>
    private bool StartNextFilterTrials()
    {
        var count = _trials.Count;
        while (_trials.Count == count && _filterStage != FilterStage.Done)
        {
            var best = GetSmallestTrial();
            switch (_filterStage)
            {
                case FilterStage.Probe:
                    _content = GetContent(_trials, _trials[0]);
                    if (_content == ImageContent.Photograph && _encoder.Interlaced)
                    {
                        // The passes of an interlaced image hide the matches of a drawing
                        _content = ImageContent.Drawing;
                    }

                    _filterStage = _content == ImageContent.Drawing ? FilterStage.Smallest : FilterStage.Rank;
                    foreach (var (filter, byEntropy) in RankedFilters)
                    {
                        AddFilterTrial(RankingSettings with { Filter = filter, ByEntropy = byEntropy });
                    }

                    break;

                case FilterStage.Rank:
                    _filterStage = FilterStage.Smallest;
                    if (_content == ImageContent.Drawing || GetSmallestTrial(RankingSettings) is not { } ranked)
                        break;

                    _photographSettings = ranked.Settings;
                    ranked.IsRanked = true;
                    if (GetSmallestTrial(RankingSettings) is { } second && second.Size <= AddMargin(ranked.Size, RankingMargin))
                    {
                        AddFilterTrial(CompareSettings with { Filter = ranked.Settings.Filter, ByEntropy = ranked.Settings.ByEntropy });
                        AddFilterTrial(CompareSettings with { Filter = second.Settings.Filter, ByEntropy = second.Settings.ByEntropy });
                    }

                    break;

                case FilterStage.Smallest:
                    // The encoder of the library is the slowest one: it only compresses one filter strategy, which is not always the
                    // one of the smallest trial in a photograph, whose smallest trial may have no matches
                    _filterStage = FilterStage.Optimal;
                    _optimalSettings = (_content == ImageContent.Drawing ? GetSmallestSettings(best) : GetSmallestTrial(CompareSettings)?.Settings ?? _photographSettings) with { Level = PngZlib.SmallestLevel, Strategy = ZLibCompressionStrategy.Default, Optimal = true };
                    AddFilterTrial(_optimalSettings);
                    break;

                case FilterStage.Optimal:
                    _filterStage = FilterStage.Last;
                    if (IsOptimalSmallest())
                        break;

                    var settings = _optimalSettings with { Optimal = false };
                    AddFilterTrial(settings);
                    AddFilterTrial(settings with { Level = FilteredLevel, Strategy = ZLibCompressionStrategy.Filtered });
                    if (_content == ImageContent.Drawing)
                    {
                        // The deflater of a lower level is sometimes smaller (other match strategies)
                        AddFilterTrial(settings with { Level = PngZlib.DefaultLevel, Strategy = ZLibCompressionStrategy.Default });
                        AddFilterTrial(settings with { Level = PngZlib.FastestLevel, Strategy = ZLibCompressionStrategy.Default });
                        AddFilterTrial(settings with { Level = PngZlib.DefaultLevel, Strategy = ZLibCompressionStrategy.RunLengthEncoding });
                        AddFilterTrial(settings with { Level = PngZlib.DefaultLevel, Strategy = ZLibCompressionStrategy.HuffmanOnly });
                    }

                    break;

                default:
                    _filterStage = FilterStage.Done;
                    break;
            }
        }

        ReuseLayoutTrials();
        return _trials.Count > count;
    }

    /// <summary>Gets the settings of the smallest encoding so far: a finished trial, or the plan.</summary>
    private PngDataSettings GetSmallestSettings(Trial? best) => best is null || (_plan.HasSize && _plan.Size <= best.Size) ? _plan.Settings : best.Settings;

    /// <summary>
    /// Gets a value indicating whether the optimal trial is so much smaller than the other ones that no other setting of zlib can
    /// be the smallest: they compress the same scanlines. The trials of a small image are all fast, and a few bytes decide.
    /// </summary>
    private bool IsOptimalSmallest()
    {
        var optimal = long.MaxValue;
        var other = _plan.HasSize ? _plan.Size : long.MaxValue;
        foreach (var trial in _trials)
        {
            if (trial.Size == 0)
                continue;

            if (trial.Settings.Optimal)
            {
                optimal = trial.Size;
            }
            else
            {
                other = Math.Min(other, trial.Size);
            }
        }

        return other >= MinOptimalBytes && optimal <= other - (other * OptimalMargin / 1000);
    }

    /// <summary>The gain, in thousandths, of the optimal trial from which the other settings of zlib are not tried (<see cref="IsOptimalSmallest"/>).</summary>
    private const int OptimalMargin = 10;

    /// <summary>The level of <see cref="ZLibCompressionStrategy.Filtered"/>, whose data is as small as at the level 9 in half the time.</summary>
    private const int FilteredLevel = 8;

    /// <summary>The size of the data, at the default level, under which an image is handled as a drawing (<see cref="GetContent"/>).</summary>
    private const int MinPhotographBytes = 32 * 1024;

    /// <summary>The size of the data under which every setting of zlib is tried (<see cref="IsOptimalSmallest"/>).</summary>
    private const int MinOptimalBytes = 4 * 1024;

    /// <summary>The margin, in thousandths, by which the literals of a photograph may be larger than the data of the default level (<see cref="GetContent"/>).</summary>
    private const int PhotographMargin = 350;

    /// <summary>The margin, in thousandths, by which a filter strategy is larger than the best one at the level that ranks them and may still be the smallest at the level 9.</summary>
    private const int RankingMargin = 20;

    /// <summary>
    /// Gets the compression that ranks the filter strategies, or that compresses them all in a drawing. In 15 photographs, the
    /// level 4 puts the strategy that <see cref="PngZlib.OptimalSettings"/> suits in the first two, and in the first one in 12 of them.
    /// </summary>
    private PngDataSettings RankingSettings => new(PngFilter.Adaptive, _content == ImageContent.Drawing ? PngZlib.SmallestLevel : 4);

    /// <summary>Gets the compression that compares the best two filter strategies of a photograph: the level 9 finds misleading short matches in a noisy one.</summary>
    private PngDataSettings CompareSettings => _content == ImageContent.NoisyPhotograph
        ? new(PngFilter.Adaptive, FilteredLevel - 1, ZLibCompressionStrategy.Filtered)
        : new(PngFilter.Adaptive, PngZlib.SmallestLevel);

    private static long AddMargin(long size, int thousandths) => size + (size * thousandths / 1000);

    /// <summary>Gets the smallest of the finished trials, or of the ones with the level and the strategy of <paramref name="compression"/> that are not ranked yet.</summary>
    private Trial? GetSmallestTrial(PngDataSettings? compression = null)
    {
        Trial? best = null;
        foreach (var trial in _trials)
        {
            if (trial.Size == 0 || trial.IsAbandoned || (best is not null && trial.Size >= best.Size))
                continue;

            if (compression is { } settings && (trial.IsRanked || trial.Settings.Optimal || trial.Settings.Level != settings.Level || trial.Settings.Strategy != settings.Strategy))
                continue;

            best = trial;
        }

        return best;
    }

    /// <summary>
    /// Gets what an image contains, from its trials with the settings of the default encoder: matches save nothing in a noisy
    /// photograph, a little in another one (the literals are 1.30 times larger at most, measured on 27 photographs), and much
    /// more in a drawing (1.47 times at least, measured on 135 drawings, charts, glyphs and screenshots). Run-length encoding
    /// says nothing: it is often smaller than the default level for drawings too, which the level 9 suits.
    /// </summary>
    private static ImageContent GetContent(List<Trial> trials, Trial image)
    {
        var (searched, literals) = (0L, long.MaxValue);
        foreach (var trial in trials)
        {
            if (trial.Tag != image.Tag || trial.Group != image.Group || trial.PreviousImage is not null || trial.Size == 0)
                continue;

            if (trial.Settings == DefaultSettings[0])
            {
                searched = trial.Size;
            }
            else if (trial.Settings == DefaultSettings[1])
            {
                literals = trial.Size;
            }
        }

        // The level 4 ranks the strategies of a small image badly, and all its trials are fast
        if (searched < MinPhotographBytes)
            return ImageContent.Drawing;

        if (literals < searched)
            return ImageContent.NoisyPhotograph;

        return literals < AddMargin(searched, PhotographMargin) ? ImageContent.Photograph : ImageContent.Drawing;
    }

    private void AddFilterTrial(PngDataSettings settings)
    {
        if ((!_plan.HasSize || settings != _plan.Settings) && !_trials.Exists(trial => trial.Settings == settings))
        {
            _trials.Add(new Trial(_layout!, _frame!, _plan.Region, _plan.Over, settings, tag: 0));
        }
    }

    /// <summary>
    /// Gives the trials that compress the same scanlines as a layout trial of this operation its size: the same image and
    /// region with SOURCE, the same filter strategy and level.
    /// </summary>
    private void ReuseLayoutTrials()
    {
        foreach (var trial in _trials)
        {
            if (trial.Over is not null || trial.PreviousImage is not null)
                continue;

            foreach (var known in _layoutTrials)
            {
                if (!known.IsAbandoned && known.Layout == trial.Layout && known.Image == trial.Image && known.Region == trial.Region && known.Settings == trial.Settings)
                {
                    trial.Size = known.Size;
                    trial.IsCounted = true;
                    break;
                }
            }
        }
    }

    private void EndPlan()
    {
        // The layout trials measured the images of the operation that chose the layout
        _layoutTrials.Clear();
        foreach (var trial in _trials)
        {
            if (!_plan.HasSize || trial.Size < _plan.Size)
            {
                _plan = _plan with { Settings = trial.Settings, HasSize = true, Size = trial.Size };
            }
        }

        if (_plan.Settings.Optimal)
        {
            _optimalData!.Complete();
        }
        else
        {
            _optimalData?.Dispose();
            _optimalData = null;
        }

        _trials.Clear();
        _writeStarted = false;
        _row = 0;
        _step = _pending is not null ? Step.WritePending : WritesNow ? Step.WriteImage : Step.Copy;
    }

    /// <summary>Runs one band of the candidate encodings.</summary>
    /// <returns><see langword="true"/> once every candidate is counted.</returns>
    private bool RunTrials()
    {
        if (_trialIndex >= _trials.Count)
            return true;

        if (!_trialStarted && _trials[_trialIndex].IsCounted)
        {
            // Measured by a layout trial: the rows of the image of the operation are read next when it is the last one
            while (_trialIndex < _trials.Count && _trials[_trialIndex].IsCounted)
            {
                _trialIndex++;
            }

            if (_trialIndex == _trials.Count)
            {
                _rows!.SetFrame(_frame);
                return true;
            }
        }

        var trial = _trials[_trialIndex];
        if (!_trialStarted && _step == Step.LayoutTrial && trial.Settings.Level == PngZlib.SmallestLevel && trial.Settings.Filter == PngFilter.Adaptive && trial.PreviousImage is null && GetContent(_trials, trial) == ImageContent.NoisyPhotograph)
        {
            // The slowest trial finds nothing in a noisy image
            trial.IsAbandoned = true;
            trial.Size = long.MaxValue;
            return ++_trialIndex == _trials.Count;
        }

        var data = _data!;
        if (!_trialStarted)
        {
            _rows!.SetFrame(trial.Image);
            var over = trial.Over;
            if (trial.PreviousImage is { } previous)
            {
                _referenceRows!.SetFrame(previous);
                over = new PngCanvasReference(_referenceRows, Rectangle.Empty);
            }

            _scanlines!.Set(trial.Layout, _rows, trial.Region, over);
            if (trial.Settings.Optimal)
            {
                var length = (long)trial.Region.Height * (1 + trial.Layout.GetScanlineLength(trial.Region.Width));
                _optimalData = PngOptimalData.TryCreate(Options.Scope, length, GetTrialBound(_trialIndex));
                if (_optimalData is null)
                {
                    trial.IsAbandoned = true;
                    trial.Size = long.MaxValue;
                    _rows.SetFrame(_frame);
                    return ++_trialIndex == _trials.Count;
                }
            }

            data.StartSource(_scanlines, trial.Settings, frameData: false, sequenceNumber: 0, count: true, _filterFollowsContent, keptData: trial.Settings.Optimal ? _optimalData : null);
            _trialStarted = true;
        }

        if (!data.EncodeSource(output: null))
        {
            // A trial that already counts as many bytes as the one it must beat is not chosen whatever its end: a trial is
            // chosen only when it is strictly smaller than the trials before it
            if (data.CountedLowerBound < GetTrialBound(_trialIndex))
                return false;

            data.AbandonSource();
            trial.IsAbandoned = true;
            trial.Size = long.MaxValue;
        }
        else
        {
            trial.Size = data.CountedBytes;
        }

        _trialStarted = false;
        _trialIndex++;
        if (_trialIndex == _trials.Count)
        {
            // The rows of the image of the operation are read next
            _rows!.SetFrame(_frame);
        }

        return _trialIndex == _trials.Count;
    }

    /// <summary>
    /// Gets the size a trial must be smaller than to be chosen: the smallest of the trials of its image and candidate layout
    /// before it (a layout counts the smallest trial of each image), or the smallest of the trials before it and of the plan
    /// (the filter strategies of an image).
    /// </summary>
    private long GetTrialBound(int index)
    {
        var trial = _trials[index];
        if (_step == Step.FilterTrials && _content != ImageContent.Drawing && _filterStage is FilterStage.Rank or FilterStage.Smallest)
        {
            // These trials only compare the strategies of a photograph: a trial that ranks them must be close to the best one
            return _filterStage == FilterStage.Rank
                ? GetSmallestTrial(RankingSettings) is { } ranked ? AddMargin(ranked.Size, RankingMargin) : long.MaxValue
                : GetSmallestTrial(CompareSettings)?.Size ?? long.MaxValue;
        }

        var bound = _step == Step.FilterTrials && _plan.HasSize ? _plan.Size : long.MaxValue;
        for (var i = 0; i < index; i++)
        {
            var other = _trials[i];
            if (_step == Step.LayoutTrial && (other.Tag != trial.Tag || other.Group != trial.Group))
                continue;

            bound = Math.Min(bound, other.Size);
        }

        // The size of the literals also tells what the image contains, until it is the one of a drawing (GetContent)
        return trial.Settings == DefaultSettings[1] && bound != long.MaxValue ? AddMargin(bound, PhotographMargin) : bound;
    }

    /// <summary>Writes the deferred frame: its <c>fcTL</c> with the disposal chosen for this frame, then its data.</summary>
    private bool WritePending(ImageOutputBuffer output)
    {
        var pending = _pending!;
        var data = _data!;
        if (!_writeStarted)
        {
            PngEncoderCodec.WriteFrameControl(output, _sequenceNumber++, pending.Region, pending.Delay, _plan.PreviousDispose, pending.Over ? PngFrameControl.BlendOver : PngFrameControl.BlendSource);
            _scanlines!.Set(_layout!, _displayed!, pending.Region, pending.Over ? new PngCanvasReference(_canvas, Rectangle.Empty) : null);
            StartData(data, pending.FrameData, pending.Settings, pending.OptimalData);
            _writeStarted = true;
        }

        if (!EncodeData(data, pending.OptimalData, output))
            return false;

        pending.OptimalData?.Dispose();

        EndData(data, pending.FrameData);
        return true;
    }

    /// <summary>Writes the image of the operation from its frame.</summary>
    private bool WriteImage(ImageOutputBuffer output)
    {
        var data = _data!;
        var frameData = _animated && !_isPoster && (_index > 0 || _posterWritten);
        if (!_writeStarted)
        {
            if (_delay is { } delay)
            {
                // The last frame: its disposal does not matter
                PngEncoderCodec.WriteFrameControl(output, _sequenceNumber++, _plan.Region, delay, PngFrameControl.DisposeNone, _plan.Over is null ? PngFrameControl.BlendSource : PngFrameControl.BlendOver);
            }

            _rows!.SetFrame(_frame);
            _scanlines!.Set(_layout!, _rows, _plan.Region, _plan.Over);
            StartData(data, frameData, _plan.Settings, _optimalData);
            _writeStarted = true;
        }

        if (!EncodeData(data, _optimalData, output))
            return false;

        _optimalData?.Dispose();
        _optimalData = null;

        EndData(data, frameData);
        return true;
    }

    private void StartData(PngImageDataEncoder data, bool frameData, PngDataSettings settings, PngOptimalData? optimalData)
    {
        if (frameData)
        {
            PngEncoderCodec.EnsureSequenceNumber(_sequenceNumber);
        }

        if (optimalData is { Datastream.IsEmpty: false })
        {
            data.StartCompressed(optimalData, frameData, _sequenceNumber);
            return;
        }

        data.StartSource(_scanlines!, settings, frameData, _sequenceNumber, count: false, _filterFollowsContent, choosesStrategy: _layoutOnly && !_screenContent);
    }

    private static bool EncodeData(PngImageDataEncoder data, PngOptimalData? optimalData, ImageOutputBuffer output)
        => optimalData is { Datastream.IsEmpty: false } ? data.EncodeCompressed(output) : data.EncodeSource(output);

    private void EndData(PngImageDataEncoder data, bool frameData)
    {
        if (frameData)
        {
            _sequenceNumber = data.NextSequenceNumber;
        }

        _writeStarted = false;
        _pending = null;
    }

    /// <summary>
    /// Applies the disposal chosen for the previous frame to the private canvas, then copies the frame of the operation, a
    /// band of rows per call, and defers it.
    /// </summary>
    private bool Copy()
    {
        if (_row == 0)
        {
            _displayed ??= new PngCanvas(Options.Scope, _wideFormat, _canvasRegion.Width, _canvasRegion.Height);
            _canvas ??= new PngCanvas(Options.Scope, _wideFormat, _canvasRegion.Width, _canvasRegion.Height);
            if (_index > 0)
            {
                // The canvas of this frame: the previous frame (NONE), the previous frame with its region cleared
                // (BACKGROUND), or the canvas of the previous frame (PREVIOUS); frame zero is drawn on transparent black
                switch (_plan.PreviousDispose)
                {
                    case PngFrameControl.DisposeNone:
                        (_displayed, _canvas) = (_canvas, _displayed);
                        break;

                    case PngFrameControl.DisposeBackground:
                        _displayed.Clear(_plan.PreviousRegion);
                        (_displayed, _canvas) = (_canvas, _displayed);
                        break;
                }
            }
        }

        var rows = _rows!;
        long processed = 0;
        while (_row < rows.Height)
        {
            if (processed >= PngImageDataEncoder.BandBytes)
                return false;

            var source = rows.GetRow(_row);
            source.CopyTo(_displayed!.GetRowSpan(_row));
            processed += source.Length;
            _row++;
        }

        var frameData = _index > 0 || _posterWritten;
        _pending = new PendingFrame(_plan.Region, _plan.Over is not null, _plan.Settings, _delay!.Value, frameData, _index, _optimalData);
        _optimalData = null;
        return true;
    }

    private UnsupportedImageFeatureException CreateColorException(PngIndexedRowStatus status, int x, int y) => status switch
    {
        PngIndexedRowStatus.NotEightBit => new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"A PNG palette stores 8-bit samples, and the {Options.PixelFormat} pixel ({x}, {y}) has a 16-bit sample that 8 bits cannot represent exactly. PngPixelLayout.Indexed never reduces precision: convert the image explicitly with CloneAs, or select PngPixelLayout.Auto."), ImageFormat.Png, "Bit depth reduction"),
        _ => new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The image has more than {ExactPaletteCollector.MaxColors} distinct colors, the most a PNG palette can hold; the pixel ({x}, {y}) has one more. A color is a combination of red, green, blue and alpha samples (fully transparent pixels of different colors are different entries), and the frames and the poster of an animation share one palette. PngPixelLayout.Indexed never reduces colors: reduce the colors of the image first, or select PngPixelLayout.Auto."), ImageFormat.Png, "Color reduction"),
    };

    private UnsupportedImageFeatureException CreateMismatchException(PngLayoutMismatch mismatch, int x, int y)
    {
        var (what, feature) = mismatch switch
        {
            PngLayoutMismatch.Alpha => ("is not opaque, and the layout has no alpha", "Alpha removal"),
            PngLayoutMismatch.ColorKey => ("is transparent with another color than the tRNS color key, or opaque with the color of the key", "Alpha removal"),
            PngLayoutMismatch.Color => (_layout!.IsIndexed ? "has a color that is not in the palette" : "is not gray", "Color reduction"),
            _ => ("has a sample that needs more bits than the layout stores", "Bit depth reduction"),
        };

        return new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The pixel ({x}, {y}) {what}: the layout of the PNG file ({_layout}) was chosen at the PngEncoder.Effort 9 from the images known before its header, the first image for a sequential writer. Save the whole image at once, write a first image that needs every color, alpha value and bit of the animation, or lower the effort."), ImageFormat.Png, feature);
    }

    private void DisposeState()
    {
        _frame = null;
        _plannedPoster = null;
        _plannedFrames = null;
        _trials.Clear();
        _optimalData?.Dispose();
        _optimalData = null;
        _pending?.OptimalData?.Dispose();
        _pending = null;
        _data?.Dispose();
        _data = null;
        _scanlines?.Dispose();
        _scanlines = null;
        _rows?.Dispose();
        _rows = null;
        _referenceRows?.Dispose();
        _referenceRows = null;
        _displayed?.Dispose();
        _displayed = null;
        _canvas?.Dispose();
        _canvas = null;
        _analysis?.Dispose();
        _analysis = null;
        _palette?.Dispose();
        _palette = null;
    }

    /// <summary>A candidate encoding of an image, compressed to a counter.</summary>
    private sealed class Trial(PngOptimizedLayout layout, ImageFrame image, Rectangle region, PngCanvasReference? over, PngDataSettings settings, int tag)
    {
        public PngOptimizedLayout Layout { get; } = layout;

        public ImageFrame Image { get; } = image;

        public Rectangle Region { get; } = region;

        public PngCanvasReference? Over { get; } = over;

        public PngDataSettings Settings { get; } = settings;

        /// <summary>Gets the image of the layout trial that the trial measures; the smallest trial of an image counts.</summary>
        public int Group { get; init; }

        /// <summary>Gets the previous frame of an OVER layout trial, the canvas of the frame, or <see langword="null"/>.</summary>
        public ImageFrame? PreviousImage { get; init; }

        /// <summary>Gets the candidate layout, or the variant, the trial measures.</summary>
        public int Tag { get; } = tag;

        public long Size { get; set; }

        /// <summary>Gets or sets a value indicating whether <see cref="Size"/> is known without compressing the trial.</summary>
        public bool IsCounted { get; set; }

        /// <summary>Gets or sets a value indicating whether the trial was stopped: it is larger than another one (<see cref="Size"/> is the largest value).</summary>
        public bool IsAbandoned { get; set; }

        /// <summary>Gets or sets a value indicating whether the filter strategy of the trial was the best one of the ranking, and the next one is searched.</summary>
        public bool IsRanked { get; set; }

        /// <summary>Creates a trial of the same scanlines with other settings.</summary>
        public Trial With(PngDataSettings settings) => new(Layout, Image, Region, Over, settings, Tag) { Group = Group, PreviousImage = PreviousImage };
    }

    /// <summary>The encoding chosen for the image of the operation.</summary>
    /// <param name="Region">The region of the canvas that is written.</param>
    /// <param name="Over">The canvas of an OVER frame, or <see langword="null"/> for SOURCE.</param>
    /// <param name="Settings">The filters and the compression.</param>
    /// <param name="PreviousDispose">The disposal of the previous frame that leaves the canvas of this frame.</param>
    /// <param name="PreviousRegion">The region of the previous frame, which BACKGROUND clears.</param>
    /// <param name="HasSize">Whether <paramref name="Size"/> was measured.</param>
    /// <param name="Size">The bytes of the image data.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FramePlan(Rectangle Region, PngCanvasReference? Over, PngDataSettings Settings, byte PreviousDispose, Rectangle PreviousRegion, bool HasSize, long Size);

    /// <summary>A frame written once the next one chose the disposal of this one.</summary>
    private sealed record PendingFrame(Rectangle Region, bool Over, PngDataSettings Settings, (ushort Numerator, ushort Denominator) Delay, bool FrameData, int Index, PngOptimalData? OptimalData);

    /// <summary>The comparison of a frame with one canvas.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Diff(PngCanvasReference reference, byte dispose)
    {
        private int _left = int.MaxValue;
        private int _top = int.MaxValue;
        private int _right = -1;
        private int _bottom = -1;

        public PngCanvasReference Reference { get; } = reference;

        public byte DisposeOp { get; } = dispose;

        public bool OverExact { get; set; } = true;

        public void Include(int x, int y)
        {
            _left = Math.Min(_left, x);
            _top = Math.Min(_top, y);
            _right = Math.Max(_right, x);
            _bottom = Math.Max(_bottom, y);
        }

        /// <summary>Gets the bounding box of the pixels that differ, or a 1x1 region when none does.</summary>
        public readonly Rectangle GetRegion() => _right < 0 ? new Rectangle(0, 0, 1, 1) : Rectangle.FromLTRB(_left, _top, _right + 1, _bottom + 1);
    }
}
