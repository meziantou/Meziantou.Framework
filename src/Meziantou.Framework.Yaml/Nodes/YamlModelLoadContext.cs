namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>
/// Tracks the anchors declared by a document and bounds how many nodes aliases are allowed to materialize.
/// </summary>
/// <remarks>
/// The model API does not preserve aliases as a distinct node type, so every alias is expanded into a copy of the
/// anchored subtree. Nesting anchors so that each level references the previous one several times makes the node
/// count grow exponentially while the document grows linearly, which lets a sub-kilobyte payload exhaust memory.
/// Every node produced by an alias is charged against a budget so that expansion stays proportional to the input.
/// </remarks>
internal sealed class YamlModelLoadContext
{
    private readonly Dictionary<object, long> _nodeCounts = new(ReferenceEqualityComparer.Instance);
    private readonly long _maxAliasExpansionNodeCount;
    private long _aliasExpansionNodeCount;

    public YamlModelLoadContext(int maxAliasExpansionNodeCount, bool allowAnchors, bool allowAliases)
    {
        _maxAliasExpansionNodeCount = maxAliasExpansionNodeCount;
        AllowAnchors = allowAnchors;
        AllowAliases = allowAliases;
    }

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

    /// <summary>Completes a declaration with its node, now that the node is loaded.</summary>
    public void CompleteAnchor(AnchorDeclaration? declaration, YamlNode node)
    {
        if (declaration is not null)
        {
            declaration.Node = node;
            RegisterNodeCount(node);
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
        var remaining = _maxAliasExpansionNodeCount - _aliasExpansionNodeCount;
        var count = CountNodes(anchored, remaining);
        if (count > remaining)
        {
            throw new YamlException(start, end, FormattableString.Invariant($"Expanding the alias '*{alias}' would materialize more than the maximum of {_maxAliasExpansionNodeCount} nodes allowed for alias expansion. Set {nameof(YamlSerializerOptions)}.{nameof(YamlSerializerOptions.MaxAliasExpansionNodeCount)} to allow more, or disable aliases with {nameof(YamlSerializerOptions.AllowAliases)}."));
        }

        _aliasExpansionNodeCount += count;
    }

    /// <summary>Records the node count of an anchored element so later aliases can be charged without rewalking it.</summary>
    private void RegisterNodeCount(YamlNode element)
    {
        // Only anchored elements can be expanded later, so nothing else is worth measuring.
        _nodeCounts[element] = CountNodes(element, long.MaxValue);
    }

    /// <summary>
    /// Counts the nodes in <paramref name="element"/>, giving up as soon as the count exceeds <paramref name="limit"/>.
    /// </summary>
    /// <remarks>
    /// Stopping at the limit keeps the work bounded by the remaining budget, so counting cannot itself become the
    /// expensive operation the budget exists to prevent.
    /// </remarks>
    private long CountNodes(YamlNode element, long limit)
    {
        if (_nodeCounts.TryGetValue(element, out var cached))
        {
            return cached;
        }

        long count = 0;
        var pending = new Stack<YamlNode>();
        pending.Push(element);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (_nodeCounts.TryGetValue(current, out var known))
            {
                count += known;
            }
            else
            {
                count++;
                switch (current)
                {
                    case YamlMapping mapping:
                        foreach (var key in mapping.Keys)
                        {
                            pending.Push(key);
                            if (mapping[key] is { } value)
                            {
                                pending.Push(value);
                            }
                        }

                        break;

                    case YamlSequence sequence:
                        foreach (var item in sequence)
                        {
                            pending.Push(item);
                        }

                        break;
                }
            }

            if (count > limit)
            {
                return count;
            }
        }

        return count;
    }
}
