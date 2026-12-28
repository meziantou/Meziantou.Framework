using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Colors;

namespace Meziantou.Framework.Pdf.Rendering.Graphics;

internal sealed partial class ContentRenderer
{
    // The clipping paths applied one inside the other: beyond, they are intersected into one path
    private const int MaxClipDepth = 16;

    // The side of the image of a step of a tiling pattern, and of the image of the part of the pattern the device shows
    private const int MaxTileSide = 2048;
    private const int MaxVisibleTileSide = 32768;

    // The copies of the cell of a tiling pattern painted on its tile, on each axis
    private const int MaxTileCopies = 16;

    /// <summary>Gets or initializes the color every painting operator uses, instead of the colors of the content: the stencil of an uncolored pattern or of a <c>d1</c> glyph.</summary>
    public RgbColor? ForcedColor { get; set; }

    /// <summary>
    /// Gets the colorant whose plate is rendered, or <see langword="null"/> for the colors of the page: each painting
    /// operation paints the tint of the colorant in gray (black for full ink), or leaves the plate unchanged when its color
    /// does not paint the colorant and overprints (8.6.7).
    /// </summary>
    public string? Plate { get; init; }

    /// <summary>Gets or initializes the color of the glyph of a Type 3 font that turns out to be a stencil (<c>d1</c>).</summary>
    public RgbColor? StencilColor { get; init; }

    /// <summary>Gets or initializes a value indicating whether the glyph of a Type 3 font paints nothing when it turns out to be a stencil: its color leaves the plate unchanged.</summary>
    public bool IsStencilUnpainted { get; init; }

    /// <summary>Gets or sets a value indicating whether the painting operators that use a color paint nothing, those of a stencil whose color leaves the plate unchanged.</summary>
    public bool PaintsNothing { get; set; }

    /// <summary>Gets or initializes the matrix from the default coordinate space of the content (the page, or the form that paints a pattern) to device space: the space of the patterns.</summary>
    public PdfMatrix BaseMatrix { get; init; }

    /// <summary>Gets or initializes the size of the device, in pixels.</summary>
    public (int Width, int Height) DeviceSize { get; init; }

    /// <summary>Paints with the fill or stroke color: the brush is made from the color or the pattern, then the drawing is clipped, masked and blended.</summary>
    /// <param name="canvas">The canvas.</param>
    /// <param name="stroke">Whether the stroke color is used.</param>
    /// <param name="draw">The callback that draws with the brush.</param>
    /// <param name="deviceBounds">The bounds of what is painted, in device space.</param>
    /// <param name="margin">The pixels around <paramref name="deviceBounds"/> the drawing can change: the half width of a line.</param>
    private void Paint(DrawingCanvas canvas, bool stroke, Action<DrawingCanvas, Brush> draw, RectangleD deviceBounds, double margin = 0)
        => Paint(canvas, stroke, draw, static (target, brush, draw) => draw(target, brush), deviceBounds, margin);

    /// <summary>Paints with the fill or stroke color, passing a state to the callback that draws.</summary>
    /// <remarks>
    /// A page of text paints thousands of glyphs: the callbacks of the common path are static lambdas that receive what
    /// they need, so that a painting allocates its brush only. The closures are made where a layer needs one (knockout
    /// groups, halftones, transfer functions, soft masks and clipping paths).
    /// </remarks>
    private void Paint<TState>(DrawingCanvas canvas, bool stroke, TState state, Action<DrawingCanvas, Brush, TState> draw, RectangleD deviceBounds, double margin = 0)
    {
        if (ToPixelBounds(deviceBounds, margin + 1) is not { } bounds)
            return;

        // A shading pattern puts its graphics state into effect while it is painted (8.7.4.4)
        if (GetShadingPatternGraphicsState(stroke) is { } patternState)
        {
            var saved = _state;
            _state = _state.Clone();
            try
            {
                SetGraphicsState(patternState, resources: null);
                PaintWithBrush(canvas, stroke, state, draw, deviceBounds, margin, bounds);
            }
            finally
            {
                _state = saved;
            }

            return;
        }

        PaintWithBrush(canvas, stroke, state, draw, deviceBounds, margin, bounds);
    }

    /// <summary>Gets the graphics state (<c>/ExtGState</c>) of the shading pattern the fill or stroke color is, if it is one and has one.</summary>
    private PdfDictionary? GetShadingPatternGraphicsState(bool stroke)
    {
        if (ForcedColor is not null || (stroke ? _state.StrokeColorSpace : _state.FillColorSpace) is not RenderColorSpace.PatternSpace)
            return null;

        return (stroke ? _state.StrokePattern : _state.FillPattern) is PdfDictionary pattern && pattern.GetInteger(PdfName.Create("PatternType"), 0) == 2
            ? pattern.Get<PdfDictionary>(PdfNames.ExtGState)
            : null;
    }

    private void PaintWithBrush<TState>(DrawingCanvas canvas, bool stroke, TState state, Action<DrawingCanvas, Brush, TState> draw, RectangleD deviceBounds, double margin, Rectangle bounds)
    {
        // In a knockout group, the painting is an element of the group, of the pixels it can change
        if (IsKnockoutContext && _element is null)
        {
            ChargePixels(bounds, KnockoutWeight + (_state.SoftMask is not null ? MaskWeight : 0));
            PaintKnockoutElement(canvas, stroke, state, draw, deviceBounds, margin, bounds);
            return;
        }

        var mark = _brushImages.Count;
        try
        {
            // The image of a pattern covers the line too, not only the path that it follows
            var brush = CreateBrush(stroke, margin > 0 ? deviceBounds.Inflate(margin) : deviceBounds);
            if (brush is null)
                return;

            ChargePixels(bounds, GetPaintWeight(stroke));
            PaintWithState(canvas, (Brush: brush, State: state, Draw: draw), static (target, paint) => paint.Draw(target, paint.Brush, paint.State), bounds, GetHalftone(stroke ? _state.StrokeAlpha : _state.FillAlpha));
        }
        finally
        {
            ReleaseBrushImages(mark);
        }
    }

    private void PaintKnockoutElement<TState>(DrawingCanvas canvas, bool stroke, TState state, Action<DrawingCanvas, Brush, TState> draw, RectangleD deviceBounds, double margin, Rectangle bounds)
        => canvas.Clip(bounds, target => PaintElement(target, stroke ? _state.StrokeAlpha : _state.FillAlpha, element => Paint(element, stroke, state, draw, deviceBounds, margin)));

    /// <summary>Releases the images of the brushes created since a mark: a shading pattern does not keep its image for the rest of the page.</summary>
    private void ReleaseBrushImages(int mark)
    {
        for (var i = _brushImages.Count - 1; i >= mark; i--)
        {
            _brushImages[i].Dispose();
            _brushImages.RemoveAt(i);
        }
    }

    /// <summary>Gets the pixels of the device a rectangle covers, with a margin around it; <see langword="null"/> when none is on the device.</summary>
    private Rectangle? ToPixelBounds(RectangleD bounds, double margin)
    {
        var left = Math.Max(0, Math.Floor(bounds.X - margin));
        var top = Math.Max(0, Math.Floor(bounds.Y - margin));
        var right = Math.Min(DeviceSize.Width, Math.Ceiling(bounds.X + bounds.Width + margin));
        var bottom = Math.Min(DeviceSize.Height, Math.Ceiling(bounds.Y + bounds.Height + margin));
        if (!(right > left && bottom > top))
            return null;

        return new Rectangle((int)left, (int)top, (int)(right - left), (int)(bottom - top));
    }

    /// <summary>Draws through the clipping path and the soft mask of the graphics state.</summary>
    /// <param name="canvas">The canvas.</param>
    /// <param name="draw">The callback that draws.</param>
    /// <param name="bounds">
    /// The pixels the drawing can change, when they are known: the layers of the clip and of the masks are limited to
    /// them, which matters for the many small images of a page of scanned glyphs.
    /// </param>
    /// <param name="halftone">The halftone of the drawing, which includes the transfer functions; <see langword="null"/> for none.</param>
    private void PaintWithState(DrawingCanvas canvas, Action<DrawingCanvas> draw, Rectangle? bounds = null, RenderHalftone? halftone = null)
        => PaintWithState(canvas, draw, static (target, draw) => draw(target), bounds, halftone);

    /// <summary>Draws through the clipping path and the soft mask of the graphics state, passing a state to the callback that draws.</summary>
    private void PaintWithState<TState>(DrawingCanvas canvas, TState state, Action<DrawingCanvas, TState> draw, Rectangle? bounds, RenderHalftone? halftone)
    {
        if (bounds is { } area)
        {
            canvas.Clip(area, (Renderer: this, State: state, Draw: draw, Halftone: halftone), static (target, paint) => paint.Renderer.PaintWithState(target, paint.State, paint.Draw, bounds: null, paint.Halftone));
            return;
        }

        // Without a layer, the drawing is made on the canvas, through a clipping path when there is one
        if (halftone is null && _state.Transfer is null && !HasSoftMaskLayer())
        {
            switch (_state.Clip)
            {
                case null:
                    draw(canvas, state);
                    return;

                case { Previous: null } clip:
                    canvas.Clip(clip.Path, (State: state, Draw: draw), static (inner, paint) => paint.Draw(inner, paint.State), clip.FillRule);
                    return;
            }
        }

        PaintWithLayers(canvas, Bind(state, draw), halftone);
    }

    /// <summary>Gets a value indicating whether <see cref="PaintWithLayers"/> draws through the soft mask of the graphics state.</summary>
    private bool HasSoftMaskLayer() => _state.SoftMask is not null && _depth < MaxDepth && (_element is null || _state.AlphaIsShape);

    private static Action<DrawingCanvas> Bind<TState>(TState state, Action<DrawingCanvas, TState> draw) => target => draw(target, state);

    /// <summary>Draws through the halftone or the transfer functions, the soft mask and the clipping path of the graphics state.</summary>
    private void PaintWithLayers(DrawingCanvas canvas, Action<DrawingCanvas> draw, RenderHalftone? halftone)
    {
        var softMask = _state.SoftMask;
        var masked = draw;
        if (halftone is not null)
        {
            var filter = CreateHalftoneFilter(halftone);
            masked = target => target.Filter(filter, filtered => draw(filtered));
        }
        else if (_state.Transfer is { } transfer)
        {
            var filter = new FilterGraph(transfer);
            masked = target => target.Filter(filter, filtered => draw(filtered));
        }

        // The soft mask of an element of a knockout group is the opacity of the element, unless it is shape
        var transferred = masked;
        if (softMask is { } mask && _depth < MaxDepth && (_element is null || _state.AlphaIsShape))
        {
            if (_state.BlendMode == BlendMode.Normal)
            {
                masked = target => target.Mask(maskCanvas => DrawSoftMask(maskCanvas, mask), content => transferred(content), mask.Mode);
            }
            else
            {
                // The drawing blends with what is under it, then the mask is applied: a non-isolated group of the drawing,
                // whose mask multiplies its alpha (11.6.4.3), mixes with the backdrop where a mask layer would not
                masked = target => target.Group(new GroupOptions { IsIsolated = false, MaskMode = mask.Mode }, content => transferred(content), maskCanvas => RenderSoftMask(maskCanvas, mask));
            }
        }

        ApplyClip(canvas, _state.Clip, masked);
    }

    private static void ApplyClip(DrawingCanvas canvas, ClipPath? clip, Action<DrawingCanvas> draw)
    {
        if (clip is null)
        {
            draw(canvas);
            return;
        }

        ApplyClipPath(canvas, clip, draw);
    }

    // Apart from ApplyClip, whose path without a clip then allocates no closure
    private static void ApplyClipPath(DrawingCanvas canvas, ClipPath clip, Action<DrawingCanvas> draw)
        => ApplyClip(canvas, clip.Previous, outer => outer.Clip(clip.Path, inner => draw(inner), clip.FillRule));

    /// <summary>Creates the brush of the fill or stroke color; <see langword="null"/> when nothing is painted.</summary>
    private Brush? CreateBrush(bool stroke, RectangleD? deviceBounds)
    {
        var alpha = ElementAlpha(stroke ? _state.StrokeAlpha : _state.FillAlpha);
        var blend = _state.BlendMode;
        if (PaintsNothing)
            return null;

        if (ForcedColor is { } forced)
            return new SolidBrush(ToRgba64(forced)) { Opacity = alpha, BlendMode = blend };

        var space = stroke ? _state.StrokeColorSpace : _state.FillColorSpace;
        if (space.PaintsNothing)
            return null;

        if (space is RenderColorSpace.PatternSpace patternSpace)
        {
            var pattern = stroke ? _state.StrokePattern : _state.FillPattern;
            var components = stroke ? _state.StrokeColor : _state.FillColor;
            if (pattern is null)
                return null;

            return CreatePatternBrush(pattern, patternSpace, components, stroke, deviceBounds, alpha, blend);
        }

        if (!TryGetColor(space, stroke ? _state.StrokeColor : _state.FillColor, stroke, out var color))
            return null;

        return new SolidBrush(ToRgba64(color)) { Opacity = alpha, BlendMode = blend };
    }

    /// <summary>Gets the color a painting operation paints: the color, or the tint of the plate rendered; <see langword="false"/> when the operation leaves the plate unchanged.</summary>
    private bool TryGetColor(RenderColorSpace space, ReadOnlySpan<double> components, bool stroke, out RgbColor color)
    {
        if (Plate is not { } plate)
        {
            color = space.ToRgb(components);
            return true;
        }

        var overprint = stroke ? _state.StrokeOverprint : _state.FillOverprint;
        if (space.TryGetTint(components, plate, overprint && _state.OverprintMode == 1, out var tint))
        {
            color = new RgbColor(1 - tint, 1 - tint, 1 - tint);
            return true;
        }

        // The color does not paint the colorant: overprinting leaves the plate as it is, else the plate is erased
        color = new RgbColor(1, 1, 1);
        return !overprint;
    }

    /// <summary>
    /// Converts the pixels of an image or a shading to the plate rendered: their colors separated into the process
    /// colorants (a spot colorant is erased, or left unchanged when the operation overprints), their alpha kept. Returns
    /// the image itself when no plate is rendered, and <see langword="null"/> when the plate is left unchanged.
    /// </summary>
    private Image<Rgba32>? ToPlate(Image<Rgba32> image, bool stroke, out bool isCopy)
    {
        isCopy = false;
        if (Plate is not { } plate)
            return image;

        var isProcess = Array.IndexOf(RenderColorSpace.ProcessColorants, plate) >= 0;
        if (!isProcess && (stroke ? _state.StrokeOverprint : _state.FillOverprint))
            return null;

        var copy = image.Clone();
        isCopy = true;
        copy.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (ref var pixel in rows.GetRowSpan(y))
                {
                    var tint = 0.0;
                    if (isProcess)
                    {
                        RenderColorSpace.TryGetProcessTint(new RgbColor(pixel.R / 255.0, pixel.G / 255.0, pixel.B / 255.0), plate, out tint);
                    }

                    var gray = RenderColorSpace.ToByte(1 - tint);
                    pixel = new Rgba32(gray, gray, gray, pixel.A);
                }
            }
        });
        return copy;
    }

    internal static Rgba64 ToRgba64(RgbColor color) => new(ToUInt16(color.R), ToUInt16(color.G), ToUInt16(color.B));

    private static ushort ToUInt16(double value) => (ushort)Math.Clamp((int)Math.Round(value * 65535, MidpointRounding.AwayFromZero), 0, 65535);

    /// <summary>Creates the brush of a pattern (8.7): an image of the shading over the area painted, or an image of the cell repeated over the plane.</summary>
    private ImageBrush? CreatePatternBrush(PdfObject pattern, RenderColorSpace.PatternSpace space, double[] components, bool stroke, RectangleD? deviceBounds, double alpha, BlendMode blend)
    {
        var dictionary = pattern is PdfStream stream ? stream.Dictionary : pattern as PdfDictionary;
        if (dictionary is null)
            return null;

        var matrix = ReadMatrix(dictionary.Get<PdfArray>(PdfNames.Matrix)) * BaseMatrix;
        switch (dictionary.GetInteger(PdfName.Create("PatternType"), 0))
        {
            case 2:
                {
                    // A shading pattern: the shading in pattern space, rendered over the area painted
                    var area = ClampToDevice(deviceBounds ?? new RectangleD(0, 0, DeviceSize.Width, DeviceSize.Height));
                    if (area.Width <= 0 || area.Height <= 0 || dictionary.GetResolved(PdfNames.Shading) is not { } shading)
                        return null;

                    var rasterized = Shadings.ShadingRasterizer.Rasterize(shading, matrix, area, _cache, includeBackground: true);
                    if (rasterized is null)
                        return null;

                    var image = ToPlate(rasterized, stroke, out var isCopy);
                    if (isCopy || image is null)
                    {
                        rasterized.Dispose();
                    }

                    if (image is null)
                        return null;

                    _brushImages.Add(image);
                    return new ImageBrush(image.Frames[0]) { Transform = AffineTransform.CreateTranslation(Math.Floor(area.X), Math.Floor(area.Y)), WrapMode = ImageWrapMode.Transparent, Opacity = alpha, BlendMode = blend };
                }

            case 1 when pattern is PdfStream cell:
                {
                    RgbColor? color = null;
                    if (dictionary.GetInteger(PdfName.Create("PaintType"), 1) == 2)
                    {
                        // An uncolored pattern: a stencil painted with the color of the underlying color space
                        if (space.Underlying is null)
                            return null;

                        if (!TryGetColor(space.Underlying, components, stroke, out var underlying))
                            return null;

                        color = underlying;
                    }

                    return CreateTilingBrush(cell, matrix, color, alpha, blend);
                }

            default:
                return null;
        }
    }

    /// <summary>
    /// Renders the cell of a tiling pattern (8.7.3) to an image at the resolution of the device, which the brush maps to
    /// device space through the pattern matrix. On each axis, the image is one step, which the brush repeats, or the part
    /// of the pattern the device shows when a step is too large for an image. The objects painted with the same pattern
    /// share the image.
    /// </summary>
    private ImageBrush? CreateTilingBrush(PdfStream cell, PdfMatrix patternMatrix, RgbColor? color, double alpha, BlendMode blend)
    {
        var dictionary = cell.Dictionary;
        var xStep = dictionary.GetNumber(PdfName.Create("XStep"), 0);
        var yStep = dictionary.GetNumber(PdfName.Create("YStep"), 0);
        if (!PdfRectangle.TryRead(dictionary.Get<PdfArray>(PdfNames.BBox), out var bbox) || !double.IsFinite(xStep) || !double.IsFinite(yStep) || xStep == 0 || yStep == 0 || _depth >= MaxDepth)
            return null;

        // The size of the steps in device pixels
        var (ax, ay) = patternMatrix.TransformVector(xStep, 0);
        var (bx, by) = patternMatrix.TransformVector(0, yStep);
        var (x, y) = GetTileAxes(patternMatrix, bbox, xStep, yStep, Math.Sqrt((ax * ax) + (ay * ay)), Math.Sqrt((bx * bx) + (by * by)));
        if (x.Size == 0 || y.Size == 0)
            return null;

        // Pattern space to the pixels of the tile
        var toTile = PdfMatrix.CreateTranslation(-x.Origin, -y.Origin) * PdfMatrix.CreateScale(x.Scale, y.Scale);
        var lease = _cache.RentTile(new RenderCache.TileKey(cell, toTile, x.Size, y.Size, color, Plate, _depth), () => RenderTile(cell, bbox, x, y, toTile, color));
        _brushImages.Add(lease);

        // The pixels of the tile to device space
        if (!TryGetDeviceTransform(PdfMatrix.CreateScale(1 / x.Scale, 1 / y.Scale) * PdfMatrix.CreateTranslation(x.Origin, y.Origin) * patternMatrix, out var transform))
            return null;

        return new ImageBrush(lease.Value!.Frames[0]) { Transform = transform, WrapModeX = x.WrapMode, WrapModeY = y.WrapMode, Opacity = alpha, BlendMode = blend };
    }

    private Image<Rgba32> RenderTile(PdfStream cell, PdfRectangle bbox, TileAxis x, TileAxis y, PdfMatrix toTile, RgbColor? color)
    {
        _cache.Charge(((long)x.Size * y.Size / 256) + 1);
        var tile = new Image<Rgba32>(x.Size, y.Size, _cache.Options.Configuration);
        try
        {
            // The cell is painted at each step whose copy of the bounding box overlaps the tile, so that a cell larger than
            // the step wraps around; the copies are bounded, the nearest ones first
            var (iMin, iMax) = GetOverlappingSteps(bbox.Left, bbox.Right, x);
            var (jMin, jMax) = GetOverlappingSteps(bbox.Bottom, bbox.Top, y);
            var resources = cell.Dictionary.Get<PdfDictionary>(PdfNames.Resources);
            tile.Draw(canvas =>
            {
                for (var i = iMin; i <= iMax; i++)
                {
                    for (var j = jMin; j <= jMax; j++)
                    {
                        var offset = PdfMatrix.CreateTranslation(i * x.Step, j * y.Step) * toTile;
                        RenderForm(canvas, cell, resources, offset, bbox, color, offset, (x.Size, y.Size), applyFormMatrix: false, Plate);
                    }
                }
            });
            return tile;
        }
        catch
        {
            tile.Dispose();
            throw;
        }
    }

    /// <summary>One axis of the image of a tiling pattern.</summary>
    /// <param name="Origin">The position of the image in pattern space.</param>
    /// <param name="Length">The length of the image in pattern space.</param>
    /// <param name="Scale">The number of pixels of the image for a unit of pattern space.</param>
    /// <param name="Size">The size of the image, in pixels; 0 when the device shows no copy of the cell.</param>
    /// <param name="Step">The step of the pattern, which is positive: a negative step gives the same copies.</param>
    /// <param name="WrapMode">Whether the image is repeated.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TileAxis(double Origin, double Length, double Scale, int Size, double Step, ImageWrapMode WrapMode);

    /// <summary>Gets the part of a pattern its image has: one step, or what the device shows on an axis whose step is larger than <see cref="MaxTileSide"/>.</summary>
    private (TileAxis X, TileAxis Y) GetTileAxes(PdfMatrix patternMatrix, PdfRectangle bbox, double xStep, double yStep, double xPixels, double yPixels)
    {
        var x = CreateStepAxis(xStep, xPixels);
        var y = CreateStepAxis(yStep, yPixels);
        if ((xPixels <= MaxTileSide && yPixels <= MaxTileSide) || !double.IsFinite(xPixels) || !double.IsFinite(yPixels) || !patternMatrix.TryInvert(out var inverse))
            return (x, y);

        // The box of the device in pattern space
        var corners = new[] { inverse.Transform(0, 0), inverse.Transform(DeviceSize.Width, 0), inverse.Transform(0, DeviceSize.Height), inverse.Transform(DeviceSize.Width, DeviceSize.Height) };
        var visibleX = xPixels > MaxTileSide ? CreateVisibleAxis(corners.Min(corner => corner.X), corners.Max(corner => corner.X), bbox.Left, bbox.Right, Math.Abs(xStep), xPixels) : x;
        var visibleY = yPixels > MaxTileSide ? CreateVisibleAxis(corners.Min(corner => corner.Y), corners.Max(corner => corner.Y), bbox.Bottom, bbox.Top, Math.Abs(yStep), yPixels) : y;

        // The axes of a pattern can be nearly parallel: the box is then much larger than the device, and the image of one step
        // is used, as large as it can be
        return visibleX is { } newX && visibleY is { } newY && (long)newX.Size * newY.Size <= ((long)DeviceSize.Width * DeviceSize.Height * 4) + (MaxTileSide * MaxTileSide) ? (newX, newY) : (x, y);
    }

    /// <summary>Gets the axis of an image of one step, from the origin of the cell; its size is a whole number of pixels, at most <see cref="MaxTileSide"/>.</summary>
    private static TileAxis CreateStepAxis(double step, double pixels)
    {
        var size = (int)Math.Clamp(Math.Ceiling(pixels), 1, MaxTileSide);
        var length = Math.Abs(step);
        return new TileAxis(step > 0 ? 0 : step, length, size / length, size, length, ImageWrapMode.Repeat);
    }

    /// <summary>
    /// Gets the axis of an image of the part of the pattern the device shows, at the scale of the device. Its pixels are
    /// the ones of the device when the axes of the pattern are those of the device. Returns <see langword="null"/> when
    /// the part is too large.
    /// </summary>
    /// <param name="start">The start of the device, in pattern space.</param>
    /// <param name="end">The end of the device, in pattern space.</param>
    /// <param name="low">The start of the bounding box of the cell.</param>
    /// <param name="high">The end of the bounding box of the cell.</param>
    /// <param name="step">The step of the pattern.</param>
    /// <param name="pixels">The step, in pixels of the device.</param>
    private static TileAxis? CreateVisibleAxis(double start, double end, double low, double high, double step, double pixels)
    {
        // With a pixel around the device, for the interpolation of a pattern that is not aligned with it
        var scale = pixels / step;
        var length = Math.Ceiling((end - start) * scale) + 2;
        start -= 1 / scale;
        if (!(length <= MaxVisibleTileSide) || !(Math.Abs(start) * scale <= MaxCoordinate))
            return null;

        // The pixels of the copies of the cell, from the first one the device shows to the last one. An empty box does not
        // clip the cell (ClipToRectangle)
        var from = 0.0;
        var to = length;
        if (high > low)
        {
            var first = Math.Ceiling((start - high) / step);
            var last = Math.Floor((start + (length / scale) - low) / step);
            from = Math.Max(from, Math.Floor((low + (first * step) - start) * scale));
            to = Math.Min(to, Math.Ceiling((high + (last * step) - start) * scale));
        }

        var size = to > from ? (int)(to - from) : 0;
        return new TileAxis(start + (from / scale), size / scale, scale, size, step, ImageWrapMode.Transparent);
    }

    /// <summary>
    /// Gets the steps i whose copy of the interval [<paramref name="low"/>, <paramref name="high"/>] moved by i steps
    /// overlaps the tile; at most <see cref="MaxTileCopies"/> steps on each axis, around the step 0.
    /// </summary>
    private static (int Min, int Max) GetOverlappingSteps(double low, double high, TileAxis axis)
    {
        var step = axis.Step;
        var min = Math.Floor((axis.Origin - high) / step);
        var max = Math.Ceiling((axis.Origin + axis.Length - low) / step);
        if (high > low)
        {
            // The first and the last ones only touch the tile, or are outside. An empty box does not clip the cell
            // (ClipToRectangle), which can paint out of it
            min++;
            max--;
        }

        if (!double.IsFinite(min) || !double.IsFinite(max) || max < min)
            return (-1, 1);

        if (max - min >= MaxTileCopies)
        {
            // A cell many steps wide: the copies around the cell at its own position
            var center = Math.Clamp(0, min, max);
            min = Math.Max(min, center - (MaxTileCopies / 2));
            max = Math.Min(max, min + MaxTileCopies - 1);
        }

        return ((int)min, (int)max);
    }

    /// <summary>
    /// Draws a soft mask on the layer of a mask: the mask rendered for this drawing, or the image of the mask the page
    /// rendered once for the drawings it masks, the glyphs of a text for instance. The image is the mask rendered on a
    /// transparent image of the device, which is what the layer is: the pixels are the same.
    /// </summary>
    private void DrawSoftMask(DrawingCanvas canvas, SoftMask mask)
    {
        if (mask.Group is not { } group)
            return;

        var key = new RenderCache.SoftMaskKey(mask.Dictionary, mask.Matrix, GetFormResources(group, mask.ContentResources), DeviceSize.Width, DeviceSize.Height, _depth);
        if (_cache.GetSoftMaskImage(key, image => RenderSoftMask(image, mask)) is { } cached)
        {
            canvas.DrawImage(cached.Frames[0], new PointD(0, 0));
            return;
        }

        RenderSoftMask(canvas, mask);
    }

    /// <summary>
    /// Renders the group of a soft mask on the canvas of the mask: over its backdrop color for a luminosity mask, then
    /// through its transfer function (11.6.5.2).
    /// </summary>
    private void RenderSoftMask(DrawingCanvas canvas, SoftMask mask)
    {
        if (mask.Group is not { } group)
            return;

        var transfer = mask.Dictionary.GetResolved(PdfName.Create("TR")) is { } transferObject and not PdfName ? TryCreateTransfer(transferObject) : null;
        if (transfer is not null)
        {
            // The luminosity of a gray group is its gray: the table is applied to the color components, or to the alpha
            var primitive = mask.IsLuminosity
                ? new ComponentTransferPrimitive { Red = transfer, Green = transfer, Blue = transfer, ColorSpace = FilterColorSpace.Srgb }
                : new ComponentTransferPrimitive { Alpha = transfer };
            canvas.Filter(new FilterGraph(primitive), filtered => RenderSoftMaskGroup(filtered, mask, group));
            return;
        }

        RenderSoftMaskGroup(canvas, mask, group);
    }

    /// <summary>
    /// Reads the transfer functions of a graphics state (10.5): one function for every component, or one per component of
    /// the device (red, green, blue, then gray); <see langword="null"/> for the identity. They map the values of the
    /// components, not the light they stand for.
    /// </summary>
    private ComponentTransferPrimitive? ReadTransfer(PdfObject value)
    {
        switch (value)
        {
            case PdfArray { Count: >= 3 } array:
                {
                    var red = ReadComponentTransfer(array.GetResolved(0));
                    var green = ReadComponentTransfer(array.GetResolved(1));
                    var blue = ReadComponentTransfer(array.GetResolved(2));
                    return red is null && green is null && blue is null ? null : new ComponentTransferPrimitive { Red = red ?? TransferFunction.Identity, Green = green ?? TransferFunction.Identity, Blue = blue ?? TransferFunction.Identity, ColorSpace = FilterColorSpace.Srgb };
                }

            case PdfArray:
                return null;
            default:
                {
                    var transfer = ReadComponentTransfer(value);
                    return transfer is null ? null : new ComponentTransferPrimitive { Red = transfer, Green = transfer, Blue = transfer, ColorSpace = FilterColorSpace.Srgb };
                }
        }
    }

    private TransferFunction? ReadComponentTransfer(PdfObject? value) => value is null or PdfName ? null : TryCreateTransfer(value);

    /// <summary>Samples a transfer function of one input and one output into a table; <see langword="null"/> when it cannot be read.</summary>
    private TransferFunction? TryCreateTransfer(PdfObject value)
    {
        try
        {
            var function = _cache.GetFunction(value);
            var table = new double[256];
            Span<double> output = stackalloc double[Math.Max(1, function.OutputCount)];
            for (var i = 0; i < table.Length; i++)
            {
                Span<double> input = [i / 255.0];
                function.Evaluate(input, output);
                table[i] = Math.Clamp(double.IsFinite(output[0]) ? output[0] : 0, 0, 1);
            }

            return TransferFunction.CreateTable(table);
        }
        catch (Exception ex) when (RenderCache.IsContentError(ex))
        {
            return null;
        }
    }

    private void RenderSoftMaskGroup(DrawingCanvas canvas, SoftMask mask, PdfStream group)
    {
        var matrix = mask.Matrix;
        var resources = GetFormResources(group, mask.ContentResources);
        if (mask.IsLuminosity)
        {
            // The backdrop, in the color space of the group; black by default
            var backdrop = new RgbColor(0, 0, 0);
            if (mask.Dictionary.Get<PdfArray>(PdfName.Create("BC")) is { } components && group.Dictionary.Get<PdfDictionary>(PdfNames.Group)?.GetResolved(PdfNames.CS) is { } colorSpace)
            {
                try
                {
                    var space = RenderColorSpace.Read(colorSpace, resources, _cache);
                    backdrop = space.ToRgb([.. components.Select(item => PdfReference.ResolveIfReference(item) is PdfNumber n ? n.DoubleValue : 0)]);
                }
                catch (Exception ex) when (RenderCache.IsContentError(ex))
                {
                }
            }

            canvas.Clear(ToRgba64(backdrop));
        }

        var formMatrix = ReadMatrix(group.Dictionary.Get<PdfArray>(PdfNames.Matrix));
        PdfRectangle.TryRead(group.Dictionary.Get<PdfArray>(PdfNames.BBox), out var bbox);

        // The group of the mask composites with the backdrop of the mask: an isolated group starts transparent, and a
        // knockout group knocks out its elements (11.4.8)
        var attributes = group.Dictionary.Get<PdfDictionary>(PdfNames.Group);
        var isIsolated = attributes?.Get<PdfBoolean>(PdfNames.I)?.Value is true;
        var isKnockout = attributes?.Get<PdfBoolean>(PdfNames.K)?.Value is true;
        if (isKnockout || (isIsolated && _cache.UsesBlendModes(resources)))
        {
            canvas.Group(new GroupOptions { IsIsolated = isIsolated, IsKnockout = isKnockout }, content => RenderForm(content, group, resources, matrix, bbox, forcedColor: null, formMatrix * matrix, DeviceSize, applyFormMatrix: true, plate: null, isKnockout));
            return;
        }

        // A soft mask is a mask, not colors of the page: it is rendered in color even for a plate
        RenderForm(canvas, group, resources, matrix, bbox, forcedColor: null, formMatrix * matrix, DeviceSize, applyFormMatrix: true, plate: null);
    }

    /// <summary>
    /// Renders a form or a pattern cell with a new graphics state: the matrix (with the <c>/Matrix</c> of a form, which
    /// is the pattern matrix of a cell), the bounding box as clipping path.
    /// </summary>
    private void RenderForm(DrawingCanvas canvas, PdfStream form, PdfDictionary? resources, PdfMatrix matrix, PdfRectangle bbox, RgbColor? forcedColor, PdfMatrix baseMatrix, (int Width, int Height) deviceSize, bool applyFormMatrix, string? plate, bool isKnockout = false)
    {
        var formMatrix = applyFormMatrix ? ReadMatrix(form.Dictionary.Get<PdfArray>(PdfNames.Matrix)) : PdfMatrix.Identity;
        var state = new RenderGraphicsState { Ctm = formMatrix * matrix };
        var renderer = new ContentRenderer(_cache, _document, state, _depth + 1, _optionalContent)
        {
            // A pattern cell and a soft mask are not painted on the device: the object they are used by is
            SuppressHalftones = true,
            ForcedColor = forcedColor,
            BaseMatrix = baseMatrix,
            DeviceSize = deviceSize,
            IsKnockoutContext = isKnockout,
            Plate = plate,
        };
        renderer.ClipToRectangle(bbox);
        renderer.Run(canvas, form, resources);
    }

    /// <summary>Clips to a rectangle of user space: the bounding box of a form, a pattern cell or a glyph.</summary>
    internal void ClipToRectangle(PdfRectangle rectangle)
    {
        if (rectangle.Right <= rectangle.Left || rectangle.Top <= rectangle.Bottom)
            return;

        // A rectangle beyond the coordinates of the canvas does not clip
        if (CreateRectanglePath(rectangle) is { } path)
        {
            AddClip(ToDeviceClip(path), FillRule.NonZero);
        }
    }

    private RectangleD ClampToDevice(RectangleD bounds)
    {
        var left = Math.Max(0, Math.Floor(bounds.X));
        var top = Math.Max(0, Math.Floor(bounds.Y));
        var right = Math.Min(DeviceSize.Width, Math.Ceiling(bounds.X + bounds.Width));
        var bottom = Math.Min(DeviceSize.Height, Math.Ceiling(bounds.Y + bounds.Height));
        return right > left && bottom > top ? new RectangleD(left, top, right - left, bottom - top) : default;
    }
}
