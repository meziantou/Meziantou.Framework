namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Compresses a lossless Modular frame with a learned tree (ISO/IEC 18181-1, sections G.1 and H): one tree and one entropy
/// code for the whole frame, in <c>LfGlobal</c>, which every group uses; the transforms of the frame are declared once.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><description>
/// The transform: a palette of the colors (alpha included) when the frame has few enough of them, otherwise for three color
/// channels the reversible color transform whose residuals are the smallest with the gradient predictor.
/// </description></item>
/// <item><description>
/// The tree: rows of every group are sampled (at most <see cref="Settings.SamplesPerChannel"/> samples per channel), and
/// the tree of each channel is learned from them (<see cref="JpegXlTreeLearner"/>). The decisions on the channel, then
/// on the sub-bitstream when the palette is coded in the global data, lead to these trees.
/// </description></item>
/// <item><description>
/// The code: the contexts and the residuals of every group are computed, counted, and the code is built
/// (<see cref="JpegXlModularEntropyCode"/>); then they are computed again and written, group by group.
/// </description></item>
/// </list>
/// Each group is analyzed and coded by one worker: the samples of a group have their place in those of the frame, the
/// estimated sizes are added and the sections appended in the order of the groups, and the counts are integers, so the
/// bytes never depend on the workers.
/// The memory is bounded by the samples of the tree, the counts of the contexts and, for each worker, one group.
/// The alpha channel of a VarDCT frame is coded in the same way (<see cref="JpegXlAlphaEncoder"/>), as a frame without color
/// channel whose sections are parts of those of the VarDCT frame.
/// </remarks>
internal sealed class JpegXlLosslessFrameEncoder : IDisposable
{
    /// <summary>The smallest effort that learns a tree.</summary>
    public const int MinEffort = 3;

    private const int GroupDimension = 256;
    private const int GradientPredictor = 5;
    private const int WeightedPredictor = 6;
    private const int NoColorTransform = 0;
    private const int YCgCoTransform = 6;
    private const int SubtractGreenTransform = 10;

    /// <summary>The largest number of samples of an alpha channel whose values are kept (8 bytes each) instead of being computed again.</summary>
    private const int MaxKeptValues = 1024 * 1024;

    private readonly int _width;
    private readonly int _height;
    private readonly int _colorChannelCount;
    private readonly int _channelCount;
    private readonly int _bitDepth;
    private readonly Settings _settings;
    private readonly int _maxDegreeOfParallelism;
    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private readonly Action<JpegXlModularImage, int, int, int, int> _load;
    private readonly int _columns;
    private readonly int _rows;
    private readonly int _pass;

    // The transform of the frame
    private int _colorTransform = NoColorTransform;
    private int[]? _palette;
    private Dictionary<ulong, int>? _paletteIndexes;

    // The tree
    private JpegXlMaTreeNode[] _tree = [];
    private int _leafCount;

    // The copies found in each stream (the global data, then the groups) when the values are counted, which are written
    // without parsing the stream again; null for a stream that has too many of them
    private Lz77Copy[]?[]? _copies;

    // The entropy code of the frame, and the token costs its copies are found with, or null without copies
    private JpegXlModularEntropyCode? _code;
    private float[]? _tokenCosts;

    // The channels of the global data, which are counted, then written
    private JpegXlModularImage? _global;

    // The contexts and the residuals of each stream of a small alpha channel, which are counted, then written; null otherwise
    private readonly Av1PooledArray<ulong>?[]? _values;

    /// <param name="width">The width of the frame.</param>
    /// <param name="height">The height of the frame.</param>
    /// <param name="colorChannelCount">The number of color channels: 1 or 3, or 0 for the alpha channel of a VarDCT frame.</param>
    /// <param name="hasAlpha">Whether an alpha channel follows the color channels.</param>
    /// <param name="bitDepth">The number of bits of a sample.</param>
    /// <param name="effort">The effort, from <see cref="MinEffort"/> to 9.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers.</param>
    /// <param name="load">Copies the samples of a rectangle (x, y, width, height) to the channels of an image: the color channels, then the alpha channel.</param>
    /// <param name="scope">The scope of the working memory.</param>
    /// <param name="cancellationToken">The token checked between groups.</param>
    /// <param name="pass">The pass whose groups hold the samples.</param>
    /// <param name="settings">What is searched, or <see langword="null"/> for the settings of the effort.</param>
    public JpegXlLosslessFrameEncoder(int width, int height, int colorChannelCount, bool hasAlpha, int bitDepth, int effort, int maxDegreeOfParallelism, Action<JpegXlModularImage, int, int, int, int> load, AllocationScope scope, CancellationToken cancellationToken, int pass = 0, Settings? settings = null)
    {
        _width = width;
        _height = height;
        _colorChannelCount = colorChannelCount;
        _channelCount = colorChannelCount + (hasAlpha ? 1 : 0);
        _bitDepth = bitDepth;
        _settings = settings ?? (colorChannelCount == 0 ? Settings.GetAlpha(effort, (long)width * height, bitDepth) : Settings.Get(effort));
        _maxDegreeOfParallelism = maxDegreeOfParallelism;
        _load = load;
        _scope = scope;
        _cancellationToken = cancellationToken;
        _pass = pass;
        _columns = (width + GroupDimension - 1) / GroupDimension;
        _rows = (height + GroupDimension - 1) / GroupDimension;
        if (colorChannelCount == 0 && (long)width * height <= MaxKeptValues)
        {
            _values = new Av1PooledArray<ulong>?[GroupCount + 1];
        }
    }

    /// <summary>Gets a value indicating whether the samples are signed: the 16-bit differences of an XYB frame, whose first channel is Y.</summary>
    public bool HasSignedSamples { get; init; }

    private int GroupCount => _columns * _rows;

    private bool IsSingleGroup => GroupCount == 1;

    /// <summary>The number of channels a group codes: the index channel then alpha with a palette, otherwise every channel.</summary>
    private int GroupChannelCount => _palette is null ? _channelCount : 1;

    /// <summary>Compresses the frame: its sections, after <c>LfGlobal</c> starts (once the LF dequantization flag is written), and their sizes.</summary>
    /// <param name="writer">The writer of the sections.</param>
    /// <param name="sizes">Receives the size of each section.</param>
    /// <param name="total">The length of the sections already written.</param>
    /// <param name="endSection">Ends a section: pads it and records its size.</param>
    public void Encode(LsbBitWriter writer, List<int> sizes, ref int total, EndSection endSection)
    {
        LearnTree();
        BuildCode();
        WriteGlobal(writer);
        endSection(writer, sizes, ref total);
        if (IsSingleGroup)
            return;

        // The LF groups and HfGlobal are empty
        var lfGroupCount = GetLfGroupCount();
        for (var i = 0; i <= lfGroupCount; i++)
        {
            sizes.Add(0);
        }

        WriteGroups(writer, sizes, ref total, endSection);
    }

    public void Dispose()
    {
        _code?.Dispose();
        _code = null;
        _global?.Dispose();
        _global = null;
        if (_values is not null)
        {
            foreach (var values in _values)
            {
                values?.Dispose();
            }

            Array.Clear(_values);
        }
    }

    /// <summary>Chooses the transform and learns the tree, and returns the estimated size of the samples in bits.</summary>
    public double LearnTree()
    {
        ChooseTransform();
        return LearnFrameTree();
    }

    /// <summary>Builds the entropy code, which every section uses, after <see cref="LearnTree"/>.</summary>
    public void BuildCode()
    {
        // The global data: the palette when the frame has groups, every channel when it has one
        var global = _global = CreateGlobalImage();
        JpegXlModularEntropyCode? literalCode = null;
        JpegXlModularEntropyCode? lz77Code = null;
        try
        {
            literalCode = new JpegXlModularEntropyCode(_leafCount, _settings.MaxClusters, _settings.SearchConfigs, useLz77: false, _scope);
            CountStreams(literalCode, global, tokenCosts: null);

            // With LZ77, the copies are found with the costs of the values of the code without copies, then the smaller code wins
            float[]? tokenCosts = null;
            if (_settings.UseLz77)
            {
                tokenCosts = literalCode.GetTokenCosts();
                if (IsLz77Worthwhile(tokenCosts))
                {
                    lz77Code = new JpegXlModularEntropyCode(_leafCount, _settings.MaxClusters, _settings.SearchConfigs, useLz77: true, _scope);
                    _copies = new Lz77Copy[]?[GroupCount + 1];
                    CountStreams(lz77Code, global, tokenCosts);
                }
            }

            literalCode.Build();
            lz77Code?.Build();
            if (lz77Code is not null && lz77Code.EstimatedBits < literalCode.EstimatedBits)
            {
                _code = lz77Code;
                _tokenCosts = tokenCosts;
                lz77Code = null;
            }
            else
            {
                _code = literalCode;
                _copies = null;
                literalCode = null;
            }
        }
        finally
        {
            literalCode?.Dispose();
            lz77Code?.Dispose();
        }
    }

    /// <summary>
    /// Writes what <c>LfGlobal</c> holds of the frame, after <see cref="BuildCode"/>: the tree and its code, then the global
    /// Modular data, with the samples of a frame of one group.
    /// </summary>
    public void WriteGlobal(LsbBitWriter writer)
    {
        var code = _code!;
        writer.WriteBool(true);
        JpegXlTreeCoder.WriteTree(writer, _tree, _scope);
        code.WriteDescription(writer);
        writer.WriteBool(true);
        writer.WriteBool(true);
        WriteTransforms(writer);
        if (_global is not null)
        {
            using var worker = CreateGroupWriter();
            ProcessStream(_global, 0, worker, copySlot: 0);
            code.WriteStream(worker.Stream!, writer);
        }
        else if (code.UsesAns)
        {
            // No channel is coded in the global data: some decoders read nothing there, others read the state of the ANS coder
            // all the same. An empty stream, the initial state, suits both
            using var empty = new JpegXlEntropyCodeBuilder.StreamBuffer(_scope);
            code.WriteStream(empty, writer);
        }
    }

    /// <summary>Creates the state of a worker that writes groups, after <see cref="BuildCode"/>.</summary>
    public StreamWorker CreateGroupWriter() => new(_code!, _tokenCosts, _settings.Lz77Chain, counting: false, _scope);

    /// <summary>Ends a section of the frame.</summary>
    public delegate void EndSection(LsbBitWriter writer, List<int> sizes, ref int total);

    /// <summary>Counts the values of the global data and of every group, with copies when <paramref name="tokenCosts"/> is set.</summary>
    private void CountStreams(JpegXlModularEntropyCode code, JpegXlModularImage? global, float[]? tokenCosts)
    {
        if (global is not null)
        {
            using var worker = new StreamWorker(code, tokenCosts, _settings.Lz77Chain, counting: true, _scope);
            ProcessStream(global, 0, worker, copySlot: 0);
        }

        if (IsSingleGroup)
            return;

        var lfGroupCount = GetLfGroupCount();
        var workers = JpegXlGroupWorkers.GetWorkerCount(_maxDegreeOfParallelism, GroupCount, (long)_width * _height);
        JpegXlGroupWorkers.Run(
            workers,
            GroupCount,
            () => new StreamWorker(code, tokenCosts, _settings.Lz77Chain, counting: true, _scope),
            (worker, group) =>
            {
                _cancellationToken.ThrowIfCancellationRequested();
                using var image = LoadGroup(group, includeMeta: false);
                ProcessStream(image, GetStreamIndex(group, lfGroupCount), worker, copySlot: group + 1);
            });
    }

    /// <summary>
    /// Whether copies are likely to make the frame smaller: the groups of a trial (one in <see cref="Lz77TrialStep"/>, on
    /// diagonals) are counted with and without copies, the copies found with the token costs of the whole frame and a short
    /// search (<see cref="Lz77TrialChain"/>), and the two codes are compared. A frame of one group is always parsed.
    /// </summary>
    /// <remarks>
    /// The parse was 44 % of the time of an encoding at the effort 5, and on photographs the code with copies was always the
    /// larger one (1.5 to 9 %); the trial (group 0 is always one of its groups) costs a tenth of a parse. Its estimate of the
    /// ratio of the sizes with and without copies was 1.009 to 1.013 on photographs (1.03 to 1.09 written), 0.65 on a
    /// screenshot (0.62) and 0.98 on rendered code (0.94 to 0.99).
    /// </remarks>
    private bool IsLz77Worthwhile(float[] tokenCosts)
    {
        if (_values is not null && !HasRepeatedValues())
            return false;

        if (IsSingleGroup)
            return true;

        var groups = new List<int>();
        long trialPixels = 0;
        for (var group = 0; group < GroupCount; group++)
        {
            if (group % Lz77TrialStep == group / _columns % Lz77TrialStep)
            {
                groups.Add(group);
                trialPixels += (long)Math.Min(GroupDimension, _width - (group % _columns * GroupDimension)) * Math.Min(GroupDimension, _height - (group / _columns * GroupDimension));
            }
        }

        var lfGroupCount = GetLfGroupCount();
        using var literal = new JpegXlModularEntropyCode(_leafCount, _settings.MaxClusters, _settings.SearchConfigs, useLz77: false, _scope);
        using var lz77 = new JpegXlModularEntropyCode(_leafCount, _settings.MaxClusters, _settings.SearchConfigs, useLz77: true, _scope);
        var workers = JpegXlGroupWorkers.GetWorkerCount(_maxDegreeOfParallelism, groups.Count, (long)_width * _height * groups.Count / GroupCount);
        JpegXlGroupWorkers.Run(
            workers,
            groups.Count,
            () => TrialWorker.Create(() => new StreamWorker(literal, tokenCosts: null, 0, counting: true, _scope), () => new StreamWorker(lz77, tokenCosts, Math.Min(Lz77TrialChain, _settings.Lz77Chain), counting: true, _scope)),
            (worker, index) =>
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var group = groups[index];
                using var image = LoadGroup(group, includeMeta: false);
                ProcessStream(image, GetStreamIndex(group, lfGroupCount), worker.Lz77, worker.Literal);
            });

        literal.Build();
        lz77.Build();

        // The values of the frame are those of the trial scaled to its pixels; the distributions are described once (the code
        // with copies has more tokens, and a larger description)
        var scale = (double)_width * _height / trialPixels;
        return Extrapolate(lz77) < Extrapolate(literal);

        double Extrapolate(JpegXlModularEntropyCode code) => ((code.EstimatedBits - code.EstimatedDescriptionBits) * scale) + code.EstimatedDescriptionBits;
    }

    /// <summary>
    /// Whether the values kept of an alpha channel have enough sequences that occurred before in their stream for copies to
    /// be searched: the parse and the second code would add a third to the time of an encoding of 256x256 pixels.
    /// </summary>
    private bool HasRepeatedValues()
    {
        // The hash of the last eight values: each one leaves the 32 bits after eight shifts
        const int HashShift = 4;
        const int TableBits = 14;
        long repeated = 0;
        long total = 0;
        using var table = Av1PooledArray<uint>.Rent(_scope, 1 << TableBits, clear: false);
        var hashes = table.Span[..(1 << TableBits)];
        foreach (var values in _values!)
        {
            if (values is null)
                continue;

            hashes.Clear();
            var hash = 0u;
            foreach (var value in values.Span)
            {
                var previous = hash;
                hash = (hash << HashShift) + (((uint)(value >> 32) ^ ((uint)value * 0x9E3779B1)) * 0x85EBCA6B);

                // The hash does not change in a run of one value, which the entropy code already writes in almost no bits
                if (hash == previous)
                    continue;

                ref var entry = ref hashes[(int)(hash >> (32 - TableBits))];
                repeated += entry == hash ? 1 : 0;
                total++;
                entry = hash;
            }
        }

        return repeated > total * MinRepeatedRatio;
    }

    /// <summary>
    /// The share of the sequences that occurred before from which copies are searched in an alpha channel: it was 0.93 to 1 on
    /// the channels that copies made smaller (gradients, repeated icons, 0 or 255 only), and 0.02 to 0.56 on the others (logos,
    /// shadows, text).
    /// </summary>
    private const double MinRepeatedRatio = 0.75;

    /// <summary>The groups of the trial of copies: one in this many.</summary>
    private const int Lz77TrialStep = 8;

    /// <summary>
    /// The largest number of previous positions the trial of copies tries at each value: the long copies that make a frame
    /// smaller are found at the first ones, and the parse costs the latency of each position it tries.
    /// </summary>
    private const int Lz77TrialChain = 2;

    /// <summary>
    /// Computes the values of a sub-bitstream, every channel in order, and counts them or adds them to the stream of the
    /// worker, after finding the copies when the worker has a parser. <paramref name="literalWorker"/>, when set, also
    /// receives the values, without copies. The copies of the stream <paramref name="copySlot"/> (0 for the global data,
    /// then the groups from 1) are kept when they are counted, and written without a second parse: it would find the same.
    /// </summary>
    private void ProcessStream(JpegXlModularImage image, int streamIndex, StreamWorker worker, StreamWorker? literalWorker = null, int copySlot = -1)
    {
        long length = 0;
        var distanceMultiplier = 0;
        foreach (var channel in image.Channels)
        {
            length += channel.Samples.Length;
            if (!channel.IsEmpty)
            {
                distanceMultiplier = Math.Max(distanceMultiplier, channel.Width);
            }
        }

        if (_values is null || copySlot < 0)
        {
            using var temporary = Av1PooledArray<ulong>.Rent(_scope, Math.Max(1, length), clear: false);
            ProcessValues(ComputeValues(image, streamIndex, temporary.Span), distanceMultiplier, worker, literalWorker, copySlot);
            return;
        }

        if (_values[copySlot] is not { } kept)
        {
            kept = _values[copySlot] = Av1PooledArray<ulong>.Rent(_scope, Math.Max(1, length), clear: false);
            ComputeValues(image, streamIndex, kept.Span);
        }

        ProcessValues(kept.Span[..(int)length], distanceMultiplier, worker, literalWorker, copySlot);
    }

    /// <summary>Computes the context and the residual of every sample of a sub-bitstream, every channel in order.</summary>
    /// <returns>The part of <paramref name="values"/> that is written.</returns>
    private Span<ulong> ComputeValues(JpegXlModularImage image, int streamIndex, Span<ulong> values)
    {
        // The scratch memory of every channel, rented once
        var largest = 0;
        foreach (var channel in image.Channels)
        {
            largest = Math.Max(largest, channel.Samples.Length);
        }

        using var work = Av1PooledArray<JpegXlMaTreeNode>.Rent(_scope, _tree.Length, clear: false);
        using var pending = Av1PooledArray<int>.Rent(_scope, _tree.Length, clear: false);
        using var residuals = Av1PooledArray<uint>.Rent(_scope, Math.Max(1, largest), clear: false);
        using var tableBuffer = Av1PooledArray<ulong>.Rent(_scope, JpegXlMaTreeTable.BufferLength, clear: false);
        var offset = 0;
        for (var c = 0; c < image.Channels.Count; c++)
        {
            var samples = image.Channels[c].Samples.Length;
            if (samples == 0)
                continue;

            JpegXlTreeCoder.Collect(image, c, streamIndex, _tree, values.Slice(offset, samples), work.Span, pending.Span, residuals.Span, tableBuffer.Span, _scope);
            offset += samples;
        }

        return values[..offset];
    }

    /// <summary>Counts or adds the values of a sub-bitstream, see <see cref="ProcessStream"/>.</summary>
    private void ProcessValues(ReadOnlySpan<ulong> span, int distanceMultiplier, StreamWorker worker, StreamWorker? literalWorker, int copySlot)
    {
        literalWorker?.AddValues(span);
        if (worker.Parser is null)
        {
            worker.AddValues(span);
            return;
        }

        var copies = copySlot >= 0 ? _copies : null;
        if (copies is null)
        {
            worker.Parser.Parse(span, distanceMultiplier, ref worker.Sink);
            return;
        }

        if (worker.Stream is not null && copies[copySlot] is { } found)
        {
            var position = 0;
            foreach (var copy in found)
            {
                worker.AddValues(span[position..copy.Position]);
                worker.Sink.AddCopy((int)(span[copy.Position] >> 32), copy.Length, copy.Distance);
                position = copy.Position + copy.Length;
            }

            worker.AddValues(span[position..]);
            return;
        }

        var recorder = new RecordingSink(worker.Sink, worker.Copies);
        worker.Parser.Parse(span, distanceMultiplier, ref recorder);

        // A copy takes 12 bytes: a stream with many short ones is parsed again rather than kept
        if (worker.Stream is null && worker.Copies.Count <= span.Length / ValuesPerKeptCopy)
        {
            copies[copySlot] = [.. worker.Copies];
        }

        worker.Copies.Clear();
    }

    /// <summary>The fewest values per copy of a stream whose copies are kept.</summary>
    private const int ValuesPerKeptCopy = 16;

    /// <summary>Gets the stream index of a group of the pass.</summary>
    private int GetStreamIndex(int group, int lfGroupCount) => 1 + (3 * lfGroupCount) + JpegXlVarDctTables.QuantTableCount + (GroupCount * _pass) + group;

    private int GetLfGroupCount()
    {
        var lfDimension = GroupDimension * 8;
        return ((_width + lfDimension - 1) / lfDimension) * ((_height + lfDimension - 1) / lfDimension);
    }

    /// <summary>
    /// Chooses the transform of the frame. A palette of the colors (alpha included) when there are few of them; between 64
    /// colors and the largest palette of the effort, the palette unless a small tree learned on each estimates it much larger
    /// (<see cref="PaletteTrialMargin"/>); the differences of the patches are made of few values, which are not smooth, and
    /// always have a palette when they can. The color transform of three color channels is the one whose residuals with the
    /// gradient predictor are the smallest over the groups.
    /// </summary>
    private void ChooseTransform()
    {
        const int AlwaysPaletteColors = 64;
        var hasPalette = TryCreatePalette();

        // The palette of an alpha channel is small enough to be always worth its place
        if (_colorChannelCount == 0)
            return;

        if (_colorChannelCount == 3)
        {
            var palette = _palette;
            var indexes = _paletteIndexes;
            if (hasPalette && (palette!.Length / _channelCount <= AlwaysPaletteColors || HasSignedSamples))
                return;

            _palette = null;
            _paletteIndexes = null;
            ChooseColorTransform();
            if (hasPalette)
            {
                var transformCost = EstimateTrialCost();
                _palette = palette;
                _paletteIndexes = indexes;
                var paletteTrial = EstimateTrialCost() + EstimatePaletteCost();
                if (paletteTrial > transformCost * PaletteTrialMargin)
                {
                    _palette = null;
                    _paletteIndexes = null;
                }
                else
                {
                    _colorTransform = NoColorTransform;
                }
            }

            return;
        }

        if (hasPalette && _palette!.Length / _channelCount > AlwaysPaletteColors)
        {
            var palette = _palette;
            var indexes = _paletteIndexes;
            var paletteCost = EstimateTrialCost() + EstimatePaletteCost();
            _palette = null;
            _paletteIndexes = null;
            if (paletteCost <= EstimateTrialCost() * PaletteTrialMargin)
            {
                _palette = palette;
                _paletteIndexes = indexes;
            }
        }
    }

    /// <summary>
    /// How much larger than the color transform the trial of the palette may be: the trial underestimates the palette, whose
    /// indexes need a larger tree and are copied by LZ77 more often than the colors (on screenshots and graphics, a palette
    /// estimated 16 % larger wrote 0 to 28 % smaller files; on a photograph and smooth gradients it was 2.4 and 10 times
    /// larger).
    /// </summary>
    private const double PaletteTrialMargin = 1.25;

    /// <summary>The estimated size of the channels of the groups with a small tree learned on few samples.</summary>
    private double EstimateTrialCost()
    {
        const int TrialSamples = 32 * 1024;
        const int TrialLeaves = 32;
        LearnChannelTrees(Math.Min(TrialSamples, _settings.SamplesPerChannel), Math.Min(TrialLeaves, _settings.MaxLeavesPerChannel), out var cost);
        return cost;
    }

    /// <summary>Creates the palette of the colors of the frame, sorted by luma then by value, when they are few enough.</summary>
    private bool TryCreatePalette()
    {
        var limit = _settings.MaxPaletteColors;
        var pixelCount = (long)_width * _height;
        if (limit <= 0)
            return false;

        var colors = new HashSet<ulong>();
        limit = (int)Math.Min(limit, Math.Max(1, pixelCount / 8));
        for (var group = 0; group < GroupCount && colors.Count <= limit; group++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            using var image = LoadRaw(group);
            var colorReader = new ColorReader(image, _channelCount);
            var length = image.Channels[0].Samples.Length;
            var previous = 0UL;
            for (var i = 0; i < length && colors.Count <= limit; i++)
            {
                // A color is often the one of the previous pixel, already in the set
                var color = colorReader.Get(i);
                if (i == 0 || color != previous)
                {
                    colors.Add(color);
                    previous = color;
                }
            }
        }

        if (colors.Count > limit)
            return false;

        // Neighbors in the palette are similar colors
        var sorted = colors.ToArray();
        Array.Sort(sorted, (a, b) =>
        {
            var comparison = GetLuma(a).CompareTo(GetLuma(b));
            return comparison != 0 ? comparison : a.CompareTo(b);
        });

        var count = sorted.Length;
        _palette = new int[count * _channelCount];
        _paletteIndexes = new Dictionary<ulong, int>(count);
        for (var i = 0; i < count; i++)
        {
            _paletteIndexes[sorted[i]] = i;
            for (var c = 0; c < _channelCount; c++)
            {
                var sample = (sorted[i] >> (16 * c)) & 0xFFFF;
                _palette[(c * count) + i] = HasSignedSamples ? (short)sample : (int)sample;
            }
        }

        return true;
    }

    /// <summary>The color transform of three color channels whose residuals with the gradient predictor are the smallest over the groups (one in four when there are many).</summary>
    private void ChooseColorTransform()
    {
        int[] candidates = [YCgCoTransform, SubtractGreenTransform, NoColorTransform];
        var groupStep = GroupCount > 16 ? 4 : 1;
        var groupCount = (GroupCount + groupStep - 1) / groupStep;
        var channelCosts = new double[groupCount * candidates.Length * 3];
        var workers = JpegXlGroupWorkers.GetWorkerCount(_maxDegreeOfParallelism, groupCount, (long)_width * _height / groupStep);
        JpegXlGroupWorkers.Run(workers, groupCount, index =>
        {
            _cancellationToken.ThrowIfCancellationRequested();
            using var image = LoadRaw(index * groupStep);
            var length = image.Channels[0].Samples.Length;
            using var original = Av1PooledArray<int>.Rent(_scope, (long)length * 3, clear: false);
            using var residuals = Av1PooledArray<uint>.Rent(_scope, length, clear: false);
            for (var c = 0; c < 3; c++)
            {
                image.Channels[c].Samples.CopyTo(original.Span.Slice(length * c, length));
            }

            for (var i = 0; i < candidates.Length; i++)
            {
                for (var c = 0; c < 3; c++)
                {
                    original.Span.Slice(length * c, length).CopyTo(image.Channels[c].Samples);
                }

                JpegXlModularEncoder.ApplyColorTransform(candidates[i], image.Channels[0].Samples, image.Channels[1].Samples, image.Channels[2].Samples);
                for (var c = 0; c < 3; c++)
                {
                    channelCosts[(((index * candidates.Length) + i) * 3) + c] = JpegXlModularEncoder.EstimateCost(image.Channels[c], GradientPredictor, residuals.Span, _scope);
                }
            }
        });

        // Floating-point sums depend on their order: the one of the groups
        Span<double> costs = stackalloc double[candidates.Length];
        costs.Clear();
        for (var i = 0; i < channelCosts.Length; i++)
        {
            costs[i / 3 % candidates.Length] += channelCosts[i];
        }

        var best = 0;
        for (var i = 1; i < candidates.Length; i++)
        {
            if (costs[i] < costs[best])
            {
                best = i;
            }
        }

        _colorTransform = candidates[best];
    }

    /// <summary>Reads the color of a pixel of the channels of a group: each sample, 16 bits, in the order of the channels.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly ref struct ColorReader
    {
        private readonly int _channelCount;
        private readonly Span<int> _channel0;
        private readonly Span<int> _channel1;
        private readonly Span<int> _channel2;
        private readonly Span<int> _channel3;

        public ColorReader(JpegXlModularImage image, int channelCount)
        {
            _channelCount = channelCount;
            _channel0 = image.Channels[0].Samples;
            _channel1 = channelCount > 1 ? image.Channels[1].Samples : default;
            _channel2 = channelCount > 2 ? image.Channels[2].Samples : default;
            _channel3 = channelCount > 3 ? image.Channels[3].Samples : default;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public ulong Get(int index)
        {
            ulong color = (ushort)_channel0[index];
            if (_channelCount > 1)
            {
                color |= (ulong)(ushort)_channel1[index] << 16;
                if (_channelCount > 2)
                {
                    color |= (ulong)(ushort)_channel2[index] << 32;
                    if (_channelCount > 3)
                    {
                        color |= (ulong)(ushort)_channel3[index] << 48;
                    }
                }
            }

            return color;
        }
    }

    private long GetLuma(ulong color)
    {
        // The first channel of an XYB frame is Y
        if (HasSignedSamples)
            return (short)color;

        if (_colorChannelCount <= 1)
            return (long)(color & 0xFFFF);

        // 2 R + 5 G + B: close to the luma, in integers
        return (2 * (long)(color & 0xFFFF)) + (5 * (long)((color >> 16) & 0xFFFF)) + (long)((color >> 32) & 0xFFFF);
    }

    /// <summary>Learns the tree of each channel from the sampled rows of the groups, and assembles the tree of the frame.</summary>
    private double LearnFrameTree()
    {
        var channelTrees = LearnChannelTrees(_settings.SamplesPerChannel, _settings.MaxLeavesPerChannel, out var cost);

        // The channels of the groups, on a chain of decisions on the channel; the palette before them
        JpegXlTreeLearner.TreeNode root;
        if (_palette is null)
        {
            root = JpegXlTreeCoder.ChainChannels(channelTrees);
        }
        else
        {
            var paletteLeaf = JpegXlTreeLearner.TreeNode.CreateLeaf(ChoosePalettePredictor());
            if (IsSingleGroup)
            {
                root = JpegXlTreeCoder.ChainChannels([paletteLeaf, .. channelTrees]);
            }
            else
            {
                // The sub-bitstream 0 is the global data, which only holds the palette
                const int StreamProperty = 1;
                root = JpegXlTreeLearner.TreeNode.CreateDecision(StreamProperty, 0, JpegXlTreeCoder.ChainChannels(channelTrees), paletteLeaf);
            }
        }

        _tree = JpegXlTreeCoder.Flatten(root, out _leafCount);
        return cost;
    }

    /// <summary>Learns the tree of each channel of the groups from at most <paramref name="samplesPerChannel"/> samples of rows of every group.</summary>
    /// <param name="samplesPerChannel">The largest number of samples of a channel.</param>
    /// <param name="maxLeaves">The largest number of leaves of the tree of a channel.</param>
    /// <param name="cost">Receives the estimated size in bits of the channels.</param>
    private JpegXlTreeLearner.TreeNode[] LearnChannelTrees(int samplesPerChannel, int maxLeaves, out double cost)
    {
        // The indexes of a palette are not smooth: the weighted predictor and its property do not suit them
        var groupChannels = GroupChannelCount;
        // The properties of the previous channels do not vary in a channel that has none
        int[] properties = groupChannels == 1 ? [.. _settings.Properties.Where(property => property < JpegXlModularEncoder.FirstReferenceProperty)] : _settings.Properties;
        var predictors = _settings.Predictors;
        if (_palette is not null)
        {
            properties = [.. properties.Where(property => property != JpegXlMaTree.WeightedProperty)];
            predictors = [.. predictors.Where(predictor => predictor != WeightedPredictor)];
        }

        // The rows of each group whose index is the phase of the group modulo the step: the number of samples is known
        // before any is taken, and they are rented at once. Many groups of a large frame have no such row
        var pixelCount = (long)_width * _height;
        var rowStep = (int)Math.Max(1, (pixelCount + samplesPerChannel - 1) / samplesPerChannel);
        long capacity = 0;
        var sampledGroups = new List<(int Group, int Start)>();
        for (var group = 0; group < GroupCount; group++)
        {
            var width = Math.Min(GroupDimension, _width - (group % _columns * GroupDimension));
            var height = Math.Min(GroupDimension, _height - (group / _columns * GroupDimension));
            var rowCount = JpegXlTreeCoder.GetSampledRowCount(height, rowStep, (group * 7) % rowStep);
            if (rowCount != 0)
            {
                sampledGroups.Add((group, (int)capacity));
                capacity += (long)rowCount * width;
            }
        }

        var sets = new JpegXlTreeLearner.SampleSet?[groupChannels];
        try
        {
            for (var c = 0; c < groupChannels; c++)
            {
                sets[c] = new JpegXlTreeLearner.SampleSet(properties, predictors, (int)capacity, _scope);
            }

            var lfGroupCount = GetLfGroupCount();
            var workers = JpegXlGroupWorkers.GetWorkerCount(_maxDegreeOfParallelism, sampledGroups.Count, pixelCount);
            JpegXlGroupWorkers.Run(workers, sampledGroups.Count, index =>
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var (group, start) = sampledGroups[index];
                using var image = LoadGroup(group, includeMeta: IsSingleGroup);
                var first = image.Channels.Count - groupChannels;
                var streamIndex = IsSingleGroup ? 0 : GetStreamIndex(group, lfGroupCount);
                for (var c = 0; c < groupChannels; c++)
                {
                    JpegXlTreeCoder.Sample(image, first + c, streamIndex, sets[c]!, start, rowStep, (group * 7) % rowStep, _scope);
                }
            });

            var learner = new JpegXlTreeLearner.LearnerSettings(maxLeaves, _settings.MaxBuckets, _settings.SplitCost, _settings.SplitPredictors);
            var trees = new JpegXlTreeLearner.TreeNode[groupChannels];
            var channelCosts = new double[groupChannels];
            JpegXlGroupWorkers.Run(JpegXlGroupWorkers.GetWorkerCount(_maxDegreeOfParallelism, groupChannels, capacity * groupChannels), groupChannels, c =>
            {
                var set = sets[c]!;
                set.Count = (int)capacity;
                set.Scale = capacity == 0 ? 1 : (double)pixelCount / capacity;
                trees[c] = JpegXlTreeLearner.Learn(set, learner, _scope, out channelCosts[c], _cancellationToken);

                // The samples of a channel are released once its tree is learned
                set.Dispose();
            });

            cost = 0;
            foreach (var channelCost in channelCosts)
            {
                cost += channelCost;
            }

            return trees;
        }
        finally
        {
            foreach (var set in sets)
            {
                set?.Dispose();
            }
        }
    }

    /// <summary>The estimated size in bits of the palette: its components with the predictor that suits them best.</summary>
    private double EstimatePaletteCost()
    {
        using var image = CreatePaletteImage();
        var channel = image.Channels[0];
        using var residuals = Av1PooledArray<uint>.Rent(_scope, channel.Samples.Length, clear: false);
        var best = double.MaxValue;
        foreach (var predictor in (ReadOnlySpan<int>)[0, 1, 2, GradientPredictor])
        {
            best = Math.Min(best, JpegXlModularEncoder.EstimateCost(channel, predictor, residuals.Span, _scope));
        }

        return best;
    }

    /// <summary>The predictor of the palette, whose rows are the components of the colors sorted by luma.</summary>
    private int ChoosePalettePredictor()
    {
        using var image = CreatePaletteImage();
        var channel = image.Channels[0];
        using var residuals = Av1PooledArray<uint>.Rent(_scope, channel.Samples.Length, clear: false);
        var best = 0;
        var bestCost = double.MaxValue;
        foreach (var predictor in (ReadOnlySpan<int>)[0, 1, 2, GradientPredictor])
        {
            var cost = JpegXlModularEncoder.EstimateCost(channel, predictor, residuals.Span, _scope);
            if (cost < bestCost)
            {
                bestCost = cost;
                best = predictor;
            }
        }

        return best;
    }

    private JpegXlModularImage CreatePaletteImage()
    {
        var count = _palette!.Length / _channelCount;
        var image = new JpegXlModularImage(_bitDepth);
        try
        {
            image.AddChannel(count, _channelCount, -1, -1);
            image.Channels[0].Allocate(_scope);
            _palette.CopyTo(image.Channels[0].Samples);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>The image of the global data: the palette for a frame of several groups, every channel for a frame of one group.</summary>
    private JpegXlModularImage? CreateGlobalImage()
    {
        if (IsSingleGroup)
            return LoadGroup(0, includeMeta: true);

        return _palette is null ? null : CreatePaletteImage();
    }

    private void WriteGroups(LsbBitWriter writer, List<int> sizes, ref int total, EndSection endSection)
    {
        var workers = JpegXlGroupWorkers.GetWorkerCount(_maxDegreeOfParallelism, GroupCount, (long)_width * _height);
        if (workers == 1)
        {
            using var worker = CreateGroupWriter();
            for (var group = 0; group < GroupCount; group++)
            {
                WriteGroup(writer, group, worker);
                endSection(writer, sizes, ref total);
            }

            return;
        }

        var sections = new LsbBitWriter?[GroupCount];
        try
        {
            JpegXlGroupWorkers.Run(
                workers,
                GroupCount,
                CreateGroupWriter,
                (worker, group) =>
                {
                    var section = sections[group] = new LsbBitWriter(_scope);
                    WriteGroup(section, group, worker);
                    section.ZeroPadToByte();
                });

            foreach (var section in sections)
            {
                writer.WriteAlignedBytes(section!.WrittenSpan);
                endSection(writer, sizes, ref total);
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

    /// <summary>Writes a group: a sub-bitstream that uses the global tree and has no transform, then its samples.</summary>
    public void WriteGroup(LsbBitWriter writer, int group, StreamWorker worker)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        using var image = LoadGroup(group);
        JpegXlModularEncoder.WriteGlobalTreeHeader(writer);
        ProcessStream(image, GetStreamIndex(group, GetLfGroupCount()), worker, copySlot: group + 1);
        _code!.WriteStream(worker.Stream!, writer);
    }

    /// <summary>Writes the transforms of the global data: the palette, the color transform, or none.</summary>
    private void WriteTransforms(LsbBitWriter writer)
    {
        if (_palette is not null)
        {
            writer.WriteU32(1, 0, 0, 1, 0, 2, 4, 18, 8);
            writer.WriteBits(1, 2);
            writer.WriteU32(0, 0, 3, 8, 6, 72, 10, 1096, 13);
            writer.WriteU32((uint)_channelCount, 1, 0, 3, 0, 4, 0, 1, 13);
            writer.WriteU32((uint)(_palette.Length / _channelCount), 0, 8, 256, 10, 1280, 12, 5376, 16);
            writer.WriteU32(0, 0, 0, 1, 8, 257, 10, 1281, 16);
            writer.WriteBits(0, 4);
            return;
        }

        if (_colorTransform == NoColorTransform)
        {
            writer.WriteU32(0, 0, 0, 1, 0, 2, 4, 18, 8);
            return;
        }

        writer.WriteU32(1, 0, 0, 1, 0, 2, 4, 18, 8);
        writer.WriteBits(0, 2);
        writer.WriteU32(0, 0, 3, 8, 6, 72, 10, 1096, 13);
        writer.WriteU32((uint)_colorTransform, 6, 0, 0, 2, 2, 4, 10, 6);
    }

    /// <summary>Loads the samples of a group, without transform.</summary>
    private JpegXlModularImage LoadRaw(int group)
    {
        var x0 = group % _columns * GroupDimension;
        var y0 = group / _columns * GroupDimension;
        var width = Math.Min(GroupDimension, _width - x0);
        var height = Math.Min(GroupDimension, _height - y0);
        var image = new JpegXlModularImage(_bitDepth);
        try
        {
            for (var i = 0; i < _channelCount; i++)
            {
                image.AddChannel(width, height, 0, 0);
                image.Channels[i].Allocate(_scope);
            }

            _load(image, x0, y0, width, height);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Loads the channels a group codes, after <see cref="LearnTree"/>, with the transform of the global data: with a palette,
    /// every group holds indexes, whatever codes it.
    /// </summary>
    public JpegXlModularImage LoadGroup(int group) => LoadGroup(group, includeMeta: false);

    /// <summary>
    /// Loads the channels a group codes: the transformed samples, preceded, when <paramref name="includeMeta"/> is set, by
    /// the palette (the channels of the global data of a frame of one group).
    /// </summary>
    private JpegXlModularImage LoadGroup(int group, bool includeMeta)
    {
        var image = LoadRaw(group);
        try
        {
            if (_palette is not null)
            {
                // The colors become indexes; the alpha channel is in the palette
                // A color is often the one of the previous pixel: its index is not looked up again. The index of a pixel
                // replaces its first sample once its color is read
                var colorReader = new ColorReader(image, _channelCount);
                var indexes = image.Channels[0].Samples;
                var previous = 0UL;
                var index = 0;
                for (var i = 0; i < indexes.Length; i++)
                {
                    var color = colorReader.Get(i);
                    if (i == 0 || color != previous)
                    {
                        index = _paletteIndexes![color];
                        previous = color;
                    }

                    indexes[i] = index;
                }

                for (var c = _channelCount - 1; c >= 1; c--)
                {
                    image.Channels[c].Dispose();
                    image.Channels.RemoveAt(c);
                }

                if (includeMeta)
                {
                    var count = _palette.Length / _channelCount;
                    image.InsertChannel(0, count, _channelCount, -1, -1);
                    image.MetaChannelCount = 1;
                    image.Channels[0].Allocate(_scope);
                    _palette.CopyTo(image.Channels[0].Samples);
                }
            }
            else if (_colorTransform != NoColorTransform)
            {
                JpegXlModularEncoder.ApplyColorTransform(_colorTransform, image.Channels[0].Samples, image.Channels[1].Samples, image.Channels[2].Samples);
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The state of a worker: the counts of the streams it codes, added to the code when the worker ends, or the stream it
    /// writes; and its parser of copies.
    /// </summary>
    internal sealed class StreamWorker : IDisposable
    {
        private readonly JpegXlModularEntropyCode _code;
        private readonly JpegXlModularEntropyCode.Counter? _counter;

        public StreamWorker(JpegXlModularEntropyCode code, float[]? tokenCosts, int maxChain, bool counting, AllocationScope scope)
        {
            _code = code;
            if (counting)
            {
                _counter = code.CreateCounter();
            }
            else
            {
                Stream = new JpegXlEntropyCodeBuilder.StreamBuffer(scope);
            }

            if (tokenCosts is not null)
            {
                Parser = new JpegXlLz77Parser(tokenCosts, maxChain);
            }

            Sink = new ParserSink(code, _counter, Stream);
        }

        public JpegXlEntropyCodeBuilder.StreamBuffer? Stream { get; }

        public JpegXlLz77Parser? Parser { get; }

        public ParserSink Sink;

        /// <summary>The copies found in the stream that is parsed.</summary>
        public List<Lz77Copy> Copies { get; } = [];

        public void AddValues(ReadOnlySpan<ulong> values)
        {
            if (_counter is not null)
            {
                _counter.AddRange(values);
            }
            else
            {
                _code.AddRange(Stream!, values);
            }
        }

        public void Dispose()
        {
            if (_counter is not null)
            {
                lock (_code)
                {
                    _code.AddCounts(_counter);
                }

                _counter.Dispose();
            }

            Stream?.Dispose();
        }
    }

    /// <summary>The state of a worker of the trial of copies: the counts without copies and with them.</summary>
    private sealed class TrialWorker : IDisposable
    {
        private TrialWorker(StreamWorker literal, StreamWorker lz77)
        {
            Literal = literal;
            Lz77 = lz77;
        }

        public StreamWorker Literal { get; }

        public StreamWorker Lz77 { get; }

        /// <summary>Creates the two workers; the first one is released when the second one cannot be created.</summary>
        public static TrialWorker Create(Func<StreamWorker> createLiteral, Func<StreamWorker> createLz77)
        {
            var literal = createLiteral();
            try
            {
                return new TrialWorker(literal, createLz77());
            }
            catch
            {
                literal.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Literal.Dispose();
            Lz77.Dispose();
        }
    }

    /// <summary>A copy of a stream: the position of its first value, its length and the code of its distance.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct Lz77Copy(int Position, int Length, uint Distance);

    /// <summary>Receives what the parser finds, as <see cref="ParserSink"/> does, and records the copies with their positions.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct RecordingSink(ParserSink sink, List<Lz77Copy> copies) : JpegXlLz77Parser.IStreamSink
    {
        private int _position;

        public void AddValue(int context, uint value)
        {
            sink.AddValue(context, value);
            _position++;
        }

        public void AddCopy(int context, int length, uint distance)
        {
            sink.AddCopy(context, length, distance);
            copies.Add(new Lz77Copy(_position, length, distance));
            _position += length;
        }
    }

    /// <summary>Receives what the parser finds: counts it, or adds it to a stream.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly struct ParserSink(JpegXlModularEntropyCode code, JpegXlModularEntropyCode.Counter? counter, JpegXlEntropyCodeBuilder.StreamBuffer? stream) : JpegXlLz77Parser.IStreamSink
    {
        public void AddValue(int context, uint value)
        {
            if (counter is not null)
            {
                counter.Add(context, value);
            }
            else
            {
                code.Add(stream!, context, value);
            }
        }

        public void AddCopy(int context, int length, uint distance)
        {
            if (counter is not null)
            {
                counter.AddCopy(context, length, distance);
            }
            else
            {
                code.AddCopy(stream!, context, length, distance);
            }
        }
    }

    /// <summary>What an effort searches.</summary>
    internal sealed record Settings(int SamplesPerChannel, int[] Properties, int[] Predictors, int MaxLeavesPerChannel, int MaxBuckets, double SplitCost, int MaxClusters, bool SearchConfigs, int Lz77Chain, int MaxPaletteColors, int SplitPredictors = 1)
    {
        /// <summary>Gets a value indicating whether copies of previous values are searched.</summary>
        public bool UseLz77 => Lz77Chain > 0;

        /// <summary>
        /// The settings of the alpha channel of a VarDCT frame, which takes a part of the time of the frame: a channel of its
        /// own has no property of a previous channel, the gradient predictor and no prediction suit most of its contexts, and
        /// the output of a tree learned from a sample in eight is a few percent larger than from a sample in two. The
        /// values are replaced with their index in a palette when there are few of them for the depth of the samples: an
        /// opacity that is 0 or 255 only, or 16-bit samples that were converted from 8 bits.
        /// </summary>
        /// <param name="effort">The effort.</param>
        /// <param name="sampleCount">The number of samples of the channel.</param>
        /// <param name="bitDepth">The number of bits of a sample.</param>
        public static Settings GetAlpha(int effort, long sampleCount, int bitDepth)
        {
            const int MinLearnedSamples = 4096;
            var maxPaletteValues = bitDepth > 8 ? 256 : 64;
            return effort switch
            {
                <= 3 => new(Learn(16, 32 * 1024), [6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0], 32, 16, 48, 32, false, 0, maxPaletteValues),
                4 => new(Learn(12, 48 * 1024), [6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 4], 64, 16, 48, 64, false, 0, maxPaletteValues),
                5 => new(Learn(8, 64 * 1024), [6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 4], 64, 16, 48, 64, false, 8, maxPaletteValues),
                6 => new(Learn(6, 96 * 1024), [6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 4], 128, 32, 48, 128, true, 8, maxPaletteValues),
                7 => new(Learn(4, 128 * 1024), [6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 1, 4], 128, 32, 40, 128, true, 8, maxPaletteValues),
                8 => new(Learn(3, 192 * 1024), [2, 6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 1, 4], 192, 48, 36, 192, true, 16, maxPaletteValues, 2),
                _ => new(Learn(2, 256 * 1024), [2, 3, 6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 1, 4], 256, 64, 32, 256, true, 32, maxPaletteValues, 2),
            };

            int Learn(int divisor, int max) => (int)Math.Clamp(sampleCount / divisor, MinLearnedSamples, max);
        }

        /// <summary>
        /// The settings of the atlas of the patches of a VarDCT frame: the indexes of a small palette, which the values of
        /// the neighbors predict, without order between them that other predictors would use.
        /// </summary>
        /// <param name="effort">The effort.</param>
        public static Settings GetPatches(int effort) => effort switch
        {
            <= 5 => new(32 * 1024, [6, 7, 8, 10, 11, 12, 13, 14], [0, 1, 2], 128, 32, 40, 64, true, 0, 4096),
            6 => new(64 * 1024, [4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14], [GradientPredictor, 0, 1, 2, 4], 128, 32, 40, 128, true, 0, 4096),
            _ => Get(effort - 2),
        };

        public static Settings Get(int effort) => effort switch
        {
            <= 3 => new(16 * 1024, [6, 7, 9, 10, 11, 12], [GradientPredictor, 0, 1, 2], 32, 16, 48, 32, false, 0, 2048),
            4 => new(32 * 1024, [4, 5, 6, 7, 9, 10, 11, 12, 16, 17, 18, 19], [GradientPredictor, 0, 1, 2, 4], 64, 32, 40, 64, true, 0, 2048),
            5 => new(64 * 1024, [4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 18, 19], [GradientPredictor, 0, 1, 2, 4], 128, 32, 40, 128, true, 8, 4096),
            6 => new(96 * 1024, [4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 18, 19], [GradientPredictor, 0, 1, 2, 4], 192, 48, 36, 256, true, 16, 4096),
            7 => new(128 * 1024, [4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19], [GradientPredictor, 0, 1, 2, 4, 6], 192, 48, 32, 256, true, 32, 4096, 2),
            8 => new(256 * 1024, [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23], [GradientPredictor, 0, 1, 2, 4, 13, 6], 192, 64, 32, 256, true, 64, 8192, 2),
            _ => new(512 * 1024, [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23], [GradientPredictor, 0, 1, 2, 3, 4, 13, 6], 256, 64, 28, 256, true, 128, 8192, 3),
        };
    }
}
