using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>
/// The locations of the nodes one evaluation selects. A location is the index of its last step, which refers to the
/// step before it, so that locations share their prefix. Unlike a <see cref="PathNode"/>, a step is not an object: an
/// evaluation creates one for each node of each segment, and most callers never read them.
/// </summary>
/// <remarks>
/// The evaluation adds the steps, then calls <see cref="Complete"/>. The table does not change after that, except for the
/// cache of the normalized paths, so the matches can be read from several threads.
/// </remarks>
/// <param name="usePool">
/// Whether the table can hold many locations. The large buffers then come from the pool, and the caller must call <see cref="Complete"/>.
/// </param>
internal sealed class PathTable(bool usePool)
{
    /// <summary>The location of the root, which has no step.</summary>
    public const int Root = -1;

    /// <summary>The number of recent names compared with a new one. A segment often repeats the same few names.</summary>
    private const int MaxNameLookups = 4;

    private const int NormalizedPathChunkLength = 256;

    // A step is added after the steps before it, so the parent of a step always has a smaller index
    private Step[] _steps = [];
    private string[] _names = [];
    private int _stepCount;
    private int _nameCount;
    private string?[]?[]? _normalizedPaths;
    private PathNode[]? _nodes;

    /// <summary>Adds the location of a member.</summary>
    /// <param name="parent">The location of the object.</param>
    /// <param name="name">The name of the member.</param>
    public int AddName(int parent, string name)
    {
        // Comparing the references is enough: finding an equal name only saves an entry
        var names = _names;
        if (_nameCount > 0 && ReferenceEquals(names[_nameCount - 1], name))
            return AddStep(new Step(parent, ~(_nameCount - 1)));

        var index = _nameCount - 2;
        var last = Math.Max(0, _nameCount - MaxNameLookups);
        while (index >= last && !ReferenceEquals(names[index], name))
        {
            index--;
        }

        if (index < last)
        {
            index = _nameCount;
            if (index == names.Length)
            {
                PooledArray.Grow(ref _names, index, usePool);
            }

            _names[index] = name;
            _nameCount++;
        }

        return AddStep(new Step(parent, ~index));
    }

    /// <summary>Adds the location of an element.</summary>
    /// <param name="parent">The location of the array.</param>
    /// <param name="index">The index of the element, from the start of the array.</param>
    public int AddIndex(int parent, int index) => AddStep(new Step(parent, index));

    private int AddStep(Step step)
    {
        var index = _stepCount;
        if (index == _steps.Length)
        {
            PooledArray.Grow(ref _steps, index, usePool);
        }

        _steps[index] = step;
        _stepCount = index + 1;
        return index;
    }

    /// <summary>Gets the current state, to remove the locations added after it with <see cref="Reset"/>.</summary>
    public Mark GetMark() => new(_stepCount, _nameCount);

    /// <summary>Removes the locations added since a mark, when no node uses them.</summary>
    public void Reset(Mark mark)
    {
        _stepCount = mark.StepCount;
        _nameCount = mark.NameCount;
    }

    /// <summary>Ends the evaluation: returns the pooled buffers, and drops the steps that no match uses when there are many of them.</summary>
    /// <param name="matches">The matches. Their locations are updated when the steps change.</param>
    public void Complete<TValue>(Span<SelectedNode<TValue>> matches)
    {
        // The matches keep the table alive. A query such as $[*].name, on elements that rarely have the member, would
        // otherwise keep a step for every element.
        if (_stepCount > PooledArray.MaxUnpooledLength && _stepCount / 4 > matches.Length)
        {
            RemoveUnusedSteps(matches);
        }

        PooledArray.Trim(ref _steps, _stepCount);
        PooledArray.Trim(ref _names, _nameCount);
    }

    private void RemoveUnusedSteps<TValue>(Span<SelectedNode<TValue>> matches)
    {
        var newIndexes = ArrayPool<int>.Shared.Rent(_stepCount);
        newIndexes.AsSpan(0, _stepCount).Clear();
        foreach (var match in matches)
        {
            // The steps before a used step are already marked
            for (var step = match.Location; step != Root && newIndexes[step] is 0; step = _steps[step].Parent)
            {
                newIndexes[step] = 1;
            }
        }

        var names = _names;
        _names = [];
        _nameCount = 0;
        var count = _stepCount;
        _stepCount = 0;
        for (var i = 0; i < count; i++)
        {
            if (newIndexes[i] is 0)
                continue;

            // A step moves to a smaller index, so this overwrites no step that is still to be read
            var step = _steps[i];
            var parent = step.Parent is Root ? Root : newIndexes[step.Parent];
            newIndexes[i] = step.IsName ? AddName(parent, names[step.NameIndex]) : AddIndex(parent, step.Index);
        }

        foreach (ref var match in matches)
        {
            if (match.Location != Root)
            {
                match.Location = newIndexes[match.Location];
            }
        }

        ArrayPool<int>.Shared.Return(newIndexes);
        PooledArray.Return(names);
    }

    /// <summary>Gets the normalized path of a location, building it on first access.</summary>
    /// <remarks>A benign race can render the same path twice; both are equal, so no lock is needed.</remarks>
    public string GetNormalizedPath(int location)
    {
        if (location is Root)
            return "$";

        // The cache is split, so that reading the path of a single match does not allocate one entry per match
        var chunks = _normalizedPaths ??= new string?[]?[(_steps.Length / NormalizedPathChunkLength) + 1];
        var chunk = chunks[location / NormalizedPathChunkLength] ??= new string?[NormalizedPathChunkLength];
        return chunk[location % NormalizedPathChunkLength] ??= BuildNormalizedPath(location);
    }

    /// <summary>Builds the normalized path of a location. It can be used during the evaluation, for an error message.</summary>
    public string BuildNormalizedPath(int location) => location is Root ? "$" : NormalizedPathBuilder.Build(new TableStep(this, location));

    /// <summary>Creates the steps of a single location. Use <see cref="GetNode"/> to share the steps of several locations.</summary>
    public PathNode? CreateNode(int location)
    {
        var length = 0;
        for (var step = location; step != Root; step = _steps[step].Parent)
        {
            length++;
        }

        var steps = length <= 64 ? stackalloc int[length] : new int[length];
        for (var step = location; step != Root; step = _steps[step].Parent)
        {
            steps[--length] = step;
        }

        PathNode? node = null;
        foreach (var step in steps)
        {
            node = CreateNode(node, _steps[step]);
        }

        return node;
    }

    /// <summary>Gets the last step of a location. Two locations with the same prefix share the instances of the prefix.</summary>
    /// <remarks>It creates the nodes of the whole table on first use, for the callers that need every location.</remarks>
    public PathNode? GetNode(int location)
    {
        if (location is Root)
            return null;

        if (_nodes is null)
        {
            var nodes = new PathNode[_stepCount];
            for (var i = 0; i < nodes.Length; i++)
            {
                var step = _steps[i];
                nodes[i] = CreateNode(step.Parent is Root ? null : nodes[step.Parent], step);
            }

            _nodes = nodes;
        }

        return _nodes[location];
    }

    private PathNode CreateNode(PathNode? parent, Step step)
    {
        return step.IsName ? PathNode.FromName(parent, _names[step.NameIndex]) : PathNode.FromIndex(parent, step.Index);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct TableStep(PathTable table, int location) : IPathStep<TableStep>
    {
        private int _location = location;

        public readonly string? Name => table._steps[_location] is { IsName: true } step ? table._names[step.NameIndex] : null;

        public readonly long Index => table._steps[_location].Index;

        public bool TryMoveToParent()
        {
            _location = table._steps[_location].Parent;
            return _location != Root;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Mark(int StepCount, int NameCount);

    /// <param name="parent">The previous step.</param>
    /// <param name="value">The index of an element, or the complement of the index of a name in the table.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Step(int parent, int value)
    {
        public int Parent { get; } = parent;

        public bool IsName => value < 0;

        public int NameIndex => ~value;

        public int Index => value;
    }
}
