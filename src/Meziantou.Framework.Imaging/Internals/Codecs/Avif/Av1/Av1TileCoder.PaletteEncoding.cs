using System.Diagnostics;
using System.Numerics;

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
        Span<int> rates = stackalloc int[PaletteColorContexts * Av1Constants.PaletteColors];
        GetColorRates(paletteSize, isLuma, rates);

        // Most samples have the color of their three neighbors: the context 4, whose first color is this one
        var sameColorRate = rates[4 * Av1Constants.PaletteColors];
        long rate = 0;
        for (var x = 1; x < width; x++)
        {
            rate += GetColorRate(colorMap, x, y: 0, width, height, rates);
        }

        for (var y = 1; y < height; y++)
        {
            rate += GetColorRate(colorMap, x: 0, y, width, height, rates);
            var above = colorMap.Slice((y - 1) * ColorMapStride, width);
            var row = colorMap.Slice(y * ColorMapStride, width);
            for (var x = 1; x < row.Length; x++)
            {
                int color = row[x];
                rate += ((color ^ row[x - 1]) | (color ^ above[x]) | (color ^ above[x - 1])) is 0 ? sameColorRate : GetColorRate(colorMap, x, y, width, height, rates);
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
    private const int MaxPaletteValues = 256;
    private const int MaxFewPaletteValues = 64;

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
    // or too many
    private readonly int FindLumaPalette(int palette = Av1Constants.PaletteColors)
    {
        var maxSize = palette & PaletteSizeMask;
        var maxCount = _decisions.PaletteSizes ? MaxPaletteValues : MaxFewPaletteValues;
        GetColorMapSize(isLuma: true, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
        var source = _workspace!.GetSource(0);
        var samples = source.Samples;
        var stride = source.Stride;
        var x0 = _miCol * Av1Constants.MiSize;
        var y0 = _miRow * Av1Constants.MiSize;
        Span<ushort> values = stackalloc ushort[MaxPaletteValues];
        Span<int> counts = stackalloc int[MaxPaletteValues];
        var count = 0;
        for (var y = 0; y < onscreenHeight; y++)
        {
            foreach (var sample in samples.Slice(((y0 + y) * stride) + x0, onscreenWidth))
            {
                var index = values[..count].IndexOf(sample);
                if (index < 0)
                {
                    if (count == maxCount)
                        return 0;

                    index = count++;
                    values[index] = sample;
                    counts[index] = 0;
                }

                counts[index]++;
            }
        }

        if (count < 2)
            return 0;

        // The values in increasing order, with the group of each one
        values = values[..count];
        counts = counts[..count];
        values.Sort(counts);
        Span<byte> groups = stackalloc byte[MaxPaletteValues];
        var size = GroupPaletteValues(values, counts, groups, maxSize);
        var colors = _scratch.GetPaletteColors(0);
        for (var group = 0; group < size; group++)
        {
            colors[group] = _lossless ? GetMostFrequentValue(values, counts, groups, group) : GetMeanValue(values, counts, groups, group);
        }

        var colorMap = _scratch.GetColorMap(0);
        for (var y = 0; y < onscreenHeight; y++)
        {
            var row = samples.Slice(((y0 + y) * stride) + x0, onscreenWidth);
            var mapRow = colorMap.Slice(y * ColorMapStride, onscreenWidth);
            for (var x = 0; x < row.Length; x++)
            {
                mapRow[x] = groups[values.BinarySearch(row[x])];
            }
        }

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
    private readonly void ReusePaletteColors(int plane, ReadOnlySpan<ushort> values, ReadOnlySpan<int> counts, ReadOnlySpan<byte> colorOfValues, int size, int x0, int y0, int width, int height)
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

                long difference = values[k] - closest;
                long previousDifference = values[k] - color;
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
        Span<int> rates = stackalloc int[PaletteColorContexts * Av1Constants.PaletteColors];
        GetColorRates(size, isLuma: plane is 0, rates);

        // The second plane is the first one again for the luma samples, whose error is then not counted
        var secondPlane = plane is 0 ? 0 : 2;
        var first = _workspace!.GetSource(plane);
        var second = _workspace.GetSource(secondPlane);
        var firstColors = _scratch.GetPaletteColors(plane);
        var secondColors = _scratch.GetPaletteColors(secondPlane);
        var weight = GetWeight(plane, x0, y0, width, height);
        for (var pass = 0; pass < MaxSmoothingPasses; pass++)
        {
            var hasChanged = false;
            for (var y = 0; y < height; y++)
            {
                var firstRow = first.Samples.Slice(((y0 + y) * first.Stride) + x0, width);
                var secondRow = second.Samples.Slice(((y0 + y) * second.Stride) + x0, width);
                for (var x = 0; x < width; x++)
                {
                    var position = (y * ColorMapStride) + x;
                    var color = map[position];
                    var candidates = GetNeighborColors(map, x, y, width, height) | (1 << color);
                    if (candidates == 1 << color)
                        continue;

                    var best = color;
                    var bestCost = long.MaxValue;
                    for (; candidates is not 0; candidates &= candidates - 1)
                    {
                        var candidate = (byte)BitOperations.TrailingZeroCount(candidates);
                        map[position] = candidate;
                        long difference = firstRow[x] - firstColors[candidate];
                        var error = difference * difference;
                        if (plane > 0)
                        {
                            difference = secondRow[x] - secondColors[candidate];
                            error += difference * difference;
                        }

                        // The weight applies to the error with the precision of the costs
                        var rate = GetColorRate(map, x, y, width, height, rates)
                            + GetColorRate(map, x + 1, y, width, height, rates)
                            + GetColorRate(map, x, y + 1, width, height, rates)
                            + GetColorRate(map, x + 1, y + 1, width, height, rates);
                        var cost = Weigh(weight, error << 8) + _decisions.GetCost(distortion: 0, rate);
                        if (cost < bestCost || (cost == bestCost && candidate == color))
                            (best, bestCost) = (candidate, cost);
                    }

                    map[position] = best;
                    hasChanged |= best != color;
                }
            }

            if (!hasChanged)
                break;
        }
    }

    // The colors of the samples that a sample is in the context of, or that are in its own context, as a set of bits
    private static int GetNeighborColors(ReadOnlySpan<byte> map, int x, int y, int width, int height)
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

    // The bits of the color of a sample: none outside the block, and none for the first one, which has no context. The
    // context and the index of the color in the color order are those of GetPaletteColorContext, found from the neighbors
    // without the whole order: the colors with a score come first, then the others in increasing order
    internal static int GetColorRate(ReadOnlySpan<byte> map, int x, int y, int width, int height, scoped ReadOnlySpan<int> rates)
    {
        if (x >= width || y >= height || (x | y) is 0)
            return 0;

        var position = (y * ColorMapStride) + x;
        int color = map[position];
        int context;
        int index;
        if (x > 0 && y > 0)
        {
            int left = map[position - 1];
            int above = map[position - ColorMapStride];
            int aboveLeft = map[position - ColorMapStride - 1];
            if (left == above)
            {
                if (aboveLeft == left)
                {
                    // The hash 5
                    context = 4;
                    index = color == left ? 0 : color + (color < left ? 1 : 0);
                }
                else
                {
                    // The hash 6
                    context = 3;
                    index = GetColorIndex(color, left, aboveLeft);
                }
            }
            else if (aboveLeft == above)
            {
                // The hash 7
                context = 2;
                index = GetColorIndex(color, above, left);
            }
            else if (aboveLeft == left)
            {
                // The hash 7
                context = 2;
                index = GetColorIndex(color, left, above);
            }
            else
            {
                // The hash 8
                context = 1;
                var low = Math.Min(left, above);
                var high = Math.Max(left, above);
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
            }
        }
        else
        {
            // The hash 2: the only neighbor is the one on the left or the one above
            var neighbor = x > 0 ? map[position - 1] : map[position - ColorMapStride];
            context = 0;
            index = color == neighbor ? 0 : color + (color < neighbor ? 1 : 0);
        }

#if DEBUG
        Span<byte> order = stackalloc byte[Av1Constants.PaletteColors];
        Debug.Assert(context == Av1Tables.PaletteColorContext[GetPaletteColorContext(map, y, x, order)] && index == order.IndexOf((byte)color));
#endif

        return rates[(context * Av1Constants.PaletteColors) + index];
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

    // The most frequent value of a group: the smallest one of several
    private static ushort GetMostFrequentValue(ReadOnlySpan<ushort> values, ReadOnlySpan<int> counts, ReadOnlySpan<byte> groups, int group)
    {
        var best = -1;
        for (var i = 0; i < values.Length; i++)
        {
            if (groups[i] == group && (best < 0 || counts[i] > counts[best]))
                best = i;
        }

        return values[best];
    }

    // The mean value of a group. The means of the groups increase like their values: a group has consecutive values
    private static ushort GetMeanValue(ReadOnlySpan<ushort> values, ReadOnlySpan<int> counts, ReadOnlySpan<byte> groups, int group)
    {
        long sum = 0;
        long weight = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (groups[i] != group)
                continue;

            sum += (long)values[i] * counts[i];
            weight += counts[i];
        }

        return (ushort)((sum + (weight / 2)) / weight);
    }

    // Divides values in increasing order into at most maxSize groups of consecutive values: every value is a group, then
    // the two neighbors whose union adds the least squared error are joined, until maxSize groups are left. Returns the
    // number of groups
    private static int GroupPaletteValues(ReadOnlySpan<ushort> values, ReadOnlySpan<int> counts, Span<byte> groups, int maxSize)
    {
        var size = values.Length;
        Span<long> sums = stackalloc long[MaxPaletteValues];
        Span<long> weights = stackalloc long[MaxPaletteValues];
        Span<int> ends = stackalloc int[MaxPaletteValues];
        for (var i = 0; i < size; i++)
        {
            sums[i] = (long)values[i] * counts[i];
            weights[i] = counts[i];
            ends[i] = i + 1;
        }

        while (size > maxSize)
        {
            // The error that joining two groups adds: the product of their weights over their sum, times the square of
            // the distance of their means. Compared as fractions with a common denominator, in integers
            var best = 0;
            Int128 bestNumerator = 0;
            Int128 bestDenominator = 0;
            for (var i = 0; i < size - 1; i++)
            {
                var difference = (Int128)((sums[i] * weights[i + 1]) - (sums[i + 1] * weights[i]));
                var numerator = difference * difference;
                var denominator = (Int128)weights[i] * weights[i + 1] * (weights[i] + weights[i + 1]);
                if (i is 0 || numerator * bestDenominator < bestNumerator * denominator)
                {
                    best = i;
                    bestNumerator = numerator;
                    bestDenominator = denominator;
                }
            }

            sums[best] += sums[best + 1];
            weights[best] += weights[best + 1];
            ends[best] = ends[best + 1];
            for (var i = best + 1; i < size - 1; i++)
            {
                sums[i] = sums[i + 1];
                weights[i] = weights[i + 1];
                ends[i] = ends[i + 1];
            }

            size--;
        }

        var start = 0;
        for (var group = 0; group < size; group++)
        {
            groups[start..ends[group]].Fill((byte)group);
            start = ends[group];
        }

        return size;
    }

    // The palette of the chroma samples of the block: their pairs of values when there are 2 to 8 of them, which the palette
    // then predicts exactly; otherwise, for a search of every size of palette, groups of close pairs, each one predicted by
    // its most frequent pair. Returns the number of colors, at most maxSize: see FindLumaPalette. The colors are ordered by
    // their U value, like the decoder orders them
    private readonly int FindChromaPalette(int palette = Av1Constants.PaletteColors)
    {
        var maxSize = palette & PaletteSizeMask;
        GetColorMapSize(isLuma: false, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
        var workspace = _workspace!;
        var sourceU = workspace.GetSource(1);
        var sourceV = workspace.GetSource(2);
        var stride = sourceU.Stride;
        var x0 = (_miCol >> _subX) * Av1Constants.MiSize;
        var y0 = (_miRow >> _subY) * Av1Constants.MiSize;
        var maxCount = _decisions.PaletteSizes ? MaxFewPaletteValues : Av1Constants.PaletteColors;
        Span<uint> values = stackalloc uint[MaxFewPaletteValues];
        Span<int> counts = stackalloc int[MaxFewPaletteValues];
        var count = 0;
        for (var y = 0; y < onscreenHeight; y++)
        {
            var rowU = sourceU.Samples.Slice(((y0 + y) * stride) + x0, onscreenWidth);
            var rowV = sourceV.Samples.Slice(((y0 + y) * stride) + x0, onscreenWidth);
            for (var x = 0; x < rowU.Length; x++)
            {
                var value = ((uint)rowU[x] << 16) | rowV[x];
                var index = values[..count].IndexOf(value);
                if (index < 0)
                {
                    if (count == maxCount)
                        return 0;

                    index = count++;
                    values[index] = value;
                    counts[index] = 0;
                }

                counts[index]++;
            }
        }

        if (count < 2)
            return 0;

        values = values[..count];
        counts = counts[..count];
        values.Sort(counts);
        Span<byte> groups = stackalloc byte[MaxFewPaletteValues];
        var size = GroupPalettePairs(values, counts, groups, maxSize);
        Span<uint> colors = stackalloc uint[Av1Constants.PaletteColors];
        for (var group = 0; group < size; group++)
        {
            // The most frequent pair of the group: the smallest one of several
            var best = -1;
            for (var i = 0; i < count; i++)
            {
                if (groups[i] == group && (best < 0 || counts[i] > counts[best]))
                    best = i;
            }

            colors[group] = values[best];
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

        var colorMap = _scratch.GetColorMap(1);
        for (var y = 0; y < onscreenHeight; y++)
        {
            var rowU = sourceU.Samples.Slice(((y0 + y) * stride) + x0, onscreenWidth);
            var rowV = sourceV.Samples.Slice(((y0 + y) * stride) + x0, onscreenWidth);
            var mapRow = colorMap.Slice(y * ColorMapStride, onscreenWidth);
            for (var x = 0; x < rowU.Length; x++)
            {
                mapRow[x] = ranks[groups[values.BinarySearch(((uint)rowU[x] << 16) | rowV[x])]];
            }
        }

        if (_decisions.PaletteSizes)
        {
            Span<ushort> valuesU = stackalloc ushort[MaxFewPaletteValues];
            for (var i = 0; i < count; i++)
            {
                valuesU[i] = (ushort)(values[i] >> 16);
                groups[i] = ranks[groups[i]];
            }

            ReusePaletteColors(plane: 1, valuesU[..count], counts, groups, size, x0, y0, onscreenWidth, onscreenHeight);
        }

        if ((palette & SmoothedPalette) is not 0)
            SmoothColorMap(plane: 1, size, x0, y0, onscreenWidth, onscreenHeight);

        ExtendColorMap(colorMap, blockWidth, blockHeight, onscreenWidth, onscreenHeight);
        return size;
    }

    // Divides pairs of values into at most maxSize groups, like GroupPaletteValues: the two groups whose union adds the least
    // squared error are joined, whichever they are, since the pairs have no order. Returns the number of groups
    private static int GroupPalettePairs(ReadOnlySpan<uint> values, ReadOnlySpan<int> counts, Span<byte> groups, int maxSize)
    {
        // The means have 4 fractional bits: 16 bits for samples of 12 bits, so that the error of a union, whose weight is at
        // most 64x64 samples, fits in 64 bits
        const int MeanBits = 4;
        var size = values.Length;
        Span<long> sumsU = stackalloc long[MaxFewPaletteValues];
        Span<long> sumsV = stackalloc long[MaxFewPaletteValues];
        Span<long> weights = stackalloc long[MaxFewPaletteValues];
        Span<int> meansU = stackalloc int[MaxFewPaletteValues];
        Span<int> meansV = stackalloc int[MaxFewPaletteValues];
        for (var i = 0; i < size; i++)
        {
            weights[i] = counts[i];
            sumsU[i] = (values[i] >> 16) * weights[i];
            sumsV[i] = (ushort)values[i] * weights[i];
            meansU[i] = (int)(values[i] >> 16) << MeanBits;
            meansV[i] = (ushort)values[i] << MeanBits;
            groups[i] = (byte)i;
        }

        while (size > maxSize)
        {
            var first = 0;
            var second = 1;
            var best = long.MaxValue;
            for (var i = 0; i < size - 1; i++)
            {
                for (var j = i + 1; j < size; j++)
                {
                    long differenceU = meansU[i] - meansU[j];
                    long differenceV = meansV[i] - meansV[j];
                    var error = weights[i] * weights[j] * ((differenceU * differenceU) + (differenceV * differenceV)) / (weights[i] + weights[j]);
                    if (error < best)
                        (best, first, second) = (error, i, j);
                }
            }

            // The last group takes the place of the second one
            size--;
            sumsU[first] += sumsU[second];
            sumsV[first] += sumsV[second];
            weights[first] += weights[second];
            meansU[first] = (int)((sumsU[first] << MeanBits) / weights[first]);
            meansV[first] = (int)((sumsV[first] << MeanBits) / weights[first]);
            (sumsU[second], sumsV[second], weights[second], meansU[second], meansV[second]) = (sumsU[size], sumsV[size], weights[size], meansU[size], meansV[size]);
            for (var i = 0; i < values.Length; i++)
            {
                if (groups[i] == second)
                {
                    groups[i] = (byte)first;
                }
                else if (groups[i] == size)
                {
                    groups[i] = (byte)second;
                }
            }
        }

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
