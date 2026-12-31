using System.Buffers;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.Json.Internals;

/// <summary>
/// Evaluates the queries that read the elements of one array, such as <c>$.store.books[*].id</c> or <c>$[10:20]</c>, in lax
/// mode and without a limit. <see cref="JsonPathEvaluator"/> gives the same result for any query, but it calls the navigator
/// for each step, and stores the nodes of each segment and their locations.
/// </summary>
internal static class JsonNodeArrayEvaluator
{
    /// <summary>Evaluates a query.</summary>
    /// <returns>The nodes, or <see langword="null"/> when this class does not support the query or the document. Nothing is changed in this case.</returns>
    public static NodeList<JsonNode>? TryEvaluate(Segment[] segments, JsonNode? root)
    {
        var elementSegment = FindElementSegment(segments);
        if (elementSegment < 0)
            return null;

        var node = root;
        for (var i = 0; i < elementSegment; i++)
        {
            // A JsonValue can wrap an object or an array
            if (node is JsonValue)
                return null;

            if (segments[i].Selectors[0] is NameSelector name)
            {
                if (node is not JsonObject obj || !JsonNodeNavigator.TryGetMember(obj, name.Name, out node))
                    return CreateEmptyList();
            }
            else
            {
                var index = ((IndexSelector)segments[i].Selectors[0]).Index;
                if (node is not JsonArray parent || index >= parent.Count)
                    return CreateEmptyList();

                node = parent[(int)index];
            }
        }

        if (node is not JsonArray array)
            return null;

        var length = array.Count;
        long start = 0;
        long step = 1;
        var count = length;
        if (segments[elementSegment].Selectors[0] is SliceSelector slice)
        {
            (start, step, count) = JsonPathEvaluator.GetSliceElements(slice, length);
        }

        if (count is 0)
            return CreateEmptyList();

        var locations = new ElementLocations(segments, elementSegment, length);
        if (elementSegment == segments.Length - 1)
        {
            // Every element is a match
            var elements = new SelectedNode<JsonNode>[count];
            for (var i = 0; i < elements.Length; i++)
            {
                var index = (int)(start + (i * step));
                elements[i] = new(array[index], index);
            }

            return new NodeList<JsonNode>(elements, count, locations);
        }

        var nodes = PooledArray.Create<SelectedNode<JsonNode>>(count);
        var matchCount = SelectMembers(array, start, step, count, GetName(segments[elementSegment + 1]), nodes);
        for (var i = elementSegment + 2; i < segments.Length; i++)
        {
            matchCount = SelectMembers(nodes.AsSpan(0, matchCount), GetName(segments[i]));
        }

        PooledArray.Trim(ref nodes, matchCount);
        return new NodeList<JsonNode>(nodes, matchCount, locations);
    }

    /// <summary>Finds the segment that selects the elements of the array.</summary>
    /// <returns>The index of the segment, or -1 when the query is not supported.</returns>
    private static int FindElementSegment(Segment[] segments)
    {
        var result = -1;
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i] is not { Kind: SegmentKind.Child, Selectors: [var selector] })
                return -1;

            switch (selector)
            {
                case NameSelector:
                // The path has the index from the start of the array, which depends on the document for a negative index
                case IndexSelector { Index: >= 0 } when result < 0:
                    break;
                case WildcardSelector or SliceSelector when result < 0:
                    result = i;
                    break;
                default:
                    return -1;
            }
        }

        return result;
    }

    private static string GetName(Segment segment) => ((NameSelector)segment.Selectors[0]).Name;

    private static NodeList<JsonNode> CreateEmptyList() => new([], count: 0, new PathTable(usePool: false));

    /// <summary>Selects a member of the elements of an array.</summary>
    /// <returns>The number of nodes.</returns>
    private static int SelectMembers(JsonArray array, long start, long step, int count, string name, SelectedNode<JsonNode>[] result)
    {
        var resultCount = 0;
        for (var i = 0; i < count; i++)
        {
            var index = (int)(start + (i * step));
            if (TryGetMember(array[index], name, out var member))
            {
                result[resultCount++] = new(member, index);
            }
        }

        return resultCount;
    }

    /// <summary>Replaces nodes by one of their members, and removes the nodes that do not have it.</summary>
    /// <remarks>
    /// Each name is applied to every node before the next name, as for any query. The order matters when several objects
    /// cannot be read, as the error is the one of the first object.
    /// </remarks>
    /// <returns>The number of nodes that remain.</returns>
    private static int SelectMembers(Span<SelectedNode<JsonNode>> nodes, string name)
    {
        var resultCount = 0;
        foreach (var node in nodes)
        {
            if (TryGetMember(node.Value, name, out var member))
            {
                nodes[resultCount++] = new(member, node.Location);
            }
        }

        return resultCount;
    }

    private static bool TryGetMember(JsonNode? node, string name, out JsonNode? member)
    {
        if (node is JsonObject obj)
            return JsonNodeNavigator.TryGetMember(obj, name, out member);

        if (node is JsonValue)
        {
            // It can wrap an object. The navigator does not need to cache its members, as each value is read once.
            var navigator = JsonNodeNavigator.Instance;
            if (navigator.GetKind(node) is JsonPathNodeKind.Object)
                return navigator.TryGetPropertyValue(node, name, out member);
        }

        member = null;
        return false;
    }
}
