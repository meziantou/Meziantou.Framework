using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The entropy coding of the macroblocks of an image plane, in the order of <see cref="JpegXrMacroblockDecoder"/>: the
/// quantization, the prediction of the coefficients and of the coded block patterns, and the writing of the four bands in
/// spatial order.
/// </summary>
/// <remarks>
/// Ported from <c>image/encode/segenc.c</c> and <c>image/encode/strPredQuantEnc.c</c> of jxrlib (BSD 2-Clause, see
/// THIRD-PARTY-NOTICES.md). Every macroblock uses the quantizers of the plane header.
/// </remarks>
internal sealed class JpegXrMacroblockEncoder
{
    private readonly JpegXrPlaneHeader _header;
    private readonly JpegXrInternalColorFormat _colorFormat;
    private readonly int _componentCount;
    private readonly bool _hasChroma;
    private readonly JpegXrPredictor _predictor;
    private readonly int[] _levels = new int[16 * 16];
    private readonly int[] _patterns = new int[16];
    private readonly int[] _patternDifferences = new int[16];
    private int _column;

    /// <summary>Creates an encoder; the caller charges <see cref="JpegXrPredictor.GetStateLength"/> bytes before.</summary>
    public JpegXrMacroblockEncoder(JpegXrPlaneHeader header, int macroblockColumns)
    {
        _header = header;
        _colorFormat = header.ColorFormat;
        _componentCount = header.ComponentCount;
        _hasChroma = _colorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 or JpegXrInternalColorFormat.Yuv444;
        _predictor = new JpegXrPredictor(header.ColorFormat, header.ComponentCount, macroblockColumns);
    }

    /// <summary>Ends a row of macroblocks.</summary>
    public void EndRow() => _predictor.EndRow();

    /// <summary>Encodes a macroblock.</summary>
    /// <param name="context">The state of the tile.</param>
    /// <param name="writer">The writer of the tile.</param>
    /// <param name="column">The column of the macroblock in the image.</param>
    /// <param name="tileStart">The first column of the tile.</param>
    /// <param name="tileEnd">The column after the last one of the tile.</param>
    /// <param name="isTopmost">Whether the macroblock is in the first row of the tile.</param>
    /// <param name="components">The coefficients of each component of the row of macroblocks; the ones of the macroblock are modified.</param>
    public void Encode(JpegXrTileContext context, JpegXrBitstreamWriter writer, int column, int tileStart, int tileEnd, bool isTopmost, JpegXrPlaneTransformer[] components)
    {
        _column = column;
        _predictor.MoveTo(column, isLeftmost: column == tileStart, isTopmost);
        var startsScan = ((column - tileStart) & 15) == 0;
        var adapts = startsScan || column + 1 == tileEnd;
        Quantize(components);
        var orientation = _predictor.GetHighPassMode(_levels);
        var dcMode = _predictor.GetDcMode();
        var lowPassMode = _predictor.GetLowPassMode(dcMode, lowPassIndex: 0);
        _predictor.Save(_levels, lowPassIndex: 0);
        PredictLowPass(dcMode, lowPassMode);
        WriteDc(context, writer);
        if (startsScan)
        {
            context.LowPassScan.ResetTotals();
            context.HorizontalHighPassScan.ResetTotals();
            context.VerticalHighPassScan.ResetTotals();
        }

        WriteLowPass(context, writer);
        if (adapts)
        {
            context.AdaptLowPass();
        }

        PredictHighPass(components, orientation);
        FindPatterns(context, components);
        _predictor.GetPatternDifferences(context, _patterns, _patternDifferences);
        _predictor.SavePatterns(_patterns);
        WritePatterns(context, writer);
        WriteHighPass(context, writer, components, orientation);
        if (adapts)
        {
            context.AdaptHighPass();
        }
    }

    private Span<int> GetLevels(int component) => _levels.AsSpan(component * 16, 16);

    private Span<int> GetMacroblock(JpegXrPlaneTransformer[] components, int component)
    {
        var length = component == 0 ? 256 : _colorFormat switch
        {
            JpegXrInternalColorFormat.Yuv420 => 64,
            JpegXrInternalColorFormat.Yuv422 => 128,
            _ => 256,
        };
        return components[component].Coefficients.Slice(_column * length, length);
    }

    private static int Divide(int value, int quantizer, int offset)
    {
        var sign = value >> 31;
        return ((((value ^ sign) - sign + offset) / quantizer) ^ sign) - sign;
    }

    /// <summary>Divides the coefficients by their quantizers. The high-pass ones are rounded down a little more often, which costs fewer bits than it loses.</summary>
    private void Quantize(JpegXrPlaneTransformer[] components)
    {
        var quantizers = _header.Quantizers;
        for (var i = 0; i < _componentCount; i++)
        {
            var levels = GetLevels(i);
            var macroblock = GetMacroblock(components, i);
            var blocks = macroblock.Length switch
            {
                64 => JpegXrMacroblockDecoder.LowPassBlocks420,
                128 => JpegXrMacroblockDecoder.LowPassBlocks422,
                _ => JpegXrMacroblockDecoder.LowPassBlocks,
            };
            var dc = quantizers.GetDc(i);
            var lowPass = quantizers.GetLowPass(i, 0);
            levels[0] = Divide(macroblock[0], dc, dc >> 1);
            for (var j = 1; j < blocks.Length; j++)
            {
                levels[j] = Divide(macroblock[blocks[j] * 16], lowPass, GetOffset(lowPass));
            }

            var highPass = quantizers.GetHighPass(i, 0);
            if (highPass == 1)
                continue;

            var offset = GetOffset(highPass);
            for (var j = 0; j < macroblock.Length; j++)
            {
                if ((j & 15) != 0)
                {
                    macroblock[j] = Divide(macroblock[j], highPass, offset);
                }
            }
        }

        static int GetOffset(int quantizer) => quantizer == 1 ? 0 : ((quantizer * 3) + 1) >> 3;
    }

    /// <summary>Subtracts the prediction of the DC coefficient and of the first row or of the first column of low-pass coefficients.</summary>
    private void PredictLowPass(int dcMode, int lowPassMode)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var levels = GetLevels(i);
            ref readonly var left = ref _predictor.GetLeft(i);
            ref readonly var top = ref _predictor.GetTop(i);
            var isSubsampled = i > 0 && _header.IsSubsampled;
            levels[0] -= dcMode switch
            {
                0 => left.Dc,
                1 => top.Dc,
                2 => (left.Dc + top.Dc + (isSubsampled ? 1 : 0)) >> 1,
                _ => 0,
            };
            if (!isSubsampled)
            {
                if (lowPassMode == 1)
                {
                    levels[4] -= top.Column0;
                    levels[8] -= top.Column1;
                    levels[12] -= top.Column2;
                }
                else if (lowPassMode == 0)
                {
                    levels[1] -= left.Row0;
                    levels[2] -= left.Row1;
                    levels[3] -= left.Row2;
                }
            }
            else if (_colorFormat == JpegXrInternalColorFormat.Yuv420)
            {
                if (lowPassMode == 1)
                {
                    levels[2] -= top.Column0;
                }
                else if (lowPassMode == 0)
                {
                    levels[1] -= left.Row0;
                }
            }
            else if (lowPassMode == 1)
            {
                // The decoder predicts the coefficient 6 from the coefficient 2, once it has it
                levels[6] -= levels[2];
                levels[2] -= top.Column1;
                levels[4] -= top.Column2;
            }
            else if (lowPassMode == 0)
            {
                levels[4] -= left.Column2;
                levels[1] -= left.Row0;
                levels[5] -= left.Row1;
            }
            else if (dcMode == 1)
            {
                levels[6] -= levels[2];
            }
        }
    }

    private void WriteDc(JpegXrTileContext context, JpegXrBitstreamWriter writer)
    {
        var model = context.DcModel;
        var lumaCount = 0;
        var chromaCount = 0;
        if (!_hasChroma)
        {
            for (var i = 0; i < _componentCount; i++)
            {
                var level = GetLevels(i)[0];
                var bits = i == 0 ? model.LumaBits : model.ChromaBits;
                writer.Write(IsPresent(level, bits));
                WriteDcLevel(context.Codes[JpegXrTileContext.LumaDcLevelCode], writer, level, bits, ref (i == 0 ? ref lumaCount : ref chromaCount));
            }
        }
        else
        {
            var (luma, chroma1, chroma2) = (GetLevels(0)[0], GetLevels(1)[0], GetLevels(2)[0]);
            var presence = (IsPresent(luma, model.LumaBits) ? 4 : 0) | (IsPresent(chroma1, model.ChromaBits) ? 2 : 0) | (IsPresent(chroma2, model.ChromaBits) ? 1 : 0);
            writer.Write(context.Codes[JpegXrTileContext.DcPresenceCode], presence);
            WriteDcLevel(context.Codes[JpegXrTileContext.LumaDcLevelCode], writer, luma, model.LumaBits, ref lumaCount);
            WriteDcLevel(context.Codes[JpegXrTileContext.ChromaDcLevelCode], writer, chroma1, model.ChromaBits, ref chromaCount);
            WriteDcLevel(context.Codes[JpegXrTileContext.ChromaDcLevelCode], writer, chroma2, model.ChromaBits, ref chromaCount);
        }

        model.Update(_colorFormat, _componentCount, lumaCount, chromaCount);

        static bool IsPresent(int level, int bits) => JpegXrTransform.Magnitude(level) >> bits != 0;
    }

    private static void WriteDcLevel(JpegXrAdaptiveVlc code, JpegXrBitstreamWriter writer, int level, int bits, ref int count)
    {
        var magnitude = JpegXrTransform.Magnitude(level);
        if (magnitude >> bits != 0)
        {
            WriteLevel(code, writer, (magnitude >> bits) + 1);
            count++;
        }

        writer.Write((uint)(magnitude & ((1 << bits) - 1)), bits);
        if (level != 0)
        {
            writer.Write(level < 0);
        }
    }

    /// <summary>Writes an absolute level, at least 2.</summary>
    private static void WriteLevel(JpegXrAdaptiveVlc code, JpegXrBitstreamWriter writer, int level)
    {
        var bases = JpegXrMacroblockDecoder.LevelBases;
        var rest = level - 2;
        if (rest < 16)
        {
            var index = bases.Length - 1;
            while (level < bases[index])
            {
                index--;
            }

            writer.Write(code, index);
            writer.Write((uint)(level - bases[index]), JpegXrMacroblockDecoder.LevelBits[index]);
            return;
        }

        writer.Write(code, 6);
        var bits = BitOperations.Log2((uint)rest);
        if (bits > 29)
            throw new InvalidOperationException("A coefficient of the JPEG XR image is too large.");

        writer.Write((uint)Math.Min(bits - 4, 15), 4);
        if (bits >= 19)
        {
            writer.Write((uint)Math.Min(bits - 19, 3), 2);
            if (bits >= 22)
            {
                writer.Write((uint)(bits - 22), 3);
            }
        }

        writer.Write((uint)(rest - (1 << bits)), bits);
    }

    private static void WriteRun(JpegXrAdaptiveVlc code, JpegXrBitstreamWriter writer, int run, int max)
    {
        if (max < 5)
        {
            // Zeros, then a one unless the run is the longest one
            writer.Write(run < max ? 1u : 0u, run < max ? run : run - 1);
            return;
        }

        var bases = JpegXrMacroblockDecoder.RunBases.Slice(JpegXrMacroblockDecoder.RunGroups[max - 5], 5);
        var index = bases.Length - 1;
        while (run < bases[index])
        {
            index--;
        }

        writer.WriteWithoutCount(code, index);
        writer.Write((uint)(run - bases[index]), JpegXrMacroblockDecoder.RunBits[JpegXrMacroblockDecoder.RunGroups[max - 5] + index]);
    }

    private static void WriteIndex(JpegXrAdaptiveVlc code, JpegXrBitstreamWriter writer, int position, bool isLarge, int next)
    {
        var index = (next << 1) | (isLarge ? 1 : 0);
        if (position < 14)
        {
            writer.Write(code, index);
        }
        else if (position == 14)
        {
            // No run can follow: the codes are 0, 10 for a coefficient that follows, 110 and 111 for a large level
            var (bits, length) = index switch
            {
                0 => (0u, 1),
                2 => (2u, 2),
                1 => (6u, 3),
                _ => (7u, 3),
            };
            writer.Write(bits, length);
        }
        else
        {
            writer.Write((uint)index, 1);
        }
    }

    /// <summary>Writes the coefficients of a block that are not zero, with the runs of zeros before them.</summary>
    /// <param name="runCode">The code of the runs.</param>
    /// <param name="codes">The codes of the band.</param>
    /// <param name="writer">The writer.</param>
    /// <param name="values">The signed levels, in the order of the scan.</param>
    /// <param name="runs">The number of zeros before each level.</param>
    /// <param name="start">The position of the first coefficient.</param>
    /// <param name="isChroma">Whether the block is one of a component other than the first.</param>
    private static void WriteBlock(JpegXrAdaptiveVlc runCode, ReadOnlySpan<JpegXrAdaptiveVlc> codes, JpegXrBitstreamWriter writer, ReadOnlySpan<int> values, ReadOnlySpan<int> runs, int start, bool isChroma)
    {
        var blockCodes = codes.Slice(isChroma ? 3 : 0, 3);
        var position = start;
        var follows = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var level = JpegXrTransform.Magnitude(values[i]);
            var isLarge = level > 1;
            var hasRun = runs[i] > 0;
            var next = i + 1 == values.Length ? 0 : runs[i + 1] == 0 ? 1 : 2;
            if (i == 0)
            {
                // The length of the first run comes after the level
                writer.Write(blockCodes[0], (next << 2) | (isLarge ? 2 : 0) | (hasRun ? 0 : 1));
                follows = hasRun ? 0 : next & 1;
            }
            else
            {
                if (hasRun)
                {
                    WriteRun(runCode, writer, runs[i], 15 - position);
                    position += runs[i];
                }

                WriteIndex(blockCodes[1 + follows], writer, position, isLarge, next);
                follows &= next;
            }

            writer.Write(values[i] < 0);
            if (isLarge)
            {
                WriteLevel(codes[6 + follows], writer, level);
            }

            if (i == 0 && hasRun)
            {
                WriteRun(runCode, writer, runs[0], 15 - position);
                position += runs[0];
            }

            position++;
        }
    }

    private void WriteLowPass(JpegXrTileContext context, JpegXrBitstreamWriter writer)
    {
        var isSubsampled = _header.IsSubsampled;
        var planeCount = isSubsampled ? 2 : _componentCount;
        var model = context.LowPassModel;
        Span<int> chroma = stackalloc int[14];
        chroma = chroma[..(_colorFormat == JpegXrInternalColorFormat.Yuv420 ? 6 : 14)];
        if (isSubsampled)
        {
            // The coefficients of the two chroma components alternate
            ReadOnlySpan<byte> order = chroma.Length == 6 ? [1, 2, 3] : [4, 1, 2, 3, 5, 6, 7];
            for (var i = 0; i < chroma.Length; i++)
            {
                chroma[i] = GetLevels(1 + (i & 1))[order[i >> 1]];
            }
        }

        var pattern = 0;
        for (var plane = 0; plane < planeCount; plane++)
        {
            var bits = plane == 0 ? model.LumaBits : model.ChromaBits;
            if (HasLevels(isSubsampled && plane > 0 ? chroma : GetLevels(plane)[1..], bits))
            {
                pattern |= 1 << plane;
            }
        }

        WriteLowPassPattern(context, writer, pattern, planeCount);
        var runCode = context.Codes[JpegXrTileContext.RunCode];
        var codes = context.Codes.AsSpan(JpegXrTileContext.LowPassCodes, 8);
        var lumaCount = 0;
        var chromaCount = 0;
        Span<int> values = stackalloc int[16];
        Span<int> runs = stackalloc int[16];
        for (var plane = 0; plane < planeCount; plane++)
        {
            var isAlternating = isSubsampled && plane > 0;
            var levels = GetLevels(plane);
            var bits = plane == 0 ? model.LumaBits : model.ChromaBits;
            if ((pattern & (1 << plane)) != 0)
            {
                var start = isAlternating ? 16 - chroma.Length : 1;
                var count = 0;
                var run = 0;
                for (var position = start; position < 16; position++)
                {
                    var level = isAlternating ? chroma[position - start] : levels[context.LowPassScan.Get(position)];
                    var magnitude = JpegXrTransform.Magnitude(level) >> bits;
                    if (magnitude == 0)
                    {
                        run++;
                        continue;
                    }

                    if (!isAlternating)
                    {
                        _ = context.LowPassScan.Next(position);
                    }

                    values[count] = level < 0 ? -magnitude : magnitude;
                    runs[count] = run;
                    run = 0;
                    count++;
                }

                WriteBlock(runCode, codes, writer, values[..count], runs[..count], start, isChroma: plane > 0);
                if (plane == 0)
                {
                    lumaCount += count;
                }
                else
                {
                    chromaCount += count;
                }
            }

            if (bits == 0)
                continue;

            if (isAlternating)
            {
                for (var i = 1; i <= chroma.Length / 2; i++)
                {
                    Refine(writer, GetLevels(1)[i], bits);
                    Refine(writer, GetLevels(2)[i], bits);
                }

                continue;
            }

            for (var i = 1; i < 16; i++)
            {
                Refine(writer, levels[i], bits);
            }
        }

        model.Update(_colorFormat, _componentCount, lumaCount, chromaCount);
    }

    private static bool HasLevels(ReadOnlySpan<int> levels, int bits)
    {
        foreach (var level in levels)
        {
            if (JpegXrTransform.Magnitude(level) >> bits != 0)
                return true;
        }

        return false;
    }

    /// <summary>Writes the low-order bits of a level, then its sign when nothing else gives it.</summary>
    private static void Refine(JpegXrBitstreamWriter writer, int level, int bits)
    {
        var magnitude = JpegXrTransform.Magnitude(level);
        writer.Write((uint)(magnitude & ((1 << bits) - 1)), bits);
        if (magnitude != 0 && magnitude >> bits == 0)
        {
            writer.Write(level < 0);
        }
    }

    private void WriteLowPassPattern(JpegXrTileContext context, JpegXrBitstreamWriter writer, int pattern, int planeCount)
    {
        if (!_hasChroma)
        {
            for (var i = 0; i < planeCount; i++)
            {
                writer.Write((uint)(pattern >> i) & 1, 1);
            }

            return;
        }

        var full = (planeCount * 4) - 5;
        if (context.EmptyPatternCount <= 0 || context.FullPatternCount < 0)
        {
            var value = context.FullPatternCount < context.EmptyPatternCount ? full - pattern : pattern;
            writer.Write(value != 0);
            if (value != 0)
            {
                writer.Write((uint)value >> 1, planeCount - 1);
                if (value > 1)
                {
                    writer.Write((uint)value & 1, 1);
                }
            }
        }
        else
        {
            writer.Write((uint)pattern, planeCount);
        }

        context.FullPatternCount = Math.Clamp(context.FullPatternCount + (pattern == full ? -3 : 1), -8, 7);
        context.EmptyPatternCount = Math.Clamp(context.EmptyPatternCount + (pattern == 0 ? -3 : 1), -8, 7);
    }

    /// <summary>Subtracts the prediction of the first row or of the first column of high-pass coefficients of each block, from the last block to the first one.</summary>
    private void PredictHighPass(JpegXrPlaneTransformer[] components, int orientation)
    {
        if (orientation == 2)
            return;

        var fromTop = orientation == 1;
        for (var i = 0; i < _componentCount; i++)
        {
            var macroblock = GetMacroblock(components, i);
            var blockRows = macroblock.Length == 64 ? 2 : 4;
            var distance = fromTop ? 16 : blockRows * 16;
            for (var offset = macroblock.Length - 16; offset >= distance; offset -= 16)
            {
                // The first block of a column has no block above it
                if (fromTop && offset % (blockRows * 16) == 0)
                    continue;

                var source = macroblock.Slice(offset - distance, 16);
                var destination = macroblock.Slice(offset, 16);
                if (fromTop)
                {
                    destination[2] -= source[2];
                    destination[9] -= source[9];
                    destination[10] -= source[10];
                }
                else
                {
                    destination[1] -= source[1];
                    destination[5] -= source[5];
                    destination[6] -= source[6];
                }
            }
        }
    }

    private static ReadOnlySpan<byte> GetBlocks(int length) => length switch
    {
        64 => JpegXrMacroblockDecoder.PatternBlocks420,
        128 => JpegXrMacroblockDecoder.PatternBlocks422,
        _ => JpegXrMacroblockDecoder.PatternBlocks,
    };

    /// <summary>Finds the blocks that have coefficients above the bits that are stored without entropy coding.</summary>
    private void FindPatterns(JpegXrTileContext context, JpegXrPlaneTransformer[] components)
    {
        var model = context.HighPassModel;
        for (var i = 0; i < _componentCount; i++)
        {
            var macroblock = GetMacroblock(components, i);
            var blocks = GetBlocks(macroblock.Length);
            var bits = i == 0 ? model.LumaBits : model.ChromaBits;
            var pattern = 0;
            for (var j = 0; j < blocks.Length; j++)
            {
                if (HasLevels(macroblock.Slice((blocks[j] * 16) + 1, 15), bits))
                {
                    pattern |= 1 << j;
                }
            }

            _patterns[i] = pattern;
        }
    }

    /// <summary>Writes the details of a pattern of 4 bits, once the number of its bits is written.</summary>
    private static void WriteGroupPattern(JpegXrBitstreamWriter writer, int pattern)
    {
        switch (BitOperations.PopCount((uint)pattern))
        {
            case 1:
                writer.Write((uint)BitOperations.TrailingZeroCount(pattern), 2);
                break;
            case 2:
                // 3 and 5 on 2 bits, the other pairs on 3 bits
                if (pattern is 3 or 5)
                {
                    writer.Write((uint)(pattern >> 2), 2);
                }
                else
                {
                    writer.Write((uint)(4 + JpegXrMacroblockDecoder.PairPatterns.IndexOf((byte)pattern)), 3);
                }

                break;
            case 3:
                writer.Write((uint)BitOperations.TrailingZeroCount(~pattern), 2);
                break;
        }
    }

    private int GetChromaPattern(int difference, int group) => _colorFormat switch
    {
        JpegXrInternalColorFormat.Yuv420 => (difference >> group) & 1,
        JpegXrInternalColorFormat.Yuv422 => (difference >> ((group & 1) + ((group & 2) * 2))) & 5,
        _ => (difference >> (group * 4)) & 0xF,
    };

    private void WritePatterns(JpegXrTileContext context, JpegXrBitstreamWriter writer)
    {
        var planeCount = _hasChroma ? 1 : _componentCount;
        for (var plane = 0; plane < planeCount; plane++)
        {
            var luma = _patternDifferences[plane];
            var groups = 0;
            for (var group = 0; group < 4; group++)
            {
                if (((luma >> (group * 4)) & 0xF) != 0 || (_hasChroma && (GetChromaPattern(_patternDifferences[1], group) | GetChromaPattern(_patternDifferences[2], group)) != 0))
                {
                    groups |= 1 << group;
                }
            }

            writer.Write(context.GroupPatternCode, BitOperations.PopCount((uint)groups));
            WriteGroupPattern(writer, groups);
            for (var group = 0; group < 4; group++)
            {
                if ((groups & (1 << group)) != 0)
                {
                    WriteBlockPattern(context, writer, (luma >> (group * 4)) & 0xF, group);
                }
            }
        }
    }

    private void WriteBlockPattern(JpegXrTileContext context, JpegXrBitstreamWriter writer, int luma, int group)
    {
        // The patterns are sorted by class, whose index the code gives
        var index = JpegXrMacroblockDecoder.Patterns.IndexOf((byte)luma);
        var patternClass = luma switch
        {
            0 => 0,
            15 => 5,
            3 or 12 => 2,
            _ => BitOperations.PopCount((uint)luma) switch
            {
                1 => 1,
                2 => 3,
                _ => 4,
            },
        };
        var chroma1 = _hasChroma ? GetChromaPattern(_patternDifferences[1], group) : 0;
        var chroma2 = _hasChroma ? GetChromaPattern(_patternDifferences[2], group) : 0;
        if ((chroma1 | chroma2) == 0)
        {
            writer.Write(context.BlockPatternCode, patternClass - 1);
        }
        else
        {
            writer.Write(context.BlockPatternCode, Math.Min(patternClass, 3) + 5);
            WriteChoice(writer, chroma2 == 0 ? 0 : chroma1 == 0 ? 1 : 2);
            if (patternClass >= 3)
            {
                WriteChoice(writer, patternClass - 3);
            }
        }

        writer.Write((uint)(index - JpegXrMacroblockDecoder.PatternOffsets[patternClass]), JpegXrMacroblockDecoder.PatternBits[patternClass]);
        foreach (var chroma in (ReadOnlySpan<int>)[chroma1, chroma2])
        {
            if (chroma == 0 || _colorFormat == JpegXrInternalColorFormat.Yuv420)
                continue;

            if (_colorFormat == JpegXrInternalColorFormat.Yuv422)
            {
                WriteChoice(writer, chroma switch
                {
                    1 => 0,
                    4 => 1,
                    _ => 2,
                });
                continue;
            }

            writer.Write(context.Codes[JpegXrTileContext.ChromaPatternCode], BitOperations.PopCount((uint)chroma) - 1);
            WriteGroupPattern(writer, chroma);
        }
    }

    /// <summary>Writes one of three values: 1, 01 or 00.</summary>
    private static void WriteChoice(JpegXrBitstreamWriter writer, int value) => writer.Write(value < 2 ? 1u : 0u, value == 0 ? 1 : 2);

    private void WriteHighPass(JpegXrTileContext context, JpegXrBitstreamWriter writer, JpegXrPlaneTransformer[] components, int orientation)
    {
        var scan = orientation == 1 ? context.VerticalHighPassScan : context.HorizontalHighPassScan;
        var runCode = context.Codes[JpegXrTileContext.RunCode];
        var codes = context.Codes.AsSpan(JpegXrTileContext.HighPassCodes, 8);
        var model = context.HighPassModel;
        var lumaCount = 0;
        var chromaCount = 0;
        Span<int> values = stackalloc int[16];
        Span<int> runs = stackalloc int[16];
        for (var i = 0; i < _componentCount; i++)
        {
            var bits = i == 0 ? model.LumaBits : model.ChromaBits;
            var macroblock = GetMacroblock(components, i);
            var pattern = _patterns[i];
            var total = 0;
            foreach (var index in GetBlocks(macroblock.Length))
            {
                var block = macroblock.Slice(index * 16, 16);
                if ((pattern & 1) != 0)
                {
                    var count = 0;
                    var run = 0;
                    for (var position = 1; position < 16; position++)
                    {
                        var level = block[scan.Get(position)];
                        var magnitude = JpegXrTransform.Magnitude(level) >> bits;
                        if (magnitude == 0)
                        {
                            run++;
                            continue;
                        }

                        _ = scan.Next(position);
                        values[count] = level < 0 ? -magnitude : magnitude;
                        runs[count] = run;
                        run = 0;
                        count++;
                    }

                    WriteBlock(runCode, codes, writer, values[..count], runs[..count], 1, isChroma: i > 0);
                    total += count;
                }

                pattern >>= 1;
                if (bits > 0)
                {
                    var order = JpegXrTileContext.BlockOrder;
                    for (var j = 1; j < order.Length; j++)
                    {
                        Refine(writer, block[order[j]], bits);
                    }
                }
            }

            if (i == 0)
            {
                lumaCount = total;
            }
            else
            {
                chromaCount += total;
            }
        }

        model.Update(_colorFormat, _componentCount, lumaCount, chromaCount);
    }
}
