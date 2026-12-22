using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.Json.Internals;

/// <summary>Changes the values of a <see cref="JsonNode"/> tree that a query selects.</summary>
/// <remarks>
/// The query is evaluated first and every location it selects is found before the tree changes, so a change never
/// affects which values the other changes apply to. Locations are found from the root by their normalized paths rather
/// than from the matched nodes, so that a value read out of a <see cref="JsonValue"/>, which is a detached copy, is
/// reported instead of being changed silently.
/// </remarks>
internal static class JsonNodeModifier
{
    private const long MaxMovesPerItem = 4;

    public static int Set(JsonPathExpression expression, JsonNode? root, JsonNode? value, JsonPathEvaluationOptions? options = null)
    {
        var segments = expression.Segments;
        if (segments.Length is 0)
            throw RootCannotChange();

        var copies = new ValueCopies(value);
        if (IsSingularPath(segments))
            return SetSingularPath(segments, root, copies, options);

        var locations = new Locations(root);

        // A query ending with a name sets that member on every object the rest of the query selects, whether it exists or not
        if (segments[^1] is { Kind: SegmentKind.Child, Selectors: [NameSelector nameSelector] })
        {
            var parents = new List<JsonObject>();
            var seen = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
            var matchCount = 0;
            foreach (var match in Evaluate(segments[..^1], root, options, isPrefix: true))
            {
                if (AsContainer(locations.Find(match.PathNode)) is not JsonObject obj)
                    continue;

                // Counts the duplicates, as the evaluation of a query does
                EnsureWithinLimit(options?.MaximumResults, matchCount, "The maximum result count was exceeded.");
                matchCount++;
                if (seen.Add(obj))
                {
                    EnsureNoCaseConflict(obj, nameSelector.Name);
                    parents.Add(obj);
                }
            }

            foreach (var parent in parents)
            {
                parent[nameSelector.Name] = copies.Next();
            }

            return parents.Count;
        }

        var targets = FindChildren(Evaluate(segments, root, options), locations);
        foreach (var target in targets)
        {
            switch (target.Parent)
            {
                case JsonObject obj:
                    obj[target.Step.Name!] = copies.Next();
                    break;
                case JsonArray array:
                    array[(int)target.Step.Index] = copies.Next();
                    break;
            }
        }

        return targets.Count;
    }

    public static int Add(JsonPathExpression expression, JsonNode? root, JsonNode? value, JsonPathEvaluationOptions? options = null)
    {
        var copies = new ValueCopies(value);
        var locations = new Locations(root);
        var arrays = new List<JsonArray>();
        var seen = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
        foreach (var match in Evaluate(expression.Segments, root, options))
        {
            if (AsContainer(locations.Find(match.PathNode)) is JsonArray array && seen.Add(array))
            {
                arrays.Add(array);
            }
        }

        foreach (var array in arrays)
        {
            array.Add(copies.Next());
        }

        return arrays.Count;
    }

    public static int Remove(JsonPathExpression expression, JsonNode? root, JsonPathEvaluationOptions? options = null)
    {
        if (expression.Segments.Length is 0)
            throw RootCannotChange();

        var targets = FindChildren(Evaluate(expression.Segments, root, options), new Locations(root));
        var indexes = new Dictionary<JsonNode, List<int>>(ReferenceEqualityComparer.Instance);
        foreach (var target in targets)
        {
            if (!indexes.TryGetValue(target.Parent, out var parentIndexes))
            {
                parentIndexes = [];
                indexes.Add(target.Parent, parentIndexes);
            }

            parentIndexes.Add(target.Parent is JsonObject obj ? obj.IndexOf(target.Step.Name!) : (int)target.Step.Index);
        }

        foreach (var (parent, parentIndexes) in indexes)
        {
            parentIndexes.Sort();
            switch (parent)
            {
                case JsonObject obj:
                    RemoveMembers(obj, parentIndexes);
                    break;
                case JsonArray array:
                    RemoveElements(array, parentIndexes);
                    break;
            }
        }

        return targets.Count;
    }

    /// <summary>Removes the members at the given indexes, which are in increasing order.</summary>
    private static void RemoveMembers(JsonObject obj, List<int> indexes)
    {
        // Removing a member moves the ones that follow it. When many would move, it is faster to add the other members again.
        if (CountMoves(obj.Count, indexes) > obj.Count * MaxMovesPerItem)
        {
            var members = new List<KeyValuePair<string, JsonNode?>>(obj.Count - indexes.Count);
            var next = 0;
            for (var i = 0; i < obj.Count; i++)
            {
                if (next < indexes.Count && indexes[next] == i)
                {
                    next++;
                }
                else
                {
                    members.Add(obj.GetAt(i));
                }
            }

            obj.Clear();
            foreach (var (name, value) in members)
            {
                obj.Add(name, value);
            }

            return;
        }

        for (var i = indexes.Count - 1; i >= 0; i--)
        {
            obj.RemoveAt(indexes[i]);
        }
    }

    /// <summary>Removes the elements at the given indexes, which are in increasing order.</summary>
    private static void RemoveElements(JsonArray array, List<int> indexes)
    {
        if (CountMoves(array.Count, indexes) > array.Count * MaxMovesPerItem)
        {
            // Calls the predicate once per element, in order
            var index = -1;
            var next = 0;
            array.RemoveAll(_ =>
            {
                index++;
                if (next == indexes.Count || indexes[next] != index)
                    return false;

                next++;
                return true;
            });

            return;
        }

        for (var i = indexes.Count - 1; i >= 0; i--)
        {
            array.RemoveAt(indexes[i]);
        }
    }

    /// <summary>Counts the items that move when the ones at the given indexes are removed one at a time, from the last one.</summary>
    private static long CountMoves(int count, List<int> indexes)
    {
        long moves = 0;
        for (var i = 0; i < indexes.Count; i++)
        {
            moves += count - indexes[i] - (indexes.Count - i);
        }

        return moves;
    }

    private static JsonPathResult Evaluate(Segment[] segments, JsonNode? root, JsonPathEvaluationOptions? options, bool isPrefix = false)
    {
        return JsonPathEvaluator.Evaluate(new JsonPathExpression(segments), root, JsonPathEvaluationMode.Lax, options, isPrefix);
    }

    /// <summary>Checks that one more value can be selected.</summary>
    private static void EnsureWithinLimit(int? maximum, int count, string message)
    {
        if (count >= maximum)
            throw new JsonPathEvaluationException(message);
    }

    /// <summary>Finds the container and the step of every match, each one once.</summary>
    private static List<ChildLocation> FindChildren(JsonPathResult matches, Locations locations)
    {
        var targets = new List<ChildLocation>();
        var seen = new HashSet<ChildLocation>();
        foreach (var match in matches)
        {
            var step = match.PathNode ?? throw RootCannotChange();
            var parent = AsContainer(locations.Find(step.Parent))!;
            var target = new ChildLocation(parent, step);
            if (seen.Add(target))
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    private static bool IsSingularPath(Segment[] segments)
    {
        foreach (var segment in segments)
        {
            if (segment is not { Kind: SegmentKind.Child, Selectors: [NameSelector or IndexSelector] })
                return false;
        }

        return true;
    }

    /// <summary>
    /// Sets the value at a path made of names and indexes, such as <c>$.a.b[0].c</c>. When a member is missing and the rest
    /// of the path is made of names only, the missing objects are created. Nothing changes when an index is out of range
    /// or a value on the path is not a container.
    /// </summary>
    private static int SetSingularPath(Segment[] segments, JsonNode? root, ValueCopies copies, JsonPathEvaluationOptions? options)
    {
        var evaluation = new EvaluationNavigator<JsonNode>(JsonNodeNavigator.Instance, options);
        // Nothing changes before every segment is counted
        evaluation.Check(segments.Length);
        var current = root;
        for (var i = 0; i < segments.Length; i++)
        {
            var isLast = i == segments.Length - 1;
            switch (segments[i].Selectors[0])
            {
                case NameSelector { Name: var name }:
                    if (AsContainer(current) is not JsonObject obj)
                        return 0;

                    if (isLast)
                    {
                        EnsureResultLimit();
                        EnsureNoCaseConflict(obj, name);
                        obj[name] = copies.Next();
                        return 1;
                    }

                    if (JsonNodeNavigator.TryGetMember(obj, name, out var member))
                    {
                        EnsureIntermediateLimit();
                        current = member;
                        break;
                    }

                    // A new object has no elements, so an index after the missing member cannot select anything
                    var rest = segments.AsSpan(i + 1);
                    foreach (var segment in rest)
                    {
                        if (segment.Selectors[0] is not NameSelector)
                            return 0;
                    }

                    // The objects to create are intermediate results too
                    EnsureIntermediateLimit();
                    EnsureResultLimit();
                    EnsureNoCaseConflict(obj, name);
                    foreach (var segment in rest)
                    {
                        var created = new JsonObject();
                        obj[name] = created;
                        obj = created;
                        name = ((NameSelector)segment.Selectors[0]).Name;
                    }

                    obj[name] = copies.Next();
                    return 1;

                case IndexSelector { Index: var index }:
                    if (AsContainer(current) is not JsonArray array)
                        return 0;

                    if (index < 0)
                    {
                        index += array.Count;
                    }

                    if (index < 0 || index >= array.Count)
                        return 0;

                    if (isLast)
                    {
                        EnsureResultLimit();
                        array[(int)index] = copies.Next();
                        return 1;
                    }

                    EnsureIntermediateLimit();
                    current = array[(int)index];
                    break;
            }
        }

        throw new UnreachableException();

        // Each segment selects at most one value
        void EnsureResultLimit() => EnsureWithinLimit(evaluation.MaximumResults, 0, "The maximum result count was exceeded.");
        void EnsureIntermediateLimit() => EnsureWithinLimit(evaluation.MaximumIntermediateResults, 0, "The maximum intermediate result count was exceeded.");
    }

    /// <summary>
    /// Rejects setting a member of an object that ignores case when another member has the same name in another case:
    /// the object would replace that member, although the query does not select it.
    /// </summary>
    private static void EnsureNoCaseConflict(JsonObject obj, string name)
    {
        JsonNodeNavigator.EnsureDistinctNames(obj);
        if (obj.Options?.PropertyNameCaseInsensitive is true && obj.ContainsKey(name) && !JsonNodeNavigator.TryGetMember(obj, name, out _))
            throw new InvalidOperationException($"The member '{name}' cannot be set: the object ignores the case of names and has a member whose name differs only by case, which it would replace.");
    }

    /// <summary>Returns the node when it is a container that can change.</summary>
    /// <exception cref="InvalidOperationException">The node is a <see cref="JsonValue"/> that serializes as an object or an array.</exception>
    private static JsonNode? AsContainer(JsonNode? node)
    {
        if (node is JsonValue value && value.GetValueKind() is JsonValueKind.Object or JsonValueKind.Array)
            throw new InvalidOperationException("The value cannot change because it is part of a JsonValue that wraps an object or an array. Create the document with JsonNode.Parse or with JsonObject and JsonArray instead.");

        return node;
    }

    private static InvalidOperationException RootCannotChange()
    {
        return new InvalidOperationException("The query selects the root value, which has no parent: replace the root value itself instead.");
    }

    /// <summary>Copies of the value to write, one per location.</summary>
    /// <remarks>
    /// The value is copied before the first write: it can be part of the document, such as the root, and later copies
    /// must not include the earlier writes.
    /// </remarks>
    private sealed class ValueCopies(JsonNode? value)
    {
        private readonly JsonNode? _snapshot = value?.DeepClone();
        private bool _isSnapshotUsed;

        public JsonNode? Next()
        {
            if (_isSnapshotUsed)
                return _snapshot?.DeepClone();

            _isSnapshotUsed = true;
            return _snapshot;
        }
    }

    private readonly record struct ChildLocation(JsonNode Parent, PathNode Step)
    {
        public bool Equals(ChildLocation other)
        {
            return ReferenceEquals(Parent, other.Parent)
                && string.Equals(Step.Name, other.Step.Name, StringComparison.Ordinal)
                && Step.Index == other.Step.Index;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(RuntimeHelpers.GetHashCode(Parent), Step.Name, Step.Index);
        }
    }

    /// <summary>Finds the nodes at the paths of the matches, walking each step from the root once.</summary>
    private sealed class Locations
    {
        private readonly JsonNode? _root;
        private readonly Dictionary<PathNode, JsonNode?> _nodes = new(ReferenceEqualityComparer.Instance);

        public Locations(JsonNode? root)
        {
            _root = root;
        }

        public JsonNode? Find(PathNode? path)
        {
            if (path is null)
                return _root;

            if (_nodes.TryGetValue(path, out var node))
                return node;

            node = AsContainer(Find(path.Parent)) switch
            {
                JsonObject obj when path.Name is not null && JsonNodeNavigator.TryGetMember(obj, path.Name, out var member) => member,
                JsonArray array when path.Name is null => array[(int)path.Index],
                _ => throw new InvalidOperationException("The document changed during the evaluation of the query."),
            };

            _nodes.Add(path, node);
            return node;
        }
    }
}
