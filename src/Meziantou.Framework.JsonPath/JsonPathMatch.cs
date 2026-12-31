using System.Text.Json.Nodes;
using Meziantou.Framework.Json.Internals;

namespace Meziantou.Framework.Json;

/// <summary>Represents a single node matched by a JSONPath evaluation.</summary>
public readonly struct JsonPathMatch
{
    // A PathNode, or the NodeLocations that holds the location. It is null for the root.
    private readonly object? _path;
    private readonly int _location;

    internal JsonPathMatch(JsonNode? value, PathNode? path)
    {
        Value = value;
        _path = path;
    }

    internal JsonPathMatch(JsonNode? value, NodeLocations paths, int location)
    {
        Value = value;
        _path = paths;
        _location = location;
    }

    /// <summary>
    /// Gets the JSON value of the matched node. May be <see langword="null"/> when the matched value is JSON <c language="json">null</c>.
    /// </summary>
    public JsonNode? Value { get; }

    /// <summary>
    /// Gets the normalized path of the matched node (e.g. <c>$['store']['book'][0]</c>).
    /// </summary>
    /// <remarks>The path is rendered on first access and cached, so evaluations that never read it do not pay for it.</remarks>
    public string Path => _path is NodeLocations paths ? paths.GetNormalizedPath(_location) : PathNode.GetNormalizedPath((PathNode?)_path);

    internal PathNode? PathNode => _path is NodeLocations paths ? paths.GetNode(_location) : (PathNode?)_path;
}
