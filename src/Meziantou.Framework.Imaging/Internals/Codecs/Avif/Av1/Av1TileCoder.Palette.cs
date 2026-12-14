using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>The palette of a block (AV1 specification, sections 5.11.46, 5.11.49, 5.11.50 and 7.11.4).</content>
internal ref partial struct Av1TileCoder
{
    private const int ColorMapStride = 64;

    // Section 5.11.46 "Palette mode info syntax"
    private void PaletteModeInfo()
    {
        var bsizeCtx = Av1Tables.MiWidthLog2[_miSize] + Av1Tables.MiHeightLog2[_miSize] - 2;
        var maxSample = (1 << _bitDepth) - 1;
        Span<ushort> cache = stackalloc ushort[2 * Av1Constants.PaletteColors];
        if (_yMode is Av1Constants.DcPred)
        {
            var hasPaletteY = ReadSymbol(Av1CdfLayout.PaletteYMode + (((bsizeCtx * Av1Constants.PaletteYModeContexts) + GetPaletteYModeContext()) * Av1CdfLayout.PaletteYModeSize), Av1CdfLayout.PaletteYModeSize) is not 0;
            if (hasPaletteY)
            {
                _paletteSizeY = ReadSymbol(Av1CdfLayout.PaletteYSize + (bsizeCtx * Av1CdfLayout.PaletteYSizeSize), Av1CdfLayout.PaletteYSizeSize) + 2;
                var colors = _scratch.GetPaletteColors(0);
                var cacheN = GetPaletteCache(0, cache);
                var idx = 0;
                for (var i = 0; i < cacheN && idx < _paletteSizeY; i++)
                {
                    if (ReadLiteral(1) is not 0)
                        colors[idx++] = cache[i];
                }

                if (idx < _paletteSizeY)
                {
                    colors[idx++] = (ushort)ReadLiteral(_bitDepth);
                    if (idx < _paletteSizeY)
                    {
                        var paletteBits = _bitDepth - 3 + ReadLiteral(2);
                        while (idx < _paletteSizeY)
                        {
                            var delta = ReadLiteral(paletteBits) + 1;
                            colors[idx] = (ushort)Math.Clamp(colors[idx - 1] + delta, 0, maxSample);
                            var range = (1 << _bitDepth) - colors[idx] - 1;
                            paletteBits = Math.Min(paletteBits, CeilLog2(range));
                            idx++;
                        }
                    }
                }

                colors[.._paletteSizeY].Sort();
            }
        }

        if (_hasChroma && _uvMode is Av1Constants.DcPred)
        {
            var ctx = _paletteSizeY > 0 ? 1 : 0;
            var hasPaletteUv = ReadSymbol(Av1CdfLayout.PaletteUvMode + (ctx * Av1CdfLayout.PaletteUvModeSize), Av1CdfLayout.PaletteUvModeSize) is not 0;
            if (hasPaletteUv)
            {
                _paletteSizeUv = ReadSymbol(Av1CdfLayout.PaletteUvSize + (bsizeCtx * Av1CdfLayout.PaletteUvSizeSize), Av1CdfLayout.PaletteUvSizeSize) + 2;
                var colorsU = _scratch.GetPaletteColors(1);
                var cacheN = GetPaletteCache(1, cache);
                var idx = 0;
                for (var i = 0; i < cacheN && idx < _paletteSizeUv; i++)
                {
                    if (ReadLiteral(1) is not 0)
                        colorsU[idx++] = cache[i];
                }

                if (idx < _paletteSizeUv)
                {
                    colorsU[idx++] = (ushort)ReadLiteral(_bitDepth);
                    if (idx < _paletteSizeUv)
                    {
                        var paletteBits = _bitDepth - 3 + ReadLiteral(2);
                        while (idx < _paletteSizeUv)
                        {
                            var delta = ReadLiteral(paletteBits);
                            colorsU[idx] = (ushort)Math.Clamp(colorsU[idx - 1] + delta, 0, maxSample);
                            var range = (1 << _bitDepth) - colorsU[idx];
                            paletteBits = Math.Min(paletteBits, CeilLog2(range));
                            idx++;
                        }
                    }
                }

                colorsU[.._paletteSizeUv].Sort();

                var colorsV = _scratch.GetPaletteColors(2);
                if (ReadLiteral(1) is not 0)
                {
                    // delta_encode_palette_colors_v
                    var maxVal = 1 << _bitDepth;
                    var paletteBits = _bitDepth - 4 + ReadLiteral(2);
                    colorsV[0] = (ushort)ReadLiteral(_bitDepth);
                    for (idx = 1; idx < _paletteSizeUv; idx++)
                    {
                        var delta = ReadLiteral(paletteBits);
                        if (delta is not 0 && ReadLiteral(1) is not 0)
                            delta = -delta;

                        var val = colorsV[idx - 1] + delta;
                        if (val < 0)
                            val += maxVal;

                        if (val >= maxVal)
                            val -= maxVal;

                        colorsV[idx] = (ushort)Math.Clamp(val, 0, maxSample);
                    }
                }
                else
                {
                    for (idx = 0; idx < _paletteSizeUv; idx++)
                    {
                        colorsV[idx] = (ushort)ReadLiteral(_bitDepth);
                    }
                }
            }
        }
    }

    // The CDF selection of has_palette_y (section 8.3.2)
    private readonly int GetPaletteYModeContext()
    {
        var ctx = 0;
        if (_availU && (_paletteSizes[MiIndex(_miRow - 1, _miCol)] & 0xF) > 0)
            ctx++;

        if (_availL && (_paletteSizes[MiIndex(_miRow, _miCol - 1)] & 0xF) > 0)
            ctx++;

        return ctx;
    }

    private static int CeilLog2(int x)
    {
        if (x < 2)
            return 0;

        var i = 1;
        var p = 2;
        while (p < x)
        {
            i++;
            p <<= 1;
        }

        return i;
    }

    // get_palette_cache: the sorted union of the palettes of the block above and of the block to the left
    private readonly int GetPaletteCache(int plane, Span<ushort> cache)
    {
        var shift = plane * 4;
        var aboveN = 0;
        if (((_miRow * Av1Constants.MiSize) % 64) is not 0)
            aboveN = (_paletteSizes[MiIndex(_miRow - 1, _miCol)] >> shift) & 0xF;

        var leftN = 0;
        if (_availL)
            leftN = (_paletteSizes[MiIndex(_miRow, _miCol - 1)] >> shift) & 0xF;

        var above = _scratch.AbovePaletteColors.Slice((plane * Av1Constants.PaletteColors * (_miCols + Av1TileScratch.AboveContextMargin)) + (_miCol * Av1Constants.PaletteColors), Av1Constants.PaletteColors);
        var left = _scratch.GetLeftPaletteColors(plane).Slice((_miRow & 31) * Av1Constants.PaletteColors, Av1Constants.PaletteColors);
        var aboveIdx = 0;
        var leftIdx = 0;
        var n = 0;
        while (aboveIdx < aboveN && leftIdx < leftN)
        {
            var aboveC = above[aboveIdx];
            var leftC = left[leftIdx];
            if (leftC < aboveC)
            {
                if (n is 0 || leftC != cache[n - 1])
                    cache[n++] = leftC;

                leftIdx++;
            }
            else
            {
                if (n is 0 || aboveC != cache[n - 1])
                    cache[n++] = aboveC;

                aboveIdx++;
                if (leftC == aboveC)
                    leftIdx++;
            }
        }

        while (aboveIdx < aboveN)
        {
            var val = above[aboveIdx++];
            if (n is 0 || val != cache[n - 1])
                cache[n++] = val;
        }

        while (leftIdx < leftN)
        {
            var val = left[leftIdx++];
            if (n is 0 || val != cache[n - 1])
                cache[n++] = val;
        }

        return n;
    }

    // Section 5.11.49 "Palette tokens syntax"
    private readonly void PaletteTokens()
    {
        if (_paletteSizeY is not 0)
        {
            GetColorMapSize(isLuma: true, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
            ReadColorMap(_scratch.GetColorMap(0), _paletteSizeY, blockWidth, blockHeight, onscreenWidth, onscreenHeight, isLuma: true);
        }

        if (_paletteSizeUv is not 0)
        {
            GetColorMapSize(isLuma: false, out var blockWidth, out var blockHeight, out var onscreenWidth, out var onscreenHeight);
            ReadColorMap(_scratch.GetColorMap(1), _paletteSizeUv, blockWidth, blockHeight, onscreenWidth, onscreenHeight, isLuma: false);
        }
    }

    private readonly void ReadColorMap(Span<byte> colorMap, int paletteSize, int blockWidth, int blockHeight, int onscreenWidth, int onscreenHeight, bool isLuma)
    {
        var cdf = _cdf.Slice(GetPaletteColorCdf(paletteSize, isLuma), Av1Constants.PaletteColorContexts * (paletteSize + 1));
        ReadColors(_symbols, cdf, colorMap, paletteSize, onscreenWidth, onscreenHeight);
        ExtendColorMap(colorMap, blockWidth, blockHeight, onscreenWidth, onscreenHeight);
    }

    // The palette_color_idx symbols, by diagonals, read on a copy of the state of the symbol decoder: a method of its own, whose
    // few live values stay in registers. The color of a symbol is found from the neighbors without the whole color order of
    // GetPaletteColorContext
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ReadColors(Av1SymbolDecoder symbols, Span<ushort> cdf, Span<byte> colorMap, int paletteSize, int width, int height)
    {
        const int Stride = ColorMapStride;

        // The checks of the references below: the positions are the ones of a block of at most 64x64 samples, whose neighbors to
        // the left and above are only read when they are in it, and a context is one of the 5 distributions of the slice
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Stride);
        ref var map = ref colorMap[..(height * Stride)][0];
        ref var distributions = ref cdf.Slice(0, Av1Constants.PaletteColorContexts * (paletteSize + 1))[0];
        map = (byte)symbols.ReadNonSymmetric(paletteSize);
        var adapts = symbols.AdaptsDistributions;
        var state = symbols.Save();
        unsafe
        {
            for (var i = 1; i < height + width - 1; i++)
            {
                var column = Math.Min(i, width - 1);
                var last = Math.Max(0, i - height + 1);

                // The offset of a sample, and the one of the first sample of the diagonal that has no neighbor above (the first
                // row) or to the left (the first column)
                nint offset = ((i - column) * Stride) + column;
                if (column == i)
                {
                    var left = Unsafe.Add(ref map, offset - 1);
                    Unsafe.Add(ref map, offset) = ReadColor1(symbols, ref state, ref distributions, 0, left, paletteSize, adapts);
                    offset += Stride - 1;
                    column--;
                }

                var interior = column - Math.Max(last, 1) + 1;
                uint above = Unsafe.Add(ref map, offset - Stride);
                for (; interior > 0; interior--)
                {
                    uint left = Unsafe.Add(ref map, offset - 1);
                    uint aboveLeft = Unsafe.Add(ref map, offset - Stride - 1);
                    Unsafe.Add(ref map, offset) = left == above && left == aboveLeft
                        ? ReadColor1(symbols, ref state, ref distributions, 4, left, paletteSize, adapts)
                        : ReadColor3(symbols, ref state, ref distributions, left, above, aboveLeft, paletteSize, adapts);

                    // The sample to the left is above the next sample of the diagonal
                    above = left;
                    offset += Stride - 1;
                }

                if (last is 0)
                    Unsafe.Add(ref map, offset) = ReadColor1(symbols, ref state, ref distributions, 0, above, paletteSize, adapts);
            }
        }

        symbols.Restore(state);
    }

    // The color of a sample whose neighbors have one color, in the color order of GetPaletteColorContext: it, then the others
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ReadColor1(Av1SymbolDecoder symbols, ref Av1SymbolDecoder.State state, ref ushort distributions, int context, uint first, int paletteSize, bool adapts)
    {
        var symbol = (uint)symbols.ReadFrequentFirstSymbol(ref state, ref unsafe(Unsafe.Add(ref distributions, context * (paletteSize + 1))), paletteSize, adapts);
        if (symbol is 0)
            return (byte)first;

        symbol--;
        return (byte)(symbol + (symbol >= first ? 1u : 0));
    }

    // The color of a sample whose neighbors have several colors: the ones with a score, then the others in increasing order. The
    // contexts are those of the hashes 6, 7 and 8 of GetPaletteColorContext
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ReadColor3(Av1SymbolDecoder symbols, ref Av1SymbolDecoder.State state, ref ushort distributions, uint left, uint above, uint aboveLeft, int paletteSize, bool adapts)
    {
        uint first;
        uint second;
        var third = uint.MaxValue;
        int context;
        if (left == above)
        {
            (first, second, context) = (left, aboveLeft, 3);
        }
        else if (aboveLeft == above)
        {
            (first, second, context) = (above, left, 2);
        }
        else if (aboveLeft == left)
        {
            (first, second, context) = (left, above, 2);
        }
        else
        {
            (first, second, third, context) = (Math.Min(left, above), Math.Max(left, above), aboveLeft, 1);
        }

        var symbol = (uint)symbols.ReadFrequentFirstSymbol(ref state, ref unsafe(Unsafe.Add(ref distributions, context * (paletteSize + 1))), paletteSize, adapts);
        if (symbol is 0)
            return (byte)first;

        if (symbol is 1)
            return (byte)second;

        symbol -= 2;
        if (context is 1)
        {
            if (symbol is 0)
                return (byte)third;

            symbol--;
        }

        // The color of this index among the ones that have no score: the colors with a score are skipped in increasing order
        var low = Math.Min(first, second);
        var high = Math.Max(first, second);
        if (third < low)
        {
            (third, low, high) = (high, third, low);
        }
        else if (third < high)
        {
            (third, high) = (high, third);
        }

        symbol += symbol >= low ? 1u : 0;
        symbol += symbol >= high ? 1u : 0;
        symbol += symbol >= third ? 1u : 0;
        return (byte)symbol;
    }

    // The colors of the samples of the block that are not in the frame: the ones of the last column and of the last row
    private static void ExtendColorMap(Span<byte> colorMap, int blockWidth, int blockHeight, int onscreenWidth, int onscreenHeight)
    {
        for (var i = 0; i < onscreenHeight; i++)
        {
            var row = colorMap.Slice(i * ColorMapStride, blockWidth);
            row[onscreenWidth..].Fill(row[onscreenWidth - 1]);
        }

        for (var i = onscreenHeight; i < blockHeight; i++)
        {
            colorMap.Slice((onscreenHeight - 1) * ColorMapStride, blockWidth).CopyTo(colorMap[(i * ColorMapStride)..]);
        }
    }

    // The size of the color map of the luma plane (isLuma) or of the chroma planes of the block, and of its part that is
    // in the frame (section 5.11.49)
    private readonly void GetColorMapSize(bool isLuma, out int blockWidth, out int blockHeight, out int onscreenWidth, out int onscreenHeight)
    {
        blockHeight = BlockHeight(_miSize);
        blockWidth = BlockWidth(_miSize);
        onscreenHeight = Math.Min(blockHeight, (_miRows - _miRow) * Av1Constants.MiSize);
        onscreenWidth = Math.Min(blockWidth, (_miCols - _miCol) * Av1Constants.MiSize);
        if (isLuma)
            return;

        blockHeight >>= _subY;
        blockWidth >>= _subX;
        onscreenHeight >>= _subY;
        onscreenWidth >>= _subX;
        if (blockWidth < 4)
        {
            blockWidth += 2;
            onscreenWidth += 2;
        }

        if (blockHeight < 4)
        {
            blockHeight += 2;
            onscreenHeight += 2;
        }
    }

    private static int GetPaletteColorCdf(int paletteSize, bool isLuma) => (paletteSize, isLuma) switch
    {
        (2, true) => Av1CdfLayout.PaletteSize2YColor,
        (3, true) => Av1CdfLayout.PaletteSize3YColor,
        (4, true) => Av1CdfLayout.PaletteSize4YColor,
        (5, true) => Av1CdfLayout.PaletteSize5YColor,
        (6, true) => Av1CdfLayout.PaletteSize6YColor,
        (7, true) => Av1CdfLayout.PaletteSize7YColor,
        (_, true) => Av1CdfLayout.PaletteSize8YColor,
        (2, false) => Av1CdfLayout.PaletteSize2UvColor,
        (3, false) => Av1CdfLayout.PaletteSize3UvColor,
        (4, false) => Av1CdfLayout.PaletteSize4UvColor,
        (5, false) => Av1CdfLayout.PaletteSize5UvColor,
        (6, false) => Av1CdfLayout.PaletteSize6UvColor,
        (7, false) => Av1CdfLayout.PaletteSize7UvColor,
        _ => Av1CdfLayout.PaletteSize8UvColor,
    };

    // Section 5.11.50 "Palette color context function": returns ColorContextHash and fills ColorOrder. The scores are those of
    // the left (2), above (2) and above left (1) neighbors, so at most 3 colors have one: the sort of the specification moves
    // them to the front by decreasing score, the lower color first for equal scores, and leaves the other colors in their order.
    // The cases of the neighbors give the order and the hash ( score0 + 2 * score1 + 2 * score2 ) directly
    internal static int GetPaletteColorContext(ReadOnlySpan<byte> colorMap, int r, int c, Span<byte> colorOrder)
    {
        int first;
        var second = -1;
        var third = -1;
        int hash;
        if (r > 0 && c > 0)
        {
            int left = colorMap[(r * ColorMapStride) + c - 1];
            int above = colorMap[((r - 1) * ColorMapStride) + c];
            int aboveLeft = colorMap[((r - 1) * ColorMapStride) + c - 1];
            if (left == above)
            {
                first = left;
                if (aboveLeft == left)
                {
                    // 5
                    hash = 5;
                }
                else
                {
                    // 4, 1
                    second = aboveLeft;
                    hash = 4 + (2 * 1);
                }
            }
            else if (aboveLeft == above)
            {
                // 3, 2
                first = above;
                second = left;
                hash = 3 + (2 * 2);
            }
            else if (aboveLeft == left)
            {
                // 3, 2
                first = left;
                second = above;
                hash = 3 + (2 * 2);
            }
            else
            {
                // 2, 2, 1
                first = Math.Min(left, above);
                second = Math.Max(left, above);
                third = aboveLeft;
                hash = 2 + (2 * 2) + (2 * 1);
            }
        }
        else if (c > 0)
        {
            first = colorMap[(r * ColorMapStride) + c - 1];
            hash = 2;
        }
        else if (r > 0)
        {
            first = colorMap[((r - 1) * ColorMapStride) + c];
            hash = 2;
        }
        else
        {
            first = -1;
            hash = 0;
        }

        // The colors with a score, then the others in increasing order
        var count = 0;
        if (first >= 0)
            colorOrder[count++] = (byte)first;

        if (second >= 0)
            colorOrder[count++] = (byte)second;

        if (third >= 0)
            colorOrder[count++] = (byte)third;

        for (var i = 0; i < Av1Constants.PaletteColors; i++)
        {
            if (i != first && i != second && i != third)
                colorOrder[count++] = (byte)i;
        }

        return hash;
    }

    // Section 7.11.4 "Palette prediction process"
    private readonly void PredictPalette(Span<ushort> samples, int stride, int plane, int startX, int startY, int x, int y, int txSz)
    {
        var w = Av1Tables.TxWidth[txSz];
        var h = Av1Tables.TxHeight[txSz];
        var palette = _scratch.GetPaletteColors(plane);
        var map = _scratch.GetColorMap(plane is 0 ? 0 : 1);
        for (var i = 0; i < h; i++)
        {
            var row = samples.Slice(((startY + i) * stride) + startX, w);
            var mapRow = map.Slice((((y * 4) + i) * ColorMapStride) + (x * 4), w);
            LookUpColors(mapRow, palette, row);
        }
    }

    /// <summary>Writes the color of each index of <paramref name="indexes"/>, at most 7, in the 8 colors of <paramref name="palette"/>.</summary>
    internal static void LookUpColors(ReadOnlySpan<byte> indexes, ReadOnlySpan<ushort> palette, Span<ushort> destination)
    {
        var j = 0;
        if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian && indexes.Length >= Vector128<ushort>.Count)
        {
            // The bytes of the color n are the bytes 2n and 2n + 1 of the table
            var table = Vector128.Create(palette).AsByte();
            for (; j <= indexes.Length - Vector128<ushort>.Count; j += Vector128<ushort>.Count)
            {
                var positions = (Vector128.WidenLower(Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(indexes[j..])).AsByte()) * 0x0202) + Vector128.Create((ushort)0x0100);
                Vector128.Shuffle(table, positions.AsByte()).AsUInt16().CopyTo(destination[j..]);
            }
        }

        LookUpColorsScalar(indexes[j..], palette, destination[j..]);
    }

    /// <summary>The scalar reference of <see cref="LookUpColors"/>.</summary>
    internal static void LookUpColorsScalar(ReadOnlySpan<byte> indexes, ReadOnlySpan<ushort> palette, Span<ushort> destination)
    {
        for (var j = 0; j < indexes.Length; j++)
        {
            destination[j] = palette[indexes[j]];
        }
    }
}
