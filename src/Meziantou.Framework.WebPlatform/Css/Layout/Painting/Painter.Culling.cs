using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The culling of the content outside of the viewport. The bounds of what each item of the painting order paints are computed once
// for a layout (see ViewportPaintOrder), and a painting of the viewport skips the items whose bounds do not intersect it. The bounds
// contain everything that the item can change: the shadows, the outlines, the ink of the glyphs, their decorations... The content whose
// extent is not known is always painted: in a 3D transform, an SVG filter, a border image, a border shape...
internal sealed partial class Painter
{
    /// <summary>
    /// The margin around the viewport, in CSS pixels and in device pixels: the antialiasing, the snapping of the boxes to the device
    /// pixels, and the last pixels of a document that is scaled down (an iframe in a transform, a screenshot at another device pixel
    /// ratio), which cover several CSS pixels.
    /// </summary>
    private const double CullingMargin = 64;

    /// <summary>The ink of a glyph is in this many ems around its origin, unless the box of the glyphs of the font is larger.</summary>
    private const double GlyphInkReach = 4;

    /// <summary>The painting order whose items outside of the viewport are not painted, or null when everything is painted.</summary>
    private ViewportPaintOrder? _viewportPaintOrder;

    /// <summary>The viewport with the margin, in the coordinates of the document, when the items outside of it are not painted.</summary>
    private PaintBounds _window;

    /// <summary>Whether the items that are being painted are the ones of <see cref="_viewportPaintOrder"/>, not the ones of a part of the document painted apart (e.g. a plane of a 3D rendering context).</summary>
    private bool _culls;

    /// <summary>
    /// Whether a rectangle in the coordinates of the document (see <see cref="Fragment.GetOffsetInRoot"/>) is outside of the viewport: a
    /// part of the content of an item that is painted (e.g. a cell of a table) can be skipped. In a transform or in a filter, it is
    /// never outside.
    /// </summary>
    private bool IsOutsideOfWindow(PhysicalRect rect)
        => _culls && _group.CanCull && (rect.Right < _window.Left || rect.Bottom < _window.Top || rect.X > _window.Right || rect.Y > _window.Bottom);

    /// <summary>
    /// Whether some items of a painting order must be painted although they are outside of the viewport: they are followed by
    /// something that is painted elsewhere (the caret, the collapsed borders of a table).
    /// </summary>
    private bool HasPendingPaint(List<PaintItem> items, int start, int end)
    {
        if (_caretAnchor is null && _pendingCollapsedBorders is not { Count: > 0 })
            return false;

        for (var i = start; i <= end; i++)
        {
            var item = items[i];
            if (item.Marker == PaintItemMarker.None && (ReferenceEquals(item.Fragment, _caretAnchor) || _pendingCollapsedBorders?.ContainsKey(item.Fragment) == true))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the painting order of the document with the bounds of its items: the one of the previous painting when only scroll
    /// positions changed since.
    /// </summary>
    private ViewportPaintOrder GetViewportPaintOrder(BoxFragment root)
    {
        if (_engine.ViewportPaintOrder is { } kept)
            return kept;

        var items = new List<PaintItem>(_engine.LastPaintOrderCount);
        _walkedAncestorCount += PaintOrder.Collect(root, items, markers: true, _engine.BoxTreeIndex);
        _engine.LastPaintOrderCount = items.Count;
        CollectIsolatedGroups(items);
        var order = new ViewportPaintOrder(items)
        {
            IsolatedGroups = _isolatedGroups,
            BackdropFilterAncestors = _backdropFilterAncestors,
            HasCssClips = _hasCssClips,
            EscapedStackingContexts = FindEscapedStackingContexts(items, ref _walkedAncestorCount),
        };

        new PaintBoundsBuilder(this, order).Compute();
        _engine.ViewportPaintOrder = order;
        return order;
    }

    /// <summary>Returns the distance that the shadows of a box can reach beyond it.</summary>
    private static double GetShadowReach(List<Shadow>? shadows)
    {
        var reach = 0d;
        foreach (var shadow in shadows ?? [])
        {
            if (!shadow.Inset && !shadow.Color.IsTransparent)
            {
                // (a blur reaches 3 standard deviations, half of its radius)
                reach = Math.Max(reach, Math.Max(Math.Abs(shadow.X), Math.Abs(shadow.Y)) + Math.Abs(shadow.Spread) + (2 * shadow.Blur) + 1);
            }
        }

        return reach;
    }

    /// <summary>
    /// Returns the distance that the filters of a style can move the pixels by, or infinity when it is not known (the filter region of
    /// an SVG filter can be painted without content).
    /// </summary>
    private static double GetFilterReach(ComputedStyle style)
    {
        var components = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(style.GetComputedValue("filter")));
        if (FilterEffects.Get(components, style, space: null) is not { } filters)
            return double.PositiveInfinity;

        var reach = 0d;
        foreach (var filter in filters)
        {
            reach += filter switch
            {
                BlurFilter blur => 4 * Math.Max(blur.DeviationX, blur.DeviationY),
                DropShadowFilter shadow => Math.Max(Math.Abs(shadow.Offset.X), Math.Abs(shadow.Offset.Y)) + (4 * shadow.Deviation),
                ColorMatrixFilter => 0,
                _ => double.PositiveInfinity,
            };
        }

        return reach + 1;
    }

    /// <summary>Computes the bounds of the items of a painting order.</summary>
    private sealed class PaintBoundsBuilder(Painter painter, ViewportPaintOrder order)
    {
        private readonly Dictionary<Fragment, FragmentSpaces> _spaces = new(order.Items.Count / 2, ReferenceEqualityComparer.Instance);
        private readonly List<Fragment> _walked = [];
        private readonly bool _mayHaveHighlights = painter._document.HasHighlights || painter._document.TargetTextRanges is { Count: > 0 } || painter._document.GetSelection()?.GetRenderedBoundaryPoints() is not null;

        // The last result of GetSpaces: the children of a box are often painted one after the other
        private Fragment? _lastFragment;
        private FragmentSpaces _lastSpaces;

        public void Compute()
        {
            var items = order.Items;
            var open = new List<OpenStackingContextBounds>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                switch (item.Marker)
                {
                    case PaintItemMarker.BeginStackingContext:
                        open.Add(Begin((BoxFragment)item.Fragment, i, open.Count > 0 && open[^1].HasFilter));
                        break;

                    case PaintItemMarker.EndStackingContext:
                    {
                        var context = open[^1];
                        open.RemoveAt(open.Count - 1);
                        var bounds = double.IsInfinity(context.Reach) ? PaintBounds.Unlimited : context.Bounds.Spread(context.Reach);

                        // (the stacking context of the root element paints the background of the canvas)
                        var isCulled = !context.IsRoot && !(open.Count > 0 && open[^1].HasFilter);
                        order.SetBounds(context.Index, i, isCulled ? bounds : PaintBounds.Unlimited, context.Space);
                        AddToStackingContext(open, bounds, context.Space, context.HasEscapedBoxes);
                        break;
                    }

                    case PaintItemMarker.None:
                    {
                        var (bounds, space) = GetBounds(item);

                        // An item in a filter is painted with the whole stacking context: the filter can move its pixels
                        order.SetBounds(i, i, open.Count > 0 && open[^1].HasFilter ? PaintBounds.Unlimited : bounds, space);
                        AddToStackingContext(open, bounds, space, hasEscapedBoxes: false);
                        break;
                    }
                }
            }
        }

        /// <param name="hasEscapedBoxes">Whether the bounds are unlimited because of a box that escapes its stacking context: the scroll containers that contain this stacking context do not clip the box either.</param>
        private void AddToStackingContext(List<OpenStackingContextBounds> open, in PaintBounds bounds, int space, bool hasEscapedBoxes)
        {
            if (open.Count > 0)
            {
                ref var context = ref CollectionsMarshal.AsSpan(open)[^1];
                var added = order.ToSpace(bounds, space, context.Space, out var isEscaped);
                context.HasEscapedBoxes |= isEscaped || hasEscapedBoxes;
                context.Bounds = context.HasEscapedBoxes ? PaintBounds.Unlimited : context.Bounds.Union(added);
            }
        }

        private OpenStackingContextBounds Begin(BoxFragment fragment, int index, bool isInFilter)
        {
            var spaces = GetSpaces(fragment);
            var box = fragment.Box;
            var isRoot = box.Kind == ContainerBoxKind.Viewport || (box.Style.IsRoot && box.PseudoElement is null);
            var hasFilter = isInFilter;
            var reach = 0d;
            if (box is { IsAnonymous: false } && box.Kind != ContainerBoxKind.Viewport)
            {
                if (FilterEffects.HasFilter(box.Style))
                {
                    hasFilter = true;
                    reach = GetFilterReach(box.Style) * GetScale(spaces.Own.Matrix);
                }

                hasFilter |= FilterEffects.HasFilter(box.Style, "backdrop-filter");
            }

            return new OpenStackingContextBounds { Index = index, Space = spaces.Own.MovingSpace, Bounds = PaintBounds.Empty, Reach = reach, HasFilter = hasFilter, IsRoot = isRoot };
        }

        /// <summary>Returns the longest distance that a transform can map a distance of 1 to.</summary>
        private static double GetScale(in DisplayMatrix m) => Math.Sqrt((m.A * m.A) + (m.B * m.B) + (m.C * m.C) + (m.D * m.D));

        /// <summary>
        /// Returns the coordinates of a box and of its contents, computed from the ones of its parent. The ancestors are walked with a
        /// loop, not a recursion, so that deeply nested boxes do not overflow the stack.
        /// </summary>
        private FragmentSpaces GetSpaces(Fragment fragment)
        {
            if (ReferenceEquals(fragment, _lastFragment))
                return _lastSpaces;

            if (!_spaces.TryGetValue(fragment, out var spaces))
            {
                _walked.Clear();
                var hasParent = false;
                for (Fragment? current = fragment; current is not null; current = current.Parent)
                {
                    if (_spaces.TryGetValue(current, out spaces))
                    {
                        hasParent = true;
                        break;
                    }

                    _walked.Add(current);
                }

                if (!hasParent)
                {
                    spaces = new FragmentSpaces(CoordinateSpace.Document, CoordinateSpace.Document, PhysicalOffset.Zero);
                }

                for (var i = _walked.Count - 1; i >= 0; i--)
                {
                    spaces = GetSpaces(_walked[i], spaces);
                    _spaces.Add(_walked[i], spaces);
                }
            }

            _lastFragment = fragment;
            _lastSpaces = spaces;
            return spaces;
        }

        /// <summary>Returns the coordinates of the fragment of an item. The ones of the fragments without children (the texts) are not kept: they are used once.</summary>
        private FragmentSpaces GetSpacesOfItem(Fragment fragment)
            => fragment is { ChildrenSpan.Length: 0, Parent: { } parent } && !_spaces.ContainsKey(fragment) ? GetSpaces(fragment, GetSpaces(parent)) : GetSpaces(fragment);

        private FragmentSpaces GetSpaces(Fragment fragment, in FragmentSpaces parentSpaces)
        {
            var own = parentSpaces.Contents;
            var offset = parentSpaces.Offset + fragment.Offset;
            var isInViewport = fragment.Parent is { Parent: null };
            if (fragment.Parent is BoxFragment { ScrollState: { } parentScrollState })
            {
                if (!parentScrollState.IsViewport)
                {
                    offset -= parentScrollState.Offset;
                }
                else if (isInViewport && fragment is BoxFragment { Box.IsFixedToViewport: true } fixedBox)
                {
                    offset += parentScrollState.Offset;
                    own = own.Move(order.AddSpace(MovingSpaceKind.Fixed, fixedBox, own.MovingSpace, own.Matrix, own.Clip));
                }
            }

            if (fragment is not BoxFragment box)
                return new FragmentSpaces(own, own, offset);

            var isSticky = box.Box.Style.Layout.Position == PositionKind.Sticky && !box.Box.IsAnonymous;
            if (isSticky || painter._engine.HasAnchorScrollShift(box))
            {
                own = own.Move(order.AddSpace(MovingSpaceKind.Shifted, box, own.MovingSpace, own.Matrix, own.Clip));

                // The blocks split out of a sticky positioned inline box and the boxes positioned in it move with it, without
                // being in it
                order.DependsOnViewportScrollPosition |= isSticky && box.Box.IsInlineBox;
            }

            if (box.Box.Kind != ContainerBoxKind.Viewport && box.EstablishesStackingContext && !own.IsUnlimited)
            {
                if (LayoutTransforms.UsesPreserve3D(box.Box))
                {
                    own = CoordinateSpace.Unlimited;
                }
                else if (LayoutTransforms.GetMatrixWithPerspective(box) is { } matrix)
                {
                    var transform = DisplayMatrix.FromMatrix4x4(matrix);
                    if (transform.Matrix3d is not null)
                    {
                        own = CoordinateSpace.Unlimited;
                    }
                    else
                    {
                        // The transform is in the coordinates of the border box, whose position is snapped to the device pixels
                        own = own with
                        {
                            Matrix = own.Matrix.PreConcat(DisplayMatrix.Translation(offset.X, offset.Y)).PreConcat(transform).PreConcat(DisplayMatrix.Translation(-offset.X, -offset.Y)),
                            Error = own.Error + (GetScale(own.Matrix) * Math.Max(1, 1 / painter._devicePixelRatio)),
                        };
                    }
                }
            }

            var contents = own;
            if (box.Parent is null)
                return new FragmentSpaces(own, contents, offset);

            var isScrollContainer = box is { IsScrollContainer: true, ScrollState.IsViewport: false, ChildrenSpan.Length: > 0 };

            // The part of a line that text-overflow elides depends on the scroll position
            order.DependsOnScrollPositions |= isScrollContainer && (box.Box.Style.Layout.Overflow.TextOverflow.Elides || box.Box.IsTextControlInnerEditor || box.Box.Kind == ContainerBoxKind.Replaced);
            if (own.IsUnlimited)
                return new FragmentSpaces(own, contents, offset);

            if (box.ClipsOverflow)
            {
                contents = own with { Clip = own.Clip.Intersect(GetOverflowClip(box, own, offset)) };
            }

            if (isScrollContainer)
            {
                contents = contents.Move(order.AddSpace(MovingSpaceKind.Contents, box, contents.MovingSpace, contents.Matrix, contents.Clip));
            }

            return new FragmentSpaces(own, contents, offset);
        }

        /// <summary>Returns the overflow clip of a box in the coordinates of the document.</summary>
        private static PaintBounds GetOverflowClip(BoxFragment box, CoordinateSpace space, PhysicalOffset offset)
        {
            var clip = PaintBounds.FromRect(box.OverflowClipRect.Translate(offset));
            return space.ToDocument(new PaintBounds(
                box.ClipsOverflowX ? clip.Left : double.NegativeInfinity,
                box.ClipsOverflowY ? clip.Top : double.NegativeInfinity,
                box.ClipsOverflowX ? clip.Right : double.PositiveInfinity,
                box.ClipsOverflowY ? clip.Bottom : double.PositiveInfinity));
        }

        /// <summary>Returns the bounds of what an item paints, and the space that they are in.</summary>
        private (PaintBounds Bounds, int Space) GetBounds(in PaintItem item)
        {
            // (the band of a block split out of an inline box paints nothing)
            if (item.IsSplitInlineBand)
                return (PaintBounds.Empty, 0);

            var (own, _, offset) = GetSpacesOfItem(item.Fragment);
            if (own.IsUnlimited)
                return (PaintBounds.Unlimited, 0);

            var bounds = item.Fragment switch
            {
                TextFragment text => GetTextBounds(text, offset),
                BoxFragment box => GetBoxBounds(box, item.Part, offset),
                _ => PaintBounds.Unlimited,
            };

            return (own.ToDocument(bounds).Intersect(own.Clip), own.MovingSpace);
        }

        private PaintBounds GetBoxBounds(BoxFragment fragment, PaintItemPart part, PhysicalOffset offset)
        {
            var box = fragment.Box;
            if (box.Kind == ContainerBoxKind.Viewport)
                return PaintBounds.Empty;

            switch (part)
            {
                case PaintItemPart.ReplacedContent:
                    return GetReplacedContentBounds(fragment, offset);

                case PaintItemPart.MathItems or PaintItemPart.Backplate:
                    return PaintBounds.Unlimited;
            }

            var style = box.Style;
            if (box.LayoutState is FramesetState
                || (style.MayHaveNonInheritedValue("border-image-source") && style.GetComputedValue("border-image-source") is not ("none" or ""))
                || (style.MayHaveNonInheritedValue("border-shape") && BorderShapeGeometry.Get(fragment) is not null))
            {
                return PaintBounds.Unlimited;
            }

            var bounds = PaintBounds.FromRect(fragment.BorderBoxRect).Union(PaintBounds.FromRect(GetDecorationBox(fragment)));
            foreach (var (decoration, decorationOffset) in fragment.DecorationParts ?? [])
            {
                bounds = bounds.Union(PaintBounds.FromRect(decoration.BorderBoxRect.Translate(decorationOffset)));
            }

            var reach = GetBoxShadowReach(style);
            if (HasOutline(style))
            {
                var zoom = style.Layout.EffectiveZoom;
                var isAuto = style.GetComputedValue("outline-style") is "auto";
                var width = isAuto ? 3 * zoom : BoxModelStyle.ParseFixedLength(style.GetComputedValue("outline-width"), zoom);
                reach = Math.Max(reach, (2 * width) + Math.Abs(GetOutlineOffset(style, width, zoom)));
                if (isAuto)
                {
                    // (a focus ring encloses the content that overflows the box)
                    bounds = bounds.Union(PaintBounds.FromRect(fragment.ScrollableOverflow));
                }
            }

            if (box.Kind == ContainerBoxKind.TableGrid || (IsTablePart(box) && IsTablePartLayer(fragment)))
            {
                // The backgrounds of the parts of the table are painted in its cells, with the shadows of the rows
                bounds = bounds.Union(PaintBounds.FromRect(fragment.InkOverflow));
                reach = Math.Max(reach, GetTableReach(fragment));
            }

            if (GapDecorations.HasDecorations(fragment))
            {
                if (fragment.ClipsOverflow)
                {
                    bounds = fragment is { ClipsOverflowX: true, ClipsOverflowY: true } ? bounds.Union(PaintBounds.FromRect(fragment.OverflowClipRect)) : PaintBounds.Unlimited;
                }
                else
                {
                    foreach (var decoration in GapDecorations.GetDecorations(fragment) ?? [])
                    {
                        bounds = bounds.Union(PaintBounds.FromRect(decoration.Rect));
                    }
                }
            }

            bounds = bounds.Translate(offset).Spread(reach);
            if (box.Kind == ContainerBoxKind.Replaced && part == PaintItemPart.All)
            {
                bounds = bounds.Union(GetReplacedContentBounds(fragment, offset));
            }

            return bounds;
        }

        private static double GetBoxShadowReach(ComputedStyle style) => style.MayHaveNonInheritedValue("box-shadow") ? GetShadowReach(style.Layout.Paint.BoxShadows) : 0;

        /// <summary>Returns the distance that the collapsed borders of a table and the shadows of its rows can reach beyond its cells.</summary>
        private static double GetTableReach(BoxFragment fragment)
        {
            var reach = fragment.Box.LayoutState is TableState { CollapsedBorders: { } borders } ? borders.GetMaxWidth() : 0;
            foreach (var child in fragment.ChildrenSpan)
            {
                if (child is not BoxFragment part || !IsTablePart(part.Box))
                    continue;

                reach = Math.Max(reach, GetBoxShadowReach(part.Box.Style));
                foreach (var row in part.ChildrenSpan)
                {
                    if (row is BoxFragment rowFragment && IsTablePart(rowFragment.Box))
                    {
                        reach = Math.Max(reach, GetBoxShadowReach(rowFragment.Box.Style));
                    }
                }
            }

            return reach;
        }

        private PaintBounds GetReplacedContentBounds(BoxFragment fragment, PhysicalOffset offset)
        {
            var box = fragment.Box;
            PaintBounds bounds;
            if (box.PseudoElement is not null || box.MarkerSymbol is not MarkerSymbol.None || box.GeneratedImage is not null)
            {
                // The symbol of a list marker is in the ems around the box
                bounds = PaintBounds.FromRect(fragment.BorderBoxRect).Spread(GlyphInkReach * box.Style.Layout.FontSize);
                if (fragment.ReplacedContentRect is { } rect)
                {
                    bounds = bounds.Union(PaintBounds.FromRect(rect));
                }
            }
            else if (box.Element is HtmlInputElement { InputType: InputType.Checkbox or InputType.Radio or InputType.Range or InputType.Color or InputType.Hidden } or HtmlProgressElement or HtmlMeterElement
                || TextControlLayout.HasInnerEditor(box.Element))
            {
                bounds = PaintBounds.FromRect(fragment.BorderBoxRect).Spread(GlyphInkReach * box.Style.Layout.FontSize);
            }
            else
            {
                bounds = PaintBounds.Unlimited;
            }

            if (fragment.ClipsOverflow)
            {
                var clip = PaintBounds.FromRect(fragment.OverflowClipRect);
                bounds = new PaintBounds(
                    fragment.ClipsOverflowX ? Math.Max(bounds.Left, clip.Left) : bounds.Left,
                    fragment.ClipsOverflowY ? Math.Max(bounds.Top, clip.Top) : bounds.Top,
                    fragment.ClipsOverflowX ? Math.Min(bounds.Right, clip.Right) : bounds.Right,
                    fragment.ClipsOverflowY ? Math.Min(bounds.Bottom, clip.Bottom) : bounds.Bottom);
            }

            return bounds.Translate(offset);
        }

        private PaintBounds GetTextBounds(TextFragment fragment, PhysicalOffset offset)
        {
            var bounds = PaintBounds.FromRect(fragment.LocalRect);
            var style = fragment.Style;
            var reach = 0d;
            if (fragment is { ShapedText: { } shaped, GlyphCount: > 0 })
            {
                bounds = bounds.Union(GetGlyphOrigins(fragment, shaped));
                reach = GetInkReach(fragment, shaped);
                if (style.GetComputedValue("text-emphasis-style") is not ("none" or ""))
                    return PaintBounds.Unlimited;
            }

            if (painter.GetAppliedDecorations(fragment) is { } decorations)
            {
                // The lines are at the baseline of the decorating box, one of the inline boxes that contain the text or the line itself
                AddLine();
                foreach (var decoration in decorations)
                {
                    if (decoration.DecoratingStyle.GetComputedValue("text-decoration-inset") is not ("0px" or "0" or "auto" or ""))
                        return PaintBounds.Unlimited;

                    var fontSize = Math.Max(style.Layout.FontSize, decoration.DecoratingStyle.Layout.FontSize) * Math.Max(1, style.UsedFontScale);
                    var zoom = decoration.DecoratingStyle.Layout.EffectiveZoom;
                    var thickness = GetLength(decoration.DecoratingStyle, "text-decoration-thickness", fontSize, zoom);
                    var underlineOffset = GetLength(decoration.DecoratingStyle, "text-underline-offset", fontSize, zoom);
                    reach = Math.Max(reach, (GlyphInkReach * fontSize) + (8 * thickness) + underlineOffset);
                }
            }

            // (the text of a control or of a generated content can be selected too)
            if (_mayHaveHighlights || fragment.Run.Node is null)
            {
                foreach (var highlight in painter.GetHighlights(fragment, offset) ?? [])
                {
                    if (highlight.Shadows is not null || highlight.Decorations is not null || highlight.Stroke.Width > 0)
                        return PaintBounds.Unlimited;

                    bounds = bounds.Union(PaintBounds.FromRect(highlight.Rect).Translate(-offset));
                }
            }

            return bounds.Translate(offset).Spread(reach + GetShadowReach(style.Layout.Paint.TextShadows));

            void AddLine()
            {
                var position = PhysicalOffset.Zero;
                for (Fragment? child = fragment; child.Parent is { } parent && child is not LineBoxFragment; child = parent)
                {
                    position -= child.Offset;
                    bounds = bounds.Union(PaintBounds.FromRect(new PhysicalRect(position, parent.Size)));
                }
            }
        }

        private static double GetLength(ComputedStyle style, string property, double fontSize, double zoom)
            => style.GetComputedValue(property) is not ("auto" or "from-font" or "") and var value && LengthPercentage.TryParse(value, zoom, nonNegative: false, out var length) ? Math.Abs(length.Resolve(fontSize)) : 0;

        /// <summary>Returns the bounds of the origins of the glyphs of a text, which can be outside of its box (a negative spacing, the offsets of the marks).</summary>
        private static PaintBounds GetGlyphOrigins(TextFragment fragment, ShapedText shaped)
        {
            var pen = 0d;
            var min = 0d;
            var max = 0d;
            var offset = 0d;
            foreach (ref readonly var glyph in fragment.Glyphs)
            {
                offset = Math.Max(offset, Math.Max(Math.Abs(glyph.OffsetX), Math.Abs(glyph.OffsetY)));
                pen += glyph.Advance;
                min = Math.Min(min, pen);
                max = Math.Max(max, pen);
            }

            // The pen starts from one of the two ends of the box, or, for the characters combined upright, from their center
            var (width, height) = (fragment.Size.Width, fragment.Size.Height);
            if (shaped.IsCombinedUpright)
                return PaintBounds.FromRect(fragment.LocalRect).Spread(offset + max - min + Math.Abs(shaped.Width));

            return (fragment.WritingDirection.IsHorizontal
                ? new PaintBounds(Math.Min(min, width - max), 0, Math.Max(max, width - min), height)
                : new PaintBounds(0, Math.Min(min, height - max), width, Math.Max(max, height - min))).Spread(offset);
        }

        /// <summary>Returns the distance that the ink of the glyphs of a text can reach from their origins, or infinity when it is not known.</summary>
        private static double GetInkReach(TextFragment fragment, ShapedText shaped)
        {
            var reach = 0d;
            var runs = shaped.Runs;
            for (var i = FindRun(runs, fragment.GlyphStart); i < runs.Length && runs[i].GlyphStart < fragment.GlyphStart + fragment.GlyphCount; i++)
            {
                var font = runs[i].Font;
                var face = font.Font.File.Faces[font.Font.FaceIndex].Face;
                if (face.UnitsPerEm <= 0 || (face.HasColorGlyphs && !face.HasBitmapGlyphs))
                    return double.PositiveInfinity;

                // The outline is in the box of the glyphs of the font, slanted by a synthetic oblique
                var box = Math.Max(Math.Max(Math.Abs(face.XMin), Math.Abs(face.XMax)), Math.Max(Math.Abs(face.YMin), Math.Abs(face.YMax)));
                var angle = font.SyntheticObliqueAngle;
                var shear = angle == 0 || !double.IsFinite(angle) ? 0 : Math.Min(Math.Abs(Math.Tan(angle * Math.PI / 180)), 16);
                reach = Math.Max(reach, Math.Max(GlyphInkReach, (double)box / face.UnitsPerEm) * runs[i].EmSize * (font.SyntheticBold ? 1.25 : 1) * (1 + shear));
            }

            // (the miter joins of a stroke are limited to 4 times half of its width)
            return (reach * Math.Max(1, shaped.CombinedScale)) + (4 * TextStroke.From(fragment.Style).Width);
        }

        /// <summary>Returns the index of the run that contains a glyph.</summary>
        private static int FindRun(ReadOnlySpan<ShapedFontRun> runs, int glyph)
        {
            var low = 0;
            var high = runs.Length;
            while (high - low > 1)
            {
                var middle = (low + high) / 2;
                if (runs[middle].GlyphStart <= glyph)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    /// <summary>A stacking context whose end marker is not reached.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct OpenStackingContextBounds
    {
        /// <summary>The index of its begin marker.</summary>
        public int Index;

        /// <summary>The index of the moving space of its root, which the bounds are in.</summary>
        public int Space;

        /// <summary>The bounds of the items visited, before the filters.</summary>
        public PaintBounds Bounds;

        /// <summary>The distance in the document that the filters of its root can move the pixels by.</summary>
        public double Reach;

        /// <summary>Whether its root, or an ancestor, has a filter or a backdrop filter.</summary>
        public bool HasFilter;

        /// <summary>Whether its root is the root element or the viewport.</summary>
        public bool IsRoot;

        /// <summary>Whether a box that it contains escapes a scroll container that contains the stacking context: its bounds are unlimited.</summary>
        public bool HasEscapedBoxes;
    }

    /// <summary>The coordinates that a box is painted in, the ones of its contents, and its position (see <see cref="Fragment.GetOffsetInRoot"/>).</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FragmentSpaces(CoordinateSpace Own, CoordinateSpace Contents, PhysicalOffset Offset);

    /// <summary>The coordinates of a part of the document. Most of the boxes share the ones of their parent.</summary>
    /// <param name="Matrix">The transform to the coordinates of the document.</param>
    /// <param name="Error">The distance in the document that the snapping of the transformed boxes to the device pixels can move them by.</param>
    /// <param name="Clip">The clips of the ancestors that are in the same moving space, in the coordinates of the document.</param>
    /// <param name="MovingSpace">The index of the space of the <see cref="ViewportPaintOrder"/>.</param>
    private sealed record CoordinateSpace(DisplayMatrix Matrix, double Error, PaintBounds Clip, int MovingSpace)
    {
        /// <summary>The coordinates of the document.</summary>
        public static CoordinateSpace Document { get; } = new(DisplayMatrix.Identity, 0, PaintBounds.Unlimited, 0);

        /// <summary>The coordinates that are not mapped to the document (a 3D transform): what is in them can be painted anywhere.</summary>
        public static CoordinateSpace Unlimited { get; } = Document with { IsUnlimited = true };

        public bool IsUnlimited { get; private init; }

        /// <summary>Returns the same coordinates in another moving space, which has the clips.</summary>
        public CoordinateSpace Move(int movingSpace) => IsUnlimited ? this : this with { Clip = PaintBounds.Unlimited, MovingSpace = movingSpace };

        /// <summary>Returns the bounds in the document of some bounds in these coordinates, with a margin for the snapping to the pixels and the antialiasing.</summary>
        public PaintBounds ToDocument(in PaintBounds bounds) => (Matrix == DisplayMatrix.Identity ? bounds.Spread(1) : bounds.Spread(1).Transform(Matrix)).Spread(Error);
    }
}
