using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

/// <summary>
/// The boxes of a node (<c>DOM.getBoxModel</c>), as quadrilaterals in the coordinates of the viewport of the page, and the size
/// of its border box without the transforms, rounded to the pixels.
/// </summary>
internal sealed record BoxModel((double X, double Y)[] Content, (double X, double Y)[] Padding, (double X, double Y)[] Border, (double X, double Y)[] Margin, int Width, int Height)
{
    /// <summary>Returns the boxes of a node, or null when it has no box.</summary>
    public static BoxModel? Get(Node node)
    {
        if (!node.IsConnected)
            return null;

        if (node is Document { DefaultView: { } window } document)
            return FromRect(document, new PhysicalRect(0, 0, window.InnerWidth, window.InnerHeight));

        if (node is Element element)
        {
            var engine = element.NodeDocument.GetLayoutEngine();
            if (engine.EnsureLayout() is null)
                return null;

            var isInSvg = element is SvgElement svg && CssomViewGeometry.GetOutermostSvgElement(svg) is { } outermost && !ReferenceEquals(outermost, element);
            if (!isInSvg && engine.GetFragments(element) is [var fragment, ..] fragments)
                return fragments.Count == 1 ? FromFragment(element.NodeDocument, engine, fragment) : FromFragments(element.NodeDocument, engine, fragments);
        }

        // A text, a shape...: all its boxes are its bounding box
        DomRect bounds;
        DomRectList rects;
        if (node is Element shape)
        {
            rects = shape.GetClientRects();
            bounds = shape.GetBoundingClientRect();
        }
        else
        {
            var range = node.NodeDocument.CreateRange();
            range.SelectNode(node);
            rects = range.GetClientRects();
            bounds = range.GetBoundingClientRect();
        }

        return rects.Length == 0 ? null : FromRect(node.NodeDocument, new PhysicalRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
    }

    private static BoxModel FromRect(Document document, PhysicalRect rect)
    {
        var quad = ToTopLevel(document, new PhysicalQuad(rect));
        return new BoxModel(quad, quad, quad, quad, GetSnappedSize(rect.Left, rect.Right), GetSnappedSize(rect.Top, rect.Bottom));
    }

    private static BoxModel FromFragment(Document document, LayoutEngine engine, BoxFragment fragment)
    {
        var offset = fragment.GetOffsetInRoot();
        return new BoxModel(
            Map(fragment.ContentBoxRect),
            Map(fragment.PaddingBoxRect),
            Map(fragment.BorderBoxRect),
            Map(GetMarginRect(fragment)),
            GetRoundedSize(offset.X, fragment.Size.Width),
            GetRoundedSize(offset.Y, fragment.Size.Height));

        (double X, double Y)[] Map(PhysicalRect rect) => ToTopLevel(document, LayoutEngine.MapToRoot(fragment, rect).Translate(PhysicalOffset.Zero - engine.FromViewport(PhysicalOffset.Zero)));
    }

    /// <summary>The bounding boxes of the boxes of an element that has several ones (an inline box broken in lines, columns or pages).</summary>
    private static BoxModel FromFragments(Document document, LayoutEngine engine, IReadOnlyList<BoxFragment> fragments)
    {
        var border = Union(static fragment => fragment.BorderBoxRect);
        return new BoxModel(
            ToTopLevel(document, new PhysicalQuad(Union(static fragment => fragment.ContentBoxRect))),
            ToTopLevel(document, new PhysicalQuad(Union(static fragment => fragment.PaddingBoxRect))),
            ToTopLevel(document, new PhysicalQuad(border)),
            ToTopLevel(document, new PhysicalQuad(Union(GetMarginRect))),
            GetSnappedSize(border.Left, border.Right),
            GetSnappedSize(border.Top, border.Bottom));

        PhysicalRect Union(Func<BoxFragment, PhysicalRect> getRect)
        {
            var result = LayoutEngine.MapToRoot(fragments[0], getRect(fragments[0])).Bounds;
            for (var i = 1; i < fragments.Count; i++)
            {
                result = result.Union(LayoutEngine.MapToRoot(fragments[i], getRect(fragments[i])).Bounds);
            }

            return result.Translate(PhysicalOffset.Zero - engine.FromViewport(PhysicalOffset.Zero));
        }
    }

    /// <summary>
    /// A block has its computed margins, not the used margin of an over-constrained block that fills its containing block. The
    /// margins of the block axis do not apply to an inline box.
    /// </summary>
    private static PhysicalRect GetMarginRect(BoxFragment fragment) => fragment.Box.IsInlineBox ? fragment.MarginBoxRect : fragment.BorderBoxRect.Expand(BasicShapePaths.GetMargins(fragment));

    private static (double X, double Y)[] ToTopLevel(Document document, PhysicalQuad quad) =>
    [
        UserInput.MapToTopLevel(document, quad.P1.X, quad.P1.Y),
        UserInput.MapToTopLevel(document, quad.P2.X, quad.P2.Y),
        UserInput.MapToTopLevel(document, quad.P3.X, quad.P3.Y),
        UserInput.MapToTopLevel(document, quad.P4.X, quad.P4.Y),
    ];

    /// <summary>The size of the smallest rectangle of whole pixels that contains a rectangle.</summary>
    private static int GetSnappedSize(double start, double end) => (int)(Math.Ceiling(end) - Math.Floor(start));

    /// <summary>The size of a box whose edges are rounded to the nearest pixels.</summary>
    private static int GetRoundedSize(double start, double size) => (int)(Math.Floor(start + size + 0.5) - Math.Floor(start + 0.5));
}
