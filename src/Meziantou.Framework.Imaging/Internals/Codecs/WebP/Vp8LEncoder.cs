using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The WebP lossless (VP8L) encoder, written from the WebP Lossless Bitstream specification (the inverse of
/// <see cref="Vp8LDecoder"/>). Every sample is preserved exactly.
/// </summary>
/// <remarks>
/// <para>
/// Tools, by effort (0 fastest to 9 smallest), in <see cref="Vp8LEncoderTools"/> (the alpha plane of a lossy frame keeps
/// earlier choices there):
/// </para>
/// <list type="bullet">
/// <item><description>
/// The transforms (<see cref="Vp8LConfiguration"/>): below effort 3, the color indexing transform for at most 256 colors
/// (sorted color table, pixel bundling for 16 colors or fewer), otherwise the predictor transform on tiles of 64 (effort 0),
/// 32 (effort 1) or 16 pixels (effort 2). From effort 3, candidates (color indexing, color indexing with predicted indexes,
/// the predictor on tiles of 4 to 32 pixels with and without subtract green, subtract green alone) are ranked by encoding
/// them at effort 3 (<see cref="RankConfigurations"/>), each one chosen from the sizes of those before
/// (<see cref="GetNextCandidate"/>); from effort 8 the best one and the best of another kind are encoded, when their sizes are
/// close, and the smaller stream is kept.
/// </description></item>
/// <item><description>
/// Below effort 3, subtract green when it makes the residuals cheaper (<see cref="IsSubtractGreenCheaper"/>). The predictor modes: the
/// select predictor everywhere at effort 0, the best of 4 modes by the sum of absolute residuals at effort 1, then the best
/// of the 14 modes by the cost of the residuals under the statistics of the tiles chosen before
/// (<c>Vp8LEncoder.TransformSearch.cs</c>); from effort 3, the color transform on tiles twice as large (16 pixels at least),
/// its multipliers chosen the same way.
/// </description></item>
/// <item><description>
/// The image data is parsed into literals and LZ77 backward references, within the distance range of the format; the color
/// cache size is chosen among candidates by the estimated entropy of the result. Flat images (half the pixels repeat their
/// left or top neighbor, or the image repeats its tiles) search hash chains (lazy matching from effort 3), and from effort 4 the
/// main image is parsed again to minimize its estimated size under the statistics of the first parse
/// (<c>Vp8LEncoder.CostModel.cs</c>). Other images (photographs) only search the left and top neighbors; the smooth
/// photographs that look flat are found by comparing both parses. From effort 3 the main image can use several prefix code
/// groups selected by an entropy image (<c>Vp8LEncoder.EntropyImage.cs</c>), and from effort 5 it is parsed again with the
/// costs of the group of each tile. Codes are length-limited Huffman codes, from effort 3 chosen with the size of their
/// description (<c>Vp8LEncoder.PrefixCodes.cs</c>).
/// </description></item>
/// </list>
/// <para>
/// Memory (all <see cref="AllocationKind.Temporary"/>, from the writer scope): the ARGB image (transformed in place), the
/// subresolution images, the recorded LZ77 tokens, the output bit stream, during the parses only the hash chains (4 bytes per
/// pixel and a table of up to 1 MiB, when they are searched) and, with a parse with a cost model, the matches of the chains,
/// which replace them, and its arrivals (4 bytes per pixel each), the symbols of the tiles of the entropy image (about 6 bytes per pixel of a photograph), and, while the configurations are
/// ranked, a copy of the image (or of a sample of it) with the state of one encoding into a counting writer. The fixed
/// tables (symbol statistics, color caches, color tables, the slots of the color transform search) are rented from the
/// scope too, so that encoding small images one after the other allocates almost nothing. Each spatial
/// image is parsed once (twice with a cost model); its tokens are replayed for statistics and then emission. A token is one
/// 32-bit word, a backward reference or a run of literals, so the reserve is at most 2 bytes per pixel
/// (<see cref="GetTokenCapacity"/>): 512 MiB at 16,384 x 16,384, within the maximum length of a buffer.
/// </para>
/// </remarks>
internal sealed partial class Vp8LEncoder : IDisposable
{
    private const int MaxLength = 4096;
    private const int MinLength = 3;
    private const int NumLiteralCodes = 256;
    private const int NumLengthCodes = 24;
    private const int NumDistanceCodes = 40;
    private const int MaxDistance = 1048576 - 120;

    // A token is one 32-bit word: the length minus 1 in the high 12 bits (0 for a run of literals), and the distance code
    // minus 1 (1 to 1,048,576) or the number of literals minus 1 (1 to 1,048,576) in the low 20 bits
    private const int TokenLengthShift = 20;
    private const uint TokenValueMask = (1u << TokenLengthShift) - 1;
    private const int MaxLiteralRun = 1 << TokenLengthShift;

    /// <summary>The fewest pixels of a subresolution image that is parsed with a cost model.</summary>
    private const int MinParsedSubImagePixels = 16;

    /// <summary>The pixels <see cref="IsColorCacheUseful"/> looks at.</summary>
    private const int CacheSamplePixels = 1 << 16;

    private static ReadOnlySpan<byte> CodeLengthCodeOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    private readonly AllocationScope _scope;
    private readonly LsbBitWriter _writer;
    private readonly Vp8LEncoderTools _tools;
    private readonly bool _entropyPredictors;
    private readonly CancellationToken _cancellationToken;
    private readonly List<PooledBuffer> _buffers = [];

    /// <summary>Gets a value indicating whether the encoder only measures a configuration (<see cref="RankConfigurations"/>): no entropy image.</summary>
    private bool Ranking { get; init; }

    private Vp8LEncoder(AllocationScope scope, LsbBitWriter writer, Vp8LEncoderTools tools, Vp8LConfiguration configuration, CancellationToken cancellationToken)
    {
        _scope = scope;
        _writer = writer;
        _tools = tools;
        _entropyPredictors = configuration.EntropyPredictors;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Encodes a VP8L bitstream (header included).</summary>
    /// <param name="scope">The scope charged for the working memory.</param>
    /// <param name="writer">The destination.</param>
    /// <param name="argb">The pixels (<c>0xAARRGGBB</c>), modified in place.</param>
    /// <param name="width">The width (1 to 16,384).</param>
    /// <param name="height">The height (1 to 16,384).</param>
    /// <param name="effort">The effort, 0 to 9.</param>
    /// <param name="cancellationToken">Checked between rows and passes.</param>
    /// <param name="configuration">
    /// The transforms; <see langword="null"/> selects the configuration estimated smallest (<see cref="RankConfigurations"/>).
    /// </param>
    public static void Encode(AllocationScope scope, LsbBitWriter writer, Span<uint> argb, int width, int height, int effort, CancellationToken cancellationToken, Vp8LConfiguration? configuration = null)
    {
        var chosen = configuration ?? RankConfigurations(scope, argb, width, height, effort, cancellationToken)[0];
        var alphaIsUsed = false;
        foreach (var pixel in argb)
        {
            if (pixel < 0xFF000000u)
            {
                alphaIsUsed = true;
                break;
            }
        }

        writer.WriteBits(Vp8LDecoder.Signature, 8);
        writer.WriteBits((uint)(width - 1), 14);
        writer.WriteBits((uint)(height - 1), 14);
        writer.WriteBits(alphaIsUsed ? 1u : 0u, 1);
        writer.WriteBits(0, 3);
        using var encoder = new Vp8LEncoder(scope, writer, Vp8LEncoderTools.Create(effort, alphaPlane: false, chosen.Flat), chosen, cancellationToken);
        encoder.EncodeMainImage(argb, width, height, chosen);
    }

    /// <summary>Encodes a headerless image stream of known dimensions (the lossless compression of an <c>ALPH</c> chunk).</summary>
    public static void EncodeImageStream(AllocationScope scope, LsbBitWriter writer, Span<uint> argb, int width, int height, int effort, CancellationToken cancellationToken)
    {
        var configuration = RankConfigurations(scope, argb, width, height, effort, cancellationToken, alphaPlane: true)[0];
        using var encoder = new Vp8LEncoder(scope, writer, Vp8LEncoderTools.Create(effort, alphaPlane: true, configuration.Flat), configuration, cancellationToken);
        encoder.EncodeMainImage(argb, width, height, configuration);
    }

    public void Dispose()
    {
        foreach (var buffer in _buffers)
        {
            buffer.Dispose();
        }

        _buffers.Clear();
    }

    /// <summary>Rents a zeroed buffer released when the encoder is disposed.</summary>
    private Span<uint> RentPixels(long count)
    {
        var buffer = RentScratch(count, out var pixels);
        _buffers.Add(buffer);
        return pixels;
    }

    /// <summary>Rents a zeroed buffer the caller releases.</summary>
    private PooledBuffer RentScratch(long count, out Span<uint> pixels)
    {
        var bytes = count * sizeof(uint);
        if (bytes > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(_scope.Limits);

        var buffer = _scope.Rent((int)Math.Max(bytes, sizeof(uint)), AllocationKind.Temporary, clear: true);
        pixels = unsafe(MemoryMarshal.Cast<byte, uint>(buffer.RawBuffer.AsSpan()))[..(int)count];
        return buffer;
    }

    /// <summary>Rents a zeroed color cache of <c>2^cacheBits</c> entries the caller releases: empty, and no buffer, without a cache.</summary>
    private PooledBuffer? RentColorCache(int cacheBits, out Span<uint> cache)
    {
        if (cacheBits == 0)
        {
            cache = default;
            return null;
        }

        return RentScratch(1L << cacheBits, out cache);
    }

    /// <summary>The number of tokens a parse of <paramref name="pixelCount"/> pixels can record.</summary>
    /// <remarks>
    /// A backward reference covers at least 3 pixels, and runs of literals are merged, so a run is followed by a reference
    /// unless it is the last token or has the maximum length: there are at most (n + 1) / 2 tokens, plus one per 2^20 pixels
    /// for the runs split at the maximum length.
    /// </remarks>
    internal static long GetTokenCapacity(int pixelCount) => ((pixelCount + 1L) / 2) + (pixelCount >> TokenLengthShift);

    private void EncodeMainImage(Span<uint> argb, int width, int height, Vp8LConfiguration configuration)
    {
        if (configuration.Mode is Vp8LTransformMode.Palette or Vp8LTransformMode.PredictedPalette)
        {
            if (!TryBuildPalette(_scope, argb, out var palette))
                throw new InvalidOperationException("The image has more than 256 colors.");

            // Color indexing: the color table (subtraction coded), then the indexes, bundled for 16 colors or fewer (the size
            // of the table sets the bundling); the predictor, when there is one, applies to the bundled indexes
            var size = palette.Length;
            var widthBits = size <= 2 ? 3 : size <= 4 ? 2 : size <= 16 ? 1 : 0;
            _writer.WriteBits(1, 1);
            _writer.WriteBits(3, 2);
            _writer.WriteBits((uint)(size - 1), 8);
            var deltas = RentPixels(size);
            deltas[0] = palette[0];
            for (var i = 1; i < size; i++)
            {
                deltas[i] = SubtractPixels(palette[i], palette[i - 1]);
            }

            EncodeSpatialImage(deltas, size, 1, isMainImage: false);
            var packedWidth = Vp8LDecoder.DivRoundUp(width, widthBits);
            var packed = RentPixels((long)packedWidth * height);
            PackIndexes(argb, width, height, palette, widthBits, packed, packedWidth);
            if (configuration.Mode is Vp8LTransformMode.PredictedPalette)
            {
                ApplyPredictor(packed, packedWidth, height, configuration.TransformBits);
            }

            _writer.WriteBits(0, 1);
            EncodeSpatialImage(packed, packedWidth, height, isMainImage: true);
            return;
        }

        // Subtract green, then spatial prediction, then the color transform (applied in this order, inverted in reverse)
        if (configuration.Mode is not Vp8LTransformMode.Spatial || !_tools.SubtractGreenWhenCheaper || (configuration.SubtractGreen ?? IsSubtractGreenCheaper(argb, width)))
        {
            _writer.WriteBits(1, 1);
            _writer.WriteBits(2, 2);
            Vp8LTransforms.SubtractGreen(argb);
        }

        if (configuration.Mode is Vp8LTransformMode.Spatial)
        {
            ApplyPredictor(argb, width, height, configuration.TransformBits);
            switch (_tools.Color)
            {
                case Vp8LColorSearch.Entropy:
                    ApplyColorTransform(argb, width, height, configuration.TransformBits);
                    break;
                case Vp8LColorSearch.Cost:
                    ApplyColorTransformByCost(argb, width, height, Math.Clamp(configuration.TransformBits + 1, 4, TransformTileBits));
                    break;
            }
        }

        _writer.WriteBits(0, 1);
        EncodeSpatialImage(argb, width, height, isMainImage: true);
    }

    private static bool TryBuildPalette(AllocationScope scope, ReadOnlySpan<uint> argb, out uint[] palette)
    {
        using var tableBuffer = ColorTable.Rent(scope);
        var colors = new ColorTable(tableBuffer);
        var count = AddColors(colors, argb);
        if (count > 256)
        {
            palette = [];
            return false;
        }

        palette = colors.GetColors(count);
        Array.Sort(palette);
        return true;
    }

    /// <summary>Adds the distinct colors of the pixels to an empty table, each with its index, up to 257.</summary>
    /// <returns>The number of colors added: 257 means more than 256.</returns>
    private static int AddColors(ColorTable colors, ReadOnlySpan<uint> argb)
    {
        // A pixel equal to the previous one is skipped (runs are common)
        var count = 0;
        var previous = 0u;
        for (var i = 0; i < argb.Length; i++)
        {
            var pixel = argb[i];
            if (i > 0 && pixel == previous)
                continue;

            previous = pixel;
            if (colors.Add(pixel, count) && ++count > 256)
                break;
        }

        return count;
    }

    /// <summary>An open-addressing table of at most 257 colors and their values, with 1,024 slots, in a buffer of <see cref="Rent"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct ColorTable
    {
        private const int SlotBits = 10;
        private const int SlotCount = 1 << SlotBits;

        // The colors, the values (4 bytes per slot each), then whether each slot is used (1 byte)
        private const int BufferLength = SlotCount * ((sizeof(uint) * 2) + 1);

        private readonly Span<uint> _colors;
        private readonly Span<int> _values;
        private readonly Span<byte> _used;

        /// <summary>Initializes an empty table in a buffer of <see cref="Rent"/>.</summary>
        public ColorTable(PooledBuffer buffer)
        {
            var bytes = buffer.RawBuffer.AsSpan(0, BufferLength);
            _colors = unsafe(MemoryMarshal.Cast<byte, uint>(bytes[..(SlotCount * sizeof(uint))]));
            _values = unsafe(MemoryMarshal.Cast<byte, int>(bytes.Slice(SlotCount * sizeof(uint), SlotCount * sizeof(int))));
            _used = bytes[(SlotCount * sizeof(uint) * 2)..];
        }

        /// <summary>Rents the zeroed buffer of an empty table.</summary>
        public static PooledBuffer Rent(AllocationScope scope) => scope.Rent(BufferLength, AllocationKind.Temporary, clear: true);

        /// <summary>Adds a color with its value.</summary>
        /// <returns><see langword="true"/> when the color was not in the table.</returns>
        public bool Add(uint color, int value)
        {
            var slot = Find(color);
            if (_used[slot] != 0)
                return false;

            _used[slot] = 1;
            _colors[slot] = color;
            _values[slot] = value;
            return true;
        }

        /// <summary>Gets the value of a color of the table.</summary>
        public int GetValue(uint color) => _values[Find(color)];

        public uint[] GetColors(int count)
        {
            var colors = new uint[count];
            var index = 0;
            for (var slot = 0; slot < _used.Length; slot++)
            {
                if (_used[slot] != 0)
                {
                    colors[index++] = _colors[slot];
                }
            }

            return colors;
        }

        // The slot of the color, or the free slot where it would be inserted
        private int Find(uint color)
        {
            var mask = _used.Length - 1;
            var slot = (int)((color * 0x9E3779B1u) >> (32 - SlotBits));
            while (_used[slot] != 0 && _colors[slot] != color)
            {
                slot = (slot + 1) & mask;
            }

            return slot;
        }
    }

    private void PackIndexes(ReadOnlySpan<uint> argb, int width, int height, uint[] palette, int widthBits, Span<uint> packed, int packedWidth)
    {
        using var tableBuffer = ColorTable.Rent(_scope);
        var lookup = new ColorTable(tableBuffer);
        for (var i = 0; i < palette.Length; i++)
        {
            lookup.Add(palette[i], i);
        }

        var previousColor = palette[0];
        var previousIndex = 0;

        var bitsPerIndex = 8 >> widthBits;
        var perPixel = 1 << widthBits;
        for (var y = 0; y < height; y++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var row = argb.Slice(y * width, width);
            var output = packed.Slice(y * packedWidth, packedWidth);
            for (var x = 0; x < packedWidth; x++)
            {
                uint value = 0;
                for (var k = 0; k < perPixel; k++)
                {
                    var source = (x << widthBits) + k;
                    if (source < width)
                    {
                        var color = row[source];
                        if (color != previousColor)
                        {
                            previousColor = color;
                            previousIndex = lookup.GetValue(color);
                        }

                        value |= (uint)previousIndex << (k * bitsPerIndex);
                    }
                }

                output[x] = 0xFF000000u | (value << 8);
            }
        }
    }

    // The largest tiles of the predictor and color transforms: 64x64
    private const int TransformTileBits = 6;

    private void ApplyPredictor(Span<uint> argb, int width, int height, int bits)
    {
        var tilesX = Vp8LDecoder.DivRoundUp(width, bits);
        var tilesY = Vp8LDecoder.DivRoundUp(height, bits);
        var modes = RentPixels((long)tilesX * tilesY);
        if (_tools.Predictor is Vp8LPredictorSearch.AllModesByCost)
        {
            ChoosePredictorsByCost(argb, width, height, bits, tilesX, tilesY, modes);
        }
        else
        {
            ChoosePredictors(argb, width, height, bits, tilesX, tilesY, modes);
        }

        _writer.WriteBits(1, 1);
        _writer.WriteBits(0, 2);
        _writer.WriteBits((uint)(bits - 2), 3);
        EncodeSpatialImage(modes, tilesX, tilesY, isMainImage: false);

        // Residuals from the last row to the first, so that every prediction reads original pixels: a row is computed whole
        // (from its original pixels and the original row above) before it is replaced
        Span<uint> residuals = stackalloc uint[1 << TransformTileBits];
        for (var y = height - 1; y >= 0; y--)
        {
            var row = y * width;
            for (var tx = tilesX - 1; tx >= 0; tx--)
            {
                var x0 = tx << bits;
                var x1 = Math.Min(width, x0 + (1 << bits));
                var mode = (int)((modes[((y >> bits) * tilesX) + tx] >> 8) & 0xF);
                var segment = residuals[..(x1 - x0)];
                PredictionResiduals(argb, width, y, x0, x1, mode, segment);
                segment.CopyTo(argb.Slice(row + x0, x1 - x0));
            }
        }
    }

    /// <summary>Chooses the mode of each tile by the magnitudes (or the entropy) of its residuals (<see cref="Vp8LPredictorSearch"/>).</summary>
    private void ChoosePredictors(ReadOnlySpan<uint> argb, int width, int height, int bits, int tilesX, int tilesY, Span<uint> modes)
    {
        var candidates = _tools.Predictor switch
        {
            Vp8LPredictorSearch.AllModes => 14,
            Vp8LPredictorSearch.FourModes => 4,
            _ => 1,
        };

        var useEntropy = _entropyPredictors;
        Span<int> histogram = useEntropy ? stackalloc int[4 * 256] : default;
        for (var ty = 0; ty < tilesY; ty++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var tx = 0; tx < tilesX; tx++)
            {
                var bestMode = 0;
                var bestCost = double.MaxValue;
                for (var candidate = 0; candidate < candidates; candidate++)
                {
                    var mode = candidates == 14 ? candidate : candidate switch { 0 => 11, 1 => 1, 2 => 2, _ => 12 };
                    if (candidates == 1)
                    {
                        bestMode = mode;
                        break;
                    }

                    var cost = TileCost(argb, width, height, tx, ty, bits, mode, histogram);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestMode = mode;
                    }
                }

                modes[(ty * tilesX) + tx] = 0xFF000000u | ((uint)bestMode << 8);
            }
        }
    }

    private static uint Predict(ReadOnlySpan<uint> argb, int width, int x, int y, int mode)
    {
        var index = (y * width) + x;
        if (y == 0)
            return x == 0 ? Vp8LTransforms.Black : argb[index - 1];

        if (x == 0)
            return argb[index - width];

        return Vp8LTransforms.Predict(mode, argb[index - 1], argb[index - width], argb[index - width + 1], argb[index - width - 1]);
    }

    /// <summary>
    /// The cost of predicting a tile with a mode: the entropy of the residual components when <paramref name="histogram"/> is
    /// given (4 x 256 entries), otherwise the sum of their magnitudes. The residuals of each row are computed 4 at a time.
    /// </summary>
    internal static double TileCost(ReadOnlySpan<uint> argb, int width, int height, int tx, int ty, int bits, int mode, Span<int> histogram)
    {
        var x0 = tx << bits;
        var y0 = ty << bits;
        var x1 = Math.Min(width, x0 + (1 << bits));
        var y1 = Math.Min(height, y0 + (1 << bits));
        if (!histogram.IsEmpty)
        {
            histogram.Clear();
        }

        Span<uint> residuals = stackalloc uint[1 << TransformTileBits];
        residuals = residuals[..(x1 - x0)];
        long sum = 0;
        for (var y = y0; y < y1; y++)
        {
            PredictionResiduals(argb, width, y, x0, x1, mode, residuals);
            if (histogram.IsEmpty)
            {
                sum += MagnitudeSum(residuals);
            }
            else
            {
                foreach (var residual in residuals)
                {
                    histogram[(int)(residual & 0xFF)]++;
                    histogram[256 + (int)((residual >> 8) & 0xFF)]++;
                    histogram[512 + (int)((residual >> 16) & 0xFF)]++;
                    histogram[768 + (int)(residual >> 24)]++;
                }
            }
        }

        if (histogram.IsEmpty)
            return sum;

        var count = (x1 - x0) * (y1 - y0);
        return Entropy(histogram[..256], count) + Entropy(histogram.Slice(256, 256), count) + Entropy(histogram.Slice(512, 256), count) + Entropy(histogram.Slice(768, 256), count);
    }

    /// <summary>The sum of the magnitudes of the signed components of residuals.</summary>
    private static long MagnitudeSum(ReadOnlySpan<uint> residuals)
    {
        long sum = 0;
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            // Byte magnitudes (|-128| is 128 as a byte), then the 4 bytes of each lane added: at most 1020 per lane
            var total = Vector128<uint>.Zero;
            var lowBytes = Vector128.Create(0x00FF00FFu);
            for (; i <= residuals.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                var magnitudes = Vector128.Abs(Vector128.Create(residuals.Slice(i, Vector128<uint>.Count)).AsSByte()).AsUInt32();
                var pairs = (magnitudes & lowBytes) + (Vector128.ShiftRightLogical(magnitudes, 8) & lowBytes);
                total += (pairs & Vector128.Create(0xFFFFu)) + Vector128.ShiftRightLogical(pairs, 16);
            }

            sum = Vector128.Sum(total);
        }

        for (; i < residuals.Length; i++)
        {
            var residual = residuals[i];
            sum += Math.Abs((int)(sbyte)residual) + Math.Abs((int)(sbyte)(residual >> 8)) + Math.Abs((int)(sbyte)(residual >> 16)) + Math.Abs((int)(sbyte)(residual >> 24));
        }

        return sum;
    }

    /// <summary>
    /// Computes the residuals of the pixels <paramref name="x0"/> to <paramref name="x1"/> of row <paramref name="y"/> predicted
    /// with a mode from the (original) pixels: the first row predicts from the left (black for the first pixel), the first
    /// column from the top. Pixels that are not on the first row or column are computed 4 at a time.
    /// </summary>
    internal static void PredictionResiduals(ReadOnlySpan<uint> argb, int width, int y, int x0, int x1, int mode, Span<uint> residuals)
    {
        var row = y * width;
        var x = x0;
        if (y > 0 && Vector128.IsHardwareAccelerated)
        {
            if (x == 0)
            {
                residuals[0] = SubtractPixels(argb[row], argb[row - width]);
                x = 1;
            }

            for (; x <= x1 - Vector128<uint>.Count; x += Vector128<uint>.Count)
            {
                var index = row + x;
                var current = Vector128.Create(argb.Slice(index, Vector128<uint>.Count));
                var left = Vector128.Create(argb.Slice(index - 1, Vector128<uint>.Count));
                var top = Vector128.Create(argb.Slice(index - width, Vector128<uint>.Count));
                var topRight = Vector128.Create(argb.Slice(index - width + 1, Vector128<uint>.Count));
                var topLeft = Vector128.Create(argb.Slice(index - width - 1, Vector128<uint>.Count));
                var prediction = PredictVector(mode, left, top, topRight, topLeft);
                (current.AsByte() - prediction.AsByte()).AsUInt32().CopyTo(residuals.Slice(x - x0, Vector128<uint>.Count));
            }
        }

        for (; x < x1; x++)
        {
            residuals[x - x0] = SubtractPixels(argb[row + x], Predict(argb, width, x, y, mode));
        }
    }

    /// <summary>The scalar reference of <see cref="PredictionResiduals"/>.</summary>
    internal static void PredictionResidualsScalar(ReadOnlySpan<uint> argb, int width, int y, int x0, int x1, int mode, Span<uint> residuals)
    {
        for (var x = x0; x < x1; x++)
        {
            residuals[x - x0] = SubtractPixels(argb[(y * width) + x], Predict(argb, width, x, y, mode));
        }
    }

    // Vp8LTransforms.Predict for 4 pixels: the same formulas in 32-bit lanes (averages), bytes (select distances) and 16-bit
    // lanes (clamped sums)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> PredictVector(int mode, Vector128<uint> left, Vector128<uint> top, Vector128<uint> topRight, Vector128<uint> topLeft)
    {
        switch (mode)
        {
            case 1:
                return left;
            case 2:
                return top;
            case 3:
                return topRight;
            case 4:
                return topLeft;
            case 5:
                return Average2(Average2(left, topRight), top);
            case 6:
                return Average2(left, topLeft);
            case 7:
                return Average2(left, top);
            case 8:
                return Average2(topLeft, top);
            case 9:
                return Average2(top, topRight);
            case 10:
                return Average2(Average2(left, topLeft), Average2(top, topRight));
            case 11:
            {
                // Select: left when the distance sum |T - TL| is below |L - TL|, otherwise top
                var distanceToLeft = ComponentDistance(top, topLeft);
                var distanceToTop = ComponentDistance(left, topLeft);
                return Vector128.ConditionalSelect(Vector128.LessThan(distanceToLeft, distanceToTop), left, top);
            }

            case 12:
                return ClampedSum(left, top, topLeft);
            case 13:
                return ClampedHalfSum(Average2(left, top), topLeft);
            default:
                return Vector128.Create(Vp8LTransforms.Black);
        }

        static Vector128<uint> Average2(Vector128<uint> a, Vector128<uint> b) => Vector128.ShiftRightLogical((a ^ b) & Vector128.Create(0xFEFEFEFEu), 1) + (a & b);

        static Vector128<uint> ComponentDistance(Vector128<uint> a, Vector128<uint> b)
        {
            var differences = Vector128.Max(a.AsByte(), b.AsByte()) - Vector128.Min(a.AsByte(), b.AsByte());
            var lowBytes = Vector128.Create(0x00FF00FFu);
            var pairs = (differences.AsUInt32() & lowBytes) + (Vector128.ShiftRightLogical(differences.AsUInt32(), 8) & lowBytes);
            return (pairs & Vector128.Create(0xFFFFu)) + Vector128.ShiftRightLogical(pairs, 16);
        }

        // a + b - c per component, clamped to 0-255
        static Vector128<uint> ClampedSum(Vector128<uint> a, Vector128<uint> b, Vector128<uint> c)
        {
            var low = (Widen(a, upper: false) + Widen(b, upper: false)) - Widen(c, upper: false);
            var high = (Widen(a, upper: true) + Widen(b, upper: true)) - Widen(c, upper: true);
            return Narrow(low, high);
        }

        // a + (a - b) / 2 per component (the division truncates toward zero), clamped to 0-255
        static Vector128<uint> ClampedHalfSum(Vector128<uint> a, Vector128<uint> b)
        {
            return Narrow(Half(Widen(a, upper: false), Widen(b, upper: false)), Half(Widen(a, upper: true), Widen(b, upper: true)));

            static Vector128<short> Half(Vector128<short> a, Vector128<short> b)
            {
                var difference = a - b;
                var quotient = Vector128.ShiftRightArithmetic(difference + (Vector128.ShiftRightLogical(difference.AsUInt16(), 15).AsInt16()), 1);
                return a + quotient;
            }
        }

        static Vector128<short> Widen(Vector128<uint> value, bool upper) => (upper ? Vector128.WidenUpper(value.AsByte()) : Vector128.WidenLower(value.AsByte())).AsInt16();

        static Vector128<uint> Narrow(Vector128<short> low, Vector128<short> high)
        {
            var zero = Vector128<short>.Zero;
            var max = Vector128.Create((short)255);
            return Vector128.Narrow(Vector128.Min(Vector128.Max(low, zero), max).AsUInt16(), Vector128.Min(Vector128.Max(high, zero), max).AsUInt16()).AsUInt32();
        }
    }

    /// <summary>The scalar reference of <see cref="TileCost"/>.</summary>
    internal static double TileCostScalar(ReadOnlySpan<uint> argb, int width, int height, int tx, int ty, int bits, int mode, Span<int> histogram)
    {
        var x0 = tx << bits;
        var y0 = ty << bits;
        var x1 = Math.Min(width, x0 + (1 << bits));
        var y1 = Math.Min(height, y0 + (1 << bits));
        if (!histogram.IsEmpty)
        {
            histogram.Clear();
        }

        long sum = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var residual = SubtractPixels(argb[(y * width) + x], Predict(argb, width, x, y, mode));
                if (histogram.IsEmpty)
                {
                    sum += Math.Abs((int)(sbyte)residual) + Math.Abs((int)(sbyte)(residual >> 8)) + Math.Abs((int)(sbyte)(residual >> 16)) + Math.Abs((int)(sbyte)(residual >> 24));
                }
                else
                {
                    histogram[(int)(residual & 0xFF)]++;
                    histogram[256 + (int)((residual >> 8) & 0xFF)]++;
                    histogram[512 + (int)((residual >> 16) & 0xFF)]++;
                    histogram[768 + (int)(residual >> 24)]++;
                }
            }
        }

        if (histogram.IsEmpty)
            return sum;

        var count = (x1 - x0) * (y1 - y0);
        return Entropy(histogram[..256], count) + Entropy(histogram.Slice(256, 256), count) + Entropy(histogram.Slice(512, 256), count) + Entropy(histogram.Slice(768, 256), count);
    }

    private void ApplyColorTransform(Span<uint> argb, int width, int height, int bits)
    {
        var tilesX = Vp8LDecoder.DivRoundUp(width, bits);
        var tilesY = Vp8LDecoder.DivRoundUp(height, bits);
        var elements = RentPixels((long)tilesX * tilesY);

        // One zeroed buffer: the slots of the pairs (left zero), the histograms, then the channels of a tile and its pairs. A
        // tile holds at most 2^bits x 2^bits pixels, fewer in a smaller image
        var tilePixels = Math.Min(1 << bits, width) * Math.Min(1 << bits, height);
        var histogramLength = (ElementSearch.Lanes * 256) + 256;
        using var scratch = _scope.Rent((ElementSearchState.SlotCount * sizeof(ushort)) + ((histogramLength + (6 * tilePixels)) * sizeof(int)), AllocationKind.Temporary, clear: true);
        var scratchBytes = scratch.RawBuffer.AsSpan();
        var slots = unsafe(MemoryMarshal.Cast<byte, ushort>(scratchBytes))[..ElementSearchState.SlotCount];
        var ints = unsafe(MemoryMarshal.Cast<byte, int>(scratchBytes[(ElementSearchState.SlotCount * sizeof(ushort))..]));
        var histogram = ints[..(ElementSearch.Lanes * 256)];
        var fixedHistogram = ints.Slice(ElementSearch.Lanes * 256, 256);
        var green = ints.Slice(histogramLength, tilePixels);
        var red = ints.Slice(histogramLength + tilePixels, tilePixels);
        var blue = ints.Slice(histogramLength + (2 * tilePixels), tilePixels);
        var search = new ElementSearchState(ints.Slice(histogramLength + (3 * tilePixels), tilePixels), ints.Slice(histogramLength + (4 * tilePixels), tilePixels), ints.Slice(histogramLength + (5 * tilePixels), tilePixels), slots);
        for (var ty = 0; ty < tilesY; ty++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var tx = 0; tx < tilesX; tx++)
            {
                var x0 = tx << bits;
                var y0 = ty << bits;
                var x1 = Math.Min(width, x0 + (1 << bits));
                var y1 = Math.Min(height, y0 + (1 << bits));
                var count = 0;
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        var pixel = argb[(y * width) + x];
                        green[count] = (sbyte)(pixel >> 8);
                        red[count] = (int)((pixel >> 16) & 0xFF);
                        blue[count] = (int)(pixel & 0xFF);
                        count++;
                    }
                }

                // Green to red first (red only depends on it), then green to blue, then red to blue on the result
                var greenToRed = SearchColorElement(red[..count], green[..count], histogram, fixedHistogram, search);
                var greenToBlue = SearchColorElement(blue[..count], green[..count], histogram, fixedHistogram, search);
                for (var i = 0; i < count; i++)
                {
                    blue[i] = (blue[i] - Vp8LTransforms.ColorTransformDelta(greenToBlue, (sbyte)green[i])) & 0xFF;
                    red[i] = (sbyte)red[i];
                }

                var redToBlue = SearchColorElement(blue[..count], red[..count], histogram, fixedHistogram, search);
                elements[(ty * tilesX) + tx] = 0xFF000000u | ((uint)(byte)redToBlue << 16) | ((uint)(byte)greenToBlue << 8) | (byte)greenToRed;
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        argb[(y * width) + x] = Vp8LTransforms.ForwardColorTransform(argb[(y * width) + x], greenToRed, greenToBlue, redToBlue);
                    }
                }
            }
        }

        _writer.WriteBits(1, 1);
        _writer.WriteBits(1, 2);
        _writer.WriteBits((uint)(bits - 2), 3);
        EncodeSpatialImage(elements, tilesX, tilesY, isMainImage: false);
    }

    /// <summary>
    /// Chooses the multiplier <c>t</c> minimizing the entropy of <c>(value - ((t * multiplier) &gt;&gt; 5)) &amp; 0xFF</c>
    /// (the color transform of one channel by one signed channel): a coarse search, then a refinement around the best value;
    /// ties keep the value searched first (zero first).
    /// </summary>
    private static sbyte SearchColorElement(ReadOnlySpan<int> values, ReadOnlySpan<int> multipliers, Span<int> histogram, Span<int> fixedHistogram, ElementSearchState state)
    {
        // The values whose multiplier is zero fall in the same bin whatever t: they are counted once, and every candidate
        // starts from their histogram. The others are counted once per distinct (value, multiplier) pair, with its number of
        // occurrences (the counts, hence the costs, are the ones of counting every value)
        fixedHistogram.Clear();
        multipliers = multipliers[..values.Length];
        var movingValues = state.Values;
        var movingMultipliers = state.Multipliers;
        var movingCounts = state.Counts;
        var slots = state.Slots;
        var moving = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var value = values[i] & 0xFF;
            var multiplier = multipliers[i];
            if (multiplier == 0)
            {
                fixedHistogram[value]++;
                continue;
            }

            var key = value | ((multiplier & 0xFF) << 8);
            var slot = slots[key];
            if (slot == 0)
            {
                movingValues[moving] = value;
                movingMultipliers[moving] = multiplier;
                movingCounts[moving] = 1;
                slots[key] = (ushort)++moving;
            }
            else
            {
                movingCounts[slot - 1]++;
            }
        }

        for (var i = 0; i < moving; i++)
        {
            slots[movingValues[i] | ((movingMultipliers[i] & 0xFF) << 8)] = 0;
        }

        var search = new ElementSearch(movingValues[..moving], movingMultipliers[..moving], movingCounts[..moving], fixedHistogram, histogram, values.Length);
        var best = 0;
        var bestCost = search.Cost(0);
        for (var t = -96; t <= 96; t += 8)
        {
            if (t == 0)
                continue;

            var cost = search.Cost(t);
            if (cost < bestCost)
            {
                bestCost = cost;
                best = t;
            }
        }

        var center = best;
        for (var t = center - 7; t <= center + 7; t++)
        {
            if (t == center || t is < -128 or > 127)
                continue;

            var cost = search.Cost(t);
            if (cost < bestCost)
            {
                bestCost = cost;
                best = t;
            }
        }

        return (sbyte)best;
    }

    /// <summary>The distinct (value, multiplier) pairs of a channel of a tile, with their number of occurrences.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct ElementSearchState(Span<int> values, Span<int> multipliers, Span<int> counts, Span<ushort> slots)
    {
        /// <summary>The number of slots: one per pair of a byte value and a byte multiplier.</summary>
        public const int SlotCount = 1 << 16;

        public Span<int> Values { get; } = values;

        public Span<int> Multipliers { get; } = multipliers;

        public Span<int> Counts { get; } = counts;

        /// <summary>Gets the index plus one of each pair (the value in the low byte, the multiplier in the high byte), zero when absent; left zero.</summary>
        public Span<ushort> Slots { get; } = slots;
    }

    /// <summary>The cost of the values of a channel transformed by <c>t</c>: the zero-multiplier histogram plus the other values.</summary>
    /// <remarks>
    /// The distinct values are counted in <see cref="Lanes"/> interleaved histograms (consecutive values often fall in the same
    /// bin: one histogram would make every increment wait for the previous one), added bin by bin for the entropy.
    /// </remarks>
    private readonly ref struct ElementSearch(ReadOnlySpan<int> values, ReadOnlySpan<int> multipliers, ReadOnlySpan<int> counts, ReadOnlySpan<int> fixedHistogram, Span<int> histograms, int count)
    {
        public const int Lanes = 4;

        private readonly ReadOnlySpan<int> _values = values;
        private readonly ReadOnlySpan<int> _multipliers = multipliers;
        private readonly ReadOnlySpan<int> _counts = counts;
        private readonly ReadOnlySpan<int> _fixedHistogram = fixedHistogram;
        private readonly Span<int> _histograms = histograms;

        public double Cost(int t)
        {
            // The histograms are zero on entry, and left zero
            var samples = _values;
            var factors = _multipliers[..samples.Length];
            var weights = _counts[..samples.Length];
            var h1 = _histograms.Slice(256, 256);
            var h2 = _histograms.Slice(512, 256);
            var h3 = _histograms.Slice(768, 256);
            var h0 = _histograms.Slice(0, 256);
            var i = 0;
            for (; i <= samples.Length - Lanes; i += Lanes)
            {
                h0[(samples[i] - ((t * factors[i]) >> 5)) & 0xFF] += weights[i];
                h1[(samples[i + 1] - ((t * factors[i + 1]) >> 5)) & 0xFF] += weights[i + 1];
                h2[(samples[i + 2] - ((t * factors[i + 2]) >> 5)) & 0xFF] += weights[i + 2];
                h3[(samples[i + 3] - ((t * factors[i + 3]) >> 5)) & 0xFF] += weights[i + 3];
            }

            for (; i < samples.Length; i++)
            {
                h0[(samples[i] - ((t * factors[i]) >> 5)) & 0xFF] += weights[i];
            }

            // The entropy of the summed histogram, bin by bin in order (as Entropy)
            var cost = count * Log2Count(count);
            var fixedCounts = _fixedHistogram[..256];
            for (var bin = 0; bin < 256; bin++)
            {
                var value = fixedCounts[bin] + h0[bin] + h1[bin] + h2[bin] + h3[bin];
                h0[bin] = 0;
                h1[bin] = 0;
                h2[bin] = 0;
                h3[bin] = 0;
                if (value > 1)
                {
                    cost -= value * Log2Count(value);
                }
            }

            return cost;
        }
    }

    /// <summary>The Shannon cost in bits of the symbols of <paramref name="histogram"/> (<paramref name="count"/> in total).</summary>
    private static double Entropy(ReadOnlySpan<int> histogram, int count)
    {
        // sum(n log2(count / n)) = count log2(count) - sum(n log2(n))
        var cost = count * Log2Count(count);
        foreach (var value in histogram)
        {
            if (value > 1)
            {
                cost -= value * Log2Count(value);
            }
        }

        return cost;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Log2Count(int value) => (uint)value < (uint)Log2Table.Length ? Log2Table[value] : Math.Log2(value);

    private static readonly double[] Log2Table = CreateLog2Table();

    private static double[] CreateLog2Table()
    {
        var table = new double[4096];
        for (var i = 1; i < table.Length; i++)
        {
            table[i] = Math.Log2(i);
        }

        return table;
    }

    /// <summary>
    /// Writes a spatially coded image: the color cache information, the meta prefix codes (main image only: an entropy image
    /// when it is estimated smaller than one group), the prefix code groups and the LZ77-coded pixels.
    /// </summary>
    private void EncodeSpatialImage(ReadOnlySpan<uint> pixels, int width, int height, bool isMainImage)
    {
        var candidates = isMainImage ? _tools.CacheBits : [0];
        var statistics = new Statistics[candidates.Length];
        try
        {
            for (var i = 0; i < candidates.Length; i++)
            {
                statistics[i] = new Statistics(_scope, candidates[i]);
            }

            EncodeSpatialImage(pixels, width, height, isMainImage, statistics);
        }
        finally
        {
            foreach (var item in statistics)
            {
                item?.Dispose();
            }
        }
    }

    /// <summary>Writes a spatially coded image with the statistics of each candidate color cache size (zero on entry).</summary>
    private void EncodeSpatialImage(ReadOnlySpan<uint> pixels, int width, int height, bool isMainImage, Statistics[] statistics)
    {
        // The parse is recorded once, then replayed for the statistics and for the output. The hash chains of the main image
        // are only needed by the parses: they are released before the output grows (and not built when the parses only try
        // the left and top neighbors). A subresolution image is small: its tokens, hash chains and prefix codes share one buffer
        var parseSubImage = !isMainImage && !Ranking && _tools.ParseSubImagesByCost && pixels.Length >= MinParsedSubImagePixels;
        var linkTriples = isMainImage ? _tools.CostModelRounds > 0 || (_tools.GroupCostRounds > 0 && !Ranking) : parseSubImage;
        var hashBits = Math.Clamp(BitOperations.Log2((uint)Math.Max(pixels.Length, 1)) + 1, 8, 18);
        var tokenCapacity = GetTokenCapacity(pixels.Length);
        var chainLength = linkTriples || _tools.MatcherChainDepth > 0 ? (1L << hashBits) + Math.Max(pixels.Length, 1) : 0;
        var codeWords = isMainImage ? 0 : ((HistogramSize(0) * (sizeof(ushort) + 1)) + 3) / sizeof(uint);
        using var tokenBuffer = RentScratch(tokenCapacity + (isMainImage ? 0 : chainLength + codeWords), out var tokenArea);
        var tokens = tokenArea[..(int)tokenCapacity];
        var codeArea = isMainImage ? default : unsafe(MemoryMarshal.AsBytes(tokenArea[(int)(tokenCapacity + chainLength)..]));
        PooledBuffer? headBuffer = null;
        PooledBuffer? chainBuffer = null;
        PooledBuffer? matchBuffer = null;
        Statistics? parsedStatistics = null;
        EntropyImagePlan? plan = null;
        var seedLiterals = _tools.SeedLiterals;
        try
        {
            Span<uint> head = default;
            Span<uint> previous = default;
            if (chainLength != 0 && isMainImage)
            {
                headBuffer = RentScratch(1L << hashBits, out head);
                chainBuffer = RentScratch(Math.Max(pixels.Length, 1), out previous);
            }
            else if (chainLength != 0)
            {
                var chains = tokenArea.Slice((int)tokenCapacity, (int)chainLength);
                head = chains[..(1 << hashBits)];
                previous = chains[(1 << hashBits)..];
            }

            // The second parse searches the chains at almost every pixel: they are linked by triples of pixels first
            if (linkTriples)
            {
                LinkTriples(pixels, hashBits, head, previous, Math.Max(_tools.MatcherChainDepth, _tools.CostModelChainDepth));
            }

            var tokenCount = new Matcher(this, pixels, width, hashBits, head, previous, linkTriples).Parse(tokens);
            headBuffer?.Dispose();
            headBuffer = null;
            if (isMainImage && _tools.SeedLiterals && statistics.Length > 2 && !IsColorCacheUseful(pixels, tokens[..tokenCount]))
            {
                // Only the array is replaced: the caller releases all the statistics
                statistics = [statistics[0]];
            }

            var collector = new StatisticsSink(statistics);
            Replay(pixels, tokens, tokenCount, ref collector);
            var chosen = FindSmallest(statistics);

            // The references of a search make a smooth photograph larger, as flat as it may look
            if (isMainImage && _tools.TryNeighborParse && TryParseNeighbors(pixels, width, tokens, ref tokenCount, statistics, ref chosen))
            {
                seedLiterals = true;
            }

            // Without far references in the first parse, the groups have no costs for them: an image that repeats itself gets a
            // parse with the costs of the whole image first
            var costModelRounds = _tools.CostModelRounds;
            if (!isMainImage)
            {
                costModelRounds = parseSubImage ? 1 : 0;
                seedLiterals = false;
            }
            else if (costModelRounds == 0 && linkTriples && IsRepetitive(previous))
            {
                costModelRounds = 1;
            }

            var useGroupCosts = isMainImage && _tools.EntropyImageBits.Length > 0 && !Ranking && _tools.GroupCostRounds > 0;
            Span<uint> matches = default;
            if (linkTriples && (costModelRounds > 0 || useGroupCosts))
            {
                // The links are not needed once the matches are found
                matchBuffer = RentScratch(pixels.Length, out matches);
                FindChainMatches(pixels, width, previous, _tools.CostModelChainDepth, _tools.CommitLength, matches, _cancellationToken);
                chainBuffer?.Dispose();
                chainBuffer = null;
            }

            if (costModelRounds > 0)
            {
                tokenCount = ParseWithCostModel(pixels, width, matches, tokens, tokenCount, costModelRounds, seedLiterals, ref chosen);
                if (!statistics.Contains(chosen))
                {
                    // The statistics of a parse with a cost model are not one of the candidates: they are released here
                    parsedStatistics = chosen;
                }
            }

            var cacheBits = chosen.CacheBits;
            if (isMainImage && _tools.EntropyImageBits.Length > 0 && !Ranking)
            {
                plan = PlanEntropyImage(pixels, width, height, tokens[..tokenCount], cacheBits, chosen.Histograms);
                if (plan is not null && useGroupCosts)
                {
                    tokenCount = ParseWithGroupCosts(pixels, width, height, matches, tokens, tokenCount, cacheBits, ref plan);
                }
            }

            matchBuffer?.Dispose();
            matchBuffer = null;
            chainBuffer?.Dispose();
            chainBuffer = null;
            WriteSpatialImage(pixels, width, isMainImage, tokens[..tokenCount], cacheBits, chosen.Histograms, plan, codeArea);
        }
        finally
        {
            headBuffer?.Dispose();
            chainBuffer?.Dispose();
            matchBuffer?.Dispose();
            parsedStatistics?.Dispose();
            plan?.Dispose();
        }
    }

    /// <summary>Writes a parsed image: with the groups of <paramref name="plan"/>, or a single group of the statistics <paramref name="total"/>.</summary>
    private void WriteSpatialImage(ReadOnlySpan<uint> pixels, int width, bool isMainImage, ReadOnlySpan<uint> tokens, int cacheBits, ReadOnlySpan<uint> total, EntropyImagePlan? plan, Span<byte> codeArea)
    {
        if (cacheBits > 0)
        {
            _writer.WriteBits(1, 1);
            _writer.WriteBits((uint)cacheBits, 4);
        }
        else
        {
            _writer.WriteBits(0, 1);
        }

        if (plan is not null)
        {
            _writer.WriteBits(1, 1);
            _writer.WriteBits((uint)(plan.Bits - 2), 3);
            EncodeSpatialImage(plan.Image, plan.TilesX, plan.TilesY, isMainImage: false);
            WriteGroupsAndPixels(pixels, width, tokens, cacheBits, plan.Histograms, plan.GroupCount, plan.Groups, plan.Bits, codeArea: default);
            return;
        }

        if (isMainImage)
        {
            _writer.WriteBits(0, 1); // a single prefix code group
        }

        WriteGroupsAndPixels(pixels, width, tokens, cacheBits, total, groupCount: 1, entropyImage: default, prefixBits: 0, codeArea);
    }

    /// <summary>Whether at least a quarter of the pixels start three pixels found before (<paramref name="links"/>, see <see cref="LinkTriples"/>).</summary>
    private static bool IsRepetitive(ReadOnlySpan<uint> links) => (links.Length - links.Count(0u)) * 4L >= links.Length;

    /// <summary>
    /// Parses the pixels with the left and top neighbors only, and keeps the parse (its tokens, and its statistics in
    /// <paramref name="statistics"/>) when it is estimated smaller than the one of <paramref name="chosen"/>.
    /// </summary>
    private bool TryParseNeighbors(ReadOnlySpan<uint> pixels, int width, Span<uint> tokens, ref int tokenCount, Statistics[] statistics, ref Statistics chosen)
    {
        using var buffer = RentScratch(tokens.Length, out var neighborTokens);
        var neighborCount = new Matcher(this, pixels, width, hashBits: 0, head: default, previous: default, linkedTriples: false).Parse(neighborTokens);
        var neighborStatistics = new Statistics[statistics.Length];
        try
        {
            for (var i = 0; i < statistics.Length; i++)
            {
                neighborStatistics[i] = new Statistics(_scope, statistics[i].CacheBits);
            }

            var collector = new StatisticsSink(neighborStatistics);
            Replay(pixels, neighborTokens, neighborCount, ref collector);
            var best = FindSmallest(neighborStatistics);
            if (Estimate(best) >= Estimate(chosen))
                return false;

            chosen = best;
            tokenCount = neighborCount;
            neighborTokens[..neighborCount].CopyTo(tokens);

            // The caller releases the statistics of the kept parse, and the ones of the other parse are released here
            for (var i = 0; i < statistics.Length; i++)
            {
                (statistics[i], neighborStatistics[i]) = (neighborStatistics[i], statistics[i]);
            }

            return true;
        }
        finally
        {
            foreach (var item in neighborStatistics)
            {
                item?.Dispose();
            }
        }
    }

    /// <summary>
    /// Whether a color cache could make an image that is not flat smaller: one of 256 colors is estimated on the first 65,536
    /// pixels of the parse. Photographs mostly have no use for one, and the statistics of each size take time.
    /// </summary>
    private bool IsColorCacheUseful(ReadOnlySpan<uint> pixels, ReadOnlySpan<uint> tokens)
    {
        using var none = new Statistics(_scope, 0);
        using var cache = new Statistics(_scope, 8);
        var count = 0;
        for (var position = 0; count < tokens.Length && position < CacheSamplePixels; count++)
        {
            var length = (int)(tokens[count] >> TokenLengthShift);
            position += (length == 0 ? (int)(tokens[count] & TokenValueMask) : length) + 1;
        }

        var collector = new StatisticsSink([none, cache]);
        Replay(pixels, tokens, count, ref collector);
        return Estimate(cache) < Estimate(none) * 1.005;
    }

    /// <summary>
    /// Gets the statistics estimated smallest (the first ones on a tie). On an image that is not flat, a color cache must be
    /// 1 % smaller: it makes the codes of each prefix code group larger.
    /// </summary>
    private Statistics FindSmallest(Statistics[] statistics)
    {
        var best = statistics[0];
        var bestBits = Estimate(best);
        foreach (var candidate in statistics.AsSpan(1))
        {
            var bits = Estimate(candidate);
            if (_tools.SeedLiterals && best.CacheBits == 0)
            {
                bits *= 1.01;
            }

            if (bits < bestBits)
            {
                best = candidate;
                bestBits = bits;
            }
        }

        return best;
    }

    /// <summary>Adds the size of the pixels of a parse to the writer, which only counts: the symbols of the histograms and the extra bits of the references.</summary>
    private void CountPixels(ReadOnlySpan<uint> histograms, ReadOnlySpan<byte> lengths, ReadOnlySpan<uint> tokens)
    {
        var bits = CountExtraBits(tokens);
        for (var i = 0; i < histograms.Length; i++)
        {
            bits += (long)histograms[i] * lengths[i];
        }

        for (; bits > 0; bits -= 32)
        {
            _writer.WriteBits(0, (int)Math.Min(bits, 32));
        }
    }

    /// <summary>
    /// Writes the five prefix codes of every group (<paramref name="histograms"/> holds <see cref="HistogramSize"/> entries per
    /// group), then the pixels: literals (or color cache indexes) and backward references, each coded with the group of the
    /// tile where it starts (<paramref name="entropyImage"/> gives the group of each tile of <c>2^prefixBits</c> pixels, and is
    /// empty for a single group). The code lengths and codes go to <paramref name="codeArea"/> when it is large enough, to a
    /// rented buffer otherwise.
    /// </summary>
    private void WriteGroupsAndPixels(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> tokens, int cacheBits, ReadOnlySpan<uint> histograms, int groupCount, ReadOnlySpan<int> entropyImage, int prefixBits, Span<byte> codeArea)
    {
        var size = HistogramSize(cacheBits);
        var greenSize = GreenAlphabetSize(cacheBits);
        var codeBytes = groupCount * size * (sizeof(ushort) + 1);
        using var codeBuffer = codeArea.Length >= codeBytes ? null : _scope.Rent(codeBytes, AllocationKind.Temporary, clear: true);
        var area = codeBuffer is null ? codeArea[..codeBytes] : codeBuffer.RawBuffer.AsSpan(0, codeBytes);
        var codes = unsafe(MemoryMarshal.Cast<byte, ushort>(area))[..(groupCount * size)];
        var lengths = area.Slice(groupCount * size * sizeof(ushort), groupCount * size);
        for (var group = 0; group < groupCount; group++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var offset = group * size;
            foreach (var (start, length) in (ReadOnlySpan<(int, int)>)[(0, greenSize), (greenSize, NumLiteralCodes), (greenSize + NumLiteralCodes, NumLiteralCodes), (greenSize + (2 * NumLiteralCodes), NumLiteralCodes), (greenSize + (3 * NumLiteralCodes), NumDistanceCodes)])
            {
                WritePrefixCode(histograms.Slice(offset + start, length), lengths.Slice(offset + start, length), codes.Slice(offset + start, length));
            }
        }

        if (Ranking)
        {
            // Only the size is needed
            CountPixels(histograms, lengths, tokens);
            return;
        }

        var symbols = new SymbolWriter(_writer, codes, lengths);
        using var cacheBuffer = RentColorCache(cacheBits, out var cache);
        var tilesX = entropyImage.IsEmpty ? 0 : Vp8LDecoder.DivRoundUp(width, prefixBits);
        var position = 0;
        var x = 0;
        var y = 0;
        var nextCheck = 0;
        var groupOffset = 0;
        foreach (var token in tokens)
        {
            if (position >= nextCheck)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                nextCheck = position + 65536;
            }

            var lengthField = (int)(token >> TokenLengthShift);
            var value = (int)(token & TokenValueMask) + 1;
            if (lengthField == 0)
            {
                foreach (var argb in pixels.Slice(position, value))
                {
                    if (tilesX != 0)
                    {
                        groupOffset = entropyImage[((y >> prefixBits) * tilesX) + (x >> prefixBits)] * size;
                    }

                    if (++x == width)
                    {
                        x = 0;
                        y++;
                    }

                    if (cache.Length != 0)
                    {
                        var key = (int)Vp8LDecoder.ColorCacheHash(argb, cacheBits);
                        if (cache[key] == argb)
                        {
                            symbols.Write(groupOffset + NumLiteralCodes + NumLengthCodes + key);
                            continue;
                        }

                        cache[key] = argb;
                    }

                    symbols.Write(groupOffset + (int)((argb >> 8) & 0xFF));
                    symbols.Write(groupOffset + greenSize + (int)((argb >> 16) & 0xFF));
                    symbols.Write(groupOffset + greenSize + NumLiteralCodes + (int)(argb & 0xFF));
                    symbols.Write(groupOffset + greenSize + (2 * NumLiteralCodes) + (int)(argb >> 24));
                }

                position += value;
                continue;
            }

            var copyLength = lengthField + 1;
            if (tilesX != 0)
            {
                groupOffset = entropyImage[((y >> prefixBits) * tilesX) + (x >> prefixBits)] * size;
            }

            var (lengthPrefix, lengthBits, lengthExtra) = GetPrefix(copyLength);
            symbols.Write(groupOffset + NumLiteralCodes + lengthPrefix);
            _writer.WriteBits((uint)lengthExtra, lengthBits);
            var (distancePrefix, distanceBits, distanceExtra) = GetPrefix(value);
            symbols.Write(groupOffset + greenSize + (3 * NumLiteralCodes) + distancePrefix);
            _writer.WriteBits((uint)distanceExtra, distanceBits);
            if (cache.Length != 0)
            {
                foreach (var argb in pixels.Slice(position, copyLength))
                {
                    cache[(int)Vp8LDecoder.ColorCacheHash(argb, cacheBits)] = argb;
                }
            }

            position += copyLength;
            x += copyLength;
            if (x >= width)
            {
                y += x / width;
                x %= width;
            }
        }

    }

    /// <summary>Writes the symbols of the prefix codes of the groups.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct SymbolWriter(LsbBitWriter writer, ReadOnlySpan<ushort> codes, ReadOnlySpan<byte> lengths)
    {
        private readonly ReadOnlySpan<ushort> _codes = codes;
        private readonly ReadOnlySpan<byte> _lengths = lengths;

        /// <summary>Writes a symbol, given by its index in the histograms of all the groups.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(int index) => writer.WriteBits(_codes[index], _lengths[index]);
    }

    /// <summary>Replays a recorded parse: backward references and runs of literals.</summary>
    private static void Replay<TSink>(ReadOnlySpan<uint> pixels, ReadOnlySpan<uint> tokens, int count, ref TSink sink)
        where TSink : struct, ITokenSink
    {
        var position = 0;
        foreach (var token in tokens[..count])
        {
            var lengthField = (int)(token >> TokenLengthShift);
            var value = (int)(token & TokenValueMask) + 1;
            if (lengthField == 0)
            {
                foreach (var pixel in pixels.Slice(position, value))
                {
                    sink.Literal(pixel);
                }

                position += value;
            }
            else
            {
                var length = lengthField + 1;
                sink.Copy(length, value, pixels.Slice(position, length));
                position += length;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint CreateCopyToken(int length, int distanceCode) => ((uint)(length - 1) << TokenLengthShift) | (uint)(distanceCode - 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint CreateLiteralRunToken(int count) => (uint)(count - 1);

    /// <summary>Writes the prefix code of a histogram and returns its code lengths and codes (zero lengths for a zero-bit code).</summary>
    private void WritePrefixCode(ReadOnlySpan<uint> histogram, Span<byte> lengths, Span<ushort> codes)
    {
        var used = 0;
        int first = -1, second = -1;
        for (var i = 0; i < histogram.Length; i++)
        {
            if (histogram[i] == 0)
                continue;

            used++;
            if (first < 0)
            {
                first = i;
            }
            else if (second < 0)
            {
                second = i;
            }
        }

        lengths.Clear();
        codes.Clear();
        if (used == 0 || (used <= 2 && Math.Max(first, second) < 256))
        {
            // Simple code: one or two 8-bit symbols (an unused code is the single symbol 0)
            first = Math.Max(first, 0);
            _writer.WriteBits(1, 1);
            _writer.WriteBits(used == 2 ? 1u : 0u, 1);
            if (first < 2)
            {
                _writer.WriteBits(0, 1);
                _writer.WriteBits((uint)first, 1);
            }
            else
            {
                _writer.WriteBits(1, 1);
                _writer.WriteBits((uint)first, 8);
            }

            if (used == 2)
            {
                _writer.WriteBits((uint)second, 8);
                lengths[first] = 1;
                lengths[second] = 1;
                codes[second] = 1;
            }

            return;
        }

        if (_tools.CompactPrefixCodes && used > 2)
        {
            BuildCompactLengths(histogram, lengths);
        }
        else
        {
            CanonicalHuffmanBuilder.BuildLengths(_scope, histogram, Vp8LPrefixCodes.MaxCodeLength, lengths);
        }

        CanonicalHuffmanBuilder.BuildCodes(lengths, codes);
        WriteNormalCodeLengths(lengths);
        if (used == 1)
        {
            // A single leaf: no bit is written
            lengths.Clear();
            codes.Clear();
        }
    }

    private void WriteNormalCodeLengths(ReadOnlySpan<byte> lengths)
    {
        if (_tools.CompactPrefixCodes)
        {
            WriteCompactCodeLengths(lengths);
            return;
        }

        // Run-length tokens: 0-15 literal lengths, 16 repeats the previous non-zero length 3-6 times, 17/18 runs of zeros. A
        // token covers one length at least: the tokens of the usual alphabets are on the stack, the larger ones rent their
        // buffer. A token is its symbol in the low 5 bits and its extra bits above
        const int StackTokens = 512;
        using var tokenBuffer = lengths.Length > StackTokens ? _scope.Rent(lengths.Length * sizeof(ushort), AllocationKind.Temporary, clear: false) : null;
        Span<ushort> tokens = tokenBuffer is null ? stackalloc ushort[StackTokens] : unsafe(MemoryMarshal.Cast<byte, ushort>(tokenBuffer.RawBuffer.AsSpan()));
        var tokenCount = 0;
        var previous = 8;
        var i = 0;
        while (i < lengths.Length)
        {
            var value = lengths[i];
            var run = 1;
            while (i + run < lengths.Length && lengths[i + run] == value)
            {
                run++;
            }

            i += run;
            if (value == 0)
            {
                while (run >= 11)
                {
                    var count = Math.Min(run, 138);
                    tokens[tokenCount++] = CodeLengthToken(18, count - 11);
                    run -= count;
                }

                if (run >= 3)
                {
                    tokens[tokenCount++] = CodeLengthToken(17, run - 3);
                    run = 0;
                }

                for (; run > 0; run--)
                {
                    tokens[tokenCount++] = CodeLengthToken(0, 0);
                }

                continue;
            }

            if (value != previous)
            {
                tokens[tokenCount++] = CodeLengthToken(value, 0);
                previous = value;
                run--;
            }

            while (run >= 3)
            {
                var count = Math.Min(run, 6);
                tokens[tokenCount++] = CodeLengthToken(16, count - 3);
                run -= count;
            }

            for (; run > 0; run--)
            {
                tokens[tokenCount++] = CodeLengthToken(value, 0);
            }
        }

        tokens = tokens[..tokenCount];
        Span<uint> histogram = stackalloc uint[19];
        histogram.Clear();
        foreach (var token in tokens)
        {
            histogram[token & 0x1F]++;
        }

        Span<byte> codeLengths = stackalloc byte[19];
        Span<ushort> codes = stackalloc ushort[19];
        CanonicalHuffmanBuilder.BuildLengths(_scope, histogram, 7, codeLengths);
        CanonicalHuffmanBuilder.BuildCodes(codeLengths, codes);
        var count19 = 19;
        while (count19 > 4 && codeLengths[CodeLengthCodeOrder[count19 - 1]] == 0)
        {
            count19--;
        }

        _writer.WriteBits(0, 1); // normal code length code
        _writer.WriteBits((uint)(count19 - 4), 4);
        for (var k = 0; k < count19; k++)
        {
            _writer.WriteBits(codeLengths[CodeLengthCodeOrder[k]], 3);
        }

        _writer.WriteBits(0, 1); // the code lengths cover the whole alphabet
        var single = 0;
        foreach (var length in codeLengths)
        {
            if (length != 0)
            {
                single++;
            }
        }

        foreach (var token in tokens)
        {
            var symbol = token & 0x1F;
            var extra = token >> 5;
            if (single > 1)
            {
                _writer.WriteBits(codes[symbol], codeLengths[symbol]);
            }

            switch (symbol)
            {
                case 16:
                    _writer.WriteBits((uint)extra, 2);
                    break;
                case 17:
                    _writer.WriteBits((uint)extra, 3);
                    break;
                case 18:
                    _writer.WriteBits((uint)extra, 7);
                    break;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort CodeLengthToken(int symbol, int extra) => (ushort)(symbol | (extra << 5));

    internal static uint SubtractPixels(uint a, uint b)
    {
        var alphaGreen = 0x00FF00FFu + (a & 0xFF00FF00u) - (b & 0xFF00FF00u);
        var redBlue = 0xFF00FF00u + (a & 0x00FF00FFu) - (b & 0x00FF00FFu);
        return (alphaGreen & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
    }

    /// <summary>Splits a length or distance code (at least 1) into its prefix symbol, extra bit count and extra bits.</summary>
    internal static (int Prefix, int ExtraBits, int ExtraValue) GetPrefix(int value)
    {
        if (value <= 4)
            return (value - 1, 0, 0);

        var v = value - 1;
        var highest = BitOperations.Log2((uint)v);
        var second = (v >> (highest - 1)) & 1;
        var extraBits = highest - 1;
        return ((2 * highest) + second, extraBits, v & ((1 << extraBits) - 1));
    }

    /// <summary>The distance code of a scan-order distance: the short code of a close neighbor when one exists, otherwise <c>distance + 120</c>.</summary>
    internal static int GetDistanceCode(int distance, int width, ReadOnlySpan<byte> neighborCodes)
    {
        var best = distance + 120;
        for (var yi = 0; yi < 8; yi++)
        {
            var xi = distance - (yi * width);
            if (xi is < -8 or > 8)
            {
                if (xi < -8)
                    break;

                continue;
            }

            var code = neighborCodes[(yi * 17) + xi + 8];
            if (code != 0 && code < best)
            {
                best = code;
            }
        }

        return best;
    }

    private static byte[] BuildNeighborCodes()
    {
        // Inverse of the decoder's distance map: code (1-120) of each (xi, yi), xi in -8..8, yi in 0..7
        var map = new byte[8 * 17];
        for (var code = 1; code <= 120; code++)
        {
            var (xi, yi) = Vp8LDecoder.GetDistanceMapEntry(code);
            map[(yi * 17) + xi + 8] = (byte)code;
        }

        return map;
    }

    private static readonly byte[] NeighborCodes = BuildNeighborCodes();

    /// <summary>Receives the parse: literals and backward references.</summary>
    private interface ITokenSink
    {
        void Literal(uint argb);

        void Copy(int length, int distanceCode, ReadOnlySpan<uint> pixels);
    }

    /// <summary>The symbol statistics of one color cache size.</summary>
    /// <remarks>
    /// The five histograms, in the layout of <see cref="HistogramSize"/>, and the color cache share one zeroed buffer rented
    /// from the scope of the encoder (released by <see cref="Dispose"/>): small images encode several spatial images, each
    /// with statistics per cache size, whose arrays would otherwise be most of what an encoding allocates.
    /// </remarks>
    private sealed class Statistics : IDisposable
    {
        private readonly PooledBuffer _buffer;
        private readonly byte[] _words;
        private readonly int _greenSize;
        private readonly int _histogramSize;
        private readonly int _cacheSize;

        public Statistics(AllocationScope scope, int cacheBits)
        {
            CacheBits = cacheBits;
            _greenSize = GreenAlphabetSize(cacheBits);
            _histogramSize = HistogramSize(cacheBits);
            _cacheSize = cacheBits == 0 ? 0 : 1 << cacheBits;
            _buffer = scope.Rent((_histogramSize + _cacheSize) * sizeof(uint), AllocationKind.Temporary, clear: true);
            _words = _buffer.RawBuffer;
        }

        public int CacheBits { get; }

        /// <summary>Gets the five histograms, in the layout of <see cref="HistogramSize"/>.</summary>
        public Span<uint> Histograms => Words[.._histogramSize];

        public Span<uint> Green => Words[.._greenSize];

        public Span<uint> Red => Words.Slice(_greenSize, NumLiteralCodes);

        public Span<uint> Blue => Words.Slice(_greenSize + NumLiteralCodes, NumLiteralCodes);

        public Span<uint> Alpha => Words.Slice(_greenSize + (2 * NumLiteralCodes), NumLiteralCodes);

        public Span<uint> Distance => Words.Slice(_greenSize + (3 * NumLiteralCodes), NumDistanceCodes);

        public long ExtraBits { get; set; }

        private Span<uint> Words => unsafe(MemoryMarshal.Cast<byte, uint>(_words.AsSpan()));

        public void Literal(uint argb)
        {
            var words = Words;
            if (_cacheSize != 0)
            {
                var cache = words.Slice(_histogramSize, _cacheSize);
                var key = (int)Vp8LDecoder.ColorCacheHash(argb, CacheBits);
                if (cache[key] == argb)
                {
                    words[NumLiteralCodes + NumLengthCodes + key]++;
                    return;
                }

                cache[key] = argb;
            }

            words[(int)((argb >> 8) & 0xFF)]++;
            words[_greenSize + (int)((argb >> 16) & 0xFF)]++;
            words[_greenSize + NumLiteralCodes + (int)(argb & 0xFF)]++;
            words[_greenSize + (2 * NumLiteralCodes) + (int)(argb >> 24)]++;
        }

        public void Copy(int length, int distanceCode, ReadOnlySpan<uint> pixels)
        {
            var (lengthPrefix, lengthBits, _) = GetPrefix(length);
            var (distancePrefix, distanceBits, _) = GetPrefix(distanceCode);
            var words = Words;
            words[NumLiteralCodes + lengthPrefix]++;
            words[_greenSize + (3 * NumLiteralCodes) + distancePrefix]++;
            ExtraBits += lengthBits + distanceBits;
            if (_cacheSize != 0)
            {
                var cache = words.Slice(_histogramSize, _cacheSize);
                foreach (var argb in pixels)
                {
                    cache[(int)Vp8LDecoder.ColorCacheHash(argb, CacheBits)] = argb;
                }
            }
        }

        public double EstimateBits() => Entropy(Green) + Entropy(Red) + Entropy(Blue) + Entropy(Alpha) + Entropy(Distance) + ExtraBits;

        /// <summary>Gets the estimated size of the prefix codes and their symbols (<see cref="EstimateAlphabetBits"/>), extra bits included.</summary>
        public double EstimateCodedBits() => EstimateAlphabetBits(Green) + EstimateAlphabetBits(Red) + EstimateAlphabetBits(Blue)
            + EstimateAlphabetBits(Alpha) + EstimateAlphabetBits(Distance) + ExtraBits;

        public void Dispose() => _buffer.Dispose();

        private static double Entropy(ReadOnlySpan<uint> histogram)
        {
            long total = 0;
            var used = 0;
            foreach (var value in histogram)
            {
                total += value;
                if (value != 0)
                {
                    used++;
                }
            }

            var bits = used * 4.0; // approximate cost of describing the code
            foreach (var value in histogram)
            {
                if (value != 0)
                {
                    bits += value * Math.Log2((double)total / value);
                }
            }

            return bits;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct StatisticsSink(Statistics[] statistics) : ITokenSink
    {
        public void Literal(uint argb)
        {
            foreach (var item in statistics)
            {
                item.Literal(argb);
            }
        }

        public void Copy(int length, int distanceCode, ReadOnlySpan<uint> pixels)
        {
            foreach (var item in statistics)
            {
                item.Copy(length, distanceCode, pixels);
            }
        }
    }

    // A triple link (LinkTriples): the distance to the previous pixel that starts the same three pixels in the low 20 bits,
    // and the number of hash chain entries it is from the pixel in the high bits; zero when there is none in the window
    private const int TripleLinkDistanceBits = 20;
    private const uint TripleLinkDistanceMask = (1u << TripleLinkDistanceBits) - 1;

    /// <summary>
    /// Inserts every pixel in the hash chains, then replaces the chain of each pixel by its triple link: the closest previous
    /// pixel of its chain that starts the same three pixels, within the first <paramref name="depth"/> entries of the chain
    /// and the distance range, or zero.
    /// </summary>
    /// <remarks>
    /// A reference of 3 pixels or more only comes from such a pixel, and the chain of a pixel lists the pixels of its pair of
    /// pixels, which mostly repeat their third one in a photograph, an entry in 20 or more. Following the triple links, and
    /// adding up their entry counts against the depth, finds the matches of 3 pixels or more of a chain search, in the same
    /// order, in a few steps. The links are computed from the last pixel to the first, so that the chain of the pixel being
    /// linked (its previous pixels) is still intact.
    /// </remarks>
    internal static void LinkTriples(ReadOnlySpan<uint> pixels, int hashBits, Span<uint> head, Span<uint> previous, int depth)
    {
        var count = pixels.Length;
        head.Fill(uint.MaxValue);
        for (var i = 0; i < count; i++)
        {
            if (i + 1 >= count)
            {
                previous[i] = uint.MaxValue;
                continue;
            }

            var hash = (int)(((pixels[i] * 0x9E3779B1u) ^ (pixels[i + 1] * 0x85EBCA77u)) >> (32 - hashBits));
            previous[i] = head[hash];
            head[hash] = (uint)i;
        }

        var position = count - 1;
        for (; position >= 0 && position + 2 >= count; position--)
        {
            previous[position] = 0;
        }

        // Eight pixels at a time, their walks interleaved so that their memory accesses overlap: a walk only reads the chains
        // of the pixels before its own, which are replaced after the eight links are found
        for (; position >= 7; position -= 8)
        {
            var walk0 = new TripleWalk(pixels, previous, position);
            var walk1 = new TripleWalk(pixels, previous, position - 1);
            var walk2 = new TripleWalk(pixels, previous, position - 2);
            var walk3 = new TripleWalk(pixels, previous, position - 3);
            var walk4 = new TripleWalk(pixels, previous, position - 4);
            var walk5 = new TripleWalk(pixels, previous, position - 5);
            var walk6 = new TripleWalk(pixels, previous, position - 6);
            var walk7 = new TripleWalk(pixels, previous, position - 7);
            for (var entries = 1; entries <= depth; entries++)
            {
                var active = walk0.Step(pixels, previous, entries);
                active |= walk1.Step(pixels, previous, entries);
                active |= walk2.Step(pixels, previous, entries);
                active |= walk3.Step(pixels, previous, entries);
                active |= walk4.Step(pixels, previous, entries);
                active |= walk5.Step(pixels, previous, entries);
                active |= walk6.Step(pixels, previous, entries);
                active |= walk7.Step(pixels, previous, entries);
                if (!active)
                    break;
            }

            previous[position] = walk0.Link;
            previous[position - 1] = walk1.Link;
            previous[position - 2] = walk2.Link;
            previous[position - 3] = walk3.Link;
            previous[position - 4] = walk4.Link;
            previous[position - 5] = walk5.Link;
            previous[position - 6] = walk6.Link;
            previous[position - 7] = walk7.Link;
        }

        for (; position >= 0; position--)
        {
            var walk = new TripleWalk(pixels, previous, position);
            for (var entries = 1; entries <= depth && walk.Step(pixels, previous, entries); entries++)
            {
            }

            previous[position] = walk.Link;
        }
    }

    /// <summary>The search of the triple link of a pixel along its hash chain (<see cref="LinkTriples"/>), one entry at a time.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct TripleWalk
    {
        private readonly int _position;
        private readonly uint _first;
        private readonly uint _second;
        private readonly uint _third;
        private uint _candidate;

        public TripleWalk(ReadOnlySpan<uint> pixels, ReadOnlySpan<uint> previous, int position)
        {
            _position = position;
            _first = pixels[position];
            _second = pixels[position + 1];
            _third = pixels[position + 2];
            _candidate = previous[position];
        }

        /// <summary>Gets the triple link found, or zero.</summary>
        public uint Link { get; private set; }

        /// <summary>Compares the entry <paramref name="entries"/> of the chain and moves to the next one.</summary>
        /// <returns><see langword="false"/> when the walk is over.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Step(ReadOnlySpan<uint> pixels, ReadOnlySpan<uint> previous, int entries)
        {
            var candidate = _candidate;
            if (candidate == uint.MaxValue)
                return false;

            var distance = _position - (int)candidate;
            if (distance > MaxDistance)
            {
                _candidate = uint.MaxValue;
                return false;
            }

            if (pixels[(int)candidate + 2] == _third && pixels[(int)candidate] == _first && pixels[(int)candidate + 1] == _second)
            {
                Link = ((uint)entries << TripleLinkDistanceBits) | (uint)distance;
                _candidate = uint.MaxValue;
                return false;
            }

            candidate = previous[(int)candidate];
            _candidate = candidate;
            return candidate != uint.MaxValue;
        }
    }

    /// <summary>The LZ77 parser: hash chains over pairs of pixels, greedy with one step of lazy evaluation.</summary>
    private readonly ref struct Matcher
    {
        private readonly Vp8LEncoder _encoder;
        private readonly ReadOnlySpan<uint> _pixels;
        private readonly int _width;
        private readonly int _hashBits;
        private readonly Span<uint> _head;
        private readonly Span<uint> _previous;
        private readonly bool _linkedTriples;

        // Whether the parser inserts the pixels in its hash chains: not with triple links, nor without chains (the left and
        // top neighbors only)
        private readonly bool _insert;

        /// <summary>Creates a parser; with <paramref name="linkedTriples"/>, <paramref name="previous"/> holds the triple links of every pixel (<see cref="LinkTriples"/>) instead of the hash chains the parser builds.</summary>
        public Matcher(Vp8LEncoder encoder, ReadOnlySpan<uint> pixels, int width, int hashBits, Span<uint> head, Span<uint> previous, bool linkedTriples)
        {
            _encoder = encoder;
            _pixels = pixels;
            _width = width;
            _hashBits = hashBits;
            _head = head;
            _previous = previous;
            _linkedTriples = linkedTriples;
            _insert = !linkedTriples && !head.IsEmpty;
        }

        /// <summary>Parses the pixels into <paramref name="tokens"/> (backward references and runs of literals, see <see cref="GetTokenCapacity"/>).</summary>
        /// <returns>The number of tokens.</returns>
        public int Parse(Span<uint> tokens)
        {
            var pixels = _pixels;
            var count = pixels.Length;
            var chainDepth = _encoder._tools.MatcherChainDepth;
            var lazy = _encoder._tools.Lazy;
            if (_insert)
            {
                _head.Fill(uint.MaxValue);
            }
            var neighborCodes = NeighborCodes;
            var position = 0;
            var tokenCount = 0;
            var literals = 0;
            var nextCheck = 0;
            var hasLookahead = false;
            (int Length, int Distance) lookahead = default;
            while (position < count)
            {
                if (position >= nextCheck)
                {
                    _encoder._cancellationToken.ThrowIfCancellationRequested();
                    nextCheck = position + 65536;
                }

                // The lookahead of the previous position was searched with the same chains (after inserting that position)
                var (length, distance) = hasLookahead ? lookahead : FindMatch(position, chainDepth);
                hasLookahead = false;
                Insert(position);
                if (length >= MinLength && lazy && position + 1 < count)
                {
                    lookahead = FindMatch(position + 1, chainDepth);
                    if (lookahead.Length > length + 1)
                    {
                        hasLookahead = true;
                        AddLiteral(tokens, ref tokenCount, ref literals);
                        position++;
                        continue;
                    }
                }

                if (length >= MinLength)
                {
                    if (literals > 0)
                    {
                        tokens[tokenCount++] = CreateLiteralRunToken(literals);
                        literals = 0;
                    }

                    tokens[tokenCount++] = CreateCopyToken(length, GetDistanceCode(distance, _width, neighborCodes));
                    for (var i = 1; i < length; i++)
                    {
                        Insert(position + i);
                    }

                    position += length;
                }
                else
                {
                    AddLiteral(tokens, ref tokenCount, ref literals);
                    position++;
                }
            }

            if (literals > 0)
            {
                tokens[tokenCount++] = CreateLiteralRunToken(literals);
            }

            return tokenCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void AddLiteral(Span<uint> tokens, ref int tokenCount, ref int literals)
        {
            if (++literals == MaxLiteralRun)
            {
                tokens[tokenCount++] = CreateLiteralRunToken(literals);
                literals = 0;
            }
        }

        private int Hash(int position)
        {
            var value = (_pixels[position] * 0x9E3779B1u) ^ (_pixels[position + 1] * 0x85EBCA77u);
            return (int)(value >> (32 - _hashBits));
        }

        private void Insert(int position)
        {
            if (!_insert)
                return;

            if (position + 1 >= _pixels.Length)
            {
                _previous[position] = uint.MaxValue;
                return;
            }

            var hash = Hash(position);
            _previous[position] = _head[hash];
            _head[hash] = (uint)position;
        }

        private (int Length, int Distance) FindMatch(int position, int chainDepth)
        {
            var pixels = _pixels;
            var maxLength = Math.Min(MaxLength, pixels.Length - position);
            if (maxLength < MinLength)
                return (0, 0);

            var bestLength = 0;
            var bestDistance = 0;

            // The cheapest distances first: the left and the top neighbors
            Try(pixels, position, 1, maxLength, ref bestLength, ref bestDistance);
            if (_width > 1)
            {
                Try(pixels, position, _width, maxLength, ref bestLength, ref bestDistance);
            }

            var previous = _previous;
            if (_linkedTriples)
            {
                // Only the matches of 3 pixels or more count, and they are those of the triple links (in the same order)
                var link = previous[position];
                var entries = 0;
                var linkDistance = 0;
                while (link != 0 && bestLength < maxLength)
                {
                    entries += (int)(link >> TripleLinkDistanceBits);
                    linkDistance += (int)(link & TripleLinkDistanceMask);
                    if (entries > chainDepth || linkDistance > MaxDistance)
                        break;

                    Try(pixels, position, linkDistance, maxLength, ref bestLength, ref bestDistance);
                    link = previous[position - linkDistance];
                }

                return (bestLength, bestDistance);
            }

            if (_head.IsEmpty)
                return (bestLength, bestDistance);

            var candidate = _head[Hash(position)];
            while (candidate != uint.MaxValue && chainDepth-- > 0 && bestLength < maxLength)
            {
                var distance = position - (int)candidate;
                if (distance > MaxDistance)
                    break;

                Try(pixels, position, distance, maxLength, ref bestLength, ref bestDistance);
                candidate = previous[(int)candidate];
            }

            return (bestLength, bestDistance);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Try(ReadOnlySpan<uint> pixels, int position, int distance, int maxLength, ref int bestLength, ref int bestDistance)
        {
            if (distance <= 0 || distance > position || distance > MaxDistance || bestLength >= maxLength)
                return;

            var source = position - distance;
            if (pixels[source + bestLength] != pixels[position + bestLength])
                return;

            // Overlapping references compare the original pixels: the decoder's forward copy reproduces them
            var length = pixels.Slice(source, maxLength).CommonPrefixLength(pixels.Slice(position, maxLength));
            if (length > bestLength)
            {
                bestLength = length;
                bestDistance = distance;
            }
        }
    }
}
