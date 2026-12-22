using System.Buffers.Binary;
using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Writes a JPEG file from its quantized coefficients and from the description of everything else it holds
/// (<see cref="JpegBitstreamModel"/>): the markers in their order, the tables as the file defines them, and each scan,
/// sequential or progressive, coded as ITU-T T.81 describes (annexes F and G), with the choices the description records
/// where an encoder has one.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Where an encoder has a choice: a run of end-of-band symbols is written when it reaches 32767 blocks, when its
/// correction bits could no longer be buffered, at a restart marker and at the end of the scan, and at the blocks the scan
/// lists; a block ends with the runs of 16 zeros the scan lists, which a decoder does not need; the last byte of an
/// interval is padded with ones, or with the bits the description lists.
/// </description></item>
/// <item><description>
/// The file is written to memory, rented from the scope: nothing is given to the caller before the whole file is known to
/// be writable.
/// </description></item>
/// <item><description>
/// A file may have hundreds of scans of AC coefficients, most of them of blocks that have none in the band of the scan:
/// these blocks are found from a mask per block, without reading their coefficients, and the blocks that the scans visit
/// again are charged to the <see cref="WorkBudget"/> of the input.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class JpegBitstreamWriter : IDisposable
{
    private const int MaxEndOfBandRun = 0x7FFF;

    /// <summary>The number of correction bits above which a run of end-of-band symbols is written.</summary>
    private const int MaxCorrectionBits = (1 << 16) - 64 + 1;

    private readonly JpegBitstreamModel _model;
    private readonly JpegCoefficientStore _coefficients;
    private readonly int[] _componentChannels;
    private readonly AllocationScope _scope;
    private readonly WorkBudget? _work;
    private readonly CancellationToken _cancellationToken;
    private readonly JpegHuffmanEncoder?[] _dcTables = new JpegHuffmanEncoder?[4];
    private readonly JpegHuffmanEncoder?[] _acTables = new JpegHuffmanEncoder?[4];
    private readonly int[] _predictions = new int[4];

    // For each channel, the mask of the nonzero coefficients of each block in zig-zag order: computed at its first scan of AC
    // coefficients
    private readonly Av1PooledArray<ulong>?[] _nonzeroMasks;
    private readonly List<byte> _correctionBits = [];
    private readonly List<byte> _blockCorrectionBits = [];
    private PooledBuffer? _buffer;
    private int _length;
    private JpegBitWriter _bits;
    private int _paddingBitIndex;
    private int _endOfBandRun;
    private JpegHuffmanEncoder? _endOfBandTable;

    /// <param name="model">The description of the file.</param>
    /// <param name="coefficients">The quantized coefficients.</param>
    /// <param name="componentChannels">For each component of the frame, the index of its coefficients in <paramref name="coefficients"/>.</param>
    /// <param name="scope">The scope of the file and of the working memory.</param>
    /// <param name="work">The budget that the blocks the scans visit again are charged to, with the allowance of the pixels of the frame; <see langword="null"/> for a file that does not come from an input.</param>
    /// <param name="cancellationToken">The token checked between rows of minimum coded units.</param>
    public JpegBitstreamWriter(JpegBitstreamModel model, JpegCoefficientStore coefficients, ReadOnlySpan<int> componentChannels, AllocationScope scope, WorkBudget? work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(coefficients);
        ArgumentNullException.ThrowIfNull(scope);
        _model = model;
        _componentChannels = componentChannels.ToArray();
        _coefficients = coefficients;
        _scope = scope;
        _work = work;
        _nonzeroMasks = new Av1PooledArray<ulong>?[coefficients.ComponentCount];
        _cancellationToken = cancellationToken;
    }

    /// <summary>Gets the bytes of the file, once <see cref="Write"/> returned.</summary>
    public ReadOnlyMemory<byte> WrittenMemory => _buffer is null ? default : _buffer.RawBuffer.AsMemory(0, _length);

    /// <summary>Writes the file.</summary>
    /// <exception cref="ImageResourceLimitException">The scans repeat far more work than the pixels of the file justify, or the file exceeds the live-allocation limit.</exception>
    /// <exception cref="InvalidImageContentException">The description is not the one of a JPEG file, or the coefficients cannot be coded with its tables.</exception>
    public void Write()
    {
        var model = _model;
        var applicationIndex = 0;
        var commentIndex = 0;
        var interMarkerIndex = 0;
        var quantizationIndex = 0;
        var huffmanIndex = 0;
        var scanIndex = 0;
        var hasFrame = false;
        Append([0xFF, 0xD8]);
        foreach (var marker in model.MarkerOrder)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (marker)
            {
                case 0xC0 or 0xC1 or 0xC2:
                    if (hasFrame)
                        throw Invalid("it has two frame headers.");

                    hasFrame = true;
                    WriteFrameHeader(marker);
                    break;

                case 0xC4:
                    WriteHuffmanTables(ref huffmanIndex);
                    break;

                case 0xDB:
                    WriteQuantizationTables(ref quantizationIndex);
                    break;

                case 0xDD:
                    WriteSegment(marker, [(byte)(model.RestartInterval >> 8), (byte)model.RestartInterval]);
                    break;

                case 0xDA:
                    if (!hasFrame || scanIndex >= model.Scans.Count)
                        throw Invalid("a scan has no frame header or no description.");

                    if (scanIndex == 0)
                    {
                        ChargeScans();
                    }

                    WriteScan(model.Scans[scanIndex++]);
                    break;

                case >= 0xE0 and <= 0xEF:
                    if (applicationIndex >= model.ApplicationSegments.Count)
                        throw Invalid("an application segment has no content.");

                    Append([0xFF]);
                    Append(model.ApplicationSegments[applicationIndex++]);
                    break;

                case 0xFE:
                    if (commentIndex >= model.CommentSegments.Count)
                        throw Invalid("a comment has no content.");

                    Append([0xFF]);
                    Append(model.CommentSegments[commentIndex++]);
                    break;

                case JpegBitstreamModel.InterMarkerData:
                    if (interMarkerIndex >= model.InterMarkerSegments.Count)
                        throw Invalid("data between markers have no content.");

                    Append(model.InterMarkerSegments[interMarkerIndex++]);
                    break;

                case 0xD9:
                    Append([0xFF, 0xD9]);
                    Append(model.TailData);
                    ReleaseMasks();
                    return;

                default:
                    throw Invalid(string.Create(CultureInfo.InvariantCulture, $"the marker 0x{marker:X2} cannot be rebuilt."));
            }
        }

        throw Invalid("it has no end of image.");
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
        ReleaseMasks();
    }

    private void ReleaseMasks()
    {
        for (var channel = 0; channel < _nonzeroMasks.Length; channel++)
        {
            _nonzeroMasks[channel]?.Dispose();
            _nonzeroMasks[channel] = null;
        }
    }

    /// <summary>Charges the work of every scan at once, so that a file with too many of them ends before its first one is written.</summary>
    private void ChargeScans()
    {
        if (_work is null)
            return;

        var model = _model;
        Span<bool> isCoded = stackalloc bool[4];
        var units = 0L;
        foreach (var scan in model.Scans)
        {
            if (scan.Components.Exists(component => (uint)component.Component >= (uint)model.Components.Count))
                throw Invalid("a scan codes a component that does not exist.");

            units += model.GetRepeatedWork(scan, isCoded);
        }

        _work.AddPixels((long)model.Width * model.Height);
        _work.Charge(units);
    }

    private static InvalidImageContentException Invalid(string message)
        => new("The JPEG reconstruction data of the JPEG XL file are invalid: " + message, ImageFormat.JpegXl);

    private void WriteFrameHeader(byte marker)
    {
        var model = _model;
        var count = model.Components.Count;
        if (count is 0 or > 4 || model.Width is <= 0 or > 65535 || model.Height is <= 0 or > 65535)
            throw Invalid("the frame is not the one of a JPEG file.");

        Span<byte> payload = stackalloc byte[6 + (3 * 4)];
        payload[0] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(payload[1..], (ushort)model.Height);
        BinaryPrimitives.WriteUInt16BigEndian(payload[3..], (ushort)model.Width);
        payload[5] = (byte)count;
        for (var c = 0; c < count; c++)
        {
            var component = model.Components[c];
            if ((uint)component.QuantizationTable >= (uint)model.QuantizationTables.Count)
                throw Invalid("a component uses a quantization table that does not exist.");

            payload[6 + (3 * c)] = (byte)component.Id;
            payload[7 + (3 * c)] = (byte)((component.HorizontalSampling << 4) | component.VerticalSampling);
            payload[8 + (3 * c)] = (byte)model.QuantizationTables[component.QuantizationTable].Slot;
        }

        WriteSegment(marker, payload[..(6 + (3 * count))]);
    }

    /// <summary>Writes a segment of quantization tables: the tables of the file up to the one that ends its segment.</summary>
    private void WriteQuantizationTables(ref int index)
    {
        Span<byte> payload = stackalloc byte[4 * 129];
        var length = 0;
        var zigZag = JpegIdct.ZigZag;
        while (true)
        {
            if (index >= _model.QuantizationTables.Count || length + 129 > payload.Length)
                throw Invalid("a segment of quantization tables has no end.");

            var table = _model.QuantizationTables[index++];
            if (!table.HasValues)
                throw Invalid("a quantization table that no component uses cannot be rebuilt.");

            payload[length++] = (byte)((table.Precision << 4) | table.Slot);
            for (var k = 0; k < 64; k++)
            {
                var value = table.Values[zigZag[k]];
                if (table.Precision != 0)
                {
                    payload[length++] = (byte)(value >> 8);
                }
                else if (value > 255)
                {
                    throw Invalid("a quantization table of 8 bits has a larger value.");
                }

                payload[length++] = (byte)value;
            }

            if (table.IsLast)
                break;
        }

        WriteSegment(0xDB, payload[..length]);
    }

    /// <summary>Writes a segment of Huffman tables: the tables of the file up to the one that ends its segment, which become the tables of the scans that follow.</summary>
    private void WriteHuffmanTables(ref int index)
    {
        using var payload = _scope.Rent(8 * (17 + 256), AllocationKind.Temporary, clear: false);
        var span = payload.RawBuffer.AsSpan(0, 8 * (17 + 256));
        var length = 0;
        while (true)
        {
            if (index >= _model.HuffmanTables.Count || length + 17 + 256 > span.Length)
                throw Invalid("a segment of Huffman tables has no end.");

            var table = _model.HuffmanTables[index++];
            span[length++] = (byte)((table.IsAc ? 0x10 : 0) | table.Slot);
            table.Counts.CopyTo(span[length..]);
            length += 16;
            table.Values.CopyTo(span[length..]);
            length += table.Values.Length;
            try
            {
                (table.IsAc ? _acTables : _dcTables)[table.Slot] = new JpegHuffmanEncoder(table.Counts, table.Values);
            }
            catch (ArgumentException)
            {
                throw Invalid("a Huffman table is not a prefix code.");
            }

            if (table.IsLast)
                break;
        }

        WriteSegment(0xC4, span[..length]);
    }

    private void WriteSegment(byte marker, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2)];
        Append(header);
        Append(payload);
    }

    private void WriteScan(JpegBitstreamScan scan)
    {
        var model = _model;
        var isProgressive = model.FrameMarker == 0xC2;
        var count = scan.Components.Count;
        if (count is 0 or > 4 || scan.SpectralStart > scan.SpectralEnd || scan.SpectralEnd > 63)
            throw Invalid("a scan is not the one of a JPEG file.");

        if (isProgressive ? (scan.SpectralStart == 0) != (scan.SpectralEnd == 0) || (scan.SpectralStart != 0 && count != 1) : scan.SpectralStart != 0 || scan.SpectralEnd != 63 || scan.SuccessiveHigh != 0 || scan.SuccessiveLow != 0)
            throw Invalid("a scan does not code the coefficients its frame allows.");

        Span<byte> header = stackalloc byte[1 + (2 * 4) + 3];
        header[0] = (byte)count;
        var maxHorizontal = 1;
        var maxVertical = 1;
        foreach (var component in model.Components)
        {
            maxHorizontal = Math.Max(maxHorizontal, component.HorizontalSampling);
            maxVertical = Math.Max(maxVertical, component.VerticalSampling);
        }

        for (var i = 0; i < count; i++)
        {
            var scanComponent = scan.Components[i];
            if ((uint)scanComponent.Component >= (uint)model.Components.Count)
                throw Invalid("a scan codes a component that does not exist.");

            header[1 + (2 * i)] = (byte)model.Components[scanComponent.Component].Id;
            header[2 + (2 * i)] = (byte)((scanComponent.DcTable << 4) | scanComponent.AcTable);
        }

        var tail = 1 + (2 * count);
        header[tail] = (byte)scan.SpectralStart;
        header[tail + 1] = (byte)scan.SpectralEnd;
        header[tail + 2] = (byte)((scan.SuccessiveHigh << 4) | scan.SuccessiveLow);
        WriteSegment(0xDA, header[..(tail + 3)]);

        // The minimum coded units: one block of the component of a scan of one component; otherwise, for each component, the
        // blocks of a rectangle of its sampling factors
        int unitsWide;
        int unitsHigh;
        if (count == 1)
        {
            var component = model.Components[scan.Components[0].Component];
            unitsWide = DivideCeiling(DivideCeiling(model.Width * component.HorizontalSampling, maxHorizontal), 8);
            unitsHigh = DivideCeiling(DivideCeiling(model.Height * component.VerticalSampling, maxVertical), 8);
        }
        else
        {
            unitsWide = DivideCeiling(model.Width, 8 * maxHorizontal);
            unitsHigh = DivideCeiling(model.Height, 8 * maxVertical);
        }

        _bits.Reset();
        _predictions.AsSpan().Clear();
        _endOfBandRun = 0;
        _endOfBandTable = null;
        _correctionBits.Clear();
        if (isProgressive && scan.SpectralStart != 0)
        {
            WriteProgressiveAcScan(scan, unitsWide, unitsHigh);
            WriteEndOfBandRun();
            PadToByte();
            return;
        }

        var restartsToGo = model.RestartInterval;
        var nextRestart = 0;
        var blockIndex = 0;
        var resetIndex = 0;
        var zeroRunIndex = 0;
        var resetPoints = scan.ResetPoints.Span;
        var zeroRuns = scan.ExtraZeroRuns.Span;
        for (var unitY = 0; unitY < unitsHigh; unitY++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var unitX = 0; unitX < unitsWide; unitX++)
            {
                if (model.RestartInterval > 0 && restartsToGo == 0)
                {
                    WriteRestart(ref nextRestart);
                    restartsToGo = model.RestartInterval;
                }

                foreach (var scanComponent in scan.Components)
                {
                    var component = model.Components[scanComponent.Component];
                    var horizontal = count == 1 ? 1 : component.HorizontalSampling;
                    var vertical = count == 1 ? 1 : component.VerticalSampling;
                    for (var v = 0; v < vertical; v++)
                    {
                        for (var h = 0; h < horizontal; h++)
                        {
                            var x = (unitX * horizontal) + h;
                            var y = (unitY * vertical) + v;
                            var channel = _componentChannels[scanComponent.Component];
                            if (x >= _coefficients.GetBlocksWide(channel) || y >= _coefficients.GetBlocksHigh(channel))
                                throw Invalid("a scan codes a block the image does not have.");

                            if (resetIndex < resetPoints.Length && resetPoints[resetIndex] == blockIndex)
                            {
                                WriteEndOfBandRun();
                                resetIndex++;
                            }

                            var extraZeroRuns = 0;
                            if (zeroRunIndex < zeroRuns.Length && zeroRuns[zeroRunIndex].Block == blockIndex)
                            {
                                extraZeroRuns = zeroRuns[zeroRunIndex++].Count;
                            }

                            var block = _coefficients.GetBlock(channel, x, y);
                            if (!isProgressive)
                            {
                                WriteSequentialBlock(block, scanComponent, extraZeroRuns);
                            }
                            else
                            {
                                WriteProgressiveDc(block, scanComponent, scan);
                            }

                            blockIndex++;
                        }
                    }
                }

                restartsToGo--;
            }
        }

        if (resetIndex != resetPoints.Length || zeroRunIndex != zeroRuns.Length)
            throw Invalid("a scan describes blocks it does not have.");

        WriteEndOfBandRun();
        PadToByte();
    }

    /// <summary>Ends an interval of the scan and writes its restart marker: the entropy coder starts again.</summary>
    private void WriteRestart(ref int nextRestart)
    {
        WriteEndOfBandRun();
        PadToByte();
        Append([0xFF, (byte)(0xD0 + nextRestart)]);
        nextRestart = (nextRestart + 1) & 7;
        _predictions.AsSpan().Clear();
    }

    /// <summary>
    /// Writes the blocks of a progressive scan of AC coefficients, which has one component. A block whose coefficients are
    /// all zero at the precision of the scan only extends the run of blocks that end their band.
    /// </summary>
    private void WriteProgressiveAcScan(JpegBitstreamScan scan, int unitsWide, int unitsHigh)
    {
        var scanComponent = scan.Components[0];
        var channel = _componentChannels[scanComponent.Component];
        var blocksWide = _coefficients.GetBlocksWide(channel);
        if (unitsWide > blocksWide || unitsHigh > _coefficients.GetBlocksHigh(channel))
            throw Invalid("a scan codes a block the image does not have.");

        var ac = GetTable(_acTables, scanComponent.AcTable);
        var masks = GetNonzeroMasks(channel);
        var band = JpegProgressiveScanDecoder.GetBandMask(scan.SpectralStart, scan.SpectralEnd);
        var resetPoints = scan.ResetPoints.Span;
        var zeroRuns = scan.ExtraZeroRuns.Span;
        var restartInterval = _model.RestartInterval;
        var restartsToGo = restartInterval;
        var nextRestart = 0;
        var blockIndex = 0;
        for (var y = 0; y < unitsHigh; y++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var row = masks.Slice(y * blocksWide, unitsWide);
            for (var x = 0; x < row.Length; x++)
            {
                if (restartInterval > 0)
                {
                    if (restartsToGo == 0)
                    {
                        WriteRestart(ref nextRestart);
                        restartsToGo = restartInterval;
                    }

                    restartsToGo--;
                }

                if (!resetPoints.IsEmpty && resetPoints[0] == blockIndex)
                {
                    WriteEndOfBandRun();
                    resetPoints = resetPoints[1..];
                }

                var extraZeroRuns = 0;
                if (!zeroRuns.IsEmpty && zeroRuns[0].Block == blockIndex)
                {
                    extraZeroRuns = zeroRuns[0].Count;
                    zeroRuns = zeroRuns[1..];
                }

                blockIndex++;
                if ((row[x] & band) != 0)
                {
                    var block = _coefficients.GetBlock(channel, x, y);
                    if (scan.SuccessiveHigh == 0)
                    {
                        var significant = JpegProgressiveScanDecoder.ToZigZagMask(JpegProgressiveScanEncoder.GetSignificantMask(block, scan.SuccessiveLow)) & band;
                        WriteProgressiveAcFirst(block, significant, ac, scan, extraZeroRuns);
                    }
                    else
                    {
                        var (significant, known) = JpegProgressiveScanEncoder.GetSignificantMasks(block, scan.SuccessiveLow);
                        WriteProgressiveAcRefinement(block, JpegProgressiveScanDecoder.ToZigZagMask(significant) & band, JpegProgressiveScanDecoder.ToZigZagMask(known), ac, scan, extraZeroRuns);
                    }
                }
                else if (extraZeroRuns != 0)
                {
                    if (scan.SuccessiveHigh == 0)
                    {
                        WriteProgressiveAcFirst([], significant: 0, ac, scan, extraZeroRuns);
                    }
                    else
                    {
                        WriteProgressiveAcRefinement([], significant: 0, known: 0, ac, scan, extraZeroRuns);
                    }
                }
                else
                {
                    ExtendEndOfBandRun(ac);
                }
            }
        }

        if (!resetPoints.IsEmpty || !zeroRuns.IsEmpty)
            throw Invalid("a scan describes blocks it does not have.");
    }

    /// <summary>Gets the masks of the nonzero coefficients of the blocks of a channel, in zig-zag order.</summary>
    private ReadOnlySpan<ulong> GetNonzeroMasks(int channel)
    {
        if (_nonzeroMasks[channel] is { } existing)
            return existing.Span;

        var blocksWide = _coefficients.GetBlocksWide(channel);
        var blocksHigh = _coefficients.GetBlocksHigh(channel);
        var masks = Av1PooledArray<ulong>.Rent(_scope, (long)blocksWide * blocksHigh, clear: false, AllocationKind.Temporary);
        _nonzeroMasks[channel] = masks;
        var span = masks.Span;
        for (var y = 0; y < blocksHigh; y++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var row = span.Slice(y * blocksWide, blocksWide);
            for (var x = 0; x < row.Length; x++)
            {
                row[x] = JpegProgressiveScanDecoder.ToZigZagMask(JpegIdct.GetNonzeroMask(_coefficients.GetBlock(channel, x, y)));
            }
        }

        return span;
    }

    /// <summary>Adds a block to the run of the blocks that end their band.</summary>
    private void ExtendEndOfBandRun(JpegHuffmanEncoder ac)
    {
        _endOfBandTable = ac;
        _endOfBandRun++;
        if (_endOfBandRun == MaxEndOfBandRun)
        {
            WriteEndOfBandRun();
        }
    }

    private static JpegHuffmanEncoder GetTable(JpegHuffmanEncoder?[] tables, int slot)
        => tables[slot] ?? throw Invalid("a scan uses a Huffman table that is not defined.");

    /// <summary>A block of a sequential scan (section F.1.2): the difference of its DC coefficient with the previous one, then its AC coefficients as runs of zeros and values.</summary>
    private void WriteSequentialBlock(ReadOnlySpan<short> block, JpegBitstreamScanComponent component, int extraZeroRuns)
    {
        var dc = GetTable(_dcTables, component.DcTable);
        var ac = GetTable(_acTables, component.AcTable);
        var zigZag = JpegIdct.ZigZag;
        var span = GetSpan(64 * 8);
        var position = 0;
        try
        {
            var difference = block[0] - _predictions[component.Component];
            _predictions[component.Component] = block[0];
            _bits.WriteValue(span, ref position, dc, symbolHigh: 0, difference);
            var run = 0;
            for (var k = 1; k < 64; k++)
            {
                var value = block[zigZag[k]];
                if (value == 0)
                {
                    run++;
                    continue;
                }

                while (run > 15)
                {
                    _bits.WriteSymbol(span, ref position, ac, 0xF0);
                    run -= 16;
                }

                _bits.WriteValue(span, ref position, ac, run, value);
                run = 0;
            }

            for (var i = 0; i < extraZeroRuns; i++)
            {
                _bits.WriteSymbol(span, ref position, ac, 0xF0);
                run -= 16;
            }

            if (run > 0)
            {
                _bits.WriteSymbol(span, ref position, ac, 0x00);
            }
        }
        catch (InvalidOperationException)
        {
            throw Invalid("a coefficient has no code in the Huffman table of its scan.");
        }

        _length += position;
    }

    /// <summary>The DC coefficient of a block in a progressive scan (section G.1.2.1): its high bits as a difference, or one more bit.</summary>
    private void WriteProgressiveDc(ReadOnlySpan<short> block, JpegBitstreamScanComponent component, JpegBitstreamScan scan)
    {
        var span = GetSpan(16);
        var position = 0;
        if (scan.SuccessiveHigh != 0)
        {
            _bits.Write(span, ref position, (uint)((block[0] >> scan.SuccessiveLow) & 1), 1);
        }
        else
        {
            var value = block[0] >> scan.SuccessiveLow;
            var difference = value - _predictions[component.Component];
            _predictions[component.Component] = value;
            try
            {
                _bits.WriteValue(span, ref position, GetTable(_dcTables, component.DcTable), symbolHigh: 0, difference);
            }
            catch (InvalidOperationException)
            {
                throw Invalid("a coefficient has no code in the Huffman table of its scan.");
            }
        }

        _length += position;
    }

    /// <summary>The first scan of a band of AC coefficients of a block (section G.1.2.2): the high bits of the coefficients, and runs of blocks that have none.</summary>
    /// <param name="block">The coefficients.</param>
    /// <param name="significant">The mask of the coefficients of the band that the scan codes, in zig-zag order.</param>
    /// <param name="ac">The Huffman table of the scan.</param>
    /// <param name="scan">The scan.</param>
    /// <param name="extraZeroRuns">The number of runs of 16 zeros that end the block.</param>
    private void WriteProgressiveAcFirst(ReadOnlySpan<short> block, ulong significant, JpegHuffmanEncoder ac, JpegBitstreamScan scan, int extraZeroRuns)
    {
        var zigZag = JpegIdct.ZigZag;
        var next = scan.SpectralStart;
        int run;
        for (; significant != 0; significant &= significant - 1)
        {
            var k = BitOperations.TrailingZeroCount(significant);
            run = k - next;
            next = k + 1;

            // The magnitude is shifted; a negative value is coded as the complement of its magnitude
            int value = block[zigZag[k]];
            var magnitude = Math.Abs(value) >> scan.SuccessiveLow;
            WriteEndOfBandRun();
            var span = GetSpan(64);
            var position = 0;
            try
            {
                while (run > 15)
                {
                    _bits.WriteSymbol(span, ref position, ac, 0xF0);
                    run -= 16;
                }

                var size = 32 - BitOperations.LeadingZeroCount((uint)magnitude);
                _bits.WriteSymbol(span, ref position, ac, (run << 4) | size);
                _bits.Write(span, ref position, (uint)(value < 0 ? ~magnitude : magnitude) & ((1u << size) - 1), size);
            }
            catch (InvalidOperationException)
            {
                throw Invalid("a coefficient has no code in the Huffman table of its scan.");
            }

            _length += position;
        }

        run = scan.SpectralEnd + 1 - next;
        if (extraZeroRuns > 0)
        {
            WriteEndOfBandRun();
            var span = GetSpan(extraZeroRuns * 4);
            var position = 0;
            try
            {
                for (var i = 0; i < extraZeroRuns; i++)
                {
                    _bits.WriteSymbol(span, ref position, ac, 0xF0);
                    run -= 16;
                }
            }
            catch (InvalidOperationException)
            {
                throw Invalid("a coefficient has no code in the Huffman table of its scan.");
            }

            _length += position;
        }

        if (run > 0)
        {
            ExtendEndOfBandRun(ac);
        }
    }

    /// <summary>
    /// A later scan of a band of AC coefficients of a block (section G.1.2.3): the coefficients that become non-zero, each
    /// after the run of the zeros that precede it, and one more bit of the coefficients that already are.
    /// </summary>
    /// <param name="block">The coefficients.</param>
    /// <param name="significant">The mask of the coefficients of the band that are not zero after the scan, in zig-zag order.</param>
    /// <param name="known">The mask of the coefficients that were not zero before the scan.</param>
    /// <param name="ac">The Huffman table of the scan.</param>
    /// <param name="scan">The scan.</param>
    /// <param name="extraZeroRuns">The number of runs of 16 zeros that end the block.</param>
    private void WriteProgressiveAcRefinement(ReadOnlySpan<short> block, ulong significant, ulong known, JpegHuffmanEncoder ac, JpegBitstreamScan scan, int extraZeroRuns)
    {
        var zigZag = JpegIdct.ZigZag;

        // The last coefficient that becomes non-zero
        var last = 63 - BitOperations.LeadingZeroCount(significant & ~known);
        var next = scan.SpectralStart;
        var run = 0;
        _blockCorrectionBits.Clear();
        try
        {
            for (; significant != 0; significant &= significant - 1)
            {
                var k = BitOperations.TrailingZeroCount(significant);
                run += k - next;
                next = k + 1;

                // A run of 16 zeros is only needed before a coefficient that becomes non-zero
                while (run > 15 && k <= last)
                {
                    WriteEndOfBandRun();
                    WriteSymbolWithCorrectionBits(ac, 0xF0, signBit: -1);
                    run -= 16;
                }

                int value = block[zigZag[k]];
                if ((known & (1UL << k)) != 0)
                {
                    // The coefficient is already non-zero: one more bit of it
                    _blockCorrectionBits.Add((byte)((Math.Abs(value) >> scan.SuccessiveLow) & 1));
                    continue;
                }

                WriteEndOfBandRun();
                WriteSymbolWithCorrectionBits(ac, (run << 4) | 1, signBit: value < 0 ? 0 : 1);
                run = 0;
            }

            run += scan.SpectralEnd + 1 - next;
            for (var i = 0; i < extraZeroRuns; i++)
            {
                WriteEndOfBandRun();
                WriteSymbolWithCorrectionBits(ac, 0xF0, signBit: -1);
                run -= 16;
            }
        }
        catch (InvalidOperationException)
        {
            throw Invalid("a coefficient has no code in the Huffman table of its scan.");
        }

        if (run > 0 || _blockCorrectionBits.Count > 0)
        {
            // The block ends the band: its correction bits follow the ones of the run it joins
            _endOfBandTable = ac;
            _endOfBandRun++;
            _correctionBits.AddRange(_blockCorrectionBits);
            _blockCorrectionBits.Clear();
            if (_endOfBandRun == MaxEndOfBandRun || _correctionBits.Count > MaxCorrectionBits)
            {
                WriteEndOfBandRun();
            }
        }
    }

    /// <summary>Writes a symbol of a refinement scan, the sign of the coefficient it introduces, then the correction bits of the coefficients it passes.</summary>
    private void WriteSymbolWithCorrectionBits(JpegHuffmanEncoder table, int symbol, int signBit)
    {
        var span = GetSpan(16 + (_blockCorrectionBits.Count / 4));
        var position = 0;
        _bits.WriteSymbol(span, ref position, table, symbol);
        if (signBit >= 0)
        {
            _bits.Write(span, ref position, (uint)signBit, 1);
        }

        foreach (var bit in _blockCorrectionBits)
        {
            _bits.Write(span, ref position, bit, 1);
        }

        _blockCorrectionBits.Clear();
        _length += position;
    }

    /// <summary>Writes the run of blocks that end their band, if any: the symbol of its length, its low bits, then the correction bits of its blocks.</summary>
    private void WriteEndOfBandRun()
    {
        if (_endOfBandRun == 0)
            return;

        var table = _endOfBandTable!;
        var size = BitOperations.Log2((uint)_endOfBandRun);
        var span = GetSpan(16 + (_correctionBits.Count / 4));
        var position = 0;
        try
        {
            _bits.WriteSymbol(span, ref position, table, size << 4);
        }
        catch (InvalidOperationException)
        {
            throw Invalid("a run of blocks has no code in the Huffman table of its scan.");
        }

        if (size > 0)
        {
            _bits.Write(span, ref position, (uint)_endOfBandRun & ((1u << size) - 1), size);
        }

        foreach (var bit in _correctionBits)
        {
            _bits.Write(span, ref position, bit, 1);
        }

        _length += position;
        _correctionBits.Clear();
        _endOfBandRun = 0;
    }

    /// <summary>Completes the last byte of an interval: with ones, or with the bits the file had.</summary>
    private void PadToByte()
    {
        var count = (8 - _bits.PendingBitCount) & 7;
        if (count == 0)
            return;

        var padding = (1u << count) - 1;
        if (_model.HasPaddingBits)
        {
            var bits = _model.PaddingBits.Span;
            if (_paddingBitIndex + count > bits.Length)
                throw Invalid("the padding bits of the scans are missing.");

            padding = 0;
            for (var i = 0; i < count; i++)
            {
                padding = (padding << 1) | bits[_paddingBitIndex++];
            }
        }

        var span = GetSpan(2);
        var position = 0;
        _bits.Write(span, ref position, padding, count);
        _length += position;
    }

    private static int DivideCeiling(int value, int divisor) => (value + divisor - 1) / divisor;

    private void Append(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(GetSpan(bytes.Length));
        _length += bytes.Length;
    }

    /// <summary>Gets the memory that follows the bytes written so far: at least <paramref name="count"/> bytes.</summary>
    private Span<byte> GetSpan(int count)
    {
        var required = (long)_length + count;
        if (_buffer is null || required > _buffer.RawBuffer.Length)
        {
            if (required > CheckedSizes.MaxBufferLength)
                throw CheckedSizes.CreateOverflowException(_scope.Limits);

            var capacity = (int)Math.Min(CheckedSizes.MaxBufferLength, Math.Max(required, Math.Max(64 * 1024, (long)(_buffer?.RawBuffer.Length ?? 0) * 2)));
            var larger = _scope.Rent(capacity, AllocationKind.Temporary, clear: false);
            _buffer?.RawBuffer.AsSpan(0, _length).CopyTo(larger.RawBuffer);
            _buffer?.Dispose();
            _buffer = larger;
        }

        return _buffer.RawBuffer.AsSpan(_length);
    }
}
