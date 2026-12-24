using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;

#pragma warning disable WEBPLATEXP0017 // The members of the proposal use each other
#pragma warning disable WEBPLATEXP0021 // The CanvasFilter objects are a proposal

namespace Meziantou.Framework.WebPlatform.Dom;

// The canvas layers (https://github.com/whatwg/html/pull/9537, https://github.com/fserb/canvas2D/blob/master/spec/layers.md):
// the drawings between beginLayer() and endLayer() are recorded in a display list of their own, which endLayer() draws as
// one image through the drawing model, with the global alpha, the compositing, the shadow, the filter and the clip region
// of the state saved by beginLayer().
public abstract partial class CanvasRenderingContext2DBase
{
    // The explainer of the proposal (the IDL members need a URL with a fragment)
    private const string LayersHref = "https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal";

    // The display list of the innermost open layer, or null when no layer is open
    private DisplayListBuilder? _layerBuilder;

    // The images that the drawing operations of _layerBuilder draw
    private RetainedLayerImages _layerImages;

    /// <summary>The display list that the drawing operations are added to: the one of the innermost open layer, or the one of the bitmap.</summary>
    private DisplayListBuilder Builder => _layerBuilder ?? Bitmap.Builder;

    /// <summary>Whether a layer opened by <see cref="BeginLayer"/> is not closed yet.</summary>
    internal bool HasOpenLayers => _layerBuilder is not null;

    /// <summary>
    /// Saves the drawing state on the stack and starts a layer (https://github.com/whatwg/html/pull/9537): the following drawing
    /// operations are drawn into a transparent layer, which <see cref="EndLayer"/> draws on the canvas as one image. In the
    /// layer, the global alpha, the compositing operator, the shadows, the filter and the clip region are reset; they apply to
    /// the layer when it is drawn. The transformation matrix is not reset.
    /// </summary>
    /// <param name="options">
    /// The options of the layer: its <c>filter</c>, a CSS filter or a <see cref="CanvasFilter"/> (or the description of one)
    /// applied to the layer before the filter of the state, in the coordinates of the current transformation matrix.
    /// </param>
    /// <exception cref="TypeErrorException">The filter is the description of a <c>CanvasFilter</c> that is not valid: the layer is not opened.</exception>
    /// <remarks>
    /// While a layer is open, the pixels of the canvas cannot be read (<c>getImageData()</c>, <c>toDataURL()</c>,
    /// <c>drawImage()</c> of the canvas...): these methods throw an <c>InvalidStateError</c>. The canvas displays the pixels
    /// drawn before the layer was opened.
    /// </remarks>
    /// <seealso href="https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal"/>
    [IdlMember("beginLayer", LayersHref)]
    [Experimental(ExperimentalApis.CanvasLayers, UrlFormat = ExperimentalApis.UrlFormat)]
    public void BeginLayer(BeginLayerOptions? options = null)
    {
        // The filter is resolved before the state changes (with the font of the current state): an invalid description of a
        // CanvasFilter throws before the layer is opened. The filter applies in the coordinates of the transformation matrix.
        var (canvasFilter, cssFilter) = options?.Filter switch
        {
            null => default,
            string value => (null, value),
            var value => CanvasFilter.FromLayerFilter(value),
        };
        var filter = canvasFilter is not null ? canvasFilter.GetDisplayFilters(Invert(_state.Transform) is { } inverse ? MapBounds(inverse, GetFilteredArea()) : default, Bitmap.Options.ColorSpace)
            : cssFilter is not null && ParseFilter(cssFilter) is { } parsed ? GetFilters(parsed) : null;

        // A layer opened with a non-invertible transformation matrix is not drawn
        var layer = new CanvasLayer(_layerBuilder, _layerImages, filter, IsDrawn: Invert(_state.Transform) is not null);
        _stack.Add(new StackEntry(_state.Clone(), layer));
        _state.ResetLayerRenderingState();
        _layerBuilder = new DisplayListBuilder();
        _layerImages = default;
    }

    /// <summary>
    /// Restores the drawing state saved by <see cref="BeginLayer"/> and draws the layer on the canvas (or on the parent layer)
    /// with the global alpha, the compositing operator, the shadow, the filter and the clip region of this state.
    /// </summary>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the last state of the stack was not pushed by <see cref="BeginLayer"/> (no layer is open, or a <see cref="Save"/> is not restored).</exception>
    /// <seealso href="https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal"/>
    [IdlMember("endLayer", LayersHref)]
    [Experimental(ExperimentalApis.CanvasLayers, UrlFormat = ExperimentalApis.UrlFormat)]
    public void EndLayer()
    {
        if (_stack.Count == 0 || _stack[^1].Layer is not { } layer)
            throw new DomException("There is no layer to end: the last state of the stack was not saved by beginLayer()", "InvalidStateError");

        var content = Builder.ToDisplayList(new PhysicalSize(Bitmap.Width, Bitmap.Height));
        var imageBytes = _layerImages.Bytes;
        _layerBuilder = layer.ParentBuilder;
        _layerImages = layer.ParentImages;
        _state = _stack[^1].State;
        _stack.RemoveAt(_stack.Count - 1);
        if (!layer.IsDrawn)
        {
            ForgetImages(imageBytes);
            return;
        }

        // The layer is drawn as an image of the size of the canvas, in the coordinates of the canvas: its drawings are
        // composited with each other in an isolated group (a clearRect() clears the layer, not the canvas). Its own filter
        // applies in the coordinates of the transformation matrix of the layer (unlike the filter of the state).
        var alpha = _state.GlobalAlpha;
        var transform = _state.Transform;

        // With source-over and no filter, the layer over its shadow is one image, as the shadow of drawImage() (Chromium draws
        // the layer with a drop shadow filter). The layer is drawn from an image of the layer filtered by its own filter, as the
        // browsers draw the texture of the layer: the backend draws the layer twice when its shadow is cast from farther than
        // the margin of the filter (once for the layer, once for the shadow), which would double the work at each nested
        // layer. When the image cannot be created, the shadow is drawn on its own.
        if (ShadowIsMergedWithDrawing && _state.Filter is "none" && RasterizeLayer(builder => AddLayerFilters(builder, content)) is { } layerImage)
        {
            DrawShape(builder =>
            {
                builder.SaveLayer(new SaveLayerItem(alpha, BlendMode.Normal, Filters: null));
                builder.AddList(layerImage);
                builder.Restore();
            }, mergeShadow: true);
            ForgetImages(imageBytes);
            return;
        }

        // The images that the layer draws are now the ones of its parent
        RetainImages(imageBytes);

        // With a shadow, the drawings of the layer must not be added twice to the parent (once for the shadow, once for the
        // layer): a shadow at each nested layer would double the size of the display list at each level. The shadow is drawn
        // from an image of the layer instead, as the browsers draw the texture of the layer.
        var shadow = ShadowsAreDrawn ? RasterizeForShadow(content, layer.Filters, transform, AddFilteredLayer) : default;
        Action<DisplayListBuilder>? addShadow = shadow switch
        {
            (null, _) => null,
            ({ } image, true) => builder => builder.AddList(image),
            ({ } image, false) => builder => AddLayer(builder, image),
        };
        DrawShape(builder => AddLayer(builder, content), addShadow, shadow.IsFiltered, isPageContent: IsImageWithDropShadow(layer.Filters));

        void AddFilteredLayer(DisplayListBuilder builder)
        {
            builder.SaveLayer(new SaveLayerItem(1, BlendMode.Normal, GetFilters()));
            AddLayer(builder, content);
            builder.Restore();
        }

        void AddLayer(DisplayListBuilder builder, DisplayList list)
        {
            builder.SaveLayer(new SaveLayerItem(alpha, BlendMode.Normal, Filters: null));
            AddLayerFilters(builder, list);
            builder.Restore();
        }

        // The drawings of the layer filtered by its own filter, in the coordinates of its transformation matrix
        void AddLayerFilters(DisplayListBuilder builder, DisplayList list)
        {
            if (layer.Filters is { } filters && Invert(transform) is { } inverse)
            {
                builder.Save();
                builder.Transform(transform);
                builder.SaveLayer(new SaveLayerItem(1, BlendMode.Normal, filters));
                builder.Transform(inverse);
                builder.AddList(list);
                builder.Restore();
                builder.Restore();
            }
            else
            {
                builder.AddList(list);
            }
        }
    }

    /// <summary>
    /// Returns an image of a layer for the pass of its shadow, as the browsers draw the texture of the layer, so that its size
    /// does not depend on the offset of the shadow. The image holds the drawings that the filters of the layer and of the state
    /// can move into the area that the shadow moves onto the canvas (the canvas moved by the opposite of the offset). When this
    /// area of the drawings is not known (an SVG filter) or too large, the image is the layer already filtered (the backend
    /// filters the drawings beyond the edges of the image within the reach of the filters; its colors are rounded once more).
    /// Returns no content when the image cannot be created: the shadow pass then draws the layer again.
    /// </summary>
    private (DisplayList? Content, bool IsFiltered) RasterizeForShadow(DisplayList content, DisplayFilter[]? layerFilters, DisplayMatrix transform, Action<DisplayListBuilder> addFilteredLayer)
    {
        var reach = Math.Ceiling(_state.ShadowBlur * 1.5) + 1;
        var target = new PhysicalRect(-_state.ShadowOffsetX, -_state.ShadowOffsetY, Bitmap.Width, Bitmap.Height).Expand(new Sides<double>(reach, reach, reach, reach));
        if (GetSourceArea(GetFilters(), target) is { } stateSource && GetLayerSourceArea(layerFilters, transform, stateSource) is { } source && Rasterize(source, builder => builder.AddList(content)) is { } image)
            return (image, false);

        return (Rasterize(target, addFilteredLayer), true);
    }

    /// <summary>
    /// Returns an image of a layer drawn over its shadow as one image: the canvas and the area that the shadow moves onto it
    /// (the backend filters the drawings beyond the edges of the image within the reach of the filters of the layer). When the
    /// two areas are apart, they are two images, so that the size of the images does not grow with the offset of the shadow.
    /// Returns null when an image cannot be created.
    /// </summary>
    private DisplayList? RasterizeLayer(Action<DisplayListBuilder> addLayer)
    {
        var reach = Math.Ceiling(_state.ShadowBlur * 1.5) + 1;
        var canvas = new PhysicalRect(0, 0, Bitmap.Width, Bitmap.Height);
        var shadowSource = canvas.Translate(new PhysicalOffset(-_state.ShadowOffsetX, -_state.ShadowOffsetY)).Expand(new Sides<double>(reach, reach, reach, reach));

        // The images cover whole pixels (see Rasterize): two images that share a pixel would draw it twice
        var left = Math.Floor(shadowSource.Left);
        var top = Math.Floor(shadowSource.Top);
        var right = Math.Ceiling(shadowSource.Right);
        var bottom = Math.Ceiling(shadowSource.Bottom);
        if (right > 0 && bottom > 0 && left < Bitmap.Width && top < Bitmap.Height)
            return Rasterize(canvas.Union(shadowSource), addLayer);

        if (Rasterize(canvas, addLayer) is not { } layerImage || Rasterize(shadowSource, addLayer) is not { } shadowImage)
            return null;

        var builder = new DisplayListBuilder();
        builder.AddList(layerImage);
        builder.AddList(shadowImage);
        return builder.ToDisplayList(new PhysicalSize(Bitmap.Width, Bitmap.Height));
    }

    /// <summary>
    /// Returns the area of the canvas that the filters of the drawings must cover (the region of the filter graphs of a
    /// <see cref="CanvasFilter"/>): the canvas, and the area that the shadow of the drawing state moves onto it.
    /// </summary>
    private PhysicalRect GetFilteredArea()
    {
        var canvas = new PhysicalRect(0, 0, Bitmap.Width, Bitmap.Height);
        if (!ShadowsAreDrawn)
            return canvas;

        var reach = Math.Ceiling(_state.ShadowBlur * 1.5) + 1;
        return canvas.Union(canvas.Translate(new PhysicalOffset(-_state.ShadowOffsetX, -_state.ShadowOffsetY)).Expand(new Sides<double>(reach, reach, reach, reach)));
    }

    /// <summary>
    /// Returns an image of the drawings in an area (rounded to whole pixels), or null when it cannot be created. Its pixels have
    /// the precision of the page, or the one of the canvas (the images that are drawn into it are then not converted).
    /// </summary>
    private DisplayList? Rasterize(PhysicalRect area, Action<DisplayListBuilder> addItems, ImageSampling sampling = ImageSampling.Pixelated, bool hasCanvasPrecision = false)
    {
        var x = Math.Floor(area.X);
        var y = Math.Floor(area.Y);
        var width = Math.Ceiling(area.X + area.Width) - x;
        var height = Math.Ceiling(area.Y + area.Height) - y;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1 || BitmapPixels.IsTooLarge(width, height))
            return null;

        using var surface = Bitmap.Backend.CreateSurface((int)width, (int)height, hasCanvasPrecision
            ? Bitmap.Options with { HasAlpha = true, IsCanvasBitmap = true, KeepsPagePrecision = false }
            : new RenderingSurfaceOptions(HasAlpha: true, Bitmap.Options.ColorSpace));
        if (surface is null)
            return null;

        var drawings = new DisplayListBuilder();
        drawings.Save();
        drawings.Transform(DisplayMatrix.Translation(-x, -y));
        addItems(drawings);
        drawings.Restore();
        surface.Draw(drawings.ToDisplayList(new PhysicalSize(width, height)));

        var image = new PaintImage("", Bitmap.Backend, surface.CreateSnapshot());
        RetainImage(image);
        var builder = new DisplayListBuilder();
        builder.Add(new DrawImageItem(image, new PhysicalRect(0, 0, width, height), new PhysicalRect(x, y, width, height), sampling));
        return builder.ToDisplayList(new PhysicalSize(Bitmap.Width, Bitmap.Height));
    }

    /// <summary>
    /// Returns the area of the drawings that the filter of a layer can move into an area of the canvas: the filter applies in
    /// the coordinates of the transformation matrix of the layer. Returns null when it is not known.
    /// </summary>
    private static PhysicalRect? GetLayerSourceArea(DisplayFilter[]? filters, DisplayMatrix transform, PhysicalRect area)
    {
        if (filters is null)
            return area;

        if (Invert(transform) is not { } inverse || GetSourceArea(filters, MapBounds(inverse, area)) is not { } source)
            return null;

        return MapBounds(transform, source);
    }

    /// <summary>
    /// Returns the area of the drawings that filters can move into an area (the inverse of the reach of the blurs and of the
    /// offsets of the shadows), or null when it is not known (an SVG filter).
    /// </summary>
    private static PhysicalRect? GetSourceArea(DisplayFilter[]? filters, PhysicalRect area)
    {
        if (filters is null)
            return area;

        for (var i = filters.Length - 1; i >= 0; i--)
        {
            switch (filters[i])
            {
                case BlurFilter blur:
                    area = area.Expand(new Sides<double>(3 * Math.Abs(blur.DeviationY), 3 * Math.Abs(blur.DeviationX), 3 * Math.Abs(blur.DeviationY), 3 * Math.Abs(blur.DeviationX)));
                    break;

                case DropShadowFilter shadow:
                {
                    var reach = 3 * Math.Abs(shadow.Deviation);
                    var shadowSource = area.Translate(-shadow.Offset).Expand(new Sides<double>(reach, reach, reach, reach));
                    area = shadow.ShadowOnly ? shadowSource : area.Union(shadowSource);
                    break;
                }

                case ColorMatrixFilter or LuminanceToAlphaFilter:
                    break;

                default:
                    return null;
            }
        }

        return area;
    }

    /// <summary>Returns the bounds of a rectangle transformed by a matrix.</summary>
    private static PhysicalRect MapBounds(DisplayMatrix matrix, PhysicalRect rect)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var (x, y) in ((double, double)[])[(rect.X, rect.Y), (rect.X + rect.Width, rect.Y), (rect.X, rect.Y + rect.Height), (rect.X + rect.Width, rect.Y + rect.Height)])
        {
            var mappedX = (matrix.A * x) + (matrix.C * y) + matrix.E;
            var mappedY = (matrix.B * x) + (matrix.D * y) + matrix.F;
            minX = Math.Min(minX, mappedX);
            minY = Math.Min(minY, mappedY);
            maxX = Math.Max(maxX, mappedX);
            maxY = Math.Max(maxY, mappedY);
        }

        return new PhysicalRect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>Counts the pixels of an image that a drawing operation of the innermost open layer, or of the bitmap, keeps in memory.</summary>
    private void RetainImage(PaintImage image) => RetainImages(Bitmap.CountImage(image));

    /// <summary>The drawings of a layer that is not added to the display list no longer keep the images they draw.</summary>
    private void ForgetImages(long bytes)
    {
        if (bytes > 0)
        {
            Bitmap.ForgetCountedImages();
        }
    }

    private void RetainImages(long bytes)
    {
        if (HasOpenLayers)
        {
            _layerImages.Bytes += bytes;
        }
        else
        {
            Bitmap.RetainImages(bytes);
        }
    }

    /// <summary>
    /// Replaces the drawings of the innermost open layer by an image of them when the images they draw use too much memory, as
    /// <see cref="CanvasBitmap.FlushRetainedImages"/> does for the drawings of the bitmap.
    /// </summary>
    private void FlushRetainedLayerImages()
    {
        // (a recording bitmap is drawn at any resolution: its operations are kept)
        if (_layerImages.Bytes - _layerImages.FlushedBytes <= CanvasBitmap.MaxRetainedImageBytes || Bitmap.IsRecording)
            return;

        var content = Builder.ToDisplayList(new PhysicalSize(Bitmap.Width, Bitmap.Height));
        if (_stack.Exists(entry => entry.Layer is { IsDrawn: false }))
        {
            _layerBuilder = new DisplayListBuilder();
            _layerImages = default;
            Bitmap.ForgetCountedImages();
            return;
        }

        var bytes = _layerImages.Bytes;
        var images = new DisplayListBuilder();
        var isReplaced = false;
        _layerImages.Bytes = 0;
        try
        {
            // The filter of a layer applies in the coordinates of its transformation matrix: the image can be rotated or scaled
            // (the precision is the one of the canvas: with the one of the page, a copy of each image would use twice its memory)
            var sampling = _stack.Exists(entry => entry.Layer?.Filters is not null) ? ImageSampling.Smooth : ImageSampling.Pixelated;
            isReplaced = GetVisibleLayerAreas().TrueForAll(area =>
            {
                if (Rasterize(area, builder => builder.AddList(content), sampling, hasCanvasPrecision: true) is not { } image)
                    return false;

                images.AddList(image);
                return true;
            });
        }
        finally
        {
            if (!isReplaced)
            {
                _layerImages.Bytes = bytes;
            }

            // The drawings are not replaced again before new ones use as much memory
            _layerImages.FlushedBytes = _layerImages.Bytes;
        }

        if (isReplaced)
        {
            _layerBuilder = images;
            Bitmap.ForgetCountedImages();
        }
    }

    /// <summary>
    /// Returns the areas of the drawings of the innermost open layer that can be visible: the filters and the shadows of the open
    /// layers move the drawings outside of the canvas into it. They cover whole pixels and do not overlap, and the space between
    /// the canvas and the source of a far shadow is not in them.
    /// </summary>
    private List<PhysicalRect> GetVisibleLayerAreas()
    {
        List<PhysicalRect> areas = [new PhysicalRect(0, 0, Bitmap.Width, Bitmap.Height)];
        var state = _state;
        try
        {
            foreach (var entry in _stack)
            {
                if (entry.Layer is not { } layer)
                    continue;

                // (the filters depend on the font of the state)
                _state = entry.State;
                if (ShadowsAreDrawn)
                {
                    var reach = Math.Ceiling(_state.ShadowBlur * 1.5) + 1;
                    AddMovedAreas(new PhysicalOffset(-_state.ShadowOffsetX, -_state.ShadowOffsetY), reach);
                }

                ApplyFilters(GetFilters());
                if (layer.Filters is not null && Invert(_state.Transform) is { } inverse)
                {
                    var transform = _state.Transform;
                    Replace(area => MapBounds(inverse, area));
                    ApplyFilters(layer.Filters);
                    Replace(area => MapBounds(transform, area));
                }

                MergeAreas();
            }
        }
        finally
        {
            _state = state;
        }

        return areas;

        void Replace(Func<PhysicalRect, PhysicalRect> replace) => areas = areas.ConvertAll(area => replace(area));

        void AddMovedAreas(PhysicalOffset offset, double reach)
            => areas.AddRange(areas.ConvertAll(area => area.Translate(offset).Expand(new Sides<double>(reach, reach, reach, reach))));

        void ApplyFilters(DisplayFilter[]? filters)
        {
            for (var i = (filters?.Length ?? 0) - 1; i >= 0; i--)
            {
                switch (filters![i])
                {
                    case FilterGraph graph:
                        // An SVG filter reads the drawings in its region only
                        areas = [graph.Region];
                        break;

                    case DropShadowFilter { ShadowOnly: false } shadow:
                        AddMovedAreas(-shadow.Offset, 3 * Math.Abs(shadow.Deviation));
                        break;

                    case var filter:
                        Replace(area => GetSourceArea([filter], area) ?? area);
                        break;
                }

                MergeAreas();
            }
        }

        // The areas that share a pixel are merged (their drawings would be drawn twice), and all of them when there are too many
        void MergeAreas()
        {
            var merged = new List<PhysicalRect>(areas.Count);
            foreach (var area in areas)
            {
                var x = Math.Floor(area.Left);
                var y = Math.Floor(area.Top);
                var union = new PhysicalRect(x, y, Math.Ceiling(area.Right) - x, Math.Ceiling(area.Bottom) - y);

                // (the union can overlap an area that did not overlap the merged one)
                while (merged.FindIndex(other => other.Left < union.Right && union.Left < other.Right && other.Top < union.Bottom && union.Top < other.Bottom) is >= 0 and var index)
                {
                    union = union.Union(merged[index]);
                    merged.RemoveAt(index);
                }

                merged.Add(union);
            }

            areas = merged.Count <= 8 ? merged : [merged.Aggregate((first, second) => first.Union(second))];
        }
    }

    /// <summary>Closes the open layers (and the states saved in them), as <see cref="EndLayer"/> does, e.g. at the end of a paint callback.</summary>
    internal void EndLayers()
    {
        while (HasOpenLayers)
        {
            while (_stack[^1].Layer is null)
            {
                Restore();
            }

            EndLayer();
        }
    }

    /// <summary>Throws an <c>InvalidStateError</c> when a layer is open: the pixels of the canvas cannot be read or replaced.</summary>
    internal void ThrowIfLayersAreOpen()
    {
        if (HasOpenLayers)
            throw new DomException("The pixels of the canvas cannot be accessed while a layer is open", "InvalidStateError");
    }

    /// <summary>An entry of the stack of drawing states: a state saved by <see cref="Save"/>, or by <see cref="BeginLayer"/> with its layer.</summary>
    private readonly record struct StackEntry(DrawingState State, CanvasLayer? Layer);

    /// <summary>A layer opened by <see cref="BeginLayer"/>.</summary>
    /// <param name="ParentBuilder">The display list of the parent layer, or null for the bitmap.</param>
    /// <param name="ParentImages">The images that the drawings of the parent layer draw.</param>
    /// <param name="Filters">The filters of the layer, applied in the coordinates of its transformation matrix before the filters of the state, or null.</param>
    /// <param name="IsDrawn">Whether the layer is drawn: false when it was opened with a non-invertible transformation matrix.</param>
    private sealed record CanvasLayer(DisplayListBuilder? ParentBuilder, RetainedLayerImages ParentImages, DisplayFilter[]? Filters, bool IsDrawn);

    /// <summary>The images that the drawings of a layer keep in memory.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct RetainedLayerImages
    {
        /// <summary>The bytes of the images.</summary>
        public long Bytes;

        /// <summary>The value of <see cref="Bytes"/> after the drawings were last replaced by an image of them.</summary>
        public long FlushedBytes;
    }
}

/// <summary>The options of <see cref="CanvasRenderingContext2DBase.BeginLayer"/> (https://github.com/whatwg/html/pull/9537).</summary>
/// <seealso href="https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal"/>
[IdlInterface("BeginLayerOptions", "https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal")]
public sealed class BeginLayerOptions
{
    /// <summary>
    /// Gets the filter of the layer: a string is a CSS filter (as <see cref="CanvasRenderingContext2DBase.Filter"/>; an
    /// invalid value is no filter), another value is a <see cref="CanvasFilter"/> or the description of one (see
    /// <see cref="CanvasFilter(object)"/>).
    /// </summary>
    /// <seealso href="https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal"/>
    [IdlMember("filter", "https://github.com/fserb/canvas2D/blob/master/spec/layers.md#proposal")]
    public object? Filter { get; init; }
}
