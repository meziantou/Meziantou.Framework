using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Finds the shapes of an image that are drawn on a plain background (the letters of a text, the lines of a table, the
/// icons of a user interface), and stores them as the patches of a lossy frame (ISO/IEC 18181-1, sections C.4.5 and K.3).
/// </summary>
/// <remarks>
/// <para>
/// The DCT codes the sharp edges of small shapes badly. The differences between a shape and its background are instead
/// stored in a hidden Modular frame (the atlas), once per different shape, and added to the decoded frame at each place the
/// shape is used. The VarDCT frame is the image without its shapes, which is nearly empty for a page of text.
/// </para>
/// <list type="number">
/// <item><description>
/// The background: the cells of 4x4 pixels of one color, extended to their neighbors of the same color. Images that have few
/// of them, such as photographs, are left after reading a row in eight.
/// </description></item>
/// <item><description>
/// The runs of the rows are connected in regions by a union-find. A small plain region whose color is not the one of a large
/// region is a part of a shape (the inside of a large letter). A plain region inside a shape (the face of a button)
/// belongs to it, and has its own shapes, which are added above it.
/// </description></item>
/// <item><description>
/// The differences of a shape are quantized with a step that depends on the quality, and the ones of a cell are replaced with
/// their mean, so that the atlas has few colors, close to the original ones. The fill of plain regions is exact. Shapes
/// that have the same values are stored once. Regions with smooth variations, such as photographs, stay in the VarDCT frame.
/// </description></item>
/// </list>
/// <para>
/// Every step is linear in the number of pixels, whatever the image is, and the result depends neither on the platform nor on
/// the number of workers.
/// </para>
/// </remarks>
internal sealed class JpegXlPatchEncoder : IDisposable
{
    /// <summary>The reference slot of the atlas: the layers and the animations use the first ones.</summary>
    public const int Slot = 3;

    // A plain region with a smaller bounding box is a background only when a larger one has its color
    private const int MinBackgroundArea = 8192;

    // The bounding box of a shape has at most this number of pixels per pixel of the shape
    private const int MaxSparsity = 32;

    // The most pixels of a shape, plain regions excluded: their colors are kept at the same time
    private const int MaxShapePixels = 1 << 20;

    // A change of luma between two neighbors above this limit is an edge, below it is a smooth variation
    private const float EdgeThreshold = 0.02f;
    private const float MaxSmoothRatio = 0.3f;

    // The quantization steps of the differences for a distance of 1
    private const float StepScale = 8f / 64 / 4.5f;
    private const float MinLumaStep = 1f / 400;
    private const float MinXStep = 1f / 4000;

    // The differences below this number of steps are zero
    private const float MinSteps = 0.1f;

    // The values of the atlas when they are the means of the cells
    private const float FineXStep = 1f / 4096;
    private const float FineStep = 1f / 512;
    private const int MaxMeanColors = 4000;

    private const int AtlasWidth = 256;
    private const int MaxAtlasHeight = 1 << 15;
    private const int MaxHashCollisions = 8;

    private const ulong SolidCell = 1UL << 63;

    private readonly int _width;
    private readonly int _height;
    private readonly PixelFormat _format;
    private readonly int _bytesPerPixel;
    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private readonly float[] _steps = [FineXStep, FineStep, FineStep];
    private readonly List<Shape> _shapes = [];

    // The analysis: released once the shapes are found
    private Av1PooledArray<Run>? _runs;
    private Av1PooledArray<Region>? _regions;
    private Av1PooledArray<int>? _rowStarts;
    private Av1PooledArray<int>? _cells;
    private int _runCount;
    private int _regionCount;
    private int _cellCount;

    // The positions of the shapes, linked from the last one of each shape
    private Av1PooledArray<Use>? _uses;
    private int _useCount;

    // The pixels of the shapes, which are replaced with their background in the VarDCT frame
    private Av1PooledArray<ErasedRun>? _erasedRuns;
    private Av1PooledArray<int>? _erasedRowStarts;

    // The atlas: the index of the color of each pixel
    private Av1PooledArray<int>? _atlas;
    private int[][] _colors = [];
    private int _atlasWidth;
    private int _atlasHeight;

    private JpegXlPatchEncoder(int width, int height, PixelFormat format, AllocationScope scope, CancellationToken cancellationToken)
    {
        _width = width;
        _height = height;
        _format = format;
        _bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        _scope = scope;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Gets the size of the atlas.</summary>
    public Size AtlasSize => new(_atlasWidth, _atlasHeight);

    /// <summary>Finds the shapes of an image.</summary>
    /// <param name="pixels">The image.</param>
    /// <param name="format">Its pixel format.</param>
    /// <param name="createColor">Creates the conversion of its samples to XYB, once the image is known to have a background.</param>
    /// <param name="distance">The Butteraugli distance of the quality.</param>
    /// <param name="scope">The scope of the working memory.</param>
    /// <param name="cancellationToken">The token checked between rows and shapes.</param>
    /// <returns>The shapes, or <see langword="null"/> when patches do not suit the image.</returns>
    public static JpegXlPatchEncoder? TryCreate(PixelStorage pixels, PixelFormat format, Func<JpegXlForwardColor> createColor, float distance, AllocationScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentNullException.ThrowIfNull(createColor);
        ArgumentNullException.ThrowIfNull(scope);
        JpegXlPatchEncoder? owned = null;
        try
        {
            var result = owned = new JpegXlPatchEncoder(pixels.Width, pixels.Height, format, scope, cancellationToken);
            if (!result.IsMostlyPlain(pixels) || !result.FindRuns(pixels))
                return null;

            result.ConnectPlainRuns(pixels);
            result.ConnectShapes();
            result.CreateRegions(pixels);
            result.FindBackgrounds();
            using (var color = createColor())
            {
                if (!result.ExtractShapes(pixels, color, distance) || !result.CreateAtlas())
                    return null;
            }

            result.CreateErasedRuns();
            result.ReleaseAnalysis();
            owned = null;
            return result;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>Replaces the samples of the shapes with the ones of their background.</summary>
    /// <param name="y">The row of the image.</param>
    /// <param name="x">The column of the first sample.</param>
    /// <param name="rowX">The X samples.</param>
    /// <param name="rowY">The Y samples.</param>
    /// <param name="rowB">The B samples.</param>
    public void Erase(int y, int x, Span<float> rowX, Span<float> rowY, Span<float> rowB)
    {
        var starts = _erasedRowStarts!.Span;
        var runs = _erasedRuns!.Span[starts[y]..starts[y + 1]];

        // The first run that ends after the first sample
        var first = 0;
        var last = runs.Length;
        while (first < last)
        {
            var middle = (first + last) >>> 1;
            if (runs[middle].X + runs[middle].Length <= x)
            {
                first = middle + 1;
            }
            else
            {
                last = middle;
            }
        }

        for (; first < runs.Length && runs[first].X < x + rowX.Length; first++)
        {
            ref readonly var run = ref runs[first];
            var start = Math.Max(0, run.X - x);
            var length = Math.Min(rowX.Length, run.X + run.Length - x) - start;
            rowX.Slice(start, length).Fill(run.ColorX);
            rowY.Slice(start, length).Fill(run.ColorY);
            rowB.Slice(start, length).Fill(run.ColorB);
        }
    }

    /// <summary>Writes the sections of the atlas.</summary>
    /// <param name="writer">The writer of the sections.</param>
    /// <param name="sizes">Receives the size of each section.</param>
    /// <param name="hasAlpha">Whether the image has an alpha channel: the one of the atlas is zero.</param>
    /// <param name="effort">The effort of the encoder.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers.</param>
    /// <param name="endSection">Ends a section: pads it and records its size.</param>
    public void EncodeAtlas(LsbBitWriter writer, List<int> sizes, bool hasAlpha, int effort, int maxDegreeOfParallelism, JpegXlLosslessFrameEncoder.EndSection endSection)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(endSection);

        // The LF dequantization, which scales the samples of a Modular XYB frame, is not the default one
        writer.WriteBool(false);
        foreach (var step in _steps)
        {
            writer.WriteF16(step * 128);
        }

        var total = 0;
        using var encoder = new JpegXlLosslessFrameEncoder(_atlasWidth, _atlasHeight, 3, hasAlpha, bitDepth: 8, effort, maxDegreeOfParallelism, Load, _scope, _cancellationToken, settings: JpegXlLosslessFrameEncoder.Settings.GetPatches(effort)) { HasSignedSamples = true };
        encoder.Encode(writer, sizes, ref total, endSection);

        void Load(JpegXlModularImage image, int x, int y, int width, int height)
        {
            var atlas = _atlas!.Span;
            for (var c = 0; c < 3; c++)
            {
                var colors = _colors[c];
                for (var row = 0; row < height; row++)
                {
                    var indexes = atlas.Slice(((y + row) * _atlasWidth) + x, width);
                    var samples = image.Channels[c].GetRow(row);
                    for (var i = 0; i < indexes.Length; i++)
                    {
                        samples[i] = colors[indexes[i]];
                    }
                }
            }

            if (hasAlpha)
            {
                image.Channels[3].Samples.Clear();
            }
        }
    }

    /// <summary>Writes the patch dictionary of the VarDCT frame, at the start of <c>LfGlobal</c>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image, which the patches do not change.</param>
    public void WriteDictionary(LsbBitWriter writer, int extraChannelCount)
    {
        ArgumentNullException.ThrowIfNull(writer);
        using var encoder = new JpegXlEntropyEncoder(JpegXlPatchDictionary.ContextCount, new JpegXlHybridUintConfig(4, 2, 0), _scope, JpegXlEntropyCoding.Smallest);
        encoder.Add(JpegXlPatchDictionary.ContextReferenceCount, (uint)_shapes.Count);
        var uses = _uses!.Span;
        foreach (var shape in _shapes)
        {
            encoder.Add(JpegXlPatchDictionary.ContextReferenceFrame, Slot);
            encoder.Add(JpegXlPatchDictionary.ContextReferencePosition, (uint)shape.AtlasX);
            encoder.Add(JpegXlPatchDictionary.ContextReferencePosition, (uint)shape.AtlasY);
            encoder.Add(JpegXlPatchDictionary.ContextSize, (uint)(shape.Width - 1));
            encoder.Add(JpegXlPatchDictionary.ContextSize, (uint)(shape.Height - 1));
            encoder.Add(JpegXlPatchDictionary.ContextCount2, (uint)(shape.UseCount - 1));

            var previous = uses[shape.FirstUse];
            encoder.Add(JpegXlPatchDictionary.ContextPosition, (uint)previous.X);
            encoder.Add(JpegXlPatchDictionary.ContextPosition, (uint)previous.Y);
            AddBlendings();
            for (var next = previous.Next; next >= 0; next = previous.Next)
            {
                var use = uses[next];
                encoder.Add(JpegXlPatchDictionary.ContextOffset, JpegXlHeaderWriter.PackSigned(use.X - previous.X));
                encoder.Add(JpegXlPatchDictionary.ContextOffset, JpegXlHeaderWriter.PackSigned(use.Y - previous.Y));
                AddBlendings();
                previous = use;
            }
        }

        encoder.Write(writer);

        void AddBlendings()
        {
            encoder.Add(JpegXlPatchDictionary.ContextBlendMode, JpegXlChannelBlending.ModeAdd);
            for (var i = 0; i < extraChannelCount; i++)
            {
                encoder.Add(JpegXlPatchDictionary.ContextBlendMode, JpegXlChannelBlending.ModeNone);
            }
        }
    }

    public void Dispose()
    {
        ReleaseAnalysis();
        _uses?.Dispose();
        _uses = null;
        _erasedRuns?.Dispose();
        _erasedRuns = null;
        _erasedRowStarts?.Dispose();
        _erasedRowStarts = null;
        _atlas?.Dispose();
        _atlas = null;
    }

    private void ReleaseAnalysis()
    {
        _runs?.Dispose();
        _runs = null;
        _regions?.Dispose();
        _regions = null;
        _rowStarts?.Dispose();
        _rowStarts = null;
        _cells?.Dispose();
        _cells = null;
    }

    /// <summary>Gets the color of a pixel, without its alpha.</summary>
    private ulong GetKey(ReadOnlySpan<byte> row, int x)
    {
        var pixel = row.Slice(x * _bytesPerPixel, _bytesPerPixel);
        return _bytesPerPixel switch
        {
            1 => pixel[0],
            2 => BitConverter.ToUInt16(pixel),
            3 => pixel[0] | ((uint)pixel[1] << 8) | ((uint)pixel[2] << 16),
            4 => BitConverter.ToUInt32(pixel) & 0x00FF_FFFF,
            _ => BitConverter.ToUInt64(pixel) & 0x0000_FFFF_FFFF_FFFF,
        };
    }

    private void LoadKeys(ReadOnlySpan<byte> row, Span<ulong> keys)
    {
        switch (_bytesPerPixel)
        {
            case 3:
            {
                var pixels = row[..(keys.Length * 3)];
                for (var x = 0; x < keys.Length; x++)
                {
                    keys[x] = pixels[x * 3] | ((uint)pixels[(x * 3) + 1] << 8) | ((uint)pixels[(x * 3) + 2] << 16);
                }

                break;
            }

            case 4:
            {
                var pixels = unsafe(MemoryMarshal.Cast<byte, uint>(row))[..keys.Length];
                for (var x = 0; x < keys.Length; x++)
                {
                    keys[x] = pixels[x] & 0x00FF_FFFF;
                }

                break;
            }

            default:
                for (var x = 0; x < keys.Length; x++)
                {
                    keys[x] = GetKey(row, x);
                }

                break;
        }
    }

    /// <summary>Sets a bit per pair of equal values.</summary>
    private static void CompareKeys(ReadOnlySpan<ulong> first, ReadOnlySpan<ulong> second, Span<ulong> mask)
    {
        second = second[..first.Length];
        for (var word = 0; word < mask.Length; word++)
        {
            var start = word * 64;
            var end = Math.Min(64, first.Length - start);
            var a = first.Slice(start, end);
            var b = second.Slice(start, end);
            var bits = 0UL;
            for (var i = 0; i < a.Length; i++)
            {
                bits |= (a[i] == b[i] ? 1UL : 0UL) << i;
            }

            mask[word] = bits;
        }
    }

    /// <summary>Gets the first bit of the aligned groups of four pixels that are equal to each other.</summary>
    private static ulong GetPlainCells(ulong left) => (left >> 1) & (left >> 2) & (left >> 3) & 0x1111_1111_1111_1111;

    /// <summary>Determines, from a row in eight, whether a part of the image is plain.</summary>
    private bool IsMostlyPlain(PixelStorage pixels)
    {
        if (_width < 8 || _height < 8)
            return false;

        using var keysRental = Av1PooledArray<ulong>.Rent(_scope, _width + 1L, clear: false);
        using var maskRental = Av1PooledArray<ulong>.Rent(_scope, (_width + 63) / 64, clear: false);
        var keys = keysRental.Span;
        var mask = maskRental.Span;
        long plain = 0;
        long total = 0;
        for (var y = 4; y < _height; y += 8)
        {
            if ((y & 1023) == 4)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            LoadKeys(pixels.GetRowSpanCore(y), keys[1..]);
            keys[0] = ~keys[1];
            CompareKeys(keys[1..], keys[.._width], mask);
            foreach (var bits in mask)
            {
                plain += BitOperations.PopCount(GetPlainCells(bits));
            }

            total += _width / 4;
        }

        return plain * 10 >= total;
    }

    /// <summary>Splits the rows in runs of the background, of one color each, and runs of other pixels.</summary>
    /// <returns><see langword="false"/> when the image has too few plain cells, or too many runs.</returns>
    private bool FindRuns(PixelStorage pixels)
    {
        var words = (_width + 63) / 64;

        // The pixels that are equal to their left neighbor, to the one above, and the ones of the background
        using var leftRental = Av1PooledArray<ulong>.Rent(_scope, (long)words * _height, clear: false);
        using var aboveRental = Av1PooledArray<ulong>.Rent(_scope, (long)words * _height, clear: false);
        using var plainRental = Av1PooledArray<ulong>.Rent(_scope, (long)words * _height);
        var left = leftRental.Span;
        var above = aboveRental.Span;
        var plain = plainRental.Span;
        using (var keysRental = Av1PooledArray<ulong>.Rent(_scope, 2 * (_width + 1L), clear: false))
        {
            var previous = keysRental.Span[..(_width + 1)];
            var current = keysRental.Span[(_width + 1)..];
            above[..words].Clear();
            for (var y = 0; y < _height; y++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                LoadKeys(pixels.GetRowSpanCore(y), current[1..]);
                current[0] = ~current[1];
                CompareKeys(current[1..], current[.._width], left.Slice(y * words, words));
                if (y > 0)
                {
                    CompareKeys(current[1..], previous[1..], above.Slice(y * words, words));
                }

                var swap = previous;
                previous = current;
                current = swap;
            }
        }

        long cellCount = 0;
        for (var y = 0; y + 4 <= _height; y += 4)
        {
            for (var i = 0; i < words; i++)
            {
                var index = (y * words) + i;
                var cells = GetPlainCells(left[index] & left[index + words] & left[index + (2 * words)] & left[index + (3 * words)])
                    & above[index + words] & above[index + (2 * words)] & above[index + (3 * words)];
                cellCount += BitOperations.PopCount(cells);
                cells *= 0xF;
                plain[index] = cells;
                plain[index + words] = cells;
                plain[index + (2 * words)] = cells;
                plain[index + (3 * words)] = cells;
            }
        }

        // A cell has 16 pixels: at least a tenth of the image is plain
        if (cellCount * 160 < (long)_width * _height)
            return false;

        // The background extends to the neighbors of the same color. Two passes reach nearly all of them
        for (var pass = 0; pass < 2; pass++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var y = 0; y < _height; y++)
            {
                var row = plain.Slice(y * words, words);
                if (y > 0)
                {
                    AddNeighbors(row, plain.Slice((y - 1) * words, words), above.Slice(y * words, words));
                }

                ExtendAlongRow(row, left.Slice(y * words, words));
            }

            for (var y = _height - 2; y >= 0; y--)
            {
                var row = plain.Slice(y * words, words);
                AddNeighbors(row, plain.Slice((y + 1) * words, words), above.Slice((y + 1) * words, words));
                ExtendAlongRow(row, left.Slice(y * words, words));
            }
        }

        return CreateRuns(left, plain, words);
    }

    private bool CreateRuns(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> plain, int words)
    {
        var lastMask = ulong.MaxValue >> ((words * 64) - _width);
        long count = _height;
        for (var y = 0; y < _height; y++)
        {
            ulong carry = 0;
            for (var i = 0; i < words; i++)
            {
                count += BitOperations.PopCount(GetStarts(left, plain, (y * words) + i, ref carry, i == 0, i == words - 1, lastMask));
            }
        }

        // Dithering and noise have runs of one or two pixels
        if (count > _height + ((long)_width * _height / 4))
            return false;

        _runs = Av1PooledArray<Run>.Rent(_scope, count, clear: false);
        _rowStarts = Av1PooledArray<int>.Rent(_scope, _height + 1L, clear: false);
        var runs = _runs.Span;
        var rowStarts = _rowStarts.Span;
        for (var y = 0; y < _height; y++)
        {
            rowStarts[y] = _runCount;
            ulong carry = 0;
            var start = 0;
            var isPlain = (plain[y * words] & 1) != 0;
            for (var i = 0; i < words; i++)
            {
                var bits = plain[(y * words) + i];
                var starts = GetStarts(left, plain, (y * words) + i, ref carry, i == 0, i == words - 1, lastMask);
                while (starts != 0)
                {
                    var bit = BitOperations.TrailingZeroCount(starts);
                    starts &= starts - 1;
                    var x = (i * 64) + bit;
                    runs[_runCount] = new Run(start, x - start, y, _runCount, isPlain);
                    _runCount++;
                    start = x;
                    isPlain = ((bits >> bit) & 1) != 0;
                }
            }

            runs[_runCount] = new Run(start, _width - start, y, _runCount, isPlain);
            _runCount++;
        }

        rowStarts[_height] = _runCount;
        return true;

        // A run starts where the background starts or ends, and where its color changes; the first one of a row is implied
        static ulong GetStarts(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> plain, int index, ref ulong carry, bool isFirst, bool isLast, ulong lastMask)
        {
            var bits = plain[index];
            var starts = (bits ^ ((bits << 1) | carry)) | (bits & ~left[index]);
            carry = bits >> 63;
            if (isFirst)
            {
                starts &= ~1UL;
            }

            return isLast ? starts & lastMask : starts;
        }
    }

    private static void AddNeighbors(Span<ulong> row, ReadOnlySpan<ulong> neighbors, ReadOnlySpan<ulong> equal)
    {
        for (var i = 0; i < row.Length; i++)
        {
            row[i] |= neighbors[i] & equal[i];
        }
    }

    /// <summary>Extends the set bits of a row to the pixels that are equal to their neighbor, in both directions.</summary>
    private static void ExtendAlongRow(Span<ulong> row, ReadOnlySpan<ulong> left)
    {
        ulong carry = 0;
        for (var i = 0; i < row.Length; i++)
        {
            var equal = left[i];
            var bits = row[i] | (carry & equal);
            if (bits != 0 && bits != ulong.MaxValue)
            {
                for (var shift = 1; shift < 64; shift <<= 1)
                {
                    bits |= equal & (bits << shift);
                    equal &= equal << shift;
                }
            }

            row[i] = bits;
            carry = bits >> 63;
        }

        carry = 0;
        for (var i = row.Length - 1; i >= 0; i--)
        {
            // The pixels that are equal to their right neighbor
            var equal = (left[i] >> 1) | (i + 1 < row.Length ? left[i + 1] << 63 : 0);
            var bits = row[i] | ((carry << 63) & equal);
            if (bits != 0 && bits != ulong.MaxValue)
            {
                for (var shift = 1; shift < 64; shift <<= 1)
                {
                    bits |= equal & (bits >> shift);
                    equal &= equal >> shift;
                }
            }

            row[i] = bits;
            carry = bits & 1;
        }
    }

    private static int FindRoot(Span<Run> runs, int index)
    {
        while (runs[index].Parent != index)
        {
            index = runs[index].Parent = runs[runs[index].Parent].Parent;
        }

        return index;
    }

    /// <summary>Connects two runs; the root is the first run of the region.</summary>
    private static void Connect(Span<Run> runs, int first, int second)
    {
        first = FindRoot(runs, first);
        second = FindRoot(runs, second);
        if (first < second)
        {
            runs[second].Parent = first;
        }
        else
        {
            runs[first].Parent = second;
        }
    }

    /// <summary>Connects the plain runs of the same color, then marks the small regions whose color is not one of the background as parts of shapes.</summary>
    private void ConnectPlainRuns(PixelStorage pixels)
    {
        var runs = _runs!.Span;
        var rowStarts = _rowStarts!.Span;
        for (var y = 1; y < _height; y++)
        {
            var aboveRow = pixels.GetRowSpanCore(y - 1);
            var row = pixels.GetRowSpanCore(y);
            var a = rowStarts[y - 1];
            var b = rowStarts[y];
            var aEnd = b;
            var bEnd = rowStarts[y + 1];
            while (a < aEnd && b < bEnd)
            {
                if (runs[a].IsPlain && runs[b].IsPlain && GetKey(aboveRow, runs[a].X) == GetKey(row, runs[b].X))
                {
                    Connect(runs, a, b);
                }

                MoveNext(runs, ref a, ref b);
            }
        }

        _cancellationToken.ThrowIfCancellationRequested();
        using var boxesRental = Av1PooledArray<Box>.Rent(_scope, _runCount, clear: false);
        var boxes = boxesRental.Span;
        for (var i = 0; i < _runCount; i++)
        {
            ref var run = ref runs[i];
            if (!run.IsPlain)
                continue;

            var root = FindRoot(runs, i);
            boxes[root] = root == i
                ? new Box(run.X, run.X + run.Length, run.Y + 1)
                : new Box(Math.Min(boxes[root].Left, run.X), Math.Max(boxes[root].Right, run.X + run.Length), run.Y + 1);
        }

        var backgrounds = new HashSet<ulong>();
        for (var i = 0; i < _runCount; i++)
        {
            ref var run = ref runs[i];
            if (run.IsPlain && run.Parent == i && (long)(boxes[i].Right - boxes[i].Left) * (boxes[i].Bottom - run.Y) >= MinBackgroundArea)
            {
                backgrounds.Add(GetKey(pixels.GetRowSpanCore(run.Y), run.X));
            }
        }

        for (var i = 0; i < _runCount; i++)
        {
            ref var run = ref runs[i];
            if (run.IsPlain && !backgrounds.Contains(GetKey(pixels.GetRowSpanCore(run.Y), run.X)))
            {
                // The whole region is marked, as its runs have the same color
                run.IsPlain = false;
                run.IsSolid = true;
                run.Parent = i;
            }
        }
    }

    /// <summary>Moves to the next pair of runs of two rows that share a column.</summary>
    private static void MoveNext(ReadOnlySpan<Run> runs, ref int a, ref int b)
    {
        var aEnd = runs[a].X + runs[a].Length;
        var bEnd = runs[b].X + runs[b].Length;
        if (aEnd <= bEnd)
        {
            a++;
        }

        if (bEnd <= aEnd)
        {
            b++;
        }
    }

    /// <summary>Connects the runs of the shapes that touch each other, corners included.</summary>
    private void ConnectShapes()
    {
        var runs = _runs!.Span;
        var rowStarts = _rowStarts!.Span;
        for (var y = 0; y < _height; y++)
        {
            for (var i = rowStarts[y] + 1; i < rowStarts[y + 1]; i++)
            {
                if (!runs[i - 1].IsPlain && !runs[i].IsPlain)
                {
                    Connect(runs, i - 1, i);
                }
            }

            if (y == 0)
                continue;

            var a = rowStarts[y - 1];
            var b = rowStarts[y];
            var aEnd = b;
            var bEnd = rowStarts[y + 1];
            while (a < aEnd && b < bEnd)
            {
                if (!runs[a].IsPlain && !runs[b].IsPlain)
                {
                    Connect(runs, a, b);
                }
                else if (runs[a].X + runs[a].Length == runs[b].X + runs[b].Length)
                {
                    if (!runs[a].IsPlain && b + 1 < bEnd && !runs[b + 1].IsPlain)
                    {
                        Connect(runs, a, b + 1);
                    }

                    if (!runs[b].IsPlain && a + 1 < aEnd && !runs[a + 1].IsPlain)
                    {
                        Connect(runs, a + 1, b);
                    }
                }

                MoveNext(runs, ref a, ref b);
            }
        }
    }

    /// <summary>Creates the regions from the connected runs: the parent of a run becomes the index of its region.</summary>
    private void CreateRegions(PixelStorage pixels)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var runs = _runs!.Span;
        for (var i = 0; i < _runCount; i++)
        {
            if (runs[i].Parent == i)
            {
                _regionCount++;
            }
        }

        _regions = Av1PooledArray<Region>.Rent(_scope, _regionCount);
        var regions = _regions.Span;
        var count = 0;
        for (var i = 0; i < _runCount; i++)
        {
            ref var run = ref runs[i];

            // Every run points to its root, the first run of the region, before the parents are replaced with the regions
            run.Parent = FindRoot(runs, i);
        }

        for (var i = 0; i < _runCount; i++)
        {
            ref var run = ref runs[i];
            if (run.Parent == i)
            {
                regions[count] = new Region(run, i, GetKey(pixels.GetRowSpanCore(run.Y), run.X));
                run.Parent = count++;
                continue;
            }

            run.Parent = runs[run.Parent].Parent;
            ref var region = ref regions[run.Parent];
            region.Left = Math.Min(region.Left, run.X);
            region.Right = Math.Max(region.Right, run.X + run.Length);
            region.Bottom = run.Y + 1;
            region.PixelCount += run.Length;
            region.SolidPixelCount += run.IsSolid ? run.Length : 0;
            runs[region.LastRun].Next = i;
            region.LastRun = i;
        }
    }

    /// <summary>Finds the background of each shape, and the plain regions that are inside a shape.</summary>
    private void FindBackgrounds()
    {
        var runs = _runs!.Span;
        var regions = _regions!.Span;
        var rowStarts = _rowStarts!.Span;
        for (var pass = 0; pass < 2; pass++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var y = 0; y < _height; y++)
            {
                for (var i = rowStarts[y] + 1; i < rowStarts[y + 1]; i++)
                {
                    AddContact(runs, regions, i - 1, i, 1, pass);
                }

                if (y == 0)
                    continue;

                var a = rowStarts[y - 1];
                var b = rowStarts[y];
                var aEnd = b;
                var bEnd = rowStarts[y + 1];
                while (a < aEnd && b < bEnd)
                {
                    var length = Math.Min(runs[a].X + runs[a].Length, runs[b].X + runs[b].Length) - Math.Max(runs[a].X, runs[b].X);
                    AddContact(runs, regions, a, b, length, pass);
                    MoveNext(runs, ref a, ref b);
                }
            }
        }

        static void AddContact(ReadOnlySpan<Run> runs, Span<Region> regions, int first, int second, int length, int pass)
        {
            if (runs[first].IsPlain == runs[second].IsPlain)
                return;

            var shapeIndex = runs[runs[first].IsPlain ? second : first].Parent;
            var plainIndex = runs[runs[first].IsPlain ? first : second].Parent;
            ref var shape = ref regions[shapeIndex];
            ref var plain = ref regions[plainIndex];
            var isInside = plain.Left > shape.Left && plain.Top > shape.Top && plain.Right < shape.Right && plain.Bottom < shape.Bottom;
            if (pass == 0)
            {
                // The background is the region outside the shape with the longest contact, when it has the majority
                if (isInside)
                    return;

                if (shape.Background == plainIndex)
                {
                    shape.Contact += length;
                }
                else if (shape.Contact >= length)
                {
                    shape.Contact -= length;
                }
                else
                {
                    shape.Contact = length - shape.Contact;
                    shape.Background = plainIndex;
                }
            }
            else if (isInside && plain.Owner < 0 && shape.Background >= 0)
            {
                // The areas of the backgrounds grow from a region to the background of its owner, so that there is no cycle
                ref readonly var background = ref regions[shape.Background];
                if (background.Key != plain.Key && background.Area > plain.Area)
                {
                    plain.Owner = shapeIndex;
                    plain.NextOwned = shape.FirstOwned;
                    shape.FirstOwned = plainIndex;
                }
            }
        }
    }

    /// <summary>Gets the next run of a shape: its own runs, then the ones of the plain regions it owns.</summary>
    private static int GetNextRun(ReadOnlySpan<Run> runs, ReadOnlySpan<Region> regions, int run, ref int owned)
    {
        var next = runs[run].Next;
        if (next < 0 && owned >= 0)
        {
            next = regions[owned].FirstRun;
            owned = regions[owned].NextOwned;
        }

        return next;
    }

    /// <summary>Quantizes the shapes, and finds the ones that are the same.</summary>
    /// <returns><see langword="false"/> when no shape is kept.</returns>
    private bool ExtractShapes(PixelStorage pixels, JpegXlForwardColor color, float distance)
    {
        var lumaStep = Math.Max(StepScale * distance, MinLumaStep);
        var xStep = Math.Max(lumaStep / 8, MinXStep);
        var blueStep = lumaStep * 2;
        var runs = _runs!.Span;
        var regions = _regions!.Span;
        var maxPixels = 0;
        long maxArea = 0;
        var maxTotalArea = 2L * _width * _height;
        var maxShapeCount = 1024 + ((long)_width * _height / 16);
        for (var i = 0; i < _regionCount; i++)
        {
            ref readonly var region = ref regions[i];
            if (IsCandidate(regions, region))
            {
                maxPixels = Math.Max(maxPixels, region.PixelCount - region.SolidPixelCount);
                maxArea = Math.Max(maxArea, region.Area);
            }
        }

        if (maxArea == 0)
            return false;

        using var samplesRental = Av1PooledArray<float>.Rent(_scope, 3L * Math.Max(1, maxPixels), clear: false);
        using var shapeRental = Av1PooledArray<int>.Rent(_scope, maxArea, clear: false);
        _uses = Av1PooledArray<Use>.Rent(_scope, Math.Min(_regionCount, maxShapeCount), clear: false);
        var uses = _uses.Span;
        var palette = new CellPalette();
        var solidColors = new Dictionary<(ulong Background, ulong Color), ulong>();
        var known = new Dictionary<ulong, int>();
        Span<byte> pixel = stackalloc byte[8];
        Span<float> background = stackalloc float[3];
        Span<float> value = stackalloc float[3];
        long totalArea = 0;
        for (var i = 0; i < _regionCount; i++)
        {
            ref var region = ref regions[i];
            if (!IsCandidate(regions, region))
                continue;

            if ((i & 255) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            var area = region.Area;
            totalArea += area;
            if (totalArea > maxTotalArea || _useCount == uses.Length)
                break;

            // The color of the background
            ref readonly var backgroundRun = ref runs[regions[region.Background].FirstRun];
            pixels.GetRowSpanCore(backgroundRun.Y).Slice(backgroundRun.X * _bytesPerPixel, _bytesPerPixel).CopyTo(pixel);
            color.Convert(pixel[.._bytesPerPixel], _format, 0, background[..1], background.Slice(1, 1), background.Slice(2, 1));
            (region.ColorX, region.ColorY, region.ColorB) = (background[0], background[1], background[2]);

            // The differences with the background
            var pixelCount = region.PixelCount - region.SolidPixelCount;
            var samplesX = samplesRental.Span[..pixelCount];
            var samplesY = samplesRental.Span.Slice(pixelCount, pixelCount);
            var samplesB = samplesRental.Span.Slice(pixelCount * 2, pixelCount);
            var position = 0;
            var smoothCount = 0;
            var edgeCount = 0;
            var balanceX = default(ChromaBalance);
            var balanceB = default(ChromaBalance);
            for (var r = region.FirstRun; r >= 0; r = runs[r].Next)
            {
                ref readonly var run = ref runs[r];
                if (run.IsSolid)
                    continue;

                var x = samplesX.Slice(position, run.Length);
                var y = samplesY.Slice(position, run.Length);
                var b = samplesB.Slice(position, run.Length);
                position += run.Length;
                color.Convert(pixels.GetRowSpanCore(run.Y), _format, run.X, x, y, b);
                var previous = 0f;
                for (var k = 0; k < x.Length; k++)
                {
                    x[k] -= background[0];
                    y[k] -= background[1];
                    b[k] = b[k] - background[2] - y[k];
                    var change = Math.Abs(y[k] - previous);
                    previous = y[k];
                    if (change > EdgeThreshold)
                    {
                        edgeCount++;
                    }
                    else if (change > 0)
                    {
                        smoothCount++;
                    }
                }

                balanceX.Add(x);
                balanceB.Add(b);
            }

            if (smoothCount > MaxSmoothRatio * (smoothCount + edgeCount))
                continue;

            var xThreshold = balanceX.GetThreshold();
            var blueThreshold = balanceB.GetThreshold();

            // The cells of the shape
            var width = region.Right - region.Left;
            var cells = shapeRental.Span[..(int)area];
            cells.Clear();
            position = 0;
            var isEmpty = true;
            var owned = region.FirstOwned;
            for (var r = region.FirstRun; r >= 0; r = GetNextRun(runs, regions, r, ref owned))
            {
                ref readonly var run = ref runs[r];
                var target = cells.Slice(((run.Y - region.Top) * width) + run.X - region.Left, run.Length);
                if (run.IsSolid || run.IsPlain)
                {
                    var colors = (Background: regions[region.Background].Key, Color: GetKey(pixels.GetRowSpanCore(run.Y), run.X));
                    if (colors.Background == colors.Color)
                        continue;

                    if (!solidColors.TryGetValue(colors, out var solid))
                    {
                        solid = SolidCell | (uint)solidColors.Count;
                        solidColors.Add(colors, solid);
                        color.Convert(pixels.GetRowSpanCore(run.Y), _format, run.X, value[..1], value.Slice(1, 1), value.Slice(2, 1));
                        var index = palette.GetIndex(solid);
                        palette.Add(index, value[0] - background[0], value[1] - background[1], value[2] - background[2] - (value[1] - background[1]));
                    }

                    target.Fill(palette.GetIndex(solid));
                    isEmpty = false;
                    continue;
                }

                for (var k = 0; k < target.Length; k++, position++)
                {
                    var y = Quantize(samplesY[position], lumaStep, MinSteps);
                    var x = Quantize(samplesX[position], xStep, y == 0 ? MinSteps : xThreshold);
                    var b = Quantize(samplesB[position], blueStep, y == 0 ? MinSteps : blueThreshold);
                    var index = (x | y | b) == 0 ? 0 : palette.GetIndex((ushort)x | ((ulong)(ushort)y << 16) | ((ulong)(ushort)b << 32));
                    target[k] = index;
                    if (index != 0)
                    {
                        isEmpty = false;
                        palette.Add(index, samplesX[position], samplesY[position], samplesB[position]);
                    }
                }
            }

            if (isEmpty)
                continue;

            region.IsKept = true;
            AddUse(known, cells, width, region);
        }

        if (_useCount == 0)
            return false;

        SetColors(palette, xStep, lumaStep);
        return true;

        static bool IsCandidate(ReadOnlySpan<Region> regions, in Region region)
        {
            if (region.IsPlain || region.Background < 0 || region.PixelCount - region.SolidPixelCount > MaxShapePixels)
                return false;

            long pixelCount = region.PixelCount;
            for (var owned = region.FirstOwned; owned >= 0; owned = regions[owned].NextOwned)
            {
                pixelCount += regions[owned].PixelCount;
            }

            return region.Area <= pixelCount * MaxSparsity;
        }
    }

    /// <summary>Quantizes a difference: the ones above the threshold, in steps, are never zero, so that faint lines are kept.</summary>
    private static int Quantize(float value, float step, float threshold)
    {
        var steps = Math.Abs(value) / step;
        if (steps < threshold)
            return 0;

        var quantized = Math.Clamp((int)(steps + 0.5f), 1, short.MaxValue);
        return value < 0 ? -quantized : quantized;
    }

    /// <summary>Adds a use of a shape, which is stored when no previous shape is the same.</summary>
    private void AddUse(Dictionary<ulong, int> known, ReadOnlySpan<int> cells, int width, in Region region)
    {
        var uses = _uses!.Span;
        var hash = 14695981039346656037UL ^ (uint)width;
        foreach (var cell in cells)
        {
            hash = (hash ^ (uint)cell) * 1099511628211UL;
        }

        // The shapes of the same hash follow each other; the ones after the first few are stored again
        Shape? shape = null;
        var hasHash = known.TryGetValue(hash, out var index);
        for (var i = 0; hasHash && i < MaxHashCollisions && index >= 0; i++)
        {
            var candidate = _shapes[index];
            if (candidate.Width == width && _cells!.Span.Slice(candidate.CellStart, candidate.Width * candidate.Height).SequenceEqual(cells))
            {
                shape = candidate;
                break;
            }

            index = candidate.NextSameHash;
        }

        if (shape is null)
        {
            var length = (long)_cellCount + cells.Length;
            if (_cells is null || length > _cells.Length)
            {
                var larger = Av1PooledArray<int>.Rent(_scope, Math.Max(16 * 1024, length + (length / 2)), clear: false);
                _cells?.Span[.._cellCount].CopyTo(larger.Span);
                _cells?.Dispose();
                _cells = larger;
            }

            cells.CopyTo(_cells.Span[_cellCount..]);
            shape = new Shape(width, cells.Length / width, _cellCount, _shapes.Count, hasHash ? known[hash] : -1) { FirstUse = _useCount };
            _cellCount += cells.Length;
            known[hash] = _shapes.Count;
            _shapes.Add(shape);
        }
        else
        {
            uses[shape.LastUse].Next = _useCount;
        }

        uses[_useCount] = new Use(region.Left, region.Top);
        shape.LastUse = _useCount;
        shape.UseCount++;
        _useCount++;
    }

    /// <summary>Computes the values of the colors of the atlas: the mean of each cell, or its quantized value when there are too many of them for a palette.</summary>
    private void SetColors(CellPalette palette, float xStep, float lumaStep)
    {
        var usesMeans = palette.Count <= Math.Min(MaxMeanColors, Math.Max(256, _cellCount / 8));
        if (!usesMeans)
        {
            // The steps are written as half-precision numbers, multiplied by 128
            _steps[0] = (float)(Half)(xStep * 128) / 128;
            _steps[1] = (float)(Half)(lumaStep * 128) / 128;
            _steps[2] = _steps[1];
        }

        _colors = [new int[palette.Count + 1], new int[palette.Count + 1], new int[palette.Count + 1]];
        for (var i = 1; i <= palette.Count; i++)
        {
            // The last channel holds the difference between B and Y, which have the same step
            palette.GetMean(i, out var x, out var y, out var b);
            _colors[0][i] = Round(y / _steps[1]);
            _colors[1][i] = Round(x / _steps[0]);
            _colors[2][i] = Round(b / _steps[2]);
        }

        static int Round(double value) => (int)Math.Clamp(Math.Floor(value + 0.5), -short.MaxValue, short.MaxValue);
    }

    /// <summary>Places the shapes in the atlas, in rows, from the highest to the lowest.</summary>
    private bool CreateAtlas()
    {
        _shapes.Sort((a, b) =>
        {
            var comparison = b.Height.CompareTo(a.Height);
            comparison = comparison != 0 ? comparison : b.Width.CompareTo(a.Width);
            return comparison != 0 ? comparison : a.Index.CompareTo(b.Index);
        });

        _atlasWidth = Math.Max(Math.Min(AtlasWidth, _width), _shapes.Max(shape => shape.Width));
        while (true)
        {
            long x = 0;
            long y = 0;
            var rowHeight = 0;
            foreach (var shape in _shapes)
            {
                if (x + shape.Width > _atlasWidth)
                {
                    x = 0;
                    y += rowHeight;
                    rowHeight = 0;
                }

                shape.AtlasX = (int)x;
                shape.AtlasY = (int)Math.Min(y, int.MaxValue);
                x += shape.Width;
                rowHeight = Math.Max(rowHeight, shape.Height);
            }

            y += rowHeight;
            if (y * _atlasWidth > (long)_width * _height)
                return false;

            _atlasHeight = (int)y;
            if (y <= MaxAtlasHeight || _atlasWidth >= _width)
                break;

            _atlasWidth = Math.Min(_width, _atlasWidth * 2);
        }

        _atlas = Av1PooledArray<int>.Rent(_scope, (long)_atlasWidth * _atlasHeight);
        var atlas = _atlas.Span;
        var cells = _cells!.Span;
        foreach (var shape in _shapes)
        {
            for (var row = 0; row < shape.Height; row++)
            {
                cells.Slice(shape.CellStart + (row * shape.Width), shape.Width).CopyTo(atlas[(((shape.AtlasY + row) * _atlasWidth) + shape.AtlasX)..]);
            }
        }

        return true;
    }

    private void CreateErasedRuns()
    {
        var runs = _runs!.Span;
        var regions = _regions!.Span;
        var rowStarts = _rowStarts!.Span;
        long count = 0;
        for (var i = 0; i < _runCount; i++)
        {
            if (IsErased(regions, regions[runs[i].Parent]))
            {
                count++;
            }
        }

        _erasedRuns = Av1PooledArray<ErasedRun>.Rent(_scope, count, clear: false);
        _erasedRowStarts = Av1PooledArray<int>.Rent(_scope, _height + 1L, clear: false);
        var erased = _erasedRuns.Span;
        var erasedStarts = _erasedRowStarts.Span;
        var position = 0;
        for (var y = 0; y < _height; y++)
        {
            erasedStarts[y] = position;
            for (var i = rowStarts[y]; i < rowStarts[y + 1]; i++)
            {
                ref var region = ref regions[runs[i].Parent];
                if (!IsErased(regions, region))
                    continue;

                // The background of the last shape of the chain: a letter on a button is replaced with what is behind the button
                var shape = region.IsPlain ? region.Owner : runs[i].Parent;
                while (regions[regions[shape].Background].Owner is var owner && owner >= 0 && regions[owner].IsKept)
                {
                    shape = owner;
                }

                // The next run that is on the same background starts from the end of the chain
                if (region.IsPlain)
                {
                    region.Owner = shape;
                }

                ref readonly var last = ref regions[shape];
                erased[position++] = new ErasedRun(runs[i].X, runs[i].Length, last.ColorX, last.ColorY, last.ColorB);
            }
        }

        erasedStarts[_height] = position;

        static bool IsErased(ReadOnlySpan<Region> regions, in Region region)
            => region.IsPlain ? region.Owner >= 0 && regions[region.Owner].IsKept : region.IsKept;
    }

    /// <summary>A run of pixels of a row: of one color, or of a shape.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Run(int x, int length, int y, int parent, bool isPlain)
    {
        public readonly int X = x;
        public readonly int Length = length;
        public readonly int Y = y;

        /// <summary>A run of the same region, or the run itself for the first one; then the index of the region.</summary>
        public int Parent = parent;

        /// <summary>The next run of the region, or -1.</summary>
        public int Next = -1;

        /// <summary>Whether the run belongs to a background.</summary>
        public bool IsPlain = isPlain;

        /// <summary>Whether the run is a part of a shape that has a single color.</summary>
        public bool IsSolid = false;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Box(int Left, int Right, int Bottom);

    /// <summary>A shape, or a plain region.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Region(in Run run, int index, ulong key)
    {
        public readonly ulong Key = key;
        public readonly bool IsPlain = run.IsPlain;
        public readonly int Top = run.Y;
        public readonly int FirstRun = index;
        public int Left = run.X;
        public int Right = run.X + run.Length;
        public int Bottom = run.Y + 1;
        public int LastRun = index;
        public int PixelCount = run.Length;
        public int SolidPixelCount = run.IsSolid ? run.Length : 0;

        /// <summary>The plain region around a shape, or -1.</summary>
        public int Background = -1;
        public int Contact = 0;

        /// <summary>The shape a plain region is inside of, or -1.</summary>
        public int Owner = -1;

        /// <summary>The plain regions inside a shape: a linked list.</summary>
        public int FirstOwned = -1;
        public int NextOwned = -1;

        /// <summary>Whether the shape is stored in the atlas, and the color of its background.</summary>
        public bool IsKept = false;
        public float ColorX = 0;
        public float ColorY = 0;
        public float ColorB = 0;

        public readonly long Area => (long)(Right - Left) * (Bottom - Top);
    }

    /// <summary>A position of a shape, and the index of the next one.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Use(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
        public int Next = -1;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ErasedRun(int X, int Length, float ColorX, float ColorY, float ColorB);

    private sealed class Shape(int width, int height, int cellStart, int index, int nextSameHash)
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public int CellStart { get; } = cellStart;

        public int Index { get; } = index;

        public int NextSameHash { get; } = nextSameHash;

        public int FirstUse { get; init; }

        public int LastUse { get; set; }

        public int UseCount { get; set; }

        public int AtlasX { get; set; }

        public int AtlasY { get; set; }
    }

    /// <summary>
    /// Tells the color fringes of the letters drawn with subpixels, whose colors cancel out along each row, from the colors of
    /// a shape: the faintest fringes are not kept.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private struct ChromaBalance
    {
        private double _balance;
        private double _magnitude;

        /// <summary>Adds a run of differences of a chroma channel.</summary>
        public void Add(ReadOnlySpan<float> samples)
        {
            var sum = 0f;
            var magnitude = 0f;
            foreach (var sample in samples)
            {
                sum += sample;
                magnitude += Math.Abs(sample);
            }

            _balance += Math.Abs(sum);
            _magnitude += magnitude;
        }

        /// <summary>Gets the number of quantization steps below which the differences of the channel are zero.</summary>
        public readonly float GetThreshold() => _balance * 3 < _magnitude ? 0.5f : MinSteps;
    }

    /// <summary>The cells of the quantized differences, numbered from 1, and the sums of the differences of each one.</summary>
    private sealed class CellPalette
    {
        private readonly Dictionary<ulong, int> _indexes = [];
        private readonly List<(double X, double Y, double B, int Count)> _sums = [default];

        // The last cells that were looked up
        private readonly (ulong Cell, int Index)[] _recent = new (ulong, int)[256];

        public int Count => _sums.Count - 1;

        public int GetIndex(ulong cell)
        {
            ref var recent = ref _recent[(int)((cell * 0x9E37_79B9_7F4A_7C15) >> 56)];
            if (recent.Cell == cell && recent.Index != 0)
                return recent.Index;

            if (!_indexes.TryGetValue(cell, out var index))
            {
                index = _sums.Count;
                _indexes.Add(cell, index);
                _sums.Add(default);
            }

            recent = (cell, index);
            return index;
        }

        public void Add(int index, float x, float y, float b)
        {
            ref var sum = ref CollectionsMarshal.AsSpan(_sums)[index];
            sum.X += x;
            sum.Y += y;
            sum.B += b;
            sum.Count++;
        }

        public void GetMean(int index, out double x, out double y, out double b)
        {
            var (sumX, sumY, sumB, count) = _sums[index];
            x = sumX / count;
            y = sumY / count;
            b = sumB / count;
        }
    }
}
