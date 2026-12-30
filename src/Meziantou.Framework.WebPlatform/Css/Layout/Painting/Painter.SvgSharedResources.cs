using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Svg;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The content of the clipPath and mask elements is painted for each element that references them. The references that give the same
// operations share them: the content is painted for the first one, and its operations are appended for the next ones.
internal sealed partial class Painter
{
    private Dictionary<Element, SharedResourceContent>? _sharedResourceContents;
    private Dictionary<SvgClipPathElement, ClipPathShapes>? _clipPathShapes;

    /// <summary>What the operations of the content of a clipPath or mask element depend on.</summary>
    /// <param name="ToPainting">The transform from the coordinates of the content to the ones of the painting.</param>
    /// <param name="Viewport">The viewport of the percentages of the content.</param>
    /// <param name="Space">The space of the references to other resources, or the part of it that the content uses.</param>
    /// <param name="BuilderTransform">The transform of the builder (see <see cref="_svgBuilderTransform"/>).</param>
    private sealed record SharedResourceKey(SvgAffine ToPainting, SvgOutermostViewport? Viewport, SvgResourceSpace Space, SvgAffine BuilderTransform);

    /// <summary>The operations of the content of an element for the last key, and what they add to the limits.</summary>
    private sealed record SharedResourceContent(SharedResourceKey Key, DisplayItem[] Items, PaintedContentSize Size);

    /// <summary>The state before the content of a resource is painted.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct SharedResourceStart(int ItemCount, PaintedContentSize Size, int PatternTileCount);

    /// <summary>A rendered child of a clipPath element.</summary>
    /// <param name="Path">The path of the shape, in its own coordinates, or null for a text or for a child that is not a shape.</param>
    /// <param name="Transform">The transform from the coordinates of the path to the ones of the content of the clipPath element.</param>
    /// <param name="ChildTransform">The transform of the child itself.</param>
    /// <param name="Clip">The clip path of the child, or null.</param>
    private sealed record ClipPathShape(Element Child, DisplayPath? Path, SvgAffine Transform, SvgAffine ChildTransform, SvgClipPathElement? Clip);

    /// <summary>The rendered children of a clipPath element, for the viewport of their percentages.</summary>
    private sealed record ClipPathShapes(SvgOutermostViewport? Viewport, List<ClipPathShape> Shapes);

    /// <summary>
    /// Whether the content of a resource can be shared: it is referenced by an element of the document. In another resource, the
    /// content also depends on the resources being painted, whose references form cycles, and on their limits.
    /// </summary>
    private bool CanShareResourceContent()
        => _patternTile is null && _filterImageDepth == 0 && !_builder.IsRepeated && !_builder.IsAfterContent && _builder.GeneratedContent is null
            && _activeMarkers is not { Count: > 0 } && _activeMasks is not { Count: > 0 } && _activeClipPaths is not { Count: > 0 };

    /// <summary>Appends the operations of the content of a resource painted for a previous element, or returns false when it must be painted.</summary>
    private bool TryAppendSharedResource(Element resource, SharedResourceKey key)
    {
        if (_sharedResourceContents is null || !_sharedResourceContents.TryGetValue(resource, out var content) || content.Key != key)
            return false;

        // Near a limit, the content is painted again: it is painted in part
        if ((content.Size.Elements > 0 && _svgElementInstanceCount + content.Size.Elements > MaxSvgElementInstances) || (content.Size.Layers > 0 && _nestedSvgLayerCount + content.Size.Layers > MaxNestedSvgLayers)
            || content.Size.Characters > MaxSvgTextInstanceCharacters - _svgTextInstanceCharacterCount)
        {
            return false;
        }

        _svgElementInstanceCount += content.Size.Elements;
        _nestedSvgLayerCount += content.Size.Layers;
        _svgTextInstanceCharacterCount += content.Size.Characters;
        CountWork(content.Items.Length);
        _builder.Append(content.Items);
        return true;
    }

    private SharedResourceStart StartSharedResource() => new(_builder.Count, GetPaintedContentSize(), _patternTiles?.Count ?? 0);

    /// <summary>Keeps the operations appended since <paramref name="start"/> for the next elements that reference the resource.</summary>
    private void ShareResource(Element resource, SharedResourceKey key, SharedResourceStart start)
    {
        // The content that paints the tiles of its patterns counts them: the next one, which reuses them, is kept. A content that
        // reaches a limit is painted in part
        if ((_patternTiles?.Count ?? 0) != start.PatternTileCount || _svgElementInstanceCount >= MaxSvgElementInstances || _nestedSvgLayerCount >= MaxNestedSvgLayers)
            return;

        var size = GetPaintedContentSize() - start.Size;
        (_sharedResourceContents ??= new(ReferenceEqualityComparer.Instance))[resource] = new SharedResourceContent(key, _builder.GetItems(start.ItemCount), size);
    }

    /// <summary>Returns the rendered children of a clipPath element, which are computed once for the elements that it clips.</summary>
    private List<ClipPathShape> GetClipPathShapes(SvgClipPathElement clip, SvgOutermostViewport? contentViewport)
    {
        if (_clipPathShapes is not null && _clipPathShapes.TryGetValue(clip, out var known) && known.Viewport == contentViewport)
            return known.Shapes;

        var shapes = new List<ClipPathShape>();
        foreach (var child in clip.Children)
        {
            CountWork(ItemWork);
            if (!IsRenderedClipPathChild(child))
                continue;

            Element? geometry = null;
            var childTransform = SvgUserSpace.GetTransform(child);
            var transform = childTransform;
            if (child is SvgGeometryElement)
            {
                geometry = child;
            }
            else if (child is SvgUseElement && SvgBoundingBox.GetUseTarget(child) is SvgGeometryElement target)
            {
                geometry = target;
                transform = SvgUserSpace.GetTransform(target).Then(SvgUserSpace.GetUseTranslation(child)).Then(transform);
            }

            var path = geometry is null ? null : SvgSharedGeometry.Get(geometry, contentViewport).GetDisplayPath(GetClipRule(child));
            shapes.Add(new ClipPathShape(child, path, transform, childTransform, GetNestedClipPath(child)));
        }

        (_clipPathShapes ??= new(ReferenceEqualityComparer.Instance))[clip] = new ClipPathShapes(contentViewport, shapes);
        return shapes;
    }
}
