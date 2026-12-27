using System.Runtime.InteropServices;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>
/// Tracks the anchors declared by a document and bounds how many nodes aliases are allowed to materialize.
/// </summary>
/// <remarks>
/// The model API does not preserve aliases as a distinct node type, so every alias is expanded into a copy of the
/// anchored subtree. Nesting anchors so that each level references the previous one several times makes the node
/// count grow exponentially while the document grows linearly, which lets a sub-kilobyte payload exhaust memory.
/// Every node produced by an alias is charged against a budget so that expansion stays proportional to the input.
/// A copy can also be as deep as the text allows, and be inserted as deep: the depth of the alias and the one of the copy
/// are checked together.
/// </remarks>
internal sealed class YamlModelLoadContext
{
    private readonly Dictionary<YamlNode, NodeSize> _nodeSizes = new(ReferenceEqualityComparer.Instance);
    private readonly long _maxAliasExpansionNodeCount;
    private readonly AliasExpansionBudget _budget;
    private readonly int _maxDepth;

    // The number of collections that contain the node being loaded
    private int _depth;

    /// <param name="maxAliasExpansionNodeCount">The number of nodes that the aliases can create.</param>
    /// <param name="maxDepth">The maximum depth of the loaded nodes.</param>
    /// <param name="allowAnchors">Whether the document can have anchors.</param>
    /// <param name="allowAliases">Whether the document can have aliases.</param>
    /// <param name="budget">The nodes already created by the aliases of the same input, or <see langword="null"/> when the context loads all of it.</param>
    /// <param name="depth">The number of collections of the input that contain the loaded nodes.</param>
    public YamlModelLoadContext(int maxAliasExpansionNodeCount, int maxDepth, bool allowAnchors, bool allowAliases, AliasExpansionBudget? budget = null, int depth = 0)
    {
        _maxAliasExpansionNodeCount = maxAliasExpansionNodeCount;
        _maxDepth = maxDepth;
        _budget = budget ?? new AliasExpansionBudget();
        _depth = depth;
        AllowAnchors = allowAnchors;
        AllowAliases = allowAliases;
    }

    /// <summary>The number of nodes that the aliases of an input created, shared by the contexts that load a part of it.</summary>
    public sealed class AliasExpansionBudget
    {
        public long NodeCount { get; set; }
    }

    // The number of nodes of a tree, where a long text counts for several nodes, and the number of nested collections of its deepest branch: 0 for a scalar
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct NodeSize(long Count, int Depth);

    // The last declaration of each anchor of the current document. A collection declares its anchor before its children
    // are loaded, so that a child with the same anchor replaces it for the aliases that follow.
    private readonly Dictionary<string, AnchorDeclaration> _anchors = new(StringComparer.Ordinal);

    /// <summary>The declaration of an anchor, whose node is not known until it is loaded.</summary>
    public sealed class AnchorDeclaration
    {
        public YamlNode? Node { get; set; }
    }

    /// <summary>Forgets the anchors of the previous document: an anchor is only known in its document.</summary>
    public void StartDocument() => _anchors.Clear();

    /// <summary>Declares the anchor of a node that is about to be loaded, if it has one.</summary>
    public AnchorDeclaration? DeclareAnchor(string? anchor)
    {
        if (string.IsNullOrEmpty(anchor))
            return null;

        var declaration = new AnchorDeclaration();
        _anchors[anchor] = declaration;
        return declaration;
    }

    /// <summary>Starts to load the children of a collection.</summary>
    public void EnterCollection() => _depth++;

    /// <summary>Ends the children of a collection.</summary>
    public void ExitCollection() => _depth--;

    /// <summary>Completes a declaration with its node, now that the node is loaded.</summary>
    public void CompleteAnchor(AnchorDeclaration? declaration, YamlNode node)
    {
        if (declaration is not null)
        {
            declaration.Node = node;

            // Only anchored nodes can be expanded later, so nothing else is worth measuring
            _nodeSizes[node] = Measure(node);
        }
    }

    /// <summary>Gets the node an alias refers to, after charging its copy against the budget.</summary>
    /// <exception cref="YamlException">The anchor is unknown or names a node that contains the alias, or the copy would exceed the budget.</exception>
    public YamlNode ResolveAlias(string alias, Mark start, Mark end)
    {
        if (!_anchors.TryGetValue(alias, out var declaration))
        {
            throw new YamlException(start, end, FormattableString.Invariant($"Found an alias '*{alias}' referencing an unknown anchor."));
        }

        // The alias is expanded into a copy of the node, which would contain itself
        if (declaration.Node is null)
        {
            throw new YamlException(start, end, FormattableString.Invariant($"The alias '*{alias}' refers to a node that contains it. Recursive aliases are not supported by {nameof(YamlNode)}. Use {nameof(YamlDocument)} to read the document."));
        }

        ChargeAliasExpansion(declaration.Node, alias, start, end);
        return declaration.Node;
    }

    public bool AllowAnchors { get; }

    public bool AllowAliases { get; }

    /// <summary>Gets or sets a value indicating whether the loaded nodes record their changes, to be written back into their text.</summary>
    public bool TrackSource { get; set; }

    /// <summary>Charges the nodes an alias is about to materialize against the budget.</summary>
    /// <exception cref="YamlException">Expanding the alias would exceed the budget.</exception>
    private void ChargeAliasExpansion(YamlNode anchored, string alias, Mark start, Mark end)
    {
        // The size was measured when the anchored node was loaded
        var size = _nodeSizes[anchored];
        if (size.Depth > 0 && _depth + size.Depth > _maxDepth)
        {
            throw new YamlException(start, end, FormattableString.Invariant($"Expanding the alias '*{alias}' would exceed the maximum nesting depth of {_maxDepth}. Set {nameof(YamlSerializerOptions)}.{nameof(YamlSerializerOptions.MaxDepth)} to allow more."));
        }

        if (size.Count > _maxAliasExpansionNodeCount - _budget.NodeCount)
        {
            throw new YamlException(start, end, FormattableString.Invariant($"Expanding the alias '*{alias}' would materialize more than the maximum of {_maxAliasExpansionNodeCount} nodes allowed for alias expansion. Set {nameof(YamlSerializerOptions)}.{nameof(YamlSerializerOptions.MaxAliasExpansionNodeCount)} to allow more, or disable aliases with {nameof(YamlSerializerOptions.AllowAliases)}."));
        }

        _budget.NodeCount += size.Count;
    }

    private static int GetTextCost(YamlNode node) => YamlSerializerOptions.GetAliasExpansionTextCost((node as YamlValue)?.Value, node.Tag);

    /// <summary>Counts the nodes of a loaded node and its nested collections, using the size of the anchored nodes it contains.</summary>
    private NodeSize Measure(YamlNode element)
    {
        if (element is YamlValue)
            return new NodeSize(Count: 1 + GetTextCost(element), Depth: 0);

        long count = 0;
        var depth = 0;

        // The nodes with the number of collections of the element that contain them
        var pending = new Stack<(YamlNode Node, int ParentCount)>();
        pending.Push((element, 0));
        while (pending.TryPop(out var current))
        {
            if (_nodeSizes.TryGetValue(current.Node, out var known))
            {
                count += known.Count;
                depth = Math.Max(depth, current.ParentCount + known.Depth);
                continue;
            }

            count += 1 + GetTextCost(current.Node);
            if (current.Node is YamlContainer)
            {
                depth = Math.Max(depth, current.ParentCount + 1);
            }

            switch (current.Node)
            {
                case YamlMapping mapping:
                    for (var i = 0; i < mapping.Count; i++)
                    {
                        pending.Push((mapping.GetKey(i), current.ParentCount + 1));
                        if (mapping.GetValue(i) is { } value)
                        {
                            pending.Push((value, current.ParentCount + 1));
                        }
                    }

                    break;

                case YamlSequence sequence:
                    for (var i = 0; i < sequence.Count; i++)
                    {
                        pending.Push((sequence[i], current.ParentCount + 1));
                    }

                    break;
            }
        }

        return new NodeSize(count, depth);
    }
}
