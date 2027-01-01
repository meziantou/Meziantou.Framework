using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>Writes a <see cref="Scene"/> as SVG.</summary>
/// <remarks>
/// The output is deterministic: numbers use the invariant culture and <see cref="SvgRenderOptions.Precision"/>
/// decimals, identifiers are numbered in document order, and each element is on its own line. The root element has
/// <c>role="img"</c>, and the title and the description of the scene become its <c>title</c> and <c>desc</c>. The
/// <see cref="SceneElement.DataAttributes"/> of an element are written in the order of their names.
/// </remarks>
public static class SvgSceneRenderer
{
    /// <summary>Returns the SVG of a scene.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The SVG document, without an XML declaration.</returns>
    /// <exception cref="InvalidOperationException">
    /// Two elements of the scene have the same identifier, or the clipping paths of the scene draw more than 250,000 elements
    /// through uses: SVG has no groups in a clipping path, so each use writes its content again.
    /// </exception>
    /// <exception cref="InsufficientExecutionStackException">The groups of the scene are nested too deeply for the stack of the thread.</exception>
    public static string Render(Scene scene, SvgRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        using var output = new SvgOutput(initialCapacity: 16 * 1024);
        new Writer(output, options ?? new SvgRenderOptions()).Write(scene);
        return output.ToString();
    }

    /// <summary>Writes the SVG of a scene.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="writer">The destination.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <remarks>The document is written to the writer by blocks of a few thousand characters. The writer is not flushed.</remarks>
    /// <exception cref="InvalidOperationException">
    /// Two elements of the scene have the same identifier, or the clipping paths of the scene draw more than 250,000 elements
    /// through uses: SVG has no groups in a clipping path, so each use writes its content again.
    /// </exception>
    /// <exception cref="InsufficientExecutionStackException">The groups of the scene are nested too deeply for the stack of the thread.</exception>
    public static void Render(Scene scene, TextWriter writer, SvgRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(writer);
        using var output = new SvgOutput(writer);
        try
        {
            new Writer(output, options ?? new SvgRenderOptions()).Write(scene);
        }
        finally
        {
            // What was written before an exception is in the writer, as when the elements were written to it directly
            output.Flush();
        }
    }

    // The characters Escape replaces or removes, and the surrogates, which it checks: the other characters are copied
    private static readonly SearchValues<char> CharactersToEscape = SearchValues.Create(GetCharactersToEscape());
    private static readonly SearchValues<char> AttributeCharactersToEscape = SearchValues.Create(GetCharactersToEscape() + "\t\n");

    private static string GetCharactersToEscape()
    {
        var builder = new StringBuilder("&<>\"\uFFFE\uFFFF");
        for (var c = '\0'; c < ' '; c++)
        {
            if (c is not ('\t' or '\n'))
            {
                builder.Append(c);
            }
        }

        for (var c = '\uD800'; c <= '\uDFFF'; c++)
        {
            builder.Append(c);
        }

        return builder.ToString();
    }

    private sealed class Writer(SvgOutput output, SvgRenderOptions options)
    {
        private readonly Dictionary<object, string> _ids = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<SceneGroup, string> _clipPathIds = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<SceneElement, string> _filterIds = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<SceneMask, string> _maskIds = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<SceneText, string> _textPathIds = new(ReferenceEqualityComparer.Instance);
        private readonly List<(string Id, SceneMask Mask)> _masks = [];
        private readonly List<(string Id, PatternPaint Pattern)> _patterns = [];
        private readonly List<(string Id, SceneMarker Marker)> _markers = [];

        // The clipping paths of the elements, by the transform from the coordinates of their content to the user space
        // that refers to them (null for the parent of a clipped element); the ones to write, in order
        private readonly Dictionary<(SceneClipPath ClipPath, SceneTransform? Base), string> _clipPathDefinitionIds = [];
        private readonly List<(string Id, SceneClipPath ClipPath, SceneTransform? Base)> _clipPathDefinitions = [];
        private int _clipCount;

        // The elements the clipping paths write again, because a use draws them or for another transform: contents that
        // use each other twice would give an output exponential in their number
        private const int MaxRepeatedClipElements = 250_000;
        private int _repeatedClipElements;

        // The uses that are in their own contents, found once for all the uses
        private readonly SceneGraph _graph = new(followUses: true);

        // The paints of the shapes that the contents of the markers use
        private readonly Dictionary<SceneMarker, (bool Fill, bool Stroke)> _contextPaints = new(ReferenceEqualityComparer.Instance);

        // While a clipping path is written: the transform of the group of its content being written, and of the text being written
        private bool _inClipPath;
        private SceneTransform? _clipTextTransform;
        private readonly HashSet<string> _elementIds = new(StringComparer.Ordinal);

        // The generated identifiers of the contents of the uses that have none; the contents that are only drawn by uses
        private readonly Dictionary<SceneElement, string> _contentIds = new(ReferenceEqualityComparer.Instance);
        private List<SceneElement> _detached = [];
        private List<SceneElement> _roots = [];
        private readonly HashSet<SceneElement> _useTargets = new(ReferenceEqualityComparer.Instance);
        private readonly int _precision = options.Precision;
        private Scene _scene = null!;

        // The identifier of the element being written, for the first tag it writes; the element whose effects are on
        // the group that wraps it
        private string? _pendingId;
        private SceneElement? _effectsOnWrapper;

        public void Write(Scene scene)
        {
            _scene = scene;
            var walk = SceneTree.Walk(scene.Root, onlyReferenceable: true);
            _detached = walk.Detached;
            _roots = walk.Roots;
            CollectIds(walk.Elements);
            output.Write("<svg");
            if (options.IncludeNamespace)
            {
                output.Write(" xmlns=\"http://www.w3.org/2000/svg\"");
            }

            // The svg element has the identifier of the root group: an image primitive of a filter can draw it
            if ((scene.Root.Id ?? _contentIds.GetValueOrDefault(scene.Root)) is { } rootId)
            {
                Attribute("id", rootId);
            }

            Attribute("width", scene.Width);
            Attribute("height", scene.Height);
            Attribute("viewBox", "0 0 " + Number(scene.Width) + " " + Number(scene.Height));
            Attribute("role", "img");
            Attribute("font-family", FamilyList(scene.FontFamily));
            output.Write(">\n");
            if (!string.IsNullOrEmpty(scene.Title))
            {
                output.Write("<title>");
                output.Write(Escape(scene.Title));
                output.Write("</title>\n");
            }

            if (!string.IsNullOrEmpty(scene.Description))
            {
                output.Write("<desc>");
                output.Write(Escape(scene.Description));
                output.Write("</desc>\n");
            }

            WriteDefinitions(scene.Root, options.EmbedFonts && scene.Fonts is { } fonts ? GetFontFaceRules(scene, fonts) : null);
            if (_masks.Count > 0 || _patterns.Count > 0 || _markers.Count > 0 || _detached.Count > 0 || _clipPathDefinitions.Count > 0)
            {
                // The content of a mask is in the coordinates of the parent of the masked element, on the whole plane
                output.Write("<defs>\n");
                foreach (var (id, mask) in _masks)
                {
                    output.Write("<mask");
                    Attribute("id", id);
                    output.Write(" maskUnits=\"userSpaceOnUse\"");
                    var region = GetMaskRegion(mask);
                    Attribute("x", region.X);
                    Attribute("y", region.Y);
                    Attribute("width", region.Width);
                    Attribute("height", region.Height);
                    if (mask.Mode is SceneMaskMode.Alpha)
                    {
                        output.Write(" mask-type=\"alpha\"");
                    }

                    output.Write(">\n");
                    WriteElement(mask.Content);
                    output.Write("</mask>\n");
                }

                // The content of a pattern is in the coordinates of its tile: its view box is the tile, of the same size
                foreach (var (id, pattern) in _patterns)
                {
                    var tile = pattern.Tile;
                    output.Write("<pattern");
                    Attribute("id", id);
                    output.Write(" patternUnits=\"userSpaceOnUse\"");
                    Attribute("x", tile.X);
                    Attribute("y", tile.Y);
                    Attribute("width", tile.Width);
                    Attribute("height", tile.Height);
                    if (tile.X != 0 || tile.Y != 0)
                    {
                        Attribute("viewBox", Number(tile.X) + " " + Number(tile.Y) + " " + Number(tile.Width) + " " + Number(tile.Height));
                    }

                    if (pattern.Transform is { } patternTransform)
                    {
                        Attribute("patternTransform", Transform(patternTransform));
                    }

                    output.Write(">\n");
                    WriteElement(pattern.Content);
                    output.Write("</pattern>\n");
                }

                // The content of a marker is not cut: its size does not matter
                foreach (var (id, marker) in _markers)
                {
                    output.Write("<marker");
                    Attribute("id", id);
                    if (marker.Units is SceneMarkerUnits.UserSpace)
                    {
                        output.Write(" markerUnits=\"userSpaceOnUse\"");
                    }

                    if (marker.RefX != 0)
                    {
                        Attribute("refX", marker.RefX);
                    }

                    if (marker.RefY != 0)
                    {
                        Attribute("refY", marker.RefY);
                    }

                    Attribute("orient", marker.Orientation switch
                    {
                        SceneMarkerOrientation.Auto => "auto",
                        SceneMarkerOrientation.AutoStartReverse => "auto-start-reverse",
                        _ => Number(double.IsFinite(marker.Angle) ? marker.Angle : 0),
                    });
                    output.Write(" overflow=\"visible\">\n");
                    WriteElement(marker.Content);
                    output.Write("</marker>\n");
                }

                // The contents of the uses that are not drawn otherwise
                foreach (var element in _detached)
                {
                    WriteElement(element);
                }

                // The clipping paths; writing one adds the clipping paths of its content to the list
                for (var i = 0; i < _clipPathDefinitions.Count; i++)
                {
                    WriteClipPathDefinition(_clipPathDefinitions[i].Id, _clipPathDefinitions[i].ClipPath, _clipPathDefinitions[i].Base);
                }

                output.Write("</defs>\n");
            }

            if (scene.Background is { } background)
            {
                output.Write("<rect");
                Attribute("width", scene.Width);
                Attribute("height", scene.Height);
                Paint("fill", background);
                output.Write("/>\n");
            }

            // The effects of the root are on a group: the svg element also has the background, and its identifier
            if (SceneValues.HasEffect(scene.Root))
            {
                WriteElement(scene.Root, id: null);
            }
            else
            {
                foreach (var child in scene.Root.Children)
                {
                    WriteElement(child);
                }
            }

            output.Write("</svg>\n");
        }

        // The region of a mask: a square larger than most drawings, enlarged to contain what the mask draws. The size of a
        // text is not known without measuring it: each of its characters is counted as twice the size of its font.
        private static SceneBounds GetMaskRegion(SceneMask mask)
        {
            const double Limit = 100_000;
            var (left, top, right, bottom) = (-Limit, -Limit, Limit, Limit);
            var bounds = SceneGeometry.GetBoundsWithFilter(mask.Content, GetLargestTextBounds);
            if (bounds is { } box && double.IsFinite(box.Width) && double.IsFinite(box.Height))
            {
                // Whole numbers, with a margin for the precision of the viewers (24 bits)
                var margin = Math.Max(1, Math.Ceiling(Math.Max(box.Width, box.Height) * 1e-6));
                left = box.X < left ? Math.Floor(box.X) - margin : left;
                top = box.Y < top ? Math.Floor(box.Y) - margin : top;
                right = box.Right > right ? Math.Ceiling(box.Right) + margin : right;
                bottom = box.Bottom > bottom ? Math.Ceiling(box.Bottom) + margin : bottom;
            }

            return LimitRegion(new SceneBounds(left, top, right - left, bottom - top));
        }

        // The browsers that follow Chromium draw nothing when the region of a filter or of a mask starts below -2^25, in the
        // coordinates of the element whatever their scale: the region starts later, when it reaches the coordinates they have
        private static SceneBounds LimitRegion(SceneBounds region)
        {
            const double Limit = -30_000_000;
            var left = region.X < Limit && region.Right > Limit ? Limit : region.X;
            var top = region.Y < Limit && region.Bottom > Limit ? Limit : region.Y;
            return left == region.X && top == region.Y ? region : new SceneBounds(left, top, region.Right - left, region.Bottom - top);
        }

        private static SceneBounds? GetLargestTextBounds(SceneText text)
        {
            var (left, top, right, bottom) = (text.X, text.Y, text.X, text.Y);
            var reach = 0.0;
            if (text.Spans.Count is 0)
            {
                Add(text.Text, text.Font, text.LetterSpacing, text.WordSpacing);
            }

            foreach (var span in text.Spans)
            {
                Add(span.Text, span.Font ?? text.Font, span.LetterSpacing ?? text.LetterSpacing, span.WordSpacing ?? text.WordSpacing);
                reach += Magnitude(span.Dx) + Magnitude(span.Dy) + Magnitude(span.BaselineShift);
                if (span.X is { } x && double.IsFinite(x))
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }

                if (span.Y is { } y && double.IsFinite(y))
                {
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }

            reach += Magnitude(text.TextLength ?? 0);
            return new SceneBounds(left - reach, top - reach, right - left + (2 * reach), bottom - top + (2 * reach));

            void Add(string value, SceneFont font, double letterSpacing, double wordSpacing) => reach += (value.Length + 1) * ((2 * Magnitude(font.Size)) + Magnitude(letterSpacing) + Magnitude(wordSpacing));

            static double Magnitude(double value) => double.IsFinite(value) ? Math.Abs(value) : 0;
        }

        // The identifiers of the elements, which must be different: the generated identifiers avoid them
        private void CollectIds(List<SceneElement> elements)
        {
            foreach (var element in elements)
            {
                if (element.Id is { } id && !_elementIds.Add(id))
                    throw new InvalidOperationException($"Two elements of the scene have the identifier '{id}': the identifiers of the elements must be different.");
            }

            // The content of a use is referenced by its identifier
            var elementCount = 0;
            foreach (var element in elements)
            {
                if (element is SceneUse { Content: var target })
                {
                    _useTargets.Add(target);
                }

                if (element is SceneUse { Content: { Id: null } content } use && !_contentIds.ContainsKey(content) && !_graph.IsCircular(use))
                {
                    _contentIds[content] = NextId("element", ref elementCount);
                }

                // The elements of the image primitives of a filter are referenced by their identifiers too
                foreach (var reference in SceneTree.GetFilterImageReferences(element))
                {
                    _useTargets.Add(reference);
                    if (reference.Id is null && !_contentIds.ContainsKey(reference))
                    {
                        _contentIds[reference] = NextId("element", ref elementCount);
                    }
                }
            }
        }

        // An identifier the renderer generates: the prefix, the kind and a number, skipping the identifiers of the elements
        private string NextId(string kind, ref int count)
        {
            while (true)
            {
                var id = options.IdPrefix + "-" + kind + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                count++;
                if (!_elementIds.Contains(id))
                    return id;
            }
        }

        // Writes the start of a tag, with the identifier of the element being written when it is its first tag
        private void StartTag(string name)
        {
            output.Write('<');
            output.Write(name);
            if (_pendingId is { } id)
            {
                _pendingId = null;
                Attribute("id", id);
            }
        }

        private void WriteDefinitions(SceneGroup root, string? fontFaceRules)
        {
            var definitions = new StringBuilder();
            if (!string.IsNullOrEmpty(fontFaceRules))
            {
                definitions.Append("<style>").Append(Escape(fontFaceRules)).Append("</style>\n");
            }

            var gradientCount = 0;
            var filterCount = 0;
            var maskCount = 0;
            var textPathCount = 0;
            var patternCount = 0;
            var markerCount = 0;
            var imageCount = 0;
            var imageReferences = new Dictionary<(SceneElement Content, SceneBounds Region), string>();
            var newImageReferences = new List<(string Id, string ContentId, SceneBounds Region)>();
            var visited = new HashSet<SceneElement>(ReferenceEqualityComparer.Instance);
            var visitedClipPaths = new HashSet<SceneClipPath>(ReferenceEqualityComparer.Instance);
            var visitedClipContents = new HashSet<SceneElement>(ReferenceEqualityComparer.Instance);
            Visit(root);
            foreach (var element in _roots)
            {
                Visit(element);
            }

            if (definitions.Length > 0)
            {
                output.Write("<defs>\n");
                output.Write(definitions.ToString());
                output.Write("</defs>\n");
            }

            // An element is visited once: it is written with the same definitions wherever it is
            void Visit(SceneElement element)
            {
                // The depth is the one of the groups of the application: an exception it can catch, not a stack overflow
                RuntimeHelpers.EnsureSufficientExecutionStack();
                if (HasNoDefinition(element) || !visited.Add(element))
                    return;

                if (element is SceneShape shape)
                {
                    AddPaint(shape.Fill);
                    AddPaint(shape.Stroke);
                }

                switch (element)
                {
                    case ScenePath path:
                        AddMarker(path.MarkerStart);
                        AddMarker(path.MarkerMid);
                        AddMarker(path.MarkerEnd);
                        break;

                    case SceneLine line:
                        AddMarker(line.MarkerStart);
                        AddMarker(line.MarkerEnd);
                        break;
                }

                AddTextPaints(element);
                AddTextPath(element);

                if (element.Filter is { } filter)
                {
                    var id = NextId("filter", ref filterCount);
                    _filterIds[element] = id;
                    AddFilter(id, element, filter);
                }

                if (element.ClippingPath is { } clippingPath)
                {
                    GetClipPathId(clippingPath, transform: null);
                    VisitClipPath(clippingPath);
                }

                // The identifier is set before the content is visited: a mask on its own content is not visited again
                if (element.Mask is { } mask && !_maskIds.ContainsKey(mask))
                {
                    var id = NextId("mask", ref maskCount);
                    _maskIds[mask] = id;
                    _masks.Add((id, mask));
                    Visit(mask.Content);
                }

                if (element is SceneGroup group)
                {
                    if (group.Clip is { } clip)
                    {
                        var id = NextId("clip", ref _clipCount);
                        _ids[group] = id;
                        if (!SceneValues.HasArea(clip))
                        {
                            clip = default;
                        }

                        definitions.Append("<clipPath id=\"").Append(Escape(id)).Append("\"><rect x=\"").Append(Number(clip.X))
                            .Append("\" y=\"").Append(Number(clip.Y)).Append("\" width=\"").Append(Number(clip.Width))
                            .Append("\" height=\"").Append(Number(clip.Height)).Append("\"/></clipPath>\n");
                    }

                    if (group.ClipPath is { } clipPath)
                    {
                        var id = NextId("clip", ref _clipCount);
                        _clipPathIds[group] = id;
                        definitions.Append("<clipPath id=\"").Append(Escape(id)).Append("\"><path d=\"").Append(SvgNumber.FormatPath(clipPath, _precision)).Append('"');
                        if (group.ClipRule is SceneFillRule.EvenOdd)
                        {
                            definitions.Append(" clip-rule=\"evenodd\"");
                        }

                        definitions.Append("/></clipPath>\n");
                    }

                    foreach (var child in group.Children)
                    {
                        Visit(child);
                    }
                }
            }

            // Most of the elements of a drawing: visiting them does nothing, so they do not have to be in the set of the visited ones
            static bool HasNoDefinition(SceneElement element)
            {
                if (element is SceneGroup || element.Filter is not null || element.ClippingPath is not null || element.Mask is not null)
                    return false;

                if (element is SceneShape shape && (HasDefinition(shape.Fill) || HasDefinition(shape.Stroke)))
                    return false;

                return element switch
                {
                    ScenePath path => path.MarkerStart is null && path.MarkerMid is null && path.MarkerEnd is null,
                    SceneLine line => line.MarkerStart is null && line.MarkerEnd is null,
                    SceneText text => text.Path is null && text.Spans.Count is 0 && !HasDefinition(text.Fill) && !HasDefinition(text.Stroke) && !HasDefinition(text.DecorationFill),
                    _ => true,
                };

                static bool HasDefinition(ScenePaint? paint) => paint is PatternPaint or SceneGradientPaint;
            }

            // The paints of a text and of its spans
            void AddTextPaints(SceneElement element)
            {
                if (element is SceneText paintedText)
                {
                    AddPaint(paintedText.Fill);
                    AddPaint(paintedText.Stroke);
                    AddPaint(paintedText.DecorationFill);
                    foreach (var span in paintedText.Spans)
                    {
                        AddPaint(span.Fill);
                        AddPaint(span.Stroke);
                        AddPaint(span.DecorationFill);
                    }
                }
            }

            // The path of a text is referenced by its textPath
            void AddTextPath(SceneElement element)
            {
                if (element is SceneText { Path: { } textPath } pathText && !_textPathIds.ContainsKey(pathText))
                {
                    var id = NextId("textpath", ref textPathCount);
                    _textPathIds[pathText] = id;
                    definitions.Append("<path id=\"").Append(Escape(id)).Append("\" d=\"").Append(SvgNumber.FormatPath(textPath, _precision)).Append("\"/>\n");
                }
            }

            // The texts of a clipping path, of the clipping paths that cut it, and of the clipping paths of its content,
            // are written with it: their paths are referenced by their textPath
            void VisitClipPath(SceneClipPath clipPath)
            {
                for (var current = clipPath; current is not null && visitedClipPaths.Add(current); current = current.ClippingPath)
                {
                    VisitClipContent(current.Content);
                }
            }

            void VisitClipContent(SceneElement element)
            {
                RuntimeHelpers.EnsureSufficientExecutionStack();
                if (!visitedClipContents.Add(element))
                    return;

                AddTextPaints(element);
                AddTextPath(element);
                switch (element)
                {
                    case SceneGroup group:
                        foreach (var child in group.Children)
                        {
                            VisitClipContent(child);
                        }

                        break;

                    case SceneUse use when !_graph.IsCircular(use):
                        VisitClipContent(use.Content);
                        break;
                }

                // Only the clipping paths of the shapes and the texts apply in a clipping path: the ones of its groups and its uses
                // are not written
                if (element is SceneRectangle or SceneCircle or ScenePath or SceneText && element.ClippingPath is { } clippingPath)
                {
                    VisitClipPath(clippingPath);
                }
            }

            // The region of a filter contains the element with its blur and its offset: with the bounds of the
            // shapes, so a horizontal line, which has no height, is still drawn; with the bounding box of the element
            // when it has a text, whose size is not known without measuring it
            void AddFilter(string id, SceneElement element, SceneFilter filter)
            {
                if (filter is SceneFilterGraph graph)
                {
                    AddFilterGraph(id, element, graph);
                    return;
                }

                var (deviation, offsetX, offsetY) = filter switch
                {
                    SceneBlurFilter blur => (Sanitize(blur.StandardDeviation), 0.0, 0.0),
                    SceneDropShadowFilter shadow => (Sanitize(shadow.StandardDeviation), Finite(shadow.OffsetX), Finite(shadow.OffsetY)),
                    _ => (0.0, 0.0, 0.0),
                };

                definitions.Append("<filter id=\"").Append(Escape(id)).Append('"');
                // The filter applies before the clips of the element, which wrap its output
                var hasText = false;
                var bounds = element.GetBounds(
                    _ =>
                    {
                        hasText = true;
                        return null;
                    },
                    applyClips: false);
                if (!hasText)
                {
                    var region = LimitRegion(ExtendFilterRegion(element, bounds, SceneGeometry.Inflate(bounds ?? default, (3 * deviation) + Math.Max(Math.Abs(offsetX), Math.Abs(offsetY)) + 1)));
                    definitions.Append(" filterUnits=\"userSpaceOnUse\" x=\"").Append(Number(region.X)).Append("\" y=\"").Append(Number(region.Y))
                        .Append("\" width=\"").Append(Number(region.Width)).Append("\" height=\"").Append(Number(region.Height)).Append('"');
                }
                else
                {
                    definitions.Append(" x=\"-50%\" y=\"-50%\" width=\"200%\" height=\"200%\"");
                }

                definitions.Append(" color-interpolation-filters=\"sRGB\">");
                switch (filter)
                {
                    case SceneBlurFilter:
                        definitions.Append("<feGaussianBlur stdDeviation=\"").Append(Number(deviation)).Append("\"/>");
                        break;

                    case SceneColorMatrixFilter colorMatrix:
                        definitions.Append("<feColorMatrix type=\"matrix\" values=\"").Append(string.Join(' ', colorMatrix.Values.Select(value => SvgNumber.Format(value, 6)))).Append("\"/>");
                        break;

                    case SceneDropShadowFilter shadow:
                        definitions.Append("<feGaussianBlur in=\"SourceAlpha\" stdDeviation=\"").Append(Number(deviation)).Append("\"/>")
                            .Append("<feOffset dx=\"").Append(Number(offsetX)).Append("\" dy=\"").Append(Number(offsetY)).Append("\" result=\"shadow\"/>")
                            .Append("<feFlood flood-color=\"").Append(shadow.Color.ToHexRgb()).Append('"');
                        if (!shadow.Color.IsOpaque)
                        {
                            definitions.Append(" flood-opacity=\"").Append(SvgNumber.Format(shadow.Color.Opacity, 3)).Append('"');
                        }

                        definitions.Append("/><feComposite in2=\"shadow\" operator=\"in\"/><feMerge><feMergeNode/><feMergeNode in=\"SourceGraphic\"/></feMerge>");
                        break;
                }

                definitions.Append("</filter>\n");
            }

            // The browsers draw nothing when the region does not touch the shapes of the element, before their own clips and
            // filters: the shadow of a shape that is cut by a clip can be far from the shape. The region is extended until it
            // touches them, and no further: some primitives fill it.
            static SceneBounds ExtendFilterRegion(SceneElement element, SceneBounds? bounds, SceneBounds region)
            {
                // Less than the margin of the region, and more than the rounding of the numbers
                const double Overlap = 0.5;
                if (bounds is null || SceneGeometry.GetGeometryBounds(element) is not { } shapes || !double.IsFinite(shapes.Right) || !double.IsFinite(shapes.Bottom))
                    return region;

                var (left, right) = Extend(region.X, region.Right, shapes.X, shapes.Right);
                var (top, bottom) = Extend(region.Y, region.Bottom, shapes.Y, shapes.Bottom);
                if (left == region.X && right == region.Right && top == region.Y && bottom == region.Bottom)
                    return region;

                return new SceneBounds(left, top, right - left, bottom - top);

                static (double Start, double End) Extend(double start, double end, double shapeStart, double shapeEnd)
                {
                    // Beyond the ends of the shapes, for the precision of the viewers (24 bits)
                    if (shapeEnd < start + Overlap)
                        return (shapeEnd - 1 - (Math.Abs(shapeEnd) * 1e-6), end);

                    if (shapeStart > end - Overlap)
                        return (start, shapeStart + 1 + (Math.Abs(shapeStart) * 1e-6));

                    return (start, end);
                }
            }

            // The region of a graph is its own, or the bounds of the element enlarged by the reach of the primitives
            // (with a margin of a pixel, as the other filters); the percentages of the bounding box for a text
            void AddFilterGraph(string id, SceneElement element, SceneFilterGraph graph)
            {
                definitions.Append("<filter id=\"").Append(Escape(id)).Append('"');
                var hasText = false;
                var bounds = element.GetBounds(
                    _ =>
                    {
                        hasText = true;
                        return null;
                    },
                    applyClips: false);
                var filterRegion = graph.Region;
                SceneBounds? defaultSubregion = null;
                if (filterRegion is null && !hasText)
                {
                    // The primitives keep the region that is not extended: a flood or a tile fills its subregion
                    var ownRegion = LimitRegion(SceneGeometry.Inflate(graph.GetRegion(bounds ?? default), 1));
                    filterRegion = LimitRegion(ExtendFilterRegion(element, bounds, ownRegion));
                    defaultSubregion = filterRegion == ownRegion ? null : ownRegion;
                }

                if (filterRegion is { } region)
                {
                    AppendRegion(" filterUnits=\"userSpaceOnUse\"", region);
                }
                else
                {
                    definitions.Append(" x=\"-50%\" y=\"-50%\" width=\"200%\" height=\"200%\"");
                }

                definitions.Append(" primitiveUnits=\"userSpaceOnUse\">");

                // The results the other primitives read are named after the index of their primitive
                var referenced = new HashSet<int>();
                foreach (var primitive in graph.Primitives)
                {
                    foreach (var input in primitive.GetInputs())
                    {
                        if (input.Kind is SceneFilterInputKind.Result)
                        {
                            referenced.Add(input.ResultIndex);
                        }
                    }
                }

                for (var i = 0; i < graph.Primitives.Count; i++)
                {
                    AppendPrimitive(graph.Primitives[i], filterRegion, defaultSubregion, referenced.Contains(i) ? "r" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
                }

                definitions.Append("</filter>\n");
                foreach (var (referenceId, contentId, origin) in newImageReferences)
                {
                    definitions.Append("<g id=\"").Append(Escape(referenceId)).Append("\" transform=\"translate(").Append(Number(-origin.X)).Append(' ').Append(Number(-origin.Y))
                        .Append(")\"><use href=\"#").Append(Escape(contentId)).Append("\"/></g>\n");
                }

                newImageReferences.Clear();
            }

            // The browsers place the element an image primitive refers to from the corner of the subregion of the primitive,
            // which is the region of the filter by default: the reference is a group that moves the element back
            string GetImageReference(SceneElement content, SceneBounds subregion)
            {
                var contentId = content.Id ?? _contentIds[content];
                if (Number(subregion.X) is "0" && Number(subregion.Y) is "0")
                    return contentId;

                var key = (content, new SceneBounds(subregion.X, subregion.Y, 0, 0));
                if (!imageReferences.TryGetValue(key, out var id))
                {
                    id = NextId("image", ref imageCount);
                    imageReferences.Add(key, id);
                    newImageReferences.Add((id, contentId, subregion));
                }

                return id;
            }

            void AppendRegion(string prefix, SceneBounds region)
            {
                definitions.Append(prefix).Append(" x=\"").Append(Number(region.X)).Append("\" y=\"").Append(Number(region.Y))
                    .Append("\" width=\"").Append(Number(region.Width)).Append("\" height=\"").Append(Number(region.Height)).Append('"');
            }

            void AppendPrimitive(SceneFilterPrimitive primitive, SceneBounds? filterRegion, SceneBounds? defaultSubregion, string? result)
            {
                // The corner of a region in percentages (an element with a text) is not known: the primitive has a subregion
                // that contains it, and that the region cuts
                var subregion = primitive.Subregion ?? defaultSubregion ?? (primitive is SceneImagePrimitive { IsInlineImage: false } && filterRegion is null ? new SceneBounds(-100_000, -100_000, 200_000, 200_000) : null);
                var (name, input) = primitive switch
                {
                    SceneGaussianBlurPrimitive blur => ("feGaussianBlur", blur.Input),
                    SceneOffsetPrimitive offset => ("feOffset", offset.Input),
                    SceneFloodPrimitive => ("feFlood", SceneFilterInput.Previous),
                    SceneCompositePrimitive composite => ("feComposite", composite.Input),
                    SceneBlendPrimitive blend => ("feBlend", blend.Input),
                    SceneMergePrimitive => ("feMerge", SceneFilterInput.Previous),
                    SceneMorphologyPrimitive morphology => ("feMorphology", morphology.Input),
                    SceneTurbulencePrimitive => ("feTurbulence", SceneFilterInput.Previous),
                    SceneDisplacementMapPrimitive displacement => ("feDisplacementMap", displacement.Input),
                    SceneConvolveMatrixPrimitive convolve => ("feConvolveMatrix", convolve.Input),
                    SceneDiffuseLightingPrimitive diffuse => ("feDiffuseLighting", diffuse.Input),
                    SceneSpecularLightingPrimitive specular => ("feSpecularLighting", specular.Input),
                    SceneComponentTransferPrimitive transfer => ("feComponentTransfer", transfer.Input),
                    SceneTilePrimitive tile => ("feTile", tile.Input),
                    SceneImagePrimitive => ("feImage", SceneFilterInput.Previous),
                    SceneColorMatrixPrimitive matrix => ("feColorMatrix", matrix.Input),
                    SceneDropShadowPrimitive shadow => ("feDropShadow", shadow.Input),
                    _ => throw new NotSupportedException($"The filter primitive '{primitive.GetType()}' is not supported."),
                };

                definitions.Append('<').Append(name);
                AppendInput("in", input);
                if (subregion is { } primitiveRegion)
                {
                    AppendRegion("", primitiveRegion);
                }

                if (primitive.ColorSpace is SceneFilterColorSpace.Srgb)
                {
                    definitions.Append(" color-interpolation-filters=\"sRGB\"");
                }

                if (result is not null)
                {
                    definitions.Append(" result=\"").Append(result).Append('"');
                }

                var children = new StringBuilder();
                switch (primitive)
                {
                    case SceneGaussianBlurPrimitive blur:
                        AppendPair("stdDeviation", blur.StandardDeviationX, blur.StandardDeviationY);
                        AppendEdgeMode(blur.EdgeMode, SceneFilterEdgeMode.None);
                        break;

                    case SceneOffsetPrimitive offset:
                        AppendNumber("dx", offset.OffsetX);
                        AppendNumber("dy", offset.OffsetY);
                        break;

                    case SceneFloodPrimitive flood:
                        AppendColor("flood", flood.Color);
                        break;

                    case SceneCompositePrimitive composite:
                        AppendInput("in2", composite.Input2);
                        definitions.Append(" operator=\"").Append(composite.Operator switch
                        {
                            SceneCompositeOperator.In => "in",
                            SceneCompositeOperator.Out => "out",
                            SceneCompositeOperator.Atop => "atop",
                            SceneCompositeOperator.Xor => "xor",
                            SceneCompositeOperator.Lighter => "lighter",
                            SceneCompositeOperator.Arithmetic => "arithmetic",
                            _ => "over",
                        }).Append('"');
                        if (composite.Operator is SceneCompositeOperator.Arithmetic)
                        {
                            AppendFactor("k1", composite.K1);
                            AppendFactor("k2", composite.K2);
                            AppendFactor("k3", composite.K3);
                            AppendFactor("k4", composite.K4);
                        }

                        break;

                    case SceneBlendPrimitive blend:
                        AppendInput("in2", blend.Input2);
                        definitions.Append(" mode=\"").Append(BlendModeName(blend.Mode) ?? "normal").Append('"');
                        break;

                    case SceneMergePrimitive merge:
                        foreach (var mergeInput in merge.Inputs)
                        {
                            children.Append("<feMergeNode");
                            AppendInputTo(children, "in", mergeInput);
                            children.Append("/>");
                        }

                        break;

                    case SceneMorphologyPrimitive morphology:
                        if (morphology.Operator is SceneMorphologyOperator.Dilate)
                        {
                            definitions.Append(" operator=\"dilate\"");
                        }

                        AppendPair("radius", morphology.RadiusX, morphology.RadiusY);
                        break;

                    case SceneTurbulencePrimitive turbulence:
                        if (turbulence.Type is SceneTurbulenceType.FractalNoise)
                        {
                            definitions.Append(" type=\"fractalNoise\"");
                        }

                        definitions.Append(" baseFrequency=\"").Append(Factor(turbulence.BaseFrequencyX));
                        if (turbulence.BaseFrequencyY != turbulence.BaseFrequencyX)
                        {
                            definitions.Append(' ').Append(Factor(turbulence.BaseFrequencyY));
                        }

                        definitions.Append("\" numOctaves=\"").Append(turbulence.Octaves.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
                        definitions.Append(" seed=\"").Append(turbulence.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
                        if (turbulence.StitchTiles)
                        {
                            definitions.Append(" stitchTiles=\"stitch\"");
                        }

                        break;

                    case SceneDisplacementMapPrimitive displacement:
                        AppendInput("in2", displacement.Map);
                        AppendNumber("scale", displacement.Scale);
                        if (displacement.XChannel is not SceneColorChannel.Alpha)
                        {
                            definitions.Append(" xChannelSelector=\"").Append(ChannelName(displacement.XChannel)).Append('"');
                        }

                        if (displacement.YChannel is not SceneColorChannel.Alpha)
                        {
                            definitions.Append(" yChannelSelector=\"").Append(ChannelName(displacement.YChannel)).Append('"');
                        }

                        break;

                    case SceneConvolveMatrixPrimitive convolve:
                        definitions.Append(" order=\"").Append(convolve.OrderX.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        if (convolve.OrderY != convolve.OrderX)
                        {
                            definitions.Append(' ').Append(convolve.OrderY.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }

                        definitions.Append("\" kernelMatrix=\"").Append(string.Join(' ', convolve.Kernel.Select(Factor))).Append('"');
                        if (convolve.Divisor is { } divisor)
                        {
                            AppendFactor("divisor", divisor);
                        }

                        if (convolve.Bias != 0)
                        {
                            AppendFactor("bias", convolve.Bias);
                        }

                        if (convolve.TargetX is { } targetX)
                        {
                            definitions.Append(" targetX=\"").Append(targetX.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
                        }

                        if (convolve.TargetY is { } targetY)
                        {
                            definitions.Append(" targetY=\"").Append(targetY.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
                        }

                        AppendEdgeMode(convolve.EdgeMode, SceneFilterEdgeMode.Duplicate);
                        if (convolve.PreserveAlpha)
                        {
                            definitions.Append(" preserveAlpha=\"true\"");
                        }

                        break;

                    case SceneDiffuseLightingPrimitive diffuse:
                        AppendFactor("surfaceScale", diffuse.SurfaceScale);
                        AppendFactor("diffuseConstant", diffuse.DiffuseConstant);
                        definitions.Append(" lighting-color=\"").Append(diffuse.Color.ToHexRgb()).Append('"');
                        AppendLight(children, diffuse.Light);
                        break;

                    case SceneSpecularLightingPrimitive specular:
                        AppendFactor("surfaceScale", specular.SurfaceScale);
                        AppendFactor("specularConstant", specular.SpecularConstant);
                        AppendFactor("specularExponent", specular.SpecularExponent);
                        definitions.Append(" lighting-color=\"").Append(specular.Color.ToHexRgb()).Append('"');
                        AppendLight(children, specular.Light);
                        break;

                    case SceneComponentTransferPrimitive transfer:
                        AppendTransferFunction(children, "feFuncR", transfer.Red);
                        AppendTransferFunction(children, "feFuncG", transfer.Green);
                        AppendTransferFunction(children, "feFuncB", transfer.Blue);
                        AppendTransferFunction(children, "feFuncA", transfer.Alpha);
                        break;

                    case SceneImagePrimitive { IsInlineImage: true, Content: SceneImage image }:
                        definitions.Append(" preserveAspectRatio=\"").Append(AspectRatioValue(image.Alignment, image.Slice) ?? "xMidYMid").Append("\" href=\"").Append(Escape("data:" + image.MediaType + ";base64," + Convert.ToBase64String(image.Data.Span))).Append('"');
                        break;

                    case SceneImagePrimitive reference:
                        definitions.Append(" href=\"#").Append(Escape(GetImageReference(reference.Content, (subregion ?? filterRegion)!.Value))).Append('"');
                        break;

                    case SceneColorMatrixPrimitive matrix:
                        definitions.Append(" type=\"matrix\" values=\"").Append(string.Join(' ', matrix.Values.Select(Factor))).Append('"');
                        break;

                    case SceneDropShadowPrimitive shadow:
                        AppendNumber("dx", shadow.OffsetX);
                        AppendNumber("dy", shadow.OffsetY);
                        AppendPair("stdDeviation", shadow.StandardDeviationX, shadow.StandardDeviationY);
                        AppendColor("flood", shadow.Color);
                        break;
                }

                if (children.Length is 0)
                {
                    definitions.Append("/>");
                }
                else
                {
                    definitions.Append('>').Append(children).Append("</").Append(name).Append('>');
                }
            }

            void AppendInput(string attribute, SceneFilterInput input) => AppendInputTo(definitions, attribute, input);

            static void AppendInputTo(StringBuilder builder, string attribute, SceneFilterInput input)
            {
                var value = input.Kind switch
                {
                    SceneFilterInputKind.SourceGraphic => "SourceGraphic",
                    SceneFilterInputKind.SourceAlpha => "SourceAlpha",
                    SceneFilterInputKind.Result => "r" + input.ResultIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    _ => null,
                };

                if (value is not null)
                {
                    builder.Append(' ').Append(attribute).Append("=\"").Append(value).Append('"');
                }
            }

            void AppendNumber(string attribute, double value) => definitions.Append(' ').Append(attribute).Append("=\"").Append(Number(value)).Append('"');

            void AppendFactor(string attribute, double value) => definitions.Append(' ').Append(attribute).Append("=\"").Append(Factor(value)).Append('"');

            // One value when both are equal, as SVG reads it
            void AppendPair(string attribute, double x, double y)
            {
                definitions.Append(' ').Append(attribute).Append("=\"").Append(Number(x));
                if (y != x)
                {
                    definitions.Append(' ').Append(Number(y));
                }

                definitions.Append('"');
            }

            void AppendColor(string prefix, SceneColor color)
            {
                definitions.Append(' ').Append(prefix).Append("-color=\"").Append(color.ToHexRgb()).Append('"');
                if (!color.IsOpaque)
                {
                    definitions.Append(' ').Append(prefix).Append("-opacity=\"").Append(SvgNumber.Format(color.Opacity, 3)).Append('"');
                }
            }

            void AppendEdgeMode(SceneFilterEdgeMode mode, SceneFilterEdgeMode defaultMode)
            {
                if (mode == defaultMode)
                    return;

                definitions.Append(" edgeMode=\"").Append(mode switch
                {
                    SceneFilterEdgeMode.Duplicate => "duplicate",
                    SceneFilterEdgeMode.Wrap => "wrap",
                    SceneFilterEdgeMode.Mirror => "mirror",
                    _ => "none",
                }).Append('"');
            }

            void AppendLight(StringBuilder builder, SceneLightSource light)
            {
                switch (light)
                {
                    case SceneDistantLight distant:
                        builder.Append("<feDistantLight azimuth=\"").Append(Factor(distant.Azimuth)).Append("\" elevation=\"").Append(Factor(distant.Elevation)).Append("\"/>");
                        break;

                    case ScenePointLight point:
                        builder.Append("<fePointLight x=\"").Append(Number(point.X)).Append("\" y=\"").Append(Number(point.Y)).Append("\" z=\"").Append(Number(point.Z)).Append("\"/>");
                        break;

                    case SceneSpotLight spot:
                        builder.Append("<feSpotLight x=\"").Append(Number(spot.X)).Append("\" y=\"").Append(Number(spot.Y)).Append("\" z=\"").Append(Number(spot.Z))
                            .Append("\" pointsAtX=\"").Append(Number(spot.PointsAtX)).Append("\" pointsAtY=\"").Append(Number(spot.PointsAtY)).Append("\" pointsAtZ=\"").Append(Number(spot.PointsAtZ)).Append('"');
                        if (spot.SpecularExponent != 1)
                        {
                            builder.Append(" specularExponent=\"").Append(Factor(spot.SpecularExponent)).Append('"');
                        }

                        if (spot.LimitingConeAngle is { } cone)
                        {
                            builder.Append(" limitingConeAngle=\"").Append(Factor(cone)).Append('"');
                        }

                        builder.Append("/>");
                        break;
                }
            }

            static void AppendTransferFunction(StringBuilder builder, string name, SceneTransferFunction function)
            {
                if (function.Kind is SceneTransferFunctionKind.Identity)
                    return;

                builder.Append('<').Append(name).Append(" type=\"");
                switch (function.Kind)
                {
                    case SceneTransferFunctionKind.Table or SceneTransferFunctionKind.Discrete:
                        builder.Append(function.Kind is SceneTransferFunctionKind.Table ? "table" : "discrete").Append("\" tableValues=\"").Append(string.Join(' ', function.Values.Select(Factor)));
                        break;

                    case SceneTransferFunctionKind.Linear:
                        builder.Append("linear\" slope=\"").Append(Factor(function.Slope)).Append("\" intercept=\"").Append(Factor(function.Intercept));
                        break;

                    case SceneTransferFunctionKind.Gamma:
                        builder.Append("gamma\" amplitude=\"").Append(Factor(function.Amplitude)).Append("\" exponent=\"").Append(Factor(function.Exponent)).Append("\" offset=\"").Append(Factor(function.Offset));
                        break;
                }

                builder.Append("\"/>");
            }

            static string ChannelName(SceneColorChannel channel) => channel switch
            {
                SceneColorChannel.Red => "R",
                SceneColorChannel.Green => "G",
                SceneColorChannel.Blue => "B",
                _ => "A",
            };

            // The factors of the primitives (weights, constants, frequencies, angles) have six decimals, as the color matrices
            static string Factor(double value) => SvgNumber.Format(value, 6);

            static double Sanitize(double deviation) => deviation > 0 && double.IsFinite(deviation) ? deviation : 0;

            static double Finite(double value) => double.IsFinite(value) ? value : 0;

            // The identifier is set before the content is visited: a marker drawn on its own content is not visited again
            void AddMarker(SceneMarker? marker)
            {
                if (marker is null || _ids.ContainsKey(marker))
                    return;

                var markerId = NextId("marker", ref markerCount);
                _ids[marker] = markerId;
                _markers.Add((markerId, marker));
                Visit(marker.Content);
            }

            void AddPaint(ScenePaint? paint)
            {
                if (paint is PatternPaint pattern)
                {
                    // The identifier is set before the content is visited: a pattern that paints with itself is not visited again
                    if (_ids.ContainsKey(pattern))
                        return;

                    var patternId = NextId("pattern", ref patternCount);
                    _ids[pattern] = patternId;
                    _patterns.Add((patternId, pattern));
                    Visit(pattern.Content);
                    return;
                }

                if (paint is not SceneGradientPaint || _ids.ContainsKey(paint))
                    return;

                var id = NextId("gradient", ref gradientCount);
                _ids[paint] = id;
                IReadOnlyList<SceneGradientStop> stops;
                string elementName;

                // A gradient without length or radius paints the color of its last stop: so does one that is not finite
                var isFinite = SceneValues.HasFiniteGeometry((SceneGradientPaint)paint);
                if (paint is LinearGradientPaint gradient)
                {
                    elementName = "linearGradient";
                    stops = gradient.Stops;
                    definitions.Append("<linearGradient id=\"").Append(Escape(id)).Append("\" gradientUnits=\"userSpaceOnUse\" x1=\"").Append(Number(isFinite ? gradient.X1 : 0))
                        .Append("\" y1=\"").Append(Number(isFinite ? gradient.Y1 : 0)).Append("\" x2=\"").Append(Number(isFinite ? gradient.X2 : 0))
                        .Append("\" y2=\"").Append(Number(isFinite ? gradient.Y2 : 0)).Append('"');
                }
                else
                {
                    var radial = (RadialGradientPaint)paint;
                    elementName = "radialGradient";
                    stops = radial.Stops;
                    definitions.Append("<radialGradient id=\"").Append(Escape(id)).Append("\" gradientUnits=\"userSpaceOnUse\" cx=\"").Append(Number(radial.CenterX))
                        .Append("\" cy=\"").Append(Number(radial.CenterY)).Append("\" r=\"").Append(Number(isFinite ? radial.Radius : 0)).Append('"');
                    if (radial.FocalX != radial.CenterX || radial.FocalY != radial.CenterY)
                    {
                        definitions.Append(" fx=\"").Append(Number(radial.FocalX)).Append("\" fy=\"").Append(Number(radial.FocalY)).Append('"');
                    }

                    if (radial.FocalRadius > 0 && double.IsFinite(radial.FocalRadius))
                    {
                        definitions.Append(" fr=\"").Append(Number(radial.FocalRadius)).Append('"');
                    }
                }

                var gradientPaint = (SceneGradientPaint)paint;
                switch (gradientPaint.Spread)
                {
                    case SceneGradientSpread.Repeat:
                        definitions.Append(" spreadMethod=\"repeat\"");
                        break;
                    case SceneGradientSpread.Reflect:
                        definitions.Append(" spreadMethod=\"reflect\"");
                        break;
                }

                if (gradientPaint.Transform is { } gradientTransform)
                {
                    definitions.Append(" gradientTransform=\"").Append(Escape(Transform(gradientTransform))).Append('"');
                }

                definitions.Append(">\n");

                foreach (var stop in stops)
                {
                    definitions.Append("<stop offset=\"").Append(SvgNumber.Format(SceneValues.GetStopOffset(stop.Offset), 4)).Append("\" stop-color=\"").Append(stop.Color.ToHexRgb()).Append('"');
                    if (!stop.Color.IsOpaque)
                    {
                        definitions.Append(" stop-opacity=\"").Append(SvgNumber.Format(stop.Color.Opacity, 3)).Append('"');
                    }

                    definitions.Append("/>\n");
                }

                definitions.Append("</").Append(elementName).Append(">\n");
            }
        }

        private void WriteElement(SceneElement element) => WriteElement(element, element.Id ?? _contentIds.GetValueOrDefault(element));

        private void WriteElement(SceneElement element, string? id)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            _pendingId = id;
            if (!string.IsNullOrEmpty(element.Hyperlink))
            {
                StartTag("a");
                Attribute("href", element.Hyperlink);
                output.Write(">\n");
                WriteLinkedElement(element);
                output.Write("</a>\n");
                return;
            }

            WriteLinkedElement(element);
        }

        // An element with a transform (or a rotated text) and a mask, a filter or a clipping path is wrapped in a group
        // that has them: they are in the coordinates of its parent, as for a group
        private void WriteLinkedElement(SceneElement element)
        {
            var hasTransform = element.Transform is not null || element is SceneText { Path: null } text && text.Rotation != 0;
            if (element is not SceneGroup && hasTransform && (element.Mask is not null || element.Filter is not null || element.ClippingPath is not null))
            {
                StartTag("g");
                EffectAttributes(element);
                output.Write(">\n");
                _effectsOnWrapper = element;
                WriteElementContent(element);
                _effectsOnWrapper = null;
                output.Write("</g>\n");
                return;
            }

            WriteElementContent(element);
        }

        private void WriteElementContent(SceneElement element)
        {
            switch (element)
            {
                case SceneGroup group:
                    WriteGroupContent(group);
                    break;

                case SceneRectangle rectangle:
                    StartTag("rect");
                    Attribute("x", rectangle.X);
                    Attribute("y", rectangle.Y);
                    Attribute("width", rectangle.Width);
                    Attribute("height", rectangle.Height);
                    CornerAttribute(rectangle);

                    ShapeAttributes(rectangle);
                    EndElement("rect", rectangle);
                    break;

                case SceneCircle circle:
                    StartTag("circle");
                    Attribute("cx", circle.CenterX);
                    Attribute("cy", circle.CenterY);
                    Attribute("r", circle.Radius);
                    ShapeAttributes(circle);
                    EndElement("circle", circle);
                    break;

                case SceneLine line:
                    StartTag("line");
                    Attribute("x1", line.X1);
                    Attribute("y1", line.Y1);
                    Attribute("x2", line.X2);
                    Attribute("y2", line.Y2);
                    ShapeAttributes(line, isLine: true);
                    MarkerAttributes(line.MarkerStart, null, line.MarkerEnd);
                    EndElement("line", line);
                    break;

                case ScenePath path:
                    StartTag("path");
                    PathAttribute(path.Data, keepVertices: path.MarkerMid is not null);
                    if (path.FillRule is SceneFillRule.EvenOdd)
                    {
                        Attribute("fill-rule", "evenodd");
                    }

                    ShapeAttributes(path);
                    MarkerAttributes(path.MarkerStart, path.MarkerMid, path.MarkerEnd);
                    EndElement("path", path);
                    break;

                case SceneText text:
                    WriteText(text);
                    break;

                // A use in its own content draws nothing: it is an empty group, which the uses that refer to it can draw
                case SceneUse use when _graph.IsCircular(use):
                    if (_pendingId is not null)
                    {
                        StartTag("g");
                        output.Write("/>\n");
                    }

                    break;

                case SceneUse use:
                    StartTag("use");
                    Attribute("href", "#" + (use.Content.Id ?? _contentIds[use.Content]));
                    CommonAttributes(use);
                    EndElement("use", use);
                    break;

                case SceneImage image:
                    StartTag("image");
                    Attribute("x", image.X);
                    Attribute("y", image.Y);
                    Attribute("width", image.Width);
                    Attribute("height", image.Height);
                    Attribute("preserveAspectRatio", AspectRatioValue(image.Alignment, image.Slice) ?? "xMidYMid");
                    Attribute("href", "data:" + image.MediaType + ";base64," + Convert.ToBase64String(image.Data.Span));
                    CommonAttributes(image);
                    EndElement("image", image);
                    break;
            }
        }

        // The radius is limited by both sides: a viewer limits rx to half the width and ry to half the height, so a radius
        // larger than half a side would draw the corners of an ellipse
        private void CornerAttribute(SceneRectangle rectangle)
        {
            if (rectangle.CornerRadius > 0)
            {
                var limit = Math.Min(rectangle.Width, rectangle.Height) / 2;
                Attribute("rx", rectangle.CornerRadius > limit && limit > 0 ? limit : rectangle.CornerRadius);
            }
        }

        private void WriteGroupContent(SceneGroup group)
        {
            // The clips are in the coordinates of the parent: an outer group clips, an inner one transforms. The last
            // clip is on the group itself when it has no transform.
            // The blend mode, the opacity, the mask, the clips and the filter apply in this order, from the outside. The
            // opacity is on the group itself, unless the group has a filter: it applies after the filter, which can
            // change the alpha (a color matrix)
            List<(string Name, string Value)> layers = [];
            if (BlendModeName(group.BlendMode) is { } blendMode)
            {
                layers.Add(("style", "mix-blend-mode:" + blendMode));
            }

            if (HasOuterOpacity(group))
            {
                layers.Add(("opacity", SvgNumber.Format(Math.Max(0, group.Opacity), 3)));
            }

            if (group.Mask is { } mask && _maskIds.TryGetValue(mask, out var maskId))
            {
                layers.Add(("mask", "url(#" + maskId + ")"));
            }

            if (_ids.TryGetValue(group, out var clipId))
            {
                layers.Add(("clip-path", "url(#" + clipId + ")"));
            }

            if (_clipPathIds.TryGetValue(group, out var clipPathId))
            {
                layers.Add(("clip-path", "url(#" + clipPathId + ")"));
            }

            if (group.ClippingPath is { } clippingPath)
            {
                layers.Add(("clip-path", "url(#" + GetClipPathId(clippingPath, transform: null) + ")"));
            }

            if (_filterIds.TryGetValue(group, out var filterId))
            {
                layers.Add(("filter", "url(#" + filterId + ")"));
            }

            var outerClips = group.Transform is null && layers.Count > 0 ? layers.Count - 1 : layers.Count;
            for (var i = 0; i < outerClips; i++)
            {
                StartTag("g");
                Attribute(layers[i].Name, layers[i].Value);
                output.Write(">\n");
            }

            StartTag("g");
            CommonAttributes(group);
            if (group.Transform is { } transform)
            {
                TransformAttribute(transform);
            }
            else if (layers.Count > 0)
            {
                Attribute(layers[^1].Name, layers[^1].Value);
            }

            output.Write(">\n");
            WriteTooltip(group);
            if (group.ViewBox is { } viewBox)
            {
                // A nested svg element maps its view box to its viewport, and cuts what is outside of it. A view box that
                // draws nothing has no children, except in definitions when a use draws one of them.
                if (viewBox.GetTransform() is null)
                {
                    if (group.Children.SelectMany(SceneTree.GetDescendants).Any(_useTargets.Contains))
                    {
                        output.Write("<defs>\n");
                        foreach (var child in group.Children)
                        {
                            WriteElement(child);
                        }

                        output.Write("</defs>\n");
                    }
                }
                else
                {
                    output.Write("<svg");
                    Attribute("x", viewBox.Viewport.X);
                    Attribute("y", viewBox.Viewport.Y);
                    Attribute("width", viewBox.Viewport.Width);
                    Attribute("height", viewBox.Viewport.Height);
                    Attribute("viewBox", Number(viewBox.Box.X) + " " + Number(viewBox.Box.Y) + " " + Number(viewBox.Box.Width) + " " + Number(viewBox.Box.Height));
                    if (AspectRatioValue(viewBox) is { } aspectRatio)
                    {
                        Attribute("preserveAspectRatio", aspectRatio);
                    }

                    output.Write(">\n");
                    foreach (var child in group.Children)
                    {
                        WriteElement(child);
                    }

                    output.Write("</svg>\n");
                }
            }
            else
            {
                foreach (var child in group.Children)
                {
                    WriteElement(child);
                }
            }

            output.Write("</g>\n");
            for (var i = 0; i < outerClips; i++)
            {
                output.Write("</g>\n");
            }
        }

        private void WriteText(SceneText text, string? clipPathId = null)
        {
            StartTag("text");
            var textPathId = _textPathIds.GetValueOrDefault(text);
            if (textPathId is null)
            {
                Attribute("x", text.X);
                Attribute("y", text.Y);
            }
            switch (text.Anchor)
            {
                case SceneTextAnchor.Middle:
                    Attribute("text-anchor", "middle");
                    break;
                case SceneTextAnchor.End:
                    Attribute("text-anchor", "end");
                    break;
            }

            if (text.Direction is SceneTextDirection.RightToLeft)
            {
                Attribute("direction", "rtl");
            }

            if (BaselineValue(text.Baseline) is { } baseline)
            {
                Attribute("dominant-baseline", baseline);
            }

            if (text.Font.Family is { } family && !string.Equals(family, _scene.FontFamily, StringComparison.Ordinal))
            {
                Attribute("font-family", FamilyList(family));
            }

            Attribute("font-size", Math.Max(0, text.Font.Size));
            // 700 is written "bold", as before the weights; the other weights are numbers
            switch (text.Font.ClampedWeight)
            {
                case SceneFont.NormalWeight:
                    break;
                case SceneFont.BoldWeight:
                    Attribute("font-weight", "bold");
                    break;
                case var weight:
                    Attribute("font-weight", weight.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
            }

            // The lines of a text are drawn under its spans too, and a span cannot remove them: with spans, each span has
            // its lines. SVG paints the lines with the fill of the element that has them: lines of another paint are on
            // the text, and the glyphs in a tspan with their own fill.
            var (fill, fillColor) = TextPlacement.GetFill(text, null);
            var decoration = text.Spans.Count is 0 ? DecorationValue(text.Decorations) : null;
            var decorationFill = decoration is not null && text.DecorationFill is { } linePaint && !TextPlacement.IsSamePaint((linePaint, default), (fill, fillColor)) ? linePaint : null;
            if (decoration is not null)
            {
                Attribute("text-decoration", decoration);
            }

            if (text.Font.Italic)
            {
                Attribute("font-style", "italic");
            }

            if (TextSpacing.Normalize(text.LetterSpacing) is not 0 and var letterSpacing)
            {
                Attribute("letter-spacing", letterSpacing);
            }

            if (TextSpacing.Normalize(text.WordSpacing) is not 0 and var wordSpacing)
            {
                Attribute("word-spacing", wordSpacing);
            }

            if (text.TextLength is { } length && length >= 0 && double.IsFinite(length))
            {
                // textLength is the length with the shifts of the spans, TextLength the one of the advances. The shifts of
                // the first span move the whole text; from right to left, a shift to the right makes the text shorter.
                var shifts = 0.0;
                foreach (var span in text.Spans.Where(span => span.Text.Length > 0).Skip(1))
                {
                    shifts += double.IsFinite(span.Dx) ? span.Dx : 0;
                }

                Attribute("textLength", Math.Max(0, text.Direction is SceneTextDirection.RightToLeft ? length - shifts : length + shifts));
                if (text.LengthAdjust is SceneTextLengthAdjust.SpacingAndGlyphs)
                {
                    Attribute("lengthAdjust", "spacingAndGlyphs");
                }
            }

            if (decorationFill is not null)
            {
                Paint("fill", decorationFill);
            }
            else
            {
                Fill(fill, fillColor);
            }

            if (TextPlacement.HasStroke(text))
            {
                if (text.Stroke is not null)
                {
                    Paint("stroke", text.Stroke);
                }

                TextStrokeAttributes(text);
                if (TextPlacement.IsStrokeFirst(text.PaintOrder))
                {
                    Attribute("paint-order", "stroke");
                }
            }

            // The rotation applies before the transform: it is on its right. In a clipping path, the transform has the
            // transforms of the groups of its content.
            var hasRotation = text.Rotation != 0 && textPathId is null;
            var textTransform = _inClipPath ? _clipTextTransform : text.Transform;
            if (textTransform is not null || hasRotation)
            {
                StartAttribute("transform");
                if (textTransform is { } transformValue)
                {
                    WriteTransform(transformValue);
                    if (hasRotation)
                    {
                        output.Write(' ');
                    }
                }

                if (hasRotation)
                {
                    output.Write("rotate(");
                    WriteNumber(text.Rotation, _precision);
                    output.Write(' ');
                    WriteNumber(text.X, _precision);
                    output.Write(' ');
                    WriteNumber(text.Y, _precision);
                    output.Write(')');
                }

                output.Write('"');
            }

            // A viewer collapses the spaces of a text, and drops the ones at its start and at its end
            if (HasPreservedSpaces(text))
            {
                Attribute("xml:space", "preserve");
            }

            CommonAttributes(text);
            if (clipPathId is not null)
            {
                Attribute("clip-path", "url(#" + clipPathId + ")");
            }

            output.Write('>');
            if (!string.IsNullOrEmpty(text.Tooltip))
            {
                output.Write("<title>");
                output.Write(Escape(text.Tooltip));
                output.Write("</title>");
            }

            if (textPathId is not null)
            {
                output.Write("<textPath");
                Attribute("href", "#" + textPathId);
                if (text.PathStartOffset != 0 && double.IsFinite(text.PathStartOffset))
                {
                    Attribute("startOffset", text.PathStartOffset);
                }

                output.Write('>');
            }

            if (text.Spans.Count is 0)
            {
                if (decorationFill is not null)
                {
                    output.Write("<tspan");
                    Fill(fill, fillColor);
                    ResetOpacity("fill-opacity", fill, fillColor, decorationFill, default);
                    output.Write('>');
                    output.Write(Escape(TextPlacement.NormalizeWhiteSpace(text.Text)));
                    output.Write("</tspan>");
                }
                else
                {
                    output.Write(Escape(TextPlacement.NormalizeWhiteSpace(text.Text)));
                }
            }
            else
            {
                // A viewer orders the characters of the whole text: the spans of a text that has another direction than
                // from left to right are isolated from each other, so they keep their order
                var isolation = GetSpanIsolation(text);
                foreach (var span in text.Spans)
                {
                    WriteSpan(text, span, onPath: textPathId is not null, isolation);
                }
            }

            if (textPathId is not null)
            {
                output.Write("</textPath>");
            }

            output.Write("</text>\n");
        }

        private static bool HasPreservedSpaces(SceneText text)
        {
            var isAfterSpace = true;
            if (text.Spans.Count is 0)
                return HasCollapsedSpace(text.Text, ref isAfterSpace) || (isAfterSpace && text.Text.Length > 0);

            var isEmpty = true;
            foreach (var span in text.Spans)
            {
                if (HasCollapsedSpace(span.Text, ref isAfterSpace))
                    return true;

                isEmpty &= span.Text.Length is 0;
            }

            return isAfterSpace && !isEmpty;

            static bool HasCollapsedSpace(string value, ref bool isAfterSpace)
            {
                for (var i = 0; i < value.Length; i++)
                {
                    // CR LF is one space
                    var isSpace = value[i] is ' ' or '\t' or '\n' or '\r';
                    if (value[i] is '\r' && i + 1 < value.Length && value[i + 1] is '\n')
                    {
                        i++;
                    }

                    if (isSpace && isAfterSpace)
                        return true;

                    isAfterSpace = isSpace;
                }

                return false;
            }
        }

        // The value of unicode-bidi of the spans, or null when their order does not depend on it. From left to right, each
        // span has the direction of its first strong character, as in the other renderers.
        private static string? GetSpanIsolation(SceneText text)
        {
            if (text.Spans.Count(span => span.Text.Length > 0) < 2)
                return null;

            if (text.Direction is SceneTextDirection.RightToLeft)
                return "isolate";

            return text.Spans.Any(span => HasRightToLeftCharacter(span.Text)) ? "plaintext" : null;

            static bool HasRightToLeftCharacter(string value)
            {
                // The first characters written from right to left are the ones of Hebrew
                if (!value.AsSpan().ContainsAnyInRange('\u0590', '\uFFFF'))
                    return false;

                foreach (var rune in value.EnumerateRunes())
                {
                    if (rune.Value >= 0x590 && UnicodeProperties.GetBidiClass(rune.Value) is UnicodeBidirectionalCategory.RightToLeft or UnicodeBidirectionalCategory.RightToLeftArabic or UnicodeBidirectionalCategory.ArabicNumber or UnicodeBidirectionalCategory.RightToLeftEmbedding or UnicodeBidirectionalCategory.RightToLeftOverride or UnicodeBidirectionalCategory.RightToLeftIsolate)
                        return true;
                }

                return false;
            }
        }

        // A span is a tspan with the attributes that differ from the text, or its characters when it has none. A span
        // whose lines have another paint than its glyphs has them, and its glyphs are in a tspan with their own fill.
        private void WriteSpan(SceneText text, SceneTextSpan span, bool onPath, string? isolation)
        {
            var font = span.Font ?? text.Font;
            var (fill, fillColor) = TextPlacement.GetFill(text, span);
            var (textFill, textFillColor) = TextPlacement.GetFill(text, null);
            var hasFill = !TextPlacement.IsSamePaint((fill, fillColor), (textFill, textFillColor));
            var stroke = TextPlacement.HasStrokeWidth(text) ? span.Stroke : null;
            var hasStroke = stroke is not null && !ReferenceEquals(stroke, text.Stroke);
            var decoration = DecorationValue(span.Decorations ?? text.Decorations);
            var decorationFill = decoration is not null && (span.DecorationFill ?? text.DecorationFill) is { } linePaint && !TextPlacement.IsSamePaint((linePaint, default), (fill, fillColor)) ? linePaint : null;
            var letterSpacing = TextSpacing.Normalize(span.LetterSpacing ?? text.LetterSpacing);
            var wordSpacing = TextSpacing.Normalize(span.WordSpacing ?? text.WordSpacing);
            var hasLetterSpacing = letterSpacing != TextSpacing.Normalize(text.LetterSpacing);
            var hasWordSpacing = wordSpacing != TextSpacing.Normalize(text.WordSpacing);
            var x = !onPath && span.X is { } spanX && double.IsFinite(spanX) ? spanX : (double?)null;
            var y = !onPath && span.Y is { } spanY && double.IsFinite(spanY) ? spanY : (double?)null;
            var dx = double.IsFinite(span.Dx) ? span.Dx : 0;
            var dy = double.IsFinite(span.Dy) ? span.Dy : 0;
            var rotate = onPath ? 0 : TextPlacement.GetGlyphRotation(span);
            var shift = double.IsFinite(span.BaselineShift) ? span.BaselineShift : 0;
            var hasPosition = x is not null || y is not null || dx != 0 || dy != 0 || rotate != 0 || shift != 0;
            var hasStyle = font != text.Font || hasFill || hasStroke || decoration is not null || hasLetterSpacing || hasWordSpacing || hasPosition;
            isolation = span.Text.Length is 0 ? null : isolation;
            if (!hasStyle && isolation is null)
            {
                output.Write(Escape(TextPlacement.NormalizeWhiteSpace(span.Text)));
                return;
            }

            output.Write("<tspan");
            if (x is { } xValue)
            {
                Attribute("x", xValue);
            }

            if (y is { } yValue)
            {
                Attribute("y", yValue);
            }

            if (dx != 0)
            {
                Attribute("dx", dx);
            }

            if (dy != 0)
            {
                Attribute("dy", dy);
            }

            if (isolation is not null)
            {
                Attribute("unicode-bidi", isolation);
            }

            if (rotate != 0)
            {
                Attribute("rotate", rotate);
            }

            if (shift != 0)
            {
                Attribute("baseline-shift", shift);
            }

            if (!string.Equals(font.Family, text.Font.Family, StringComparison.Ordinal))
            {
                Attribute("font-family", FamilyList(font.Family ?? _scene.FontFamily));
            }

            if (font.Size != text.Font.Size)
            {
                Attribute("font-size", Math.Max(0, font.Size));
            }

            if (font.ClampedWeight != text.Font.ClampedWeight)
            {
                Attribute("font-weight", font.ClampedWeight switch
                {
                    SceneFont.NormalWeight => "normal",
                    SceneFont.BoldWeight => "bold",
                    var weight => weight.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
            }

            if (font.Italic != text.Font.Italic)
            {
                Attribute("font-style", font.Italic ? "italic" : "normal");
            }

            if (decorationFill is not null)
            {
                // The lines have the fill of the tspan, the glyphs the fill of the inner tspan
                Paint("fill", decorationFill);
                ResetOpacity("fill-opacity", decorationFill, default, textFill, textFillColor);
            }
            else if (hasFill)
            {
                // A span inherits the opacity of the text: an opaque span of a translucent text resets it
                Fill(fill, fillColor);
                ResetOpacity("fill-opacity", fill, fillColor, textFill, textFillColor);
            }

            if (decoration is not null)
            {
                Attribute("text-decoration", decoration);
            }

            if (hasStroke)
            {
                Paint("stroke", stroke);
                ResetOpacity("stroke-opacity", stroke, default, text.Stroke, default);
            }

            if (hasLetterSpacing)
            {
                Attribute("letter-spacing", letterSpacing);
            }

            if (hasWordSpacing)
            {
                Attribute("word-spacing", wordSpacing);
            }

            output.Write('>');
            if (decorationFill is not null)
            {
                output.Write("<tspan");
                Fill(fill, fillColor);
                ResetOpacity("fill-opacity", fill, fillColor, decorationFill, default);
                output.Write('>');
                output.Write(Escape(TextPlacement.NormalizeWhiteSpace(span.Text)));
                output.Write("</tspan>");
            }
            else
            {
                output.Write(Escape(TextPlacement.NormalizeWhiteSpace(span.Text)));
            }

            output.Write("</tspan>");
        }

        // The fill of a text: its paint, or its color
        private void Fill(ScenePaint? paint, SceneColor color)
        {
            if (paint is null)
            {
                Paint("fill", color);
            }
            else
            {
                Paint("fill", paint);
            }
        }

        // An element inherits the opacity of the paint of its parent when its own paint has none: it is reset to 1
        private void ResetOpacity(string name, ScenePaint? paint, SceneColor color, ScenePaint? parentPaint, SceneColor parentColor)
        {
            if (WrittenOpacity(paint, color) >= 1 && WrittenOpacity(parentPaint, parentColor) < 1)
            {
                Attribute(name, "1");
            }

            // The opacity a paint attribute is written with: the one of a color; the other paints have none
            static double WrittenOpacity(ScenePaint? paint, SceneColor color) => paint switch
            {
                null => color.Opacity,
                SolidPaint solid => solid.Color.Opacity,
                _ => 1,
            };
        }

        // The width, the dashes, the caps and the joins of the outline of a text
        private void TextStrokeAttributes(SceneText text)
        {
            if (text.StrokeWidth != 1)
            {
                Attribute("stroke-width", text.StrokeWidth);
            }

            if (text.StrokeDashArray is { } dashes && SceneValues.HasDashes(dashes))
            {
                Attribute("stroke-dasharray", string.Join(' ', dashes.Select(Number)));
                if (text.StrokeDashOffset != 0 && double.IsFinite(text.StrokeDashOffset))
                {
                    Attribute("stroke-dashoffset", text.StrokeDashOffset);
                }
            }

            switch (text.LineCap)
            {
                case SceneLineCap.Round:
                    Attribute("stroke-linecap", "round");
                    break;
                case SceneLineCap.Square:
                    Attribute("stroke-linecap", "square");
                    break;
            }

            switch (text.LineJoin)
            {
                case SceneLineJoin.Round:
                    Attribute("stroke-linejoin", "round");
                    break;
                case SceneLineJoin.Bevel:
                    Attribute("stroke-linejoin", "bevel");
                    break;
                case SceneLineJoin.Miter when text.MiterLimit != 4 && text.MiterLimit >= 1 && double.IsFinite(text.MiterLimit):
                    Attribute("stroke-miterlimit", text.MiterLimit);
                    break;
            }
        }

        private static string? BaselineValue(SceneTextBaseline baseline) => baseline switch
        {
            SceneTextBaseline.Middle => "middle",
            SceneTextBaseline.Central => "central",
            SceneTextBaseline.Hanging => "hanging",
            SceneTextBaseline.Mathematical => "mathematical",
            SceneTextBaseline.Ideographic => "ideographic",
            // The keywords of SVG 1.1: every browser supports them, but Chromium ignores text-top and text-bottom, which replace
            // them in CSS Inline 3
            SceneTextBaseline.TextTop => "text-before-edge",
            SceneTextBaseline.TextBottom => "text-after-edge",
            _ => null,
        };

        private static string? DecorationValue(SceneTextDecorations decorations)
        {
            if ((decorations & (SceneTextDecorations.Underline | SceneTextDecorations.Overline | SceneTextDecorations.Strikethrough)) is SceneTextDecorations.None)
                return null;

            var values = new List<string>(3);
            if (decorations.HasFlag(SceneTextDecorations.Underline))
            {
                values.Add("underline");
            }

            if (decorations.HasFlag(SceneTextDecorations.Overline))
            {
                values.Add("overline");
            }

            if (decorations.HasFlag(SceneTextDecorations.Strikethrough))
            {
                values.Add("line-through");
            }

            return values.Count is 0 ? null : string.Join(' ', values);
        }

        private void ShapeAttributes(SceneShape shape, bool isLine = false)
        {
            // A line is not filled; its fill is the context-fill of its markers
            var (start, middle, end) = SceneGeometry.GetMarkerDefinitions(shape);
            var hasMarkers = start is not null || middle is not null || end is not null;
            var (usesFill, usesStroke) = hasMarkers ? GetContextPaints(start, middle, end) : default;
            if (!isLine || hasMarkers)
            {
                Paint("fill", shape.Fill, usesFill);
            }

            // A viewer reads a negative width as the default one: it is written 0, a stroke that is not drawn. The width of a
            // shape without a stroke is the scale of its markers.
            var strokeWidth = Math.Max(0, shape.StrokeWidth);
            if (shape.Stroke is null && strokeWidth != 1 && (start is { Units: SceneMarkerUnits.StrokeWidth } || middle is { Units: SceneMarkerUnits.StrokeWidth } || end is { Units: SceneMarkerUnits.StrokeWidth }))
            {
                Attribute("stroke-width", strokeWidth);
            }

            if (shape.Stroke is not null)
            {
                Paint("stroke", shape.Stroke, usesStroke);
                if (strokeWidth != 1)
                {
                    Attribute("stroke-width", strokeWidth);
                }

                if (shape.StrokeDashArray is { } dashes && SceneValues.HasDashes(dashes))
                {
                    // Numbers and spaces, which never need to be escaped
                    StartAttribute("stroke-dasharray");
                    for (var i = 0; i < dashes.Count; i++)
                    {
                        if (i > 0)
                        {
                            output.Write(' ');
                        }

                        WriteNumber(dashes[i], _precision);
                    }

                    output.Write('"');
                    if (shape.StrokeDashOffset != 0 && double.IsFinite(shape.StrokeDashOffset))
                    {
                        Attribute("stroke-dashoffset", shape.StrokeDashOffset);
                    }
                }

                switch (shape.LineCap)
                {
                    case SceneLineCap.Round:
                        Attribute("stroke-linecap", "round");
                        break;
                    case SceneLineCap.Square:
                        Attribute("stroke-linecap", "square");
                        break;
                }

                switch (shape.LineJoin)
                {
                    case SceneLineJoin.Round:
                        Attribute("stroke-linejoin", "round");
                        break;
                    case SceneLineJoin.Bevel:
                        Attribute("stroke-linejoin", "bevel");
                        break;
                    case SceneLineJoin.Miter when shape.MiterLimit != 4 && shape.MiterLimit >= 1 && double.IsFinite(shape.MiterLimit):
                        Attribute("stroke-miterlimit", shape.MiterLimit);
                        break;
                }

                if (shape.NonScalingStroke)
                {
                    Attribute("vector-effect", "non-scaling-stroke");
                }
            }

            if (PaintOrderValue(shape.PaintOrder) is { } paintOrder)
            {
                Attribute("paint-order", paintOrder);
            }

            CommonAttributes(shape);
        }

        // The paints of a shape that its markers use: context-fill and context-stroke have the color of the paint, but not
        // fill-opacity and stroke-opacity, so the alpha of these paints is written in the color
        private (bool Fill, bool Stroke) GetContextPaints(params ReadOnlySpan<SceneMarker?> markers)
        {
            var (fill, stroke) = (false, false);
            foreach (var marker in markers)
            {
                if (marker is null)
                    continue;

                if (!_contextPaints.TryGetValue(marker, out var paints))
                {
                    paints = FindContextPaints(marker.Content);
                    _contextPaints.Add(marker, paints);
                }

                fill |= paints.Fill;
                stroke |= paints.Stroke;
            }

            return (fill, stroke);
        }

        private static (bool Fill, bool Stroke) FindContextPaints(SceneElement content)
        {
            var (fill, stroke) = (false, false);
            var visited = new HashSet<SceneElement>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<SceneElement>();
            pending.Push(content);
            while (pending.TryPop(out var element))
            {
                if (!visited.Add(element))
                    continue;

                switch (element)
                {
                    case SceneShape shape:
                        Add(shape.Fill);
                        Add(shape.Stroke);
                        break;

                    case SceneText text:
                        Add(text.Fill);
                        Add(text.Stroke);
                        Add(text.DecorationFill);
                        foreach (var span in text.Spans)
                        {
                            Add(span.Fill);
                            Add(span.Stroke);
                            Add(span.DecorationFill);
                        }

                        break;

                    case SceneGroup group:
                        foreach (var child in group.Children)
                        {
                            pending.Push(child);
                        }

                        break;

                    case SceneUse use:
                        pending.Push(use.Content);
                        break;
                }
            }

            return (fill, stroke);

            void Add(ScenePaint? paint)
            {
                if (paint is ContextPaint context)
                {
                    fill |= !context.IsStroke;
                    stroke |= context.IsStroke;
                }
            }
        }

        // The shortest value of paint-order: the parts that are not named follow in the order of normal
        private static string? PaintOrderValue(ScenePaintOrder order) => order switch
        {
            ScenePaintOrder.FillMarkersStroke => "fill markers",
            ScenePaintOrder.StrokeFillMarkers => "stroke",
            ScenePaintOrder.StrokeMarkersFill => "stroke markers",
            ScenePaintOrder.MarkersFillStroke => "markers",
            ScenePaintOrder.MarkersStrokeFill => "markers stroke",
            _ => null,
        };

        private bool HasOuterOpacity(SceneElement element) => element is SceneGroup && element.Opacity < 1 && _filterIds.ContainsKey(element);

        private void CommonAttributes(SceneElement element)
        {
            // The transform of a group is written by WriteGroupContent, the one of a text with its rotation
            if (element is not (SceneGroup or SceneText) && element.Transform is { } transform)
            {
                TransformAttribute(transform);
            }

            // The layers of a group are written by WriteGroupContent
            if (element is SceneGroup)
            {
                if (element.Opacity < 1 && !HasOuterOpacity(element))
                {
                    Attribute("opacity", Math.Max(0, element.Opacity), 3);
                }
            }
            else if (element != _effectsOnWrapper && !_inClipPath)
            {
                EffectAttributes(element);
            }

            if (!string.IsNullOrEmpty(element.CssClass))
            {
                Attribute("class", element.CssClass);
            }

            var dataAttributes = element.DataAttributes;
            if (dataAttributes.Count is 1)
            {
                foreach (var (name, value) in dataAttributes)
                {
                    DataAttribute(name, value);
                }
            }
            else if (dataAttributes.Count > 1)
            {
                var sorted = dataAttributes.ToArray();
                Array.Sort(sorted, (x, y) => string.CompareOrdinal(x.Key, y.Key));
                foreach (var (name, value) in sorted)
                {
                    DataAttribute(name, value);
                }
            }
        }

        private static string? AspectRatioValue(SceneViewBox viewBox) => AspectRatioValue(viewBox.Alignment, viewBox.Slice);

        // The value of preserveAspectRatio, or null for the default (xMidYMid meet)
        private static string? AspectRatioValue(SceneAspectRatio aspectRatio, bool slice)
        {
            var alignment = aspectRatio switch
            {
                SceneAspectRatio.None => "none",
                SceneAspectRatio.XMinYMin => "xMinYMin",
                SceneAspectRatio.XMidYMin => "xMidYMin",
                SceneAspectRatio.XMaxYMin => "xMaxYMin",
                SceneAspectRatio.XMinYMid => "xMinYMid",
                SceneAspectRatio.XMaxYMid => "xMaxYMid",
                SceneAspectRatio.XMinYMax => "xMinYMax",
                SceneAspectRatio.XMidYMax => "xMidYMax",
                SceneAspectRatio.XMaxYMax => "xMaxYMax",
                _ => "xMidYMid",
            };

            if (slice && aspectRatio is not SceneAspectRatio.None)
                return alignment + " slice";

            return alignment is "xMidYMid" ? null : alignment;
        }

        private void MarkerAttributes(SceneMarker? start, SceneMarker? middle, SceneMarker? end)
        {
            if (start is not null)
            {
                Attribute("marker-start", "url(#" + _ids[start] + ")");
            }

            if (middle is not null)
            {
                Attribute("marker-mid", "url(#" + _ids[middle] + ")");
            }

            if (end is not null)
            {
                Attribute("marker-end", "url(#" + _ids[end] + ")");
            }
        }

        // The opacity, the filter, the mask and the blend mode of an element that is not a group
        private void EffectAttributes(SceneElement element)
        {
            if (element.Opacity < 1)
            {
                Attribute("opacity", Math.Max(0, element.Opacity), 3);
            }

            if (_filterIds.TryGetValue(element, out var filterId))
            {
                Attribute("filter", "url(#" + filterId + ")");
            }

            if (element.ClippingPath is { } clippingPath)
            {
                Attribute("clip-path", "url(#" + GetClipPathId(clippingPath, transform: null) + ")");
            }

            if (element.Mask is { } mask && _maskIds.TryGetValue(mask, out var maskId))
            {
                Attribute("mask", "url(#" + maskId + ")");
            }

            if (BlendModeName(element.BlendMode) is { } blendMode)
            {
                Attribute("style", "mix-blend-mode:" + blendMode);
            }
        }

        // The identifier of the definition of a clipping path whose content is mapped by a transform, created the first
        // time it is needed. The clipping paths that cut it have the same transform.
        private string GetClipPathId(SceneClipPath clipPath, SceneTransform? transform)
        {
            if (_clipPathDefinitionIds.TryGetValue((clipPath, transform), out var id))
                return id;

            id = NextId("clip", ref _clipCount);
            _clipPathDefinitionIds[(clipPath, transform)] = id;
            _clipPathDefinitions.Add((id, clipPath, transform));
            return id;
        }

        // A clipping path cut by a chain of clipping paths that loops (back to itself, or to one of the chain) leaves
        // nothing visible: it is written empty
        private void WriteClipPathDefinition(string id, SceneClipPath clipPath, SceneTransform? transform)
        {
            output.Write("<clipPath");
            Attribute("id", id);
            var isCircular = false;
            var chain = new HashSet<SceneClipPath>(ReferenceEqualityComparer.Instance);
            for (var current = clipPath; current is not null; current = current.ClippingPath)
            {
                if (!chain.Add(current))
                {
                    isCircular = true;
                    break;
                }
            }

            if (isCircular)
            {
                output.Write("/>\n");
                return;
            }

            if (clipPath.ClippingPath is { } outerClipPath)
            {
                Attribute("clip-path", "url(#" + GetClipPathId(outerClipPath, transform) + ")");
            }

            output.Write(">\n");
            _inClipPath = true;
            try
            {
                WriteClipContent(clipPath.Content, transform, isRepeated: transform is not null);
            }
            finally
            {
                _inClipPath = false;
            }

            output.Write("</clipPath>\n");
        }

        // The content of a clipping path is made of shapes and texts: the groups and the uses are flattened, their
        // transforms on the shapes. The clipping path of a shape is in the coordinates of its parent, outside of its
        // transform: it is written for the space of the shape.
        private void WriteClipContent(SceneElement element, SceneTransform? parentTransform, bool isRepeated)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            if (isRepeated && ++_repeatedClipElements > MaxRepeatedClipElements)
                throw new InvalidOperationException($"The clipping paths of the scene draw more than {MaxRepeatedClipElements.ToString(System.Globalization.CultureInfo.InvariantCulture)} elements through uses.");

            var transform = element.Transform is { } own ? (parentTransform is { } parent ? own.Then(parent) : own) : parentTransform;
            switch (element)
            {
                case SceneGroup group:
                    foreach (var child in group.Children)
                    {
                        WriteClipContent(child, transform, isRepeated);
                    }

                    return;

                case SceneUse use when !_graph.IsCircular(use):
                    WriteClipContent(use.Content, transform, isRepeated: true);
                    return;

                case SceneRectangle or SceneCircle or ScenePath or SceneText:
                    break;

                default:
                    return;
            }

            string? clipPathId = null;
            if (element.ClippingPath is { } clippingPath)
            {
                SceneTransform? inverse = null;
                if (element.Transform is { } elementTransform && (inverse = Invert(elementTransform)) is null)
                    return;

                clipPathId = GetClipPathId(clippingPath, inverse);
            }

            // The identifiers are written by the definitions of the elements: the content of a clipping path is its geometry
            _pendingId = null;
            switch (element)
            {
                case SceneRectangle rectangle:
                    StartTag("rect");
                    Attribute("x", rectangle.X);
                    Attribute("y", rectangle.Y);
                    Attribute("width", rectangle.Width);
                    Attribute("height", rectangle.Height);
                    CornerAttribute(rectangle);

                    break;

                case SceneCircle circle:
                    StartTag("circle");
                    Attribute("cx", circle.CenterX);
                    Attribute("cy", circle.CenterY);
                    Attribute("r", circle.Radius);
                    break;

                case ScenePath path:
                    StartTag("path");
                    PathAttribute(path.Data);
                    if (path.FillRule is SceneFillRule.EvenOdd)
                    {
                        Attribute("clip-rule", "evenodd");
                    }

                    break;

                case SceneText text:
                    _clipTextTransform = transform;
                    try
                    {
                        WriteText(text, clipPathId);
                    }
                    finally
                    {
                        _clipTextTransform = null;
                    }

                    return;
            }

            if (transform is { } shapeTransform)
            {
                TransformAttribute(shapeTransform);
            }

            if (clipPathId is not null)
            {
                Attribute("clip-path", "url(#" + clipPathId + ")");
            }

            output.Write("/>\n");
        }

        private static SceneTransform? Invert(SceneTransform transform)
        {
            var determinant = (transform.A * transform.D) - (transform.B * transform.C);
            if (determinant == 0 || !double.IsFinite(determinant))
                return null;

            var inverse = new SceneTransform(
                transform.D / determinant,
                -transform.B / determinant,
                -transform.C / determinant,
                transform.A / determinant,
                ((transform.C * transform.F) - (transform.D * transform.E)) / determinant,
                ((transform.B * transform.E) - (transform.A * transform.F)) / determinant);
            return double.IsFinite(inverse.A) && double.IsFinite(inverse.B) && double.IsFinite(inverse.C) && double.IsFinite(inverse.D) && double.IsFinite(inverse.E) && double.IsFinite(inverse.F) ? inverse : null;
        }

        private void EndElement(string name, SceneElement element)
        {
            if (string.IsNullOrEmpty(element.Tooltip))
            {
                output.Write("/>\n");
                return;
            }

            output.Write('>');
            WriteTooltip(element);
            output.Write("</");
            output.Write(name);
            output.Write(">\n");
        }

        private void WriteTooltip(SceneElement element)
        {
            if (string.IsNullOrEmpty(element.Tooltip))
                return;

            output.Write("<title>");
            output.Write(Escape(element.Tooltip));
            output.Write("</title>");
            if (element is SceneGroup)
            {
                output.Write('\n');
            }
        }

        private void Paint(string name, ScenePaint? paint, bool alphaInColor = false)
        {
            switch (paint)
            {
                case null:
                    Attribute(name, "none");
                    break;
                case SolidPaint solid:
                    Paint(name, solid.Color, alphaInColor);
                    break;
                case SceneGradientPaint or PatternPaint:
                    Attribute(name, "url(#" + _ids[paint] + ")");
                    break;
                case ContextPaint context:
                    Attribute(name, context.IsStroke ? "context-stroke" : "context-fill");
                    break;
            }
        }

        private void Paint(string name, SceneColor color, bool alphaInColor = false)
        {
            if (alphaInColor)
            {
                Attribute(name, color.ToString());
                return;
            }

            StartAttribute(name);
            var buffer = output.GetSpan(8);
            buffer[0] = '#';
            WriteHexByte(buffer[1..], color.R);
            WriteHexByte(buffer[3..], color.G);
            WriteHexByte(buffer[5..], color.B);
            buffer[7] = '"';
            output.Advance(8);
            if (!color.IsOpaque)
            {
                output.Write(' ');
                output.Write(name);
                output.Write("-opacity=\"");
                WriteNumber(color.Opacity, 3);
                output.Write('"');
            }
        }

        // The two lowercase hexadecimal digits of a byte, as the "x2" format writes them, without its parsing
        private static void WriteHexByte(Span<char> destination, byte value)
        {
            const string Digits = "0123456789abcdef";
            destination[1] = Digits[value & 0xF];
            destination[0] = Digits[value >> 4];
        }

        private static string? BlendModeName(SceneBlendMode mode) => mode switch
        {
            SceneBlendMode.Multiply => "multiply",
            SceneBlendMode.Screen => "screen",
            SceneBlendMode.Overlay => "overlay",
            SceneBlendMode.Darken => "darken",
            SceneBlendMode.Lighten => "lighten",
            SceneBlendMode.ColorDodge => "color-dodge",
            SceneBlendMode.ColorBurn => "color-burn",
            SceneBlendMode.HardLight => "hard-light",
            SceneBlendMode.SoftLight => "soft-light",
            SceneBlendMode.Difference => "difference",
            SceneBlendMode.Exclusion => "exclusion",
            SceneBlendMode.Hue => "hue",
            SceneBlendMode.Saturation => "saturation",
            SceneBlendMode.Color => "color",
            SceneBlendMode.Luminosity => "luminosity",
            _ => null,
        };

        private string Transform(SceneTransform transform)
        {
            if (transform.IsTranslation)
                return "translate(" + Number(transform.E) + " " + Number(transform.F) + ")";

            using var matrix = new SvgOutput(initialCapacity: 128);
            WriteMatrix(matrix, transform);
            return matrix.ToString();
        }

        private void TransformAttribute(SceneTransform transform)
        {
            StartAttribute("transform");
            WriteTransform(transform);
            output.Write('"');
        }

        // Writes the value of Transform: the characters never need to be escaped
        private void WriteTransform(SceneTransform transform)
        {
            if (transform.IsTranslation)
            {
                output.Write("translate(");
                WriteNumber(transform.E, _precision);
                output.Write(' ');
                WriteNumber(transform.F, _precision);
                output.Write(')');
                return;
            }

            WriteMatrix(output, transform);
        }

        // The factors multiply the coordinates, which can be large in a group that scales them down: they have significant
        // digits, not decimals. The factors of a coordinate (A and B, C and D) have the same number of decimals.
        private void WriteMatrix(SvgOutput destination, SceneTransform transform)
        {
            var precision = Math.Max(_precision, 6);
            destination.Write("matrix(");
            SvgNumber.WriteFactors(destination, transform.A, transform.B, precision);
            destination.Write(' ');
            SvgNumber.WriteFactors(destination, transform.C, transform.D, precision);
            destination.Write(' ');
            SvgNumber.Write(destination, transform.E, precision);
            destination.Write(' ');
            SvgNumber.Write(destination, transform.F, precision);
            destination.Write(')');
        }

        // With fonts, the other families of the collection follow the requested ones, so a viewer looks for the
        // characters a family does not have in the same faces as the layout
        private string FamilyList(string requested)
        {
            if (_scene.Fonts is not { } fonts)
                return requested;

            // The first family of the request the collection has (or the default family), then the other families of the
            // collection in its order, as SceneFontCollection.GetFaces: a viewer that looks for a character in another
            // order, or in a family the collection does not have, would draw it with another width than the measured one.
            // A generic family (sans-serif) stays last, for a viewer without the fonts.
            var names = CssFontFamily.Parse(requested);
            var first = names.Select(name => fonts.Families.FirstOrDefault(family => string.Equals(family, name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(family => family is not null) ?? fonts.DefaultFamily;
            var others = fonts.Families.Where(family => !string.Equals(family, first, StringComparison.OrdinalIgnoreCase));
            var generic = names.Where(CssFontFamily.IsGenericFamily).Distinct(StringComparer.OrdinalIgnoreCase);
            return string.Join(", ", others.Prepend(first).Select(CssFontFamily.Format).Concat(generic));
        }

        private static string GetFontFaceRules(Scene scene, SceneFontCollection fonts)
        {
            var used = new HashSet<SceneFontFace>();
            foreach (var element in SceneTree.EnumerateElements(scene.Root))
            {
                switch (element)
                {
                    case SceneText { Spans.Count: > 0 } text:
                        foreach (var span in text.Spans)
                        {
                            AddRuns(span.Text, span.Font ?? text.Font);
                        }

                        break;

                    case SceneText text:
                        AddRuns(text.Text, text.Font);
                        break;
                }
            }

            var rules = new StringBuilder();
            foreach (var face in fonts.Faces)
            {
                if (!used.Contains(face) || face.FaceCount > 1 || GetMediaType(face.Data.Span) is not { } mediaType)
                    continue;

                rules.Append("@font-face{font-family:").Append(CssString(face.FamilyName))
                    .Append(";font-weight:").Append(face.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    .Append(";font-style:").Append(face.IsItalic ? "italic" : "normal")
                    .Append(";src:url(data:").Append(mediaType).Append(";base64,").Append(Convert.ToBase64String(face.Data.Span)).Append(")}\n");
            }

            return rules.ToString();

            void AddRuns(string text, SceneFont font)
            {
                foreach (var run in fonts.GetRuns(TextPlacement.NormalizeWhiteSpace(text), font, scene.FontFamily))
                {
                    used.Add(run.Face);
                }
            }
        }

        private static string? GetMediaType(ReadOnlySpan<byte> data)
        {
            return data.Length < 4 ? null : (data[0], data[1], data[2], data[3]) switch
            {
                ((byte)'w', (byte)'O', (byte)'F', (byte)'2') => "font/woff2",
                ((byte)'w', (byte)'O', (byte)'F', (byte)'F') => "font/woff",
                ((byte)'O', (byte)'T', (byte)'T', (byte)'O') => "font/otf",
                (0, 1, 0, 0) or ((byte)'t', (byte)'r', (byte)'u', (byte)'e') => "font/ttf",
                _ => null,
            };
        }

        // A CSS string: the quotes, the backslashes and the control characters are escaped. The XML escaping of the
        // style element handles the other characters
        private static string CssString(string value)
        {
            var builder = new StringBuilder(value.Length + 2).Append('"');
            foreach (var c in value)
            {
                if (c is '"' or '\\')
                {
                    builder.Append('\\').Append(c);
                }
                else if (char.IsControl(c))
                {
                    builder.Append('\\').Append(((int)c).ToString("x", System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
                }
                else
                {
                    builder.Append(c);
                }
            }

            return builder.Append('"').ToString();
        }

        private void Attribute(string name, double value) => Attribute(name, value, _precision);

        // A number never needs to be escaped
        private void Attribute(string name, double value, int precision)
        {
            StartAttribute(name);
            WriteNumber(value, precision);
            output.Write('"');
        }

        private void Attribute(string name, string value)
        {
            StartAttribute(name);
            output.Write(EscapeAttribute(value));
            output.Write('"');
        }

        // The data of a path is made of numbers, letters, commas and spaces, which never need to be escaped
        private void PathAttribute(PathData path, bool keepVertices = false)
        {
            StartAttribute("d");
            SvgNumber.WritePath(output, path, _precision, keepVertices);
            output.Write('"');
        }

        private void DataAttribute(string name, string value)
        {
            output.Write(" data-");
            output.Write(name);
            output.Write("=\"");
            output.Write(EscapeAttribute(value));
            output.Write('"');
        }

        // The space, the name, the equal sign and the quote in a single copy
        private void StartAttribute(string name)
        {
            var length = name.Length + 3;
            var buffer = output.GetSpan(length);
            buffer[0] = ' ';
            name.CopyTo(buffer[1..]);
            buffer[length - 2] = '=';
            buffer[length - 1] = '"';
            output.Advance(length);
        }

        private void WriteNumber(double value, int precision) => SvgNumber.Write(output, value, precision);

        private string Number(double value) => SvgNumber.Format(value, _precision);

        // An XML parser reads a carriage return as a line feed, and the line breaks and the tabs of an attribute as spaces,
        // unless they are character references
        private static string Escape(string value) => Escape(value, CharactersToEscape);

        private static string EscapeAttribute(string value) => Escape(value, AttributeCharactersToEscape);

        private static string Escape(string value, SearchValues<char> charactersToEscape)
        {
            // Most values have no character to escape or to remove
            var i = value.AsSpan().IndexOfAny(charactersToEscape);
            if (i < 0)
                return value;

            // The characters between those of CharactersToEscape are copied in blocks: a font embedded as a data URL is
            // long, and has a quote before it
            StringBuilder? builder = null;
            var copied = 0;
            while (true)
            {
                var c = value[i];
                string? replacement = c switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '"' => "&quot;",
                    '\r' => "&#13;",

                    // Only the characters of an attribute
                    '\n' => "&#10;",
                    '\t' => "&#9;",
                    _ => null,
                };

                // The characters XML forbids: controls, unpaired surrogates, U+FFFE and U+FFFF
                var length = 1;
                var isValid = true;
                if (replacement is null)
                {
                    if (char.IsHighSurrogate(c))
                    {
                        if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                        {
                            length = 2;
                        }
                        else
                        {
                            isValid = false;
                        }
                    }
                    else
                    {
                        isValid = c >= 0x20 && !char.IsLowSurrogate(c) && c is not '\uFFFE' and not '\uFFFF';
                    }
                }

                if (replacement is not null || !isValid)
                {
                    builder ??= new StringBuilder(value.Length + 16);
                    builder.Append(value, copied, i - copied).Append(replacement);
                    copied = i + 1;
                }

                i += length;
                var next = value.AsSpan(i).IndexOfAny(charactersToEscape);
                if (next < 0)
                    break;

                i += next;
            }

            return builder?.Append(value, copied, value.Length - copied).ToString() ?? value;
        }
    }
}
