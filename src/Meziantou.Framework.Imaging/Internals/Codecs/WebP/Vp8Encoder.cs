using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The VP8 key-frame encoder of WebP lossy output, written from RFC 6386 (the inverse of <see cref="Vp8Decoder"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Color: RGB is converted to BT.601 limited-range Y'CbCr (the inverse of the decoder matrix), chroma averaged over each 2x2
/// block (weighted by alpha when the block is partly transparent, so hidden colors do not bleed into visible pixels); the
/// luma of fully transparent pixels is replaced by the mean luma of the visible pixels of their 4x4 block, and each run of
/// fully transparent 8x8 blocks takes one value (lossy output does not preserve hidden colors: hidden areas then cost almost
/// no bits, see <see cref="FlattenTransparentRuns"/>). With <see cref="Formats.WebPEncoder.SharpYuv"/>, the flattened planes are then
/// refined for the chroma upsampling of the decoder (<see cref="WebPSharpYuv"/>). The planes are extended to whole macroblocks by repeating the last column
/// and row.
/// </description></item>
/// <item><description>
/// Quantization: the quantizer index of the frame is <c>round((100 - quality) * 127 / 100)</c>, with the standard VP8 steps
/// (luma, Y2 and chroma tables of RFC 6386 section 14.1; the index of the chroma is 4 lower). From effort 1, the macroblocks are
/// split in 4 segments, smooth ones with a finer quantizer and textured ones with a coarser one (<see cref="ChooseSegments"/>).
/// Coefficients are quantized with a rounding offset (a dead zone for AC coefficients), then, from effort 6, the levels of the
/// chosen modes are replaced by the ones of least rate-distortion cost (the trellis of <c>QuantizeTrellis</c>).
/// </description></item>
/// <item><description>
/// Mode decision by rate-distortion cost (sum of squared errors plus lambda times the estimated bits of the tokens and modes,
/// from the token probabilities, refreshed with the statistics of the macroblocks done so far): the four 16x16 luma modes, then
/// (effort 2 and above) the 4x4 modes of each sub-block (B_PRED) with the best predictions (all ten from effort 8), and the four
/// chroma modes. Reconstruction mirrors the decoder exactly (same prediction edges, inverse transforms
/// and 16-bit coefficients), so the encoder's reference pixels are the decoded pixels.
/// </description></item>
/// <item><description>
/// Loop filter: the normal filter; its level is derived from the quantizer, or (effort 4 and above) chosen among candidates by
/// the distortion of the filtered reconstruction. Token probabilities are updated in the frame header when the counted
/// statistics save bits. One token partition; the skip flag is used for macroblocks without coefficients.
/// </description></item>
/// <item><description>
/// First partition (19-bit size, 512 KiB): when the modes chosen freely do not fit, the frame is analyzed once more under a
/// budget for the mode bits, which always fits (see <see cref="Encode(AllocationScope, ReadOnlySpan{byte}, int, int, int, int, bool, int, PooledBuffer, CancellationToken)"/>).
/// Only very large detailed frames reach it (photographs of about 40 megapixels and more at high quality).
/// </description></item>
/// </list>
/// Memory (<see cref="AllocationKind.Temporary"/>): the source planes (1.5 bytes per pixel), then, once the pixels are
/// converted and their buffer released, the reconstructed planes (1.5) and the quantized levels of every macroblock (800
/// bytes per macroblock, 3.125 per pixel); the reconstructed planes are released before the two partitions are written.
/// Encoding is deterministic.
/// </remarks>
internal sealed class Vp8Encoder : IDisposable
{
    private const int MaxLevel = 2048;

    /// <summary>The cost of a bit, in squared errors of samples, for a quantizer step of 1.</summary>
    private const double LambdaScale = 0.025;

    /// <summary>The weight of the rate for the chroma: in RGB, the error of a subsampled chroma sample counts about 4 times the one of a luma sample.</summary>
    private const double ChromaRateWeight = 0.25;

    /// <summary>The same costs for the trellis quantization, whose candidates are closer to each other.</summary>
    private const double LumaTrellisScale = 0.024;
    private const double ChromaTrellisScale = 0.002;
    private const double Y2TrellisScale = 0.008;

    /// <summary>The offset of the quantizer index of the chroma.</summary>
    private const int ChromaQuantizerDelta = -4;

    /// <summary>How much the quantizers of the segments differ, from 0 (one quantizer).</summary>
    private const double SegmentStrength = 0.45;

    /// <summary>The number of segments of the frame.</summary>
    private const int SegmentCount = 4;

    /// <summary>The effort from which the levels are chosen by a trellis.</summary>
    private const int TrellisEffort = 6;

    /// <summary>The effort from which every mode of a sub-block is encoded, rather than the ones with the best predictions.</summary>
    private const int ExhaustiveEffort = 8;

    /// <summary>The probabilities that estimate the costs are refreshed this many times in a frame.</summary>
    private const int ProbabilityRefreshes = 8;

    /// <summary>The largest first partition: its size is a 19-bit field of the frame tag.</summary>
    internal const int MaxFirstPartitionSize = (1 << 19) - 1;

    /// <summary>
    /// The bits reserved for the frame header in the first partition: its fixed fields, and every token probability updated
    /// (an update flag of at most 8 bits and an 8-bit value each).
    /// </summary>
    private const int FrameHeaderReserveBits = 256 + (4 * 8 * 3 * Vp8Tables.TokenNodes * 16);

    /// <summary>The share of the remaining first-partition bits given to the modes, for the overhead of the boolean coder.</summary>
    private const double ModeBitMargin = 0.98;

    /// <summary>An upper bound of the bits per macroblock of the skip flag, whose probability is the frequency of skipped macroblocks.</summary>
    private const double SkipFlagBits = 1.05;

    /// <summary>The largest share of a mode-bit budget that the segments of the macroblocks may use.</summary>
    private const double MaxSegmentBitShare = 0.125;

    /// <summary>The largest weight of the mode bits in the cost of a mode under a mode-bit budget.</summary>
    private const double MaxModeBitWeight = 1 << 16;

    /// <summary>The quantized levels of a macroblock: 25 blocks of 16 values.</summary>
    private const int LevelsPerMacroblock = 25 * 16;

    /// <summary>The macroblocks whose levels are in one buffer: as many as fit in the largest buffer the pool retains.</summary>
    private const int MacroblocksPerLevelChunk = SlabPoolOptions.DefaultMaxPooledLength / (LevelsPerMacroblock * sizeof(short));

    /// <summary>The macroblock rows filtered at a time when the filter level is chosen.</summary>
    private const int FilterWindowRows = 4;

    /// <summary>The luma rows above a macroblock row that its filter can read or change, in whole groups of 8.</summary>
    private const int FilterOverlap = 8;

    private static ReadOnlySpan<sbyte> KeyFrameYModeTree => [-Vp8Tables.BPred, 2, 4, 6, -Vp8Tables.DcPred, -Vp8Tables.VPred, -Vp8Tables.HPred, -Vp8Tables.TmPred];

    private static ReadOnlySpan<sbyte> UVModeTree => [-Vp8Tables.DcPred, 2, -Vp8Tables.VPred, 4, -Vp8Tables.HPred, -Vp8Tables.TmPred];

    private static ReadOnlySpan<sbyte> BModeTree =>
    [
        -Vp8Tables.BDcPred, 2,
        -Vp8Tables.BTmPred, 4,
        -Vp8Tables.BVePred, 6,
        8, 12,
        -Vp8Tables.BHePred, 10,
        -Vp8Tables.BRdPred, -Vp8Tables.BVrPred,
        -Vp8Tables.BLdPred, 14,
        -Vp8Tables.BVlPred, 16,
        -Vp8Tables.BHdPred, -Vp8Tables.BHuPred,
    ];

    private static readonly double[] BitCosts = CreateBitCosts();
    private static readonly double[] YModeCosts = CreateModeCosts(KeyFrameYModeTree, Vp8Tables.KeyFrameYModeProbabilities, 5, contexts: 1);
    private static readonly double[] UVModeCosts = CreateModeCosts(UVModeTree, Vp8Tables.KeyFrameUVModeProbabilities, 4, contexts: 1);
    private static readonly double[] BModeCosts = CreateModeCosts(BModeTree, Vp8Tables.KeyFrameBModeProbabilities, 10, contexts: 100);

    // The paths of the modes in their trees (Vp8BoolEncoder.GetTreePath)
    private static readonly int[] YModePaths = CreateTreePaths(KeyFrameYModeTree, 5);
    private static readonly int[] UVModePaths = CreateTreePaths(UVModeTree, 4);
    private static readonly int[] BModePaths = CreateTreePaths(BModeTree, 10);

    /// <summary>The bits of the cheapest 16x16 luma mode: modes cost the same in every context.</summary>
    private static readonly double MinLumaModeBits = Math.Min(Math.Min(YModeCosts[Vp8Tables.DcPred], YModeCosts[Vp8Tables.VPred]), Math.Min(YModeCosts[Vp8Tables.HPred], YModeCosts[Vp8Tables.TmPred]));

    /// <summary>The bits of the cheapest chroma mode.</summary>
    private static readonly double MinChromaModeBits = Math.Min(Math.Min(UVModeCosts[Vp8Tables.DcPred], UVModeCosts[Vp8Tables.VPred]), Math.Min(UVModeCosts[Vp8Tables.HPred], UVModeCosts[Vp8Tables.TmPred]));

    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private readonly int _width;
    private readonly int _height;
    private readonly int _mbWidth;
    private readonly int _mbHeight;
    private readonly int _effort;
    private readonly int _maxFirstPartitionSize;
    private readonly int _quantizerIndex;

    /// <summary>The quantizers of the frame: one, or one per segment.</summary>
    private Segment[] _segments;

    /// <summary>The segment of the current macroblock.</summary>
    private Segment _segment;
    private readonly bool _trellis;
    private readonly int _candidateCount;
    private readonly byte[] _probabilities = new byte[4 * 8 * 3 * Vp8Tables.TokenNodes];
    private readonly List<PooledBuffer> _buffers = [];
    private readonly Vp8Planes _source;
    private Vp8Planes _reconstruction = null!;
    private Macroblock[] _macroblocks = [];
    private PooledBuffer?[] _levelChunks = [];
    private readonly int[] _counts = new int[4 * 8 * 3 * Vp8Tables.TokenNodes * 2];
    private PooledBuffer _levelCostBuffer = null!;
    private int _filterScale;
    private bool _skipFlag = true;

    /// <summary>The bits the modes of the frame may use (infinite: no budget).</summary>
    private double _modeBitBudget = double.PositiveInfinity;
    private double _modeBitsUsed;

    /// <summary>The weight of the mode bits in the cost of a mode: 1, or more while the modes use their budget too fast.</summary>
    private double _modeBitWeight = 1;

    /// <summary>Gets the costs of the tokens under the current probabilities (see <see cref="ComputeLevelCosts"/>).</summary>
    private Span<ushort> LevelCosts => unsafe(MemoryMarshal.Cast<byte, ushort>(_levelCostBuffer.RawBuffer.AsSpan()))[..LevelCostCount];

    private Vp8Encoder(AllocationScope scope, int width, int height, int quality, int effort, int maxFirstPartitionSize, CancellationToken cancellationToken)
    {
        _scope = scope;
        _width = width;
        _height = height;
        _mbWidth = (width + 15) >> 4;
        _mbHeight = (height + 15) >> 4;
        _effort = effort;
        _maxFirstPartitionSize = maxFirstPartitionSize;
        _cancellationToken = cancellationToken;
        _quantizerIndex = (int)Math.Round((100 - quality) * 127 / 100.0, MidpointRounding.AwayFromZero);
        _segment = new Segment(_quantizerIndex);
        _segments = [_segment];
        _candidateCount = effort switch { < TrellisEffort => 4, < ExhaustiveEffort => 6, _ => 10 };
        _trellis = effort >= TrellisEffort;
        Vp8Tables.DefaultTokenProbabilities.CopyTo(_probabilities);
        _source = Vp8Planes.Create(scope, width, height);
    }

    /// <summary>Rents the state of the macroblocks, once the source planes are filled.</summary>
    private void CreateMacroblocks()
    {
        var macroblockCount = _mbWidth * _mbHeight;
        _macroblocks = new Macroblock[macroblockCount];
        _levelChunks = new PooledBuffer?[(macroblockCount + MacroblocksPerLevelChunk - 1) / MacroblocksPerLevelChunk];
        for (var i = 0; i < _levelChunks.Length; i++)
        {
            var count = Math.Min(MacroblocksPerLevelChunk, macroblockCount - (i * MacroblocksPerLevelChunk));
            _levelChunks[i] = _scope.Rent(count * LevelsPerMacroblock * sizeof(short), AllocationKind.Temporary, clear: true);
        }

        _levelCostBuffer = _scope.Rent(LevelCostCount * sizeof(ushort), AllocationKind.Temporary);
    }

    /// <summary>Encodes 8-bit RGBA pixels as a VP8 key frame.</summary>
    /// <param name="scope">The scope charged for the working memory.</param>
    /// <param name="rgba">The pixels (<c>width * height * 4</c> bytes).</param>
    /// <param name="width">The width (1 to 16,383).</param>
    /// <param name="height">The height (1 to 16,383).</param>
    /// <param name="quality">The quality, 0 to 100.</param>
    /// <param name="effort">The effort, 0 to 9.</param>
    /// <param name="cancellationToken">Checked between macroblock rows.</param>
    /// <returns>The VP8 chunk payload; the caller disposes it.</returns>
    public static PooledPayloadWriter Encode(AllocationScope scope, ReadOnlySpan<byte> rgba, int width, int height, int quality, int effort, CancellationToken cancellationToken)
        => Encode(scope, rgba, width, height, quality, effort, sharpYuv: false, MaxFirstPartitionSize, pixelBuffer: null, cancellationToken);

    /// <summary>Encodes 8-bit RGBA pixels as a VP8 key frame, optionally with the planes refined by <see cref="WebPSharpYuv"/>.</summary>
    /// <param name="scope">The scope charged for the working memory.</param>
    /// <param name="rgba">The pixels (<c>width * height * 4</c> bytes).</param>
    /// <param name="width">The width (1 to 16,383).</param>
    /// <param name="height">The height (1 to 16,383).</param>
    /// <param name="quality">The quality, 0 to 100.</param>
    /// <param name="effort">The effort, 0 to 9.</param>
    /// <param name="sharpYuv">Whether the Y'CbCr planes are refined for the chroma upsampling of the decoder.</param>
    /// <param name="pixelBuffer">The buffer of <paramref name="rgba"/> when the encoder may dispose it as soon as it no longer needs the pixels, otherwise <see langword="null"/>.</param>
    /// <param name="cancellationToken">Checked between macroblock rows.</param>
    /// <returns>The VP8 chunk payload; the caller disposes it.</returns>
    public static PooledPayloadWriter Encode(AllocationScope scope, ReadOnlySpan<byte> rgba, int width, int height, int quality, int effort, bool sharpYuv, PooledBuffer? pixelBuffer, CancellationToken cancellationToken)
        => Encode(scope, rgba, width, height, quality, effort, sharpYuv, MaxFirstPartitionSize, pixelBuffer, cancellationToken);

    /// <summary>Encodes 8-bit RGBA pixels as a VP8 key frame whose first partition is at most <paramref name="maxFirstPartitionSize"/> bytes.</summary>
    internal static PooledPayloadWriter Encode(AllocationScope scope, ReadOnlySpan<byte> rgba, int width, int height, int quality, int effort, int maxFirstPartitionSize, CancellationToken cancellationToken)
        => Encode(scope, rgba, width, height, quality, effort, sharpYuv: false, maxFirstPartitionSize, pixelBuffer: null, cancellationToken);

    /// <summary>Encodes 8-bit RGBA pixels as a VP8 key frame whose first partition is at most <paramref name="maxFirstPartitionSize"/> bytes.</summary>
    /// <remarks>
    /// The modes are chosen without constraint first. When they do not fit the first partition, the frame is analyzed once
    /// more with a budget for the mode bits (<see cref="TryGetModeBitBudget"/>): the bits of every mode are known exactly
    /// (key frames code modes with fixed probabilities), the weight of the mode bits in the cost of a mode rises while the
    /// macroblocks use the budget faster than their share, and a macroblock never uses bits that would leave the next ones
    /// unable to afford the cheapest modes. 4x4 prediction stays available where it pays most, rather than being disabled
    /// for the whole frame.
    /// </remarks>
    internal static PooledPayloadWriter Encode(AllocationScope scope, ReadOnlySpan<byte> rgba, int width, int height, int quality, int effort, bool sharpYuv, int maxFirstPartitionSize, PooledBuffer? pixelBuffer, CancellationToken cancellationToken)
    {
        using var encoder = new Vp8Encoder(scope, width, height, quality, effort, maxFirstPartitionSize, cancellationToken);
        encoder.LoadSource(rgba, sharpYuv);

        // The planes hold everything the encoder needs from the pixels, which are the largest buffer
        pixelBuffer?.Dispose();
        encoder.CreateMacroblocks();
        encoder.ChooseSegments();
        encoder.EncodeFrame();
        if (encoder.WriteFrame())
            return encoder.TakeOutput();

        if (!TryGetModeBitBudget(encoder._macroblocks.Length, maxFirstPartitionSize, out encoder._modeBitBudget, out encoder._skipFlag))
            throw new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The {width}x{height} image needs a VP8 first partition larger than {maxFirstPartitionSize} bytes even with the cheapest modes; encode it losslessly or reduce its size."), ImageFormat.WebP, "VP8 first partition size");

        // The segments of the macroblocks are in the first partition too: they are kept when the cheapest modes fit with them,
        // and when they leave most of the budget to the modes, which are worth more when bits are scarce
        var segmentBits = encoder.GetSegmentBits();
        if (segmentBits <= encoder._modeBitBudget * MaxSegmentBitShare && encoder._modeBitBudget - segmentBits >= encoder._macroblocks.Length * (MinLumaModeBits + MinChromaModeBits))
        {
            encoder._modeBitBudget -= segmentBits;
        }
        else
        {
            encoder.ClearSegments();
        }

        encoder.EncodeFrame();
        if (encoder.WriteFrame())
            return encoder.TakeOutput();

        throw new InvalidOperationException("The VP8 modes chosen under a mode-bit budget do not fit the first partition.");
    }

    /// <summary>
    /// Computes the bits the modes of a frame may use in a first partition of <paramref name="maxFirstPartitionSize"/> bytes,
    /// after the frame header and the skip flags; the skip flag is left out when the cheapest modes would not fit with it.
    /// </summary>
    /// <returns><see langword="false"/> when the cheapest modes of every macroblock do not fit.</returns>
    internal static bool TryGetModeBitBudget(int macroblockCount, int maxFirstPartitionSize, out double budget, out bool skipFlag)
    {
        var available = ((maxFirstPartitionSize * 8.0) - FrameHeaderReserveBits) * ModeBitMargin;
        var minimum = macroblockCount * (MinLumaModeBits + MinChromaModeBits);
        skipFlag = available - (macroblockCount * SkipFlagBits) >= minimum;
        budget = skipFlag ? available - (macroblockCount * SkipFlagBits) : available;
        return budget >= minimum;
    }

    public void Dispose()
    {
        foreach (var buffer in _buffers)
        {
            buffer.Dispose();
        }

        _buffers.Clear();
        foreach (var chunk in _levelChunks)
        {
            chunk?.Dispose();
        }

        _levelCostBuffer?.Dispose();
        _output?.Dispose();
        _output = null;
        _source?.Dispose();
        _reconstruction?.Dispose();
    }

    /// <summary>Gets the quantized levels of a macroblock: 25 blocks of 16 raster-order values (luma 0-15, U 16-19, V 20-23, Y2 24).</summary>
    private Span<short> GetLevels(int index)
    {
        var (chunk, position) = Math.DivRem(index, MacroblocksPerLevelChunk);
        return unsafe(MemoryMarshal.Cast<byte, short>(_levelChunks[chunk]!.Span)).Slice(position * LevelsPerMacroblock, LevelsPerMacroblock);
    }

    /// <summary>Converts RGBA to the source planes, extended to whole macroblocks by repeating the last column and row.</summary>
    private void LoadSource(ReadOnlySpan<byte> rgba, bool sharpYuv)
    {
        var y = _source.Y;
        var u = _source.U;
        var v = _source.V;
        var yStride = _source.YStride;
        var uvStride = _source.UVStride;
        var paddedWidth = _mbWidth * 16;
        var paddedHeight = _mbHeight * 16;
        for (var row = 0; row < _height; row++)
        {
            Vp8EncoderKernels.ConvertLumaRow(rgba.Slice(row * _width * 4, _width * 4), y.Slice(row * yStride, _width));
        }

        // Without fully transparent pixels, the luma and the runs of transparent blocks are left as they are
        var hasTransparentPixels = Vp8EncoderKernels.HasTransparentPixel(rgba[..(_width * _height * 4)]);
        if (hasTransparentPixels)
        {
            FlattenTransparentLuma(rgba, y, yStride);
        }

        var chromaWidth = (_width + 1) >> 1;
        var chromaHeight = (_height + 1) >> 1;
        for (var cy = 0; cy < chromaHeight; cy++)
        {
            var cx = 0;
            if (Vp8EncoderKernels.IsSupported && (2 * cy) + 1 < _height)
            {
                // 4 samples at a time from whole 2x2 blocks of a uniform alpha, the others one at a time
                var top = rgba.Slice(2 * cy * _width * 4, _width * 4);
                var bottom = rgba.Slice(((2 * cy) + 1) * _width * 4, _width * 4);
                for (; (2 * cx) + 8 <= _width; cx += 4)
                {
                    var offset = (cy * uvStride) + cx;
                    if (!Vp8EncoderKernels.TryConvertChroma(top[(cx * 8)..], bottom[(cx * 8)..], u.Slice(offset, 4), v.Slice(offset, 4)))
                    {
                        for (var i = 0; i < 4; i++)
                        {
                            ConvertChroma(rgba, _width, _height, cx + i, cy, out u[offset + i], out v[offset + i]);
                        }
                    }
                }
            }

            for (; cx < chromaWidth; cx++)
            {
                ConvertChroma(rgba, _width, _height, cx, cy, out u[(cy * uvStride) + cx], out v[(cy * uvStride) + cx]);
            }
        }

        if (hasTransparentPixels)
        {
            FlattenTransparentRuns(rgba);
        }

        // After the flattening: the visible pixels next to transparent blocks are refined against the chroma that is encoded
        if (sharpYuv)
        {
            WebPSharpYuv.Refine(_scope, rgba[..(_width * _height * 4)], _width, _height, y, yStride, u, v, uvStride, _cancellationToken);
        }

        for (var row = 0; row < _height; row++)
        {
            var luma = y.Slice(row * yStride, yStride);
            luma[_width..paddedWidth].Fill(luma[_width - 1]);
        }

        for (var row = _height; row < paddedHeight; row++)
        {
            y.Slice((_height - 1) * yStride, yStride).CopyTo(y.Slice(row * yStride, yStride));
        }

        for (var cy = 0; cy < chromaHeight; cy++)
        {
            u.Slice(cy * uvStride, uvStride)[chromaWidth..].Fill(u[(cy * uvStride) + chromaWidth - 1]);
            v.Slice(cy * uvStride, uvStride)[chromaWidth..].Fill(v[(cy * uvStride) + chromaWidth - 1]);
        }

        for (var cy = chromaHeight; cy < paddedHeight / 2; cy++)
        {
            u.Slice((chromaHeight - 1) * uvStride, uvStride).CopyTo(u.Slice(cy * uvStride, uvStride));
            v.Slice((chromaHeight - 1) * uvStride, uvStride).CopyTo(v.Slice(cy * uvStride, uvStride));
        }
    }

    /// <summary>
    /// Computes the chroma of the 2x2 block <paramref name="cx"/>, <paramref name="cy"/>: the alpha-weighted average of its
    /// visible pixels (the plain average when every pixel is transparent).
    /// </summary>
    internal static void ConvertChroma(ReadOnlySpan<byte> rgba, int width, int height, int cx, int cy, out byte u, out byte v)
    {
        long sumU = 0, sumV = 0, weight = 0, plainU = 0, plainV = 0, count = 0;
        for (var dy = 0; dy < 2; dy++)
        {
            var py = (2 * cy) + dy;
            if (py >= height)
                continue;

            for (var dx = 0; dx < 2; dx++)
            {
                var px = (2 * cx) + dx;
                if (px >= width)
                    continue;

                var pixel = rgba.Slice(((py * width) + px) * 4, 4);
                int r = pixel[0], g = pixel[1], b = pixel[2], a = pixel[3];
                var pu = (-9714 * r) - (19070 * g) + (28784 * b);
                var pv = (28784 * r) - (24103 * g) - (4681 * b);
                sumU += (long)pu * a;
                sumV += (long)pv * a;
                weight += a;
                plainU += pu;
                plainV += pv;
                count++;
            }
        }

        double cu, cv;
        if (weight > 0)
        {
            cu = (double)sumU / weight;
            cv = (double)sumV / weight;
        }
        else
        {
            cu = (double)plainU / count;
            cv = (double)plainV / count;
        }

        u = ClampByte(128 + (int)Math.Floor((cu / 65536.0) + 0.5));
        v = ClampByte(128 + (int)Math.Floor((cv / 65536.0) + 0.5));
    }

    /// <summary>
    /// Replaces the luma of fully transparent pixels (whose colors lossy output never preserves) by the mean luma of the
    /// visible pixels of their 4x4 block, or by the block mean when the whole block is transparent: hidden colors then cost
    /// no bits and do not disturb the transform of the visible pixels next to them.
    /// </summary>
    private void FlattenTransparentLuma(ReadOnlySpan<byte> rgba, Span<byte> luma, int stride)
    {
        for (var by = 0; by < _height; by += 4)
        {
            for (var bx = 0; bx < _width; bx += 4)
            {
                int visibleSum = 0, visibleCount = 0, sum = 0, count = 0, transparent = 0;
                for (var yy = by; yy < Math.Min(by + 4, _height); yy++)
                {
                    for (var xx = bx; xx < Math.Min(bx + 4, _width); xx++)
                    {
                        int value = luma[(yy * stride) + xx];
                        sum += value;
                        count++;
                        if (rgba[(((yy * _width) + xx) * 4) + 3] == 0)
                        {
                            transparent++;
                        }
                        else
                        {
                            visibleSum += value;
                            visibleCount++;
                        }
                    }
                }

                if (transparent == 0)
                    continue;

                var fill = (byte)(visibleCount > 0 ? (visibleSum + (visibleCount / 2)) / visibleCount : (sum + (count / 2)) / count);
                for (var yy = by; yy < Math.Min(by + 4, _height); yy++)
                {
                    for (var xx = bx; xx < Math.Min(bx + 4, _width); xx++)
                    {
                        if (visibleCount == 0 || rgba[(((yy * _width) + xx) * 4) + 3] == 0)
                        {
                            luma[(yy * stride) + xx] = fill;
                        }
                    }
                }
            }
        }
    }

    private void EncodeFrame()
    {
        _reconstruction = Vp8Planes.Create(_scope, _width, _height);
        AnalyzeFrame();
        ChooseFilterLevel();
        _reconstruction.Dispose();
        UpdateProbabilities();
    }

    /// <summary>
    /// Gives each run of fully transparent 8x8 blocks of a block row (4x4 in chroma) one value: the value of the transparent
    /// block above the first block of the run, or the value of that first block (as libwebp's <c>WebPCleanupTransparentArea</c>).
    /// A transparent area then has a single value that the blocks predict exactly, so hidden areas cost almost no bits.
    /// </summary>
    private void FlattenTransparentRuns(ReadOnlySpan<byte> rgba)
    {
        var y = _source.Y;
        var u = _source.U;
        var v = _source.V;
        var yStride = _source.YStride;
        var uvStride = _source.UVStride;
        var transparentAbove = new bool[(_width + 7) / 8];
        for (var by = 0; by < _height; by += 8)
        {
            var blockHeight = Math.Min(8, _height - by);
            var startRun = true;
            byte fillY = 0, fillU = 0, fillV = 0;
            for (var bx = 0; bx < _width; bx += 8)
            {
                var blockWidth = Math.Min(8, _width - bx);
                if (!IsTransparentBlock(rgba, bx, by, blockWidth, blockHeight))
                {
                    startRun = true;
                    transparentAbove[bx / 8] = false;
                    continue;
                }

                if (startRun)
                {
                    // The transparent block above already holds the value of its run
                    var source = transparentAbove[bx / 8] ? by - 8 : by;
                    fillY = y[(source * yStride) + bx];
                    fillU = u[(source / 2 * uvStride) + (bx / 2)];
                    fillV = v[(source / 2 * uvStride) + (bx / 2)];
                    startRun = false;
                }

                transparentAbove[bx / 8] = true;

                for (var row = by; row < by + blockHeight; row++)
                {
                    y.Slice((row * yStride) + bx, blockWidth).Fill(fillY);
                }

                var chromaWidth = (blockWidth + 1) / 2;
                for (var row = by / 2; row < (by + blockHeight + 1) / 2; row++)
                {
                    u.Slice((row * uvStride) + (bx / 2), chromaWidth).Fill(fillU);
                    v.Slice((row * uvStride) + (bx / 2), chromaWidth).Fill(fillV);
                }
            }
        }
    }

    private bool IsTransparentBlock(ReadOnlySpan<byte> rgba, int x, int y, int width, int height)
    {
        for (var row = y; row < y + height; row++)
        {
            var pixels = rgba.Slice(((row * _width) + x) * 4, width * 4);
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                    return false;
            }
        }

        return true;
    }

    /// <summary>Chooses the modes of every macroblock, quantizes its residuals and reconstructs it.</summary>
    private void AnalyzeFrame()
    {
        _modeBitsUsed = 0;
        _modeBitWeight = 1;
        var aboveModes = new byte[_mbWidth * 4];
        Span<byte> leftModes = stackalloc byte[4];
        var aboveNonZero = new byte[_mbWidth * 9];
        Span<byte> leftNonZero = stackalloc byte[9];
        Array.Clear(_counts);
        Vp8Tables.DefaultTokenProbabilities.CopyTo(_probabilities);
        DefaultLevelCosts.CopyTo(LevelCosts);
        var refreshInterval = Math.Max(96, _macroblocks.Length / ProbabilityRefreshes);
        var refresh = refreshInterval;
        var sink = new CountSink(_counts);
        for (var mbY = 0; mbY < _mbHeight; mbY++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            leftModes.Clear();
            leftNonZero.Clear();
            for (var mbX = 0; mbX < _mbWidth; mbX++)
            {
                AnalyzeMacroblock(mbX, mbY, aboveModes.AsSpan(mbX * 4, 4), leftModes, aboveNonZero.AsSpan(mbX * 9, 9), leftNonZero, ref sink);
                if (--refresh == 0)
                {
                    refresh = refreshInterval;
                    EstimateProbabilities();
                    UpdateLevelCosts();
                }
            }
        }
    }

    private void AnalyzeMacroblock(int mbX, int mbY, Span<byte> aboveModes, Span<byte> leftModes, Span<byte> aboveNonZero, Span<byte> leftNonZero, ref CountSink sink)
    {
        var index = (mbY * _mbWidth) + mbX;
        var levels = GetLevels(index);
        levels.Clear();
        var info = new Macroblock { Segment = _macroblocks[index].Segment };
        _segment = _segments[info.Segment];
        var recon = _reconstruction.Y;
        var stride = _reconstruction.YStride;
        var offset = (mbY * 16 * stride) + (mbX * 16);

        // The mode bits this macroblock may use while every later one can still afford the cheapest modes (infinite without
        // budget); the cheapest modes are always allowed
        var modeBitLimit = _modeBitBudget - _modeBitsUsed - ((_macroblocks.Length - index - 1) * (MinLumaModeBits + MinChromaModeBits));
        var modeLambda = _segment.Lambda * _modeBitWeight;

        // 16x16 luma modes
        Span<short> bestLevels = stackalloc short[17 * 16];
        Span<short> trialLevels = stackalloc short[17 * 16];
        Span<byte> bestPixels = stackalloc byte[256];
        var bestMode = Vp8Tables.DcPred;
        var bestCost = double.MaxValue;
        for (var mode = Vp8Tables.DcPred; mode <= Vp8Tables.TmPred; mode++)
        {
            if (YModeCosts[mode] > MinLumaModeBits && YModeCosts[mode] + MinChromaModeBits > modeBitLimit)
                continue;

            double cost;
            var modeCost = modeLambda * YModeCosts[mode];
            if (Vp8EncoderKernels.IsSupported)
            {
                // The costs are not negative and their sums are monotonic: a mode whose bits alone cost the best cost cannot be chosen
                if (modeCost >= bestCost)
                    continue;

                Vp8Reconstruction.PredictBlock(recon, stride, offset, 16, mbX, mbY, mode);
                cost = EncodeLuma16Vector(offset, trialLevels, aboveNonZero, leftNonZero, modeCost, bestCost, trellis: false);
            }
            else
            {
                Vp8Reconstruction.PredictBlock(recon, stride, offset, 16, mbX, mbY, mode);
                cost = EncodeLuma16(offset, trialLevels, aboveNonZero, leftNonZero, trellis: false) + modeCost;
            }

            if (cost < bestCost)
            {
                bestCost = cost;
                bestMode = mode;
                trialLevels.CopyTo(bestLevels);
                CopyBlock(recon, stride, offset, bestPixels, 16);
            }
        }

        if (_trellis)
        {
            Vp8Reconstruction.PredictBlock(recon, stride, offset, 16, mbX, mbY, bestMode);
            var modeCost = modeLambda * YModeCosts[bestMode];
            var cost = Vp8EncoderKernels.IsSupported
                ? EncodeLuma16Vector(offset, trialLevels, aboveNonZero, leftNonZero, modeCost, bestCost, trellis: true)
                : EncodeLuma16(offset, trialLevels, aboveNonZero, leftNonZero, trellis: true) + modeCost;
            if (cost < bestCost)
            {
                bestCost = cost;
                trialLevels.CopyTo(bestLevels);
                CopyBlock(recon, stride, offset, bestPixels, 16);
            }
        }

        var useSubBlocks = false;
        var lumaModeBits = YModeCosts[bestMode];
        Span<byte> subModes = stackalloc byte[16];
        if (_effort >= 2 && YModeCosts[Vp8Tables.BPred] + MinChromaModeBits <= modeBitLimit)
        {
            Span<short> subLevels = stackalloc short[16 * 16];
            var subModeCost = modeLambda * YModeCosts[Vp8Tables.BPred];
            var subCost = Vp8EncoderKernels.IsSupported
                ? EncodeSubBlocksVector(mbX, mbY, offset, subModes, subLevels, aboveModes, leftModes, aboveNonZero, leftNonZero, subModeCost, bestCost, out var subModeBits)
                : EncodeSubBlocks(mbX, mbY, offset, subModes, subLevels, aboveModes, leftModes, aboveNonZero, leftNonZero, subModeCost, bestCost, out subModeBits);
            subModeBits += YModeCosts[Vp8Tables.BPred];
            if (subCost < bestCost && subModeBits + MinChromaModeBits <= modeBitLimit)
            {
                lumaModeBits = subModeBits;
                useSubBlocks = true;
                subLevels.CopyTo(levels[..(16 * 16)]);
            }
        }

        if (useSubBlocks)
        {
            info.YMode = Vp8Tables.BPred;
            info.SetSubModes(subModes);
        }
        else
        {
            info.YMode = (byte)bestMode;
            RestoreBlock(recon, stride, offset, bestPixels, 16);
            bestLevels[..(16 * 16)].CopyTo(levels[..(16 * 16)]);
            bestLevels.Slice(16 * 16, 16).CopyTo(levels.Slice(24 * 16, 16));
            var implied = bestMode switch
            {
                Vp8Tables.VPred => Vp8Tables.BVePred,
                Vp8Tables.HPred => Vp8Tables.BHePred,
                Vp8Tables.TmPred => Vp8Tables.BTmPred,
                _ => Vp8Tables.BDcPred,
            };
            aboveModes.Fill((byte)implied);
            leftModes.Fill((byte)implied);
        }

        // Chroma
        var uvStride = _reconstruction.UVStride;
        var uvOffset = (mbY * 8 * uvStride) + (mbX * 8);
        Span<short> uvLevels = stackalloc short[8 * 16];
        Span<short> bestUv = stackalloc short[8 * 16];
        Span<byte> bestU = stackalloc byte[64];
        Span<byte> bestV = stackalloc byte[64];
        var bestUvMode = Vp8Tables.DcPred;
        bestCost = double.MaxValue;
        for (var mode = Vp8Tables.DcPred; mode <= Vp8Tables.TmPred; mode++)
        {
            if (UVModeCosts[mode] > MinChromaModeBits && lumaModeBits + UVModeCosts[mode] > modeBitLimit)
                continue;

            var modeCost = _segment.ChromaLambda * _modeBitWeight * UVModeCosts[mode];
            if (Vp8EncoderKernels.IsSupported && modeCost >= bestCost)
                continue;

            Vp8Reconstruction.PredictBlock(_reconstruction.U, uvStride, uvOffset, 8, mbX, mbY, mode);
            Vp8Reconstruction.PredictBlock(_reconstruction.V, uvStride, uvOffset, 8, mbX, mbY, mode);
            var cost = Vp8EncoderKernels.IsSupported
                ? EncodeChromaVector(uvOffset, uvLevels, aboveNonZero, leftNonZero, modeCost, bestCost, trellis: false)
                : EncodeChroma(uvOffset, uvLevels, aboveNonZero, leftNonZero, trellis: false) + modeCost;
            if (cost < bestCost)
            {
                bestCost = cost;
                bestUvMode = mode;
                uvLevels.CopyTo(bestUv);
                CopyBlock(_reconstruction.U, uvStride, uvOffset, bestU, 8);
                CopyBlock(_reconstruction.V, uvStride, uvOffset, bestV, 8);
            }
        }

        if (_trellis)
        {
            Vp8Reconstruction.PredictBlock(_reconstruction.U, uvStride, uvOffset, 8, mbX, mbY, bestUvMode);
            Vp8Reconstruction.PredictBlock(_reconstruction.V, uvStride, uvOffset, 8, mbX, mbY, bestUvMode);
            var modeCost = _segment.ChromaLambda * _modeBitWeight * UVModeCosts[bestUvMode];
            var cost = Vp8EncoderKernels.IsSupported
                ? EncodeChromaVector(uvOffset, uvLevels, aboveNonZero, leftNonZero, modeCost, bestCost, trellis: true)
                : EncodeChroma(uvOffset, uvLevels, aboveNonZero, leftNonZero, trellis: true) + modeCost;
            if (cost < bestCost)
            {
                uvLevels.CopyTo(bestUv);
                CopyBlock(_reconstruction.U, uvStride, uvOffset, bestU, 8);
                CopyBlock(_reconstruction.V, uvStride, uvOffset, bestV, 8);
            }
        }

        info.UVMode = (byte)bestUvMode;
        RestoreBlock(_reconstruction.U, uvStride, uvOffset, bestU, 8);
        RestoreBlock(_reconstruction.V, uvStride, uvOffset, bestV, 8);
        bestUv.CopyTo(levels.Slice(16 * 16, 8 * 16));

        // Contexts for the rate estimates of the following macroblocks (exact: the same rules as the decoder)
        info.HasCoefficients = levels.ContainsAnyExcept((short)0);
        CountMacroblockTokens(levels, info, aboveNonZero, leftNonZero, ref sink);
        _macroblocks[index] = info;

        _modeBitsUsed += lumaModeBits + UVModeCosts[bestUvMode];
        if (!double.IsPositiveInfinity(_modeBitBudget))
        {
            // Pacing: the weight rises while the modes use more than the share of the budget of the macroblocks done so far
            var share = _modeBitBudget * (index + 1) / _macroblocks.Length;
            _modeBitWeight = _modeBitsUsed > share ? Math.Min(_modeBitWeight * 1.1, MaxModeBitWeight) : Math.Max(1, _modeBitWeight / 1.1);
        }
    }

    /// <summary>Quantizes and reconstructs a 16x16 luma prediction already written at <paramref name="offset"/>.</summary>
    /// <returns>The rate-distortion cost of the residuals.</returns>
    private double EncodeLuma16(int offset, Span<short> levels, ReadOnlySpan<byte> aboveNonZero, ReadOnlySpan<byte> leftNonZero, bool trellis)
    {
        var recon = _reconstruction.Y;
        var source = _source.Y;
        var stride = _reconstruction.YStride;
        Span<int> residual = stackalloc int[16];
        Span<int> coefficients = stackalloc int[16 * 16];
        Span<int> dc = stackalloc int[16];
        for (var block = 0; block < 16; block++)
        {
            var blockOffset = offset + ((block >> 2) * 4 * stride) + ((block & 3) * 4);
            GetResidual(source, recon, stride, blockOffset, residual);
            Vp8ForwardTransforms.ForwardDctColumns(residual, coefficients.Slice(block * 16, 16));
            dc[block] = coefficients[block * 16];
        }

        // Y2: the Walsh-Hadamard transform of the DC coefficients
        Span<int> y2 = stackalloc int[16];
        Vp8ForwardTransforms.ForwardWalshHadamard(dc, y2);
        var y2Levels = levels.Slice(16 * 16, 16);
        if (trellis)
        {
            QuantizeTrellis(LevelCosts, y2, y2Levels, _segment.Quantizer.Y2Dc, _segment.Quantizer.Y2Ac, 0, 1, aboveNonZero[8] + leftNonZero[8], _segment.Y2TrellisLambda);
        }
        else
        {
            Quantize(y2, y2Levels, _segment.Quantizer.Y2Dc, _segment.Quantizer.Y2Ac, first: 0);
        }

        Span<short> dequantizedY2 = stackalloc short[16];
        Dequantize(y2Levels, dequantizedY2, _segment.Quantizer.Y2Dc, _segment.Quantizer.Y2Ac);
        Span<short> blocks = stackalloc short[16 * 16];
        blocks.Clear();
        Vp8Transforms.InverseWalshHadamard(dequantizedY2, blocks);

        var bits = TokenBits(y2Levels, 0, 1, aboveNonZero[8] + leftNonZero[8]);
        Span<byte> above = stackalloc byte[4];
        Span<byte> left = stackalloc byte[4];
        aboveNonZero[..4].CopyTo(above);
        leftNonZero[..4].CopyTo(left);
        for (var block = 0; block < 16; block++)
        {
            var blockLevels = levels.Slice(block * 16, 16);
            Quantize(coefficients.Slice(block * 16, 16), blockLevels, _segment.Quantizer.YDc, _segment.Quantizer.YAc, first: 1);
            var context = above[block & 3] + left[block >> 2];
            if (trellis && HasLevels(blockLevels, 1))
            {
                QuantizeTrellis(LevelCosts, coefficients.Slice(block * 16, 16), blockLevels, _segment.Quantizer.YDc, _segment.Quantizer.YAc, 1, 0, context, _segment.LumaTrellisLambda);
            }

            bits += TokenBits(blockLevels, 1, 0, context);
            var nonZero = HasLevels(blockLevels, 1) ? (byte)1 : (byte)0;
            above[block & 3] = left[block >> 2] = nonZero;

            var dequantized = blocks.Slice(block * 16, 16);
            for (var i = 1; i < 16; i++)
            {
                dequantized[i] = (short)(blockLevels[i] * _segment.Quantizer.YAc);
            }

            var blockOffset = offset + ((block >> 2) * 4 * stride) + ((block & 3) * 4);
            Vp8Transforms.InverseDctAdd(dequantized, recon[blockOffset..], stride);
        }

        return Distortion(source, recon, stride, offset, 16) + (_segment.Lambda * bits);
    }

    /// <summary>Chooses, quantizes and reconstructs the 16 sub-blocks of a B_PRED macroblock in raster order.</summary>
    /// <returns>The rate-distortion cost of the sub-blocks; <paramref name="modeBits"/> receives the bits of their modes.</returns>
    private double EncodeSubBlocks(int mbX, int mbY, int offset, Span<byte> subModes, Span<short> levels, Span<byte> aboveModes, Span<byte> leftModes, ReadOnlySpan<byte> aboveNonZero, ReadOnlySpan<byte> leftNonZero, double modeCost, double limit, out double modeBits)
    {
        modeBits = 0;
        var modeWeight = _modeBitWeight;
        var recon = _reconstruction.Y;
        var source = _source.Y;
        var stride = _reconstruction.YStride;
        Span<byte> aboveRight = stackalloc byte[4];
        Vp8Reconstruction.GetMacroblockAboveRight(recon, stride, mbX, mbY, _mbWidth, aboveRight);
        Span<byte> modesAbove = stackalloc byte[4];
        Span<byte> modesLeft = stackalloc byte[4];
        aboveModes.CopyTo(modesAbove);
        leftModes.CopyTo(modesLeft);
        Span<byte> nzAbove = stackalloc byte[4];
        Span<byte> nzLeft = stackalloc byte[4];
        aboveNonZero[..4].CopyTo(nzAbove);
        leftNonZero[..4].CopyTo(nzLeft);
        Span<int> residual = stackalloc int[16];
        Span<int> coefficients = stackalloc int[16];
        Span<short> trial = stackalloc short[16];
        Span<short> best = stackalloc short[16];
        Span<short> dequantized = stackalloc short[16];
        Span<byte> bestPixels = stackalloc byte[16];
        Span<byte> edge = stackalloc byte[Vp8Reconstruction.SubBlockEdgeLength];
        Span<byte> sourcePixels = stackalloc byte[16];
        Span<byte> pixels = stackalloc byte[16];
        var modeCount = _effort >= 4 ? 10 : 6;
        var candidateCount = Math.Min(modeCount, _candidateCount);
        Span<float> scores = stackalloc float[12];
        scores.Fill(float.PositiveInfinity);
        var lambda = _segment.Lambda;
        var total = 0.0;
        for (var block = 0; block < 16; block++)
        {
            var bx = block & 3;
            var by = block >> 2;
            var blockOffset = offset + (by * 4 * stride) + (bx * 4);
            var px = (mbX * 16) + (bx * 4);
            var py = (mbY * 16) + (by * 4);
            var context = nzAbove[bx] + nzLeft[by];
            var modeCosts = BModeCosts.AsSpan(((modesAbove[bx] * 10) + modesLeft[by]) * 10, 10);
            var firstNode = _probabilities[(3 * 8 * 3 * Vp8Tables.TokenNodes) + (context * Vp8Tables.TokenNodes)];
            var firstBit = Math.Min(IntegerBitCosts[firstNode], IntegerBitCosts[256 - firstNode]) * (1 / 256.0);
            var bestCost = double.MaxValue;
            var bestMode = 0;

            // The edge and the source of the block do not change while its modes are tried: every mode is predicted,
            // reconstructed and measured in local 4x4 buffers, and only the best reconstruction is written to the plane
            Vp8Reconstruction.GetSubBlockEdge(recon, stride, blockOffset, px, py, bx == 3 ? aboveRight : default, edge);
            CopyBlock(source, stride, blockOffset, sourcePixels, 4);
            for (var mode = 0; mode < modeCount; mode++)
            {
                Vp8Reconstruction.PredictSubBlock(edge, mode, pixels);
                scores[mode] = (float)(Distortion(sourcePixels, pixels, 4, 0, 4) + (lambda * modeWeight * modeCosts[mode]));
            }

            for (var candidate = 0; candidate < candidateCount; candidate++)
            {
                var mode = scores.IndexOf(Min(scores));
                scores[mode] = float.PositiveInfinity;
                var bits = lambda * (firstBit + (modeWeight * modeCosts[mode]));
                if (bits >= bestCost || total + bits + modeCost >= limit)
                    continue;

                Vp8Reconstruction.PredictSubBlock(edge, mode, pixels);
                GetColumnResidual(sourcePixels, pixels, residual);
                Vp8ForwardTransforms.ForwardDctColumns(residual, coefficients);
                Quantize(coefficients, trial, _segment.Quantizer.YDc, _segment.Quantizer.YAc, first: 0);
                Dequantize(trial, dequantized, _segment.Quantizer.YDc, _segment.Quantizer.YAc);
                Vp8Transforms.InverseDctAdd(dequantized, pixels, 4);
                var distortion = Distortion(sourcePixels, pixels, 4, 0, 4);
                var bound = distortion + bits;
                if (bound >= bestCost || total + bound + modeCost >= limit)
                    continue;

                var cost = distortion + (lambda * (TokenBits(trial, 0, 3, context) + (modeWeight * modeCosts[mode])));
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestMode = mode;
                    trial.CopyTo(best);
                    pixels.CopyTo(bestPixels);
                }
            }

            // Every mode makes the macroblock cost at least the limit
            if (bestCost == double.MaxValue)
                return double.PositiveInfinity;

            if (_trellis && HasLevels(best, 0))
            {
                Vp8Reconstruction.PredictSubBlock(edge, bestMode, bestPixels);
                GetColumnResidual(sourcePixels, bestPixels, residual);
                Vp8ForwardTransforms.ForwardDctColumns(residual, coefficients);
                QuantizeTrellis(LevelCosts, coefficients, best, _segment.Quantizer.YDc, _segment.Quantizer.YAc, 0, 3, context, _segment.LumaTrellisLambda);
                Dequantize(best, dequantized, _segment.Quantizer.YDc, _segment.Quantizer.YAc);
                Vp8Transforms.InverseDctAdd(dequantized, bestPixels, 4);
                bestCost = Distortion(sourcePixels, bestPixels, 4, 0, 4) + (lambda * (TokenBits(best, 0, 3, context) + (modeWeight * modeCosts[bestMode])));
            }

            RestoreBlock(recon, stride, blockOffset, bestPixels, 4);
            best.CopyTo(levels.Slice(block * 16, 16));
            subModes[block] = (byte)bestMode;
            modeBits += modeCosts[bestMode];
            modesAbove[bx] = modesLeft[by] = (byte)bestMode;
            nzAbove[bx] = nzLeft[by] = HasLevels(best, 0) ? (byte)1 : (byte)0;
            total += bestCost;
            if (total + modeCost >= limit)
                return double.PositiveInfinity;
        }

        modesAbove.CopyTo(aboveModes);
        modesLeft.CopyTo(leftModes);
        return total + modeCost;

        static float Min(ReadOnlySpan<float> values)
        {
            var minimum = values[0];
            foreach (var value in values)
            {
                minimum = Math.Min(minimum, value);
            }

            return minimum;
        }

        // Column-major residuals (ForwardDctColumns)
        static void GetColumnResidual(ReadOnlySpan<byte> source, ReadOnlySpan<byte> prediction, Span<int> residual)
        {
            for (var i = 0; i < 16; i++)
            {
                residual[((i & 3) * 4) + (i >> 2)] = source[i] - prediction[i];
            }
        }
    }

    /// <summary>
    /// <see cref="EncodeSubBlocks"/> plus <paramref name="modeCost"/> with the vector kernels: the source and the predictions of a
    /// sub-block are column-major vectors, and each mode is transformed, quantized, reconstructed and measured in registers
    /// (the same values and costs, in the same order).
    /// </summary>
    /// <remarks>
    /// The costs are not negative and their sums are monotonic: a mode is skipped as soon as a lower bound of its cost (its mode
    /// bits and the cheaper value of the first boolean of its tokens, then its distortion too) is not below the best cost of its
    /// sub-block, or would bring the cost of the macroblock to <paramref name="limit"/>; the search stops when the macroblock
    /// cannot cost less than <paramref name="limit"/>. The modes that are skipped could not be chosen: the result is the same.
    /// </remarks>
    /// <returns>The rate-distortion cost of the sub-blocks and <paramref name="modeCost"/>, or infinity when it is not below <paramref name="limit"/>.</returns>
    private double EncodeSubBlocksVector(int mbX, int mbY, int offset, Span<byte> subModes, Span<short> levels, Span<byte> aboveModes, Span<byte> leftModes, ReadOnlySpan<byte> aboveNonZero, ReadOnlySpan<byte> leftNonZero, double modeCost, double limit, out double modeBits)
    {
        modeBits = 0;
        var modeWeight = _modeBitWeight;
        var lambda = _segment.Lambda;
        var recon = _reconstruction.Y;
        var source = _source.Y;
        var stride = _reconstruction.YStride;
        Span<byte> aboveRight = stackalloc byte[4];
        Vp8Reconstruction.GetMacroblockAboveRight(recon, stride, mbX, mbY, _mbWidth, aboveRight);
        Span<byte> modesAbove = stackalloc byte[4];
        Span<byte> modesLeft = stackalloc byte[4];
        aboveModes.CopyTo(modesAbove);
        leftModes.CopyTo(modesLeft);
        Span<byte> nzAbove = stackalloc byte[4];
        Span<byte> nzLeft = stackalloc byte[4];
        aboveNonZero[..4].CopyTo(nzAbove);
        leftNonZero[..4].CopyTo(nzLeft);
        Span<short> trial = stackalloc short[16];
        Span<byte> edge = stackalloc byte[Vp8Reconstruction.SubBlockEdgeLength];
        var modeCount = _effort >= 4 ? 10 : 6;
        var allModeCosts = BModeCosts;
        var candidateCount = Math.Min(modeCount, _candidateCount);
        Span<float> scores = stackalloc float[12];
        scores.Fill(float.PositiveInfinity);
        var total = 0.0;
        for (var block = 0; block < 16; block++)
        {
            var bx = block & 3;
            var by = block >> 2;
            var blockOffset = offset + (by * 4 * stride) + (bx * 4);
            var context = nzAbove[bx] + nzLeft[by];
            var modeCosts = allModeCosts.AsSpan(((modesAbove[bx] * 10) + modesLeft[by]) * 10, 10);
            var firstNode = _probabilities[(3 * 8 * 3 * Vp8Tables.TokenNodes) + (context * Vp8Tables.TokenNodes)];
            var firstBit = Math.Min(IntegerBitCosts[firstNode], IntegerBitCosts[256 - firstNode]) * (1 / 256.0);
            var bestCost = double.MaxValue;
            var bestMode = 0;
            var bestLow = Vector128<short>.Zero;
            var bestHigh = Vector128<short>.Zero;
            var bestPixels = Vector128<byte>.Zero;
            Vp8Reconstruction.GetSubBlockEdge(recon, stride, blockOffset, (mbX * 16) + (bx * 4), (mbY * 16) + (by * 4), bx == 3 ? aboveRight : default, edge);
            var predictor = new Vp8EncoderKernels.SubBlockPredictor(edge);
            var sourcePixels = Vp8EncoderKernels.LoadColumns(source, blockOffset, stride);


            // The modes in the order of the error of their prediction and their bits: the best ones first make the bounds tight, and
            // the last ones are not tried below the effort of the exhaustive search
            for (var mode = 0; mode < modeCount; mode++)
            {
                scores[mode] = (float)(Vp8EncoderKernels.SquaredError(sourcePixels, predictor.Predict(mode)) + (lambda * modeWeight * modeCosts[mode]));
            }

            for (var candidate = 0; candidate < candidateCount; candidate++)
            {
                var mode = Vp8EncoderKernels.IndexOfMinimum(scores);
                scores[mode] = float.PositiveInfinity;

                // Lower bounds of the cost: the mode bits and the first boolean of the tokens (enough for flat blocks, whose best
                // cost is small), then the distortion too
                var bits = lambda * (firstBit + (modeWeight * modeCosts[mode]));
                if (bits >= bestCost || total + bits + modeCost >= limit)
                    continue;

                var prediction = predictor.Predict(mode);
                if (!Vp8EncoderKernels.TryEncodeBlock(sourcePixels, prediction, _segment.LumaQuantizer, out var low, out var high, out var pixels))
                {
                    Vp8EncoderKernels.EncodeBlockReference(sourcePixels, prediction, _segment.Quantizer.YDc, _segment.Quantizer.YAc, out low, out high, out pixels);
                }

                double distortion = Vp8EncoderKernels.SquaredError(sourcePixels, pixels);

                var bound = distortion + bits;
                if (bound >= bestCost || total + bound + modeCost >= limit)
                    continue;

                low.CopyTo(trial);
                high.CopyTo(trial[8..]);
                var cost = distortion + (lambda * (TokenBits(trial, 0, 3, context) + (modeWeight * modeCosts[mode])));
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestMode = mode;
                    bestLow = low;
                    bestHigh = high;
                    bestPixels = pixels;
                }
            }

            // Every mode makes the macroblock cost at least the limit
            if (bestCost == double.MaxValue)
                return double.PositiveInfinity;

            var blockLevels = levels.Slice(block * 16, 16);
            if (_trellis && (bestLow | bestHigh) != Vector128<short>.Zero)
            {
                var prediction = predictor.Predict(bestMode);
                QuantizeTrellis(sourcePixels, prediction, blockLevels, _segment.Quantizer.YDc, _segment.Quantizer.YAc, 0, 3, context, _segment.LumaTrellisLambda);
                bestLow = Vector128.Create((ReadOnlySpan<short>)blockLevels[..8]);
                bestHigh = Vector128.Create((ReadOnlySpan<short>)blockLevels[8..]);
                bestPixels = Vp8EncoderKernels.Reconstruct(prediction, bestLow, bestHigh, _segment.LumaQuantizer);
                bestCost = Vp8EncoderKernels.SquaredError(sourcePixels, bestPixels) + (lambda * (TokenBits(blockLevels, 0, 3, context) + (modeWeight * modeCosts[bestMode])));
            }
            else
            {
                bestLow.CopyTo(blockLevels);
                bestHigh.CopyTo(blockLevels[8..]);
            }

            Vp8EncoderKernels.StoreColumns(recon, blockOffset, stride, bestPixels);
            subModes[block] = (byte)bestMode;
            modeBits += modeCosts[bestMode];
            modesAbove[bx] = modesLeft[by] = (byte)bestMode;
            nzAbove[bx] = nzLeft[by] = (bestLow | bestHigh) != Vector128<short>.Zero ? (byte)1 : (byte)0;
            total += bestCost;
            if (total + modeCost >= limit)
                return double.PositiveInfinity;
        }

        modesAbove.CopyTo(aboveModes);
        modesLeft.CopyTo(leftModes);
        return total + modeCost;
    }

    private double EncodeChroma(int offset, Span<short> levels, ReadOnlySpan<byte> aboveNonZero, ReadOnlySpan<byte> leftNonZero, bool trellis)
    {
        var stride = _reconstruction.UVStride;
        Span<int> residual = stackalloc int[16];
        Span<int> coefficients = stackalloc int[16];
        Span<short> dequantized = stackalloc short[16];
        var bits = 0.0;
        var distortion = 0.0;
        Span<byte> above = stackalloc byte[2];
        Span<byte> left = stackalloc byte[2];
        for (var plane = 0; plane < 2; plane++)
        {
            var source = plane == 0 ? _source.U : _source.V;
            var recon = plane == 0 ? _reconstruction.U : _reconstruction.V;
            var context = 4 + (plane * 2);
            aboveNonZero.Slice(context, 2).CopyTo(above);
            leftNonZero.Slice(context, 2).CopyTo(left);
            for (var block = 0; block < 4; block++)
            {
                var blockOffset = offset + ((block >> 1) * 4 * stride) + ((block & 1) * 4);
                var blockLevels = levels.Slice(((plane * 4) + block) * 16, 16);
                GetResidual(source, recon, stride, blockOffset, residual);
                Vp8ForwardTransforms.ForwardDctColumns(residual, coefficients);
                Quantize(coefficients, blockLevels, _segment.Quantizer.UVDc, _segment.Quantizer.UVAc, first: 0);
                if (trellis && HasLevels(blockLevels, 0))
                {
                    QuantizeTrellis(LevelCosts, coefficients, blockLevels, _segment.Quantizer.UVDc, _segment.Quantizer.UVAc, 0, 2, above[block & 1] + left[block >> 1], _segment.ChromaTrellisLambda);
                }

                bits += TokenBits(blockLevels, 0, 2, above[block & 1] + left[block >> 1]);
                above[block & 1] = left[block >> 1] = HasLevels(blockLevels, 0) ? (byte)1 : (byte)0;
                Dequantize(blockLevels, dequantized, _segment.Quantizer.UVDc, _segment.Quantizer.UVAc);
                Vp8Transforms.InverseDctAdd(dequantized, recon[blockOffset..], stride);
            }

            distortion += Distortion(source, recon, stride, offset, 8);
        }

        return distortion + (_segment.ChromaLambda * bits);
    }

    /// <summary>
    /// <see cref="EncodeLuma16"/> plus <paramref name="modeCost"/> with the vector kernels (the same levels, pixels and costs, in the
    /// same order). The search stops as soon as the distortion and <paramref name="modeCost"/> are not below <paramref name="limit"/>.
    /// </summary>
    /// <returns>The rate-distortion cost of the mode, or infinity when it is not below <paramref name="limit"/>.</returns>
    private double EncodeLuma16Vector(int offset, Span<short> levels, ReadOnlySpan<byte> aboveNonZero, ReadOnlySpan<byte> leftNonZero, double modeCost, double limit, bool trellis)
    {
        var recon = _reconstruction.Y;
        var source = _source.Y;
        var stride = _reconstruction.YStride;
        Span<int> coefficients = stackalloc int[16 * 16];
        Span<int> dc = stackalloc int[16];
        for (var block = 0; block < 16; block++)
        {
            var blockOffset = offset + ((block >> 2) * 4 * stride) + ((block & 3) * 4);
            Vp8EncoderKernels.ForwardDct(Vp8EncoderKernels.LoadColumns(source, blockOffset, stride), Vp8EncoderKernels.LoadColumns(recon, blockOffset, stride), out var c0, out var c1, out var c2, out var c3);
            var blockCoefficients = coefficients.Slice(block * 16, 16);
            c0.CopyTo(blockCoefficients);
            c1.CopyTo(blockCoefficients[4..]);
            c2.CopyTo(blockCoefficients[8..]);
            c3.CopyTo(blockCoefficients[12..]);
            dc[block] = c0.ToScalar();
        }

        // Y2: the Walsh-Hadamard transform of the DC coefficients
        Span<int> y2 = stackalloc int[16];
        Vp8EncoderKernels.ForwardWalshHadamard(Vector128.Create((ReadOnlySpan<int>)dc[..4]), Vector128.Create((ReadOnlySpan<int>)dc[4..8]), Vector128.Create((ReadOnlySpan<int>)dc[8..12]), Vector128.Create((ReadOnlySpan<int>)dc[12..]), out var w0, out var w1, out var w2, out var w3);
        w0.CopyTo(y2);
        w1.CopyTo(y2[4..]);
        w2.CopyTo(y2[8..]);
        w3.CopyTo(y2[12..]);
        var y2Levels = levels.Slice(16 * 16, 16);
        if (trellis)
        {
            QuantizeTrellis(LevelCosts, y2, y2Levels, _segment.Quantizer.Y2Dc, _segment.Quantizer.Y2Ac, 0, 1, aboveNonZero[8] + leftNonZero[8], _segment.Y2TrellisLambda);
        }
        else
        {
            Quantize(y2, y2Levels, _segment.Quantizer.Y2Dc, _segment.Quantizer.Y2Ac, first: 0);
        }

        var y2Low = Vector128.WidenLower(Vector128.Create((ReadOnlySpan<short>)y2Levels[..8]));
        var y2High = Vector128.WidenUpper(Vector128.Create((ReadOnlySpan<short>)y2Levels[..8]));
        var y2Steps = Vector128.Create((int)_segment.Quantizer.Y2Ac);
        Vp8EncoderKernels.InverseWalshHadamard(
            Vp8EncoderKernels.Dequantize(y2Low, Vector128.Create(_segment.Quantizer.Y2Dc, _segment.Quantizer.Y2Ac, _segment.Quantizer.Y2Ac, _segment.Quantizer.Y2Ac)),
            Vp8EncoderKernels.Dequantize(y2High, y2Steps),
            Vp8EncoderKernels.Dequantize(Vector128.WidenLower(Vector128.Create((ReadOnlySpan<short>)y2Levels[8..])), y2Steps),
            Vp8EncoderKernels.Dequantize(Vector128.WidenUpper(Vector128.Create((ReadOnlySpan<short>)y2Levels[8..])), y2Steps),
            out w0,
            out w1,
            out w2,
            out w3);
        w0.CopyTo(dc);
        w1.CopyTo(dc[4..]);
        w2.CopyTo(dc[8..]);
        w3.CopyTo(dc[12..]);

        var bits = TokenBits(y2Levels, 0, 1, aboveNonZero[8] + leftNonZero[8]);
        Span<byte> above = stackalloc byte[4];
        Span<byte> left = stackalloc byte[4];
        aboveNonZero[..4].CopyTo(above);
        leftNonZero[..4].CopyTo(left);
        var step = _segment.LumaQuantizer.Step;
        long distortion = 0;
        for (var block = 0; block < 16; block++)
        {
            var blockLevels = levels.Slice(block * 16, 16);
            var blockCoefficients = coefficients.Slice(block * 16, 16);
            var context = above[block & 3] + left[block >> 2];
            if (!Vp8EncoderKernels.TryQuantize(_segment.LumaQuantizer, Vector128.Create((ReadOnlySpan<int>)blockCoefficients[..4]), Vector128.Create((ReadOnlySpan<int>)blockCoefficients[4..8]), Vector128.Create((ReadOnlySpan<int>)blockCoefficients[8..12]), Vector128.Create((ReadOnlySpan<int>)blockCoefficients[12..]), out var l0, out var l1, out var l2, out var l3))
            {
                QuantizeScalar(blockCoefficients, blockLevels, _segment.Quantizer.YDc, _segment.Quantizer.YAc, first: 1);
                var low = Vector128.Create((ReadOnlySpan<short>)blockLevels[..8]);
                var high = Vector128.Create((ReadOnlySpan<short>)blockLevels[8..]);
                l0 = Vector128.WidenLower(low);
                l1 = Vector128.WidenUpper(low);
                l2 = Vector128.WidenLower(high);
                l3 = Vector128.WidenUpper(high);
            }

            l0 = l0.WithElement(0, 0);
            if (trellis && (l0 | l1 | l2 | l3) != Vector128<int>.Zero)
            {
                QuantizeTrellis(LevelCosts, blockCoefficients, blockLevels, _segment.Quantizer.YDc, _segment.Quantizer.YAc, 1, 0, context, _segment.LumaTrellisLambda);
                var low = Vector128.Create((ReadOnlySpan<short>)blockLevels[..8]);
                var high = Vector128.Create((ReadOnlySpan<short>)blockLevels[8..]);
                l0 = Vector128.WidenLower(low);
                l1 = Vector128.WidenUpper(low);
                l2 = Vector128.WidenLower(high);
                l3 = Vector128.WidenUpper(high);
            }

            var levelsLow = Vector128.Narrow(l0, l1);
            var levelsHigh = Vector128.Narrow(l2, l3);
            levelsLow.CopyTo(blockLevels);
            levelsHigh.CopyTo(blockLevels[8..]);
            bits += TokenBits(blockLevels, 1, 0, context);
            above[block & 3] = left[block >> 2] = (levelsLow | levelsHigh) != Vector128<short>.Zero ? (byte)1 : (byte)0;

            var blockOffset = offset + ((block >> 2) * 4 * stride) + ((block & 3) * 4);
            var pixels = Vp8EncoderKernels.InverseDctAdd(
                Vp8EncoderKernels.LoadColumns(recon, blockOffset, stride),
                Vp8EncoderKernels.Dequantize(l0, step).WithElement(0, dc[block]),
                Vp8EncoderKernels.Dequantize(l1, step),
                Vp8EncoderKernels.Dequantize(l2, step),
                Vp8EncoderKernels.Dequantize(l3, step));
            Vp8EncoderKernels.StoreColumns(recon, blockOffset, stride, pixels);
            distortion += Vp8EncoderKernels.SquaredError(Vp8EncoderKernels.LoadColumns(source, blockOffset, stride), pixels);
            if (distortion + modeCost >= limit)
                return double.PositiveInfinity;
        }

        return distortion + (_segment.Lambda * bits) + modeCost;
    }

    /// <summary>
    /// <see cref="EncodeChroma"/> plus <paramref name="modeCost"/> with the vector kernels (the same levels, pixels and costs, in the
    /// same order). The search stops as soon as the distortion and <paramref name="modeCost"/> are not below <paramref name="limit"/>.
    /// </summary>
    /// <returns>The rate-distortion cost of the mode, or infinity when it is not below <paramref name="limit"/>.</returns>
    private double EncodeChromaVector(int offset, Span<short> levels, ReadOnlySpan<byte> aboveNonZero, ReadOnlySpan<byte> leftNonZero, double modeCost, double limit, bool trellis)
    {
        var stride = _reconstruction.UVStride;
        var bits = 0.0;
        var distortion = 0.0;
        Span<byte> above = stackalloc byte[2];
        Span<byte> left = stackalloc byte[2];
        for (var plane = 0; plane < 2; plane++)
        {
            var source = plane == 0 ? _source.U : _source.V;
            var recon = plane == 0 ? _reconstruction.U : _reconstruction.V;
            var context = 4 + (plane * 2);
            aboveNonZero.Slice(context, 2).CopyTo(above);
            leftNonZero.Slice(context, 2).CopyTo(left);
            long planeDistortion = 0;
            for (var block = 0; block < 4; block++)
            {
                var blockOffset = offset + ((block >> 1) * 4 * stride) + ((block & 1) * 4);
                var blockLevels = levels.Slice(((plane * 4) + block) * 16, 16);
                var sourcePixels = Vp8EncoderKernels.LoadColumns(source, blockOffset, stride);
                var prediction = Vp8EncoderKernels.LoadColumns(recon, blockOffset, stride);
                if (!Vp8EncoderKernels.TryEncodeBlock(sourcePixels, prediction, _segment.ChromaQuantizer, out var low, out var high, out var pixels))
                {
                    Vp8EncoderKernels.EncodeBlockReference(sourcePixels, prediction, _segment.Quantizer.UVDc, _segment.Quantizer.UVAc, out low, out high, out pixels);
                }

                low.CopyTo(blockLevels);
                high.CopyTo(blockLevels[8..]);
                if (trellis && (low | high) != Vector128<short>.Zero)
                {
                    QuantizeTrellis(sourcePixels, prediction, blockLevels, _segment.Quantizer.UVDc, _segment.Quantizer.UVAc, 0, 2, above[block & 1] + left[block >> 1], _segment.ChromaTrellisLambda);
                    low = Vector128.Create((ReadOnlySpan<short>)blockLevels[..8]);
                    high = Vector128.Create((ReadOnlySpan<short>)blockLevels[8..]);
                    pixels = Vp8EncoderKernels.Reconstruct(prediction, low, high, _segment.ChromaQuantizer);
                }

                bits += TokenBits(blockLevels, 0, 2, above[block & 1] + left[block >> 1]);
                above[block & 1] = left[block >> 1] = (low | high) != Vector128<short>.Zero ? (byte)1 : (byte)0;
                Vp8EncoderKernels.StoreColumns(recon, blockOffset, stride, pixels);
                planeDistortion += Vp8EncoderKernels.SquaredError(sourcePixels, pixels);
            }

            distortion += planeDistortion;
            if (distortion + modeCost >= limit)
                return double.PositiveInfinity;
        }

        return distortion + (_segment.ChromaLambda * bits) + modeCost;
    }

    private static void GetResidual(ReadOnlySpan<byte> source, ReadOnlySpan<byte> prediction, int stride, int offset, Span<int> residual)
    {
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var position = offset + (y * stride) + x;
                residual[(x * 4) + y] = source[position] - prediction[position];
            }
        }
    }

    /// <summary>Quantizes raster-order coefficients into raster-order levels (positions before <paramref name="first"/> are zero).</summary>
    /// <remarks>
    /// The divisions by the steps, which do not change in a block, are multiplications by their reciprocals followed by a
    /// correction (<see cref="Divide"/>): the levels are the ones of <see cref="QuantizeReference"/>.
    /// </remarks>
    internal static void Quantize(ReadOnlySpan<int> coefficients, Span<short> levels, int dcStep, int acStep, int first)
    {
        if (!Vector128.IsHardwareAccelerated || !TryQuantizeVector(coefficients, levels, dcStep, acStep, first))
        {
            QuantizeScalar(coefficients, levels, dcStep, acStep, first);
        }
    }

    /// <summary>
    /// <see cref="Quantize"/> 4 coefficients at a time: the quotients are single-precision divisions rounded down, exact while
    /// the numerators are below 2^24 (otherwise nothing is written and <see langword="false"/> is returned).
    /// </summary>
    /// <remarks>
    /// For integers <c>0 &lt;= n &lt; 2^24</c> and <c>d &gt; 0</c>, the correctly rounded quotient differs from <c>n / d</c> by at
    /// most <c>n / d * 2^-24 &lt; 1 / d</c>, which is less than the distance from a non-integer <c>n / d</c> to the next integer:
    /// its floor is the integer quotient. Integer quotients are exact.
    /// </remarks>
    private static bool TryQuantizeVector(ReadOnlySpan<int> coefficients, Span<short> levels, int dcStep, int acStep, int first)
    {
        coefficients = coefficients[..16];
        levels = levels[..16];
        var quantizer = new Vp8EncoderKernels.BlockQuantizer(dcStep, acStep);
        if (!Vp8EncoderKernels.TryQuantize(quantizer, Vector128.Create(coefficients[..4]), Vector128.Create(coefficients.Slice(4, 4)), Vector128.Create(coefficients.Slice(8, 4)), Vector128.Create(coefficients.Slice(12, 4)), out var l0, out var l1, out var l2, out var l3))
            return false;

        if (first > 0)
        {
            l0 = l0.WithElement(0, 0);
        }

        Vector128.Narrow(l0, l1).CopyTo(levels[..8]);
        Vector128.Narrow(l2, l3).CopyTo(levels.Slice(8, 8));
        return true;
    }

    /// <summary>The scalar version of <see cref="Quantize"/>, for any coefficient.</summary>
    internal static void QuantizeScalar(ReadOnlySpan<int> coefficients, Span<short> levels, int dcStep, int acStep, int first)
    {
        coefficients = coefficients[..16];
        levels = levels[..16];
        if (first > 0)
        {
            levels[0] = 0;
        }
        else
        {
            // Rounding to nearest for DC
            var magnitude = Math.Abs(coefficients[0]);
            var level = Math.Min((magnitude + (dcStep >> 1)) / dcStep, MaxLevel);
            levels[0] = (short)(coefficients[0] < 0 ? -level : level);
        }

        // A dead zone (2/3 of a step) for AC coefficients
        var divisor = 3 * acStep;
        var reciprocal = uint.MaxValue / (uint)divisor;
        for (var i = 1; i < 16; i++)
        {
            if (i < first)
            {
                levels[i] = 0;
                continue;
            }

            var magnitude = Math.Abs(coefficients[i]);
            var level = Math.Min(Divide((3 * magnitude) + acStep, divisor, reciprocal), MaxLevel);
            levels[i] = (short)(coefficients[i] < 0 ? -level : level);
        }
    }

    /// <summary>The reference of <see cref="Quantize"/>: one division per coefficient.</summary>
    internal static void QuantizeReference(ReadOnlySpan<int> coefficients, Span<short> levels, int dcStep, int acStep, int first)
    {
        for (var i = 0; i < 16; i++)
        {
            if (i < first)
            {
                levels[i] = 0;
                continue;
            }

            var step = i == 0 ? dcStep : acStep;
            var magnitude = Math.Abs(coefficients[i]);

            // Rounding offset: to nearest for DC, a dead zone (2/3 of a step) for AC coefficients
            var level = i == 0 ? (magnitude + (step >> 1)) / step : ((3 * magnitude) + step) / (3 * step);
            level = Math.Min(level, MaxLevel);
            levels[i] = (short)(coefficients[i] < 0 ? -level : level);
        }
    }

    /// <summary>
    /// Divides a non-negative number by a positive divisor whose reciprocal <c>floor((2^32 - 1) / divisor)</c> is known.
    /// </summary>
    /// <remarks>
    /// The reciprocal is between <c>2^32 / divisor - 1</c> and <c>2^32 / divisor</c>, so the high half of the product is the
    /// quotient or one less (the error is below <c>value / 2^32</c>, which is less than 1); one comparison corrects it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Divide(int value, int divisor, uint reciprocal)
    {
        var quotient = (int)(((ulong)(uint)value * reciprocal) >> 32);
        return (long)(quotient + 1) * divisor <= value ? quotient + 1 : quotient;
    }

    private static void Dequantize(ReadOnlySpan<short> levels, Span<short> dequantized, int dcStep, int acStep)
    {
        for (var i = 0; i < 16; i++)
        {
            dequantized[i] = (short)(levels[i] * (i == 0 ? dcStep : acStep));
        }
    }

    private static bool HasLevels(ReadOnlySpan<short> levels, int first)
    {
        for (var i = first; i < 16; i++)
        {
            if (levels[i] != 0)
                return true;
        }

        return false;
    }

    private static double Distortion(ReadOnlySpan<byte> source, ReadOnlySpan<byte> reconstruction, int stride, int offset, int size)
    {
        long sum = 0;
        for (var y = 0; y < size; y++)
        {
            var row = offset + (y * stride);
            for (var x = 0; x < size; x++)
            {
                var difference = source[row + x] - reconstruction[row + x];
                sum += difference * difference;
            }
        }

        return sum;
    }

    private static void CopyBlock(ReadOnlySpan<byte> plane, int stride, int offset, Span<byte> destination, int size)
    {
        for (var y = 0; y < size; y++)
        {
            plane.Slice(offset + (y * stride), size).CopyTo(destination.Slice(y * size, size));
        }
    }

    private static void RestoreBlock(Span<byte> plane, int stride, int offset, ReadOnlySpan<byte> source, int size)
    {
        for (var y = 0; y < size; y++)
        {
            source.Slice(y * size, size).CopyTo(plane.Slice(offset + (y * stride), size));
        }
    }

    private static int[] CreateTreePaths(ReadOnlySpan<sbyte> tree, int modes)
    {
        var paths = new int[modes];
        for (var mode = 0; mode < modes; mode++)
        {
            paths[mode] = Vp8BoolEncoder.GetTreePath(tree, mode);
        }

        return paths;
    }

    /// <summary>Tabulates <see cref="ModeBits"/> for <paramref name="contexts"/> consecutive probability sets of a tree.</summary>
    private static double[] CreateModeCosts(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities, int modes, int contexts)
    {
        var costs = new double[modes * contexts];
        var size = probabilities.Length / contexts;
        for (var context = 0; context < contexts; context++)
        {
            for (var mode = 0; mode < modes; mode++)
            {
                costs[(context * modes) + mode] = ModeBits(tree, probabilities.Slice(context * size, size), mode);
            }
        }

        return costs;
    }

    /// <summary>Estimates the bits of a tree-coded mode with its probabilities.</summary>
    private static double ModeBits(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities, int mode)
    {
        var bits = 0.0;
        var node = 0;
        while (true)
        {
            // Find which branch leads to the mode
            var bit = Contains(tree, tree[node + 1], mode) ? 1 : 0;
            bits += BoolBits(probabilities[node >> 1], bit != 0);
            var next = tree[node + bit];
            if (next <= 0)
                return bits;

            node = next;
        }

        static bool Contains(ReadOnlySpan<sbyte> tree, int entry, int mode) => entry <= 0 ? -entry == mode : Contains(tree, tree[entry], mode) || Contains(tree, tree[entry + 1], mode);
    }

    /// <summary>The cost in bits of a boolean with its probability of being false.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double BoolBits(int probability, bool value) => BitCosts[value ? 256 - probability : probability];

    /// <summary>The first level of the last token category: its levels share one entry of the cost table.</summary>
    private const int MaxVariableLevel = 67;

    /// <summary>The entries of the cost table for a type, a position and a context: levels 0 to 67, then the end of block and its complement.</summary>
    private const int LevelCostStride = 72;
    private const int EndOfBlockCost = 68;
    private const int MoreTokensCost = 69;

    /// <summary>The entries of the cost table: 4 types, 16 positions and the one after the last (zero costs), 3 contexts.</summary>
    internal const int LevelCostCount = 4 * 17 * 3 * LevelCostStride;

    /// <summary>The costs, in 1/256 bit, of the booleans of fixed probability of each level (sign and extra bits).</summary>
    private static readonly ushort[] FixedLevelCosts = CreateFixedLevelCosts();

    /// <summary>The cost in 1/256 bit of a boolean false with probability p / 256.</summary>
    private static readonly ushort[] IntegerBitCosts = CreateIntegerBitCosts();

    /// <summary>The costs of the tokens under the default probabilities.</summary>
    private static readonly ushort[] DefaultLevelCosts = CreateDefaultLevelCosts();

    private static ushort[] CreateDefaultLevelCosts()
    {
        var costs = new ushort[LevelCostCount];
        ComputeLevelCosts(Vp8Tables.DefaultTokenProbabilities, costs);
        return costs;
    }

    private static ushort[] CreateIntegerBitCosts()
    {
        var costs = new ushort[257];
        for (var p = 0; p < costs.Length; p++)
        {
            costs[p] = (ushort)Math.Round(BitCosts[p] * 256, MidpointRounding.AwayFromZero);
        }

        return costs;
    }

    private static ushort[] CreateFixedLevelCosts()
    {
        var costs = new ushort[MaxLevel + 1];
        Span<byte> probabilities = stackalloc byte[Vp8Tables.TokenNodes];
        for (var level = 1; level < costs.Length; level++)
        {
            var sink = new LevelCostSink(BitCosts, fixedProbabilities: true);
            sink.Write(-1, 128, value: false);
            if (level > 1)
            {
                WriteLargeValue(probabilities, 0, level, ref sink);
            }

            costs[level] = (ushort)Math.Round(sink.Bits * 256, MidpointRounding.AwayFromZero);
        }

        return costs;
    }

    /// <summary>Tabulates the costs of the tokens under the current probabilities.</summary>
    private void UpdateLevelCosts() => ComputeLevelCosts(_probabilities, LevelCosts);

    /// <summary>Tabulates the costs of the tokens under <paramref name="probabilities"/> into <paramref name="levelCosts"/> (<see cref="LevelCostCount"/> entries).</summary>
    internal static void ComputeLevelCosts(ReadOnlySpan<byte> probabilities, Span<ushort> levelCosts)
    {
        var bands = Vp8Tables.Bands;
        ReadOnlySpan<byte> categories = [2, 3, 4, 5, 7, 11, 19, 35, MaxVariableLevel];
        Span<ushort> costs = stackalloc ushort[LevelCostStride];
        costs.Clear();
        for (var type = 0; type < 4; type++)
        {
            for (var band = 0; band < 8; band++)
            {
                for (var context = 0; context < 3; context++)
                {
                    var p = probabilities.Slice(((((type * 8) + band) * 3) + context) * Vp8Tables.TokenNodes, Vp8Tables.TokenNodes);
                            var endOfBlock = IntegerBitCosts[p[0]];
                    var more = IntegerBitCosts[256 - p[0]];

                    // No end of block is coded after a zero: the first position adds it for the context 0
                    var start = context == 0 ? 0 : (int)more;
                    costs[0] = (ushort)(start + IntegerBitCosts[p[1]]);
                    start += IntegerBitCosts[256 - p[1]];
                    costs[1] = (ushort)(start + IntegerBitCosts[p[2]]);
                    start += IntegerBitCosts[256 - p[2]];

                    // The levels of a token category differ by their extra bits, whose probabilities are fixed
                    for (var i = 0; i < categories.Length; i++)
                    {
                        var end = i + 1 < categories.Length ? categories[i + 1] : MaxVariableLevel + 1;
                        var sink = new LevelCostSink(BitCosts, fixedProbabilities: false);
                        WriteLargeValue(p, 0, categories[i], ref sink);
                        costs[categories[i]..end].Fill((ushort)(start + (int)Math.Round(sink.Bits * 256, MidpointRounding.AwayFromZero)));
                    }

                    costs[EndOfBlockCost] = endOfBlock;
                    costs[MoreTokensCost] = more;
                    for (var position = 0; position < 16; position++)
                    {
                        if (bands[position] == band)
                        {
                            costs.CopyTo(levelCosts.Slice(((((type * 17) + position) * 3) + context) * LevelCostStride, LevelCostStride));
                        }
                    }
                }
            }
        }
    }

    /// <summary>Estimates the bits of the tokens of one block (raster-order levels) with the current probabilities.</summary>
    private double TokenBits(ReadOnlySpan<short> levels, int first, int type, int context) => GetTokenCost(LevelCosts, levels, first, type, context) * (1 / 256.0);

    /// <summary>Computes the cost in 1/256 bit of the tokens of one block (raster-order levels) with the costs of <see cref="ComputeLevelCosts"/>.</summary>
    internal static int GetTokenCost(ReadOnlySpan<ushort> levelCosts, ReadOnlySpan<short> levels, int first, int type, int context)
    {
        levels = levels[..16];
        var costs = levelCosts.Slice(type * 17 * 3 * LevelCostStride, 17 * 3 * LevelCostStride);
        var last = GetLastLevel(levels, first);
        var offset = ((first * 3) + context) * LevelCostStride;
        if (last < 0)
            return costs[offset + EndOfBlockCost];

        var bits = context == 0 ? (int)costs[offset + MoreTokensCost] : 0;
        var fixedCosts = FixedLevelCosts;
        if (Vp8EncoderKernels.IsSupported)
        {
            // The magnitudes in zigzag order, and the ones limited to a byte (larger levels are rare)
            var low = Vector128.Abs(Vector128.Create(levels));
            var high = Vector128.Abs(Vector128.Create(levels[8..]));
            if (!Vector128.GreaterThanAny(low | high, Vector128.Create((short)255)))
            {
                var magnitudes = Vector128.Shuffle(Vector128.Narrow(low.AsUInt16(), high.AsUInt16()), Vector128.Create((byte)0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15));
                var position = (first * 3) + 3;
                for (var i = first; i <= last; i++)
                {
                    int value = Vp8EncoderKernels.GetByte(magnitudes, i);
                    bits += costs[offset + Math.Min(value, MaxVariableLevel)] + fixedCosts[value];
                    offset = (position + Math.Min(value, 2)) * LevelCostStride;
                    position += 3;
                }

                return bits + costs[offset + EndOfBlockCost];
            }
        }

        var zigzag = Vp8Tables.Zigzag;
        for (var i = first; i <= last; i++)
        {
            var value = Math.Abs((int)levels[zigzag[i]]);
            bits += costs[offset + Math.Min(value, MaxVariableLevel)] + fixedCosts[value];
            offset = (((i + 1) * 3) + Math.Min(value, 2)) * LevelCostStride;
        }

        // The entries after the last position are zero
        return bits + costs[offset + EndOfBlockCost];
    }

    /// <summary>Transforms the residual of two column-major blocks and quantizes it with the trellis.</summary>
    private void QuantizeTrellis(Vector128<byte> source, Vector128<byte> prediction, Span<short> levels, int dcStep, int acStep, int first, int type, int context, double lambda)
    {
        Vp8EncoderKernels.ForwardDct(source, prediction, out var c0, out var c1, out var c2, out var c3);
        Span<int> coefficients = stackalloc int[16];
        c0.CopyTo(coefficients);
        c1.CopyTo(coefficients[4..]);
        c2.CopyTo(coefficients[8..]);
        c3.CopyTo(coefficients[12..]);
        QuantizeTrellis(LevelCosts, coefficients, levels, dcStep, acStep, first, type, context, lambda);
    }

    /// <summary>
    /// Quantizes raster-order coefficients into the levels of least rate-distortion cost: a shortest path over the positions,
    /// whose states are the contexts of the next token (the last level is 0, 1 or more).
    /// </summary>
    /// <remarks>
    /// Each coefficient takes the two levels around its quotient, or zero. The distortion is the squared error of the
    /// coefficients; <paramref name="lambda"/> is in the same unit per 1/256 bit.
    /// </remarks>
    internal static void QuantizeTrellis(ReadOnlySpan<ushort> levelCosts, ReadOnlySpan<int> coefficients, Span<short> levels, int dcStep, int acStep, int first, int type, int context, double lambda)
    {
        coefficients = coefficients[..16];
        levels = levels[..16];
        var costs = levelCosts.Slice(type * 17 * 3 * LevelCostStride, 17 * 3 * LevelCostStride);
        var zigzag = Vp8Tables.Zigzag;
        var fixedCosts = FixedLevelCosts;
        var rate = (float)lambda;

        // After the last coefficient that can be something else than zero, every level is zero
        var last = 15;
        while (last >= first && 2 * Math.Abs(coefficients[zigzag[last]]) < (last == 0 ? dcStep : acStep))
        {
            last--;
        }

        levels.Clear();
        if (last < first)
            return;

        // The states of a position: the cost of the best path to each context, relative to coding nothing
        Span<float> scores = stackalloc float[3];
        Span<float> next = stackalloc float[3];
        scores.Fill(float.PositiveInfinity);
        Span<int> paths = stackalloc int[16 * 3]; // (level << 2) | previous context
        var start = ((first * 3) + context) * LevelCostStride;
        scores[context] = context == 0 ? rate * costs[start + MoreTokensCost] : 0;
        var bestScore = rate * costs[start + EndOfBlockCost];
        var bestPosition = -1;
        var bestContext = 0;
        for (var i = first; i <= last; i++)
        {
            var magnitude = Math.Abs(coefficients[zigzag[i]]);
            var step = i == 0 ? dcStep : acStep;
            var low = Math.Min(magnitude / step, MaxLevel - 1);
            next.Fill(float.PositiveInfinity);
            for (var candidate = low == 0 ? 0 : -1; candidate < 2; candidate++)
            {
                var level = candidate < 0 ? 0 : low + candidate;
                if (candidate < 0 && low > 2)
                    continue;

                // The distortion relative to a zero level: (c - l s)^2 - c^2
                var value = level * step;
                var distortion = (float)((long)value * (value - (2L * magnitude)));
                var state = Math.Min(level, 2);
                var variable = Math.Min(level, MaxVariableLevel);
                var extra = distortion + (rate * fixedCosts[level]);
                var offset = (i * 3 * LevelCostStride) + variable;
                var best = scores[0] + (rate * costs[offset]);
                var previous = 0;
                var score = scores[1] + (rate * costs[offset + LevelCostStride]);
                if (score < best)
                {
                    best = score;
                    previous = 1;
                }

                score = scores[2] + (rate * costs[offset + (2 * LevelCostStride)]);
                if (score < best)
                {
                    best = score;
                    previous = 2;
                }

                best += extra;
                if (best < next[state])
                {
                    next[state] = best;
                    paths[(i * 3) + state] = (level << 2) | previous;
                    if (level > 0)
                    {
                        var final = best + (rate * costs[(((i + 1) * 3) + state) * LevelCostStride + EndOfBlockCost]);
                        if (final < bestScore)
                        {
                            bestScore = final;
                            bestPosition = i;
                            bestContext = state;
                        }
                    }
                }
            }

            next.CopyTo(scores);
        }

        for (var i = bestPosition; i >= first; i--)
        {
            var path = paths[(i * 3) + bestContext];
            var raster = zigzag[i];
            var level = path >> 2;
            levels[raster] = (short)(coefficients[raster] < 0 ? -level : level);
            bestContext = path & 3;
        }
    }

    /// <summary>Sums the costs of the booleans whose probabilities are fixed, or of the others.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct LevelCostSink(double[] costs, bool fixedProbabilities) : IBoolSink
    {
        public double Bits { get; private set; }

        public void Write(int node, int probability, bool value)
        {
            if (node < 0 == fixedProbabilities)
            {
                Bits += costs[value ? 256 - probability : probability];
            }
        }
    }

    /// <summary>
    /// Returns the zigzag position of the last level of a block (raster-order levels) that is not zero, from position
    /// <paramref name="first"/>, or -1 when they are all zero.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int GetLastLevel(ReadOnlySpan<short> levels, int first)
    {
        if (!Vector128.IsHardwareAccelerated)
            return GetLastLevelScalar(levels, first);

        // A byte per level, 0xFF when it is not zero, in zigzag order: the bits of the positions from first
        levels = levels[..16];
        var nonZero = Vector128.Narrow(~Vector128.Equals(Vector128.Create(levels), Vector128<short>.Zero), ~Vector128.Equals(Vector128.Create(levels[8..]), Vector128<short>.Zero)).AsByte();
        var zigzag = Vector128.Shuffle(nonZero, Vector128.Create((byte)0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15));
        var mask = zigzag.ExtractMostSignificantBits() & (0xFFFFu << first);
        return mask is 0 ? -1 : BitOperations.Log2(mask);
    }

    /// <summary>The scalar reference of <see cref="GetLastLevel"/>.</summary>
    internal static int GetLastLevelScalar(ReadOnlySpan<short> levels, int first)
    {
        var zigzag = Vp8Tables.Zigzag;
        for (var i = 15; i >= first; i--)
        {
            if (levels[zigzag[i]] != 0)
                return i;
        }

        return -1;
    }

    private static double[] CreateBitCosts()
    {
        // BitCosts[p] = -log2(p / 256), the cost of a boolean coded with probability p / 256 (p = 0 never occurs)
        var costs = new double[257];
        costs[0] = 16;
        for (var p = 1; p < costs.Length; p++)
        {
            costs[p] = -Math.Log2(p / 256.0);
        }

        return costs;
    }

    /// <summary>
    /// Walks the token tree of a block exactly as it is written (RFC 6386 section 13), reporting every boolean with its
    /// probability and the index of that probability in the table (-1 for the fixed probabilities): end of block, zero runs,
    /// values with their extra bits, signs.
    /// </summary>
    private void WalkTokens<TSink>(ReadOnlySpan<short> levels, int first, int type, int context, ref TSink write)
        where TSink : struct, IBoolSink
    {
        var typeOffset = type * 8 * 3 * Vp8Tables.TokenNodes;
        var probabilities = _probabilities.AsSpan(typeOffset, 8 * 3 * Vp8Tables.TokenNodes);
        var bands = Vp8Tables.Bands;
        var zigzag = Vp8Tables.Zigzag;
        var last = GetLastLevel(levels, first);
        var previousWasZero = false;
        for (var i = first; i < 16; i++)
        {
            var offset = ((bands[i] * 3) + context) * Vp8Tables.TokenNodes;
            var p = probabilities.Slice(offset, Vp8Tables.TokenNodes);
            var node = typeOffset + offset;
            if (!previousWasZero)
            {
                if (i > last)
                {
                    write.Write(node, p[0], false); // end of block
                    return;
                }

                write.Write(node, p[0], true);
            }

            var level = (int)levels[zigzag[i]];
            var value = Math.Abs(level);
            if (value == 0)
            {
                write.Write(node + 1, p[1], false);
                previousWasZero = true;
                context = 0;
                continue;
            }

            write.Write(node + 1, p[1], true);
            previousWasZero = false;
            if (value == 1)
            {
                write.Write(node + 2, p[2], false);
                context = 1;
            }
            else
            {
                write.Write(node + 2, p[2], true);
                WriteLargeValue(p, node, value, ref write);
                context = 2;
            }

            write.Write(-1, 128, level < 0);
        }
    }

    private static void WriteLargeValue<TSink>(ReadOnlySpan<byte> p, int node, int value, ref TSink write)
        where TSink : struct, IBoolSink
    {
        if (value <= 4)
        {
            write.Write(node + 3, p[3], false);
            if (value == 2)
            {
                write.Write(node + 4, p[4], false);
            }
            else
            {
                write.Write(node + 4, p[4], true);
                write.Write(node + 5, p[5], value == 4);
            }

            return;
        }

        write.Write(node + 3, p[3], true);
        if (value <= 10)
        {
            write.Write(node + 6, p[6], false);
            if (value <= 6)
            {
                write.Write(node + 7, p[7], false);
                write.Write(-1, 159, value == 6);
            }
            else
            {
                write.Write(node + 7, p[7], true);
                var extra = value - 7;
                write.Write(-1, 165, (extra & 2) != 0);
                write.Write(-1, 145, (extra & 1) != 0);
            }

            return;
        }

        write.Write(node + 6, p[6], true);
        int category;
        ReadOnlySpan<byte> extraProbabilities;
        if (value <= 18)
        {
            category = 0;
            extraProbabilities = Vp8Tables.Cat3Probabilities;
        }
        else if (value <= 34)
        {
            category = 1;
            extraProbabilities = Vp8Tables.Cat4Probabilities;
        }
        else if (value <= 66)
        {
            category = 2;
            extraProbabilities = Vp8Tables.Cat5Probabilities;
        }
        else
        {
            category = 3;
            extraProbabilities = Vp8Tables.Cat6Probabilities;
        }

        var b1 = category >> 1;
        var b0 = category & 1;
        write.Write(node + 8, p[8], b1 != 0);
        write.Write(node + 9 + b1, p[9 + b1], b0 != 0);
        var extraValue = value - (3 + (8 << category));
        for (var i = 0; i < extraProbabilities.Length; i++)
        {
            write.Write(-1, extraProbabilities[i], ((extraValue >> (extraProbabilities.Length - 1 - i)) & 1) != 0);
        }
    }

    /// <summary>Chooses the loop-filter level: from the quantizer, or by the distortion of candidate levels.</summary>
    private void ChooseFilterLevel()
    {
        // The level of each segment is a multiple of its base level, in halves
        _filterScale = 2;
        if (_effort < 4 || _segments.All(segment => segment.BaseFilterLevel == 0))
            return;

        // Level 0 is the reconstruction itself; each other level filters a copy of it, a few macroblock rows at a time
        var bestScale = 0;
        var bestDistortion = Distortion(_reconstruction, origin: 0, startRow: 0, endRow: _mbHeight * 16);
        using var window = Vp8Planes.Create(_scope, _width, _height, Math.Min(FilterOverlap + (FilterWindowRows * 16), _mbHeight * 16));
        for (var scale = 1; scale <= 3; scale++)
        {
            var distortion = FilteredDistortion(scale, window);
            if (distortion < bestDistortion)
            {
                bestDistortion = distortion;
                bestScale = scale;
            }
        }

        _filterScale = bestScale;
    }

    /// <summary>
    /// Computes the distortion of the filtered reconstruction. The window holds <see cref="FilterWindowRows"/> macroblock rows
    /// and, above them, the last <see cref="FilterOverlap"/> rows of the previous ones, which the filter of the next row changes.
    /// </summary>
    private long FilteredDistortion(int scale, Vp8Planes window)
    {
        var info = new byte[_mbWidth];
        var origin = 0;
        long distortion = 0;
        for (var start = 0; start < _mbHeight; start += FilterWindowRows)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var end = Math.Min(start + FilterWindowRows, _mbHeight);
            CopyRows(_reconstruction, start * 16, window, (start * 16) - origin, (end - start) * 16);
            for (var mbY = start; mbY < end; mbY++)
            {
                for (var mbX = 0; mbX < info.Length; mbX++)
                {
                    var mb = _macroblocks[(mbY * _mbWidth) + mbX];
                    var inner = mb.YMode == Vp8Tables.BPred || mb.HasCoefficients;
                    info[mbX] = (byte)(_segments[mb.Segment].GetFilterLevel(scale) | (inner ? 0x80 : 0));
                }

                Vp8LoopFilter.ApplyRow(window, info, mbY, origin, simple: false, sharpness: 0);
            }

            var filteredEnd = end == _mbHeight ? end * 16 : (end * 16) - FilterOverlap;
            distortion += Distortion(window, origin, origin, filteredEnd);
            if (end < _mbHeight)
            {
                CopyRows(window, filteredEnd - origin, window, 0, FilterOverlap);
            }

            origin = filteredEnd;
        }

        return distortion;
    }

    /// <summary>Copies luma rows, and the chroma rows they cover, between planes of the same width.</summary>
    private static void CopyRows(Vp8Planes source, int sourceRow, Vp8Planes destination, int destinationRow, int count)
    {
        source.Y.Slice(sourceRow * source.YStride, count * source.YStride).CopyTo(destination.Y[(destinationRow * source.YStride)..]);
        source.U.Slice(sourceRow / 2 * source.UVStride, count / 2 * source.UVStride).CopyTo(destination.U[(destinationRow / 2 * source.UVStride)..]);
        source.V.Slice(sourceRow / 2 * source.UVStride, count / 2 * source.UVStride).CopyTo(destination.V[(destinationRow / 2 * source.UVStride)..]);
    }

    /// <summary>
    /// Computes the sum of the squared differences between the source and the visible samples of the luma rows
    /// <paramref name="startRow"/> to <paramref name="endRow"/> (excluded) and of the chroma rows they cover, in planes whose
    /// first luma row is the row <paramref name="origin"/> of the frame.
    /// </summary>
    private long Distortion(Vp8Planes planes, int origin, int startRow, int endRow)
    {
        var chromaWidth = (_width + 1) >> 1;
        var chromaRows = Math.Min(endRow / 2, (_height + 1) >> 1) - (startRow / 2);
        var sourceOffset = startRow / 2 * _source.UVStride;
        var offset = (startRow - origin) / 2 * _source.UVStride;
        return Vp8EncoderKernels.PlaneSquaredError(_source.Y[(startRow * _source.YStride)..], planes.Y[((startRow - origin) * _source.YStride)..], _source.YStride, _width, Math.Min(endRow, _height) - startRow)
            + Vp8EncoderKernels.PlaneSquaredError(_source.U[sourceOffset..], planes.U[offset..], _source.UVStride, chromaWidth, chromaRows)
            + Vp8EncoderKernels.PlaneSquaredError(_source.V[sourceOffset..], planes.V[offset..], _source.UVStride, chromaWidth, chromaRows);
    }

    /// <summary>Counts the token statistics with the decoder's contexts and updates the probabilities that save bits.</summary>
    private void UpdateProbabilities()
    {
        EstimateProbabilities();
    }

    private void EstimateProbabilities()
    {
        Vp8Tables.DefaultTokenProbabilities.CopyTo(_probabilities);
        if (_effort < 1)
            return;

        var counts = _counts;
        var update = Vp8Tables.TokenUpdateProbabilities;
        for (var i = 0; i < _probabilities.Length; i++)
        {
            var zeros = counts[2 * i];
            var ones = counts[(2 * i) + 1];
            var total = zeros + ones;
            if (total == 0)
                continue;

            var current = _probabilities[i];
            var proposed = (byte)Math.Clamp((int)Math.Round(256.0 * zeros / total, MidpointRounding.AwayFromZero), 1, 255);
            if (proposed == current)
                continue;

            var oldBits = (zeros * BoolBits(current, false)) + (ones * BoolBits(current, true)) + BoolBits(update[i], false);
            var newBits = (zeros * BoolBits(proposed, false)) + (ones * BoolBits(proposed, true)) + BoolBits(update[i], true) + 8;
            if (newBits < oldBits)
            {
                _probabilities[i] = proposed;
            }
        }
    }

    /// <summary>Counts the tokens of a macroblock with the decoder's contexts, and updates the contexts.</summary>
    private void CountMacroblockTokens(ReadOnlySpan<short> levels, Macroblock mb, Span<byte> above, Span<byte> left, ref CountSink sink)
    {
        var hasY2 = mb.YMode != Vp8Tables.BPred;
        if (!mb.HasCoefficients && _skipFlag)
        {
            // Skipped: the decoder clears the contexts (the Y2 contexts only for 16x16 macroblocks)
            above[..8].Clear();
            left[..8].Clear();
            if (hasY2)
            {
                above[8] = left[8] = 0;
            }

            return;
        }

        WalkMacroblockTokens(levels, hasY2, above, left, ref sink);
    }

    /// <summary>Walks the tokens of every coded block of a macroblock in bitstream order, with its context, and updates the contexts.</summary>
    private void WalkMacroblockTokens<TSink>(ReadOnlySpan<short> levels, bool hasY2, Span<byte> above, Span<byte> left, ref TSink sink)
        where TSink : struct, IBoolSink
    {
        var first = 0;
        var yType = 3;
        if (hasY2)
        {
            var y2 = levels.Slice(24 * 16, 16);
            WalkTokens(y2, 0, 1, above[8] + left[8], ref sink);
            above[8] = left[8] = HasLevels(y2, 0) ? (byte)1 : (byte)0;
            first = 1;
            yType = 0;
        }

        for (var block = 0; block < 16; block++)
        {
            var blockLevels = levels.Slice(block * 16, 16);
            WalkTokens(blockLevels, first, yType, above[block & 3] + left[block >> 2], ref sink);
            above[block & 3] = left[block >> 2] = HasLevels(blockLevels, first) ? (byte)1 : (byte)0;
        }

        for (var plane = 0; plane < 2; plane++)
        {
            var context = 4 + (plane * 2);
            for (var block = 0; block < 4; block++)
            {
                var blockLevels = levels.Slice((16 + (plane * 4) + block) * 16, 16);
                WalkTokens(blockLevels, 0, 2, above[context + (block & 1)] + left[context + (block >> 1)], ref sink);
                above[context + (block & 1)] = left[context + (block >> 1)] = HasLevels(blockLevels, 0) ? (byte)1 : (byte)0;
            }
        }
    }

    /// <summary>Transfers the payload written by <see cref="WriteFrame"/> to the caller.</summary>
    private PooledPayloadWriter TakeOutput()
    {
        var output = _output ?? throw new InvalidOperationException("No frame was written.");
        _output = null;
        return output;
    }

    /// <summary>Writes the frame: frame tag, key-frame header, first partition (header and modes) and the token partition.</summary>
    /// <returns><see langword="false"/> when the first partition does not fit its 19-bit size field.</returns>
    private bool WriteFrame()
    {
        using var header = new Vp8BoolEncoder(_scope);
        using var tokens = new Vp8BoolEncoder(_scope);
        WriteFrameHeader(header);
        var aboveModes = new byte[_mbWidth * 4];
        var leftModes = new byte[4];
        var aboveNonZero = new byte[_mbWidth * 9];
        var leftNonZero = new byte[9];
        for (var mbY = 0; mbY < _mbHeight; mbY++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Array.Clear(leftModes);
            Array.Clear(leftNonZero);
            for (var mbX = 0; mbX < _mbWidth; mbX++)
            {
                var index = (mbY * _mbWidth) + mbX;
                var mb = _macroblocks[index];
                var hasY2 = mb.YMode != Vp8Tables.BPred;

                // Modes (first partition)
                if (_segments.Length > 1)
                {
                    header.WriteBool(_segmentProbabilities[0], mb.Segment >= 2);
                    header.WriteBool(_segmentProbabilities[1 + (mb.Segment >> 1)], (mb.Segment & 1) != 0);
                }

                if (_skipFlag)
                {
                    header.WriteBool(_skipProbability, !mb.HasCoefficients);
                }

                header.WriteTreePath(KeyFrameYModeTree, Vp8Tables.KeyFrameYModeProbabilities, YModePaths[mb.YMode]);
                var above = aboveModes.AsSpan(mbX * 4, 4);
                if (!hasY2)
                {
                    for (var by = 0; by < 4; by++)
                    {
                        for (var bx = 0; bx < 4; bx++)
                        {
                            var mode = mb.GetSubMode((by * 4) + bx);
                            var probabilities = Vp8Tables.KeyFrameBModeProbabilities.Slice(((above[bx] * 10) + leftModes[by]) * 9, 9);
                            header.WriteTreePath(BModeTree, probabilities, BModePaths[mode]);
                            above[bx] = leftModes[by] = mode;
                        }
                    }
                }
                else
                {
                    var implied = mb.YMode switch
                    {
                        Vp8Tables.VPred => Vp8Tables.BVePred,
                        Vp8Tables.HPred => Vp8Tables.BHePred,
                        Vp8Tables.TmPred => Vp8Tables.BTmPred,
                        _ => Vp8Tables.BDcPred,
                    };
                    above.Fill((byte)implied);
                    leftModes.AsSpan().Fill((byte)implied);
                }

                header.WriteTreePath(UVModeTree, Vp8Tables.KeyFrameUVModeProbabilities, UVModePaths[mb.UVMode]);

                // Tokens
                var nonZeroAbove = aboveNonZero.AsSpan(mbX * 9, 9);
                if (!mb.HasCoefficients && _skipFlag)
                {
                    nonZeroAbove[..8].Clear();
                    leftNonZero.AsSpan(0, 8).Clear();
                    if (hasY2)
                    {
                        nonZeroAbove[8] = leftNonZero[8] = 0;
                    }

                    continue;
                }

                var levels = GetLevels(index);
                var sink = new EncoderSink(tokens);
                WalkMacroblockTokens(levels, hasY2, nonZeroAbove, leftNonZero, ref sink);
            }
        }

        header.Flush();
        tokens.Flush();
        var firstPartition = header.WrittenMemory.Span;
        if (firstPartition.Length > _maxFirstPartitionSize)
            return false;

        _output?.Dispose();
        _output = new PooledPayloadWriter(_scope);
        var payload = _output;
        {
            // Frame tag: key frame, version 0, shown, first partition size; then the start code and the dimensions
            var tag = (firstPartition.Length << 5) | (1 << 4);
            Span<byte> frameHeader = stackalloc byte[Vp8Decoder.FrameHeaderLength];
            frameHeader[0] = (byte)tag;
            frameHeader[1] = (byte)(tag >> 8);
            frameHeader[2] = (byte)(tag >> 16);
            frameHeader[3] = 0x9D;
            frameHeader[4] = 0x01;
            frameHeader[5] = 0x2A;
            frameHeader[6] = (byte)_width;
            frameHeader[7] = (byte)(_width >> 8);
            frameHeader[8] = (byte)_height;
            frameHeader[9] = (byte)(_height >> 8);
            payload.Write(frameHeader);
            payload.Write(firstPartition);
            payload.Write(tokens.WrittenMemory.Span);
            return true;
        }
    }

    private int _skipProbability = 255;
    private PooledPayloadWriter? _output;

    private void WriteFrameHeader(Vp8BoolEncoder d)
    {
        d.WriteBit(false); // color space: BT.601
        d.WriteBit(false); // clamping required
        d.WriteBit(_segments.Length > 1);
        if (_segments.Length > 1)
        {
            WriteSegmentHeader(d);
        }

        d.WriteBit(false); // normal loop filter
        d.WriteLiteral(_segments[0].GetFilterLevel(_filterScale), 6);
        d.WriteLiteral(0, 3); // sharpness
        d.WriteBit(false); // no loop-filter adjustments
        d.WriteLiteral(0, 2); // one token partition
        d.WriteLiteral(_quantizerIndex, 7);
        d.WriteBit(false); // no quantizer delta for the DC of the luma, the DC and the AC of Y2
        d.WriteBit(false);
        d.WriteBit(false);
        WriteOptionalSigned(d, ChromaQuantizerDelta, 4);
        WriteOptionalSigned(d, ChromaQuantizerDelta, 4);

        d.WriteBit(false); // refresh_entropy_probs
        var defaults = Vp8Tables.DefaultTokenProbabilities;
        var update = Vp8Tables.TokenUpdateProbabilities;
        for (var i = 0; i < _probabilities.Length; i++)
        {
            var changed = _probabilities[i] != defaults[i];
            d.WriteBool(update[i], changed);
            if (changed)
            {
                d.WriteLiteral(_probabilities[i], 8);
            }
        }

        // The skip flag (left out when the modes need its bits: every macroblock then codes its tokens): its probability from
        // the macroblock statistics
        if (!_skipFlag)
        {
            d.WriteBit(false);
            return;
        }

        var skipped = 0;
        foreach (var mb in _macroblocks)
        {
            if (!mb.HasCoefficients)
            {
                skipped++;
            }
        }

        _skipProbability = Math.Clamp((int)Math.Round(256.0 * (_macroblocks.Length - skipped) / _macroblocks.Length, MidpointRounding.AwayFromZero), 1, 255);
        d.WriteBit(true);
        d.WriteLiteral(_skipProbability, 8);
    }

    private readonly byte[] _segmentProbabilities = new byte[3];

    /// <summary>Gets the bits of the segments of the macroblocks and of their header.</summary>
    private double GetSegmentBits()
    {
        if (_segments.Length == 1)
            return 0;

        var bits = 128.0;
        foreach (var mb in _macroblocks)
        {
            bits += BoolBits(_segmentProbabilities[0], mb.Segment >= 2) + BoolBits(_segmentProbabilities[1 + (mb.Segment >> 1)], (mb.Segment & 1) != 0);
        }

        return bits;
    }

    /// <summary>Uses the quantizer of the frame for every macroblock.</summary>
    private void ClearSegments()
    {
        _segments = [new Segment(_quantizerIndex)];
        Array.Clear(_macroblocks);
    }

    /// <summary>
    /// Splits the macroblocks in segments by how much their content hides quantization errors, and gives a finer quantizer to
    /// the smooth ones and a coarser one to the textured ones.
    /// </summary>
    /// <remarks>
    /// The measure is the one of libwebp: the spread of the histogram of the transform coefficients of the macroblock
    /// (smooth content has one high peak at zero, texture many values), clustered by k-means.
    /// </remarks>
    private void ChooseSegments()
    {
        if (_effort < 1 || _macroblocks.Length < 4)
            return;

        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        using var activityBuffer = _scope.Rent(_macroblocks.Length, AllocationKind.Temporary);
        var activities = activityBuffer.Span;
        for (var mbY = 0; mbY < _mbHeight; mbY++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var mbX = 0; mbX < _mbWidth; mbX++)
            {
                var smoothness = GetSmoothness((mbY * 16 * _source.YStride) + (mbX * 16));
                activities[(mbY * _mbWidth) + mbX] = smoothness;
                histogram[smoothness]++;
            }
        }

        var lowest = histogram.IndexOfAnyExcept(0);
        var highest = histogram.LastIndexOfAnyExcept(0);
        if (lowest == highest)
            return;

        // k-means from evenly spaced centers
        Span<int> centers = stackalloc int[SegmentCount];
        for (var i = 0; i < SegmentCount; i++)
        {
            centers[i] = lowest + ((((2 * i) + 1) * (highest - lowest)) / (2 * SegmentCount));
        }

        Span<byte> map = stackalloc byte[256];
        map.Clear();
        Span<long> sums = stackalloc long[SegmentCount];
        Span<long> weights = stackalloc long[SegmentCount];
        for (var iteration = 0; iteration < 6; iteration++)
        {
            sums.Clear();
            weights.Clear();
            var nearest = 0;
            for (var value = lowest; value <= highest; value++)
            {
                while (nearest + 1 < SegmentCount && Math.Abs(value - centers[nearest + 1]) < Math.Abs(value - centers[nearest]))
                {
                    nearest++;
                }

                map[value] = (byte)nearest;
                sums[nearest] += (long)value * histogram[value];
                weights[nearest] += histogram[value];
            }

            var displaced = 0;
            for (var i = 0; i < SegmentCount; i++)
            {
                if (weights[i] > 0)
                {
                    var center = (int)((sums[i] + (weights[i] / 2)) / weights[i]);
                    displaced += Math.Abs(center - centers[i]);
                    centers[i] = center;
                }
            }

            if (displaced < 5)
                break;
        }

        long total = 0, weighted = 0;
        for (var i = 0; i < SegmentCount; i++)
        {
            total += weights[i];
            weighted += weights[i] * centers[i];
        }

        var middle = (double)weighted / total;
        var range = Math.Max(1, centers[SegmentCount - 1] - centers[0]);
        var segments = new Segment[SegmentCount];
        var compression = 1 - (_quantizerIndex / 127.0);
        for (var i = 0; i < SegmentCount; i++)
        {
            var susceptibility = Math.Clamp(255 * (centers[i] - middle) / range, -127, 127) / 128;
            var index = 127 * (1 - Math.Pow(compression, 1 - (SegmentStrength * susceptibility)));
            segments[i] = new Segment(Math.Clamp((int)Math.Round(index, MidpointRounding.AwayFromZero), 0, 127));
        }

        if (segments.All(segment => segment.QuantizerIndex == segments[0].QuantizerIndex))
            return;

        _segments = segments;
        Span<int> counts = stackalloc int[SegmentCount];
        counts.Clear();
        for (var i = 0; i < _macroblocks.Length; i++)
        {
            var segment = map[activities[i]];
            _macroblocks[i].Segment = segment;
            counts[segment]++;
        }

        _segmentProbabilities[0] = GetProbability(counts[0] + counts[1], counts[2] + counts[3]);
        _segmentProbabilities[1] = GetProbability(counts[0], counts[1]);
        _segmentProbabilities[2] = GetProbability(counts[2], counts[3]);

        static byte GetProbability(int zeros, int ones) => zeros + ones == 0 ? (byte)255 : (byte)Math.Clamp((int)Math.Round(256.0 * zeros / (zeros + ones), MidpointRounding.AwayFromZero), 1, 255);
    }

    /// <summary>Measures a macroblock of the source: 255 when its transform coefficients have one value, less when they spread.</summary>
    private byte GetSmoothness(int offset)
    {
        Span<int> coefficients = stackalloc int[16];
        Span<int> residual = stackalloc int[16];
        Span<int> bins = stackalloc int[32];
        bins.Clear();
        var source = _source.Y;
        var stride = _source.YStride;

        // The residual of the prediction by the mean of the macroblock
        var sum = 0;
        for (var y = 0; y < 16; y++)
        {
            sum += Vp8EncoderKernels.Sum(source.Slice(offset + (y * stride), 16));
        }

        var mean = (sum + 128) >> 8;
        for (var block = 0; block < 16; block++)
        {
            var blockOffset = offset + ((block >> 2) * 4 * stride) + ((block & 3) * 4);
            if (Vp8EncoderKernels.IsSupported)
            {
                Vp8EncoderKernels.CountCoefficients(Vp8EncoderKernels.LoadColumns(source, blockOffset, stride), Vector128.Create((byte)mean), bins);
                continue;
            }

            for (var i = 0; i < 16; i++)
            {
                residual[i] = source[blockOffset + ((i & 3) * stride) + (i >> 2)] - mean;
            }

            Vp8ForwardTransforms.ForwardDctColumns(residual, coefficients);
            foreach (var coefficient in coefficients)
            {
                bins[Math.Min(Math.Abs(coefficient) >> 3, 31)]++;
            }
        }

        var peak = 0;
        var last = 0;
        for (var i = 0; i < bins.Length; i++)
        {
            if (bins[i] > 0)
            {
                peak = Math.Max(peak, bins[i]);
                last = i;
            }
        }

        return (byte)(255 - Math.Min(255, peak > 1 ? 510 * last / peak : 0));
    }

    private void WriteSegmentHeader(Vp8BoolEncoder d)
    {
        d.WriteBit(true); // the segments of the macroblocks are coded
        d.WriteBit(true); // and the values of the segments
        d.WriteBit(true); // absolute values
        foreach (var segment in _segments)
        {
            WriteOptionalSigned(d, segment.QuantizerIndex, 7);
        }

        foreach (var segment in _segments)
        {
            WriteOptionalSigned(d, segment.GetFilterLevel(_filterScale), 6);
        }

        foreach (var probability in _segmentProbabilities)
        {
            d.WriteBit(probability != 255);
            if (probability != 255)
            {
                d.WriteLiteral(probability, 8);
            }
        }
    }

    /// <summary>Writes whether a value is not zero, then its magnitude and its sign.</summary>
    private static void WriteOptionalSigned(Vp8BoolEncoder d, int value, int bits)
    {
        d.WriteBit(value != 0);
        if (value != 0)
        {
            d.WriteLiteral(Math.Abs(value), bits);
            d.WriteBit(value < 0);
        }
    }

    private static byte ClampByte(int value) => (byte)Math.Clamp(value, 0, 255);

    /// <summary>Receives the booleans of a token walk: the index of their probability in the token table (-1 for a fixed probability), the probability and the value.</summary>
    private interface IBoolSink
    {
        void Write(int node, int probability, bool value);
    }

    /// <summary>Writes the booleans to a boolean encoder.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct EncoderSink(Vp8BoolEncoder encoder) : IBoolSink
    {
        public void Write(int node, int probability, bool value) => encoder.WriteBool(probability, value);
    }

    /// <summary>Counts the booleans of each probability of the token table (false at <c>2 * node</c>, true at <c>2 * node + 1</c>).</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct CountSink(int[] counts) : IBoolSink
    {
        public void Write(int node, int probability, bool value)
        {
            if (node >= 0)
            {
                counts[(2 * node) + (value ? 1 : 0)]++;
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Macroblock
    {
        private ulong _subModes;

        public byte YMode { get; set; }

        public byte UVMode { get; set; }

        public byte Segment { get; set; }

        public bool HasCoefficients { get; set; }

        public readonly byte GetSubMode(int index) => (byte)((_subModes >> (index * 4)) & 0xF);

        public void SetSubModes(ReadOnlySpan<byte> modes)
        {
            _subModes = 0;
            for (var i = 0; i < 16; i++)
            {
                _subModes |= (ulong)modes[i] << (i * 4);
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Quantizer(short YDc, short YAc, short Y2Dc, short Y2Ac, short UVDc, short UVAc)
    {
        public static Quantizer Create(int q)
        {
            var uvDc = Math.Clamp(q + ChromaQuantizerDelta, 0, 127);
            var uvAc = Math.Clamp(q + ChromaQuantizerDelta, 0, 127);
            return new(
                YDc: Vp8Tables.DcQuantizer[q],
                YAc: Vp8Tables.AcQuantizer[q],
                Y2Dc: (short)(Vp8Tables.DcQuantizer[q] * 2),
                Y2Ac: (short)Math.Max(8, Vp8Tables.AcQuantizer[q] * 155 / 100),
                UVDc: (short)Math.Min(132, (int)Vp8Tables.DcQuantizer[uvDc]),
                UVAc: Vp8Tables.AcQuantizer[uvAc]);
        }
    }

    /// <summary>The quantizers of a segment and the weights of its rate-distortion costs.</summary>
    private sealed class Segment
    {
        public Segment(int quantizerIndex)
        {
            QuantizerIndex = quantizerIndex;
            Quantizer = Quantizer.Create(quantizerIndex);
            LumaQuantizer = new(Quantizer.YDc, Quantizer.YAc);
            ChromaQuantizer = new(Quantizer.UVDc, Quantizer.UVAc);
            var step = (double)Quantizer.YAc * Quantizer.YAc;
            Lambda = LambdaScale * step;
            ChromaLambda = LambdaScale * ChromaRateWeight * step;
            LumaTrellisLambda = LumaTrellisScale * step * 4 / 256;
            ChromaTrellisLambda = ChromaTrellisScale * step * 4 / 256;
            Y2TrellisLambda = Y2TrellisScale * step * 16 / 256;
            BaseFilterLevel = Math.Clamp((int)Math.Round(Quantizer.YAc * 0.35, MidpointRounding.AwayFromZero), 0, 63);
        }

        public int QuantizerIndex { get; }

        public Quantizer Quantizer { get; }

        public Vp8EncoderKernels.BlockQuantizer LumaQuantizer { get; }

        public Vp8EncoderKernels.BlockQuantizer ChromaQuantizer { get; }

        /// <summary>Gets the cost of a bit, in squared errors of luma samples.</summary>
        public double Lambda { get; }

        /// <summary>Gets the cost of a bit, in squared errors of chroma samples.</summary>
        public double ChromaLambda { get; }

        /// <summary>Gets the cost of 1/256 bit in squared errors of luma coefficients.</summary>
        public double LumaTrellisLambda { get; }

        /// <summary>Gets the cost of 1/256 bit in squared errors of chroma coefficients.</summary>
        public double ChromaTrellisLambda { get; }

        /// <summary>Gets the cost of 1/256 bit in squared errors of Y2 coefficients.</summary>
        public double Y2TrellisLambda { get; }

        public int BaseFilterLevel { get; }

        /// <summary>Gets the loop-filter level for a scale in halves of the base level.</summary>
        public int GetFilterLevel(int scale) => Math.Min(63, BaseFilterLevel * scale / 2);
    }
}
