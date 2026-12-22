namespace Meziantou.Framework.JavaScriptEngine.Modules;

/// <summary>
/// ResolveExport(exportName, resolveSet) of the source text modules (https://tc39.es/ecma262/#sec-resolveexport), without
/// recursion: a chain of re-exports can be long.
/// </summary>
/// <remarks>
/// <para>
/// The names of the modules are the nodes of a graph: a name provided by <c>export { a } from</c> has an edge to a name of
/// another module, and a name that the module does not export itself has an edge to the same name of each of its star
/// exports. The result of the specification is null when no binding is reachable from the node, the binding when only one
/// is, and ambiguous when several are.
/// </para>
/// <para>
/// So the nodes of a cycle have the same result, and the result of a node does not depend on where the search starts: the
/// search finds the strongly connected components (Tarjan's algorithm) and the bindings are kept in the modules
/// (<see cref="JsSourceTextModule.ResolvedExports"/>). The graph does not change once it is loaded.
/// </para>
/// </remarks>
internal static class ExportResolver
{
    public static ResolvedBinding? Resolve(JsSourceTextModule module, string exportName)
    {
        if (TryResolveWithoutSearch(module, exportName, out var resolution))
            return resolution;

        var nodes = new Dictionary<(JsSourceTextModule Module, string ExportName), Node>();
        var path = new Stack<Node>();

        // The nodes whose strongly connected component is not complete, in the order they were found
        var pending = new Stack<Node>();
        var root = Push(module, exportName);
        while (path.TryPeek(out var node))
        {
            JsEngine.CountCurrentWork(1);
            if (node.Resolution != ResolvedBinding.Ambiguous && node.TryGetNextTarget(out var target, out var targetName))
            {
                if (target is not JsSourceTextModule targetModule)
                {
                    node.AddResolution(target.ResolveExport(targetName));
                }
                else if (TryResolveWithoutSearch(targetModule, targetName, out resolution))
                {
                    node.AddResolution(resolution);
                }
                else if (nodes.TryGetValue((targetModule, targetName), out var existing))
                {
                    if (existing.IsComplete)
                    {
                        node.AddResolution(existing.Resolution);
                    }
                    else
                    {
                        // A circular request: it does not provide another binding
                        node.LowIndex = Math.Min(node.LowIndex, existing.Index);
                    }
                }
                else
                {
                    Push(targetModule, targetName);
                }

                continue;
            }

            path.Pop();
            if (node.LowIndex == node.Index)
            {
                Node member;
                do
                {
                    member = pending.Pop();
                    member.Resolution = node.Resolution;
                    member.IsComplete = true;
                    if (node.Resolution is not null)
                    {
                        member.Module.ResolvedExports[member.ExportName] = node.Resolution;
                    }
                }
                while (member != node);
            }

            if (path.TryPeek(out var parent))
            {
                parent.LowIndex = Math.Min(parent.LowIndex, node.LowIndex);
                parent.AddResolution(node.Resolution);
            }
        }

        return root.Resolution;

        Node Push(JsSourceTextModule nodeModule, string name)
        {
            var node = new Node(nodeModule, name, nodes.Count);
            nodes.Add((nodeModule, name), node);
            path.Push(node);
            pending.Push(node);
            return node;
        }
    }

    /// <summary>Resolves a name that is a binding of the module itself, or that is already resolved.</summary>
    private static bool TryResolveWithoutSearch(JsSourceTextModule module, string exportName, out ResolvedBinding? resolution)
    {
        if (module.ResolvedExports.TryGetValue(exportName, out resolution))
            return true;

        var entry = module.FindOwnExport(exportName);
        switch (entry?.ImportKind)
        {
            case null:
                // A default export cannot be provided by export *
                return module.StarExportEntries.Count == 0 || exportName == "default";

            case ExportImportKind.None:
                resolution = new ResolvedBinding(module, entry.LocalName);
                return true;

            case ExportImportKind.All:
                resolution = new ResolvedBinding(module.GetImportedModule(entry.ModuleRequest!), bindingName: null, entry.ModuleRequest!.Phase);
                return true;

            case ExportImportKind.FilteredNamespace:
                // export { a } as ns from introduces the internal binding *ns* of this module
                resolution = new ResolvedBinding(module, "*" + exportName + "*", filteredNamespaceExport: entry);
                return true;

            default:
                return false;
        }
    }

    /// <summary>A name of a module being resolved.</summary>
    private sealed class Node(JsSourceTextModule module, string exportName, int index)
    {
        private readonly ExportEntry? _entry = module.FindOwnExport(exportName);
        private int _nextTarget;

        public JsSourceTextModule Module { get; } = module;

        public string ExportName { get; } = exportName;

        public int Index { get; } = index;

        /// <summary>Gets or sets the lowest index of the incomplete nodes that this node reaches.</summary>
        public int LowIndex { get; set; } = index;

        public bool IsComplete { get; set; }

        public ResolvedBinding? Resolution { get; set; }

        public bool TryGetNextTarget([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsModule? target, out string name)
        {
            name = _entry?.ImportName ?? ExportName;
            var targetCount = _entry is null ? Module.StarExportEntries.Count : 1;
            if (_nextTarget >= targetCount)
            {
                target = null;
                return false;
            }

            var entry = _entry ?? Module.StarExportEntries[_nextTarget];
            _nextTarget++;
            target = Module.GetImportedModule(entry.ModuleRequest!);
            return true;
        }

        public void AddResolution(ResolvedBinding? resolution)
        {
            if (resolution is null)
                return;

            if (Resolution is null || resolution == ResolvedBinding.Ambiguous)
            {
                Resolution = resolution;
            }
            else if (Resolution != ResolvedBinding.Ambiguous && !IsSameBinding(resolution, Resolution))
            {
                Resolution = ResolvedBinding.Ambiguous;
            }
        }

        private static bool IsSameBinding(ResolvedBinding a, ResolvedBinding b)
            => a.Module == b.Module && string.Equals(a.BindingName, b.BindingName, StringComparison.Ordinal) && a.NamespacePhase == b.NamespacePhase;
    }
}
