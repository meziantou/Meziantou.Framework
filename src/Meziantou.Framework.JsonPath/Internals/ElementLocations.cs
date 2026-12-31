using System.Runtime.InteropServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>
/// The locations of the nodes selected by a query that <see cref="JsonNodeArrayEvaluator"/> evaluates. They only differ by the
/// index of an element, which is the location. The other steps are the ones of the query, so nothing is stored per node.
/// </summary>
/// <param name="segments">
/// The segments of the query. Each one has a single selector: names and indexes that are not negative, then a wildcard or a
/// slice, then names.
/// </param>
/// <param name="elementSegment">The index of the segment that selects the elements.</param>
/// <param name="length">The length of the array.</param>
internal sealed class ElementLocations(Segment[] segments, int elementSegment, int length) : NodeLocations(normalizedPathChunkLength: 32)
{
    private PathNode? _array;

    protected override int MaxLocationCount => length;

    public override string BuildNormalizedPath(int location) => NormalizedPathBuilder.Build(new QueryStep(segments, elementSegment, location));

    public override PathNode GetNode(int location)
    {
        if (_array is null && elementSegment > 0)
        {
            PathNode? array = null;
            for (var i = 0; i < elementSegment; i++)
            {
                array = segments[i].Selectors[0] is NameSelector name ? PathNode.FromName(array, name.Name) : PathNode.FromIndex(array, ((IndexSelector)segments[i].Selectors[0]).Index);
            }

            _array = array;
        }

        var node = PathNode.FromIndex(_array, location);
        for (var i = elementSegment + 1; i < segments.Length; i++)
        {
            node = PathNode.FromName(node, ((NameSelector)segments[i].Selectors[0]).Name);
        }

        return node;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct QueryStep(Segment[] segments, int elementSegment, int elementIndex) : IPathStep<QueryStep>
    {
        private int _segment = segments.Length - 1;

        public readonly string? Name => (segments[_segment].Selectors[0] as NameSelector)?.Name;

        public readonly long Index => _segment == elementSegment ? elementIndex : ((IndexSelector)segments[_segment].Selectors[0]).Index;

        public bool TryMoveToParent()
        {
            _segment--;
            return _segment >= 0;
        }
    }
}
