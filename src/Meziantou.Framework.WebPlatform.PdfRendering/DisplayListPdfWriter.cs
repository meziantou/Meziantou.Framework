using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>
/// Writes a <see cref="DisplayList"/> into a PDF content stream (a page, a form XObject, a tiling pattern). The state
/// operations of the display list map to the graphics state of PDF: a save is <c>q</c>, its restore <c>Q</c>, a transform
/// <c>cm</c>, a clip <c>W n</c>, a layer a transparency group (a form XObject drawn with the opacity and the blend mode of
/// the layer). The coordinates of the items are the coordinates of the content stream: the CSS px of a page are mapped to its
/// points by the first transform of the page.
/// </summary>
/// <remarks>
/// What PDF cannot draw is rasterized (<see cref="Rasterize"/>): the blurred shapes (the shadows), the layers with filters,
/// with compositing operators other than source-over (masks) or containing such drawings, the 3D transforms, the conic
/// gradients and the color glyphs that no font of PDF shows with their colors.
/// </remarks>
internal sealed partial class DisplayListPdfWriter
{
    private readonly PdfDocumentWriter _owner;
    private readonly PdfContentBuilder _builder;

    /// <summary>The page whose content is marked with the structure elements and the artifacts of the document, or null when the content is not marked.</summary>
    private readonly PdfPage? _taggedPage;
    private DisplayList _list = DisplayList.Empty;
    private DisplayListScopes _scopes = DisplayListScopes.Empty;
    private int _index;

    /// <summary>The number of saves (and layers) that are not restored: a restore at the depth 0 is ignored.</summary>
    private int _depth;

    // The states saved, then the current one: a state is large, and it is changed in place instead of being copied
    private WriterState[] _states = new WriterState[4];
    private int _stateIndex;

    // The marked-content sequence of the content being written (tagged pages only)
    private bool _markedContentOpen;
    private PdfStructureElement? _markedElement;
    private PdfArtifactType _markedArtifact;
    private long _markedPosition;

    /// <param name="owner">The document being written: its caches and its structure.</param>
    /// <param name="builder">The builder of the content stream.</param>
    /// <param name="state">The transforms and the clip at the start of the content stream.</param>
    /// <param name="taggedPage">The page the content is painted on, when it is marked with the structure elements and the artifacts of the document (the content of a page or of a group), or null.</param>
    public DisplayListPdfWriter(PdfDocumentWriter owner, PdfContentBuilder builder, WriterState state, PdfPage? taggedPage)
    {
        _owner = owner;
        _builder = builder;
        _states[0] = state with { Paint = default };
        _taggedPage = taggedPage;
    }

    /// <summary>The current state. The reference is not valid anymore once the state is saved or restored.</summary>
    private ref WriterState State => ref _states[_stateIndex];

    /// <summary>The first drawing item the writer wrote: a group without any is not drawn.</summary>
    private DisplayItem? FirstDrawItem { get; set; }

    /// <summary>Writes a whole display list.</summary>
    public void Write(DisplayList displayList)
    {
        _list = displayList;
        _scopes = new DisplayListScopes(displayList);
        _index = 0;
        _depth = 0;
        RunScope();
        CloseMarkedContent();
    }

    /// <summary>Writes the items of a scope of a display list, from an index to the restore that ends the scope (consumed).</summary>
    /// <param name="displayList">The display list.</param>
    /// <param name="scopes">The scopes of the display list.</param>
    /// <param name="index">The index of the first item of the scope.</param>
    /// <returns>The index after the restore.</returns>
    private int WriteScope(DisplayList displayList, DisplayListScopes scopes, int index)
    {
        _list = displayList;
        _scopes = scopes;
        _index = index;
        _depth = 1;
        RunScope();
        CloseMarkedContent();
        return _index;
    }

    /// <summary>Writes a single item (a shape filled with a shader in a tile).</summary>
    public void WriteItem(DisplayItem item)
    {
        DrawItem(item);
        CloseMarkedContent();
    }

    private void RunScope()
    {
        // Each save and each layer nests a scope: the depth comes from the document. The writers are only used by the thread
        // that writes, and the current thread waits
        if (!StackGuard.HasSufficientStack)
        {
            StackGuard.RunOnNewStack(() =>
            {
                RunScope();
                return true;
            });
            return;
        }

        var items = _list.Items;
        var rowEnd = -1;
        while (_index < items.Length)
        {
            _owner.InterruptCheck?.Invoke();
            if (_index == rowEnd)
            {
                EndRow();
                rowEnd = -1;
            }

            if (!_isInRow && FindRow(_index) is { } row)
            {
                BeginRow(row.Y);
                rowEnd = row.End;
            }

            var item = items[_index++];
            switch (item)
            {
                case RestoreItem:
                    // A display list is balanced; a restore of the state of the caller is ignored
                    if (_depth > 0)
                        return;

                    break;

                case SaveItem save:
                    CloseMarkedContent();
                    SaveState();
                    State.ImageSource = _owner.Structure.GetImageSource(save, State.ImageSource);
                    _depth++;
                    RunScope();
                    _depth--;
                    CloseMarkedContent();
                    RestoreState();
                    break;

                case SaveLayerItem layer:
                    CloseMarkedContent();
                    _depth++;
                    WriteLayer(layer, _index - 1);
                    _depth--;
                    break;

                case TransformItem transform:
                    ApplyTransform(transform);
                    break;

                case ClipRectItem clip:
                    ClipRect(clip.Rect);
                    break;

                case ClipRoundedRectItem clip:
                    if (clip.Rect.IsRect)
                    {
                        ClipRect(clip.Rect.Rect);
                    }
                    else
                    {
                        ClipPath(DisplayPath.FromFittedRoundedRect(clip.Rect), FillRule.NonZero);
                    }

                    break;

                case ClipPathItem clip:
                    if (clip.Path.TryGetRect(out var clipRect))
                    {
                        ClipRect(clipRect);
                    }
                    else
                    {
                        ClipPath(clip.Path, clip.Path.FillRule);
                    }

                    break;

                default:
                    FirstDrawItem ??= item;
                    DrawItem(item);
                    break;
            }
        }

        if (rowEnd >= 0)
        {
            EndRow();
        }
    }

    private void SaveState()
    {
        _builder.SaveGraphicsState();
        if (_stateIndex + 1 == _states.Length)
        {
            Array.Resize(ref _states, _states.Length * 2);
        }

        _states[_stateIndex + 1] = _states[_stateIndex];
        _stateIndex++;
    }

    private void RestoreState()
    {
        _builder.RestoreGraphicsState();
        if (_stateIndex == 0)
            throw new InvalidOperationException("The state was not saved");

        _stateIndex--;
    }

    /// <summary>Skips the rest of the current scope, up to the restore that ends it (which is not consumed).</summary>
    private void SkipScope()
    {
        _index = FindScopeEnd(_index);
    }

    /// <summary>Returns the index of the restore that ends the scope that contains an index (the end of the list at the depth 0).</summary>
    private int FindScopeEnd(int index)
    {
        if (_depth == 0)
            return _list.Count;

        var items = _list.Items;
        var depth = 0;
        for (var i = index; i < items.Length; i++)
        {
            switch (items[i])
            {
                case SaveItem or SaveLayerItem:
                    depth++;
                    break;

                case RestoreItem:
                    if (depth == 0)
                        return i;

                    depth--;
                    break;
            }
        }

        return items.Length;
    }

    private void ApplyTransform(TransformItem item)
    {
        var matrix = item.Matrix;
        if (matrix.Matrix3d is { } matrix3d)
        {
            if (!matrix3d.AsSpan().ContainsAnyExcept(0) || matrix3d.Any(value => !double.IsFinite(value)))
            {
                SkipScope();
                return;
            }

            // PDF has no 3D transform: the rest of the scope is rasterized with it
            CloseMarkedContent();
            var end = FindScopeEnd(_index);
            var items = new List<DisplayItem>(end - _index + 1) { item };
            items.AddRange(_list.Items[_index..end]);
            _index = end;
            RasterizeScope(items);
            return;
        }

        if (matrix == DisplayMatrix.Identity)
            return;

        // The browsers draw nothing with a transform that is not invertible
        if (!PdfGeometry.IsInvertible(matrix))
        {
            SkipScope();
            return;
        }

        _builder.Transform(PdfGeometry.ToPdf(matrix));
        State.ToStream = State.ToStream.PreConcat(matrix);
        State.ToPage = State.ToPage.PreConcat(matrix);
    }

    private void ClipRect(PhysicalRect rect)
    {
        if (!(rect.Width > 0) || !(rect.Height > 0))
        {
            SkipScope();
            return;
        }

        CloseMarkedContent();
        WriteRectangle(rect);
        _builder.Clip().EndPath();
        IntersectClip(rect);
    }

    private void ClipPath(DisplayPath path, FillRule fillRule)
    {
        if (path.IsEmpty)
        {
            SkipScope();
            return;
        }

        CloseMarkedContent();
        WritePath(path);
        _builder.Clip(ToPdf(fillRule)).EndPath();
        IntersectClip(path.GetBounds());
    }

    private void IntersectClip(PhysicalRect localBounds)
    {
        var clip = PdfGeometry.Intersect(State.Clip, PdfGeometry.Transform(State.ToPage, localBounds));
        State.Clip = clip;
        if (clip.IsEmpty)
        {
            SkipScope();
        }
    }

    /// <summary>Returns the clip in the coordinates of the items (the bounds of the clip of the page, transformed back).</summary>
    private PhysicalRect? GetLocalClip()
    {
        if (PdfGeometry.Invert(State.ToPage) is not { } inverse)
            return null;

        return PdfGeometry.Transform(inverse, State.Clip);
    }

    /// <summary>
    /// Writes a layer: a transparency group when it has an opacity or a blend mode, or when its drawings blend (the group
    /// is isolated); a save and a restore otherwise. A layer that PDF cannot composite is rasterized.
    /// </summary>
    private void WriteLayer(SaveLayerItem layer, int start)
    {
        var end = _scopes.GetEnd(start);
        if (NeedsRasterization(layer, start))
        {
            _index = end;
            var items = _list.Items[start..end].ToArray();
            RasterizeScope(items);
            return;
        }

        var opacity = double.IsNaN(layer.Opacity) ? 1 : Math.Clamp(layer.Opacity, 0, 1);
        if (opacity == 0)
        {
            _index = end;
            return;
        }

        if (opacity >= 1 && layer.BlendMode == BlendMode.Normal && !_scopes.HasBlendedDrawings(start))
        {
            SaveState();
            RunScope();
            CloseMarkedContent();
            RestoreState();
            return;
        }

        if (GetLocalClip() is not { } bounds)
        {
            _index = end;
            return;
        }

        if (layer.Bounds is { } layerBounds)
        {
            bounds = PdfGeometry.Intersect(bounds, PdfGeometry.Inflate(layerBounds, 1));
        }

        if (bounds.IsEmpty)
        {
            _index = end;
            return;
        }

        var form = _owner.Pdf.CreateForm(ToPdfRectangle(bounds), matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Rgb, Isolated = true });

        // The content of the group is marked in the group (14.7.5.2.2), which is drawn outside of any marked content: it can
        // have several structure elements
        CloseMarkedContent();
        var formBuilder = _taggedPage is null ? form.CreateContentBuilder() : form.CreateContentBuilder(_taggedPage);
        var writer = new DisplayListPdfWriter(_owner, formBuilder, State with { ToStream = DisplayMatrix.Identity }, _taggedPage);
        _index = writer.WriteScope(_list, _scopes, start + 1);
        if (writer.FirstDrawItem is not { } first)
            return;

        FirstDrawItem ??= first;
        SaveState();
        _builder.SetGraphicsState(_owner.GetGraphicsState(opacity, ToPdf(layer.BlendMode)));
        _builder.DrawForm(form);
        RestoreState();
    }

    /// <summary>
    /// Whether a layer is rasterized: it has filters or backdrop filters, it is composited with a Porter-Duff operator, or
    /// its drawings are (e.g. a mask drawn with destination-in).
    /// </summary>
    private bool NeedsRasterization(SaveLayerItem layer, int start)
        => layer.Filters is { Length: > 0 } || layer.BackdropFilters is { Length: > 0 } || DisplayListScopes.IsPorterDuff(layer.BlendMode) || _scopes.HasPorterDuffDrawings(start);

    /// <summary>
    /// Draws the items of a scope (a balanced sequence of the display list) as an image. The image is the content of the
    /// first figure of the scope, else an artifact; the texts of the scope are invisible texts over it, with their own
    /// structure elements.
    /// </summary>
    private void RasterizeScope(IReadOnlyList<DisplayItem> items)
    {
        var contents = GetContents(items);
        if (!Rasterize(items, GetPaintedBounds(items), MarkImage))
            return;

        FirstDrawItem ??= items[0];
        DrawInvisibleTexts(contents);

        void MarkImage()
        {
            foreach (var (item, _, _, imageSource) in contents)
            {
                if (item is not DrawGlyphsItem && _taggedPage is not null && _owner.Structure.GetContentElement(item, imageSource, out _) is not null)
                {
                    Mark(item, imageSource);
                    return;
                }
            }

            MarkArtifact(PdfArtifactType.Background);
        }
    }

    /// <summary>
    /// Returns a bound of what the items of a scope (a balanced sequence of the display list) paint, in the coordinates of the
    /// scope, or null when it is not known (an item paints the whole clip, a 3D transform puts a part of an item behind the
    /// viewer).
    /// </summary>
    private static PhysicalRect? GetPaintedBounds(IReadOnlyList<DisplayItem> items)
    {
        // The bounds of a scope are in the coordinates of its start: the filters of a layer apply in them
        var saved = new Stack<(DisplayMatrix Matrix, PhysicalRect? Clip, PhysicalRect? Bounds, SaveLayerItem? Layer)>();
        var (matrix, clip, bounds, layer) = (DisplayMatrix.Identity, (PhysicalRect?)null, (PhysicalRect?)null, (SaveLayerItem?)null);
        foreach (var item in items)
        {
            switch (item)
            {
                case SaveItem or SaveLayerItem:
                    saved.Push((matrix, clip, bounds, layer));
                    (matrix, clip, bounds, layer) = (DisplayMatrix.Identity, null, null, item as SaveLayerItem);

                    // The backdrop can be a content of the scope, which the filters of the backdrop move in its area
                    if (layer?.BackdropFilters is { Length: > 0 } && !TryAdd(layer.BackdropClip?.Rect))
                        return null;

                    break;

                case RestoreItem:
                    if (saved.Count == 0)
                        break;

                    var scope = bounds;
                    var filters = layer?.Filters;
                    (matrix, clip, bounds, layer) = saved.Pop();

                    // An SVG filter can paint its whole region without any drawing (a flood)
                    if (filters is { Length: > 0 })
                    {
                        scope = DisplayFilter.GetReach(filters, scope ?? PhysicalRect.Empty);
                        if (scope is null)
                            return null;
                    }

                    if (scope is not null && !TryAdd(scope))
                        return null;

                    break;

                case TransformItem transform:
                    matrix = matrix.PreConcat(transform.Matrix);
                    break;

                case ClipRectItem clipRect:
                    Clip(clipRect.Rect);
                    break;

                case ClipRoundedRectItem clipRect:
                    Clip(clipRect.Rect.Rect);
                    break;

                case ClipPathItem clipPath:
                    Clip(clipPath.Path.GetBounds());
                    break;

                default:
                    var itemBounds = PdfGeometry.GetBounds(item);
                    if (item is DrawGlyphsItem glyphs && itemBounds is { } glyphBounds)
                    {
                        // The bounds of the glyphs are estimated: their ink can overhang their advances
                        itemBounds = PdfGeometry.Inflate(glyphBounds, glyphs.Run.Font.Size);
                    }

                    if (!TryAdd(itemBounds))
                        return null;

                    break;
            }
        }

        return bounds ?? PhysicalRect.Empty;

        bool TryAdd(PhysicalRect? rect)
        {
            if (rect is not { } area || PdfGeometry.TryTransform(matrix, area) is not { } transformed)
                return false;

            if (clip is { } current)
            {
                transformed = PdfGeometry.Intersect(transformed, current);
            }

            if (transformed != PhysicalRect.Empty)
            {
                bounds = bounds is { } other ? other.Union(transformed) : transformed;
            }

            return true;
        }

        void Clip(PhysicalRect rect)
        {
            // The bounds of an area that a 3D transform puts partly behind the viewer are unknown: it does not clip
            if (PdfGeometry.TryTransform(matrix, rect) is { } area)
            {
                clip = clip is { } current ? PdfGeometry.Intersect(current, area) : area;
            }
        }
    }

    /// <summary>
    /// Returns the drawing items of a scope that show something, with their transform to the coordinates of the scope, the
    /// bounds of the clips of the scope they are in (in the same coordinates) and the node whose image they are a part of: the
    /// drawings of the masks, of the groups that are transparent and of the clips that are empty are left out.
    /// </summary>
    private List<(DisplayItem Item, DisplayMatrix Matrix, PhysicalRect? Clip, Node? ImageSource)> GetContents(IReadOnlyList<DisplayItem> items)
    {
        var result = new List<(DisplayItem Item, DisplayMatrix Matrix, PhysicalRect? Clip, Node? ImageSource)>();
        var saved = new Stack<(DisplayMatrix Matrix, PhysicalRect? Clip, Node? ImageSource, bool IsHidden)>();
        var (matrix, clip, imageSource, isHidden) = (DisplayMatrix.Identity, (PhysicalRect?)null, State.ImageSource, false);
        foreach (var item in items)
        {
            switch (item)
            {
                case SaveItem save:
                    saved.Push((matrix, clip, imageSource, isHidden));
                    imageSource = _owner.Structure.GetImageSource(save, imageSource);
                    break;

                case SaveLayerItem layer:
                    saved.Push((matrix, clip, imageSource, isHidden));
                    isHidden |= layer.Opacity <= 0 || PdfGeometry.IsMask(layer.BlendMode);
                    break;

                case RestoreItem:
                    if (saved.Count > 0)
                    {
                        (matrix, clip, imageSource, isHidden) = saved.Pop();
                    }

                    break;

                case TransformItem transform:
                    matrix = matrix.PreConcat(transform.Matrix);
                    break;

                case ClipRectItem clipRect:
                    Clip(clipRect.Rect);
                    break;

                case ClipRoundedRectItem clipRect:
                    Clip(clipRect.Rect.Rect);
                    break;

                case ClipPathItem clipPath:
                    Clip(clipPath.Path.GetBounds());
                    break;

                default:
                    if (!isHidden)
                    {
                        result.Add((item, matrix, clip, imageSource));
                    }

                    break;
            }
        }

        return result;

        void Clip(PhysicalRect rect)
        {
            if (!(rect.Width > 0) || !(rect.Height > 0))
            {
                isHidden = true;
                return;
            }

            // The bounds of an area that a 3D transform puts partly behind the viewer are unknown: it does not clip
            if (PdfGeometry.TryTransform(matrix, rect) is not { } bounds)
                return;

            clip = clip is { } current ? PdfGeometry.Intersect(current, bounds) : bounds;
            isHidden |= clip.Value.IsEmpty;
        }
    }

    /// <summary>
    /// Starts the marked-content sequence of the structure element or of the artifact an item belongs to (on a tagged page):
    /// the consecutive items of a structure element are one sequence, unless other content of the element is between them in
    /// the document (a positioned element is painted after the text around it).
    /// </summary>
    private void Mark(DisplayItem item) => Mark(item, State.ImageSource);

    private void Mark(DisplayItem item, Node? imageSource)
    {
        if (_taggedPage is null)
            return;

        var element = _owner.Structure.GetContentElement(item, imageSource, out var artifact);
        Mark(element, artifact, element is null ? 0 : _owner.Structure.GetPosition(item, imageSource));
    }

    private void MarkArtifact(PdfArtifactType artifact)
    {
        if (_taggedPage is not null)
        {
            Mark(element: null, artifact, position: 0);
        }
    }

    private void Mark(PdfStructureElement? element, PdfArtifactType artifact, long position)
    {
        if (_markedContentOpen && element == _markedElement && (element is null ? artifact == _markedArtifact : _owner.Structure.IsContinuous(element, _markedPosition, position)))
        {
            _markedPosition = position;
            return;
        }

        CloseMarkedContent();
        if (element is not null)
        {
            _builder.BeginStructureElement(element);
            _owner.Structure.AddContent(element, position);
        }
        else
        {
            _builder.BeginArtifact(artifact);
        }

        _markedContentOpen = true;
        _markedElement = element;
        _markedArtifact = artifact;
        _markedPosition = position;
    }

    private void CloseMarkedContent()
    {
        if (!_markedContentOpen)
            return;

        _builder.EndMarkedContent();
        _markedContentOpen = false;
        _markedElement = null;
    }

    private void DrawItem(DisplayItem item)
    {
        var paint = PdfGeometry.GetPaint(item);
        if (paint is { BlurSigma: > 0 and var sigma } && double.IsFinite(sigma))
        {
            // A blurred shape (a shadow) is an image
            MarkArtifact(PdfArtifactType.Background);
            Rasterize([item], PdfGeometry.GetBounds(item));
            return;
        }

        if (paint is { Shader: { } shader } && !CanPaint(shader))
        {
            Mark(item);
            Rasterize([item], PdfGeometry.GetBounds(item));
            DrawInvisibleTexts([(item, DisplayMatrix.Identity, null, State.ImageSource)]);
            return;
        }

        switch (item)
        {
            case DrawPaintItem draw:
                if (GetLocalClip() is { } clip)
                {
                    FillShape(draw.Paint, clip, clip, static (writer, rect) => writer.WriteRectangle(rect), PdfFillRule.NonZero, item);
                }

                break;

            case DrawRectItem draw:
                if (draw.Paint.Style == PaintStyle.Fill)
                {
                    if (draw.Rect.Width > 0 && draw.Rect.Height > 0)
                    {
                        FillShape(draw.Paint, draw.Rect, draw.Rect, static (writer, rect) => writer.WriteRectangle(rect), PdfFillRule.NonZero, item);
                    }
                }
                else if (draw.Rect.Width != 0 || draw.Rect.Height != 0)
                {
                    StrokeShape(draw.Paint, draw.Paint.Stroke ?? new StrokeStyle(1), PdfGeometry.GetBounds(item), draw.Rect, static (writer, rect) => writer.WriteOutline(rect), item);
                }

                break;

            case DrawRoundedRectItem draw:
                if (draw.Rect.IsRect && draw.Paint.Style == PaintStyle.Fill)
                {
                    var rect = draw.Rect.Rect;
                    if (rect.Width > 0 && rect.Height > 0)
                    {
                        FillShape(draw.Paint, rect, rect, static (writer, rect) => writer.WriteRectangle(rect), PdfFillRule.NonZero, item);
                    }
                }
                else
                {
                    DrawPath(DisplayPath.FromFittedRoundedRect(draw.Rect), draw.Paint, item);
                }

                break;

            case DrawRingItem draw:
            {
                // The area between the two contours: the inner contour is a hole of the outer one
                var outer = DisplayPath.FromFittedRoundedRect(draw.Outer);
                var inner = DisplayPath.FromFittedRoundedRect(draw.Inner);
                FillShape(draw.Paint, draw.Outer.Rect, (outer, inner), static (writer, paths) =>
                {
                    writer.WritePath(paths.outer);
                    writer.WritePath(paths.inner);
                }, PdfFillRule.EvenOdd, item);
                break;
            }

            case DrawPathItem draw:
                DrawPath(draw.Path, draw.Paint, item);
                break;

            case DrawLineItem draw:
            {
                // A line is always stroked (a hairline for a paint that is not a stroke)
                var stroke = draw.Paint.Style == PaintStyle.Stroke ? draw.Paint.Stroke ?? new StrokeStyle(1) : new StrokeStyle(0);
                StrokeShape(draw.Paint, stroke, PdfGeometry.GetBounds(item), draw, static (writer, line) => writer._builder.MoveTo(line.Start.X, line.Start.Y - writer._originY).LineTo(line.End.X, line.End.Y - writer._originY), item);
                break;
            }

            case DrawGlyphsItem draw:
                DrawGlyphs(draw);
                break;

            case DrawImageItem draw:
                DrawImage(draw);
                break;
        }
    }

    private void DrawPath(DisplayPath path, DisplayPaint paint, DisplayItem item)
    {
        if (path.IsEmpty)
            return;

        if (paint.Style == PaintStyle.Stroke)
        {
            StrokeShape(paint, paint.Stroke ?? new StrokeStyle(1), PdfGeometry.GetBounds(item), path, static (writer, path) => writer.WritePath(path), item);
            return;
        }

        FillShape(paint, path.GetBounds(), path, static (writer, path) => writer.WritePath(path), ToPdf(path.FillRule), item);
    }

    private void FillShape<T>(DisplayPaint paint, PhysicalRect bounds, T shape, Action<DisplayListPdfWriter, T> writePath, PdfFillRule fillRule, DisplayItem item)
    {
        Mark(item);
        if (!BeginPaint(paint, fill: true, stroke: false, bounds, out var restore))
            return;

        writePath(this, shape);
        _builder.Fill(fillRule);
        if (restore)
        {
            RestoreState();
        }
    }

    private void StrokeShape<T>(DisplayPaint paint, StrokeStyle stroke, PhysicalRect? bounds, T shape, Action<DisplayListPdfWriter, T> writePath, DisplayItem item)
    {
        Mark(item);
        if (!BeginPaint(paint, fill: false, stroke: true, bounds, out var restore))
            return;

        if (!restore)
        {
            SaveState();
        }

        SetStroke(stroke);
        writePath(this, shape);
        _builder.Stroke();
        RestoreState();
    }

    private void SetStroke(StrokeStyle stroke)
    {
        var width = double.IsFinite(stroke.Width) && stroke.Width > 0 ? stroke.Width : 0;
        _builder.SetLineWidth(width)
            .SetLineCap(stroke.Cap switch
            {
                LineCap.Round => PdfLineCap.Round,
                LineCap.Square => PdfLineCap.ProjectingSquare,
                _ => PdfLineCap.Butt,
            })
            .SetLineJoin(stroke.Join switch
            {
                LineJoin.Round => PdfLineJoin.Round,
                LineJoin.Bevel => PdfLineJoin.Bevel,
                _ => PdfLineJoin.Miter,
            })
            .SetMiterLimit(double.IsFinite(stroke.MiterLimit) ? Math.Max(1, stroke.MiterLimit) : 4);

        if (stroke.Dashes is { Length: > 0 } dashes && dashes.All(value => double.IsFinite(value) && value >= 0) && dashes.Sum() > 0)
        {
            _builder.SetDashPattern(dashes, double.IsFinite(stroke.DashOffset) ? stroke.DashOffset : 0);
        }
    }

    /// <summary>Writes the sides of a rectangle that is stroked, whose width or height can be 0.</summary>
    private void WriteOutline(PhysicalRect rect) => _builder.MoveTo(rect.Left, rect.Top - _originY).LineTo(rect.Right, rect.Top - _originY).LineTo(rect.Right, rect.Bottom - _originY).LineTo(rect.Left, rect.Bottom - _originY).ClosePath();

    private void WriteRectangle(PhysicalRect rect) => _builder.Rectangle(rect.X, rect.Y - _originY, rect.Width, rect.Height);

    /// <summary>Writes the subpaths of a path (the quadratic curves become cubic curves).</summary>
    private void WritePath(DisplayPath path)
    {
        var points = path.Points;
        var index = 0;
        var current = new PhysicalOffset(0, 0);
        var start = current;
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    current = start = points[index++];
                    _builder.MoveTo(current.X, current.Y - _originY);
                    break;

                case PathVerb.LineTo:
                    current = points[index++];
                    _builder.LineTo(current.X, current.Y - _originY);
                    break;

                case PathVerb.QuadTo:
                {
                    var control = points[index];
                    var end = points[index + 1];
                    index += 2;
                    _builder.CurveTo(
                        current.X + (2d / 3 * (control.X - current.X)),
                        current.Y + (2d / 3 * (control.Y - current.Y)) - _originY,
                        end.X + (2d / 3 * (control.X - end.X)),
                        end.Y + (2d / 3 * (control.Y - end.Y)) - _originY,
                        end.X,
                        end.Y - _originY);
                    current = end;
                    break;
                }

                case PathVerb.CubicTo:
                    _builder.CurveTo(points[index].X, points[index].Y - _originY, points[index + 1].X, points[index + 1].Y - _originY, points[index + 2].X, points[index + 2].Y - _originY);
                    current = points[index + 2];
                    index += 3;
                    break;

                case PathVerb.Close:
                    _builder.ClosePath();
                    current = start;
                    break;
            }
        }
    }

    private static PdfFillRule ToPdf(FillRule fillRule) => fillRule == FillRule.EvenOdd ? PdfFillRule.EvenOdd : PdfFillRule.NonZero;

    private static PdfRectangle ToPdfRectangle(PhysicalRect rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);

    /// <summary>The blend mode of PDF of a blend mode (the Porter-Duff operators are rasterized).</summary>
    internal static PdfBlendMode ToPdf(BlendMode mode) => mode switch
    {
        BlendMode.Multiply => PdfBlendMode.Multiply,
        BlendMode.Screen => PdfBlendMode.Screen,
        BlendMode.Overlay => PdfBlendMode.Overlay,
        BlendMode.Darken => PdfBlendMode.Darken,
        BlendMode.Lighten => PdfBlendMode.Lighten,
        BlendMode.ColorDodge => PdfBlendMode.ColorDodge,
        BlendMode.ColorBurn => PdfBlendMode.ColorBurn,
        BlendMode.HardLight => PdfBlendMode.HardLight,
        BlendMode.SoftLight => PdfBlendMode.SoftLight,
        BlendMode.Difference => PdfBlendMode.Difference,
        BlendMode.Exclusion => PdfBlendMode.Exclusion,
        BlendMode.Hue => PdfBlendMode.Hue,
        BlendMode.Saturation => PdfBlendMode.Saturation,
        BlendMode.Color => PdfBlendMode.Color,
        BlendMode.Luminosity => PdfBlendMode.Luminosity,
        _ => PdfBlendMode.Normal,
    };
}

/// <summary>The state of a <see cref="DisplayListPdfWriter"/> that a save keeps.</summary>
/// <param name="ToStream">The transform from the coordinates of the items to the default space of the content stream (the space of the patterns).</param>
/// <param name="ToPage">The transform from the coordinates of the items to the CSS px of the page.</param>
/// <param name="PageMatrix">The transform from the CSS px of the page to its default space, in points.</param>
/// <param name="Clip">The bounds of the clip, in the CSS px of the page.</param>
/// <param name="ImageSource">The node whose image the items are a part of (see <see cref="PdfDocumentStructure.GetImageSource"/>), or null.</param>
/// <param name="Paint">The colors and the font of the graphics state of the content stream.</param>
internal record struct WriterState(DisplayMatrix ToStream, DisplayMatrix ToPage, DisplayMatrix PageMatrix, PhysicalRect Clip, Node? ImageSource = null, PaintState Paint = default)
{
    /// <summary>The transform from the coordinates of the items to the default space of the page.</summary>
    public readonly DisplayMatrix ToPageSpace => PageMatrix.PreConcat(ToPage);
}

/// <summary>The colors and the font that the content stream has set, which are not written again: a value is null when it is not known, or when it is a pattern.</summary>
internal readonly record struct PaintState(PdfColor? FillColor, PdfColor? StrokeColor, PdfFont? Font, double FontSize);
