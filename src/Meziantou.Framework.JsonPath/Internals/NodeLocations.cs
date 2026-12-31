namespace Meziantou.Framework.Json.Internals;

/// <summary>The locations of the nodes that one evaluation selects. Each location is a number, whose meaning depends on the derived type.</summary>
/// <param name="normalizedPathChunkLength">
/// The number of consecutive locations that share an array in the cache of the normalized paths. A large one wastes memory when
/// the locations of the matches are far apart.
/// </param>
internal abstract class NodeLocations(int normalizedPathChunkLength)
{
    private string?[]?[]? _normalizedPaths;

    /// <summary>Gets a number greater than every location.</summary>
    protected abstract int MaxLocationCount { get; }

    /// <summary>Gets the normalized path of a location, building it on first access.</summary>
    /// <remarks>A benign race can render the same path twice; both are equal, so no lock is needed.</remarks>
    public string GetNormalizedPath(int location)
    {
        if (location is PathTable.Root)
            return "$";

        // The cache is split, so that reading the path of a single match does not allocate one entry per match
        var chunks = _normalizedPaths ??= new string?[]?[(MaxLocationCount / normalizedPathChunkLength) + 1];
        var chunk = chunks[location / normalizedPathChunkLength] ??= new string?[normalizedPathChunkLength];
        return chunk[location % normalizedPathChunkLength] ??= BuildNormalizedPath(location);
    }

    /// <summary>Builds the normalized path of a location.</summary>
    public abstract string BuildNormalizedPath(int location);

    /// <summary>Gets the last step of a location. Two locations share the instances of the steps before the first one that differs.</summary>
    public abstract PathNode? GetNode(int location);
}
