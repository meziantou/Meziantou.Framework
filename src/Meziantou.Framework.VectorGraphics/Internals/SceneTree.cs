using System.Runtime.InteropServices;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>Walks the elements of a scene.</summary>
internal static class SceneTree
{
    /// <summary>
    /// Enumerates an element and every element it draws: the children of the groups, the contents of the masks, of the
    /// patterns, of the markers and of the clipping paths, then the contents of the uses that are not drawn otherwise. An element that is
    /// reached several times is enumerated each time; the content of a mask, a pattern, a marker and a use once.
    /// </summary>
    public static IEnumerable<SceneElement> EnumerateElements(SceneElement root)
    {
        var walk = Walk(root);
        return walk.Elements.Concat(walk.ClipElements);
    }

    /// <summary>The result of <see cref="Walk"/>.</summary>
    /// <param name="Elements">
    /// The elements that are drawn as elements, as <see cref="EnumerateElements"/> gives them, without the geometry of the
    /// clipping paths.
    /// </param>
    /// <param name="Detached">The contents of the uses that are written on their own: the scene does not draw them otherwise.</param>
    /// <param name="Roots">
    /// The contents of the uses the scene does not draw, without those inside another one: <see cref="Detached"/>, and
    /// the contents that are written inside a pattern, a marker or a mask of their own content.
    /// </param>
    /// <param name="ClipElements">
    /// The elements of the contents of the clipping paths, of their groups and of their uses: they give their geometry,
    /// but are not drawn as elements. A use that draws one of them refers to a definition of its own (<see cref="Detached"/>).
    /// </param>
    public sealed record WalkResult(List<SceneElement> Elements, List<SceneElement> Detached, List<SceneElement> Roots, List<SceneElement> ClipElements);

    /// <summary>
    /// Walks a scene: <c>Elements</c> as <see cref="EnumerateElements"/> gives them, and <c>Detached</c>, the contents of
    /// the uses that the scene does not draw otherwise, each once: a content inside another one is written with it, so it
    /// is not detached itself.
    /// </summary>
    /// <param name="root">The element to walk.</param>
    /// <param name="onlyReferenceable">
    /// <see langword="true"/> to only give, in <c>Elements</c>, the elements that have an identifier when no element of the
    /// scene refers to another one: a large drawing, whose elements seldom have one, is not copied to a list.
    /// </param>
    public static WalkResult Walk(SceneElement root, bool onlyReferenceable = false)
    {
        var elements = new List<SceneElement>();
        var clipElements = new List<SceneElement>();
        var clipUses = new HashSet<SceneUse>(ReferenceEqualityComparer.Instance);
        var uses = new List<SceneElement>();
        var shared = new HashSet<object>(ReferenceEqualityComparer.Instance);

        // The elements that draw each other, found once for all the uses
        SceneGraph? graph = null;

        // The state of Visit, reused by its calls
        var stack = new Stack<VisitFrame>();
        var contents = new List<(SceneElement Element, bool IsClip)>();
        var scratch = new List<SceneElement>();
        Visit(root);
        if (onlyReferenceable && uses.Count > 0)
            return Walk(root);

        // The contents of the uses the scene does not draw, then the contents of their own uses, in the order they are found.
        // The elements the scene draws are only needed when it has uses.
        var seen = uses.Count is 0 ? null : new HashSet<SceneElement>(elements, ReferenceEqualityComparer.Instance);
        var candidates = new List<SceneElement>();
        var candidateSet = new HashSet<SceneElement>(ReferenceEqualityComparer.Instance);
        var visitedDescendants = new HashSet<SceneElement>(ReferenceEqualityComparer.Instance);
        var sharedDescendants = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < uses.Count; i++)
        {
            var content = uses[i];
            if (seen!.Contains(content) || !candidateSet.Add(content))
                continue;

            // The descendants of a content that is inside another one are followed once
            candidates.Add(content);
            foreach (var descendant in GetDescendants(content, visitedDescendants, sharedDescendants))
            {
                if (descendant is SceneUse use)
                {
                    uses.Add(use.Content);
                }

                uses.AddRange(GetFilterImageReferences(descendant));
            }
        }

        // The roots are the contents that are not inside another one. Contents that are inside each other (the contents of
        // two patterns that paint with each other) keep the first one found, which writes the others.
        var contentGraph = new SceneGraph(followUses: false);

        // A root that its own content reaches again (the content of a pattern its drawing paints with) is written inside
        // that pattern only: it is not entered again through the pattern, so its elements are enumerated as it writes them
        var roots = contentGraph.GetRoots(candidates);
        var detached = new List<SceneElement>();
        foreach (var element in roots)
        {
            if (contentGraph.IsInItsOwnContents(element))
            {
                Visit(element, rootOnce: true);
            }
            else
            {
                detached.Add(element);
                Visit(element);
            }
        }

        return new WalkResult(elements, detached, roots, clipElements);

        // An element reached several times is enumerated each time; with rootOnce, the start is not entered again. The
        // contents of the clipping paths, the children of their groups and the contents of their uses, are their geometry:
        // they are not drawn as elements, and their uses are written inline. Of their other contents, only what the
        // clipping paths write is followed: the clipping paths of their shapes and texts, and the patterns of their texts;
        // not their masks, markers and the patterns of their shapes, which the clipping paths ignore.
        void Visit(SceneElement start, bool rootOnce = false)
        {
            stack.Clear();
            stack.Push(new VisitFrame(start, IsClip: false, Children: null));
            var isStart = true;
            while (stack.TryPop(out var frame))
            {
                var (element, isClip) = (frame.Element, frame.IsClip);
                if (frame.Children is { } siblings)
                {
                    // The next child of a group; the group stays on the stack until its last child, so a large group is not copied
                    element = siblings[frame.NextChild];
                    if (frame.NextChild + 1 < siblings.Count)
                    {
                        stack.Push(frame with { NextChild = frame.NextChild + 1 });
                    }
                }

                if (rootOnce && !isStart && ReferenceEquals(element, start))
                    continue;

                isStart = false;

                if (isClip)
                {
                    clipElements.Add(element);
                }
                else
                {
                    if (!onlyReferenceable || element.Id is not null)
                    {
                        elements.Add(element);
                    }

                    if (element is SceneUse use)
                    {
                        uses.Add(use.Content);
                    }

                    // The elements of the image primitives of a filter are referenced as the contents of the uses
                    if (element.Filter is SceneFilterGraph)
                    {
                        uses.AddRange(GetFilterImageReferences(element));
                    }
                }

                contents.Clear();
                if (!isClip || element is SceneRectangle or SceneCircle or ScenePath or SceneText)
                {
                    scratch.Clear();
                    AddClipContents(element, shared, scratch);
                    foreach (var clipContent in scratch)
                    {
                        contents.Add((clipContent, true));
                    }
                }

                if (!isClip || element is SceneText)
                {
                    scratch.Clear();
                    AddContents(element, shared, includeMask: !isClip, includeClipPaths: false, includeChildren: false, scratch);
                    foreach (var content in scratch)
                    {
                        contents.Add((content, false));
                    }
                }

                // The contents are pushed from the last one: the clipping paths, the other contents, the children, then
                // the content of a use of a clipping path.
                // A use of a clipping path is written inline: its content is geometry too (its texts need their fonts).
                // Each one is followed once, so a use in its own content stops.
                if (isClip && element is SceneUse clipUse && clipUses.Add(clipUse) && !(graph ??= new SceneGraph(followUses: true)).IsCircular(clipUse))
                {
                    stack.Push(new VisitFrame(clipUse.Content, IsClip: true, Children: null));
                }

                if (element is SceneGroup { Children: { Count: > 0 } children })
                {
                    stack.Push(new VisitFrame(element, isClip, children));
                }

                for (var i = contents.Count - 1; i >= 0; i--)
                {
                    stack.Push(new VisitFrame(contents[i].Element, contents[i].IsClip, Children: null));
                }
            }
        }
    }

    /// <summary>
    /// Gets the elements the image primitives of the filter of an element draw by reference, as the contents of the uses:
    /// the images that SVG writes inline (<see cref="SceneImagePrimitive.IsInlineImage"/>) are not referenced.
    /// </summary>
    public static IEnumerable<SceneElement> GetFilterImageReferences(SceneElement element)
    {
        if (element.Filter is not SceneFilterGraph graph)
            return [];

        return graph.Primitives.OfType<SceneImagePrimitive>().Where(primitive => !primitive.IsInlineImage).Select(primitive => primitive.Content);
    }

    /// <summary>Enumerates an element and the elements it draws (<see cref="GetContents(SceneElement)"/>), each once, without following the uses.</summary>
    public static IEnumerable<SceneElement> GetDescendants(SceneElement root) => GetDescendants(root, new HashSet<SceneElement>(ReferenceEqualityComparer.Instance), new HashSet<object>(ReferenceEqualityComparer.Instance));

    // The elements of the sets, which are already enumerated, are skipped with what they draw
    private static IEnumerable<SceneElement> GetDescendants(SceneElement root, HashSet<SceneElement> visited, HashSet<object> shared)
    {
        var stack = new Stack<SceneElement>();
        stack.Push(root);
        while (stack.TryPop(out var element))
        {
            if (!visited.Add(element))
                continue;

            yield return element;
            foreach (var content in GetContents(element, shared))
            {
                stack.Push(content);
            }
        }
    }

    /// <summary>Gets the elements an element draws, in order: its mask, its clipping paths, the patterns of its paints, its markers, its children; not the content of a use.</summary>
    public static List<SceneElement> GetContents(SceneElement element) => GetContents(element, new HashSet<object>(ReferenceEqualityComparer.Instance));

    private static List<SceneElement> GetContents(SceneElement element, HashSet<object> patterns) => GetContents(element, patterns, includeMask: true, includeClipPaths: true, includeChildren: true);

    // The contents of the clipping path of an element, and of the clipping paths that cut it
    private static void AddClipContents(SceneElement element, HashSet<object> patterns, List<SceneElement> contents)
    {
        for (var clipPath = element.ClippingPath; clipPath is not null && patterns.Add(clipPath); clipPath = clipPath.ClippingPath)
        {
            contents.Add(clipPath.Content);
        }
    }

    // The elements an element draws, in order: its mask, its clipping paths, the patterns of its paints, its markers, its children
    private static List<SceneElement> GetContents(SceneElement element, HashSet<object> patterns, bool includeMask, bool includeClipPaths, bool includeChildren)
    {
        var contents = new List<SceneElement>();
        AddContents(element, patterns, includeMask, includeClipPaths, includeChildren, contents);
        return contents;
    }

    private static void AddContents(SceneElement element, HashSet<object> patterns, bool includeMask, bool includeClipPaths, bool includeChildren, List<SceneElement> contents)
    {
        if (includeMask && element.Mask is { } mask && patterns.Add(mask))
        {
            contents.Add(mask.Content);
        }

        if (includeClipPaths)
        {
            AddClipContents(element, patterns, contents);
        }

        if (element is SceneShape shape)
        {
            AddPattern(shape.Fill);
            AddPattern(shape.Stroke);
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

            // The paints of a text and of its spans
            case SceneText text:
                AddPattern(text.Fill);
                AddPattern(text.Stroke);
                AddPattern(text.DecorationFill);
                var spans = text.Spans;
                for (var i = 0; i < spans.Count; i++)
                {
                    var span = spans[i];
                    AddPattern(span.Fill);
                    AddPattern(span.Stroke);
                    AddPattern(span.DecorationFill);
                }

                break;
        }

        if (includeChildren && element is SceneGroup group)
        {
            contents.AddRange(group.Children);
        }

        void AddMarker(SceneMarker? marker)
        {
            if (marker is not null && patterns.Add(marker))
            {
                contents.Add(marker.Content);
            }
        }

        void AddPattern(ScenePaint? paint)
        {
            if (paint is PatternPaint pattern && patterns.Add(pattern))
            {
                contents.Add(pattern.Content);
            }
        }
    }

    /// <summary>An element to visit, or the next child to visit of a group when <paramref name="Children"/> is not <see langword="null"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct VisitFrame(SceneElement Element, bool IsClip, IList<SceneElement>? Children, int NextChild = 0);
}
