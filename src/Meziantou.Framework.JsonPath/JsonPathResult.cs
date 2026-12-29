using System.Collections;
using System.Text.Json.Nodes;
using Meziantou.Framework.Json.Internals;

namespace Meziantou.Framework.Json;

/// <summary>
/// Represents the result of evaluating a JSONPath expression against a JSON value.
/// Contains the ordered list of matched nodes.
/// </summary>
public sealed class JsonPathResult : IReadOnlyList<JsonPathMatch>
{
    internal static readonly JsonPathResult Empty = new([]);

    // The matches are in one of the two
    private readonly List<JsonPathMatch>? _matches;
    private readonly NodeList<JsonNode>? _nodes;

    internal JsonPathResult(List<JsonPathMatch> matches)
    {
        _matches = matches;
    }

    internal JsonPathResult(NodeList<JsonNode> nodes)
    {
        _nodes = nodes;
    }

    /// <inheritdoc />
    public int Count => _nodes is not null ? _nodes.Count : _matches!.Count;

    /// <inheritdoc />
    public JsonPathMatch this[int index]
    {
        get
        {
            if (_nodes is null)
                return _matches![index];

            var node = _nodes[index];
            return new JsonPathMatch(node.Value, _nodes.Paths, node.Location);
        }
    }

    /// <inheritdoc />
    public IEnumerator<JsonPathMatch> GetEnumerator() => _nodes is not null ? new Enumerator(_nodes) : _matches!.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Returns the values of all matched nodes as a <see cref="JsonArray"/>.
    /// </summary>
    public JsonArray ToJsonArray()
    {
        var array = new JsonArray();
        foreach (var match in this)
        {
            array.Add(match.Value?.DeepClone());
        }

        return array;
    }

    private sealed class Enumerator(NodeList<JsonNode> nodes) : IEnumerator<JsonPathMatch>
    {
        private int _index = -1;

        // The default value before the first match and after the last one, as for the enumerator of a list
        public JsonPathMatch Current
        {
            get
            {
                if (!nodes.Contains(_index))
                    return default;

                var node = nodes[_index];
                return new JsonPathMatch(node.Value, nodes.Paths, node.Location);
            }
        }

        object IEnumerator.Current
        {
            get
            {
                if (!nodes.Contains(_index))
                    throw new InvalidOperationException("The enumeration has not started or has already finished.");

                return Current;
            }
        }

        public bool MoveNext()
        {
            if (_index < nodes.Count)
            {
                _index++;
            }

            return _index < nodes.Count;
        }

        public void Reset() => _index = -1;

        public void Dispose()
        {
        }
    }
}
