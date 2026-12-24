using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The "sharp YUV" refinement of <see cref="Formats.WebPEncoder.SharpYuv"/>: corrects the Y'CbCr 4:2:0 planes of a lossy
/// frame so that the pixels the decoder reconstructs from them are closer to the source.
/// </summary>
/// <remarks>
/// <para>
/// RFC 6386 defines the VP8 planes, not how they become RGB: the WebP container recommends BT.601, and the decoders upsample
/// chroma bilinearly with centered siting (<see cref="WebPYuvConverter"/>, the arithmetic of libwebp and the browsers). This
/// refinement simulates that reconstruction in floating point (upsampling, the limited-range matrix and the clamping to 0 to
/// 255) and runs <see cref="Passes"/> passes, each of two steps:
/// </para>
/// <list type="number">
/// <item><description>
/// Chroma: the error of every visible pixel (source minus reconstruction) is projected on Cb and Cr with the forward BT.601
/// matrix, and each chroma sample moves by the average of the projections of the pixels it contributes to, weighted by its
/// upsampling weights (9, 3, 3 and 1 sixteenths) and by the alpha of the pixels: the adjoint of the upsampling, normalized so
/// that a uniform error is corrected in one step.
/// </description></item>
/// <item><description>
/// Luma: with the new chroma, the error of every visible pixel is projected on Y' (the luma row of the matrix, whose
/// coefficients sum to the inverse of the luma scale of the decoder): a gray error is corrected exactly, and a colored
/// error left by the subsampled chroma is corrected in luminance where the chroma cannot follow an edge.
/// </description></item>
/// </list>
/// <para>
/// The planes are clamped to 0 to 255 after each step and rounded once at the end. The refinement runs on the planes the
/// encoder flattened under fully transparent pixels, which neither contribute nor change: their luma, and the chroma
/// samples whose 2x2 pixels are all transparent, keep the flattened values, so that the visible pixels next to them are
/// corrected against the chroma that is encoded. The design is the library's own: a
/// gradient-style correction of the reconstruction error, not a port.
/// </para>
/// <para>
/// The passes run together, each one <see cref="PassLag"/> rows behind the previous one: a chroma row is final once the last
/// row that contributes to it is read, and a luma row can then be corrected. Only a window of rows is held as
/// <see cref="float"/> (<see cref="AllocationKind.Temporary"/>, about 440 bytes per column), whatever the height.
/// </para>
/// <para>
/// A row is stored as its pixels of even index, then the ones of odd index, so that lane <c>i</c> of every vector is about
/// chroma sample <c>i</c>: the even pixel is upsampled from samples <c>i</c> and <c>i - 1</c>, the odd one from <c>i</c> and
/// <c>i + 1</c>. The rows have a sample of margin on each side (the edge samples repeated) and enough padding for whole
/// vectors, whose pixels are transparent. The contributions to a chroma sample are always added from left to right and from
/// top to bottom: the output does not depend on the size of the vectors.
/// </para>
/// </remarks>
internal static class WebPSharpYuv
{
    /// <summary>The number of chroma-then-luma correction passes.</summary>
    public const int Passes = 4;

    /// <summary>The rows between the correction of the chroma and the one of the luma in a pass, and between that one and the next pass.</summary>
    private const int PassLag = 3;

    private const float LumaScale = WebPYuvConverter.LumaScale / 65536f;
    private const float RedFromCr = WebPYuvConverter.RedFromCr / 65536f;
    private const float GreenFromCb = WebPYuvConverter.GreenFromCb / 65536f;
    private const float GreenFromCr = WebPYuvConverter.GreenFromCr / 65536f;
    private const float BlueFromCb = WebPYuvConverter.BlueFromCb / 65536f;

    // The forward BT.601 limited-range matrix of the encoder (Vp8EncoderKernels.ConvertLumaRow, Vp8Encoder.ConvertChroma)
    private const float LumaFromRed = 16829 / 65536f;
    private const float LumaFromGreen = 33039 / 65536f;
    private const float LumaFromBlue = 6416 / 65536f;
    private const float CbFromRed = -9714 / 65536f;
    private const float CbFromGreen = -19070 / 65536f;
    private const float CbFromBlue = 28784 / 65536f;
    private const float CrFromRed = 28784 / 65536f;
    private const float CrFromGreen = -24103 / 65536f;
    private const float CrFromBlue = -4681 / 65536f;

    /// <summary>Refines the planes in place.</summary>
    /// <param name="scope">The scope charged for the working memory.</param>
    /// <param name="rgba">The source pixels (<c>width * height * 4</c> bytes).</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="luma">The luma plane (the visible <paramref name="width"/> x <paramref name="height"/> area is read and written).</param>
    /// <param name="lumaStride">The luma row length.</param>
    /// <param name="cb">The Cb plane (the visible <c>(width + 1) / 2</c> x <c>(height + 1) / 2</c> area).</param>
    /// <param name="cr">The Cr plane.</param>
    /// <param name="chromaStride">The chroma row length.</param>
    /// <param name="cancellationToken">Checked between rows.</param>
    public static void Refine(AllocationScope scope, ReadOnlySpan<byte> rgba, int width, int height, Span<byte> luma, int lumaStride, Span<byte> cb, Span<byte> cr, int chromaStride, CancellationToken cancellationToken)
    {
        // A row has a margin on each side and whole vectors
        var stride = 2 + (((((width + 1) >> 1) + Vector<float>.Count - 1) / Vector<float>.Count) * Vector<float>.Count);
        using var buffer = scope.Rent(Window.RowCount * stride * sizeof(float), AllocationKind.Temporary);
        var rows = unsafe(MemoryMarshal.Cast<byte, float>(buffer.RawBuffer.AsSpan(0, Window.RowCount * stride * sizeof(float))));
        var window = new Window(rows, stride, width, height);
        var loadedChroma = 0;
        for (var step = 0; step < height + (Passes * PassLag); step++)
        {
            if ((step & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (step < height)
            {
                window.LoadLuma(step, rgba.Slice(step * width * 4, width * 4), luma.Slice(step * lumaStride, width));
                for (; loadedChroma < Math.Min((step >> 1) + 2, window.ChromaHeight); loadedChroma++)
                {
                    window.LoadChroma(loadedChroma, cb.Slice(loadedChroma * chromaStride, window.ChromaWidth), cr.Slice(loadedChroma * chromaStride, window.ChromaWidth));
                }
            }

            for (var pass = 0; pass < Passes; pass++)
            {
                var row = step - (pass * PassLag);
                if (row >= 0 && row < height)
                {
                    window.AccumulateChroma(pass, row);

                    // An even row is the last one that contributes to the previous chroma row
                    if ((row & 1) == 0 && row > 0)
                    {
                        window.CorrectChroma(pass, (row >> 1) - 1);
                    }

                    if (row == height - 1)
                    {
                        window.CorrectChroma(pass, row >> 1);
                    }
                }

                row -= PassLag;
                if (row >= 0 && row < height)
                {
                    window.CorrectLuma(row);
                }
            }

            var refined = step - (Passes * PassLag);
            if (refined >= 0)
            {
                window.StoreLuma(refined, luma.Slice(refined * lumaStride, width));
                if ((refined & 1) == 0)
                {
                    var chromaRow = refined >> 1;
                    window.StoreChroma(chromaRow, cb.Slice(chromaRow * chromaStride, window.ChromaWidth), cr.Slice(chromaRow * chromaStride, window.ChromaWidth));
                }
            }
        }
    }

    private static byte Round(float value) => (byte)Math.Clamp((int)MathF.Floor(value + 0.5f), 0, 255);

    /// <summary>The rows being refined, in rings of <see cref="RingRows"/> rows.</summary>
    private readonly ref struct Window
    {
        /// <summary>The rows of each ring: a power of 2 above the rows used at a time (13 luma rows, 9 chroma rows).</summary>
        private const int RingRows = 16;

        // The planes of a luma row, each followed by the one of the odd pixels
        private const int Y = 0;
        private const int Red = 2;
        private const int Green = 4;
        private const int Blue = 6;
        private const int Alpha = 8;
        private const int LumaPlanes = 10;

        // After the luma rows: the Cb and Cr rows, the sums of each pass (Cb, Cr and weights of two chroma rows), and the
        // projected errors of the current row
        private const int ChromaStart = RingRows * LumaPlanes;
        private const int SumStart = ChromaStart + (RingRows * 2);
        private const int SumPlanes = 3;
        private const int ErrorStart = SumStart + (Passes * 2 * SumPlanes);

        /// <summary>The number of rows of floats of the window.</summary>
        public const int RowCount = ErrorStart + 4;

        private readonly Span<float> _rows;
        private readonly int _stride;
        private readonly int _width;
        private readonly int _height;

        /// <param name="rows">Zeroed memory of <see cref="RowCount"/> rows of <paramref name="stride"/> values.</param>
        /// <param name="stride">The length of a row: the chroma samples in whole vectors, and a margin of one value on each side.</param>
        /// <param name="width">The width of the image.</param>
        /// <param name="height">The height of the image.</param>
        public Window(Span<float> rows, int stride, int width, int height)
        {
            // Every row access relies on these lengths
            ArgumentOutOfRangeException.ThrowIfNotEqual(rows.Length, RowCount * stride);
            ArgumentOutOfRangeException.ThrowIfNotEqual((stride - 2) % Vector<float>.Count, 0, nameof(stride));
            ArgumentOutOfRangeException.ThrowIfLessThan(stride - 2, (width + 1) >> 1, nameof(stride));
            _rows = rows;
            _stride = stride;
            _width = width;
            _height = height;
            ChromaWidth = (width + 1) >> 1;
            ChromaHeight = (height + 1) >> 1;
        }

        public int ChromaWidth { get; }

        public int ChromaHeight { get; }

        /// <summary>Loads the source pixels and the luma of a row.</summary>
        public void LoadLuma(int row, ReadOnlySpan<byte> rgba, ReadOnlySpan<byte> luma)
        {
            var x = 0;
            if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                ref var y = ref GetLuma(row, Y);
                ref var red = ref GetLuma(row, Red);
                ref var green = ref GetLuma(row, Green);
                ref var blue = ref GetLuma(row, Blue);
                ref var alpha = ref GetLuma(row, Alpha);
                var mask = new Vector<uint>(0xFF);
                for (; x + Vector<byte>.Count <= _width; x += Vector<byte>.Count)
                {
                    // Two vectors of chroma samples: four of pixels, and one of luma samples
                    var pixels = rgba.Slice(x * 4, 4 * Vector<byte>.Count);
                    Vector.Widen(new Vector<ushort>(luma.Slice(x, Vector<byte>.Count)), out var luma0, out var luma1);
                    LoadPixels(pixels, luma0, x >> 1, mask, ref y, ref red, ref green, ref blue, ref alpha, _stride);
                    LoadPixels(pixels[(2 * Vector<byte>.Count)..], luma1, (x >> 1) + Vector<float>.Count, mask, ref y, ref red, ref green, ref blue, ref alpha, _stride);
                }
            }

            for (; x < _width; x++)
            {
                var parity = x & 1;
                var column = x >> 1;
                GetRow(GetLumaIndex(row) + Y + parity)[column] = luma[x];
                GetRow(GetLumaIndex(row) + Red + parity)[column] = rgba[x * 4];
                GetRow(GetLumaIndex(row) + Green + parity)[column] = rgba[(x * 4) + 1];
                GetRow(GetLumaIndex(row) + Blue + parity)[column] = rgba[(x * 4) + 2];
                GetRow(GetLumaIndex(row) + Alpha + parity)[column] = rgba[(x * 4) + 3];
            }

            // An odd width has no last odd pixel; past the last sample, the odd pixel contributes twice to the edge sample
            var odd = GetRow(GetLumaIndex(row) + Alpha + 1);
            if ((_width & 1) != 0)
            {
                odd[ChromaWidth - 1] = 0;
            }

            GetRow(GetLumaIndex(row) + Alpha)[ChromaWidth] = odd[ChromaWidth - 1];

            static void LoadPixels(ReadOnlySpan<byte> pixels, Vector<uint> luma, int column, Vector<uint> mask, ref float y, ref float red, ref float green, ref float blue, ref float alpha, int stride)
            {
                var first = new Vector<ulong>(pixels);
                var second = new Vector<ulong>(pixels[Vector<byte>.Count..]);
                var even = Vector.Narrow(first, second);
                var odd = Vector.Narrow(first >> 32, second >> 32);
                Store(ToSingle(luma & mask), ref y, column);
                Store(ToSingle(luma >> 8), ref y, column + stride);
                Store(ToSingle(even & mask), ref red, column);
                Store(ToSingle(odd & mask), ref red, column + stride);
                Store(ToSingle((even >> 8) & mask), ref green, column);
                Store(ToSingle((odd >> 8) & mask), ref green, column + stride);
                Store(ToSingle((even >> 16) & mask), ref blue, column);
                Store(ToSingle((odd >> 16) & mask), ref blue, column + stride);
                Store(ToSingle(even >> 24), ref alpha, column);
                Store(ToSingle(odd >> 24), ref alpha, column + stride);
            }
        }

        /// <summary>Loads a row of chroma samples.</summary>
        public void LoadChroma(int row, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr)
        {
            Load(cb, GetRow(GetChromaIndex(row)));
            Load(cr, GetRow(GetChromaIndex(row) + 1));
            RepeatEdges(row);

            static void Load(ReadOnlySpan<byte> source, Span<float> destination)
            {
                for (var x = 0; x < source.Length; x++)
                {
                    destination[x] = source[x];
                }
            }
        }

        /// <summary>Rounds the luma of a row; the transparent pixels still have the value they were loaded with.</summary>
        public void StoreLuma(int row, Span<byte> luma)
        {
            var x = 0;
            if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                ref var y = ref GetLuma(row, Y);
                for (; x + Vector<byte>.Count <= luma.Length; x += Vector<byte>.Count)
                {
                    var column = x >> 1;
                    var first = RoundToUInt32(Load(ref y, column)) | (RoundToUInt32(Load(ref y, column + _stride)) << 8);
                    column += Vector<float>.Count;
                    var second = RoundToUInt32(Load(ref y, column)) | (RoundToUInt32(Load(ref y, column + _stride)) << 8);
                    Vector.AsVectorByte(Vector.Narrow(first, second)).CopyTo(luma[x..]);
                }
            }

            for (; x < luma.Length; x++)
            {
                luma[x] = Round(GetRow(GetLumaIndex(row) + Y + (x & 1))[x >> 1]);
            }

            // The samples are 0 to 255: the truncation is a floor
            static Vector<uint> RoundToUInt32(Vector<float> value) => Vector.AsVectorUInt32(Vector.ConvertToInt32(value + new Vector<float>(0.5f)));
        }

        /// <summary>Rounds a row of chroma samples.</summary>
        public void StoreChroma(int row, Span<byte> cb, Span<byte> cr)
        {
            Store(GetRow(GetChromaIndex(row)), cb);
            Store(GetRow(GetChromaIndex(row) + 1), cr);

            static void Store(ReadOnlySpan<float> source, Span<byte> destination)
            {
                for (var x = 0; x < destination.Length; x++)
                {
                    destination[x] = Round(source[x]);
                }
            }
        }

        /// <summary>Adds the projected errors of a row to the sums of the two chroma rows it is upsampled from.</summary>
        public void AccumulateChroma(int pass, int row)
        {
            var near = row >> 1;
            var far = GetFarRow(row);
            ref var errors = ref unsafe(MemoryMarshal.GetReference(GetRow(ErrorStart)));
            for (var column = 0; column < ChromaWidth; column += Vector<float>.Count)
            {
                GetErrors(row, near, far, column, odd: 0, out var red, out var green, out var blue);
                Store((new Vector<float>(CbFromRed) * red) + (new Vector<float>(CbFromGreen) * green) + (new Vector<float>(CbFromBlue) * blue), ref errors, column);
                Store((new Vector<float>(CrFromRed) * red) + (new Vector<float>(CrFromGreen) * green) + (new Vector<float>(CrFromBlue) * blue), ref errors, column + (2 * _stride));
                GetErrors(row, near, far, column, odd: 1, out red, out green, out blue);
                Store((new Vector<float>(CbFromRed) * red) + (new Vector<float>(CbFromGreen) * green) + (new Vector<float>(CbFromBlue) * blue), ref errors, column + _stride);
                Store((new Vector<float>(CrFromRed) * red) + (new Vector<float>(CrFromGreen) * green) + (new Vector<float>(CrFromBlue) * blue), ref errors, column + (3 * _stride));
            }

            for (var plane = 0; plane < 2; plane++)
            {
                GetRow(ErrorStart + (2 * plane))[ChromaWidth] = GetRow(ErrorStart + (2 * plane) + 1)[ChromaWidth - 1];
                if (near == far)
                {
                    AccumulateBoth(row, GetSumIndex(pass, near) + plane, plane);
                }
                else
                {
                    Accumulate(row, GetSumIndex(pass, near) + plane, plane, innerWeight: 9, outerWeight: 3);
                    Accumulate(row, GetSumIndex(pass, far) + plane, plane, innerWeight: 3, outerWeight: 1);
                }
            }

            if (near == far)
            {
                AccumulateWeights(row, GetSumIndex(pass, near) + 2, innerWeight: 12, outerWeight: 4);
            }
            else
            {
                AccumulateWeights(row, GetSumIndex(pass, near) + 2, innerWeight: 9, outerWeight: 3);
                AccumulateWeights(row, GetSumIndex(pass, far) + 2, innerWeight: 3, outerWeight: 1);
            }
        }

        /// <summary>Moves the samples of a chroma row by the average of the errors, where a pixel of their 2x2 block is visible, and clears the sums.</summary>
        public void CorrectChroma(int pass, int row)
        {
            var hasSecondRow = (2 * row) + 1 < _height;
            ref var top = ref GetLuma(2 * row, Alpha);
            ref var bottom = ref GetLuma((2 * row) + (hasSecondRow ? 1 : 0), Alpha);
            ref var chroma = ref unsafe(MemoryMarshal.GetReference(GetRow(GetChromaIndex(row))));
            ref var sums = ref unsafe(MemoryMarshal.GetReference(GetRow(GetSumIndex(pass, row))));
            for (var column = 0; column < ChromaWidth; column += Vector<float>.Count)
            {
                var alpha = Load(ref top, column) + Load(ref top, column + _stride) + Load(ref bottom, column) + Load(ref bottom, column + _stride);
                var isVisible = Vector.GreaterThan(alpha, Vector<float>.Zero);
                var weights = Load(ref sums, column + (2 * _stride));
                for (var plane = 0; plane < 2; plane++)
                {
                    var offset = column + (plane * _stride);
                    var value = Load(ref chroma, offset);
                    Store(Vector.ConditionalSelect(isVisible, Clamp(value + (Load(ref sums, offset) / weights)), value), ref chroma, offset);
                }
            }

            _rows.Slice(GetSumIndex(pass, row) * _stride, SumPlanes * _stride).Clear();
            RepeatEdges(row);
        }

        /// <summary>Corrects the luma of the visible pixels of a row.</summary>
        public void CorrectLuma(int row)
        {
            var near = row >> 1;
            var far = GetFarRow(row);
            ref var luma = ref GetLuma(row, Y);
            ref var alpha = ref GetLuma(row, Alpha);
            for (var column = 0; column < ChromaWidth; column += Vector<float>.Count)
            {
                for (var odd = 0; odd < 2; odd++)
                {
                    GetErrors(row, near, far, column, odd, out var red, out var green, out var blue);
                    var offset = column + (odd * _stride);
                    var value = Load(ref luma, offset);
                    var corrected = Clamp(value + (new Vector<float>(LumaFromRed) * red) + (new Vector<float>(LumaFromGreen) * green) + (new Vector<float>(LumaFromBlue) * blue));
                    Store(Vector.ConditionalSelect(Vector.GreaterThan(Load(ref alpha, offset), Vector<float>.Zero), corrected, value), ref luma, offset);
                }
            }
        }

        /// <summary>Gets the source minus the reconstruction of the even or odd pixels, with the upsampling and the conversion of the decoder.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void GetErrors(int row, int nearRow, int farRow, int column, int odd, out Vector<float> red, out Vector<float> green, out Vector<float> blue)
        {
            var side = column + (2 * odd) - 1;
            ref var near = ref unsafe(MemoryMarshal.GetReference(GetRow(GetChromaIndex(nearRow))));
            ref var far = ref unsafe(MemoryMarshal.GetReference(GetRow(GetChromaIndex(farRow))));
            var cb = Upsample(Load(ref near, column), Load(ref near, side), Load(ref far, column), Load(ref far, side)) - new Vector<float>(128);
            var cr = Upsample(Load(ref near, column + _stride), Load(ref near, side + _stride), Load(ref far, column + _stride), Load(ref far, side + _stride)) - new Vector<float>(128);
            ref var pixels = ref GetLuma(row, Y);
            var offset = column + (odd * _stride);
            var c = new Vector<float>(LumaScale) * (Load(ref pixels, offset) - new Vector<float>(16));
            red = Load(ref pixels, offset + (Red * _stride)) - Clamp(c + (new Vector<float>(RedFromCr) * cr));
            green = Load(ref pixels, offset + (Green * _stride)) - Clamp(c - (new Vector<float>(GreenFromCb) * cb) - (new Vector<float>(GreenFromCr) * cr));
            blue = Load(ref pixels, offset + (Blue * _stride)) - Clamp(c + (new Vector<float>(BlueFromCb) * cb));

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static Vector<float> Upsample(Vector<float> nearNear, Vector<float> nearFar, Vector<float> farNear, Vector<float> farFar)
                => ((new Vector<float>(9) * nearNear) + (new Vector<float>(3) * nearFar) + (new Vector<float>(3) * farNear) + farFar) * new Vector<float>(1 / 16f);
        }

        /// <summary>
        /// Adds the errors of a row to the sums of one chroma row: for a sample, the odd pixel on its left, its two pixels, then
        /// the even pixel on its right, weighted by their alpha.
        /// </summary>
        private void Accumulate(int row, int sumIndex, int plane, float innerWeight, float outerWeight)
        {
            var sumRow = GetRow(sumIndex);
            var firstSum = sumRow[0];
            ref var sums = ref unsafe(MemoryMarshal.GetReference(sumRow));
            ref var errors = ref unsafe(MemoryMarshal.GetReference(GetRow(ErrorStart + (2 * plane))));
            ref var alpha = ref GetLuma(row, Alpha);
            var inner = new Vector<float>(innerWeight);
            var outer = new Vector<float>(outerWeight);
            for (var column = 0; column < ChromaWidth; column += Vector<float>.Count)
            {
                var sum = Load(ref sums, column);
                sum += outer * Load(ref alpha, column + _stride - 1) * Load(ref errors, column + _stride - 1);
                sum += inner * Load(ref alpha, column) * Load(ref errors, column);
                sum += inner * Load(ref alpha, column + _stride) * Load(ref errors, column + _stride);
                sum += outer * Load(ref alpha, column + 1) * Load(ref errors, column + 1);
                Store(sum, ref sums, column);
            }

            // The first pixel contributes twice to the first sample, before the second pixel
            var evenAlpha = GetRow(GetLumaIndex(row) + Alpha);
            var evenErrors = GetRow(ErrorStart + (2 * plane));
            firstSum += innerWeight * evenAlpha[0] * evenErrors[0];
            firstSum += outerWeight * evenAlpha[0] * evenErrors[0];
            firstSum += innerWeight * GetRow(GetLumaIndex(row) + Alpha + 1)[0] * GetRow(ErrorStart + (2 * plane) + 1)[0];
            firstSum += outerWeight * evenAlpha[1] * evenErrors[1];
            sumRow[0] = firstSum;
        }

        /// <summary>The same sums when both chroma rows of a row are the same one (the first and the last chroma rows): each pixel contributes twice.</summary>
        private void AccumulateBoth(int row, int sumIndex, int plane)
        {
            var sumRow = GetRow(sumIndex);
            var firstSum = sumRow[0];
            ref var sums = ref unsafe(MemoryMarshal.GetReference(sumRow));
            ref var errors = ref unsafe(MemoryMarshal.GetReference(GetRow(ErrorStart + (2 * plane))));
            ref var alpha = ref GetLuma(row, Alpha);
            for (var column = 0; column < ChromaWidth; column += Vector<float>.Count)
            {
                var sum = Load(ref sums, column);
                sum = Add(sum, 3, 1, Load(ref alpha, column + _stride - 1), Load(ref errors, column + _stride - 1));
                sum = Add(sum, 9, 3, Load(ref alpha, column), Load(ref errors, column));
                sum = Add(sum, 9, 3, Load(ref alpha, column + _stride), Load(ref errors, column + _stride));
                sum = Add(sum, 3, 1, Load(ref alpha, column + 1), Load(ref errors, column + 1));
                Store(sum, ref sums, column);
            }

            ReadOnlySpan<float> weights = [9, 3, 3, 1, 9, 3, 3, 1];
            var evenAlpha = GetRow(GetLumaIndex(row) + Alpha);
            var evenErrors = GetRow(ErrorStart + (2 * plane));
            for (var i = 0; i < weights.Length; i++)
            {
                // The first pixel four times, then the second and the third twice
                var (pixelAlpha, error) = i switch
                {
                    < 4 => (evenAlpha[0], evenErrors[0]),
                    < 6 => (GetRow(GetLumaIndex(row) + Alpha + 1)[0], GetRow(ErrorStart + (2 * plane) + 1)[0]),
                    _ => (evenAlpha[1], evenErrors[1]),
                };
                firstSum += weights[i] * pixelAlpha * error;
            }

            sumRow[0] = firstSum;

            static Vector<float> Add(Vector<float> sum, float firstWeight, float secondWeight, Vector<float> alpha, Vector<float> error)
                => sum + (new Vector<float>(firstWeight) * alpha * error) + (new Vector<float>(secondWeight) * alpha * error);
        }

        /// <summary>Adds the weights of the contributions of a row to one chroma row: sums of integers, exact in any order.</summary>
        private void AccumulateWeights(int row, int sumIndex, float innerWeight, float outerWeight)
        {
            var sumRow = GetRow(sumIndex);
            var firstSum = sumRow[0];
            ref var sums = ref unsafe(MemoryMarshal.GetReference(sumRow));
            ref var alpha = ref GetLuma(row, Alpha);
            for (var column = 0; column < ChromaWidth; column += Vector<float>.Count)
            {
                var inner = Load(ref alpha, column) + Load(ref alpha, column + _stride);
                var outer = Load(ref alpha, column + _stride - 1) + Load(ref alpha, column + 1);
                Store(Load(ref sums, column) + (new Vector<float>(innerWeight) * inner) + (new Vector<float>(outerWeight) * outer), ref sums, column);
            }

            var evenAlpha = GetRow(GetLumaIndex(row) + Alpha);
            sumRow[0] = firstSum + (innerWeight * (evenAlpha[0] + GetRow(GetLumaIndex(row) + Alpha + 1)[0])) + (outerWeight * (evenAlpha[0] + evenAlpha[1]));
        }

        private int GetFarRow(int row) => (row & 1) == 0 ? Math.Max((row >> 1) - 1, 0) : Math.Min((row >> 1) + 1, ChromaHeight - 1);

        /// <summary>Repeats the first and the last samples of a chroma row in its margins.</summary>
        private void RepeatEdges(int row)
        {
            for (var plane = 0; plane < 2; plane++)
            {
                var start = (GetChromaIndex(row) + plane) * _stride;
                _rows[start] = _rows[start + 1];
                _rows[start + ChromaWidth + 1] = _rows[start + ChromaWidth];
            }
        }

        private static int GetLumaIndex(int row) => (row & (RingRows - 1)) * LumaPlanes;

        private static int GetChromaIndex(int row) => ChromaStart + ((row & (RingRows - 1)) * 2);

        private static int GetSumIndex(int pass, int row) => SumStart + (((pass * 2) + (row & 1)) * SumPlanes);

        /// <summary>Gets a row from its first sample: the margin is before it.</summary>
        private Span<float> GetRow(int index) => _rows.Slice((index * _stride) + 1, _stride - 1);

        private ref float GetLuma(int row, int plane) => ref unsafe(MemoryMarshal.GetReference(GetRow(GetLumaIndex(row) + plane)));

        private static Vector<float> ToSingle(Vector<uint> value) => Vector.ConvertToSingle(Vector.AsVectorInt32(value));

        private static Vector<float> Clamp(Vector<float> value) => Vector.Min(Vector.Max(value, Vector<float>.Zero), new Vector<float>(255));

        // The offsets are in the rows of the window (see the constructor): a column is at most one vector before the end of its
        // row, and the rows of the planes of a group follow each other
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<float> Load(ref float start, int offset) => unsafe(Vector.LoadUnsafe(ref Unsafe.Add(ref start, offset)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Store(Vector<float> value, ref float start, int offset)
        {
            unsafe { value.StoreUnsafe(ref Unsafe.Add(ref start, offset)); }
        }
    }
}
