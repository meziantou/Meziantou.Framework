using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The entropy decoding of the macroblocks of an image plane, from left to right and from top to bottom: the parsing of the
/// four bands, the prediction of the coefficients and of the coded block patterns, and the dequantization (ITU-T T.832 clauses
/// 8.7.11 to 8.7.19, and 9.3 to 9.8).
/// </summary>
/// <remarks>
/// <para>
/// Ported from <c>image/decode/segdec.c</c>, <c>image/decode/strPredQuantDec.c</c> and <c>image/sys/strPredQuant.c</c> of jxrlib
/// (BSD 2-Clause, see THIRD-PARTY-NOTICES.md).
/// </para>
/// <para>
/// The coefficients of a component are stored by macroblock, then by column of blocks: the 16 coefficients of a block follow
/// the ones of the block above it. Only the predictions of the current and of the previous row of macroblocks are kept.
/// </para>
/// </remarks>
internal sealed class JpegXrMacroblockDecoder
{
    /// <summary>The index of each DC and low-pass coefficient of a macroblock, in raster order, in the blocks stored column by column.</summary>
    private static ReadOnlySpan<byte> LowPassBlocks => [0, 8, 4, 13, 2, 15, 3, 14, 1, 12, 5, 9, 7, 11, 6, 10];

    private static ReadOnlySpan<byte> LowPassBlocks420 => [0, 2, 1, 3];

    private static ReadOnlySpan<byte> LowPassBlocks422 => [0, 4, 1, 5, 2, 6, 3, 7];

    /// <summary>The block of each bit of a coded block pattern: the blocks of each quarter of a macroblock follow each other.</summary>
    private static ReadOnlySpan<byte> PatternBlocks => [0, 4, 1, 5, 8, 12, 9, 13, 2, 6, 3, 7, 10, 14, 11, 15];

    private static ReadOnlySpan<byte> PatternBlocks420 => [0, 2, 1, 3];

    private static ReadOnlySpan<byte> PatternBlocks422 => [0, 4, 1, 5, 2, 6, 3, 7];

    private static ReadOnlySpan<byte> RunBases => [1, 2, 3, 5, 7, 1, 2, 3, 5, 7, 1, 2, 3, 4, 5];

    private static ReadOnlySpan<byte> RunBits => [0, 0, 1, 1, 3, 0, 0, 1, 1, 2, 0, 0, 0, 0, 1];

    /// <summary>The group of run codes for each maximal run, from 5 to 14.</summary>
    private static ReadOnlySpan<byte> RunGroups => [10, 10, 5, 5, 5, 5, 0, 0, 0, 0];

    private static ReadOnlySpan<byte> LevelBases => [2, 3, 4, 6, 10, 14];

    private static ReadOnlySpan<byte> LevelBits => [0, 0, 1, 2, 2, 2];

    private static ReadOnlySpan<byte> PairPatterns => [6, 9, 10, 12];

    private static ReadOnlySpan<byte> PatternBits => [0, 2, 1, 2, 2, 0];

    private static ReadOnlySpan<byte> PatternOffsets => [0, 4, 2, 8, 12, 1];

    private static ReadOnlySpan<byte> Patterns => [0, 15, 3, 12, 1, 2, 4, 8, 5, 6, 9, 10, 7, 11, 13, 14];

    private readonly JpegXrPlaneHeader _header;
    private readonly JpegXrInternalColorFormat _colorFormat;
    private readonly int _componentCount;
    private readonly int _fullComponentCount;
    private readonly bool _isFrequencyOrder;
    private readonly int[] _levels = new int[16 * 16];
    private readonly int[] _patterns = new int[16];
    private readonly int[] _patternDifferences = new int[16];
    private Prediction[] _current;
    private Prediction[] _previous;
    private readonly int _columns;

    // The position of the macroblock
    private int _column;
    private bool _isLeftmost;
    private bool _isTopmost;
    private int _lowPassIndex;
    private int _orientation;

    /// <summary>Creates a decoder; the caller charges <see cref="GetStateLength"/> bytes before.</summary>
    public JpegXrMacroblockDecoder(JpegXrPlaneHeader header, int macroblockColumns, bool isFrequencyOrder)
    {
        _header = header;
        _colorFormat = header.ColorFormat;
        _componentCount = header.ComponentCount;
        _fullComponentCount = header.IsSubsampled ? 1 : header.ComponentCount;
        _isFrequencyOrder = isFrequencyOrder;
        _columns = macroblockColumns;
        _current = new Prediction[macroblockColumns * header.ComponentCount];
        _previous = new Prediction[macroblockColumns * header.ComponentCount];
    }

    /// <summary>Gets the index of the high-pass quantizer of the last macroblock.</summary>
    public int HighPassIndex { get; private set; }

    public static long GetStateLength(JpegXrPlaneHeader header, int macroblockColumns) => 2L * macroblockColumns * header.ComponentCount * Unsafe.SizeOf<Prediction>();

    /// <summary>Ends a row of macroblocks.</summary>
    public void EndRow() => (_current, _previous) = (_previous, _current);

    /// <summary>Decodes a macroblock.</summary>
    /// <param name="context">The state of the tile.</param>
    /// <param name="quantizers">The quantizers of the tile.</param>
    /// <param name="readers">The reader of each band, which are the same one in spatial order.</param>
    /// <param name="column">The column of the macroblock in the image.</param>
    /// <param name="tileStart">The first column of the tile.</param>
    /// <param name="tileEnd">The column after the last one of the tile.</param>
    /// <param name="isTopmost">Whether the macroblock is in the first row of the tile.</param>
    /// <param name="coefficients">Receives the coefficients of each component of the row of macroblocks; they are zero.</param>
    public void Decode(JpegXrTileContext context, JpegXrQuantizers quantizers, in JpegXrBandReaders readers, int column, int tileStart, int tileEnd, bool isTopmost, PooledBuffer[] coefficients)
    {
        _column = column;
        _isLeftmost = column == tileStart;
        _isTopmost = isTopmost;
        var startsScan = ((column - tileStart) & 15) == 0;
        var adapts = startsScan || column + 1 == tileEnd;
        _levels.AsSpan(0, 16 * _componentCount).Clear();
        _lowPassIndex = 0;
        HighPassIndex = 0;
        if (!_isFrequencyOrder)
        {
            if (_header.HasLowPass)
            {
                _lowPassIndex = ReadQuantizerIndex(readers.Dc, quantizers.LowPassIndexBits, quantizers.LowPassCount);
            }

            if (_header.HasHighPass)
            {
                HighPassIndex = ReadQuantizerIndex(readers.Dc, quantizers.HighPassIndexBits, quantizers.HighPassCount);
            }
        }

        DecodeDc(context, readers.Dc);
        if (!_header.HasLowPass && adapts)
        {
            context.AdaptDc();
        }

        if (_header.HasLowPass)
        {
            if (_isFrequencyOrder)
            {
                _lowPassIndex = ReadQuantizerIndex(readers.LowPass, quantizers.LowPassIndexBits, quantizers.LowPassCount);
            }

            if (startsScan)
            {
                context.LowPassScan.ResetTotals();
            }

            DecodeLowPass(context, readers.LowPass);
            if (adapts)
            {
                context.AdaptLowPass();
            }
        }

        PredictLowPass();
        Dequantize(quantizers, coefficients);
        if (_header.HasHighPass)
        {
            if (_isFrequencyOrder)
            {
                HighPassIndex = ReadQuantizerIndex(readers.HighPass, quantizers.HighPassIndexBits, quantizers.HighPassCount);
            }

            if (quantizers.HighPassIndexBits == 0 && quantizers.HighPassCount > 1)
            {
                HighPassIndex = _lowPassIndex;
            }

            if (startsScan)
            {
                context.HorizontalHighPassScan.ResetTotals();
                context.VerticalHighPassScan.ResetTotals();
            }

            DecodePatterns(context, readers.HighPass);
            PredictPatterns(context);
            DecodeHighPass(context, quantizers, readers, coefficients);
            if (adapts)
            {
                context.AdaptHighPass();
            }

            PredictHighPass(coefficients);
        }

        SavePrediction();
    }

    private static int ReadQuantizerIndex(JpegXrBitReader reader, int bits, int count)
    {
        if (bits == 0 || !reader.ReadBoolean())
            return 0;

        var index = (int)reader.Read(bits) + 1;
        if (index >= count)
            throw JpegXrFormat.Invalid("A macroblock of the JPEG XR image uses a quantizer that its tile does not have.");

        return index;
    }

    private Span<int> GetLevels(int component) => _levels.AsSpan(component * 16, 16);

    private void DecodeDc(JpegXrTileContext context, JpegXrBitReader reader)
    {
        var model = context.DcModel;
        var lumaCount = 0;
        var chromaCount = 0;
        if (_colorFormat is JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Yuvk or JpegXrInternalColorFormat.Components)
        {
            for (var i = 0; i < _componentCount; i++)
            {
                GetLevels(i)[0] = DecodeDcLevel(context.Codes[JpegXrTileContext.LumaDcLevelCode], reader, reader.ReadBoolean(), i == 0 ? model.LumaBits : model.ChromaBits, ref (i == 0 ? ref lumaCount : ref chromaCount));
            }
        }
        else
        {
            var presence = context.Codes[JpegXrTileContext.DcPresenceCode].Read(reader);
            GetLevels(0)[0] = DecodeDcLevel(context.Codes[JpegXrTileContext.LumaDcLevelCode], reader, (presence & 4) != 0, model.LumaBits, ref lumaCount);
            GetLevels(1)[0] = DecodeDcLevel(context.Codes[JpegXrTileContext.ChromaDcLevelCode], reader, (presence & 2) != 0, model.ChromaBits, ref chromaCount);
            GetLevels(2)[0] = DecodeDcLevel(context.Codes[JpegXrTileContext.ChromaDcLevelCode], reader, (presence & 1) != 0, model.ChromaBits, ref chromaCount);
        }

        model.Update(_colorFormat, _componentCount, lumaCount, chromaCount);
    }

    private static int DecodeDcLevel(JpegXrAdaptiveVlc code, JpegXrBitReader reader, bool isPresent, int bits, ref int count)
    {
        var level = 0;
        if (isPresent)
        {
            level = DecodeLevel(code, reader) - 1;
            count++;
        }

        level = (level << bits) | (int)reader.Read(bits);
        return level != 0 && reader.ReadBoolean() ? -level : level;
    }

    /// <summary>Reads an absolute level, at least 2.</summary>
    private static int DecodeLevel(JpegXrAdaptiveVlc code, JpegXrBitReader reader)
    {
        var index = code.Read(reader);
        if (index < 6)
            return LevelBases[index] + (int)reader.Read(LevelBits[index]);

        var bits = (int)reader.Read(4) + 4;
        if (bits == 19)
        {
            bits += (int)reader.Read(2);
            if (bits == 22)
            {
                bits += (int)reader.Read(3);
            }
        }

        return 2 + (1 << bits) + (int)reader.Read(bits);
    }

    private static int DecodeRun(JpegXrAdaptiveVlc code, JpegXrBitReader reader, int max)
    {
        if (max < 5)
        {
            if (max < 1)
                throw InvalidRun();

            var run = 1;
            while (run < max && !reader.ReadBoolean())
            {
                run++;
            }

            return run;
        }

        var index = RunGroups[max - 5] + code.Decode(reader);
        var value = RunBases[index] + (int)reader.Read(RunBits[index]);
        return value <= max ? value : throw InvalidRun();
    }

    private static InvalidImageContentException InvalidRun() => JpegXrFormat.Invalid("A block of the JPEG XR image has too many coefficients.");

    /// <summary>
    /// Reads the first index of a block: whether the coefficient follows the previous one (bit 0), whether its level is above 1
    /// (bit 1), and what follows: 0 for the end, 1 for a coefficient that follows it, 2 for a coefficient after a run of zeros.
    /// </summary>
    private static (bool HasRun, bool IsLarge, int Next) DecodeFirstIndex(JpegXrAdaptiveVlc code, JpegXrBitReader reader)
    {
        var index = code.Read(reader);
        return ((index & 1) == 0, (index & 2) != 0, index >> 2);
    }

    private static (bool IsLarge, int Next) DecodeIndex(JpegXrAdaptiveVlc code, JpegXrBitReader reader, int position)
    {
        int index;
        if (position < 14)
        {
            index = code.Read(reader);
        }
        else if (position == 14)
        {
            index = !reader.ReadBoolean() ? 0 : !reader.ReadBoolean() ? 2 : 1 + (2 * (int)reader.Read(1));
        }
        else
        {
            index = (int)reader.Read(1);
        }

        return ((index & 1) != 0, index >> 1);
    }

    private void DecodeLowPass(JpegXrTileContext context, JpegXrBitReader reader)
    {
        var isSubsampled = _header.IsSubsampled;
        var planeCount = isSubsampled ? 2 : _componentCount;
        var pattern = DecodeLowPassPattern(context, reader, planeCount);
        var model = context.LowPassModel;
        var lumaCount = 0;
        var chromaCount = 0;
        Span<int> chroma = stackalloc int[16];
        for (var plane = 0; plane < planeCount; plane++, pattern >>= 1)
        {
            var bits = plane == 0 ? model.LumaBits : model.ChromaBits;
            if (isSubsampled && plane > 0)
            {
                // The coefficients of the two chroma components alternate
                var coefficientCount = _colorFormat == JpegXrInternalColorFormat.Yuv420 ? 6 : 14;
                chroma.Clear();
                if ((pattern & 1) != 0)
                {
                    chromaCount += DecodeLowPassBlock(context, reader, chroma[(16 - coefficientCount)..], scan: null, 16 - coefficientCount, isChroma: true);
                }

                var values = chroma[(16 - coefficientCount)..];
                ReadOnlySpan<byte> order = coefficientCount == 6 ? [1, 2, 3] : [4, 1, 2, 3, 5, 6, 7];
                for (var i = 0; i < coefficientCount; i++)
                {
                    GetLevels(1 + (i & 1))[order[i >> 1]] = values[i];
                }

                if (bits > 0)
                {
                    for (var i = 1; i <= coefficientCount / 2; i++)
                    {
                        Refine(ref GetLevels(1)[i], reader, bits);
                        Refine(ref GetLevels(2)[i], reader, bits);
                    }
                }

                continue;
            }

            var levels = GetLevels(plane);
            if ((pattern & 1) != 0)
            {
                var count = DecodeLowPassBlock(context, reader, levels, context.LowPassScan, 1, isChroma: plane > 0);
                if (plane == 0)
                {
                    lumaCount += count;
                }
                else
                {
                    chromaCount += count;
                }
            }

            if (bits > 0)
            {
                for (var i = 1; i < 16; i++)
                {
                    Refine(ref levels[i], reader, bits);
                }
            }
        }

        model.Update(_colorFormat, _componentCount, lumaCount, chromaCount);
    }

    private static void Refine(ref int level, JpegXrBitReader reader, int bits)
    {
        level = level switch
        {
            > 0 => (level << bits) + (int)reader.Read(bits),
            < 0 => (level << bits) - (int)reader.Read(bits),
            _ => reader.ReadSigned(bits),
        };
    }

    private int DecodeLowPassPattern(JpegXrTileContext context, JpegXrBitReader reader, int planeCount)
    {
        if (_colorFormat is JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Yuvk or JpegXrInternalColorFormat.Components)
        {
            var bits = 0;
            for (var i = 0; i < planeCount; i++)
            {
                bits |= (int)reader.Read(1) << i;
            }

            return bits;
        }

        var full = (planeCount * 4) - 5;
        int pattern;
        if (context.EmptyPatternCount <= 0 || context.FullPatternCount < 0)
        {
            pattern = 0;
            if (reader.ReadBoolean())
            {
                pattern = 1;
                var high = (int)reader.Read(planeCount - 1);
                if (high != 0)
                {
                    pattern = (high * 2) + (int)reader.Read(1);
                }
            }

            if (context.FullPatternCount < context.EmptyPatternCount)
            {
                pattern = full - pattern;
            }
        }
        else
        {
            pattern = (int)reader.Read(planeCount);
        }

        context.FullPatternCount = Math.Clamp(context.FullPatternCount + (pattern == full ? -3 : 1), -8, 7);
        context.EmptyPatternCount = Math.Clamp(context.EmptyPatternCount + (pattern == 0 ? -3 : 1), -8, 7);
        return pattern;
    }

    /// <summary>Reads the significant coefficients of a low-pass block.</summary>
    /// <param name="context">The state of the tile.</param>
    /// <param name="reader">The reader.</param>
    /// <param name="levels">Receives the levels, in the order of the scan, or from the first one without a scan.</param>
    /// <param name="scan">The scan, or <see langword="null"/> for the alternating coefficients of subsampled chroma.</param>
    /// <param name="start">The position of the first coefficient, which ends the block at the position 16.</param>
    /// <param name="isChroma">Whether the block is one of a component other than the first.</param>
    /// <returns>The number of coefficients.</returns>
    private static int DecodeLowPassBlock(JpegXrTileContext context, JpegXrBitReader reader, Span<int> levels, JpegXrAdaptiveScan? scan, int start, bool isChroma)
    {
        var codes = context.Codes.AsSpan(JpegXrTileContext.LowPassCodes, 8);
        var runCode = context.Codes[JpegXrTileContext.RunCode];
        var blockCodes = codes.Slice(isChroma ? 3 : 0, 3);
        var position = start;
        var (hasRun, isLarge, next) = DecodeFirstIndex(blockCodes[0], reader);
        var follows = hasRun ? 0 : next & 1;
        var sign = reader.ReadSign();
        var level = isLarge ? DecodeLevel(codes[6 + follows], reader) : 1;
        if (hasRun)
        {
            position += DecodeRun(runCode, reader, 15 - position);
        }

        var count = 1;
        while (true)
        {
            levels[scan is null ? position - start : scan.Next(position)] = (level ^ sign) - sign;
            position++;
            if (next == 0)
                return count;

            if ((next & 1) == 0)
            {
                position += DecodeRun(runCode, reader, 15 - position);
            }

            if (position > 15)
                throw InvalidRun();

            (isLarge, next) = DecodeIndex(blockCodes[1 + follows], reader, position);
            follows &= next;
            sign = reader.ReadSign();
            level = isLarge ? DecodeLevel(codes[6 + follows], reader) : 1;
            count++;
        }
    }

    /// <summary>Adds the prediction of the DC coefficient and of the first row or of the first column of low-pass coefficients (T.832 clause 9.5).</summary>
    private void PredictLowPass()
    {
        ref var left = ref _isLeftmost ? ref _current[0] : ref _current[_column - 1];
        ref var top = ref _previous[_column];
        var dcMode = GetDcMode();
        var lowPassMode = dcMode switch
        {
            1 when _lowPassIndex == top.LowPassIndex => 1,
            0 when _lowPassIndex == left.LowPassIndex => 0,
            _ => 2,
        };
        for (var i = 0; i < _componentCount; i++)
        {
            var levels = GetLevels(i);
            ref var leftPrediction = ref _isLeftmost ? ref _current[0] : ref _current[(i * _columns) + _column - 1];
            ref var topPrediction = ref _previous[(i * _columns) + _column];
            var isSubsampled = i > 0 && _header.IsSubsampled;
            levels[0] += dcMode switch
            {
                0 => leftPrediction.Dc,
                1 => topPrediction.Dc,
                2 => (leftPrediction.Dc + topPrediction.Dc + (isSubsampled ? 1 : 0)) >> 1,
                _ => 0,
            };
            if (!isSubsampled)
            {
                if (lowPassMode == 1)
                {
                    levels[4] += topPrediction.Column0;
                    levels[8] += topPrediction.Column1;
                    levels[12] += topPrediction.Column2;
                }
                else if (lowPassMode == 0)
                {
                    levels[1] += leftPrediction.Row0;
                    levels[2] += leftPrediction.Row1;
                    levels[3] += leftPrediction.Row2;
                }
            }
            else if (_colorFormat == JpegXrInternalColorFormat.Yuv420)
            {
                if (lowPassMode == 1)
                {
                    levels[2] += topPrediction.Column0;
                }
                else if (lowPassMode == 0)
                {
                    levels[1] += leftPrediction.Row0;
                }
            }
            else if (lowPassMode == 1)
            {
                levels[4] += topPrediction.Column2;
                levels[2] += topPrediction.Column1;
                levels[6] += levels[2];
            }
            else if (lowPassMode == 0)
            {
                levels[4] += leftPrediction.Column2;
                levels[1] += leftPrediction.Row0;
                levels[5] += leftPrediction.Row1;
            }
            else if (dcMode == 1)
            {
                levels[6] += levels[2];
            }
        }

        _orientation = GetHighPassMode();
    }

    /// <summary>Gets the prediction of the DC coefficients: 0 from the left, 1 from the top, 2 from both, 3 for none.</summary>
    private int GetDcMode()
    {
        if (_isLeftmost)
            return _isTopmost ? 3 : 1;

        if (_isTopmost)
            return 0;

        var (horizontal, vertical) = GetDifferences(0);
        if (_colorFormat is not (JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Components))
        {
            var scale = _colorFormat switch
            {
                JpegXrInternalColorFormat.Yuv420 => 8,
                JpegXrInternalColorFormat.Yuv422 => 4,
                _ => 2,
            };
            var (horizontal1, vertical1) = GetDifferences(1);
            var (horizontal2, vertical2) = GetDifferences(2);
            horizontal = (horizontal * scale) + horizontal1 + horizontal2;
            vertical = (vertical * scale) + vertical1 + vertical2;
        }

        return GetMode(horizontal, vertical);
    }

    private (int Horizontal, int Vertical) GetDifferences(int component)
    {
        var offset = (component * _columns) + _column;
        var topLeft = _previous[offset - 1].Dc;
        return (JpegXrTransform.Magnitude(topLeft - _current[offset - 1].Dc), JpegXrTransform.Magnitude(topLeft - _previous[offset].Dc));
    }

    private static int GetMode(int horizontal, int vertical) => horizontal * 4 < vertical ? 1 : vertical * 4 < horizontal ? 0 : 2;

    /// <summary>Gets the prediction of the high-pass coefficients: 0 from the left, 1 from the top, 2 for none (T.832 clause 9.6).</summary>
    private int GetHighPassMode()
    {
        var luma = GetLevels(0);
        var horizontal = JpegXrTransform.Magnitude(luma[1]) + JpegXrTransform.Magnitude(luma[2]) + JpegXrTransform.Magnitude(luma[3]);
        var vertical = JpegXrTransform.Magnitude(luma[4]) + JpegXrTransform.Magnitude(luma[8]) + JpegXrTransform.Magnitude(luma[12]);
        if (_colorFormat is not (JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Components))
        {
            for (var i = 1; i < 3; i++)
            {
                var chroma = GetLevels(i);
                horizontal += JpegXrTransform.Magnitude(chroma[1]);
                switch (_colorFormat)
                {
                    case JpegXrInternalColorFormat.Yuv420:
                        vertical += JpegXrTransform.Magnitude(chroma[2]);
                        break;
                    case JpegXrInternalColorFormat.Yuv422:
                        vertical += JpegXrTransform.Magnitude(chroma[2]) + JpegXrTransform.Magnitude(chroma[6]);
                        horizontal += JpegXrTransform.Magnitude(chroma[5]);
                        break;
                    default:
                        vertical += JpegXrTransform.Magnitude(chroma[4]);
                        break;
                }
            }
        }

        return GetMode(horizontal, vertical);
    }

    private void SavePrediction()
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var levels = GetLevels(i);
            ref var prediction = ref _current[(i * _columns) + _column];
            prediction.Dc = levels[0];
            prediction.LowPassIndex = _lowPassIndex;
            prediction.Pattern = _patterns[i];
            prediction.Row0 = levels[1];
            if (i == 0 || !_header.IsSubsampled)
            {
                prediction.Row1 = levels[2];
                prediction.Row2 = levels[3];
                prediction.Column0 = levels[4];
                prediction.Column1 = levels[8];
                prediction.Column2 = levels[12];
            }
            else if (_colorFormat == JpegXrInternalColorFormat.Yuv420)
            {
                prediction.Column0 = levels[2];
            }
            else
            {
                prediction.Row1 = levels[5];
                prediction.Column1 = levels[6];
                prediction.Column2 = levels[4];
            }
        }
    }

    private Span<int> GetMacroblock(PooledBuffer[] coefficients, int component)
    {
        var length = component == 0 ? 256 : _colorFormat switch
        {
            JpegXrInternalColorFormat.Yuv420 => 64,
            JpegXrInternalColorFormat.Yuv422 => 128,
            _ => 256,
        };
        return JpegXrFormat.AsInt32(coefficients[component]).Slice(_column * length, length);
    }

    private void Dequantize(JpegXrQuantizers quantizers, PooledBuffer[] coefficients)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var levels = GetLevels(i);
            var macroblock = GetMacroblock(coefficients, i);
            macroblock[0] = levels[0] * quantizers.GetDc(i);
            if (!_header.HasLowPass)
                continue;

            var quantizer = quantizers.GetLowPass(i, _lowPassIndex);
            var blocks = macroblock.Length switch
            {
                64 => LowPassBlocks420,
                128 => LowPassBlocks422,
                _ => LowPassBlocks,
            };
            for (var j = 1; j < blocks.Length; j++)
            {
                macroblock[blocks[j] * 16] = levels[j] * quantizer;
            }
        }
    }

    private static int DecodeGroupPattern(JpegXrBitReader reader, int count)
    {
        switch (count)
        {
            case 0:
                return 0;
            case 1:
                return 1 << (int)reader.Read(2);
            case 2:
                var value = (int)reader.Read(2);
                return value switch
                {
                    0 => 3,
                    1 => 5,
                    _ => PairPatterns[(value * 2) + (int)reader.Read(1) - 4],
                };
            case 3:
                return 0xF ^ (1 << (int)reader.Read(2));
            default:
                return 0xF;
        }
    }

    /// <summary>Reads the coded block patterns of the high-pass band: one bit per block that has significant coefficients (T.832 clause 8.7.16).</summary>
    private void DecodePatterns(JpegXrTileContext context, JpegXrBitReader reader)
    {
        var hasChroma = _colorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 or JpegXrInternalColorFormat.Yuv444;
        var planeCount = hasChroma ? 1 : _componentCount;
        Span<int> chroma = stackalloc int[2];
        for (var plane = 0; plane < planeCount; plane++)
        {
            var luma = 0;
            chroma.Clear();
            var groups = DecodeGroupPattern(reader, context.GroupPatternCode.Read(reader));
            for (var group = 0; group < 4; group++)
            {
                if ((groups & (1 << group)) == 0)
                    continue;

                var code = context.BlockPatternCode.Read(reader) + 1;
                var chromaPresence = 0;
                if (code >= 6)
                {
                    chromaPresence = reader.ReadBoolean() ? 1 : reader.ReadBoolean() ? 2 : 3;
                    if (code == 9)
                    {
                        code = reader.ReadBoolean() ? 9 : reader.ReadBoolean() ? 10 : 11;
                    }

                    code -= 6;
                }

                luma |= Patterns[PatternOffsets[code] + (int)reader.Read(PatternBits[code])] << (group * 4);
                for (var i = 0; i < 2; i++)
                {
                    if ((chromaPresence & (1 << i)) != 0)
                    {
                        chroma[i] |= DecodeChromaPattern(context, reader, group);
                    }
                }
            }

            _patternDifferences[plane] = luma;
            if (hasChroma)
            {
                _patternDifferences[1] = chroma[0];
                _patternDifferences[2] = chroma[1];
            }
        }
    }

    private int DecodeChromaPattern(JpegXrTileContext context, JpegXrBitReader reader, int group)
    {
        switch (_colorFormat)
        {
            case JpegXrInternalColorFormat.Yuv420:
                return 1 << group;
            case JpegXrInternalColorFormat.Yuv422:
                var pattern = reader.ReadBoolean() ? 1 : reader.ReadBoolean() ? 4 : 5;
                return pattern << ((group & 1) + ((group & 2) * 2));
            default:
                return DecodeGroupPattern(reader, context.Codes[JpegXrTileContext.ChromaPatternCode].Read(reader) + 1) << (group * 4);
        }
    }

    private void PredictPatterns(JpegXrTileContext context)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var offset = (i * _columns) + _column;
            var model = i == 0 ? context.LumaPatternModel : context.ChromaPatternModel;
            var bitCount = i == 0 || !_header.IsSubsampled ? 16 : _colorFormat == JpegXrInternalColorFormat.Yuv420 ? 4 : 8;
            var pattern = _patternDifferences[i];
            if (model.State == 2)
            {
                pattern ^= (1 << bitCount) - 1;
            }
            else if (model.State == 0)
            {
                // The first block is predicted from its neighbor in the next macroblock, and the other ones from it
                if (!_isLeftmost)
                {
                    pattern ^= (_current[offset - 1].Pattern >> (bitCount == 16 ? 5 : 1)) & 1;
                }
                else if (_isTopmost)
                {
                    pattern ^= 1;
                }
                else
                {
                    pattern ^= (_previous[offset].Pattern >> (bitCount == 16 ? 10 : bitCount - 2)) & 1;
                }

                pattern ^= (pattern << 1) & 0x02;
                if (bitCount == 16)
                {
                    pattern ^= (pattern << 3) & 0x10;
                    pattern ^= (pattern << 1) & 0x20;
                    pattern ^= (pattern & 0x33) << 2;
                    pattern ^= (pattern & 0xCC) << 6;
                    pattern ^= (pattern & 0x3300) << 2;
                }
                else
                {
                    pattern ^= (pattern & 0x03) << 2;
                    if (bitCount == 8)
                    {
                        pattern ^= (pattern & 0x0C) << 2;
                        pattern ^= (pattern & 0x30) << 2;
                    }
                }
            }

            _patterns[i] = pattern;
            model.Update(BitOperations.PopCount((uint)pattern & 0xFFFF) * (16 / bitCount));
        }
    }

    private void DecodeHighPass(JpegXrTileContext context, JpegXrQuantizers quantizers, in JpegXrBandReaders readers, PooledBuffer[] coefficients)
    {
        var scan = _orientation == 1 ? context.VerticalHighPassScan : context.HorizontalHighPassScan;
        var model = context.HighPassModel;
        var lumaCount = 0;
        var chromaCount = 0;
        var reader = readers.HighPass;
        for (var i = 0; i < _componentCount; i++)
        {
            var isChroma = i > 0;
            var bits = isChroma ? model.ChromaBits : model.LumaBits;
            var flexbits = _header.HasFlexbits ? Math.Max(0, bits - context.TrimmedBits) : 0;
            var quantizer = quantizers.GetHighPass(i, HighPassIndex);
            var macroblock = GetMacroblock(coefficients, i);
            var blocks = macroblock.Length switch
            {
                64 => PatternBlocks420,
                128 => PatternBlocks422,
                _ => PatternBlocks,
            };
            var pattern = _patterns[i];
            var count = 0;
            foreach (var block in blocks)
            {
                var values = macroblock.Slice(block * 16, 16);
                if ((pattern & 1) != 0)
                {
                    count += DecodeHighPassBlock(context, reader, values, scan, quantizer << bits, isChroma);
                }

                pattern >>= 1;
                if (flexbits > 0)
                {
                    DecodeFlexbits(readers.Flexbits, values, flexbits, quantizer << context.TrimmedBits);
                }
            }

            if (isChroma)
            {
                chromaCount += count;
            }
            else
            {
                lumaCount = count;
            }
        }

        model.Update(_colorFormat, _componentCount, lumaCount, chromaCount);
    }

    private static int DecodeHighPassBlock(JpegXrTileContext context, JpegXrBitReader reader, Span<int> values, JpegXrAdaptiveScan scan, int quantizer, bool isChroma)
    {
        var codes = context.Codes.AsSpan(JpegXrTileContext.HighPassCodes, 8);
        var runCode = context.Codes[JpegXrTileContext.RunCode];
        var blockCodes = codes.Slice(isChroma ? 3 : 0, 3);
        var position = 1;
        var (hasRun, isLarge, next) = DecodeFirstIndex(blockCodes[0], reader);
        var follows = hasRun ? 0 : next & 1;
        var sign = reader.ReadSign();
        var level = isLarge ? DecodeLevel(codes[6 + follows], reader) * quantizer : quantizer;
        if (hasRun)
        {
            position += DecodeRun(runCode, reader, 15 - position);
        }

        var count = 1;
        while (true)
        {
            values[scan.Next(position)] = (level ^ sign) - sign;
            position++;
            if (next == 0)
                return count;

            if ((next & 1) == 0)
            {
                position += DecodeRun(runCode, reader, 15 - position);
            }

            if (position > 15)
                throw InvalidRun();

            (isLarge, next) = DecodeIndex(blockCodes[1 + follows], reader, position);
            follows &= next;
            sign = reader.ReadSign();
            level = isLarge ? DecodeLevel(codes[6 + follows], reader) * quantizer : quantizer;
            count++;
        }
    }

    private static void DecodeFlexbits(JpegXrBitReader reader, Span<int> values, int bits, int quantizer)
    {
        var order = JpegXrTileContext.BlockOrder;
        for (var i = 1; i < order.Length; i++)
        {
            ref var value = ref values[order[i]];
            value += value switch
            {
                > 0 => (int)reader.Read(bits) * quantizer,
                < 0 => -(int)reader.Read(bits) * quantizer,
                _ => reader.ReadSigned(bits) * quantizer,
            };
        }
    }

    /// <summary>Adds the prediction of the first row or of the first column of high-pass coefficients of each block, inside the macroblock (T.832 clause 9.7).</summary>
    private void PredictHighPass(PooledBuffer[] coefficients)
    {
        if (_orientation == 2)
            return;

        for (var i = 0; i < _componentCount; i++)
        {
            var macroblock = GetMacroblock(coefficients, i);
            var blockRows = macroblock.Length == 64 ? 2 : 4;
            var fromTop = _orientation == 1;
            var distance = fromTop ? 16 : blockRows * 16;
            for (var offset = distance; offset < macroblock.Length; offset += 16)
            {
                // The first block of a column has no block above it
                if (fromTop && offset % (blockRows * 16) == 0)
                    continue;

                var source = macroblock.Slice(offset - distance, 16);
                var destination = macroblock.Slice(offset, 16);
                if (fromTop)
                {
                    destination[2] += source[2];
                    destination[9] += source[9];
                    destination[10] += source[10];
                }
                else
                {
                    destination[1] += source[1];
                    destination[5] += source[5];
                    destination[6] += source[6];
                }
            }
        }
    }

    /// <summary>What the next macroblocks need of a component of a macroblock.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Prediction
    {
        public int Dc;
        public int LowPassIndex;
        public int Pattern;
        public int Row0;
        public int Row1;
        public int Row2;
        public int Column0;
        public int Column1;
        public int Column2;
    }
}
