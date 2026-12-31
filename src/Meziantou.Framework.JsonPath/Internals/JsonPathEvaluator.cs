using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.Json.Internals;

/// <summary>Evaluates a parsed JSONPath AST against a JSON value tree.</summary>
internal static class JsonPathEvaluator
{
    /// <summary>
    /// Maximum node depth visited by a descendant segment or a deep equality comparison. Both walks are
    /// recursive, so an unbounded depth would overflow the stack, which cannot be caught and terminates the
    /// process. It also terminates cycles, which a custom <see cref="JsonPathNavigator{TValue}"/> may expose.
    /// The value leaves ample room above the default <see cref="System.Text.Json.JsonDocumentOptions.MaxDepth"/>
    /// of 64 that bounds any document produced by System.Text.Json's own parsers.
    /// </summary>
    internal const int MaxRecursionDepth = 256;

    /// <summary>The number of levels of a document that a recursive walk visits between two checks of the stack. A level takes less than 1 KB.</summary>
    internal const int StackCheckInterval = 8;
    private const int MaxDirectSliceElements = 4;

    /// <summary>
    /// The work that compiling a pattern counts for, in addition to <see cref="RegexCompilationWorkPerCharacter"/>. It takes
    /// about a millisecond, whatever the pattern.
    /// </summary>
    private const int RegexCompilationWork = 1000;
    private const int RegexCompilationWorkPerCharacter = 16;

    /// <summary>
    /// Backstop for a single <c>match()</c>/<c>search()</c> evaluation. <see cref="RegexOptions.NonBacktracking"/>
    /// already guarantees linear time, so this only bounds pathologically long inputs. It is applied per node,
    /// so it must stay small: a filter over a large array multiplies it by the node count.
    /// </summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public static JsonPathResult Evaluate(JsonPathExpression expression, JsonNode? root)
    {
        return Evaluate(expression, root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>Evaluates a query.</summary>
    /// <param name="expression">The query.</param>
    /// <param name="root">The root value.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <param name="options">The limits of the evaluation.</param>
    /// <param name="isPrefix">Whether the query is the start of another one, so that its matches are intermediate results.</param>
    public static JsonPathResult Evaluate(JsonPathExpression expression, JsonNode? root, JsonPathEvaluationMode mode, JsonPathEvaluationOptions? options = null, bool isPrefix = false)
    {
        if (mode is JsonPathEvaluationMode.Lax && options is null && expression.SingularQuery is { } singular)
        {
            return TryEvaluatePath(singular, root, JsonNodeNavigator.Instance, trackPath: true, out var match, out var matchPath)
                ? new JsonPathResult([new JsonPathMatch(match, matchPath)])
                : new JsonPathResult([]);
        }

        if (mode is JsonPathEvaluationMode.Lax && options is null && JsonNodeArrayEvaluator.TryEvaluate(expression.Segments, root) is { } nodes)
            return new JsonPathResult(nodes);

        return new JsonPathResult(EvaluateNodes(expression, root, JsonNodeNavigator.Instance, mode, options, isPrefix));
    }

    public static JsonPathResult<TValue> Evaluate<TValue>(
        JsonPathExpression expression,
        TValue? root,
        JsonPathNavigator<TValue> navigator,
        JsonPathEvaluationMode mode,
        JsonPathEvaluationOptions? options = null)
    {
        if (mode is JsonPathEvaluationMode.Lax && options is null && expression.SingularQuery is { } singular)
        {
            return TryEvaluatePath(singular, root, navigator, trackPath: true, out var match, out var matchPath)
                ? new JsonPathResult<TValue>([new JsonPathMatch<TValue>(match, matchPath)])
                : new JsonPathResult<TValue>([]);
        }

        return new JsonPathResult<TValue>(EvaluateNodes(expression, root, navigator, mode, options));
    }

    private static NodeList<TValue> EvaluateNodes<TValue>(
        JsonPathExpression expression,
        TValue? root,
        JsonPathNavigator<TValue> navigator,
        JsonPathEvaluationMode mode,
        JsonPathEvaluationOptions? options,
        bool isPrefix = false)
    {
        var evaluation = new EvaluationNavigator<TValue>(navigator, options);
        var paths = new PathTable(usePool: true);
        var context = new SegmentContext<TValue>(root, evaluation, mode, paths, trackPaths: true, limit: int.MaxValue);
        var segments = expression.Segments;
        var node = root;
        var location = PathTable.Root;
        var start = 0;
        if (mode is JsonPathEvaluationMode.Lax && options is null && !TryApplyFirstSegments(segments, ref node, ref location, in context, out start))
            return new NodeList<TValue>([], count: 0, paths);

        NodeSink<TValue>? currentNodes = null;
        for (var i = start; i < segments.Length; i++)
        {
            var result = new NodeSink<TValue>(evaluation, final: !isPrefix && i == segments.Length - 1, usePool: true);
            if (currentNodes is null)
            {
                ApplySegment(segments[i], node, location, in context, result);
            }
            else
            {
                ApplySegment(segments[i], currentNodes, in context, result);
                currentNodes.ReturnBuffer();
            }

            currentNodes = result;
        }

        evaluation.Check();
        if (segments.Length is 0 && evaluation.MaximumResults is 0)
            throw new JsonPathEvaluationException("The maximum result count was exceeded.");

        if (currentNodes is null)
        {
            evaluation.Check();
            return new NodeList<TValue>([new(node, location)], count: 1, paths);
        }

        // The work of creating the matches
        evaluation.Check(currentNodes.Count);
        return currentNodes.ToNodeList(paths);
    }

    /// <summary>
    /// Applies the names and the indexes at the start of a query, in lax mode and without a limit. Most queries start with
    /// names, and each one selects at most one node, so no list is needed until another selector.
    /// </summary>
    /// <param name="segments">The segments of the query.</param>
    /// <param name="node">The root, then the selected node.</param>
    /// <param name="location">The location of <paramref name="node"/>.</param>
    /// <param name="context">The evaluation context.</param>
    /// <param name="count">The number of segments applied.</param>
    /// <returns><see langword="false"/> when a segment selects nothing, so that the query has no match.</returns>
    private static bool TryApplyFirstSegments<TValue>(Segment[] segments, ref TValue? node, ref int location, in SegmentContext<TValue> context, out int count)
    {
        count = 0;
        while (count < segments.Length && segments[count] is { Kind: SegmentKind.Child, Selectors: [NameSelector or IndexSelector] })
        {
            if (!TryApplySingularSelector(segments[count].Selectors[0], ref node, ref location, in context))
                return false;

            count++;
        }

        return true;
    }

    /// <summary>Applies a name selector or an index selector in lax mode.</summary>
    private static bool TryApplySingularSelector<TValue>(Selector selector, ref TValue? node, ref int location, in SegmentContext<TValue> context)
    {
        var navigator = context.Navigator;
        if (selector is NameSelector nameSelector)
        {
            if (navigator.GetKind(node) is not JsonPathNodeKind.Object || !navigator.TryGetPropertyValue(node, nameSelector.Name, out node))
                return false;

            location = ExtendWithName(location, nameSelector.Name, in context);
            return true;
        }

        if (navigator.GetKind(node) is not JsonPathNodeKind.Array)
            return false;

        var length = navigator.GetArrayLength(node);
        var index = NormalizeIndex(((IndexSelector)selector).Index, length);
        if (index < 0 || index >= length || !navigator.TryGetElement(node, (int)index, out node))
            return false;

        location = ExtendWithIndex(location, index, in context);
        return true;
    }

    /// <summary>Finds the first match of a query.</summary>
    /// <param name="expression">The query.</param>
    /// <param name="root">The root value.</param>
    /// <param name="navigator">The navigator.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <param name="options">The limits of the evaluation.</param>
    /// <param name="trackPath">Whether the caller reads the path of the match. It is <see langword="null"/> otherwise.</param>
    public static (bool Found, TValue? Value, PathNode? Path) EvaluateFirst<TValue>(
        JsonPathExpression expression,
        TValue? root,
        JsonPathNavigator<TValue> navigator,
        JsonPathEvaluationMode mode,
        JsonPathEvaluationOptions? options = null,
        bool trackPath = false)
    {
        if (mode is JsonPathEvaluationMode.Lax && options is null or { MaximumResults: null, MaximumIntermediateResults: null } && expression.SingularQuery is { } singular)
        {
            var pathNavigator = options is null ? navigator : new EvaluationNavigator<TValue>(navigator, options);
            return TryEvaluatePath(singular, root, pathNavigator, trackPath, out var node, out var path) ? (true, node, path) : default;
        }

        return EvaluateFirstMatch(expression, root, new EvaluationNavigator<TValue>(navigator, options), mode, trackPath, hasOptions: options is not null);
    }

    /// <summary>Follows a path of names and indexes from the root.</summary>
    private static bool TryEvaluatePath<TValue>(SingularQuery query, TValue? root, JsonPathNavigator<TValue> navigator, bool trackPath, out TValue? node, out PathNode? path)
    {
        node = root;
        path = null;
        foreach (var segment in query.Segments)
        {
            if (segment.Kind is SingularQuerySegmentKind.Name)
            {
                if (navigator.GetKind(node) is not JsonPathNodeKind.Object || !navigator.TryGetPropertyValue(node, segment.Name!, out node))
                    return false;

                path = trackPath ? PathNode.FromName(path, segment.Name!) : null;
            }
            else
            {
                if (navigator.GetKind(node) is not JsonPathNodeKind.Array)
                    return false;

                var length = navigator.GetArrayLength(node);
                var index = NormalizeIndex(segment.Index, length);
                if (index < 0 || index >= length || !navigator.TryGetElement(node, (int)index, out node))
                    return false;

                path = trackPath ? PathNode.FromIndex(path, index) : null;
            }
        }

        return true;
    }

    private static (bool Found, TValue? Value, PathNode? Path) EvaluateFirstMatch<TValue>(
        JsonPathExpression expression,
        TValue? root,
        EvaluationNavigator<TValue> evaluation,
        JsonPathEvaluationMode mode,
        bool trackPath,
        bool hasOptions)
    {
        // The path errors of the strict mode name the location of the node
        var paths = trackPath || mode is JsonPathEvaluationMode.Strict ? new PathTable(usePool: false) : null;
        var context = new SegmentContext<TValue>(root, evaluation, mode, paths, trackPaths: paths is not null, limit: int.MaxValue);
        // Bound continuation depth independently of document depth. Long paths use the iterative pipeline.
        if (mode is JsonPathEvaluationMode.Lax && evaluation.MaximumResults is null && evaluation.MaximumIntermediateResults is null && CanStream(expression))
        {
            var firstNode = root;
            var firstLocation = PathTable.Root;
            var firstSegment = 0;
            if (!hasOptions && !TryApplyFirstSegments(expression.Segments, ref firstNode, ref firstLocation, in context, out firstSegment))
                return default;

            var first = new NodeSink<TValue>(evaluation, final: true, retention: 1);
            EvaluateNext(firstSegment, firstNode, firstLocation);
            evaluation.Check();
            return first.Count > 0 ? (true, first[0].Value, trackPath ? paths!.CreateNode(first[0].Location) : null) : default;

            void EvaluateNext(int index, TValue? node, int location)
            {
                if (index == expression.Segments.Length)
                {
                    first.Add(node, location);
                    return;
                }

                var mark = paths?.GetMark() ?? default;
                var sink = new NodeSink<TValue>(evaluation, retention: 0,
                    onNode: (child, childLocation) =>
                    {
                        EvaluateNext(index + 1, child, childLocation);
                        if (first.Count is 0)
                        {
                            // The locations of this child are not used anymore
                            paths?.Reset(mark);
                        }
                    },
                    completed: () => first.Count > 0);
                var segmentContext = index == expression.Segments.Length - 1
                    ? new SegmentContext<TValue>(root, evaluation, mode, paths, trackPath, limit: 1)
                    : context;
                ApplySegment(expression.Segments[index], node, location, in segmentContext, sink);
            }
        }

        var nodes = new NodeSink<TValue>();
        nodes.Add(root, PathTable.Root);
        for (var i = 0; i < expression.Segments.Length; i++)
        {
            var final = i == expression.Segments.Length - 1;
            var result = new NodeSink<TValue>(evaluation, final, retention: final ? 1 : int.MaxValue);
            var segmentContext = final && mode is JsonPathEvaluationMode.Lax && evaluation.MaximumResults is null
                ? new SegmentContext<TValue>(root, evaluation, mode, paths, trackPath, limit: 1)
                : context;
            if (final && mode is JsonPathEvaluationMode.Strict && expression.Segments[i].Kind is SegmentKind.Child)
                segmentContext = new SegmentContext<TValue>(root, evaluation, mode, paths, trackPath, limit: int.MaxValue);

            ApplySegment(expression.Segments[i], nodes, in segmentContext, result);
            nodes = result;
        }

        evaluation.Check();
        if (expression.Segments.Length is 0 && evaluation.MaximumResults is 0)
            throw new JsonPathEvaluationException("The maximum result count was exceeded.");

        return nodes.Count > 0 ? (true, nodes[0].Value, trackPath ? paths!.CreateNode(nodes[0].Location) : null) : default;
    }

    private static bool CanStream(JsonPathExpression expression)
    {
        if (expression.Segments.Length is 0 or > 64)
            return false;

        for (var i = 0; i < expression.Segments.Length - 1; i++)
        {
            if (expression.Segments[i].Kind is SegmentKind.Descendant)
                return false;
        }

        return true;
    }

    private static NodeSink<TValue> ApplySegment<TValue>(
        Segment segment,
        NodeSink<TValue> inputNodes,
        in SegmentContext<TValue> context)
    {
        var result = new NodeSink<TValue>(context.Navigator);
        ApplySegment(segment, inputNodes, in context, result);
        return result;
    }

    private static void ApplySegment<TValue>(
        Segment segment,
        NodeSink<TValue> inputNodes,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result)
    {
        if (segment is { Kind: SegmentKind.Child, Selectors: [NameSelector nameSelector] } && context.Limit is int.MaxValue && !result.HasDemand)
        {
            // The most common segment. Nothing completes the result, so only the selector depends on the node.
            for (var i = 0; i < inputNodes.Count; i++)
            {
                // One for the segment, and one for the selector
                context.Navigator.Check(2);
                var node = inputNodes[i];
                ApplyNameSelector(nameSelector, node.Value, node.Location, in context, result, strictFailure: true);
            }

            return;
        }

        // Every node is retained, as another segment follows
        for (var i = 0; i < inputNodes.Count; i++)
        {
            if (result.IsComplete(context.Limit))
            {
                break;
            }

            var node = inputNodes[i];
            ApplySegment(segment, node.Value, node.Location, in context, result);
        }
    }

    private static void ApplySegment<TValue>(
        Segment segment,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result)
    {
        context.Navigator.Check();
        if (segment.Kind is SegmentKind.Child)
        {
            ApplyChildSegment(segment.Selectors, node, location, in context, result, strictFailure: true);
            return;
        }

        // Matching the names while enumerating the properties requires enumerating every property before selecting
        // anything, which would defeat the early exit of a search for the first match
        var names = segment.DescendantNames;
        if (names is null || !context.Navigator.PropertyLookupMatchesEnumeration || context.Limit is not int.MaxValue || result.HasDemand)
        {
            VisitDescendants(node, context.Navigator.GetKind(node), location, segment, buffer: null, in context, result, depth: 0);
            return;
        }

        using var buffer = new DescendantBuffer<TValue>(names.Names.Length);
        VisitDescendants(node, context.Navigator.GetKind(node), location, segment, buffer, in context, result, depth: 0);
    }

    private static void ApplyChildSegment<TValue>(
        Selector[] selectors,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        foreach (var selector in selectors)
        {
            context.Navigator.Check();
            if (result.IsComplete(context.Limit))
            {
                return;
            }

            ApplySelector(selector, node, location, in context, result, strictFailure);
        }
    }

    /// <summary>Applies a descendant segment to a node and to its descendants.</summary>
    /// <param name="node">The node.</param>
    /// <param name="kind">The kind of <paramref name="node"/>.</param>
    /// <param name="location">The location of <paramref name="node"/>.</param>
    /// <param name="segment">The descendant segment.</param>
    /// <param name="buffer">
    /// A buffer to match the name selectors while enumerating the properties of the objects, or <see langword="null"/> to
    /// apply the selectors one at a time.
    /// </param>
    /// <param name="context">The evaluation context.</param>
    /// <param name="result">The selected nodes.</param>
    /// <param name="depth">The depth of <paramref name="node"/>.</param>
    private static void VisitDescendants<TValue>(
        TValue? node,
        JsonPathNodeKind kind,
        int location,
        Segment segment,
        DescendantBuffer<TValue>? buffer,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        int depth)
    {
        if (depth > MaxRecursionDepth)
        {
            // Only name a location when paths are being tracked; otherwise it is always the root and would misreport
            // where the limit was hit.
            var path = context.TrackPaths ? $" at {context.Paths.BuildNormalizedPath(location)}" : "";
            throw new JsonPathEvaluationException($"Maximum recursion depth of {MaxRecursionDepth} exceeded{path}. The value is too deeply nested, or the navigator exposes a cycle.");
        }

        if (depth % StackCheckInterval is 0)
        {
            EnsureSufficientExecutionStack();
        }

        var navigator = context.Navigator;
        switch (kind)
        {
            case JsonPathNodeKind.Object when buffer is not null:
                // The result has no limit, so nothing completes it before the walk ends
                var start = buffer.Count;
                ApplyDescendantSelectors(node, location, segment, buffer, in context, result, depth);
                var end = buffer.Count;
                for (var i = start; i < end; i++)
                {
                    // Visiting a descendant can replace the array of the buffer, so the item is copied
                    var (property, childKind) = buffer[i];
                    if (IsVisitedByDescendantSegment(childKind, depth))
                    {
                        VisitDescendantChild(property.Value, childKind, location, property.Name, index: 0, segment, buffer, in context, result, depth);
                    }
                }

                buffer.Truncate(start);
                break;

            case JsonPathNodeKind.Object:
                ApplyChildSegment(segment.Selectors, node, location, in context, result, strictFailure: false);
                foreach (var property in EnumerateProperties(navigator, node, needsNames: context.TrackPaths))
                {
                    if (result.IsComplete(context.Limit))
                    {
                        return;
                    }

                    var childKind = navigator.GetKind(property.Value);
                    if (IsVisitedByDescendantSegment(childKind, depth))
                    {
                        VisitDescendantChild(property.Value, childKind, location, property.Name, index: 0, segment, buffer, in context, result, depth);
                    }
                }

                break;

            case JsonPathNodeKind.Array:
                ApplyChildSegment(segment.Selectors, node, location, in context, result, strictFailure: false);
                var elements = new ArrayElements<TValue>(navigator, node);
                try
                {
                    for (var i = 0; i < elements.Length; i++)
                    {
                        if (result.IsComplete(context.Limit))
                        {
                            return;
                        }

                        if (!elements.TryGet(i, out var value))
                        {
                            continue;
                        }

                        var childKind = navigator.GetKind(value);
                        if (IsVisitedByDescendantSegment(childKind, depth))
                        {
                            VisitDescendantChild(value, childKind, location, name: null, i, segment, buffer, in context, result, depth);
                        }
                    }
                }
                finally
                {
                    elements.Dispose();
                }

                break;

            // Every selector requires an object or an array, and a primitive value has no descendants, so nothing
            // is selected. A descendant segment never reports a path error, even in strict mode.
        }
    }

    /// <summary>Applies a descendant segment to a member or an element of a node.</summary>
    /// <param name="node">The member or the element.</param>
    /// <param name="kind">The kind of <paramref name="node"/>.</param>
    /// <param name="parentLocation">The location of the parent.</param>
    /// <param name="name">The name of the member, or <see langword="null"/> for an element.</param>
    /// <param name="index">The index of the element.</param>
    /// <param name="segment">The descendant segment.</param>
    /// <param name="buffer">The buffer of <see cref="VisitDescendants"/>.</param>
    /// <param name="context">The evaluation context.</param>
    /// <param name="result">The selected nodes.</param>
    /// <param name="parentDepth">The depth of the parent.</param>
    private static void VisitDescendantChild<TValue>(
        TValue? node,
        JsonPathNodeKind kind,
        int parentLocation,
        string? name,
        int index,
        Segment segment,
        DescendantBuffer<TValue>? buffer,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        int parentDepth)
    {
        if (!context.TrackPaths)
        {
            VisitDescendants(node, kind, parentLocation, segment, buffer, in context, result, parentDepth + 1);
            return;
        }

        var paths = context.Paths;
        var mark = paths.GetMark();
        var count = result.Count;
        var location = name is null ? paths.AddIndex(parentLocation, index) : paths.AddName(parentLocation, name);
        VisitDescendants(node, kind, location, segment, buffer, in context, result, parentDepth + 1);
        if (result.Count == count)
        {
            // Nothing is selected below the node, so its location and the ones of its descendants are not used
            paths.Reset(mark);
        }
    }

    /// <summary>Reports a stack that is almost full, which would otherwise terminate the process.</summary>
    /// <remarks>
    /// The depth of a query and the depth of a document are limited, but a filter nested in another one can walk the
    /// document again for each level of the walk around it, so the two depths multiply. The check leaves at least 64 KB of
    /// stack, so it is only needed once per filter and every <see cref="StackCheckInterval"/> levels of a document.
    /// </remarks>
    /// <exception cref="JsonPathEvaluationException">The stack is almost full.</exception>
    internal static void EnsureSufficientExecutionStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new JsonPathEvaluationException("The evaluation needs more stack than the thread has: the filters of the query are too deeply nested for a value this deep.");
    }

    /// <summary>Gets whether a descendant segment visits a member or an element of a node.</summary>
    /// <param name="kind">The kind of the member or the element.</param>
    /// <param name="parentDepth">The depth of the node.</param>
    /// <remarks>
    /// Nothing is selected from a primitive value, so it is visited only to report the depth limit, as for any other
    /// node. This also saves its path, which most of the visited nodes would allocate for nothing.
    /// </remarks>
    private static bool IsVisitedByDescendantSegment(JsonPathNodeKind kind, int parentDepth)
    {
        return kind is JsonPathNodeKind.Object or JsonPathNodeKind.Array || parentDepth >= MaxRecursionDepth;
    }

    /// <summary>
    /// Applies the selectors of a descendant segment that has name selectors to an object. The properties are
    /// enumerated once, both to match the name selectors and to visit the descendants, instead of looking up each name.
    /// </summary>
    /// <param name="node">The object.</param>
    /// <param name="location">The location of <paramref name="node"/>.</param>
    /// <param name="segment">The descendant segment.</param>
    /// <param name="buffer">Receives the properties to visit, and the ones that the name selectors select.</param>
    /// <param name="context">The evaluation context.</param>
    /// <param name="result">The selected nodes.</param>
    /// <param name="depth">The depth of <paramref name="node"/>.</param>
    private static void ApplyDescendantSelectors<TValue>(
        TValue? node,
        int location,
        Segment segment,
        DescendantBuffer<TValue> buffer,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        int depth)
    {
        var names = segment.DescendantNames!;
        var matches = buffer.Matches;
        matches.AsSpan().Fill(-1);

        // The last property with a name wins, as it does for TryGetPropertyValue
        var navigator = context.Navigator;
        foreach (var property in EnumerateProperties(navigator, node))
        {
            var kind = navigator.GetKind(property.Value);
            var slot = names.GetSlot(property.Name);
            if (slot >= 0)
            {
                matches[slot] = buffer.Count;
            }
            else if (!IsVisitedByDescendantSegment(kind, depth))
            {
                continue;
            }

            buffer.Add(property, kind);
        }

        // The selectors apply in their order, whatever the order of the properties
        var selectors = segment.Selectors;
        for (var i = 0; i < selectors.Length; i++)
        {
            navigator.Check();
            var slot = names.SelectorSlots[i];
            if (slot < 0)
            {
                ApplySelector(selectors[i], node, location, in context, result, strictFailure: false);
            }
            else if (matches[slot] >= 0)
            {
                result.Add(buffer[matches[slot]].Property.Value, ExtendWithName(location, names.Names[slot], in context));
            }
        }
    }

    private static void ApplySelector<TValue>(
        Selector selector,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        switch (selector)
        {
            case NameSelector nameSelector:
                ApplyNameSelector(nameSelector, node, location, in context, result, strictFailure);
                break;
            case WildcardSelector:
                ApplyWildcardSelector(node, location, in context, result, strictFailure);
                break;
            case IndexSelector indexSelector:
                ApplyIndexSelector(indexSelector, node, location, in context, result, strictFailure);
                break;
            case SliceSelector sliceSelector:
                ApplySliceSelector(sliceSelector, node, location, in context, result, strictFailure);
                break;
            case FilterSelector filterSelector:
                ApplyFilterSelector(filterSelector, node, location, in context, result, strictFailure);
                break;
        }
    }

    private static void ApplyNameSelector<TValue>(
        NameSelector selector,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        var navigator = context.Navigator;
        if (navigator.GetKind(node) is JsonPathNodeKind.Object)
        {
            if (!navigator.TryGetPropertyValue(node, selector.Name, out var value))
            {
                if (ReportsPathErrors(in context, strictFailure))
                    ThrowPathEvaluationError(in context, location, $"Object member '{selector.Name}' does not exist");
                return;
            }

            result.Add(value, ExtendWithName(location, selector.Name, in context));
            return;
        }

        if (ReportsPathErrors(in context, strictFailure))
            ThrowPathEvaluationError(in context, location, $"Name selector '{selector.Name}' requires an object");
    }

    private static void ApplyWildcardSelector<TValue>(
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        var navigator = context.Navigator;
        switch (navigator.GetKind(node))
        {
            case JsonPathNodeKind.Object:
                foreach (var property in EnumerateProperties(navigator, node, needsNames: context.TrackPaths))
                {
                    if (result.IsComplete(context.Limit))
                    {
                        return;
                    }

                    result.Add(property.Value, ExtendWithName(location, property.Name, in context));
                }

                break;

            case JsonPathNodeKind.Array:
                var start = 0;
                if ((result.HasDemand || context.Limit is 1) && navigator.GetArrayLength(node) > 0)
                {
                    if (navigator.TryGetElement(node, 0, out var first))
                        result.Add(first, ExtendWithIndex(location, 0, in context));

                    if (result.IsComplete(context.Limit))
                        return;

                    start = 1;
                }

                var elements = new ArrayElements<TValue>(navigator, node);
                try
                {
                    for (var i = start; i < elements.Length; i++)
                    {
                        if (result.IsComplete(context.Limit))
                        {
                            return;
                        }

                        if (!elements.TryGet(i, out var value))
                        {
                            continue;
                        }

                        result.Add(value, ExtendWithIndex(location, i, in context));
                    }
                }
                finally
                {
                    elements.Dispose();
                }

                break;

            default:
                if (ReportsPathErrors(in context, strictFailure))
                    ThrowPathEvaluationError(in context, location, "Wildcard selector requires an object or an array");
                break;
        }
    }

    private static void ApplyIndexSelector<TValue>(
        IndexSelector selector,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        var navigator = context.Navigator;
        if (navigator.GetKind(node) is not JsonPathNodeKind.Array)
        {
            if (ReportsPathErrors(in context, strictFailure))
                ThrowPathEvaluationError(in context, location, $"Index selector [{selector.Index}] requires an array");
            return;
        }

        // A single element is read directly: copying the array to reach it would cost more than any indexer does.
        var length = navigator.GetArrayLength(node);
        var index = NormalizeIndex(selector.Index, length);
        if (index >= 0 && index < length && navigator.TryGetElement(node, (int)index, out var value))
        {
            result.Add(value, ExtendWithIndex(location, index, in context));
            return;
        }

        if (ReportsPathErrors(in context, strictFailure))
            ThrowPathEvaluationError(in context, location, $"Array index [{selector.Index}] is out of range");
    }

    private static void ApplySliceSelector<TValue>(
        SliceSelector selector,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        var navigator = context.Navigator;
        if (navigator.GetKind(node) is not JsonPathNodeKind.Array)
        {
            if (ReportsPathErrors(in context, strictFailure))
                ThrowPathEvaluationError(in context, location, "Slice selector requires an array");
            return;
        }

        var step = selector.Step ?? 1;

        if (step == 0)
        {
            return;
        }

        var len = navigator.GetArrayLength(node);
        if (!TryGetSliceBounds(selector, len, out var lower, out var upper))
        {
            return;
        }

        var useDirectAccess = context.Limit is 1 || ShouldUseDirectArrayAccess(lower, upper, step, len);
        var elements = new ArrayElements<TValue>(navigator, node, useDirectAccess, isReverse: step < 0);
        try
        {
            AddSliceElements(ref elements, location, lower, upper, step, in context, result);
        }
        finally
        {
            elements.Dispose();
        }
    }

    /// <summary>Gets the elements that a slice selects.</summary>
    /// <param name="selector">The slice.</param>
    /// <param name="length">The length of the array.</param>
    /// <returns>The index of the first element, the difference between the indexes of two elements, and the number of elements.</returns>
    internal static (long Start, long Step, int Count) GetSliceElements(SliceSelector selector, int length)
    {
        var step = selector.Step ?? 1;
        if (step is 0 || !TryGetSliceBounds(selector, length, out var lower, out var upper))
            return default;

        // The upper bound is excluded when the step is positive, and the lower one when it is negative
        return (step > 0 ? lower : upper, step, (int)((upper - lower - 1) / Math.Abs(step)) + 1);
    }

    private static bool TryGetSliceBounds(SliceSelector selector, int len, out long lower, out long upper)
    {
        var step = selector.Step ?? 1;
        var start = selector.Start ?? (step >= 0 ? 0 : len - 1);
        var end = selector.End ?? (step >= 0 ? len : -len - 1);

        var nStart = Normalize(start, len);
        var nEnd = Normalize(end, len);

        if (step >= 0)
        {
            lower = Math.Clamp(nStart, 0, len);
            upper = Math.Clamp(nEnd, 0, len);
        }
        else
        {
            upper = Math.Clamp(nStart, -1, len - 1);
            lower = Math.Clamp(nEnd, -1, len - 1);
        }

        return upper > lower;
    }

    private static void AddSliceElements<TValue>(
        ref ArrayElements<TValue> elements,
        int location,
        long lower,
        long upper,
        long step,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result)
    {
        if (step > 0)
        {
            for (var i = lower; i < upper;)
            {
                if (result.IsComplete(context.Limit))
                {
                    return;
                }

                if (elements.TryGet((int)i, out var value))
                {
                    result.Add(value, ExtendWithIndex(location, i, in context));
                }

                if (step >= upper - i)
                {
                    break;
                }

                i += step;
            }
        }
        else
        {
            for (var i = upper; lower < i;)
            {
                if (result.IsComplete(context.Limit))
                {
                    return;
                }

                if (elements.TryGet((int)i, out var value))
                {
                    result.Add(value, ExtendWithIndex(location, i, in context));
                }

                if (step <= lower - i)
                {
                    break;
                }

                i += step;
            }
        }
    }

    private static bool ShouldUseDirectArrayAccess(long lower, long upper, long step, int arrayLength)
    {
        var selectedCount = 0;
        long estimatedAccessCount = 0;
        if (step > 0)
        {
            for (var index = lower; index < upper;)
            {
                selectedCount++;
                if (selectedCount > MaxDirectSliceElements)
                {
                    return false;
                }

                estimatedAccessCount += index + 1;
                if (selectedCount > 1 && estimatedAccessCount >= arrayLength)
                {
                    return false;
                }

                if (step >= upper - index)
                {
                    break;
                }

                index += step;
            }
        }
        else
        {
            for (var index = upper; lower < index;)
            {
                selectedCount++;
                if (selectedCount > MaxDirectSliceElements)
                {
                    return false;
                }

                estimatedAccessCount += index + 1;
                if (selectedCount > 1 && estimatedAccessCount >= arrayLength)
                {
                    return false;
                }

                if (step <= lower - index)
                {
                    break;
                }

                index += step;
            }
        }

        return true;
    }

    private static void ApplyFilterSelector<TValue>(
        FilterSelector selector,
        TValue? node,
        int location,
        in SegmentContext<TValue> context,
        NodeSink<TValue> result,
        bool strictFailure)
    {
        EnsureSufficientExecutionStack();
        var navigator = context.Navigator;
        var root = context.Root;
        switch (navigator.GetKind(node))
        {
            case JsonPathNodeKind.Object:
                foreach (var property in EnumerateProperties(navigator, node, needsNames: context.TrackPaths))
                {
                    if (result.IsComplete(context.Limit))
                    {
                        return;
                    }

                    if (EvaluateLogicalExpression(selector.Expression, property.Value, root, navigator))
                    {
                        result.Add(property.Value, ExtendWithName(location, property.Name, in context));
                    }
                }

                break;

            case JsonPathNodeKind.Array:
                var start = 0;
                if ((result.HasDemand || context.Limit is 1) && navigator.GetArrayLength(node) > 0)
                {
                    if (navigator.TryGetElement(node, 0, out var first) && EvaluateLogicalExpression(selector.Expression, first, root, navigator))
                        result.Add(first, ExtendWithIndex(location, 0, in context));

                    if (result.IsComplete(context.Limit))
                        return;

                    start = 1;
                }

                var elements = new ArrayElements<TValue>(navigator, node);
                try
                {
                    for (var i = start; i < elements.Length; i++)
                    {
                        if (result.IsComplete(context.Limit))
                        {
                            return;
                        }

                        if (!elements.TryGet(i, out var value))
                        {
                            continue;
                        }

                        if (EvaluateLogicalExpression(selector.Expression, value, root, navigator))
                        {
                            result.Add(value, ExtendWithIndex(location, i, in context));
                        }
                    }
                }
                finally
                {
                    elements.Dispose();
                }

                break;

            default:
                if (ReportsPathErrors(in context, strictFailure))
                    ThrowPathEvaluationError(in context, location, "Filter selector requires an object or an array");
                break;
        }
    }

    /// <summary>Extends a location with a member name, or returns it untouched when paths are not tracked.</summary>
    /// <param name="location">The location so far.</param>
    /// <param name="name">The member name.</param>
    /// <param name="context">The evaluation context.</param>
    private static int ExtendWithName<TValue>(int location, string name, in SegmentContext<TValue> context)
    {
        return context.TrackPaths ? context.Paths.AddName(location, name) : location;
    }

    /// <summary>Extends a location with an array index, or returns it untouched when paths are not tracked.</summary>
    /// <param name="location">The location so far.</param>
    /// <param name="index">The array index.</param>
    /// <param name="context">The evaluation context.</param>
    private static int ExtendWithIndex<TValue>(int location, long index, in SegmentContext<TValue> context)
    {
        return context.TrackPaths ? context.Paths.AddIndex(location, (int)index) : location;
    }

    /// <summary>Gets whether a selector that selects nothing reports a path error.</summary>
    /// <remarks>Check it before formatting a message: most selectors that select nothing report no error.</remarks>
    private static bool ReportsPathErrors<TValue>(in SegmentContext<TValue> context, bool strictFailure)
    {
        return context.Mode is JsonPathEvaluationMode.Strict && strictFailure;
    }

    [DoesNotReturn]
    private static void ThrowPathEvaluationError<TValue>(in SegmentContext<TValue> context, int location, string error)
    {
        // The strict mode always creates the table
        throw new JsonPathEvaluationException($"Path error at {context.Paths!.BuildNormalizedPath(location)}: {error}");
    }

    /// <summary>Tests a filter expression on a node, as a filter selector does.</summary>
    internal static bool EvaluateFilter<TValue>(LogicalExpression expression, TValue? currentNode, TValue? root, EvaluationNavigator<TValue> navigator)
    {
        return EvaluateLogicalExpression(expression, currentNode, root, navigator);
    }

    /// <summary>Gets whether an expression uses <c>$</c>, the root value.</summary>
    internal static bool ContainsAbsoluteQuery(object? expression)
    {
        return expression switch
        {
            FilterQuery query => query.Kind is FilterQueryKind.Absolute || query.Segments.Any(segment => segment.Selectors.Any(selector =>
                selector is FilterSelector filter && ContainsAbsoluteQuery(filter.Expression))),
            SingularQueryComparable singular => !singular.Query.IsRelative,
            FunctionCallExpression function => function.Arguments.Any(argument => ContainsAbsoluteQuery(argument.Value)),
            OrExpression or => or.Operands.Any(ContainsAbsoluteQuery),
            AndExpression and => and.Operands.Any(ContainsAbsoluteQuery),
            NotExpression not => ContainsAbsoluteQuery(not.Operand),
            ComparisonExpression comparison => ContainsAbsoluteQuery(comparison.Left) || ContainsAbsoluteQuery(comparison.Right),
            ExistenceTestExpression existence => ContainsAbsoluteQuery(existence.Query),
            FunctionCallComparable comparable => ContainsAbsoluteQuery(comparable.FunctionCall),
            _ => false,
        };
    }

    private static bool EvaluateLogicalExpression<TValue>(
        LogicalExpression expr,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        navigator.Check();
        return expr switch
        {
            // The operands of a chain are held in a list rather than nested pairwise, so a chain of any length
            // costs a single evaluation frame. Both operators still short-circuit.
            OrExpression or => EvaluateAnyOperand(or.Operands, currentNode, root, navigator),
            AndExpression and => EvaluateEveryOperand(and.Operands, currentNode, root, navigator),
            NotExpression not => !EvaluateLogicalExpression(not.Operand, currentNode, root, navigator),
            ComparisonExpression comp => EvaluateComparison(comp, currentNode, root, navigator),
            ExistenceTestExpression existence => EvaluateExistenceTest(existence, currentNode, root, navigator),
            FunctionCallExpression func => EvaluateFunctionAsLogical(func, currentNode, root, navigator),
            _ => false,
        };
    }

    private static bool EvaluateAnyOperand<TValue>(
        LogicalExpression[] operands,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        foreach (var operand in operands)
        {
            if (EvaluateLogicalExpression(operand, currentNode, root, navigator))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EvaluateEveryOperand<TValue>(
        LogicalExpression[] operands,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        foreach (var operand in operands)
        {
            if (!EvaluateLogicalExpression(operand, currentNode, root, navigator))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EvaluateExistenceTest<TValue>(
        ExistenceTestExpression test,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        if (GetSingularQuery(test.Query, navigator) is { } singular)
            return TryEvaluateSingularQuery(singular, currentNode, root, navigator, out _);

        // A query from the root gives the same answer for every node the filter tests
        if (navigator.IsPure && navigator.Existences.TryGetValue(test, out var cached))
            return cached;

        // Only whether a node exists matters, so stop at the first one.
        var exists = EvaluateFilterQuery(test.Query, currentNode, root, navigator, limit: 1).Count > 0;
        if (navigator.IsPure && IsRootInvariantQuery(test.Query))
            navigator.Existences.Add(test, exists);

        return exists;
    }

    private static bool EvaluateComparison<TValue>(
        ComparisonExpression comp,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        var left = ResolveComparable(comp.Left, currentNode, root, navigator);
        var right = ResolveComparable(comp.Right, currentNode, root, navigator);

        return comp.Operator switch
        {
            ComparisonOperator.Equal => CompareEqual(left, right, navigator),
            ComparisonOperator.NotEqual => !CompareEqual(left, right, navigator),
            ComparisonOperator.LessThan => CompareLessThan(left, right, navigator),
            ComparisonOperator.LessThanOrEqual => CompareLessThan(left, right, navigator) || CompareEqual(left, right, navigator),
            ComparisonOperator.GreaterThan => CompareLessThan(right, left, navigator),
            ComparisonOperator.GreaterThanOrEqual => CompareLessThan(right, left, navigator) || CompareEqual(left, right, navigator),
            _ => false,
        };
    }

    private enum ResolvedValueKind
    {
        Nothing,
        Node,
        Scalar,
    }

    private readonly struct ResolvedValue<TValue>
    {
        private ResolvedValue(TValue? node)
        {
            Kind = ResolvedValueKind.Node;
            Node = node;
            Scalar = default;
        }

        private ResolvedValue(in ScalarValue scalar)
        {
            Kind = ResolvedValueKind.Scalar;
            Node = default;
            Scalar = scalar;
        }

        public ResolvedValueKind Kind { get; }

        public TValue? Node { get; }

        public ScalarValue Scalar { get; }

        public bool IsNothing => Kind is ResolvedValueKind.Nothing;

        public static ResolvedValue<TValue> FromNode(TValue? node) => new(node);

        public static ResolvedValue<TValue> FromScalar(in ScalarValue scalar) => new(in scalar);

        public static ResolvedValue<TValue> FromNothing() => default;
    }

    private static ResolvedValue<TValue> ResolveComparable<TValue>(
        Comparable comparable,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        switch (comparable)
        {
            case LiteralComparable literal:
                return literal.IsScalar ? ResolvedValue<TValue>.FromScalar(literal.Scalar) : ResolvedValue<TValue>.FromNothing();

            case SingularQueryComparable sq:
            {
                return TryEvaluateSingularQuery(sq.Query, currentNode, root, navigator, out var node)
                    ? ResolvedValue<TValue>.FromNode(node)
                    : ResolvedValue<TValue>.FromNothing();
            }

            case FunctionCallComparable fc:
                return EvaluateFunction(fc.FunctionCall, currentNode, root, navigator);

            default:
                return ResolvedValue<TValue>.FromNothing();
        }
    }

    private static bool CompareEqual<TValue>(
        in ResolvedValue<TValue> left,
        in ResolvedValue<TValue> right,
        EvaluationNavigator<TValue> navigator)
    {
        if (left.IsNothing && right.IsNothing)
        {
            return true;
        }

        if (left.IsNothing || right.IsNothing)
        {
            return false;
        }

        if (left.Kind is ResolvedValueKind.Scalar && right.Kind is ResolvedValueKind.Scalar)
        {
            return ScalarValuesEqual(left.Scalar, right.Scalar, navigator);
        }

        if (left.Kind is ResolvedValueKind.Scalar)
        {
            return ScalarAndNodeEqual(left.Scalar, right.Node, navigator);
        }

        if (right.Kind is ResolvedValueKind.Scalar)
        {
            return ScalarAndNodeEqual(right.Scalar, left.Node, navigator);
        }

        return NodesEqual(left.Node, right.Node, navigator, depth: 0);
    }

    private static bool CompareLessThan<TValue>(
        in ResolvedValue<TValue> left,
        in ResolvedValue<TValue> right,
        EvaluationNavigator<TValue> navigator)
    {
        if (left.IsNothing || right.IsNothing)
        {
            return false;
        }

        if (TryGetNumber(left, navigator, out var leftNumber) && TryGetNumber(right, navigator, out var rightNumber))
        {
            return !double.IsNaN(leftNumber.Value) && !double.IsNaN(rightNumber.Value) && CompareNumbers(leftNumber, rightNumber, navigator) < 0;
        }

        if (TryGetString(left, navigator, out var leftString) && TryGetString(right, navigator, out var rightString))
        {
            return CompareByScalarValue(leftString, rightString, navigator) < 0;
        }

        return false;
    }

    /// <summary>
    /// Orders two strings the way RFC 9535 §2.3.5.2.2 does, by their Unicode scalar values. An ordinal comparison
    /// would order them by UTF-16 code unit instead, which puts every supplementary character before U+E000 to
    /// U+FFFF because it is written as a surrogate pair.
    /// </summary>
    /// <param name="left">The first string.</param>
    /// <param name="right">The second string.</param>
    /// <returns>A negative number, zero or a positive number, as <see cref="string.CompareTo(string)"/> does.</returns>
    private static int CompareByScalarValue<TValue>(string? left, string? right, EvaluationNavigator<TValue> navigator)
    {
        if (left is null || right is null)
        {
            return (left is null ? 0 : 1) - (right is null ? 0 : 1);
        }

        var shared = Math.Min(left.Length, right.Length);
        for (var i = 0; i < shared; i++)
        {
            navigator.Check();
            if (left[i] != right[i])
            {
                return ScalarOrderOf(left[i]) - ScalarOrderOf(right[i]);
            }
        }

        return left.Length - right.Length;
    }

    /// <summary>
    /// Ranks a code unit so that comparing units one by one yields the scalar value order: a surrogate stands for
    /// a scalar value above the BMP, so it has to rank above every character that is not one. Sorting the halves
    /// of a pair among themselves keeps their order, since both halves grow with the scalar value they encode.
    /// </summary>
    private static int ScalarOrderOf(char value) => char.IsSurrogate(value) ? value + 0x10000 : value;

    private static bool ScalarValuesEqual<TValue>(in ScalarValue left, in ScalarValue right, EvaluationNavigator<TValue> navigator)
    {
        if (left.Kind != right.Kind)
        {
            return false;
        }

        return left.Kind switch
        {
            JsonPathNodeKind.Null => true,
            JsonPathNodeKind.Boolean => left.BooleanValue == right.BooleanValue,
            JsonPathNodeKind.Number => CompareNumbers(NumberOperand<TValue>.FromScalar(left), NumberOperand<TValue>.FromScalar(right), navigator) is 0,
            JsonPathNodeKind.String => StringsEqual(left.StringValue, right.StringValue, navigator),
            _ => false,
        };
    }

    private static bool ScalarAndNodeEqual<TValue>(in ScalarValue scalar, TValue? node, EvaluationNavigator<TValue> navigator)
    {
        var kind = navigator.GetKind(node);
        if (scalar.Kind != kind)
        {
            return false;
        }

        return scalar.Kind switch
        {
            JsonPathNodeKind.Null => true,
            JsonPathNodeKind.Boolean => navigator.TryGetBoolean(node, out var value) && scalar.BooleanValue == value,
            JsonPathNodeKind.Number => navigator.TryGetNumber(node, out var value)
                                       && CompareNumbers(NumberOperand<TValue>.FromScalar(scalar), NumberOperand<TValue>.FromNode(node, value), navigator) is 0,
            JsonPathNodeKind.String => StringAndNodeEqual(scalar, node, navigator),
            _ => false,
        };
    }

    private static bool StringAndNodeEqual<TValue>(in ScalarValue scalar, TValue? node, EvaluationNavigator<TValue> navigator)
    {
        // A literal is compared with the text of the value, so the value does not have to be decoded to a string
        if (scalar.Utf8Text is { } utf8 && navigator.TryStringEquals(node, utf8, out var equals))
            return equals;

        return navigator.TryGetString(node, out var value) && StringsEqual(scalar.StringValue, value, navigator);
    }

    private static bool NodesEqual<TValue>(TValue? left, TValue? right, EvaluationNavigator<TValue> navigator, int depth)
    {
        if (depth > MaxRecursionDepth)
        {
            throw new JsonPathEvaluationException($"Maximum recursion depth of {MaxRecursionDepth} exceeded while comparing two values. A value is too deeply nested, or the navigator exposes a cycle.");
        }

        var leftKind = navigator.GetKind(left);
        var rightKind = navigator.GetKind(right);
        if (leftKind != rightKind)
        {
            return false;
        }

        if (leftKind is JsonPathNodeKind.Array or JsonPathNodeKind.Object)
        {
            if (navigator.IsSameInstance(left, right))
                return true;

            if (depth % StackCheckInterval is 0)
            {
                EnsureSufficientExecutionStack();
            }
        }

        switch (leftKind)
        {
            case JsonPathNodeKind.Null:
                return true;

            case JsonPathNodeKind.Boolean:
                return navigator.TryGetBoolean(left, out var leftBoolean)
                       && navigator.TryGetBoolean(right, out var rightBoolean)
                       && leftBoolean == rightBoolean;

            case JsonPathNodeKind.Number:
                return navigator.TryGetNumber(left, out var leftNumber)
                       && navigator.TryGetNumber(right, out var rightNumber)
                       && CompareNumbers(NumberOperand<TValue>.FromNode(left, leftNumber), NumberOperand<TValue>.FromNode(right, rightNumber), navigator) is 0;

            case JsonPathNodeKind.String:
                return navigator.TryGetString(left, out var leftString)
                       && navigator.TryGetString(right, out var rightString)
                       && StringsEqual(leftString, rightString, navigator);

            case JsonPathNodeKind.Array:
                return ArraysEqual(left, right, navigator, depth);

            case JsonPathNodeKind.Object:
                return ObjectsEqual(left, right, navigator, depth);

            default:
                return false;
        }
    }

    private static bool StringsEqual<TValue>(string? left, string? right, EvaluationNavigator<TValue> navigator)
    {
        if (!ReferenceEquals(left, right) && left is not null && right is not null && left.Length == right.Length)
            navigator.Check(left.Length);

        return string.Equals(left, right, StringComparison.Ordinal);
    }

    private static bool ArraysEqual<TValue>(TValue? left, TValue? right, EvaluationNavigator<TValue> navigator, int depth)
    {
        if (navigator.GetArrayLength(left) != navigator.GetArrayLength(right))
        {
            return false;
        }

        var leftElements = new ArrayElements<TValue>(navigator, left);
        try
        {
            var rightElements = new ArrayElements<TValue>(navigator, right);
            try
            {
                for (var i = 0; i < leftElements.Length; i++)
                {
                    if (!leftElements.TryGet(i, out var leftValue) || !rightElements.TryGet(i, out var rightValue))
                    {
                        return false;
                    }

                    if (!NodesEqual(leftValue, rightValue, navigator, depth + 1))
                    {
                        return false;
                    }
                }

                return true;
            }
            finally
            {
                rightElements.Dispose();
            }
        }
        finally
        {
            leftElements.Dispose();
        }
    }

    private static bool ObjectsEqual<TValue>(TValue? left, TValue? right, EvaluationNavigator<TValue> navigator, int depth)
    {
        if (navigator.HasConstantTimePropertyLookup)
        {
            var leftCount = 0;
            foreach (var property in EnumerateProperties(navigator, left))
            {
                leftCount++;
                if (!navigator.TryGetPropertyValue(right, property.Name, out var rightValue))
                {
                    return false;
                }

                if (!NodesEqual(property.Value, rightValue, navigator, depth + 1))
                {
                    return false;
                }
            }

            return leftCount == CountProperties(right, navigator);
        }

        var leftProperties = new Dictionary<string, TValue?>(StringComparer.Ordinal);
        foreach (var property in EnumerateProperties(navigator, left))
        {
            leftProperties[property.Name] = property.Value;
        }

        var rightProperties = new Dictionary<string, TValue?>(StringComparer.Ordinal);
        foreach (var property in EnumerateProperties(navigator, right))
        {
            rightProperties[property.Name] = property.Value;
        }

        if (leftProperties.Count != rightProperties.Count)
        {
            return false;
        }

        foreach (var (name, leftValue) in leftProperties)
        {
            if (!rightProperties.TryGetValue(name, out var rightValue))
            {
                return false;
            }

            if (!NodesEqual(leftValue, rightValue, navigator, depth + 1))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetNumber<TValue>(in ResolvedValue<TValue> value, EvaluationNavigator<TValue> navigator, out NumberOperand<TValue> result)
    {
        if (value.Kind is ResolvedValueKind.Scalar)
        {
            if (value.Scalar.Kind is JsonPathNodeKind.Number)
            {
                result = NumberOperand<TValue>.FromScalar(value.Scalar);
                return true;
            }

            result = default;
            return false;
        }

        if (navigator.GetKind(value.Node) is JsonPathNodeKind.Number && navigator.TryGetNumber(value.Node, out var number))
        {
            result = NumberOperand<TValue>.FromNode(value.Node, number);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Compares two numbers exactly. Rounding to the nearest <see cref="double"/> keeps the order of numbers, so two numbers
    /// whose <see cref="double"/> values are not adjacent compare like them. The numbers whose <see cref="double"/> values
    /// are equal or adjacent need their texts to be told apart: a parser does not always round to the nearest
    /// <see cref="double"/>. <see cref="System.Text.Json.Utf8JsonReader.TryGetDouble(out double)"/> rounds <c>9007199254740993.00000000000000</c>,
    /// halfway between two <see cref="double"/> values, up to <c>9007199254740994</c>, but <c>9007199254740993</c> down to
    /// <c>9007199254740992</c>.
    /// </summary>
    /// <returns>
    /// A negative number, zero or a positive number. A <see cref="double.NaN"/>, which only a custom function returns, is
    /// smaller than every number and equal to itself, as <see cref="double.CompareTo(double)"/> orders it.
    /// </returns>
    private static int CompareNumbers<TValue>(in NumberOperand<TValue> left, in NumberOperand<TValue> right, EvaluationNavigator<TValue> navigator)
    {
        var comparison = left.Value.CompareTo(right.Value);
        if (comparison is 0)
            return double.IsNaN(left.Value) ? 0 : CompareNumberTexts(left, right, navigator, comparison);

        var (smaller, larger) = comparison < 0 ? (left.Value, right.Value) : (right.Value, left.Value);
        if (Math.BitIncrement(smaller) == larger)
            return CompareNumberTexts(left, right, navigator, comparison);

        return comparison;
    }

    // Kept apart from CompareNumbers so that its buffers are only allocated on the stack when the doubles are close
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CompareNumberTexts<TValue>(in NumberOperand<TValue> left, in NumberOperand<TValue> right, EvaluationNavigator<TValue> navigator, int doubleComparison)
    {
        Span<byte> leftBuffer = stackalloc byte[JsonNodeNavigator.NumberBufferLength];
        Span<byte> rightBuffer = stackalloc byte[JsonNodeNavigator.NumberBufferLength];
        if (left.TryGetText(navigator, leftBuffer, out var leftText)
            && right.TryGetText(navigator, rightBuffer, out var rightText))
        {
            // The texts of most numbers are too short to count
            navigator.Check(((long)leftText.Length + rightText.Length) / 16);
            if (JsonNumberComparer.TryCompare(leftText, rightText, out var result))
                return result;
        }

        // The text of a number is unknown, or is not a number: the doubles are all there is to compare
        return doubleComparison;
    }

    /// <summary>A number to compare: a value of the document, or a literal or the result of a function.</summary>
    private readonly struct NumberOperand<TValue>
    {
        private readonly TValue? _node;
        private readonly byte[]? _text;
        private readonly bool _isNode;

        private NumberOperand(double value, TValue? node, byte[]? text, bool isNode)
        {
            Value = value;
            _node = node;
            _text = text;
            _isNode = isNode;
        }

        /// <summary>Gets the number rounded to the nearest <see cref="double"/>.</summary>
        public double Value { get; }

        public static NumberOperand<TValue> FromNode(TValue? node, double value) => new(value, node, text: null, isNode: true);

        public static NumberOperand<TValue> FromScalar(in ScalarValue scalar) => new(scalar.NumberValue, node: default, scalar.Utf8Text, isNode: false);

        public bool TryGetText(EvaluationNavigator<TValue> navigator, Span<byte> buffer, out ReadOnlySpan<byte> result)
        {
            if (_isNode)
                return navigator.TryGetNumberUtf8(_node, buffer, out result);

            if (_text is not null)
            {
                result = _text;
                return true;
            }

            // A number computed by a function, such as length(), is exactly its double. Infinity and NaN have no text.
            if (Value.TryFormat(buffer, out var written, "R", CultureInfo.InvariantCulture))
            {
                result = buffer[..written];
                return true;
            }

            result = default;
            return false;
        }
    }

    private static bool TryGetString<TValue>(in ResolvedValue<TValue> value, EvaluationNavigator<TValue> navigator, out string? result)
    {
        if (value.Kind is ResolvedValueKind.Scalar)
        {
            if (value.Scalar.Kind is JsonPathNodeKind.String)
            {
                result = value.Scalar.StringValue;
                return true;
            }

            result = null;
            return false;
        }

        if (navigator.GetKind(value.Node) is JsonPathNodeKind.String)
        {
            return navigator.TryGetString(value.Node, out result);
        }

        result = null;
        return false;
    }

    /// <summary>Evaluates a filter query, stopping once it has produced <paramref name="limit"/> nodes.</summary>
    /// <param name="query">The query.</param>
    /// <param name="currentNode">The node <c>@</c> stands for.</param>
    /// <param name="root">The node <c>$</c> stands for.</param>
    /// <param name="navigator">The navigator.</param>
    /// <param name="limit">
    /// How many nodes the caller needs: 1 to test for existence, 2 to tell a single node from several. Nodes past it
    /// cannot change the caller's answer, so they are not searched for.
    /// </param>
    /// <returns>The nodes, in document order, up to <paramref name="limit"/>. Their paths are not tracked.</returns>
    private static NodeSink<TValue> EvaluateFilterQuery<TValue>(
        FilterQuery query,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator,
        int limit,
        bool countOnly = false)
    {
        var startNode = query.Kind is FilterQueryKind.Relative ? currentNode : root;
        var segments = query.Segments;
        if (segments.Length is 0)
        {
            var single = new NodeSink<TValue>(navigator, retention: countOnly ? 0 : int.MaxValue);
            single.Add(startNode, PathTable.Root);
            return single;
        }

        // Only the last segment produces the query's nodes, so it alone may stop early; an intermediate segment
        // that stopped would drop nodes the next segments could still select from.
        var intermediate = new SegmentContext<TValue>(root, navigator, JsonPathEvaluationMode.Lax, paths: null, trackPaths: false, limit: int.MaxValue);
        var last = new SegmentContext<TValue>(root, navigator, JsonPathEvaluationMode.Lax, paths: null, trackPaths: false, limit);

        // The first segment starts from a single node, so apply it directly rather than through a one-item list.
        var nodes = new NodeSink<TValue>(navigator, retention: segments.Length is 1 && countOnly ? 0 : int.MaxValue);
        if (segments.Length is 1)
        {
            ApplySegment(segments[0], startNode, PathTable.Root, in last, nodes);
            return nodes;
        }

        ApplySegment(segments[0], startNode, PathTable.Root, in intermediate, nodes);
        for (var i = 1; i < segments.Length - 1; i++)
        {
            nodes = ApplySegment(segments[i], nodes, in intermediate);
        }

        var result = new NodeSink<TValue>(navigator, retention: countOnly ? 0 : int.MaxValue);
        ApplySegment(segments[^1], nodes, in last, result);
        nodes = result;

        return nodes;
    }

    /// <summary>Gets the singular query that a filter query can be evaluated as, without collecting the nodes of each segment.</summary>
    /// <returns>
    /// The singular query, or <see langword="null"/> when the query is not singular, or when the intermediate results are
    /// limited: the general evaluation counts the node of each segment against that limit.
    /// </returns>
    private static SingularQuery? GetSingularQuery<TValue>(FilterQuery query, EvaluationNavigator<TValue> navigator)
    {
        return navigator.MaximumIntermediateResults is null ? query.SingularQuery : null;
    }

    private static bool TryEvaluateSingularQuery<TValue>(
        SingularQuery query,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator,
        out TValue? node)
    {
        // A query from the root gives the same node for every node the filter tests, and an index can take a time
        // proportional to the length of the array
        if (!query.IsRelative && query.Segments.Length > 0 && navigator.IsPure)
        {
            navigator.Check();
            if (!navigator.SingularQueries.TryGetValue(query, out var result))
            {
                result.Found = TryFollowSingularQuery(query, currentNode, root, navigator, out result.Node);
                navigator.SingularQueries.Add(query, result);
            }

            node = result.Node;
            return result.Found;
        }

        return TryFollowSingularQuery(query, currentNode, root, navigator, out node);
    }

    private static bool TryFollowSingularQuery<TValue>(
        SingularQuery query,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator,
        out TValue? node)
    {
        node = query.IsRelative ? currentNode : root;

        foreach (var segment in query.Segments)
        {
            navigator.Check();
            switch (segment.Kind)
            {
                case SingularQuerySegmentKind.Name:
                    if (navigator.GetKind(node) is not JsonPathNodeKind.Object
                        || !navigator.TryGetPropertyValue(node, segment.Name!, out node))
                    {
                        return false;
                    }

                    break;

                case SingularQuerySegmentKind.Index:
                    if (navigator.GetKind(node) is not JsonPathNodeKind.Array)
                    {
                        return false;
                    }

                    var length = navigator.GetArrayLength(node);
                    var index = NormalizeIndex(segment.Index, length);
                    if (index < 0 || index >= length || !navigator.TryGetElement(node, (int)index, out node))
                    {
                        return false;
                    }

                    break;
            }
        }

        return true;
    }

    private static bool EvaluateFunctionAsLogical<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        if (func.ResultType is FunctionExpressionType.LogicalType)
        {
            if (func.CustomFunction is not null)
            {
                return EvaluateCustomFunction(func, currentNode, root, navigator).Logical;
            }

            return func.Name switch
            {
                "match" => EvaluateMatchFunction(func, currentNode, root, navigator),
                "search" => EvaluateSearchFunction(func, currentNode, root, navigator),
                _ => false,
            };
        }

        if (func.ResultType is FunctionExpressionType.NodesType)
        {
            var nodes = EvaluateFunctionAsNodes(func, currentNode, root, navigator, limit: 1);
            return nodes.Count > 0;
        }

        return false;
    }

    private static ResolvedValue<TValue> EvaluateFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        if (func.CustomFunction is not null)
        {
            var value = EvaluateCustomFunction(func, currentNode, root, navigator);
            if (value.IsNothing)
            {
                return ResolvedValue<TValue>.FromNothing();
            }

            if (value.IsNode)
            {
                return ResolvedValue<TValue>.FromNode(value.Node);
            }

            if (value.TryGetString(navigator, out var text))
            {
                return ResolvedValue<TValue>.FromScalar(ScalarValue.FromString(text));
            }

            if (value.TryGetNumber(navigator, out var number))
            {
                return ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(number));
            }

            if (value.TryGetBoolean(navigator, out var boolean))
            {
                return ResolvedValue<TValue>.FromScalar(ScalarValue.FromBoolean(boolean));
            }

            return ResolvedValue<TValue>.FromScalar(ScalarValue.Null());
        }

        return func.Name switch
        {
            "length" => EvaluateLengthFunction(func, currentNode, root, navigator),
            "count" => EvaluateCountFunction(func, currentNode, root, navigator),
            "value" => EvaluateValueFunction(func, currentNode, root, navigator),
            "match" => ResolvedValue<TValue>.FromScalar(ScalarValue.FromBoolean(EvaluateMatchFunction(func, currentNode, root, navigator))),
            "search" => ResolvedValue<TValue>.FromScalar(ScalarValue.FromBoolean(EvaluateSearchFunction(func, currentNode, root, navigator))),
            _ => ResolvedValue<TValue>.FromNothing(),
        };
    }

    private static NodeSink<TValue> EvaluateFunctionAsNodes<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator,
        int limit)
    {
        var nodes = EvaluateCustomFunction(func, currentNode, root, navigator).Nodes;
        var result = new NodeSink<TValue>(navigator);
        foreach (var node in nodes)
        {
            if (result.Count >= limit)
            {
                break;
            }

            result.Add(node, PathTable.Root);
        }

        return result;
    }

    private static JsonPathFunctionArgument<TValue> EvaluateCustomFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        navigator.Check();
        var function = func.CustomFunction ?? throw new InvalidOperationException("Missing custom function implementation.");
        var arguments = new JsonPathFunctionArgument<TValue>[func.Arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            navigator.Check();
            var argument = func.Arguments[i];
            arguments[i] = function.ParameterTypes[i] switch
            {
                JsonPathFunctionType.Value => ToFunctionValue(ResolveFunctionArgumentAsValue(argument, currentNode, root, navigator)),
                JsonPathFunctionType.Logical => JsonPathFunctionArgument<TValue>.FromLogical(
                    EvaluateLogicalExpression((LogicalExpression)argument.Value!, currentNode, root, navigator)),
                JsonPathFunctionType.Nodes => JsonPathFunctionArgument<TValue>.FromNodes(
                    ResolveFunctionArgumentAsNodes(argument, currentNode, root, navigator, int.MaxValue).Values),
                _ => throw new InvalidOperationException("Invalid custom function parameter type."),
            };
        }

        navigator.Check();
        var result = function.Invoke(Array.AsReadOnly(arguments), navigator);
        navigator.Check();
        if (result.Type != function.ResultType)
        {
            throw new JsonPathEvaluationException($"Function '{function.Name}' returned {result.Type}, but declared {function.ResultType}.");
        }

        return result;
    }

    private static JsonPathFunctionArgument<TValue> ToFunctionValue<TValue>(ResolvedValue<TValue> value)
    {
        if (value.IsNothing)
        {
            return JsonPathFunctionArgument<TValue>.Nothing;
        }

        if (value.Kind is ResolvedValueKind.Node)
        {
            return JsonPathFunctionArgument<TValue>.FromNode(value.Node);
        }

        return value.Scalar.Kind switch
        {
            JsonPathNodeKind.String => JsonPathFunctionArgument<TValue>.FromString(value.Scalar.StringValue!),
            JsonPathNodeKind.Number => JsonPathFunctionArgument<TValue>.FromNumber(value.Scalar.NumberValue),
            JsonPathNodeKind.Boolean => JsonPathFunctionArgument<TValue>.FromBoolean(value.Scalar.BooleanValue),
            _ => JsonPathFunctionArgument<TValue>.Null,
        };
    }

    private static ResolvedValue<TValue> EvaluateLengthFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        var argValue = ResolveFunctionArgumentAsValue(func.Arguments[0], currentNode, root, navigator);
        if (argValue.IsNothing)
        {
            return ResolvedValue<TValue>.FromNothing();
        }

        if (argValue.Kind is ResolvedValueKind.Scalar)
        {
            return argValue.Scalar.Kind is JsonPathNodeKind.String
                ? ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(CountUnicodeScalarValues(argValue.Scalar.StringValue!, navigator)))
                : ResolvedValue<TValue>.FromNothing();
        }

        return navigator.GetKind(argValue.Node) switch
        {
            JsonPathNodeKind.Array => ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(navigator.GetArrayLength(argValue.Node))),
            JsonPathNodeKind.Object => ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(CountProperties(argValue.Node, navigator))),
            JsonPathNodeKind.String when navigator.TryGetString(argValue.Node, out var value) =>
                ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(CountUnicodeScalarValues(value!, navigator))),
            _ => ResolvedValue<TValue>.FromNothing(),
        };
    }

    private static ResolvedValue<TValue> EvaluateCountFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        navigator.Check();
        var argument = func.Arguments[0];
        if (navigator.IsPure && navigator.Counts.TryGetValue(func, out var cached))
            return ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(cached));

        var invariant = navigator.IsPure && IsRootInvariantQuery(argument.Value);
        if (argument.Value is FilterQuery query)
        {
            var count = GetSingularQuery(query, navigator) is { } singular
                ? (TryEvaluateSingularQuery(singular, currentNode, root, navigator, out _) ? 1 : 0)
                : EvaluateFilterQuery(query, currentNode, root, navigator, limit: int.MaxValue, countOnly: true).Count;
            if (invariant)
                navigator.Counts.Add(func, count);

            return ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(count));
        }

        var nodes = ResolveFunctionArgumentAsNodes(func.Arguments[0], currentNode, root, navigator, limit: int.MaxValue);
        return ResolvedValue<TValue>.FromScalar(ScalarValue.FromNumber(nodes.Count));
    }

    /// <summary>
    /// Gets whether an expression is a query from the root whose nodes do not depend on the node the filter tests: its
    /// nested filters only call the built-in functions, which have no side effect.
    /// </summary>
    private static bool IsRootInvariantQuery(object? expression)
    {
        return expression is FilterQuery { Kind: FilterQueryKind.Absolute } query && ContainsOnlyBuiltInFunctions(query);
    }

    private static bool ContainsOnlyBuiltInFunctions(object? expression)
    {
        return expression switch
        {
            FilterQuery query => query.Segments.All(segment => segment.Selectors.All(selector =>
                selector is not FilterSelector filter || ContainsOnlyBuiltInFunctions(filter.Expression))),
            FunctionCallExpression function => function.CustomFunction is null && function.Name is "count" or "length" or "value" or "match" or "search"
                && function.Arguments.All(argument => ContainsOnlyBuiltInFunctions(argument.Value)),
            OrExpression or => or.Operands.All(ContainsOnlyBuiltInFunctions),
            AndExpression and => and.Operands.All(ContainsOnlyBuiltInFunctions),
            NotExpression not => ContainsOnlyBuiltInFunctions(not.Operand),
            ComparisonExpression comparison => ContainsOnlyBuiltInFunctions(comparison.Left) && ContainsOnlyBuiltInFunctions(comparison.Right),
            ExistenceTestExpression existence => ContainsOnlyBuiltInFunctions(existence.Query),
            FunctionCallComparable comparable => ContainsOnlyBuiltInFunctions(comparable.FunctionCall),
            _ => true,
        };
    }

    private static ResolvedValue<TValue> EvaluateValueFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        if (func.Arguments[0].Value is FilterQuery query && GetSingularQuery(query, navigator) is { } singular)
        {
            return TryEvaluateSingularQuery(singular, currentNode, root, navigator, out var node)
                ? ResolvedValue<TValue>.FromNode(node)
                : ResolvedValue<TValue>.FromNothing();
        }

        // A query from the root gives the same nodes for every node the filter tests: evaluating it again for each
        // one would make the filter cost the size of the document times the number of nodes it tests
        if (navigator.IsPure && navigator.Values.TryGetValue(func, out var cached))
            return cached.Found ? ResolvedValue<TValue>.FromNode(cached.Node) : ResolvedValue<TValue>.FromNothing();

        var nodes = ResolveFunctionArgumentAsNodes(func.Arguments[0], currentNode, root, navigator, limit: 2);
        var found = nodes.Count is 1;
        var result = found ? nodes[0].Value : default;
        if (navigator.IsPure && IsRootInvariantQuery(func.Arguments[0].Value))
            navigator.Values.Add(func, (found, result));

        return found ? ResolvedValue<TValue>.FromNode(result) : ResolvedValue<TValue>.FromNothing();
    }

    private static bool EvaluateMatchFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        var strValue = ResolveFunctionArgumentAsValue(func.Arguments[0], currentNode, root, navigator);
        var patternValue = ResolveFunctionArgumentAsValue(func.Arguments[1], currentNode, root, navigator);

        if (strValue.IsNothing || patternValue.IsNothing)
        {
            return false;
        }

        var str = GetStringFromValue(strValue, navigator);
        var pattern = GetStringFromValue(patternValue, navigator);

        if (str is null || pattern is null)
        {
            return false;
        }

        return IsRegexMatch(func, str, pattern, anchored: true, navigator);
    }

    private static bool EvaluateSearchFunction<TValue>(
        FunctionCallExpression func,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        var strValue = ResolveFunctionArgumentAsValue(func.Arguments[0], currentNode, root, navigator);
        var patternValue = ResolveFunctionArgumentAsValue(func.Arguments[1], currentNode, root, navigator);

        if (strValue.IsNothing || patternValue.IsNothing)
        {
            return false;
        }

        var str = GetStringFromValue(strValue, navigator);
        var pattern = GetStringFromValue(patternValue, navigator);

        if (str is null || pattern is null)
        {
            return false;
        }

        return IsRegexMatch(func, str, pattern, anchored: false, navigator);
    }

    /// <summary>
    /// Runs an I-Regexp pattern (RFC 9485) against a string. Per RFC 9535 §2.4.6/§2.4.7, a pattern that is not an
    /// I-Regexp yields LogicalFalse rather than an error.
    /// </summary>
    /// <param name="func">The call being evaluated, used to cache the compiled pattern.</param>
    /// <param name="input">The string to test.</param>
    /// <param name="iRegexp">The I-Regexp pattern.</param>
    /// <param name="anchored">Whether the pattern must match the whole string (<c>match()</c>) or any substring (<c>search()</c>).</param>
    /// <param name="evaluation">The navigator, which counts the work.</param>
    /// <returns><see langword="true"/> when the pattern matches; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="JsonPathEvaluationException">The pattern exceeds a limit, so whether it matches is not known.</exception>
    private static bool IsRegexMatch<TValue>(FunctionCallExpression func, string input, string iRegexp, bool anchored, EvaluationNavigator<TValue> evaluation)
    {
        evaluation.Check((long)input.Length + iRegexp.Length + 1);
        // Translating and compiling a NonBacktracking regex costs far more than matching one, so reuse the
        // patterns this call compiled recently rather than rebuilding one for every node the filter visits.
        if (!func.TryGetRegex(iRegexp, out var entry))
        {
            evaluation.Check(RegexCompilationWork + ((long)iRegexp.Length * RegexCompilationWorkPerCharacter));
            entry = func.GetOrCreateRegex(iRegexp, anchored, CreateRegex);
        }

        if (entry.Regex is null)
        {
            if (entry.IsTooLarge)
                throw new JsonPathEvaluationException(entry.Error!);

            return false;
        }

        try
        {
            var result = IsMatch(entry.Regex, entry.Alphabet, input);
            evaluation.Check();
            return result;
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new JsonPathEvaluationException($"Matching a regular expression took more than {RegexTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} second.", ex);
        }
    }

    private static bool IsMatch(Regex regex, IRegexpAlphabet? alphabet, string input)
    {
        // Only a supplementary character needs the alphabet of the pattern, and few strings have one
        if (alphabet is null || !input.AsSpan().ContainsAnyInRange((char)IRegexpTranslator.FirstSurrogate, (char)IRegexpTranslator.LastSurrogate))
            return regex.IsMatch(input);

        var buffer = ArrayPool<char>.Shared.Rent(input.Length);
        try
        {
            var length = alphabet.Encode(input, buffer);
            return regex.IsMatch(buffer.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    internal static FunctionCallExpression.RegexCacheEntry CreateRegex(string iRegexp, bool anchored)
    {
        try
        {
            var (pattern, alphabet) = IRegexpTranslator.Translate(iRegexp, anchored);
            return new FunctionCallExpression.RegexCacheEntry(new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, RegexTimeout), alphabet);
        }
        catch (FormatException ex)
        {
            return FunctionCallExpression.RegexCacheEntry.Invalid(ex.Message);
        }
        catch (ArgumentException ex)
        {
            // A backstop: the translation is meant to only ever emit patterns .NET accepts, and a bug in it must
            // still leave match()/search() with a Boolean result rather than throw out of Evaluate.
            return FunctionCallExpression.RegexCacheEntry.Invalid(ex.Message);
        }
        catch (Exception ex) when (ex is NotSupportedException or IndexOutOfRangeException)
        {
            // The pattern exceeds a limit of the translation, or of NonBacktracking. The latter rejects no construct the
            // translation emits, but it does cap how large an automaton it will build, and a quantifier such as
            // 'a{1000000}' goes past that cap. .NET merges the alternatives that are a single character class into one class,
            // whose size it does not check: thousands of '\P{Nd}' make it read the class out of its bounds.
            return FunctionCallExpression.RegexCacheEntry.TooLarge($"A regular expression of the query or of the document is too large to be evaluated. {ex.Message}");
        }
    }

    private static ResolvedValue<TValue> ResolveFunctionArgumentAsValue<TValue>(
        FunctionArgument arg,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator)
    {
        switch (arg.Kind)
        {
            case FunctionArgumentKind.Literal:
                return arg.IsScalar ? ResolvedValue<TValue>.FromScalar(arg.Scalar) : ResolvedValue<TValue>.FromNothing();

            case FunctionArgumentKind.FilterQuery:
            {
                var query = (FilterQuery)arg.Value!;
                if (GetSingularQuery(query, navigator) is { } singular)
                {
                    return TryEvaluateSingularQuery(singular, currentNode, root, navigator, out var node)
                        ? ResolvedValue<TValue>.FromNode(node)
                        : ResolvedValue<TValue>.FromNothing();
                }

                var nodes = EvaluateFilterQuery(query, currentNode, root, navigator, limit: 2);
                if (nodes.Count is 1)
                {
                    return ResolvedValue<TValue>.FromNode(nodes[0].Value);
                }

                return ResolvedValue<TValue>.FromNothing();
            }

            case FunctionArgumentKind.FunctionCall:
            {
                var func = (FunctionCallExpression)arg.Value!;
                return EvaluateFunction(func, currentNode, root, navigator);
            }

            default:
                return ResolvedValue<TValue>.FromNothing();
        }
    }

    private static NodeSink<TValue> ResolveFunctionArgumentAsNodes<TValue>(
        FunctionArgument arg,
        TValue? currentNode,
        TValue? root,
        EvaluationNavigator<TValue> navigator,
        int limit)
    {
        if (arg.Kind is FunctionArgumentKind.FilterQuery)
        {
            var query = (FilterQuery)arg.Value!;
            return EvaluateFilterQuery(query, currentNode, root, navigator, limit);
        }

        if (arg.Kind is FunctionArgumentKind.FunctionCall)
        {
            var func = (FunctionCallExpression)arg.Value!;
            return EvaluateFunctionAsNodes(func, currentNode, root, navigator, limit);
        }

        return new NodeSink<TValue>();
    }

    private static string? GetStringFromValue<TValue>(in ResolvedValue<TValue> value, EvaluationNavigator<TValue> navigator)
    {
        if (value.Kind is ResolvedValueKind.Scalar)
        {
            return value.Scalar.Kind is JsonPathNodeKind.String ? value.Scalar.StringValue : null;
        }

        return navigator.GetKind(value.Node) is JsonPathNodeKind.String && navigator.TryGetString(value.Node, out var result)
            ? result
            : null;
    }

    private static int CountProperties<TValue>(TValue? value, EvaluationNavigator<TValue> navigator)
    {
        if (navigator.TryGetPropertyCount(value, out var count))
            return count;

        foreach (var property in EnumerateProperties(navigator, value))
        {
            _ = property;
            count++;
        }

        return count;
    }

    private static long NormalizeIndex(long index, int length)
    {
        if (index >= 0)
        {
            return index;
        }

        return length + index;
    }

    private static long Normalize(long value, long length)
    {
        if (value >= 0)
        {
            return value;
        }

        return length + value;
    }

    private static int CountUnicodeScalarValues<TValue>(string s, EvaluationNavigator<TValue> navigator)
    {
        var count = 0;
        for (var i = 0; i < s.Length; i++)
        {
            navigator.Check();
            count++;
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
            }
        }

        return count;
    }

    /// <summary>The parts of a segment evaluation that do not change from one node to the next.</summary>
    private readonly struct SegmentContext<TValue>
    {
        public SegmentContext(TValue? root, EvaluationNavigator<TValue> navigator, JsonPathEvaluationMode mode, PathTable? paths, bool trackPaths, int limit)
        {
            Root = root;
            Navigator = navigator;
            Mode = mode;
            Paths = paths;
            TrackPaths = trackPaths;
            Limit = limit;
        }

        public TValue? Root { get; }

        public EvaluationNavigator<TValue> Navigator { get; }

        public JsonPathEvaluationMode Mode { get; }

        /// <summary>Gets the locations of the nodes, or <see langword="null"/> when nothing needs a path.</summary>
        public PathTable? Paths { get; }

        /// <summary>Gets whether the caller reads the paths of the resulting nodes.</summary>
        [MemberNotNullWhen(true, nameof(Paths))]
        public bool TrackPaths { get; }

        /// <summary>Gets the number of result nodes after which the evaluation stops.</summary>
        public int Limit { get; }
    }

    /// <summary>
    /// Reads the elements of an array in constant time each. When the navigator's indexer is slower than that, the
    /// elements are first copied to a pooled buffer, which the caller must return by disposing this instance. The elements
    /// of a <see cref="JsonElement"/> are not copied but enumerated, so they must be read in order.
    /// </summary>
    private struct ArrayElements<TValue> : IDisposable
    {
        private readonly EvaluationNavigator<TValue> _navigator;
        private readonly TValue? _array;
        private readonly TValue?[]? _buffer;
        private readonly bool _isEnumerated;
        private JsonElement.ArrayEnumerator _elements;
        private int _position;

        /// <param name="navigator">The navigator.</param>
        /// <param name="array">The array.</param>
        /// <param name="useDirectAccess">Whether to use the indexer even if it is slow, to read a few elements.</param>
        /// <param name="isReverse">Whether the elements are read from the last one.</param>
        public ArrayElements(EvaluationNavigator<TValue> navigator, TValue? array, bool useDirectAccess = false, bool isReverse = false)
        {
            _navigator = navigator;
            _array = array;
            Length = navigator.GetArrayLength(array);
            if (useDirectAccess || navigator.HasConstantTimeElementAccess || Length <= 1)
                return;

            if (typeof(TValue) == typeof(JsonElement) && !isReverse && navigator.ElementNavigator is not null)
            {
                _isEnumerated = true;
                _elements = ((JsonElement)(object)array!).EnumerateArray();
                _position = -1;
                return;
            }

            _buffer = CopyElements(navigator, array, Length);
        }

        public int Length { get; }

        public bool TryGet(int index, out TValue? value)
        {
            _navigator.Check();
            if (typeof(TValue) == typeof(JsonElement) && _isEnumerated)
            {
                value = GetEnumeratedElement(index);
                return true;
            }

            if (_buffer is not null)
            {
                value = _buffer[index];
                return true;
            }

            return _navigator.TryGetElement(_array, index, out value);
        }

        // The rare or longer steps are in their own methods, so that the JIT can inline the other ones
        private TValue GetEnumeratedElement(int index)
        {
            while (_position < index)
            {
                _elements.MoveNext();
                _position++;
            }

            return (TValue)(object)_elements.Current;
        }

        private static TValue?[] CopyElements(EvaluationNavigator<TValue> navigator, TValue? array, int length)
        {
            navigator.Check(length);
            var buffer = ArrayPool<TValue?>.Shared.Rent(length);
            try
            {
                navigator.CopyElements(array, buffer);
                return buffer;
            }
            catch
            {
                ArrayPool<TValue?>.Shared.Return(buffer, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<TValue>());
                throw;
            }
        }

        public readonly void Dispose()
        {
            if (_buffer is not null)
            {
                // Clear the buffer so the pool does not keep the values, and whatever they reference, alive.
                ArrayPool<TValue?>.Shared.Return(_buffer, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<TValue>());
            }
        }
    }

    /// <summary>Enumerates the properties of an object, by index when the navigator can, so that no enumerator is allocated.</summary>
    /// <param name="navigator">The navigator.</param>
    /// <param name="value">The object.</param>
    /// <param name="needsNames">Whether the caller reads the names. They can be empty otherwise, as decoding them takes most of the time.</param>
    private static PropertyEnumerator<TValue> EnumerateProperties<TValue>(EvaluationNavigator<TValue> navigator, TValue? value, bool needsNames = true) => new(navigator, value, needsNames);

    /// <summary>The properties of an object, read by index when the navigator can, or from <see cref="JsonPathNavigator{TValue}.GetProperties"/>.</summary>
    private struct PropertyEnumerator<TValue> : IDisposable
    {
        private readonly EvaluationNavigator<TValue> _navigator;
        private readonly TValue? _object;
        private readonly IEnumerator<JsonPathProperty<TValue>>? _enumerator;
        private readonly JsonElementNavigator? _elementNavigator;
        private readonly bool _needsNames;
        private JsonElement.ObjectEnumerator _elementProperties;
        private int _index;

        public PropertyEnumerator(EvaluationNavigator<TValue> navigator, TValue? value, bool needsNames)
        {
            _navigator = navigator;
            _object = value;
            _index = -1;
            _needsNames = needsNames;
            // The types are the same in this branch, so the casts do not box the values
            if (typeof(TValue) == typeof(JsonElement) && navigator.ElementNavigator is { } elementNavigator)
            {
                navigator.Check();
                _elementNavigator = elementNavigator;
                _elementProperties = ((JsonElement)(object)value!).EnumerateObject();
            }
            else if (!navigator.HasIndexedProperties(value))
            {
                _enumerator = navigator.GetProperties(value).GetEnumerator();
            }
        }

        public JsonPathProperty<TValue> Current { get; private set; }

        public readonly PropertyEnumerator<TValue> GetEnumerator() => this;

        // The JIT does not inline it otherwise, because of the branch that it then removes for the other types
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            if (typeof(TValue) == typeof(JsonElement) && _elementNavigator is not null)
                return MoveNextElementProperty(_elementNavigator);

            if (_enumerator is not null)
            {
                if (!_enumerator.MoveNext())
                    return false;

                Current = _enumerator.Current;
                return true;
            }

            if (!_navigator.TryGetPropertyAt(_object, _index + 1, out var property))
                return false;

            _index++;
            Current = property;
            return true;
        }

        private bool MoveNextElementProperty(JsonElementNavigator elementNavigator)
        {
            if (!_elementProperties.MoveNext())
                return false;

            _navigator.Check();
            var member = _elementProperties.Current;
            Current = new JsonPathProperty<TValue>(_needsNames ? elementNavigator.GetName(member) : "", (TValue)(object)member.Value);
            return true;
        }

        public readonly void Dispose() => _enumerator?.Dispose();
    }

    /// <summary>
    /// The properties that a descendant segment still has to visit, of the current object and of the objects around it, in a
    /// pooled buffer that the caller must return by disposing this instance.
    /// </summary>
    private sealed class DescendantBuffer<TValue>(int nameCount) : IDisposable
    {
        private const int InitialCapacity = 16;

        private (JsonPathProperty<TValue> Property, JsonPathNodeKind Kind)[] _items = ArrayPool<(JsonPathProperty<TValue>, JsonPathNodeKind)>.Shared.Rent(InitialCapacity);

        /// <summary>
        /// Gets the index in this buffer of the property that each name of <see cref="Segment.DescendantNames"/> selects. It
        /// is no longer needed when the descendants of an object are visited, so it serves every object of the walk.
        /// </summary>
        public int[] Matches { get; } = new int[nameCount];

        public int Count { get; private set; }

        public (JsonPathProperty<TValue> Property, JsonPathNodeKind Kind) this[int index] => _items[index];

        public void Add(JsonPathProperty<TValue> property, JsonPathNodeKind kind)
        {
            if (Count == _items.Length)
            {
                Grow();
            }

            _items[Count] = (property, kind);
            Count++;
        }

        /// <summary>Removes the last properties.</summary>
        public void Truncate(int count)
        {
            // Clear the items so the pool does not keep the names and the values alive
            _items.AsSpan(count, Count - count).Clear();
            Count = count;
        }

        public void Dispose()
        {
            Truncate(0);
            ArrayPool<(JsonPathProperty<TValue>, JsonPathNodeKind)>.Shared.Return(_items);
            _items = [];
        }

        private void Grow()
        {
            var items = _items;
            var larger = ArrayPool<(JsonPathProperty<TValue>, JsonPathNodeKind)>.Shared.Rent(items.Length * 2);
            items.AsSpan().CopyTo(larger);
            _items = larger;
            ArrayPool<(JsonPathProperty<TValue>, JsonPathNodeKind)>.Shared.Return(items, clearArray: true);
        }
    }

    /// <summary>The nodes a segment selects, and their locations in the <see cref="PathTable"/> of the evaluation.</summary>
    private sealed class NodeSink<TValue>
    {
        private readonly EvaluationNavigator<TValue>? _evaluation;
        private readonly int? _maximum;
        private readonly bool _final;
        private readonly bool _usePool;
        private readonly int _retention;
        private readonly Action<TValue?, int>? _onNode;
        private readonly Func<bool>? _completed;
        private SelectedNode<TValue>[] _nodes = [];
        private int _retainedCount;

        /// <summary>Whether the sink only keeps the nodes, without a limit.</summary>
        private readonly bool _keepsEveryNode;

        public NodeSink()
        {
            _retention = int.MaxValue;
        }

        /// <param name="evaluation">The evaluation.</param>
        /// <param name="final">Whether the nodes are the results of the query.</param>
        /// <param name="retention">The number of nodes to keep.</param>
        /// <param name="onNode">Called with each node and its location.</param>
        /// <param name="completed">Gets whether the caller needs no other node.</param>
        /// <param name="usePool">Whether the caller calls <see cref="ReturnBuffer"/> or <see cref="ToNodeList"/>.</param>
        public NodeSink(EvaluationNavigator<TValue> evaluation, bool final = false, int retention = int.MaxValue,
            Action<TValue?, int>? onNode = null, Func<bool>? completed = null, bool usePool = false)
        {
            _evaluation = evaluation;
            _maximum = final ? evaluation.MaximumResults : evaluation.MaximumIntermediateResults;
            _final = final;
            _retention = retention;
            _onNode = onNode;
            _completed = completed;
            _usePool = usePool;
            _keepsEveryNode = _maximum is null && retention is int.MaxValue && onNode is null;
        }

        public int Count { get; private set; }

        public bool HasDemand => _completed is not null;

        public IEnumerable<TValue?> Values => _nodes.Take(_retainedCount).Select(node => node.Value);

        public SelectedNode<TValue> this[int index] => _nodes[index];

        public bool IsComplete(int limit) => Count >= limit || (_completed?.Invoke() ?? false);

        public void Add(TValue? node, int location)
        {
            _evaluation?.Check();
            if (_keepsEveryNode && _retainedCount < _nodes.Length)
            {
                _nodes[_retainedCount] = new(node, location);
                _retainedCount++;
                Count++;
                return;
            }

            AddCore(node, location);
        }

        private void AddCore(TValue? node, int location)
        {
            if (_maximum is { } maximum && Count >= maximum)
                throw new JsonPathEvaluationException(_final ? "The maximum result count was exceeded." : "The maximum intermediate result count was exceeded.");

            if (Count == int.MaxValue)
                throw new JsonPathEvaluationException("The result count exceeds the supported range.");

            Count++;
            var index = _retainedCount;
            if (index < _retention)
            {
                if (index == _nodes.Length)
                {
                    PooledArray.Grow(ref _nodes, index, _usePool);
                }

                _nodes[index] = new(node, location);
                _retainedCount = index + 1;
            }

            _onNode?.Invoke(node, location);
        }

        /// <summary>Ends the use of the nodes.</summary>
        public void ReturnBuffer()
        {
            PooledArray.Return(_nodes);
            _nodes = [];
        }

        /// <summary>Gets the nodes, and ends the use of this instance and the changes of the table.</summary>
        public NodeList<TValue> ToNodeList(PathTable paths)
        {
            paths.Complete(_nodes.AsSpan(0, _retainedCount));
            PooledArray.Trim(ref _nodes, _retainedCount);
            return new NodeList<TValue>(_nodes, _retainedCount, paths);
        }
    }
}
