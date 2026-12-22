namespace Meziantou.FileReferencer;

internal static class DependencySorter
{
    /// <summary>
    /// Sorts the files so that each one comes after the files it references. The files that reference each other are in the same group.
    /// </summary>
    /// <remarks>This is the algorithm of Tarjan for the strongly connected components, without recursion because a chain of references can be long.</remarks>
    public static List<IReadOnlyList<UpdateNode>> Sort(IEnumerable<UpdateNode> nodes)
    {
        var result = new List<IReadOnlyList<UpdateNode>>();
        var states = new Dictionary<UpdateNode, State>();
        var openNodes = new Stack<UpdateNode>();
        var path = new Stack<UpdateNode>();
        foreach (var root in nodes)
        {
            if (states.ContainsKey(root))
                continue;

            Visit(root);
            while (path.TryPeek(out var node))
            {
                var state = states[node];
                if (state.NextDependency < node.Dependencies.Count)
                {
                    var dependency = node.Dependencies[state.NextDependency];
                    state.NextDependency++;
                    if (!states.TryGetValue(dependency, out var dependencyState))
                    {
                        Visit(dependency);
                    }
                    else if (dependencyState.IsOpen)
                    {
                        state.LowIndex = Math.Min(state.LowIndex, dependencyState.Index);
                    }

                    continue;
                }

                path.Pop();
                if (path.TryPeek(out var parent))
                {
                    states[parent].LowIndex = Math.Min(states[parent].LowIndex, state.LowIndex);
                }

                if (state.LowIndex == state.Index)
                {
                    var group = new List<UpdateNode>();
                    UpdateNode item;
                    do
                    {
                        item = openNodes.Pop();
                        states[item].IsOpen = false;
                        group.Add(item);
                    }
                    while (item != node);

                    result.Add(group);
                }
            }
        }

        return result;

        void Visit(UpdateNode node)
        {
            states.Add(node, new State { Index = states.Count, LowIndex = states.Count, IsOpen = true });
            openNodes.Push(node);
            path.Push(node);
        }
    }

    private sealed class State
    {
        public int Index { get; init; }
        public int LowIndex { get; set; }
        public int NextDependency { get; set; }
        public bool IsOpen { get; set; }
    }
}
