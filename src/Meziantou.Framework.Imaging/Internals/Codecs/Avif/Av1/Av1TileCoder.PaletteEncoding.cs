using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>
/// The palettes of the encoder: the write walk of the palette syntax (AV1 specification, sections 5.11.46 and 5.11.49),
/// the palette that predicts a block exactly when the block has few colors, and the palette of a block record.
/// </content>
/// <remarks>
/// The colors of the palettes of the block being coded and the color of each of its samples are where the decoder has
/// them: in the scratch of the tile (<see cref="Av1TileScratch.GetPaletteColors"/> and
/// <see cref="Av1TileScratch.GetColorMap"/>).
/// </remarks>
internal ref partial struct Av1TileCoder
{
    // The parts of the palette syntax of a block: the luma plane, and both chroma planes
    private const int LumaPalette = 1;
    private const int ChromaPalette = 2;

    // has_palette_y and the palette of the luma plane (section 5.11.46 "Palette mode info syntax")
    private void WritePaletteModeInfoY()
    {
        if (_yMode is not Av1Constants.DcPred)
        {
            Debug.Assert(_paletteSizeY is 0);
            return;
        }

        var bsizeCtx = Av1Tables.MiWidthLog2[_miSize] + Av1Tables.MiHeightLog2[_miSize] - 2;
        WriteSymbol(Av1CdfLayout.PaletteYMode + (((bsizeCtx * Av1Constants.PaletteYModeContexts) + GetPaletteYModeContext()) * Av1CdfLayout.PaletteYModeSize), Av1CdfLayout.PaletteYModeSize, _paletteSizeY > 0 ? 1 : 0);
        if (_paletteSizeY is 0)
            return;

        WriteSymbol(Av1CdfLayout.PaletteYSize + (bsizeCtx * Av1CdfLayout.PaletteYSizeSize), Av1CdfLayout.PaletteYSizeSize, _paletteSizeY - 2);
        WritePaletteColors(plane: 0, _scratch.GetPaletteColors(0)[.._paletteSizeY]);
    }

    // has_palette_uv and the palette of the chroma planes (section 5.11.46 "Palette mode info syntax")
    private void WritePaletteModeInfoUv()
    {
        if (!_hasChroma || _uvMode is not Av1Constants.DcPred)
        {
            Debug.Assert(_paletteSizeUv is 0);
            return;
        }

        var bsizeCtx = Av1Tables.MiWidthLog2[_miSize] + Av1Tables.MiHeightLog2[_miSize] - 2;
        var ctx = _paletteSizeY > 0 ? 1 : 0;
        WriteSymbol(Av1CdfLayout.PaletteUvMode + (ctx * Av1CdfLayout.PaletteUvModeSize), Av1CdfLayout.PaletteUvModeSize, _paletteSizeUv > 0 ? 1 : 0);
        if (_paletteSizeUv is 0)
            return;

        WriteSymbol(Av1CdfLayout.PaletteUvSize + (bsizeCtx * Av1CdfLayout.PaletteUvSizeSize), Av1CdfLayout.PaletteUvSizeSize, _paletteSizeUv - 2);
        WritePaletteColors(plane: 1, _scratch.GetPaletteColors(1)[.._paletteSizeUv]);
        WritePaletteColorsV(_scratch.GetPaletteColors(2)[.._paletteSizeUv]);
    }

    // The colors of the palette of the luma plane or of the U plane, in increasing order: a flag for each color of the
    // cache (the palettes of the blocks above and to the left) until the palette is full, then the other colors as
    // differences. A color of the luma plane differs from the previous one; two colors of the U plane may be the same
    private void WritePaletteColors(int plane, scoped ReadOnlySpan<ushort> colors)
    {
        var minDelta = plane is 0 ? 1 : 0;
        Span<ushort> cache = stackalloc ushort[2 * Av1Constants.PaletteColors];
        var cacheN = GetPaletteCache(plane, cache);
        Span<bool> cached = stackalloc bool[Av1Constants.PaletteColors];
        var idx = 0;
        for (var i = 0; i < cacheN && idx < colors.Length; i++)
        {
            var found = -1;
            for (var j = 0; j < colors.Length; j++)
            {
                if (!cached[j] && colors[j] == cache[i])
                {
                    found = j;
                    break;
                }
            }

            WriteLiteral(found >= 0 ? 1 : 0, 1);
            if (found >= 0)
            {
                cached[found] = true;
                idx++;
            }
        }

        if (idx == colors.Length)
            return;

        // The number of bits of the largest difference: palette_num_extra_bits codes it from BitDepth - 3
        var bits = 0;
        var previous = -1;
        for (var j = 0; j < colors.Length; j++)
        {
            if (cached[j])
                continue;

            if (previous >= 0)
                bits = Math.Max(bits, GetBitLength(colors[j] - previous - minDelta));

            previous = colors[j];
        }

        var paletteBits = Math.Max(_bitDepth - 3, bits);
        previous = -1;
        for (var j = 0; j < colors.Length; j++)
        {
            if (cached[j])
                continue;

            if (previous < 0)
            {
                WriteLiteral(colors[j], _bitDepth);
                idx++;
                if (idx < colors.Length)
                    WriteLiteral(paletteBits - (_bitDepth - 3), 2);
            }
            else
            {
                // The differences that follow have as many bits as the values that are left need
                WriteLiteral(colors[j] - previous - minDelta, paletteBits);
                var range = (1 << _bitDepth) - colors[j] - minDelta;
                paletteBits = Math.Min(paletteBits, CeilLog2(range));
            }

            previous = colors[j];
        }
    }

    // The colors of the V plane, in the order of the colors of the U plane: as signed differences modulo the number of
    // values of a sample (delta_encode_palette_colors_v), or as they are, whichever takes fewer bits
    private void WritePaletteColorsV(scoped ReadOnlySpan<ushort> colors)
    {
        var maxVal = 1 << _bitDepth;
        Span<int> deltas = stackalloc int[Av1Constants.PaletteColors];
        var bits = 0;
        for (var i = 1; i < colors.Length; i++)
        {
            var delta = colors[i] - colors[i - 1];
            if (delta > maxVal / 2)
            {
                delta -= maxVal;
            }
            else if (delta < -(maxVal / 2))
            {
                delta += maxVal;
            }

            deltas[i] = delta;
            bits = Math.Max(bits, GetBitLength(Math.Abs(delta)));
        }

        // palette_num_extra_bits_v codes the number of bits of a difference from BitDepth - 4
        var paletteBits = Math.Max(_bitDepth - 4, bits);
        var deltaLength = 2 + _bitDepth;
        for (var i = 1; i < colors.Length; i++)
        {
            deltaLength += paletteBits + (deltas[i] is not 0 ? 1 : 0);
        }

        var usesDeltas = paletteBits <= _bitDepth - 1 && deltaLength < colors.Length * _bitDepth;
        WriteLiteral(usesDeltas ? 1 : 0, 1);
        if (!usesDeltas)
        {
            foreach (var color in colors)
            {
                WriteLiteral(color, _bitDepth);
            }

            return;
        }

        WriteLiteral(paletteBits - (_bitDepth - 4), 2);
        WriteLiteral(colors[0], _bitDepth);
        for (var i = 1; i < colors.Length; i++)
        {
            WriteLiteral(Math.Abs(deltas[i]), paletteBits);
            if (deltas[i] is not 0)
                WriteLiteral(deltas[i] < 0 ? 1 : 0, 1);
        }
    }

    private static int GetBitLength(int value) => value is 0 ? 0 : BitOperations.Log2((uint)value) + 1;

    // Section 5.11.49 "Palette tokens syntax" for the palettes of parts (LumaPalette, ChromaPalette)
    private void WritePaletteTokens(int parts)
    {
        if ((parts & LumaPalette) is not 0 && _paletteSizeY is not 0)
        {
            GetColorMapSize(isLuma: true, out _, out _, out var onscreenWidth, out var onscreenHeight);
            WriteColorMap(_scratch.GetColorMap(0), _paletteSizeY, onscreenWidth, onscreenHeight, isLuma: true);
        }

        if ((parts & ChromaPalette) is not 0 && _paletteSizeUv is not 0)
        {
            GetColorMapSize(isLuma: false, out _, out _, out var onscreenWidth, out var onscreenHeight);
            WriteColorMap(_scratch.GetColorMap(1), _paletteSizeUv, onscreenWidth, onscreenHeight, isLuma: false);
        }
    }

    // The colors of the samples of a color map that are in the frame: the first one, then along the diagonals, each one as
    // its rank among the colors ordered by the colors of the samples around it
    private void WriteColorMap(scoped ReadOnlySpan<byte> colorMap, int paletteSize, int onscreenWidth, int onscreenHeight, bool isLuma)
    {
        var cdfOffset = GetPaletteColorCdf(paletteSize, isLuma);
        var cdfSize = paletteSize + 1;
        Span<byte> colorOrder = stackalloc byte[Av1Constants.PaletteColors];
        WriteNonSymmetric(colorMap[0], paletteSize);
        if (_sink is SymbolSink.Cost)
        {
            _rate += GetColorMapRate(colorMap, paletteSize, onscreenWidth, onscreenHeight, isLuma);
            return;
        }

        for (var i = 1; i < onscreenHeight + onscreenWidth - 1; i++)
        {
            for (var j = Math.Min(i, onscreenWidth - 1); j >= Math.Max(0, i - onscreenHeight + 1); j--)
            {
                var hash = GetPaletteColorContext(colorMap, i - j, j, colorOrder);
                var ctx = Av1Tables.PaletteColorContext[hash];
                var index = colorOrder[..paletteSize].IndexOf(colorMap[((i - j) * ColorMapStride) + j]);
                Debug.Assert(index >= 0);
                WriteSymbol(cdfOffset + (ctx * cdfSize), cdfSize, index);
            }
        }
    }

    // The cost of each color of a palette, by its index in the color order, for each context
    private readonly void GetColorRates(int paletteSize, bool isLuma, scoped Span<int> rates)
    {
        var cdfOffset = GetPaletteColorCdf(paletteSize, isLuma);
        for (var context = 0; context < PaletteColorContexts; context++)
        {
            var cdf = _cdf.Slice(cdfOffset + (context * (paletteSize + 1)), paletteSize + 1);
            for (var i = 0; i < paletteSize; i++)
            {
                rates[(context * Av1Constants.PaletteColors) + i] = Av1Cost.GetSymbolCost(cdf, i);
            }
        }
    }

    // The bits of the colors of a color map, apart from the first one. The distributions do not change while the symbols are
    // costed, so the order of the samples does not matter: the rows are read one after the other
    private readonly long GetColorMapRate(scoped ReadOnlySpan<byte> colorMap, int paletteSize, int width, int height, bool isLuma)
    {
        Span<int> rates = stackalloc int[ColorRates];
        GetColorRates(paletteSize, isLuma, rates);

        // Most samples have the color of their three neighbors: the context 4, whose first color is this one
        var contexts = ColorContexts;
        var sameColorRate = rates[4 * Av1Constants.PaletteColors];
        long rate = 0;
        for (var x = 1; x < width; x++)
        {
            rate += rates[contexts[EdgeColorContexts + (colorMap[x - 1] << 3) + colorMap[x]]];
        }

        for (var y = 1; y < height; y++)
        {
            var above = colorMap.Slice((y - 1) * ColorMapStride, width);
            var row = colorMap.Slice(y * ColorMapStride, width);
            rate += rates[contexts[EdgeColorContexts + (above[0] << 3) + row[0]]];
            for (var x = 1; x < row.Length; x++)
            {
                int color = row[x];
                int left = row[x - 1];
                int aboveLeft = above[x - 1];
                rate += ((color ^ left) | (color ^ above[x]) | (color ^ aboveLeft)) is 0 ? sameColorRate : rates[contexts[(left << 9) + (above[x] << 6) + (aboveLeft << 3) + color]];
            }
        }

        return rate;
    }

    // A number in the range 0 to valueCount - 1 with the non-symmetric encoding (NS(n), section 4.10.10)
    private void WriteNonSymmetric(int value, int valueCount)
    {
        switch (_sink)
        {
            case SymbolSink.Cost:
                var w = BitOperations.Log2((uint)valueCount) + 1;
                var m = (1 << w) - valueCount;
                _rate += Av1Cost.GetLiteralCost(value < m ? w - 1 : w);
                break;
            case SymbolSink.Range:
                _encoder!.WriteNonSymmetric(value, valueCount);
                break;
            case SymbolSink.Tape:
                // The literals that the non-symmetric encoding is made of
                var bits = BitOperations.Log2((uint)valueCount) + 1;
                var threshold = (1 << bits) - valueCount;
                if (value < threshold)
                {
                    WriteLiteral(value, bits - 1);
                }
                else
                {
                    WriteLiteral((value + threshold) >> 1, bits - 1);
                    WriteLiteral((value + threshold) & 1, 1);
                }

                break;
        }
    }

    // The largest number of values of the luma samples of a block that a palette is searched for, when the search evaluates
    // every size of palette; and the one of the other searches, and of the pairs of chroma values
    private const int MaxPaletteValues = Av1PaletteStatistics.MaxValues;
    private const int MaxFewPaletteValues = Av1PaletteStatistics.MaxPairs;

    // A palette that the search evaluates is the number of its colors, with this flag when SmoothColorMap chooses the color
    // of each sample
    private const int SmoothedPalette = 16;
    private const int PaletteSizeMask = SmoothedPalette - 1;

    // The bits that a color of the previous palettes saves: see ReusePaletteColors
    private const int ReusedColorBits = 5;

    // The contexts of the color of a sample (PALETTE_COLOR_CONTEXTS)
    private const int PaletteColorContexts = 5;

    // The largest number of times that SmoothColorMap goes through a block
    private const int MaxSmoothingPasses = 3;

    // The palette of the luma samples of the block: their values when there are 2 to maxSize of them, which the palette
    // then predicts exactly; otherwise maxSize groups of close values, each one predicted by its mean, which has the least
    // error, or by its most frequent value in a lossless frame, whose other samples cost a residual. Returns the number of
    // colors, which are left with the color of each sample in the scratch of the tile; 0 when the samples have one value,
    // or too many. The palettes of fewer than 8 colors, and the ones with a smoothed map, are the ones of the block of the
    // last call for 8 colors, whose statistics are kept
    private readonly int FindLumaPalette(int palette = Av1Constants.PaletteColors)
    {
        var maxSize = palette & PaletteSizeMask;
        GetColorMapSize(isLuma: true, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
        var x0 = _miCol * Av1Constants.MiSize;
        var y0 = _miRow * Av1Constants.MiSize;
        var statistics = _workspace!.LumaPalettes;
        if (palette is Av1Constants.PaletteColors)
        {
            var source = _workspace.GetSource(0);
            var maxCount = _decisions.PaletteSizes ? MaxPaletteValues : MaxFewPaletteValues;
            if (!statistics.CountValues(source.Samples[((y0 * source.Stride) + x0)..], source.Stride, onscreenWidth, onscreenHeight, maxCount))
                return 0;

            statistics.GroupValues(_decisions.PaletteSizes ? 2 : Av1Constants.PaletteColors);
        }

        var values = statistics.Values;
        var counts = statistics.Counts;
        var size = Math.Min(maxSize, values.Length);
        var groups = statistics.GetGroups(size);
        var colors = _scratch.GetPaletteColors(0);
        if (_lossless)
        {
            for (var group = 0; group < size; group++)
            {
                colors[group] = (ushort)values[GetMostFrequentValue(counts, groups, group)];
            }
        }
        else
        {
            GetMeanValues(values, counts, groups, colors[..size]);
        }

        var colorMap = _scratch.GetColorMap(0);
        statistics.GetColorMap(groups, colorMap, onscreenWidth, onscreenHeight);
        if (_decisions.PaletteSizes)
            ReusePaletteColors(plane: 0, values, counts, groups, size, x0, y0, onscreenWidth, onscreenHeight);

        if ((palette & SmoothedPalette) is not 0)
            SmoothColorMap(plane: 0, size, x0, y0, onscreenWidth, onscreenHeight);

        ExtendColorMap(colorMap, blockWidth, blockHeight, onscreenWidth, onscreenHeight);
        return size;
    }

    // Replaces the colors of a palette (its U colors for the chroma samples) with the closest ones of the palettes of the
    // blocks above and on the left, which cost a flag rather than their value, when the bits are worth more than the error.
    // The colors keep their order. The samples are given by their values, with the number of samples and the color of each one
    private readonly void ReusePaletteColors(int plane, ReadOnlySpan<uint> values, ReadOnlySpan<int> counts, ReadOnlySpan<byte> colorOfValues, int size, int x0, int y0, int width, int height)
    {
        Span<ushort> cache = stackalloc ushort[2 * Av1Constants.PaletteColors];
        cache = cache[..GetPaletteCache(plane, cache)];
        if (cache.IsEmpty)
            return;

        var colors = _scratch.GetPaletteColors(plane)[..size];
        var weight = GetWeight(plane, x0, y0, width, height);
        var maxCost = _decisions.GetCost(distortion: 0, ReusedColorBits * Av1Cost.GetLiteralCost(1));
        for (var i = 0; i < size; i++)
        {
            var color = colors[i];
            var min = i is 0 ? -1 : colors[i - 1];
            var max = i == size - 1 ? int.MaxValue : colors[i + 1];
            var closest = -1;
            foreach (var candidate in cache)
            {
                if (candidate > min && candidate < max && (closest < 0 || Math.Abs(candidate - color) < Math.Abs(closest - color)))
                    closest = candidate;
            }

            if (closest < 0 || closest == color)
                continue;

            long error = 0;
            for (var k = 0; k < values.Length; k++)
            {
                if (colorOfValues[k] != i)
                    continue;

                var difference = (long)values[k] - closest;
                var previousDifference = (long)values[k] - color;
                error += counts[k] * ((difference * difference) - (previousDifference * previousDifference));
            }

            if (_decisions.GetCost(Weigh(weight, error), rate: 0) < maxCost)
                colors[i] = (ushort)closest;
        }
    }

    // Gives a sample the color of one of its neighbors when the bits that it saves are worth more than the error, for its own
    // color and for the ones of the samples whose context it is part of. The rates are the ones of the block before any of its
    // colors is coded. The plane is the first one that the map is for: 0, or 1 for both chroma planes
    private readonly void SmoothColorMap(int plane, int size, int x0, int y0, int width, int height)
    {
        var map = _scratch.GetColorMap(plane);
        Span<int> rates = stackalloc int[ColorRates];
        GetColorRates(size, isLuma: plane is 0, rates);

        // The second plane is the first one again for the luma samples, whose error is then not counted
        var secondPlane = plane is 0 ? 0 : 2;
        var first = _workspace!.GetSource(plane);
        var second = _workspace.GetSource(secondPlane);
        var firstColors = _scratch.GetPaletteColors(plane);
        var secondColors = _scratch.GetPaletteColors(secondPlane);
        var weight = GetWeight(plane, x0, y0, width, height);

        // The choice for a sample only depends on the colors of the samples around it: a pass only goes through the rows next
        // to the ones that changed since they were last visited, as bits
        var contexts = ColorContexts;
        var pending = ulong.MaxValue;
        for (var pass = 0; pass < MaxSmoothingPasses && pending is not 0; pass++)
        {
            ulong changed = 0;
            for (var y = 0; y < height; y++)
            {
                if (((pending >> y) & 1) is 0)
                    continue;

                var hasChanged = false;
                var firstRow = first.Samples.Slice(((y0 + y) * first.Stride) + x0, width);
                var secondRow = second.Samples.Slice(((y0 + y) * second.Stride) + x0, width);
                for (var x = 0; x < width; x++)
                {
                    var position = (y * ColorMapStride) + x;
                    var color = map[position];
                    var candidates = GetNeighborColors(map, x, y, width, height) | (1 << color);
                    if (candidates == 1 << color)
                    {
                        x += CountUniformSamples(map, x + 1, y, width, height);
                        continue;
                    }

                    // The places of the contexts of the sample, and of the samples on the right, below, and below on the right,
                    // that its color is a part of: a shift of it
                    var rightShift = 0;
                    var belowShift = 0;
                    var own = NoColorContexts;
                    var right = NoColorContexts;
                    var below = NoColorContexts;
                    var belowRight = NoColorContexts;
                    if (x > 0 && y > 0)
                    {
                        own = (map[position - 1] << 9) | (map[position - ColorMapStride] << 6) | (map[position - ColorMapStride - 1] << 3);
                    }
                    else if ((x | y) is not 0)
                    {
                        own = EdgeColorContexts + (map[x > 0 ? position - 1 : position - ColorMapStride] << 3);
                    }

                    if (x + 1 < width)
                    {
                        (right, rightShift) = y > 0
                            ? ((map[position + 1 - ColorMapStride] << 6) | (map[position - ColorMapStride] << 3) | map[position + 1], 9)
                            : (EdgeColorContexts + map[position + 1], 3);
                    }

                    if (y + 1 < height)
                    {
                        (below, belowShift) = x > 0
                            ? ((map[position - 1 + ColorMapStride] << 9) | (map[position - 1] << 3) | map[position + ColorMapStride], 6)
                            : (EdgeColorContexts + map[position + ColorMapStride], 3);
                        if (x + 1 < width)
                            belowRight = (map[position + ColorMapStride] << 9) | (map[position + 1] << 6) | map[position + ColorMapStride + 1];
                    }

                    var best = color;
                    var bestCost = long.MaxValue;
                    for (; candidates is not 0; candidates &= candidates - 1)
                    {
                        var candidate = BitOperations.TrailingZeroCount(candidates);
                        long difference = firstRow[x] - firstColors[candidate];
                        var error = difference * difference;
                        if (plane > 0)
                        {
                            difference = secondRow[x] - secondColors[candidate];
                            error += difference * difference;
                        }

                        // The weight applies to the error with the precision of the costs
                        var rate = rates[contexts[own + candidate]]
                            + rates[contexts[right + (candidate << rightShift)]]
                            + rates[contexts[below + (candidate << belowShift)]]
                            + rates[contexts[belowRight + (candidate << 3)]];
                        var cost = Weigh(weight, error << 8) + _decisions.GetCost(distortion: 0, rate);
                        if (cost < bestCost || (cost == bestCost && candidate == color))
                            (best, bestCost) = ((byte)candidate, cost);
                    }

                    map[position] = best;
                    hasChanged |= best != color;
                }

                // The next row sees the change in the same pass
                if (hasChanged)
                {
                    changed |= 1UL << y;
                    pending |= 1UL << y << 1;
                }
            }

            pending = changed | (changed << 1) | (changed >> 1);
        }
    }

    // The number of samples from a sample of a row, by 16, that have the color of all the samples that GetNeighborColors reads
    internal static int CountUniformSamples(ReadOnlySpan<byte> map, int x, int y, int width, int height)
    {
        var start = x;
        if (y is 0 || y + 1 >= height)
            return 0;

        for (; x + Vector128<byte>.Count < width; x += Vector128<byte>.Count)
        {
            var position = (y * ColorMapStride) + x;
            var colors = Vector128.Create(map[position..]);
            var differences = (colors ^ Vector128.Create(map[(position - 1)..]))
                | (colors ^ Vector128.Create(map[(position + 1)..]))
                | (colors ^ Vector128.Create(map[(position - ColorMapStride)..]))
                | (colors ^ Vector128.Create(map[(position - ColorMapStride - 1)..]))
                | (colors ^ Vector128.Create(map[(position + ColorMapStride)..]))
                | (colors ^ Vector128.Create(map[(position + ColorMapStride + 1)..]));
            if (differences != Vector128<byte>.Zero)
                break;
        }

        return x - start;
    }

    // The colors of the samples that a sample is in the context of, or that are in its own context, as a set of bits
    internal static int GetNeighborColors(ReadOnlySpan<byte> map, int x, int y, int width, int height)
    {
        var position = (y * ColorMapStride) + x;
        var colors = 0;
        if (x > 0)
            colors |= 1 << map[position - 1];

        if (y > 0)
            colors |= 1 << map[position - ColorMapStride];

        if (x > 0 && y > 0)
            colors |= 1 << map[position - ColorMapStride - 1];

        if (x < width - 1)
            colors |= 1 << map[position + 1];

        if (y < height - 1)
            colors |= 1 << map[position + ColorMapStride];

        if (x < width - 1 && y < height - 1)
            colors |= 1 << map[position + ColorMapStride + 1];

        return colors;
    }

    // The table of ColorContexts: the samples with neighbors on the left and above, then the ones with a single neighbor, then
    // the samples without a color to code, whose rate is the one after the rates of the contexts
    private const int EdgeColorContexts = 8 * 8 * 8 * 8;
    private const int NoColorContexts = EdgeColorContexts + (8 * 8);
    private const int ColorRates = (PaletteColorContexts * Av1Constants.PaletteColors) + 1;

    // The context of the color of a sample and the index of the color in the color order, as the position of its rate in the
    // rates of GetColorRates, by the colors on the left, above, above on the left, and the color itself (3 bits each); after
    // EdgeColorContexts, by the color of the only neighbor and the color itself
    private static ReadOnlySpan<byte> ColorContexts => ColorContextTable;

    private static readonly byte[] ColorContextTable = CreateColorContexts();

    private static byte[] CreateColorContexts()
    {
        var table = new byte[NoColorContexts + (8 * 8)];
        for (var i = 0; i < EdgeColorContexts; i++)
        {
            table[i] = (byte)GetColorContext(left: i >> 9, above: (i >> 6) & 7, aboveLeft: (i >> 3) & 7, color: i & 7);
        }

        for (var i = 0; i < 8 * 8; i++)
        {
            // The hash 2: the only neighbor is the one on the left or the one above
            var neighbor = i >> 3;
            var color = i & 7;
            table[EdgeColorContexts + i] = (byte)(color == neighbor ? 0 : color + (color < neighbor ? 1 : 0));
        }

        table.AsSpan(NoColorContexts).Fill(ColorRates - 1);
        return table;
    }

    // The bits of the color of a sample: none outside the block, and none for the first one, which has no context
    internal static int GetColorRate(ReadOnlySpan<byte> map, int x, int y, int width, int height, scoped ReadOnlySpan<int> rates)
    {
        if (x >= width || y >= height || (x | y) is 0)
            return 0;

        var position = (y * ColorMapStride) + x;
        if (x is 0 || y is 0)
            return rates[ColorContexts[EdgeColorContexts + (map[x > 0 ? position - 1 : position - ColorMapStride] << 3) + map[position]]];

        return rates[ColorContexts[(map[position - 1] << 9) + (map[position - ColorMapStride] << 6) + (map[position - ColorMapStride - 1] << 3) + map[position]]];
    }

    // The context and the index of the color in the color order are those of GetPaletteColorContext, found from the neighbors
    // without the whole order: the colors with a score come first, then the others in increasing order
    private static int GetColorContext(int left, int above, int aboveLeft, int color)
    {
        if (left == above)
        {
            // The hash 5, then the hash 6
            return aboveLeft == left
                ? (4 * Av1Constants.PaletteColors) + (color == left ? 0 : color + (color < left ? 1 : 0))
                : (3 * Av1Constants.PaletteColors) + GetColorIndex(color, left, aboveLeft);
        }

        // The hash 7
        if (aboveLeft == above)
            return (2 * Av1Constants.PaletteColors) + GetColorIndex(color, above, left);

        if (aboveLeft == left)
            return (2 * Av1Constants.PaletteColors) + GetColorIndex(color, left, above);

        // The hash 8
        var low = Math.Min(left, above);
        var high = Math.Max(left, above);
        int index;
        if (color == low)
        {
            index = 0;
        }
        else if (color == high)
        {
            index = 1;
        }
        else if (color == aboveLeft)
        {
            index = 2;
        }
        else
        {
            index = color + 3 - (low < color ? 1 : 0) - (high < color ? 1 : 0) - (aboveLeft < color ? 1 : 0);
        }

        return Av1Constants.PaletteColors + index;
    }

    // The index of a color in a color order whose first two colors have a score
    private static int GetColorIndex(int color, int first, int second)
    {
        if (color == first)
            return 0;

        if (color == second)
            return 1;

        return color + 2 - (first < color ? 1 : 0) - (second < color ? 1 : 0);
    }

    // The position of the most frequent value of a group: the smallest one of several
    private static int GetMostFrequentValue(ReadOnlySpan<int> counts, ReadOnlySpan<byte> groups, int group)
    {
        var best = -1;
        for (var i = 0; i < counts.Length; i++)
        {
            if (groups[i] == group && (best < 0 || counts[i] > counts[best]))
                best = i;
        }

        return best;
    }

    // The mean value of each group. The means of the groups increase like their values: a group has consecutive values
    private static void GetMeanValues(ReadOnlySpan<uint> values, ReadOnlySpan<int> counts, ReadOnlySpan<byte> groups, Span<ushort> means)
    {
        var i = 0;
        for (var group = 0; group < means.Length; group++)
        {
            long sum = 0;
            long weight = 0;
            for (; i < values.Length && groups[i] == group; i++)
            {
                sum += (long)values[i] * counts[i];
                weight += counts[i];
            }

            means[group] = (ushort)((sum + (weight / 2)) / weight);
        }
    }

    // The palette of the chroma samples of the block: their pairs of values when there are 2 to 8 of them, which the palette
    // then predicts exactly; otherwise, for a search of every size of palette or of a lossless still picture, groups of close
    // pairs, each one predicted by its most frequent pair. Returns the number of colors, at most maxSize: see FindLumaPalette. The colors are ordered by
    // their U value, like the decoder orders them
    private readonly int FindChromaPalette(int palette = Av1Constants.PaletteColors)
    {
        var maxSize = palette & PaletteSizeMask;
        GetColorMapSize(isLuma: false, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
        var workspace = _workspace!;
        var x0 = (_miCol >> _subX) * Av1Constants.MiSize;
        var y0 = (_miRow >> _subY) * Av1Constants.MiSize;
        var statistics = workspace.ChromaPalettes;
        if (palette is Av1Constants.PaletteColors)
        {
            var sourceU = workspace.GetSource(1);
            var sourceV = workspace.GetSource(2);
            var offset = (y0 * sourceU.Stride) + x0;
            var maxCount = _decisions.PaletteSizes ? MaxFewPaletteValues : _decisions.MaxChromaPalettePairs;
            if (!statistics.CountPairs(sourceU.Samples[offset..], sourceV.Samples[offset..], sourceU.Stride, onscreenWidth, onscreenHeight, maxCount))
                return 0;

            statistics.GroupPairs(_decisions.PaletteSizes ? 2 : Av1Constants.PaletteColors);
        }

        var values = statistics.Values;
        var counts = statistics.Counts;
        var size = Math.Min(maxSize, values.Length);
        Span<byte> groups = stackalloc byte[MaxFewPaletteValues];
        groups = groups[..values.Length];
        statistics.GetGroups(size).CopyTo(groups);
        Span<uint> colors = stackalloc uint[Av1Constants.PaletteColors];
        for (var group = 0; group < size; group++)
        {
            colors[group] = values[GetMostFrequentValue(counts, groups, group)];
        }

        // The colors in increasing order, and the rank of the one of each pair
        Span<byte> order = stackalloc byte[Av1Constants.PaletteColors];
        Span<byte> ranks = stackalloc byte[Av1Constants.PaletteColors];
        for (var group = 0; group < size; group++)
        {
            order[group] = (byte)group;
        }

        colors[..size].Sort(order[..size]);
        var colorsU = _scratch.GetPaletteColors(1);
        var colorsV = _scratch.GetPaletteColors(2);
        for (var i = 0; i < size; i++)
        {
            ranks[order[i]] = (byte)i;
            colorsU[i] = (ushort)(colors[i] >> 16);
            colorsV[i] = (ushort)colors[i];
        }

        Span<uint> valuesU = stackalloc uint[MaxFewPaletteValues];
        for (var i = 0; i < values.Length; i++)
        {
            valuesU[i] = values[i] >> 16;
            groups[i] = ranks[groups[i]];
        }

        var colorMap = _scratch.GetColorMap(1);
        statistics.GetColorMap(groups, colorMap, onscreenWidth, onscreenHeight);
        if (_decisions.PaletteSizes)
            ReusePaletteColors(plane: 1, valuesU[..values.Length], counts, groups, size, x0, y0, onscreenWidth, onscreenHeight);

        if ((palette & SmoothedPalette) is not 0)
            SmoothColorMap(plane: 1, size, x0, y0, onscreenWidth, onscreenHeight);

        ExtendColorMap(colorMap, blockWidth, blockHeight, onscreenWidth, onscreenHeight);
        return size;
    }

    // Appends the palettes of the block to its record: the colors of the luma palette and the color of each luma sample of
    // the frame, then the same for the chroma planes. Returns the number of values
    private readonly int RecordPalettes(int position)
    {
        var workspace = _workspace!;
        var start = position;
        for (var part = 0; part < 2; part++)
        {
            var size = part is 0 ? _paletteSizeY : _paletteSizeUv;
            if (size is 0)
                continue;

            GetColorMapSize(isLuma: part is 0, out _, out _, out var onscreenWidth, out var onscreenHeight);
            workspace.EnsureRecords(position, (2 * size) + (onscreenWidth * onscreenHeight));
            var records = workspace.Records;
            for (var plane = part; plane <= 2 * part; plane++)
            {
                foreach (var color in _scratch.GetPaletteColors(plane)[..size])
                {
                    records[position++] = color;
                }
            }

            var colorMap = _scratch.GetColorMap(part);
            for (var y = 0; y < onscreenHeight; y++)
            {
                foreach (var index in colorMap.Slice(y * ColorMapStride, onscreenWidth))
                {
                    records[position++] = index;
                }
            }
        }

        return position - start;
    }

    // Puts the palettes of a block record back where the palette syntax and the prediction read them
    private readonly void LoadPalettes(int position)
    {
        var records = _workspace!.Records;
        for (var part = 0; part < 2; part++)
        {
            var size = part is 0 ? _paletteSizeY : _paletteSizeUv;
            if (size is 0)
                continue;

            GetColorMapSize(isLuma: part is 0, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
            for (var plane = part; plane <= 2 * part; plane++)
            {
                var colors = _scratch.GetPaletteColors(plane);
                for (var i = 0; i < size; i++)
                {
                    colors[i] = (ushort)records[position++];
                }
            }

            var colorMap = _scratch.GetColorMap(part);
            for (var y = 0; y < onscreenHeight; y++)
            {
                var row = colorMap.Slice(y * ColorMapStride, onscreenWidth);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = (byte)records[position++];
                }
            }

            ExtendColorMap(colorMap, blockWidth, blockHeight, onscreenWidth, onscreenHeight);
        }
    }
}
