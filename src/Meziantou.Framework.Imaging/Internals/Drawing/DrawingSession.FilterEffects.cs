using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>Filters: a <see cref="Filter"/> applied to a layer before it is drawn, or to what is behind a layer, which it starts with.</content>
/// <remarks>
/// <para>
/// <b>Contract.</b> A filtered layer holds the pixels the clip can show and, around them, as far as the filter moves
/// what it filters (<see cref="Filter.GetReach"/>). When that margin goes beyond the canvas, the layer is an image of
/// its own (<see cref="PushBoundedLevel"/>) of the bounds of the clip and the margin (at most the largest side of the
/// canvas, four times the pixels of the bounds and 1,048,576, and the limits of the image: <see cref="TryGetFilterExtent"/>),
/// whose session fills only the canvas when it fills the whole canvas: what is drawn beyond the canvas is filtered
/// into it. When it ends, those pixels are read into a surface (<see cref="FilterProcessor"/>), filtered with the
/// edges of the canvas (the transparent edge mode reads what the layer holds beyond them,
/// <see cref="FilterProcessor.Extent"/>), written back to the layer, and the layer is drawn. A drop shadow whose
/// margin a layer cannot hold is cast from a window of its own (<see cref="PushFarShadow"/>), which the callback draws
/// on again (<see cref="NextFilterPass"/>). Under a transformation that scales the axes, the lengths of the filter are multiplied by the scale of each
/// axis; under one that turns, skews or is projective, the layer is drawn on an image of the plane of the drawing
/// (<see cref="BeginProjectedScope"/>), where the filter applies.
/// </para>
/// <para>
/// A backdrop layer starts with what is drawn behind it: the pixels of the rectangle (the pixels whose center is in
/// the rectangle of the drawing, or in the box of its image on the canvas, and in what is drawn on), filtered with
/// mirrored edges, written to the layer in the bounds of the clip; then the drawings of the callback are made on it,
/// and it is drawn as any layer is. When several frames are drawn on, the layer has a frame for each, which starts with
/// the backdrop of its frame. The lengths of the filter go through the linear part of the transformation of the
/// canvas (divided by its <c>M33</c> when it is projective): a deviation is multiplied by the length of the image of
/// the unit vector of its axis.
/// </para>
/// </remarks>
internal sealed partial class DrawingSession
{
    /// <summary>
    /// The pixels a filtered layer may always hold, whatever the bounds of the clip: a small clip keeps the margin a
    /// filter that moves its pixels far needs (a displacement map whose scale is larger than the clip).
    /// </summary>
    private const long MinFilterLayerPixels = 1 << 20;

    private FilterProcessor? _filterProcessor;
    private PooledBuffer? _filterRow;

    /// <summary>Starts a layer whose pixels go through a filter when it ends, before it is drawn.</summary>
    /// <returns>The session the drawings of the layer are made by.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="filter"/> is <see langword="null"/>.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the allocation limit.</exception>
    public DrawingSession PushFilter(Filter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        _cancellationToken.ThrowIfCancellationRequested();
        var (reachX, reachY) = filter.GetReach();
        if (HasFilterPlane)
        {
            // Filtered in the plane of the drawing, then drawn there
            var session = PushProjectedLayer(Math.Max(reachX, reachY) + 1);
            try
            {
                return session.PushFilter(filter);
            }
            catch
            {
                DiscardProjectedLayer();
                throw;
            }
        }

        var scaleX = _hasTransform ? Math.Abs(_transform.M11) : 1;
        var scaleY = _hasTransform ? Math.Abs(_transform.M22) : 1;
        var reach = Math.Ceiling(Math.Max(reachX * scaleX, reachY * scaleY));
        var margin = reach + 1;
        var margins = GetFilterMargins(filter);
        if (reach > 0 && filter is DropShadowFilter or FilterChain { Filters: [DropShadowFilter, QuantizeFilter] } && AreFilterMarginsTruncated(margins))
        {
            // The layer cannot hold everything that casts a shadow on what the clip shows: the shadow is cast from a
            // window of its own, where the offset brings what the clip shows from (and then rounded, for a shadow followed by a quantization)
            return filter is FilterChain { Filters: [DropShadowFilter chainedShadow, QuantizeFilter quantize] }
                ? PushFarShadow(chainedShadow, scaleX, scaleY, (1 << quantize.BitsPerSample) - 1)
                : PushFarShadow((DropShadowFilter)filter, scaleX, scaleY, quantization: 0);
        }

        LayerLevel level;
        if (reach > 0 && TryGetFilterExtent(margins, out var extent))
        {
            // What is drawn beyond the canvas, within the reach of the filter, is moved or blurred into it: the layer
            // is an image of its own, which holds those pixels too
            level = PushBoundedLevel(extent.Left, extent.Top, extent.Right, extent.Bottom);
        }
        else
        {
            level = PushLayerCore((int)Math.Min(margin, Math.Max(Width, Height)));
        }

        level.Opacity = CoverageRasterizer.FullCoverage;
        level.Mode = CompositeMode.SourceOver;
        level.Blend = BlendMode.Normal;
        level.Effect = LayerEffect.Filter;
        level.IsLuminanceMask = false;
        level.Filter = filter;
        level.FilterScale = (scaleX, scaleY);
        return level.Bounded?.Session ?? this;
    }

    /// <summary>Gets the margins of what a filter reads, on the canvas: the ones of the filter, scaled (and swapped by a transformation that mirrors the drawing), with a pixel for their rounding.</summary>
    private FilterMargins GetFilterMargins(Filter filter)
    {
        var (left, top, right, bottom) = filter.GetMargins();
        var scaleX = _hasTransform ? _transform.M11 : 1;
        var scaleY = _hasTransform ? _transform.M22 : 1;
        if (scaleX < 0)
        {
            (left, right) = (right, left);
        }

        if (scaleY < 0)
        {
            (top, bottom) = (bottom, top);
        }

        return new FilterMargins(ToPixels(left, scaleX), ToPixels(top, scaleY), ToPixels(right, scaleX), ToPixels(bottom, scaleY));

        static double ToPixels(double length, double scale) => Math.Ceiling(length * Math.Abs(scale)) + 1;
    }

    /// <summary>Gets the largest margin of a filtered layer: the largest side of the canvas, or of the layer that is drawn on when it is larger.</summary>
    private int LargestFilterMargin => Math.Max(Math.Max(Width, Height), Math.Max(_canvasBounds.Width, _canvasBounds.Height));

    /// <summary>
    /// Gets the pixels a filtered layer holds when they go beyond the canvas: the bounds of the clip with the margins of
    /// the filter around them, each of at most the largest side of the canvas, and as long as the layer has at most four times
    /// the pixels of the bounds of the clip (and at least <see cref="MinFilterLayerPixels"/>) and fits in the limits of the image.
    /// </summary>
    /// <returns><see langword="false"/> when the layer of the canvas holds them all: the margins stay on the canvas, or the clip shows nothing.</returns>
    private bool TryGetFilterExtent(in FilterMargins margins, out Rectangle extent)
    {
        extent = default;
        GetClipBounds(out var left, out var top, out var right, out var bottom, out _);
        if (!(right > left && bottom > top))
            return false;

        var largest = GetLargestFilterMargin(right - left, bottom - top, margins, LargestFilterMargin);
        if (largest <= 0)
            return false;

        var (marginLeft, marginTop, marginRight, marginBottom) = margins.Limit(largest);
        if (left - marginLeft >= 0 && top - marginTop >= 0 && right + marginRight <= Width && bottom + marginBottom <= Height)
            return false;

        extent = Rectangle.FromLTRB(left - (int)marginLeft, top - (int)marginTop, right + (int)marginRight, bottom + (int)marginBottom);
        return true;
    }

    /// <summary>
    /// Gets the largest margin, up to <paramref name="most"/>, such that a rectangle of pixels of the canvas and margins
    /// limited to it around the rectangle have at most four times the pixels of the rectangle (and
    /// <see cref="MinFilterLayerPixels"/>) and fit in the limits of the image.
    /// </summary>
    /// <returns>The margin; negative when the rectangle alone does not fit in the limits.</returns>
    private long GetLargestFilterMargin(long width, long height, in FilterMargins margins, long most)
    {
        var limits = _image.Configuration.Limits;
        var pixels = Math.Min(limits.MaxFramePixels, (4 * width * height) + MinFilterLayerPixels);
        long fitting = -1;
        for (var next = (long)Math.Min(margins.Largest, most); fitting < most && next > fitting;)
        {
            // The first margin is the wanted one, then the next ones are those of a binary search
            var (left, top, right, bottom) = margins.Limit(next);
            var totalWidth = width + left + right;
            var totalHeight = height + top + bottom;
            if (totalWidth <= limits.MaxWidth && totalHeight <= limits.MaxHeight && totalWidth * totalHeight <= pixels)
            {
                fitting = next;
            }
            else
            {
                most = next - 1;
            }

            next = fitting + ((most - fitting + 1) / 2);
        }

        return fitting;
    }

    /// <summary>Gets a value indicating whether the clip shows pixels and a layer of them cannot hold the whole margins a filter needs around them (<see cref="TryGetFilterExtent"/>).</summary>
    private bool AreFilterMarginsTruncated(in FilterMargins margins)
    {
        GetClipBounds(out var left, out var top, out var right, out var bottom, out _);
        return right > left && bottom > top && GetLargestFilterMargin(right - left, bottom - top, margins, LargestFilterMargin) < margins.Largest;
    }

    /// <summary>The margins, in whole pixels, of what a filter reads around what the clip shows.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FilterMargins(double Left, double Top, double Right, double Bottom)
    {
        public double Largest => Math.Max(Math.Max(Left, Right), Math.Max(Top, Bottom));

        /// <summary>Gets the margins, each limited to a number of pixels.</summary>
        public (long Left, long Top, long Right, long Bottom) Limit(long largest)
            => ((long)Math.Min(Left, largest), (long)Math.Min(Top, largest), (long)Math.Min(Right, largest), (long)Math.Min(Bottom, largest));
    }

    /// <summary>
    /// Starts the layer of a drop shadow cast from further than a layer around the clip can hold. The shadow of the
    /// pixels the clip shows comes from a window of their own: the bounds of the clip moved back by the whole part of
    /// the offset on the canvas, with the reach of the blur (and of the interpolation) around them, which the callback
    /// draws on (a session of its own, <see cref="NextFilterPass"/>), then whose alpha is moved by the rest of the
    /// offset and blurred. What casts the shadow is drawn on a layer of the bounds of the clip, unless the shadow is
    /// alone: the window is then the layer, drawn moved by the whole part of the offset. The pixels are those of a layer
    /// that would hold everything, but for the sums of the blur, which start elsewhere.
    /// </summary>
    /// <returns>The session the callback draws on first.</returns>
    /// <exception cref="ImageResourceLimitException">An image of the layer exceeds the limits of the image that is drawn on.</exception>
    private DrawingSession PushFarShadow(DropShadowFilter filter, double scaleX, double scaleY, int quantization)
    {
        GetClipBounds(out var left, out var top, out var right, out var bottom, out _);

        // The offset on the canvas, as the filter computes it, and its whole part
        var m11 = _hasTransform ? _transform.M11 : 1;
        var m22 = _hasTransform ? _transform.M22 : 1;
        var dx = m11 * filter.Offset.X;
        var dy = m22 * filter.Offset.Y;
        var shiftX = Math.Floor(dx);
        var shiftY = Math.Floor(dy);

        // The window keeps the reach of the blur and one pixel of interpolation, within the pixels a filter may use
        var radiusX = GaussianKernel.GetRadius(Math.Min(filter.Sigma * scaleX, GaussianKernel.MaxSigma)) + 2L;
        var radiusY = GaussianKernel.GetRadius(Math.Min(filter.Sigma * scaleY, GaussianKernel.MaxSigma)) + 2L;
        var extension = Math.Max(GetLargestFilterMargin(right - left, bottom - top, new FilterMargins(radiusX, radiusY, radiusX, radiusY), Math.Max(radiusX, radiusY)), 0);
        radiusX = Math.Min(radiusX, extension);
        radiusY = Math.Min(radiusY, extension);

        // Nothing drawn reaches beyond the largest coordinate: a shadow cast from further than that is transparent
        var isReachable = Math.Abs(shiftX) <= 4 * DrawingGuard.MaxCoordinate && Math.Abs(shiftY) <= 4 * DrawingGuard.MaxCoordinate;
        var window = isReachable
            ? Rectangle.FromLTRB((int)(left - shiftX - radiusX), (int)(top - shiftY - radiusY), (int)(right - shiftX + radiusX), (int)(bottom - shiftY + radiusY))
            : Rectangle.Empty;
        var level = filter.ShadowOnly && isReachable
            ? PushBoundedLevel(window.Left, window.Top, window.Right, window.Bottom)
            : PushBoundedLevel(left, top, right, bottom);
        level.Opacity = CoverageRasterizer.FullCoverage;
        level.Mode = CompositeMode.SourceOver;
        level.Blend = BlendMode.Normal;
        level.Effect = LayerEffect.FarShadow;
        level.IsLuminanceMask = false;
        level.Filter = filter;
        level.FilterScale = (scaleX, scaleY);
        level.CasterShift = isReachable ? ((int)shiftX, (int)shiftY) : default;
        level.CasterResidual = (dx - shiftX, dy - shiftY);
        level.CasterWindow = window;
        level.FarShadowQuantization = quantization;
        level.IsCasterPending = !filter.ShadowOnly && isReachable;
        return level.Bounded!.Session;
    }

    /// <summary>
    /// Gets the session the callback of the filtered layer that was started last draws on again, once it has drawn
    /// on the session <see cref="PushFilter(Filter)"/> returned: the window a drop shadow is cast from, when it is cast from
    /// too far for the layer to hold it.
    /// </summary>
    /// <returns>The session, or <see langword="null"/> when the callback has drawn everything the filter needs.</returns>
    /// <exception cref="ImageResourceLimitException">The image of the window exceeds the limits of the image that is drawn on.</exception>
    public DrawingSession? NextFilterPass()
    {
        var level = _layers[_layerDepth - 1];
        if (level.Projected is { } scope)
            return scope.Session.NextFilterPass();

        if (level.Effect != LayerEffect.FarShadow || !level.IsCasterPending)
            return null;

        level.IsCasterPending = false;
        var window = level.CasterWindow;
        level.Caster = CreateBoundedLayer(window.Left, window.Top, window.Right, window.Bottom);
        return level.Caster.Session;
    }

    /// <summary>
    /// Applies a drop shadow cast from a window of its own (<see cref="PushFarShadow"/>) to the image of a layer: the
    /// shadow of the window, under what the layer holds, or, when the shadow is alone, the shadow of the layer itself,
    /// which is that window.
    /// </summary>
    private void ApplyFarShadow(BoundedLayer target, BoundedLayer? caster, LayerLevel level)
    {
        var filter = (DropShadowFilter)level.Filter!;
        var (scaleX, scaleY) = level.FilterScale;
        var (residualX, residualY) = level.CasterResidual;
        var area = new Rectangle(0, 0, target.Image.Width, target.Image.Height);
        var processor = GetFilterProcessor(Math.Max(area.Width, caster?.Image.Width ?? 0));
        var (red, green, blue, alpha) = processor.GetColor(filter.Color);
        var row = unsafe(MemoryMarshal.Cast<byte, Rgba64>(_filterRow!.Span));
        var targetFrame = target.Image.Frames[0];
        var targetStorage = targetFrame.GetStorage();
        using var surface = new FilterSurface(_image.Owner.Scope, area);
        FilterProcessor.Read(targetFrame, targetStorage, surface, row);
        if (filter.ShadowOnly)
        {
            if (level.CasterWindow.IsEmpty)
            {
                // Cast from beyond anything that can be drawn: the shadow is transparent
                surface.Values.Clear();
            }
            else
            {
                // The layer is the window: its shadow replaces it, and it is drawn moved by the whole part of the offset
                processor.Configure(area, edgeOverride: null, scaleX, scaleY, 1, 0, 0, 1, 0, 0, _cancellationToken);
                var shadow = processor.GetShadowAlpha(surface, residualX, residualY, filter.Sigma, filter.Sigma);
                FilterProcessor.CompositeShadow(surface, shadow, 0, 0, red, green, blue, alpha, shadowOnly: true);
            }
        }
        else if (caster is not null)
        {
            // The pixel (x, y) of the layer is the pixel of the canvas its left and top move it to; its shadow is the
            // one of the pixel of the canvas the whole part of the offset moves that one back to, in the window
            var casterArea = new Rectangle(0, 0, caster.Image.Width, caster.Image.Height);
            processor.Configure(casterArea, edgeOverride: null, scaleX, scaleY, 1, 0, 0, 1, 0, 0, _cancellationToken);
            using var casterSurface = new FilterSurface(_image.Owner.Scope, casterArea);
            var casterFrame = caster.Image.Frames[0];
            FilterProcessor.Read(casterFrame, casterFrame.GetStorage(), casterSurface, row);
            var shadow = processor.GetShadowAlpha(casterSurface, residualX, residualY, filter.Sigma, filter.Sigma);
            var (shiftX, shiftY) = level.CasterShift;
            FilterProcessor.CompositeShadow(surface, shadow, target.Left - shiftX - caster.Left, target.Top - shiftY - caster.Top, red, green, blue, alpha, shadowOnly: false);
        }

        if (level.FarShadowQuantization > 0)
        {
            processor.Quantize(surface, level.FarShadowQuantization);
        }

        FilterProcessor.Write(surface, targetStorage, area);
    }

    /// <summary>Starts a layer that starts with the filtered backdrop of a rectangle, and is drawn as a layer when it ends.</summary>
    /// <exception cref="ArgumentException">A coordinate of the rectangle is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The magnitude of a coordinate exceeds 16777216, the opacity is not between 0 and 1, or the operator, the blend mode or the opacity mode is not defined.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer or the working storage exceeds the allocation limit.</exception>
    public void PushBackdropLayer(Filter? filter, RectangleD bounds, double opacity, CompositeMode mode, BlendMode blend, LayerOpacity opacityMode = LayerOpacity.Coverage)
    {
        DrawingGuard.Rectangle(bounds, nameof(bounds));
        var coverage = ImageEvaluator.GetOpacityCoverage(opacity, nameof(opacity));
        if ((uint)mode > (uint)CompositeMode.Plus)
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The composite mode is not valid.");

        if ((uint)blend > (uint)BlendMode.Luminosity)
            throw new ArgumentOutOfRangeException(nameof(blend), blend, "The blend mode is not valid.");

        ValidateLayerOpacity(opacityMode, nameof(opacityMode));
        _cancellationToken.ThrowIfCancellationRequested();

        // The pixels of the backdrop: those whose center is in the rectangle on the canvas, in what is drawn on
        var box = _isProjective ? GetProjectedBox(bounds) : ToCanvasBounds(bounds);
        var cropLeft = (int)Math.Clamp(Math.Floor(box.Left + 0.5), -1, Width + 1);
        var cropTop = (int)Math.Clamp(Math.Floor(box.Top + 0.5), -1, Height + 1);
        var cropRight = (int)Math.Clamp(Math.Floor(box.Right + 0.5), cropLeft, Width + 1);
        var cropBottom = (int)Math.Clamp(Math.Floor(box.Bottom + 0.5), cropTop, Height + 1);
        var crop = Rectangle.FromLTRB(cropLeft, cropTop, cropRight, cropBottom);
        var drawnOn = _layerDepth > 0 ? GetBounds(_layers[_layerDepth - 1]) : new Rectangle(0, 0, Width, Height);
        crop = Rectangle.Intersect(crop, drawnOn);

        // The backdrop of each frame is read and filtered before the layer changes what is drawn on
        var surfaces = new FilterSurface?[_frames.Length];
        try
        {
            if (!crop.IsEmpty)
            {
                var processor = GetFilterProcessor(crop.Width);
                var (m11, m12, m21, m22) = GetLinearPart();
                var (offsetX, offsetY) = GetTranslation();
                processor.Configure(crop, FilterEdgeMode.Mirror, Math.Sqrt((m11 * m11) + (m12 * m12)), Math.Sqrt((m21 * m21) + (m22 * m22)), m11, m12, m21, m22, offsetX, offsetY, _cancellationToken);
                var row = unsafe(MemoryMarshal.Cast<byte, Rgba64>(_filterRow!.Span));
                for (var i = 0; i < _frames.Length; i++)
                {
                    var surface = new FilterSurface(_image.Owner.Scope, crop);
                    surfaces[i] = surface;
                    FilterProcessor.Read(_frames[i], _storages[i], surface, row);
                    filter?.Apply(processor, surface);
                }
            }

            var level = PushLayerCore(margin: 0, _frames.Length);
            SetOpacity(level, opacity, coverage, mode, opacityMode);
            level.Mode = mode;
            level.Blend = blend;
            level.Effect = LayerEffect.None;
            level.IsLuminanceMask = false;
            var area = GetBounds(level);
            for (var i = 0; i < surfaces.Length; i++)
            {
                if (surfaces[i] is { } surface)
                {
                    FilterProcessor.Write(surface, level.Storages![i], area);
                    level.MarkDirty(area.Left, area.Top, area.Right, area.Bottom);
                }
            }
        }
        finally
        {
            foreach (var surface in surfaces)
            {
                surface?.Dispose();
            }
        }
    }

    /// <summary>Applies the filter of a layer to the pixels it holds. The pixels of the layer are still held by the session.</summary>
    private void ApplyFilterLayer(LayerLevel level)
    {
        var bounds = GetBounds(level);
        if (bounds.IsEmpty)
            return;

        var filter = level.Filter!;
        var (scaleX, scaleY) = level.FilterScale;
        var drawn = level.DirtyRight > level.DirtyLeft ? Rectangle.FromLTRB(level.DirtyLeft, level.DirtyTop, level.DirtyRight, level.DirtyBottom) : Rectangle.Empty;
        bounds = GetLocalFilterArea(filter, scaleX, scaleY, bounds, drawn);
        if (bounds.IsEmpty)
            return;

        var processor = GetFilterProcessor(bounds.Width);
        var m11 = _hasTransform ? _transform.M11 : 1;
        var m22 = _hasTransform ? _transform.M22 : 1;
        var (offsetX, offsetY) = GetTranslation();
        processor.Configure(_canvasBounds, edgeOverride: null, scaleX, scaleY, m11, 0, 0, m22, offsetX, offsetY, _cancellationToken);

        // The image of a layer frame (e.g. the window a far shadow is cast from) holds what is drawn beyond the canvas:
        // the filter reads it, and its region is not limited to the canvas
        if (_isLayerFrame)
        {
            processor.Extent = Rectangle.FromLTRB(Math.Min(_canvasBounds.Left, 0), Math.Min(_canvasBounds.Top, 0), Math.Max(_canvasBounds.Right, Width), Math.Max(_canvasBounds.Bottom, Height));
        }

        filter.ApplyToLayer(processor, level.Frames![0], level.Storages![0], bounds, unsafe(MemoryMarshal.Cast<byte, Rgba64>(_filterRow!.Span)));

        // A filter can give a color to pixels that were transparent (a flood, an image, an offset)
        level.MarkDirty(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    /// <summary>
    /// Applies the filter of a layer that holds pixels beyond the canvas to its image: the edge modes apply at the edges
    /// of the canvas, and what is drawn beyond them is read where a filter reads what is transparent there.
    /// </summary>
    /// <returns>The pixels of the image that may not be transparent: those that were filtered.</returns>
    private Rectangle ApplyFilterLayer(BoundedLayer bounded, LayerLevel level)
    {
        var frame = bounded.Image.Frames[0];
        var storage = frame.GetStorage();
        var area = new Rectangle(0, 0, bounded.Image.Width, bounded.Image.Height);
        var (scaleX, scaleY) = level.FilterScale;
        var filtered = GetLocalFilterArea(level.Filter!, scaleX, scaleY, area, bounded.Session.GetDrawnBounds());
        if (filtered.IsEmpty)
            return filtered;

        var processor = GetFilterProcessor(filtered.Width);
        var m11 = _hasTransform ? _transform.M11 : 1;
        var m22 = _hasTransform ? _transform.M22 : 1;
        var (offsetX, offsetY) = GetTranslation();
        var canvas = new Rectangle(_canvasBounds.X - bounded.Left, _canvasBounds.Y - bounded.Top, _canvasBounds.Width, _canvasBounds.Height);
        processor.Configure(canvas, edgeOverride: null, scaleX, scaleY, m11, 0, 0, m22, offsetX - bounded.Left, offsetY - bounded.Top, _cancellationToken);
        processor.Extent = area;
        level.Filter!.ApplyToLayer(processor, frame, storage, filtered, unsafe(MemoryMarshal.Cast<byte, Rgba64>(_filterRow!.Span)));
        return filtered;
    }

    /// <summary>
    /// Gets the pixels of a layer a filter changes: when the filter leaves transparent the pixels beyond its reach from
    /// those that may not be transparent (<see cref="Filter.GetLocalSteps"/>), those within twice that reach, and
    /// otherwise every pixel of the layer.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="scaleX">The factor of the lengths of the filter along x.</param>
    /// <param name="scaleY">The factor of the lengths of the filter along y.</param>
    /// <param name="bounds">The pixels of the layer.</param>
    /// <param name="drawn">The pixels of the layer that may not be transparent.</param>
    /// <returns>The pixels to filter; empty when the filter leaves every pixel transparent.</returns>
    /// <remarks>
    /// The running sums of a blur leave values of a few units of the last place after what they sum (far below half a
    /// step of a sample, so that they are written as transparent pixels), which a later sum reads: twice the reach (and
    /// a pixel of interpolation per step) keeps every pixel within the reach the same as the filter of the whole layer
    /// gives it, from the same values in the same order.
    /// </remarks>
    private static Rectangle GetLocalFilterArea(Filter filter, double scaleX, double scaleY, Rectangle bounds, Rectangle drawn)
    {
        var steps = filter.GetLocalSteps(isAfterReach: false);
        if (steps < 0)
            return bounds;

        drawn = Rectangle.Intersect(drawn, bounds);
        if (drawn.IsEmpty)
            return Rectangle.Empty;

        var (reachX, reachY) = filter.GetReach();
        var margin = 2 * (Math.Ceiling(Math.Max(reachX * scaleX, reachY * scaleY)) + 1 + steps);
        return Rectangle.FromLTRB(
            (int)Math.Max(drawn.Left - margin, bounds.Left),
            (int)Math.Max(drawn.Top - margin, bounds.Top),
            (int)Math.Min(drawn.Right + margin, bounds.Right),
            (int)Math.Min(drawn.Bottom + margin, bounds.Bottom));
    }

    /// <summary>
    /// Runs the callback of a filter on an image that becomes a part of its result. The callback draws as the draw calls
    /// of this session do (<see cref="InheritRendering"/>), but its canvas is that image.
    /// </summary>
    /// <param name="image">The transparent image.</param>
    /// <param name="placement">The transformation from the drawing to the pixels of the image.</param>
    /// <param name="action">The callback.</param>
    internal void DrawOnFilterImage(Image<Rgba64> image, AffineTransform placement, DrawingAction action)
    {
        var frame = image.Frames[0];
        using var session = Begin(image, [frame], [frame.GetStorage()], _cancellationToken);
        InheritRendering(session);
        session.CanvasWidth = image.Width;
        session.CanvasHeight = image.Height;
        new DrawingCanvas(session).Transform(placement, action);
    }

    /// <summary>Gets the processor of the filters and the row its pixels are read through.</summary>
    private FilterProcessor GetFilterProcessor(int width)
    {
        if (_filterRow is null || _filterRow.Length < width * 8)
        {
            _filterRow?.Dispose();
            _filterRow = null;
            _filterRow = ResampleWeights.Rent<Rgba64>(_image.Owner.Scope, Math.Max(width, Width));
        }

        return _filterProcessor ??= new FilterProcessor(_image.Owner.Scope, _image.Configuration, this);
    }

    /// <summary>Gets the linear part of the transformation of the canvas, divided by <c>M33</c> when it is projective.</summary>
    private (double M11, double M12, double M21, double M22) GetLinearPart()
    {
        if (_isProjective)
        {
            var w = Math.Abs(_projection.M33) > 0 ? _projection.M33 : 1;
            return (_projection.M11 / w, _projection.M12 / w, _projection.M21 / w, _projection.M22 / w);
        }

        return _hasTransform ? (_transform.M11, _transform.M12, _transform.M21, _transform.M22) : (1, 0, 0, 1);
    }

    /// <summary>Gets the translation of the transformation of the canvas, divided by <c>M33</c> when it is projective: the image of the origin of the drawing when it is affine.</summary>
    private (double X, double Y) GetTranslation()
    {
        if (_isProjective)
        {
            var w = Math.Abs(_projection.M33) > 0 ? _projection.M33 : 1;
            return (_projection.M31 / w, _projection.M32 / w);
        }

        return _hasTransform ? (_transform.OffsetX, _transform.OffsetY) : (0, 0);
    }

    /// <summary>Gets the box of the image of a rectangle under a projective transformation: of its corners when they all have one, the canvas otherwise.</summary>
    private RectangleD GetProjectedBox(RectangleD bounds)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        for (var corner = 0; corner < 4; corner++)
        {
            var x = (corner & 1) == 0 ? bounds.Left : bounds.Right;
            var y = (corner & 2) == 0 ? bounds.Top : bounds.Bottom;
            if (!_projection.TryTransform(new PointD(x, y), out var point))
                return new RectangleD(0, 0, Width, Height);

            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }

        minX = Math.Clamp(minX, -1, Width + 1);
        minY = Math.Clamp(minY, -1, Height + 1);
        return RectangleD.FromLTRB(minX, minY, Math.Clamp(maxX, minX, Width + 1), Math.Clamp(maxY, minY, Height + 1));
    }

    /// <summary>Gets the pixels a layer holds; empty when the clip it started under shows nothing.</summary>
    private static Rectangle GetBounds(LayerLevel level)
        => level.Right > level.Left && level.Bottom > level.Top ? Rectangle.FromLTRB(level.Left, level.Top, level.Right, level.Bottom) : Rectangle.Empty;

    private void DisposeFilterEffects()
    {
        _filterProcessor?.Dispose();
        _filterProcessor = null;
        _filterRow?.Dispose();
        _filterRow = null;
    }
}
