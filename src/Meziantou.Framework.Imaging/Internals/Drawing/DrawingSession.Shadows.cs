using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>Shadows: the alpha of a layer, blurred, moved and painted with a color under the layer.</content>
/// <remarks>
/// <para>
/// <b>Contract.</b> With <c>A(x, y)</c> the alpha of the pixels of the layer as fractions of one, the blur of the
/// shadow is <c>B(x, y) = sum w(i) w(j) A(x + i, y + j)</c> over the weights of <see cref="GaussianKernel"/>. The
/// drawing is taken to continue beyond the pixels the layer has as its pixels on the edges do: a shape that goes
/// beyond an edge of the canvas keeps its shadow along that edge. The shadow of the pixel <c>(x, y)</c> is that blur
/// at <c>(x - ox, y - oy)</c>, interpolated between the four pixels around that position when the offset is not
/// whole, and rounded to a coverage, <c>floor(65536 S + 1/2)</c>. The color of the shadow is then composited over the
/// pixels with that coverage, as a shape is: its own alpha makes the shadow of an opaque drawing translucent.
/// </para>
/// <para>
/// <b>Method.</b> The blur and the interpolation are one row of weights and one column of weights
/// (<c>k(m) = (1 - f) w(m) + f w(m + 1)</c>, with <c>f</c> the fractional part of the offset), applied to the rows of
/// the layer, then to the columns of the result, in double precision. The intermediate values are kept in single
/// precision. Only the rows and the columns of the layer the two passes reach are read, and a row without any opacity
/// in those columns is not read again: its values would all be zero.
/// </para>
/// <para>
/// <b>Inner shadows.</b> The shadow cast on a drawing by what is around it is computed the same way from
/// <c>1 - A</c> instead of <c>A</c>, what is beyond the layer continuing as on its edges too. Its color is combined
/// with the pixels of the layer itself, with <see cref="Drawing.CompositeMode.SourceAtop"/>: the alpha of the layer
/// does not change, and the shadow only shows where the drawing is. The layer is then drawn as any layer.
/// </para>
/// <para>
/// <b>Workers.</b> A shadow of at least <see cref="MinPixelsForParallelPaint"/> pixels is computed by up to
/// <see cref="ImageConfiguration.MaxDegreeOfParallelism"/> workers (<see cref="EffectWorkers"/>): they blur the rows of the
/// layer along themselves, wait for one another, then compute and paint the rows of the shadow. Every sum is made by one
/// worker, in the order of the weights: the pixels are those of one worker.
/// </para>
/// <para>The working storage is rented before a pixel changes, from the allocation scope of the image, and kept until the session ends.</para>
/// </remarks>
internal sealed partial class DrawingSession
{
    private PooledBuffer? _shadowWeights;
    private long _shadowWeightCapacity;
    private PooledBuffer? _shadowRows;
    private long _shadowRowCapacity;
    private PooledBuffer? _shadowFlags;

    /// <summary>
    /// Paints the shadow of a layer on what is under it, or the shadow of what is around its drawings on the layer
    /// itself. The pixels of the layer are still held by the session.
    /// </summary>
    private void DrawShadow(LayerLevel level, bool isInner)
    {
        var target = isInner ? level.Frames![0] : _frames[0];
        var color = target.ConvertDrawingColor(level.ShadowColor);
        var left = level.VisibleLeft;
        var top = level.VisibleTop;
        var right = level.VisibleRight;
        var bottom = level.VisibleBottom;
        var layerWidth = level.Right - level.Left;
        var layerHeight = level.Bottom - level.Top;
        var radius = GaussianKernel.GetRadius(level.BlurSigma);
        var taps = (2 * radius) + 2;
        var wholeX = Math.Floor(level.ShadowOffsetX);
        var wholeY = Math.Floor(level.ShadowOffsetY);
        if (isInner)
        {
            // The shadow only shows where the drawing is
            left = Math.Max(left, level.DirtyLeft);
            top = Math.Max(top, level.DirtyTop);
            right = Math.Min(right, level.DirtyRight);
            bottom = Math.Min(bottom, level.DirtyBottom);
        }
        else
        {
            // The shadow of a pixel reads the alpha of the layer from radius + 1 - offset before it to radius - offset
            // after it: too far from every pixel that may not be transparent, it reads zeros only and has no coverage.
            // The pixels beyond the layer are read as those on its edges.
            if (level.DirtyRight <= level.DirtyLeft)
                return;

            var (reachLeft, reachRight) = GetReach(level.DirtyLeft, level.DirtyRight, level.Left, level.Right, (long)wholeX + radius + 1, radius - (long)wholeX);
            var (reachTop, reachBottom) = GetReach(level.DirtyTop, level.DirtyBottom, level.Top, level.Bottom, (long)wholeY + radius + 1, radius - (long)wholeY);
            left = (int)Math.Max(left, reachLeft);
            top = (int)Math.Max(top, reachTop);
            right = (int)Math.Min(right, reachRight);
            bottom = (int)Math.Min(bottom, reachBottom);
        }

        var width = right - left;
        var height = bottom - top;
        if (color.Alpha == 0 || width <= 0 || height <= 0)
            return;

        // Every rental comes before the first pixel that changes
        var scope = _image.Owner.Scope;
        var weightCount = (3L * taps) - 1;
        if (weightCount > _shadowWeightCapacity)
        {
            _shadowWeights?.Dispose();
            _shadowWeights = null;
            _shadowWeightCapacity = 0;
            _shadowWeights = ResampleWeights.Rent<double>(scope, weightCount);
            _shadowWeightCapacity = weightCount;
        }

        // The pixel of the layer the first weight of a pixel of the canvas applies to, from the first one of the layer,
        // and the rows and the columns of the layer the two passes read: beyond the layer, those on its edges
        var originX = left - (int)wholeX - radius - 1 - level.Left;
        var originY = top - (int)wholeY - radius - 1 - level.Top;
        var firstColumn = Math.Clamp(originX, 0, layerWidth - 1);
        var columnCount = Math.Clamp(originX + width + taps - 2, 0, layerWidth - 1) - firstColumn + 1;
        var firstRow = Math.Clamp(originY, 0, layerHeight - 1);
        var rowCount = Math.Clamp(originY + height + taps - 2, 0, layerHeight - 1) - firstRow + 1;
        var rowSize = (long)rowCount * width;
        if (rowSize > _shadowRowCapacity)
        {
            _shadowRows?.Dispose();
            _shadowRows = null;
            _shadowRowCapacity = 0;
            _shadowRows = ResampleWeights.Rent<float>(scope, rowSize);
            _shadowRowCapacity = rowSize;
        }

        var workers = GetEffectWorkerCount(width, Math.Max(height, rowCount));
        EnsureEffectScratch(workers, EffectRows.Shadow);
        _shadowFlags ??= ResampleWeights.Rent<byte>(scope, Height);

        // The weights of the blur, then those of the blur moved by the fractional part of the offset, for each axis
        var weights = unsafe(MemoryMarshal.Cast<byte, double>(_shadowWeights!.Span));
        var blur = weights[..(taps - 1)];
        var horizontal = weights.Slice(taps - 1, taps);
        var vertical = weights.Slice((2 * taps) - 1, taps);
        GaussianKernel.Fill(level.BlurSigma, blur);
        Shift(blur, level.ShadowOffsetX - wholeX, horizontal);
        Shift(blur, level.ShadowOffsetY - wholeY, vertical);

        var pass = new ShadowPass(level, color, Rectangle.FromLTRB(left, top, right, bottom), taps, originX, originY, firstColumn, columnCount, firstRow, isInner);
        EffectWorkers.Run(rowCount, width, workers, (Session: this, Pass: pass), static (state, start, end, worker) => state.Session.ReadShadowRows(state.Pass, start, end, worker));
        if (!isInner)
        {
            if (!_thumbnailRemoved)
            {
                // The pixels are about to change: the EXIF thumbnail no longer shows them
                _image.Metadata.RemoveStaleThumbnail();
                _thumbnailRemoved = true;
            }

            MarkDrawn(left, top, right, bottom);
        }

        EffectWorkers.Run(height, width, workers, (Session: this, Pass: pass), static (state, start, end, worker) => state.Session.PaintShadowRows(state.Pass, start, end, worker));
    }

    /// <summary>Reads the alpha of rows of the layer, from the first one the shadow reads, and blurs them along themselves.</summary>
    private void ReadShadowRows(in ShadowPass pass, int first, int end, int worker)
    {
        var width = pass.Area.Width;
        var taps = pass.Taps;
        var level = pass.Level;
        var horizontal = unsafe(MemoryMarshal.Cast<byte, double>(_shadowWeights!.Span)).Slice(taps - 1, taps);
        var rows = unsafe(MemoryMarshal.Cast<byte, float>(_shadowRows!.Span));
        var hasOpacity = _shadowFlags!.Span;
        var alpha = _effectScratch[worker]!.ShadowValues[..pass.ColumnCount];
        var storage = level.Storages![0];
        var isWide = storage.BytesPerPixel == 8;
        for (var row = first; row < end; row++)
        {
            if ((row & 15) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            hasOpacity[row] = ReadAlpha(storage.GetRowSpanCore(level.Top + pass.FirstRow + row), isWide, level.Left + pass.FirstColumn, alpha, pass.IsInner) ? (byte)1 : (byte)0;
            if (hasOpacity[row] == 0)
                continue;

            BlurKernels.BlurValues(alpha, horizontal, pass.OriginX - pass.FirstColumn, rows.Slice(row * width, width));
        }
    }

    /// <summary>Computes the coverages of rows of the shadow, from its top, and paints them.</summary>
    private void PaintShadowRows(in ShadowPass pass, int first, int end, int worker)
    {
        var (left, top, width) = (pass.Area.Left, pass.Area.Top, pass.Area.Width);
        var taps = pass.Taps;
        var level = pass.Level;
        var layerHeight = level.Bottom - level.Top;
        ReadOnlySpan<double> vertical = unsafe(MemoryMarshal.Cast<byte, double>(_shadowWeights!.Span)).Slice((2 * taps) - 1, taps);
        ReadOnlySpan<float> rows = unsafe(MemoryMarshal.Cast<byte, float>(_shadowRows!.Span));
        ReadOnlySpan<byte> hasOpacity = _shadowFlags!.Span;
        var scratch = _effectScratch[worker]!;
        var sums = scratch.ShadowValues.Slice(Width, width);
        var coverage = scratch.ShadowCoverage[..width];

        // The rows a row of the shadow adds, and their weights: added a group at a time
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
                var row = pass.OriginY + y + tap;
                row = (row < 0 ? 0 : row >= layerHeight ? layerHeight - 1 : row) - pass.FirstRow;
                if (hasOpacity[row] == 0)
                    continue;

                offsets[count] = row * width;
                rowWeights[count] = vertical[tap];
                if (++count == offsets.Length)
                {
                    BlurKernels.SumRows(sums, rows, offsets, rowWeights, isFirst: !any);
                    any = true;
                    count = 0;
                }
            }

            if (count != 0)
            {
                BlurKernels.SumRows(sums, rows, offsets[..count], rowWeights[..count], isFirst: !any);
                any = true;
            }

            if (!any)
                continue;

            for (var x = 0; x < width; x++)
            {
                var value = Math.Floor((sums[x] * CoverageRasterizer.FullCoverage) + 0.5);
                coverage[x] = value >= CoverageRasterizer.FullCoverage ? CoverageRasterizer.FullCoverage : value > 0 ? (uint)value : 0;
            }

            if (pass.IsInner)
            {
                // On the drawing itself, where it is: the clip applies when the layer is drawn
                level.Frames![0].CompositePixels(level.Storages![0], top + y, left, coverage, new DrawingSource(pass.Color, CompositeMode.SourceAtop, transfer: _transfer, curves: _curves));
                continue;
            }

            var column = left;
            ReadOnlySpan<uint> run = coverage;
            if (_clipDepth != 0 && !ApplyClip(top + y, ref column, ref run, out _, GetEffectClipRow(worker)))
                continue;

            var paint = new DrawingSource(pass.Color, transfer: _transfer, curves: _curves);
            for (var i = 0; i < _frames.Length; i++)
            {
                _frames[i].CompositePixels(_storages[i], top + y, column, run, paint);
            }
        }
    }

    /// <summary>Gets the weights of a blur read a fraction of a pixel before each pixel: one more weight than the blur has.</summary>
    private static void Shift(ReadOnlySpan<double> blur, double fraction, Span<double> shifted)
    {
        for (var i = 0; i < shifted.Length; i++)
        {
            shifted[i] = ((1 - fraction) * (i > 0 ? blur[i - 1] : 0)) + (fraction * (i < blur.Length ? blur[i] : 0));
        }
    }

    /// <summary>Reads the alpha of pixels of a row of a layer, as fractions of one, or what is missing for them to be opaque.</summary>
    /// <returns><see langword="false"/> when every value is zero.</returns>
    private static bool ReadAlpha(ReadOnlySpan<byte> row, bool isWide, int left, Span<double> alpha, bool isInverted)
    {
        if (isInverted)
        {
            ReadAlpha(row, isWide, left, alpha, isInverted: false);
            var isOpen = false;
            foreach (ref var value in alpha)
            {
                value = 1 - value;
                isOpen |= value != 0;
            }

            return isOpen;
        }

        var any = false;
        if (isWide)
        {
            var pixels = unsafe(MemoryMarshal.Cast<byte, Rgba64>(row)).Slice(left, alpha.Length);
            for (var i = 0; i < alpha.Length; i++)
            {
                var value = pixels[i].A;
                any |= value != 0;
                alpha[i] = value / 65535.0;
            }
        }
        else
        {
            var pixels = unsafe(MemoryMarshal.Cast<byte, Rgba32>(row)).Slice(left, alpha.Length);
            for (var i = 0; i < alpha.Length; i++)
            {
                var value = pixels[i].A;
                any |= value != 0;
                alpha[i] = value / 255.0;
            }
        }

        return any;
    }

    private void DisposeShadows()
    {
        _shadowWeights?.Dispose();
        _shadowRows?.Dispose();
        _shadowFlags?.Dispose();
        _shadowWeights = _shadowRows = _shadowFlags = null;
        _shadowWeightCapacity = 0;
        _shadowRowCapacity = 0;
    }
    /// <summary>The shadow of a layer.</summary>
    /// <param name="Level">The layer.</param>
    /// <param name="Color">The color of the shadow.</param>
    /// <param name="Area">The pixels of the canvas the shadow is computed on.</param>
    /// <param name="Taps">The number of weights of each axis.</param>
    /// <param name="OriginX">The column of the layer the first weight of the first pixel applies to.</param>
    /// <param name="OriginY">The row of the layer the first weight of the first pixel applies to.</param>
    /// <param name="FirstColumn">The first column of the layer that is read.</param>
    /// <param name="ColumnCount">The number of columns of the layer that are read.</param>
    /// <param name="FirstRow">The first row of the layer that is read.</param>
    /// <param name="IsInner">Whether the shadow is painted on the layer itself.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ShadowPass(LayerLevel Level, DrawingColor Color, Rectangle Area, int Taps, int OriginX, int OriginY, int FirstColumn, int ColumnCount, int FirstRow, bool IsInner);
}
