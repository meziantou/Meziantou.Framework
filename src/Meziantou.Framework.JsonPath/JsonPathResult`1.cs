using System.Collections;
using Meziantou.Framework.Json.Internals;

namespace Meziantou.Framework.Json;

/// <summary>
/// Represents the result of evaluating a JSONPath expression against a custom object model.
/// Contains the ordered list of matched nodes.
/// </summary>
/// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
public sealed class JsonPathResult<TValue> : IReadOnlyList<JsonPathMatch<TValue>>
{
    internal static readonly JsonPathResult<TValue> Empty = new([]);

    // The matches are in one of the two
    private readonly List<JsonPathMatch<TValue>>? _matches;
    private readonly NodeList<TValue>? _nodes;

    internal JsonPathResult(List<JsonPathMatch<TValue>> matches)
    {
        _matches = matches;
    }

    internal JsonPathResult(NodeList<TValue> nodes)
    {
        _nodes = nodes;
    }

    /// <inheritdoc />
    public int Count => _nodes is not null ? _nodes.Count : _matches!.Count;

    /// <inheritdoc />
    public JsonPathMatch<TValue> this[int index]
    {
        get
        {
            if (_nodes is null)
                return _matches![index];

            var node = _nodes[index];
            return new JsonPathMatch<TValue>(node.Value, _nodes.Paths, node.Location);
        }
    }

    /// <inheritdoc />
    public IEnumerator<JsonPathMatch<TValue>> GetEnumerator() => _nodes is not null ? new Enumerator(_nodes) : _matches!.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private sealed class Enumerator(NodeList<TValue> nodes) : IEnumerator<JsonPathMatch<TValue>>
    {
        private int _index = -1;

        // The default value before the first match and after the last one, as for the enumerator of a list
        public JsonPathMatch<TValue> Current
        {
            get
            {
                if (!nodes.Contains(_index))
                    return default;

                var node = nodes[_index];
                return new JsonPathMatch<TValue>(node.Value, nodes.Paths, node.Location);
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
