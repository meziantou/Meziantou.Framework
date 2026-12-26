using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>Blurs: the pixels of a layer before it is drawn, or the pixels that are already drawn.</content>
/// <remarks>
/// <para>
/// <b>Contract.</b> With the pixels read as 16-bit colors (<see cref="ImageFrame.ReadRgba64"/>), <c>a</c> their alpha and
/// <c>p = c a / 65535</c> each of their colors multiplied by it, the blur of the pixel <c>(x, y)</c> is, for the
/// alpha and for each <c>p</c>, <c>sum w(i) w(j) v(x + i, y + j)</c> over the weights of <see cref="GaussianKernel"/>:
/// the rows first, then the columns of the result, in double precision, the intermediate values being kept in single
/// precision. The pixels beyond those that can be read are taken to be the nearest ones that can: beyond the edges of
/// the canvas, the drawing continues as on its edges. The result is the alpha <c>floor(A + 1/2 + 2^-20)</c> and the
/// colors <c>floor(65535 P / A + 1/2 + 2^-20)</c>, converted to the pixel format like any brush color, and it replaces
/// the pixel: entirely, or in proportion to the coverage of the clip (<see cref="CompositeMode.Source"/>). A pixel
/// whose blur reads transparent pixels only is not written.
/// </para>
/// <para>
/// <b>Linear light.</b> When the paints are combined in linear light (<see cref="DrawingCanvas.Compositing(CompositingSpace, DrawingAction)"/>),
/// what is blurred is light: with <c>l</c> the light the 16-bit color <c>c</c> decodes to (the function of the
/// transfer characteristics of the image, or the tone curve of its channel in the ICC profile), <c>p = l a</c>, and
/// the colors of the result are <c>floor(65535 encode(P / A) + 1/2 + 2^-20)</c>. The alpha is blurred as it is.
/// </para>
/// <para>
/// <b>Method.</b> The pixels are blurred in place, from the first row to the last one. The blurred rows a row needs
/// (as many as the blur has weights) are kept in a ring: each row of the pixels is read once, before the rows that are
/// written reach it, and only where the blur of the area reaches. The working storage is rented before a pixel
/// changes, from the allocation scope of the image, and kept until the session ends.
/// </para>
/// <para>
/// <b>Workers.</b> The rows of an area of at least <see cref="MinPixelsForParallelPaint"/> pixels are split between up
/// to <see cref="ImageConfiguration.MaxDegreeOfParallelism"/> workers (<see cref="EffectWorkers"/>), by batches of rows of the
/// result: the workers blur along themselves the rows the batch needs that the ring does not have, wait for one another,
/// then compute and write the rows of the batch. The ring holds a batch more than the rows of a blur by one worker. Every
/// sum is made by one worker, in the order of the weights: the pixels are those of one worker.
/// </para>
/// </remarks>
internal sealed partial class DrawingSession
{
    private const double BlurRoundingOffset = 0.5 + (1.0 / 1048576);

    /// <summary>The number of pixels of the result per worker between two times the workers of a blur wait for one another.</summary>
    private const long MinBlurPixelsPerWorker = 32 * 1024;

    private PooledBuffer? _blurWeights;
    private long _blurWeightCapacity;
    private PooledBuffer? _blurRing;
    private long _blurRingCapacity;
    private PooledBuffer? _blurCoverage;
    private PooledBuffer? _blurRows;
    private long _blurRowCapacity;

    /// <summary>Blurs the pixels that are already drawn, where the clip lets a drawing through.</summary>
    /// <param name="sigma">The standard deviation of the blur.</param>
    /// <exception cref="ArgumentException">The standard deviation is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The standard deviation is negative or too large.</exception>
    /// <exception cref="ImageResourceLimitException">The working storage exceeds the allocation limit. No pixel is changed.</exception>
    public void BlurBackdrop(double sigma)
    {
        GaussianKernel.Validate(sigma, nameof(sigma));
        _cancellationToken.ThrowIfCancellationRequested();
        sigma = ToCanvasBlur(sigma);
        GetClipBounds(out var left, out var top, out var right, out var bottom, out _);
        if (!(sigma > 0) || right <= left || bottom <= top)
            return;

        // The pixels that hold a drawing: those of the canvas, or those a layer can draw on
        var bounds = new Rectangle(0, 0, Width, Height);
        if (_layerDepth > 0)
        {
            var level = _layers[_layerDepth - 1];
            bounds = Rectangle.FromLTRB(level.Left, level.Top, level.Right, level.Bottom);
        }

        left = Math.Max(left, bounds.Left);
        top = Math.Max(top, bounds.Top);
        right = Math.Min(right, bounds.Right);
        bottom = Math.Min(bottom, bounds.Bottom);
        if (right <= left || bottom <= top)
            return;

        var area = Rectangle.FromLTRB(left, top, right, bottom);
        ReserveBlur(sigma, bounds, area);
        if (!_thumbnailRemoved)
        {
            // The pixels are about to change: the EXIF thumbnail no longer shows them
            _image.Metadata.RemoveStaleThumbnail();
            _thumbnailRemoved = true;
        }

        MarkDrawn(area.Left, area.Top, area.Right, area.Bottom);
        for (var i = 0; i < _frames.Length; i++)
        {
            BlurPixels(_frames[i], _storages[i], sigma, bounds, area, applyClip: true);
        }
    }

    /// <summary>Blurs the pixels of a layer the clip it started under can show. The pixels of the layer are still held by the session.</summary>
    private void BlurLayer(LayerLevel level)
    {
        var bounds = Rectangle.FromLTRB(level.Left, level.Top, level.Right, level.Bottom);
        if (level.DirtyRight <= level.DirtyLeft)
            return;

        // The blur of a pixel too far from every pixel that may not be transparent reads transparent pixels only: it
        // stays as it is. The blur reads the pixels beyond the bounds as those on their edges.
        var radius = GaussianKernel.GetRadius(level.BlurSigma);
        var (reachLeft, reachRight) = GetReach(level.DirtyLeft, level.DirtyRight, bounds.Left, bounds.Right, radius, radius);
        var (reachTop, reachBottom) = GetReach(level.DirtyTop, level.DirtyBottom, bounds.Top, bounds.Bottom, radius, radius);
        var left = (int)Math.Max(level.VisibleLeft, reachLeft);
        var top = (int)Math.Max(level.VisibleTop, reachTop);
        var right = (int)Math.Min(level.VisibleRight, reachRight);
        var bottom = (int)Math.Min(level.VisibleBottom, reachBottom);
        if (right <= left || bottom <= top)
            return;

        var area = Rectangle.FromLTRB(left, top, right, bottom);
        ReserveBlur(level.BlurSigma, bounds, area);
        level.MarkDirty(area.Left, area.Top, area.Right, area.Bottom);
        BlurPixels(level.Frames![0], level.Storages![0], level.BlurSigma, bounds, area, applyClip: false);
    }

    /// <summary>Rents the working storage of a blur: every rental comes before the first pixel that changes.</summary>
    private void ReserveBlur(double sigma, Rectangle bounds, Rectangle area)
    {
        var scope = _image.Owner.Scope;
        var taps = (2L * GaussianKernel.GetRadius(sigma)) + 1;
        if (taps > _blurWeightCapacity)
        {
            _blurWeights?.Dispose();
            _blurWeights = null;
            _blurWeightCapacity = 0;
            _blurWeights = ResampleWeights.Rent<double>(scope, taps);
            _blurWeightCapacity = taps;
        }

        var workers = GetEffectWorkerCount(area.Width, area.Height);
        var rows = GetBlurRingRows(taps, bounds, area, workers);
        var ring = (long)rows * area.Width * 4;
        if (ring > _blurRingCapacity)
        {
            _blurRing?.Dispose();
            _blurRing = null;
            _blurRingCapacity = 0;
            _blurRing = ResampleWeights.Rent<float>(scope, ring);
            _blurRingCapacity = ring;
        }

        if (rows > _blurRowCapacity)
        {
            _blurRows?.Dispose();
            _blurRows = null;
            _blurRowCapacity = 0;
            _blurRows = ResampleWeights.Rent<int>(scope, rows);
            _blurRowCapacity = rows;
        }

        EnsureEffectScratch(workers, EffectRows.Blur);
        EnsureFullCoverageRow();
    }

    /// <summary>Rents the row of full coverages that pixels are replaced with, when the session has none yet.</summary>
    private void EnsureFullCoverageRow()
    {
        if (_blurCoverage is null)
        {
            _blurCoverage = ResampleWeights.Rent<uint>(_image.Owner.Scope, Width);
            var coverage = unsafe(MemoryMarshal.Cast<byte, uint>(_blurCoverage.Span))[..Width];
            coverage.Fill(CoverageRasterizer.FullCoverage);
        }
    }

    /// <summary>Blurs pixels of a frame in place.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="storage">Its storage, held by the session.</param>
    /// <param name="sigma">The standard deviation of the blur.</param>
    /// <param name="bounds">The pixels that can be read: those beyond them are the nearest of them.</param>
    /// <param name="area">The pixels that are blurred, inside the bounds.</param>
    /// <param name="applyClip">Whether the pixels are replaced in proportion to the coverage of the clip.</param>
    private void BlurPixels(ImageFrame frame, PixelStorage storage, double sigma, Rectangle bounds, Rectangle area, bool applyClip)
    {
        var radius = GaussianKernel.GetRadius(sigma);
        var taps = (2 * radius) + 1;
        GaussianKernel.Fill(sigma, unsafe(MemoryMarshal.Cast<byte, double>(_blurWeights!.Span))[..taps]);

        // The pixel of the bounds the first weight of the first pixel of the area applies to, and the pixels of a row
        // the blur along it reads: beyond the bounds, those on their edges
        var firstColumn = area.Left - radius - bounds.Left;
        var readColumn = Math.Clamp(firstColumn, 0, bounds.Width - 1);
        var readCount = Math.Clamp(firstColumn + area.Width + taps - 2, 0, bounds.Width - 1) - readColumn + 1;
        var workers = GetEffectWorkerCount(area.Width, area.Height);
        var pass = new BlurPass(frame, storage, bounds, area, radius, GetBlurRingRows(taps, bounds, area, workers), firstColumn, readColumn, readCount, applyClip && _clipDepth != 0);

        // The rows of a batch are written once the rows they need are blurred along themselves, which reads no row that was
        // written: those come before all the rows still to read
        var batch = workers == 1 ? 1 : GetBlurBatchRows(area.Width, workers);
        var next = Math.Max(area.Top - radius, bounds.Top);
        for (var y = area.Top; y < area.Bottom; y += batch)
        {
            var end = Math.Min(y + batch, area.Bottom);
            var readEnd = Math.Min(end + radius, bounds.Bottom);
            EffectWorkers.Run(readEnd - next, area.Width, workers, (Session: this, Pass: pass, First: next), static (state, start, end, worker) => state.Session.ReadBlurRows(state.Pass, state.First + start, state.First + end, worker));
            next = Math.Max(next, readEnd);
            EffectWorkers.Run(end - y, area.Width, workers, (Session: this, Pass: pass, First: y), static (state, start, end, worker) => state.Session.WriteBlurRows(state.Pass, state.First + start, state.First + end, worker));
        }
    }

    /// <summary>Gets the number of blurred rows that are kept: those the rows of a batch of the result need, and no more than the pixels have.</summary>
    private static int GetBlurRingRows(long taps, Rectangle bounds, Rectangle area, int workers)
        => (int)Math.Min(workers == 1 ? taps : taps - 1 + GetBlurBatchRows(area.Width, workers), bounds.Height);

    /// <summary>Gets the number of rows of the result that several workers compute between two times they wait for one another.</summary>
    private static int GetBlurBatchRows(int width, int workers)
        => EffectWorkers.TestIgnoreMinimumSize ? workers + 1 : (int)Math.Max(((workers * MinBlurPixelsPerWorker) - 1) / width, 0) + 1;

    /// <summary>Blurs rows of the pixels along themselves, into their slots of the ring.</summary>
    private void ReadBlurRows(in BlurPass pass, int first, int end, int worker)
    {
        var width = pass.Area.Width;
        var weights = unsafe(MemoryMarshal.Cast<byte, double>(_blurWeights!.Span))[..((2 * pass.Radius) + 1)];
        var ring = unsafe(MemoryMarshal.Cast<byte, float>(_blurRing!.Span));
        var hasOpacity = unsafe(MemoryMarshal.Cast<byte, int>(_blurRows!.Span))[..pass.RingRows];
        var scratch = _effectScratch[worker]!;
        var premultiplied = scratch.BlurValues[..(4 * pass.ReadCount)];
        var source = scratch.BlurPixels[..pass.ReadCount];

        // In linear light, the light of every 16-bit sample of each channel; none on the stored values
        ReadOnlySpan<double> decodeRed = default;
        ReadOnlySpan<double> decodeGreen = default;
        ReadOnlySpan<double> decodeBlue = default;
        if (_curves is { } curves)
        {
            decodeRed = curves.GetDecode16(0);
            decodeGreen = curves.GetDecode16(1);
            decodeBlue = curves.GetDecode16(2);
        }
        else if (_transfer != 0)
        {
            decodeRed = decodeGreen = decodeBlue = CicpTransfer.GetDecode16(_transfer);
        }

        for (var row = first; row < end; row++)
        {
            if ((row & 15) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            var slot = (row - pass.Bounds.Top) % pass.RingRows;
            pass.Frame.ReadRgba64(pass.Storage, row, pass.Bounds.Left + pass.ReadColumn, source);
            hasOpacity[slot] = BlurRow(source, premultiplied, weights, pass.FirstColumn - pass.ReadColumn, ring.Slice(slot * width * 4, width * 4), decodeRed, decodeGreen, decodeBlue) ? 1 : 0;
        }
    }

    /// <summary>Computes rows of the result from the rows of the ring, and writes them.</summary>
    private void WriteBlurRows(in BlurPass pass, int first, int end, int worker)
    {
        var bounds = pass.Bounds;
        var area = pass.Area;
        var width = area.Width;
        var ringRows = pass.RingRows;
        var taps = (2 * pass.Radius) + 1;
        ReadOnlySpan<double> weights = unsafe(MemoryMarshal.Cast<byte, double>(_blurWeights!.Span))[..taps];
        ReadOnlySpan<float> ring = unsafe(MemoryMarshal.Cast<byte, float>(_blurRing!.Span));
        ReadOnlySpan<int> hasOpacity = unsafe(MemoryMarshal.Cast<byte, int>(_blurRows!.Span))[..ringRows];
        ReadOnlySpan<uint> full = unsafe(MemoryMarshal.Cast<byte, uint>(_blurCoverage!.Span))[..width];
        var scratch = _effectScratch[worker]!;
        var sums = scratch.BlurValues.Slice(4 * Width, 4 * width);
        var samples = scratch.BlurPixels.Slice(Width, width);
        var colors = scratch.Colors[..(4 * width)];
        var transfer = _transfer;
        var curves = _curves;
        var isLinear = transfer != 0 || curves is not null;

        // The rows of the ring a row of the result adds, and their weights: added a group at a time
        Span<int> offsets = stackalloc int[BlurKernels.MaxSummedRows];
        Span<double> rowWeights = stackalloc double[BlurKernels.MaxSummedRows];
        for (var y = first; y < end; y++)
        {
            if ((y & 15) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            var any = false;
            var count = 0;
            for (var tap = 0; tap < taps; tap++)
            {
                var row = y - pass.Radius + tap;
                row = row < bounds.Top ? bounds.Top : row >= bounds.Bottom ? bounds.Bottom - 1 : row;

                // A row without any opacity where it is read adds nothing
                var slot = (row - bounds.Top) % ringRows;
                if (hasOpacity[slot] == 0)
                    continue;

                offsets[count] = slot * width * 4;
                rowWeights[count] = weights[tap];
                if (++count == offsets.Length)
                {
                    BlurKernels.SumRows(sums, ring, offsets, rowWeights, isFirst: !any);
                    any = true;
                    count = 0;
                }
            }

            if (count != 0)
            {
                BlurKernels.SumRows(sums, ring, offsets[..count], rowWeights[..count], isFirst: !any);
                any = true;
            }

            if (!any)
                continue;

            for (var x = 0; x < width; x++)
            {
                var sum = sums.Slice(x * 4, 4);
                var alpha = RoundBlur(sum[3]);
                if (alpha == 0)
                {
                    samples[x] = default;
                }
                else if (isLinear)
                {
                    samples[x] = new Rgba64(
                        RoundBlur(EncodeLight(transfer, curves, 0, sum[0] / sum[3]) * ushort.MaxValue),
                        RoundBlur(EncodeLight(transfer, curves, 1, sum[1] / sum[3]) * ushort.MaxValue),
                        RoundBlur(EncodeLight(transfer, curves, 2, sum[2] / sum[3]) * ushort.MaxValue),
                        alpha);
                }
                else
                {
                    samples[x] = new Rgba64(RoundBlur(sum[0] * ushort.MaxValue / sum[3]), RoundBlur(sum[1] * ushort.MaxValue / sum[3]), RoundBlur(sum[2] * ushort.MaxValue / sum[3]), alpha);
                }
            }

            pass.Frame.ConvertDrawingColors(samples, colors);
            var column = area.Left;
            var run = full;
            ReadOnlySpan<ushort> paint = colors;
            if (pass.IsClipped)
            {
                if (!ApplyClip(y, ref column, ref run, out var skipped, GetEffectClipRow(worker)))
                    continue;

                paint = paint.Slice(skipped * 4, run.Length * 4);
            }

            pass.Frame.CompositePixels(pass.Storage, y, column, run, new DrawingSource(paint, CompositeMode.Source));
        }
    }

    /// <summary>Blurs a row of pixels along itself: the alpha and the colors multiplied by it, for each pixel of the area.</summary>
    /// <param name="source">The pixels of the row that can be read.</param>
    /// <param name="premultiplied">Working storage: four values per pixel of the row.</param>
    /// <param name="weights">The weights of the blur.</param>
    /// <param name="firstColumn">The pixel of the row the first weight of the first pixel of the area applies to.</param>
    /// <param name="blurred">The result: four values per pixel of the area.</param>
    /// <param name="decodeRed">The light of every 16-bit red sample when the blur adds light, or an empty span when it adds the stored values.</param>
    /// <param name="decodeGreen">The light of every 16-bit green sample.</param>
    /// <param name="decodeBlue">The light of every 16-bit blue sample.</param>
    /// <returns><see langword="false"/> when every pixel of the row is transparent: the result is not written.</returns>
    private static bool BlurRow(ReadOnlySpan<Rgba64> source, Span<double> premultiplied, ReadOnlySpan<double> weights, int firstColumn, Span<float> blurred, ReadOnlySpan<double> decodeRed, ReadOnlySpan<double> decodeGreen, ReadOnlySpan<double> decodeBlue)
    {
        var isLinear = !decodeRed.IsEmpty;
        var any = false;
        for (var i = 0; i < source.Length; i++)
        {
            var pixel = source[i];
            var entry = premultiplied.Slice(i * 4, 4);
            double alpha = pixel.A;
            any |= pixel.A != 0;
            if (isLinear)
            {
                entry[0] = decodeRed[pixel.R] * alpha;
                entry[1] = decodeGreen[pixel.G] * alpha;
                entry[2] = decodeBlue[pixel.B] * alpha;
            }
            else
            {
                entry[0] = pixel.R * alpha / ushort.MaxValue;
                entry[1] = pixel.G * alpha / ushort.MaxValue;
                entry[2] = pixel.B * alpha / ushort.MaxValue;
            }

            entry[3] = alpha;
        }

        if (!any)
            return false;

        BlurKernels.BlurRow(premultiplied[..(source.Length * 4)], weights, firstColumn, blurred);
        return true;
    }

    /// <summary>Encodes light to a fraction of the largest sample, with the function of the image or the tone curve of a channel of its profile.</summary>
    private static double EncodeLight(byte transfer, LinearLightCurves? curves, int channel, double light)
        => curves is null ? CicpTransfer.Encode(transfer, light) : curves.Encode(channel, light);

    // Written so that a value that is not a number is zero
    private static ushort RoundBlur(double value)
    {
        var rounded = Math.Floor(value + BlurRoundingOffset);
        return rounded >= ushort.MaxValue ? ushort.MaxValue : rounded > 0 ? (ushort)rounded : (ushort)0;
    }

    private void DisposeBlur()
    {
        _blurWeights?.Dispose();
        _blurRing?.Dispose();
        _blurCoverage?.Dispose();
        _blurRows?.Dispose();
        _blurWeights = _blurRing = _blurCoverage = _blurRows = null;
        _blurWeightCapacity = 0;
        _blurRingCapacity = 0;
        _blurRowCapacity = 0;
    }
    /// <summary>The blur of an area of a frame.</summary>
    /// <param name="Frame">The frame.</param>
    /// <param name="Storage">Its storage, held by the session.</param>
    /// <param name="Bounds">The pixels that can be read.</param>
    /// <param name="Area">The pixels that are blurred.</param>
    /// <param name="Radius">The number of weights on each side of a pixel.</param>
    /// <param name="RingRows">The number of rows of the ring.</param>
    /// <param name="FirstColumn">The pixel of the bounds the first weight of the first pixel of the area applies to.</param>
    /// <param name="ReadColumn">The first pixel of the bounds that is read.</param>
    /// <param name="ReadCount">The number of pixels of a row that are read.</param>
    /// <param name="IsClipped">Whether the pixels are replaced in proportion to the coverage of the clip.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BlurPass(ImageFrame Frame, PixelStorage Storage, Rectangle Bounds, Rectangle Area, int Radius, int RingRows, int FirstColumn, int ReadColumn, int ReadCount, bool IsClipped);
}
