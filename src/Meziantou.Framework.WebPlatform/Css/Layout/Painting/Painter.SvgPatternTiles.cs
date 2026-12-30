using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Svg;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The tiles of the patterns: the content of a pattern is painted once for the elements that it fills with the same tile, e.g. all the
// elements of a viewport for a pattern in userSpaceOnUse units.
internal sealed partial class Painter
{
    private Dictionary<PatternTileKey, PatternTile>? _patternTiles;

    /// <summary>The innermost tile being painted, or null.</summary>
    private PatternTile? _patternTile;

    /// <summary>What the content of a tile depends on, except its paints of the context element and the references that form a cycle.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PatternTileKey(Element ContentElement, SvgAffine ContentTransform, PhysicalSize Size, SvgOutermostViewport Viewport, int Depth, int FilterImageDepth);

    /// <summary>
    /// The elements, the layers and the characters of the texts painted by some content, which <see cref="MaxSvgElementInstances"/>,
    /// <see cref="MaxNestedSvgLayers"/> and <see cref="MaxSvgTextInstanceCharacters"/> limit.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PaintedContentSize(int Elements, int Layers, int Characters)
    {
        public static PaintedContentSize operator +(PaintedContentSize a, PaintedContentSize b) => new(a.Elements + b.Elements, a.Layers + b.Layers, a.Characters + b.Characters);

        public static PaintedContentSize operator -(PaintedContentSize a, PaintedContentSize b) => new(a.Elements - b.Elements, a.Layers - b.Layers, a.Characters - b.Characters);
    }

    /// <summary>A tile of a pattern, painted or being painted.</summary>
    /// <param name="chain">The pattern and its templates (see <see cref="GetTemplateChain"/>).</param>
    /// <param name="parent">The tile whose content is being painted, or null.</param>
    private sealed class PatternTile(List<Element> chain, PatternTile? parent, SvgContextPaints? contextPaints, SvgMaskElement[] activeMasks)
    {
        private HashSet<Element>? _references;

        public List<Element> Chain { get; } = chain;

        public PatternTile? Parent { get; } = parent;

        public SvgContextPaints? ContextPaints { get; } = contextPaints;

        public SvgMaskElement[] ActiveMasks { get; } = activeMasks;

        /// <summary>The content of the tile, or null while it is painted.</summary>
        public DisplayList? Content { get; set; }

        /// <summary>The size of the content, with the one of the tiles of the patterns painted in it.</summary>
        public PaintedContentSize Size { get; set; }

        /// <summary>The size of the tiles of the patterns painted in the content.</summary>
        public PaintedContentSize NestedTilesSize { get; set; }

        /// <summary>Whether the content uses the paints of the context element (<c>context-fill</c>, <c>context-stroke</c>).</summary>
        public bool DependsOnContextPaints { get; set; }

        /// <summary>Whether a reference of the content is invalid because it forms a cycle with a pattern or a marker that contains the tile.</summary>
        public bool DependsOnParents { get; set; }

        /// <summary>The patterns, their templates and the markers referenced by the content: one of them forms a cycle in the content of a pattern or of a marker that contains it.</summary>
        public HashSet<Element>? References => _references;

        public void AddReferences(IEnumerable<Element> references) => (_references ??= []).UnionWith(references);

        /// <summary>Adds a tile painted in the content of this one.</summary>
        public void AddNestedTile(PatternTile tile)
        {
            NestedTilesSize += tile.Size;
            DependsOnContextPaints |= tile.DependsOnContextPaints;
            if (tile.References is { } references)
            {
                AddReferences(references);
            }
        }
    }

    /// <summary>Whether a pattern or one of its templates is being painted: a reference to the pattern forms a cycle.</summary>
    private bool IsPaintedPattern(List<Element> chain)
    {
        _patternTile?.AddReferences(chain);
        for (var painted = _patternTile; painted is not null; painted = painted.Parent)
        {
            if (!painted.Chain.Exists(chain.Contains))
                continue;

            SetDependsOnParents(painted);
            return true;
        }

        return false;
    }

    /// <summary>Marks the tiles painted in the content of a tile (all the tiles being painted when it is null): elsewhere, they would not have the cycle that was found.</summary>
    private void SetDependsOnParents(PatternTile? container)
    {
        for (var tile = _patternTile; !ReferenceEquals(tile, container); tile = tile!.Parent)
        {
            tile!.DependsOnParents = true;
        }
    }

    /// <summary>Returns what this painter has painted so far.</summary>
    private PaintedContentSize GetPaintedContentSize() => new(_svgElementInstanceCount, _nestedSvgLayerCount, _svgTextInstanceCharacterCount);

    /// <summary>
    /// Returns the content of the tile of a pattern, painted for this element or for a previous one, or null when a limit is reached.
    /// </summary>
    private DisplayList? GetPatternTile(List<Element> chain, Element contentElement, SvgAffine contentTransform, PhysicalSize size, SvgPaintContext context)
    {
        var key = new PatternTileKey(contentElement, contentTransform, size, context.Viewport, context.Depth, _filterImageDepth);
        if (_patternTiles is not null && _patternTiles.TryGetValue(key, out var tile) && IsReusable(tile))
        {
            // The rendering of a tile draws its content, and so the content of the tiles in it: they are counted for each reference,
            // else k references per level of nested patterns would draw k^depth tiles. The content of the tile itself is not
            // counted for an element of the document: the number of drawn elements is limited by the size of the document
            var added = _patternTile is null ? tile.NestedTilesSize : tile.Size;
            if ((added.Elements > 0 && _svgElementInstanceCount >= MaxSvgElementInstances) || (added.Layers > 0 && _nestedSvgLayerCount >= MaxNestedSvgLayers)
                || added.Characters > MaxSvgTextInstanceCharacters - _svgTextInstanceCharacterCount)
            {
                return null;
            }

            _svgElementInstanceCount += added.Elements;
            _nestedSvgLayerCount += added.Layers;
            _svgTextInstanceCharacterCount += added.Characters;
            _patternTile?.AddNestedTile(tile);
            return tile.Content;
        }

        var before = GetPaintedContentSize();
        tile = new PatternTile(chain, _patternTile, context.ContextPaints, _activeMasks is { Count: > 0 } ? [.. _activeMasks] : []);
        _patternTile = tile;
        try
        {
            tile.Content = PaintSvgResourceContent(contentElement, contentTransform, size, context with
            {
                IsResourceContent = true,
                UseInstanceRoot = null,
                ParentStyle = null,
                UseSize = default,
                Source = null,
                Depth = context.Depth + 1,
            });
        }
        finally
        {
            _patternTile = tile.Parent;
        }

        tile.Size = GetPaintedContentSize() - before;
        tile.Parent?.AddNestedTile(tile);
        if (!tile.DependsOnParents)
        {
            (_patternTiles ??= [])[key] = tile;
        }

        return tile.Content;

        bool IsReusable(PatternTile tile)
        {
            if (tile.DependsOnContextPaints && tile.ContextPaints != context.ContextPaints)
                return false;

            // A mask is ignored in its own content
            if (tile.ActiveMasks.Length != (_activeMasks?.Count ?? 0) || !Array.TrueForAll(tile.ActiveMasks, mask => _activeMasks!.Contains(mask)))
                return false;

            if (tile.References is null)
                return true;

            for (var painted = _patternTile; painted is not null; painted = painted.Parent)
            {
                if (painted.Chain.Exists(tile.References.Contains))
                    return false;
            }

            return _activeMarkers is null || !_activeMarkers.Exists(active => tile.References.Contains(active.Marker));
        }
    }
}
