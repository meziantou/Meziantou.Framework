namespace Meziantou.Framework.VectorGraphics;

/// <summary>
/// The strongly connected components of the elements of a scene: the elements that draw each other. Each element is
/// entered once, whatever the number of its references, so a rendering that keeps an instance checks all its uses in a time
/// linear in the size of the scene.
/// </summary>
/// <param name="followUses"><see langword="true"/> to follow the uses to their contents.</param>
/// <remarks>
/// The nodes are the elements and the clipping paths. The result is the one of the scene when a node is first reached: an
/// instance must not outlive the rendering that creates it, because the groups can change.
/// </remarks>
internal sealed class SceneGraph(bool followUses)
{
    private readonly Dictionary<object, Node> _nodes = new(ReferenceEqualityComparer.Instance);

    // The nodes in the order their components are complete: the nodes of a component follow each other, after the ones of
    // the components they reach
    private readonly List<Node> _completed = [];
    private readonly Stack<Node> _open = new();
    private int _componentCount;

    /// <summary>Indicates whether a use is in the content it draws, as <see cref="SceneUse.IsCircular"/>.</summary>
    public bool IsCircular(SceneUse use) => GetComponent(use) == GetComponent(use.Content);

    /// <summary>Indicates whether an element is reached from what it draws.</summary>
    public bool IsInItsOwnContents(SceneElement element) => Explore(element).IsInCycle;

    /// <summary>
    /// Gets the elements that no other element of the list reaches, in the order of the list. Of the elements that reach each
    /// other, the first one is kept.
    /// </summary>
    public List<SceneElement> GetRoots(List<SceneElement> elements)
    {
        var firsts = new Dictionary<int, SceneElement>();
        foreach (var element in elements)
        {
            firsts.TryAdd(GetComponent(element), element);
        }

        // From the last component to the first one: a component is processed after every component that reaches it
        var reached = new bool[_componentCount];
        for (var i = _completed.Count - 1; i >= 0; i--)
        {
            var node = _completed[i];
            if (!reached[node.Component] && !firsts.ContainsKey(node.Component))
                continue;

            foreach (var successor in node.Successors)
            {
                var component = _nodes[successor].Component;
                if (component != node.Component)
                {
                    reached[component] = true;
                }
            }
        }

        return elements.Where(element =>
        {
            var component = GetComponent(element);
            return !reached[component] && ReferenceEquals(firsts[component], element);
        }).ToList();
    }

    private int GetComponent(object value) => Explore(value).Component;

    // The algorithm of Tarjan, without recursion: the depth is the one of the groups of the application
    private Node Explore(object start)
    {
        if (_nodes.TryGetValue(start, out var existing))
            return existing;

        var path = new Stack<Node>();
        var root = Enter(start);
        while (path.TryPeek(out var node))
        {
            if (node.Position < node.Successors.Count)
            {
                var value = node.Successors[node.Position++];
                if (!_nodes.TryGetValue(value, out var successor))
                {
                    Enter(value);
                }
                else if (successor.Component < 0)
                {
                    node.LowLink = Math.Min(node.LowLink, successor.Index);
                    node.IsInCycle |= ReferenceEquals(successor, node);
                }

                continue;
            }

            path.Pop();
            if (path.TryPeek(out var parent))
            {
                parent.LowLink = Math.Min(parent.LowLink, node.LowLink);
            }

            if (node.LowLink == node.Index)
            {
                var isAlone = ReferenceEquals(_open.Peek(), node);
                Node member;
                do
                {
                    member = _open.Pop();
                    member.Component = _componentCount;
                    member.IsInCycle |= !isAlone;
                    _completed.Add(member);
                }
                while (!ReferenceEquals(member, node));

                _componentCount++;
            }
        }

        return root;

        Node Enter(object value)
        {
            var node = new Node(_nodes.Count, GetSuccessors(value));
            _nodes.Add(value, node);
            _open.Push(node);
            path.Push(node);
            return node;
        }
    }

    private IReadOnlyList<object> GetSuccessors(object value)
    {
        List<object>? successors = null;
        if (value is SceneClipPath clipPath)
        {
            Add(clipPath.Content);
            Add(clipPath.ClippingPath);
            return successors!;
        }

        var element = (SceneElement)value;
        Add(element.Mask?.Content);
        Add(element.ClippingPath);
        if (element is SceneShape shape)
        {
            Add((shape.Fill as PatternPaint)?.Content);
            Add((shape.Stroke as PatternPaint)?.Content);
        }

        switch (element)
        {
            case ScenePath path:
                Add(path.MarkerStart?.Content);
                Add(path.MarkerMid?.Content);
                Add(path.MarkerEnd?.Content);
                break;

            case SceneLine line:
                Add(line.MarkerStart?.Content);
                Add(line.MarkerEnd?.Content);
                break;

            case SceneText text:
                Add((text.Fill as PatternPaint)?.Content);
                Add((text.Stroke as PatternPaint)?.Content);
                Add((text.DecorationFill as PatternPaint)?.Content);
                foreach (var span in text.Spans)
                {
                    Add((span.Fill as PatternPaint)?.Content);
                    Add((span.Stroke as PatternPaint)?.Content);
                    Add((span.DecorationFill as PatternPaint)?.Content);
                }

                break;

            case SceneUse use when followUses:
                Add(use.Content);
                break;

            // The children of a large group are not copied
            case SceneGroup group when successors is null && group.Children is IReadOnlyList<SceneElement> children:
                return children;

            case SceneGroup group:
                (successors ??= []).AddRange(group.Children);
                break;
        }

        return successors ?? (IReadOnlyList<object>)[];

        void Add(object? successor)
        {
            if (successor is not null)
            {
                (successors ??= []).Add(successor);
            }
        }
    }

    private sealed class Node(int index, IReadOnlyList<object> successors)
    {
        public int Index { get; } = index;
        public IReadOnlyList<object> Successors { get; } = successors;
        public int LowLink { get; set; } = index;
        public int Position { get; set; }
        public int Component { get; set; } = -1;
        public bool IsInCycle { get; set; }
    }
}
