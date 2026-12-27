using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <content>
/// The drawing of a display list in bands of rows. A layer, a filter and a clip with an antialiased edge need a buffer that can be
/// as large as the bitmap, and they nest as deeply as the elements of the document: the memory they need has no bound. When it
/// is more than <see cref="MaxWorkingBytes"/>, the display list is drawn several times, each time on a bitmap of some rows: the
/// buffers are then as small as that bitmap.
/// </content>
internal sealed partial class DisplayListRasterizer
{
    /// <summary>The most bytes of memory that the drawing of a band uses: the bitmap of the band, and the buffers of the drawing.</summary>
    private const long MaxWorkingBytes = 512L * 1024 * 1024;

    /// <summary>The estimated bytes that a band uses at most: the estimate leaves out the smaller buffers.</summary>
    private const long TargetWorkingBytes = MaxWorkingBytes / 2;

    /// <summary>The margin in pixels of the reach of a backdrop filter: the antialiasing of the layer, and the rounding of the radius of a blur.</summary>
    private const double BackdropMargin = 4;

    /// <summary>The most pixels of the layer of a filter for each pixel of the bitmap: the drawing API filters the pixels around the bitmap too.</summary>
    private const double MaxFilterLayerScale = 4;

    /// <summary>The pixels that the layer of a filter can have in addition to <see cref="MaxFilterLayerScale"/>.</summary>
    private const double MinFilterLayerPixels = 1 << 20;

    /// <summary>The most pixels of a layer of a drawing on a bitmap of <paramref name="pixels"/> pixels.</summary>
    internal static double GetMaxLayerPixels(double pixels) => (MaxFilterLayerScale * pixels) + MinFilterLayerPixels;

    /// <summary>Receives the pixels of some rows of the result: <paramref name="count"/> rows of a frame from <paramref name="frameRow"/>, which are the rows from <paramref name="row"/> of the bitmap.</summary>
    public delegate void BandAction<TPixel>(ImageFrame<TPixel> frame, int frameRow, int row, int count)
        where TPixel : unmanaged;

    /// <summary>
    /// Whether the buffers of the drawing of a display list on a frame of a size need less than <see cref="MaxWorkingBytes"/>, by an estimate
    /// that is higher than what they use.
    /// </summary>
    public static bool IsWithinWorkingMemory(DisplayList displayList, int width, int height)
    {
        return GetWorkingBytes(displayList, (double)width * height) <= MaxWorkingBytes;

        static double GetWorkingBytes(DisplayList displayList, double pixels)
        {
            var (layers, masks, filters) = GetBufferDepths(displayList);
            var graphBytes = 0d;
            foreach (var item in displayList.Items)
            {
                if (item is SaveLayerItem layer)
                {
                    AddGraphs(layer.Filters);
                    AddGraphs(layer.BackdropFilters);
                }
            }

            return (pixels * GetBufferBytesPerPixel(bytesPerPixel: 16, layers, masks, filters)) + graphBytes;

            // The result of each primitive of a graph is kept until the last primitive that reads it, in the colors of the primitives
            // (sRGB, linear RGB), as the source graphic, on a layer that can extend beyond the bitmap (see MaxFilterLayerScale)
            void AddGraphs(DisplayFilter[]? filters)
            {
                foreach (var filter in filters ?? [])
                {
                    if (filter is not FilterGraph { Primitives: { Length: > 1 } primitives })
                        continue;

                    var bytes = GetMaxLayerPixels(pixels) * 16 * 2 * (primitives.Length + 1);
                    foreach (var primitive in primitives)
                    {
                        if (primitive is ImagePrimitive image)
                        {
                            bytes += GetWorkingBytes(image.Content, pixels);
                        }
                    }

                    graphBytes = Math.Max(graphBytes, bytes);
                }
            }
        }
    }

    /// <summary>
    /// Draws a display list over the pixels of a bitmap, in one band when the memory allows it (the pixels do not depend on the
    /// number of bands), and gives the rows of the result to <paramref name="write"/>, from the first one to the last one.
    /// </summary>
    /// <param name="backend">The backend.</param>
    /// <param name="source">
    /// The initial pixels of the bitmap, or null for transparent black pixels. The rows that <paramref name="write"/> received are
    /// read again when <see cref="ReadsOtherRows"/> is true for the display list: they must not be changed then.
    /// </param>
    /// <param name="width">The width of the bitmap.</param>
    /// <param name="height">The height of the bitmap.</param>
    /// <param name="displayList">The display list (its coordinates are the pixels of the bitmap).</param>
    /// <param name="colorSpace">The color space of the pixels.</param>
    /// <param name="write">Receives the pixels.</param>
    /// <param name="maxBandHeight">The most rows of a band, or null for the ones that the memory allows (for the tests).</param>
    /// <exception cref="ImageResourceLimitException">The drawing of one row needs more than <see cref="MaxWorkingBytes"/> of memory.</exception>
    public static void RasterizeInBands<TPixel>(ImagingRenderingBackend backend, ImageFrame<TPixel>? source, int width, int height, DisplayList displayList, RenderingColorSpace colorSpace, BandAction<TPixel> write, int? maxBandHeight = null)
        where TPixel : unmanaged
    {
        var bytesPerPixel = Unsafe.SizeOf<TPixel>();
        var bandHeight = (long)width * height * bytesPerPixel <= MaxWorkingBytes ? height : GetRowCount(TargetWorkingBytes, (double)width * bytesPerPixel);
        bandHeight = Math.Min(bandHeight, maxBandHeight ?? height);
        var isEstimated = false;
        List<BackdropRead>? backdrops = null;
        var minRowCount = 0;
        var interruptCheck = RunningScript.InterruptCheck;
        ExceptionDispatchInfo? error = null;
        var failedRowCount = 0;
        var row = 0;
        while (row < height)
        {
            interruptCheck?.Invoke();
            var count = Math.Min(bandHeight, height - row);
            var (top, bottom) = (row, row + count);
            if (count < height)
            {
                if (backdrops is null)
                {
                    backdrops = GetBackdropReads(displayList);
                    minRowCount = GetMinRowCount(displayList, width, height);
                }

                var (sourceTop, sourceBottom) = GetSourceRows(backdrops, row, row + count, height);
                if (error is not null && Math.Max(sourceBottom - sourceTop, minRowCount) >= failedRowCount)
                {
                    // The rows that the backdrop filters read do not get fewer. The precision of a blur is less important than the drawing
                    if (sourceBottom - sourceTop >= failedRowCount)
                    {
                        error.Throw();
                    }

                    minRowCount = 0;
                }

                bottom = Math.Max(sourceBottom, Math.Min(height, sourceTop + minRowCount));
                top = Math.Min(sourceTop, Math.Max(0, bottom - minRowCount));
            }

            try
            {
                using var band = new Image<TPixel>(width, bottom - top, backend.CreateDrawingConfiguration(width, bottom - top, MaxWorkingBytes));
                var frame = band.Frames[0];
                if (source is not null)
                {
                    CopyRows(source, top, frame, 0, bottom - top);
                }

                Rasterize(backend, frame, top == 0 ? displayList : displayList.WithTransform(DisplayMatrix.Translation(0, -top)), colorSpace, wholeBitmap: count < height ? new Rectangle(0, -top, width, height) : null);
                write(frame, row - top, row, count);
                row += count;
                error = null;
            }
            catch (ImageResourceLimitException exception) when (exception.Kind == ImageResourceLimitKind.LiveAllocationBytes && bottom - top > 1)
            {
                error = ExceptionDispatchInfo.Capture(exception);
                failedRowCount = bottom - top;
                bandHeight = Math.Max(1, count / 2);
                if (!isEstimated)
                {
                    isEstimated = true;
                    var (layers, masks, filters) = GetBufferDepths(displayList);
                    bandHeight = Math.Min(bandHeight, GetRowCount(TargetWorkingBytes, width * (bytesPerPixel + GetBufferBytesPerPixel(bytesPerPixel, layers, masks, filters))));
                }
            }
        }

        static int GetRowCount(long bytes, double bytesPerRow) => (int)Math.Clamp(bytes / bytesPerRow, 1, int.MaxValue);
    }

    /// <summary>Whether the rows of the result depend on the initial pixels of other rows: the backdrop filters read the pixels around them.</summary>
    public static bool ReadsOtherRows(DisplayList displayList)
    {
        foreach (var item in displayList.Items)
        {
            if (item is SaveLayerItem { BackdropFilters.Length: > 0 })
                return true;
        }

        return false;
    }

    /// <summary>Copies rows of pixels between two frames of the same width.</summary>
    public static void CopyRows<TPixel>(ImageFrame<TPixel> source, int sourceRow, ImageFrame<TPixel> destination, int destinationRow, int count)
        where TPixel : unmanaged
    {
        // (the rows of a frame cannot be used while the ones of another one are)
        var width = source.Width;
        var rowsPerCopy = Math.Clamp(65536 / width, 1, count);
        var buffer = ArrayPool<TPixel>.Shared.Rent(rowsPerCopy * width);
        try
        {
            for (var i = 0; i < count; i += rowsPerCopy)
            {
                var rows = Math.Min(rowsPerCopy, count - i);
                source.ProcessPixelRows((buffer, start: sourceRow + i, rows), static (accessor, state) =>
                {
                    for (var y = 0; y < state.rows; y++)
                    {
                        accessor.GetRowSpan(state.start + y).CopyTo(state.buffer.AsSpan(y * accessor.Width));
                    }
                });
                destination.ProcessPixelRows((buffer, start: destinationRow + i, rows), static (accessor, state) =>
                {
                    for (var y = 0; y < state.rows; y++)
                    {
                        state.buffer.AsSpan(y * accessor.Width, accessor.Width).CopyTo(accessor.GetRowSpan(state.start + y));
                    }
                });
            }
        }
        finally
        {
            ArrayPool<TPixel>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// The bytes per pixel of the bitmap that the buffers of the drawing use: a layer has its pixels and the ones it is composited with, a
    /// clip has a mask of 4 bytes, and a filter has the images of its steps.
    /// </summary>
    private static double GetBufferBytesPerPixel(int bytesPerPixel, int layers, int masks, bool filters)
        => (bytesPerPixel * ((2d * layers) + (filters ? 4 : 0))) + (4d * masks);

    /// <summary>Returns the largest numbers of nested layers and of nested clips with a mask, and whether a drawing or a layer is filtered.</summary>
    private static (int Layers, int Masks, bool Filters) GetBufferDepths(DisplayList displayList)
    {
        var scopes = new Stack<(int Layers, int Masks)>();
        var (layers, masks) = (0, 0);
        var (maxLayers, maxMasks) = (0, 0);
        var filters = false;
        foreach (var item in displayList.Items)
        {
            switch (item)
            {
                case SaveItem:
                    scopes.Push((layers, masks));
                    break;

                case SaveLayerItem layer:
                    scopes.Push((layers, masks));
                    layers++;
                    filters |= layer.Filters is { Length: > 0 } || layer.BackdropFilters is { Length: > 0 };
                    break;

                case RestoreItem:
                    if (scopes.TryPop(out var scope))
                    {
                        (layers, masks) = scope;
                    }

                    break;

                case ClipRectItem or ClipRoundedRectItem or ClipPathItem:
                    masks++;
                    break;

                default:
                    filters |= GetPaint(item) is { BlurSigma: > 0 };
                    break;
            }

            maxLayers = Math.Max(maxLayers, layers);
            maxMasks = Math.Max(maxMasks, masks);
        }

        return (maxLayers, maxMasks, filters);
    }

    private static DisplayPaint? GetPaint(DisplayItem item) => item switch
    {
        DrawPaintItem draw => draw.Paint,
        DrawRectItem draw => draw.Paint,
        DrawRoundedRectItem draw => draw.Paint,
        DrawRingItem draw => draw.Paint,
        DrawPathItem draw => draw.Paint,
        DrawLineItem draw => draw.Paint,
        DrawGlyphsItem draw => draw.Paint,
        DrawImageItem draw => draw.Paint,
        _ => null,
    };

    /// <summary>
    /// Returns the fewest rows of the bitmap of a band for its filters to have the result they have on the whole bitmap: around the
    /// bitmap, the drawing API filters at most as many pixels as its largest side. A blur that spreads further is cut there.
    /// </summary>
    private static int GetMinRowCount(DisplayList displayList, int width, int height)
    {
        // The transform of the items, null under a 3D transform
        var scopes = new Stack<DisplayMatrix?>();
        DisplayMatrix? matrix = DisplayMatrix.Identity;
        var margin = 0d;
        foreach (var item in displayList.Items)
        {
            switch (item)
            {
                case SaveItem:
                    scopes.Push(matrix);
                    break;

                case SaveLayerItem layer:
                    scopes.Push(matrix);
                    margin = Math.Max(margin, GetMargin(layer.Filters) + GetMargin(layer.BackdropFilters));
                    break;

                case RestoreItem:
                    if (scopes.TryPop(out var previous))
                    {
                        matrix = previous;
                    }

                    break;

                case TransformItem transform:
                    matrix = transform.Matrix.Matrix3d is null ? matrix?.PreConcat(transform.Matrix) : null;
                    break;

                default:
                    if (GetPaint(item) is { BlurSigma: > 0 } paint)
                    {
                        margin = Math.Max(margin, Scale(4 * paint.BlurSigma));
                    }

                    break;
            }
        }

        return margin + BackdropMargin <= width ? 0 : (int)Math.Min(height, Math.Ceiling(margin + BackdropMargin));

        // (an upper bound of the scale)
        double Scale(double length) => length == 0 ? 0 : matrix is { } m ? length * Math.Sqrt((m.A * m.A) + (m.B * m.B) + (m.C * m.C) + (m.D * m.D)) : double.PositiveInfinity;

        double GetMargin(DisplayFilter[]? filters)
        {
            var result = 0d;
            foreach (var filter in filters ?? [])
            {
                result += filter switch
                {
                    BlurFilter blur => 4 * Math.Max(Math.Abs(blur.DeviationX), Math.Abs(blur.DeviationY)),
                    DropShadowFilter shadow => Math.Max(Math.Abs(shadow.Offset.X), Math.Abs(shadow.Offset.Y)) + (4 * Math.Abs(shadow.Deviation)),
                    ColorMatrixFilter or LuminanceToAlphaFilter => 0,
                    _ => double.PositiveInfinity,
                };
            }

            return Scale(result);
        }
    }

    /// <summary>
    /// Returns the rows of the bitmap that must be drawn for the pixels of some rows to be the ones of the whole bitmap. A filter is
    /// applied on a layer that extends beyond the bitmap, but a backdrop filter reads the pixels of the bitmap.
    /// </summary>
    private static (int Top, int Bottom) GetSourceRows(List<BackdropRead> backdrops, int top, int bottom, int height)
    {
        var (first, last) = ((double)top, (double)bottom);

        // The last backdrop filters read what the previous ones drew
        for (var i = backdrops.Count - 1; i >= 0; i--)
        {
            var backdrop = backdrops[i];
            var (start, end) = (Math.Max(first, backdrop.Top), Math.Min(last, backdrop.Bottom));
            if (end > start)
            {
                first = Math.Min(first, start - backdrop.Reach);
                last = Math.Max(last, end + backdrop.Reach);
            }
        }

        return ((int)Math.Max(0, Math.Floor(first)), (int)Math.Min(height, Math.Ceiling(last)));
    }

    /// <summary>Returns the layers with a backdrop filter, in the order they are drawn.</summary>
    private static List<BackdropRead> GetBackdropReads(DisplayList displayList)
    {
        var result = new List<BackdropRead>();
        if (!ReadsOtherRows(displayList))
            return result;

        // The transform of the items, null under a 3D transform, and the reach of the filters of the layers
        var scopes = new Stack<(DisplayMatrix? Matrix, double Reach)>();
        DisplayMatrix? matrix = DisplayMatrix.Identity;
        var reach = 0d;
        foreach (var item in displayList.Items)
        {
            switch (item)
            {
                case SaveItem:
                    scopes.Push((matrix, reach));
                    break;

                case RestoreItem:
                    if (scopes.TryPop(out var scope))
                    {
                        (matrix, reach) = scope;
                    }

                    break;

                case TransformItem transform:
                    matrix = transform.Matrix.Matrix3d is null ? matrix?.PreConcat(transform.Matrix) : null;
                    break;

                case SaveLayerItem layer:
                    scopes.Push((matrix, reach));
                    reach += GetReachInRows(layer.Filters, matrix);
                    if (layer.BackdropFilters is { Length: > 0 } filters)
                    {
                        var backdropReach = reach + GetReachInRows(filters, matrix) + BackdropMargin;
                        var (top, bottom) = GetRows(layer.BackdropClip?.Rect, matrix);
                        result.Add(new BackdropRead(top - reach - BackdropMargin, bottom + reach + BackdropMargin, backdropReach));
                    }

                    break;
            }
        }

        return result;

        static (double Top, double Bottom) GetRows(PhysicalRect? rect, DisplayMatrix? matrix)
        {
            if (rect is not { } r || matrix is not { } m)
                return (double.NegativeInfinity, double.PositiveInfinity);

            var top = Math.Min(m.B * r.Left, m.B * r.Right) + Math.Min(m.D * r.Top, m.D * r.Bottom) + m.F;
            var bottom = Math.Max(m.B * r.Left, m.B * r.Right) + Math.Max(m.D * r.Top, m.D * r.Bottom) + m.F;
            return double.IsFinite(top) && double.IsFinite(bottom) ? (top, bottom) : (double.NegativeInfinity, double.PositiveInfinity);
        }
    }

    /// <summary>Returns the most rows between a pixel of the result of filters and the pixels it depends on, or infinity when it is not known.</summary>
    private static double GetReachInRows(DisplayFilter[]? filters, DisplayMatrix? matrix)
    {
        if (filters is null or [])
            return 0;

        if (matrix is not { } m)
            return double.PositiveInfinity;

        var result = 0d;
        foreach (var filter in filters)
        {
            var (x, y) = filter switch
            {
                BlurFilter blur => (4 * Math.Abs(blur.DeviationX), 4 * Math.Abs(blur.DeviationY)),
                DropShadowFilter shadow => (Math.Abs(shadow.Offset.X) + (4 * Math.Abs(shadow.Deviation)), Math.Abs(shadow.Offset.Y) + (4 * Math.Abs(shadow.Deviation))),
                ColorMatrixFilter or LuminanceToAlphaFilter => (0, 0),
                _ => (double.PositiveInfinity, double.PositiveInfinity),
            };
            if (x > 0)
            {
                result += m.B == 0 ? 0 : Math.Abs(m.B) * x;
            }

            if (y > 0)
            {
                result += m.D == 0 ? 0 : Math.Abs(m.D) * y;
            }
        }

        return double.IsNaN(result) ? double.PositiveInfinity : result;
    }

    /// <summary>The rows of the pixels that a layer with a backdrop filter draws, and the most rows between them and the pixels they depend on.</summary>
    private sealed record BackdropRead(double Top, double Bottom, double Reach);
}
