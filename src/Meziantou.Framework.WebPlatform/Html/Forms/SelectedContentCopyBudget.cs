using Meziantou.Framework.WebPlatform.Html.Parsing;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The nodes that the updates of the <c>selectedcontent</c> elements can copy. A <c>selectedcontent</c> element contains a copy
/// of the selected option, which can contain a template with other copies: the number of nodes is not bounded by the length of
/// the markup. A parser has a budget for all the copies it makes, which are elements it creates: they count toward the limits
/// of the <see cref="HtmlParserOptions"/>, and stop when the parser copied <see cref="MaxNodeCount"/> nodes. The copies of a
/// select element never have more nodes than that, whatever updates them.
/// </summary>
internal sealed class SelectedContentCopyBudget
{
    /// <summary>The most nodes copied by a parser, and the most nodes of all the copies of a select element.</summary>
    internal const int MaxNodeCount = 100_000;

    /// <summary>The most characters (texts, and names and values of the attributes) copied by a parser, and of all the copies of a select element.</summary>
    internal const int MaxLength = 10_000_000;

    /// <summary>The budget of a parser that leaves the <c>selectedcontent</c> elements as they are in the markup.</summary>
    public static SelectedContentCopyBudget Disabled { get; } = new(parser: null) { IsDisabled = true };

    private HtmlTreeBuilder? _parser;
    private int _nodeCount;
    private long _length;

    /// <param name="parser">The parser whose limits count the copies, or null when it has no limit.</param>
    public SelectedContentCopyBudget(HtmlTreeBuilder? parser) => _parser = parser;

    /// <summary>Whether the <c>selectedcontent</c> elements are not updated.</summary>
    public bool IsDisabled { get; private init; }

    /// <summary>Whether a copy did not fit in the budget: the next ones are not made.</summary>
    public bool IsExhausted { get; private set; }

    /// <summary>
    /// Whether the budget counts the updates until the end of the parsing, and not only while the select element is open: the
    /// parser can move a closed select element (e.g. for a misnested formatting element), which updates its
    /// <c>selectedcontent</c> elements again. The scripts of a page can also update them, and do not use the budget of the parser.
    /// </summary>
    public bool CountsClosedSelects => _parser is { OwnsTree: true };

    /// <summary>Whether the parsing is complete: the next updates are not made by the parser.</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>Called when the parsing is complete.</summary>
    public void Complete()
    {
        if (IsDisabled)
            return;

        IsCompleted = true;
        _parser = null;
    }

    /// <summary>
    /// Counts the nodes that a copy of <paramref name="options"/> into <paramref name="target"/> creates, before it creates
    /// them. Returns false when the copy must not be made. The parser throws when the copy exceeds one of its limits.
    /// </summary>
    /// <param name="budget">The budget of the parser that is parsing the select element, or null.</param>
    /// <param name="options">The options to copy.</param>
    /// <param name="includesOptions">Whether the option elements are copied, or only their children.</param>
    /// <param name="target">The element that contains the copy.</param>
    /// <param name="copyCount">The number of copies of the select element.</param>
    public static bool TryReserve(SelectedContentCopyBudget? budget, ReadOnlySpan<HtmlOptionElement> options, bool includesOptions, HtmlSelectedContentElement target, int copyCount)
    {
        if (budget is { IsExhausted: true })
            return false;

        copyCount = Math.Max(1, copyCount);
        var maxNodeCount = MaxNodeCount / copyCount;
        var maxLength = (long)(MaxLength / copyCount);
        if (budget is not null)
        {
            maxNodeCount = Math.Min(maxNodeCount, MaxNodeCount - budget._nodeCount);
            maxLength = Math.Min(maxLength, MaxLength - budget._length);
        }

        var parser = budget?._parser;
        var targetDepth = parser?.MaxDepth is null ? 0 : GetDepth(target);
        var nodeCount = 0;
        var length = 0L;
        var pending = new Stack<(Node Node, int Depth, bool ExcludesElements)>();
        foreach (var option in options)
        {
            var depth = targetDepth + 1;
            if (includesOptions)
            {
                if (!Count(option, depth))
                    return Fail(budget);

                depth++;
            }

            Push(option.FirstChild, depth, excludesElements: true);
            while (pending.TryPop(out var item))
            {
                var node = item.Node;
                Push(node.NextSibling, item.Depth, item.ExcludesElements);
                if (item.ExcludesElements && HtmlSelectedContentElement.IsExcludedFromSelectedContent(node))
                {
                    // The node is not copied, but each copy visits it: an option can contain many of them
                    nodeCount++;
                    if (nodeCount > maxNodeCount)
                        return Fail(budget);

                    continue;
                }

                if (!Count(node, item.Depth))
                    return Fail(budget);

                Push(node.FirstChild, item.Depth + 1, item.ExcludesElements);
                if (node is Element { AttachedShadowRoot: { Clonable: true } shadowRoot })
                {
                    Push(shadowRoot.FirstChild, item.Depth + 1, item.ExcludesElements);
                }

                // (the elements of a template are all cloned: see Node.Clone)
                if (node is HtmlTemplateElement template)
                {
                    Push(template.TemplateContents.FirstChild, item.Depth + 1, excludesElements: false);
                }
            }
        }

        if (budget is not null)
        {
            budget._nodeCount += nodeCount;
            budget._length += length;
        }

        return true;

        void Push(Node? node, int depth, bool excludesElements)
        {
            if (node is not null)
            {
                pending.Push((node, depth, excludesElements));
            }
        }

        bool Count(Node node, int depth)
        {
            nodeCount++;
            if (node is Element element)
            {
                var attributeLength = GetAttributeLength(element);
                length += attributeLength;
                parser?.OnElementCopied(attributeLength, depth);
            }
            else if (node is CharacterData characterData)
            {
                length += characterData.Length;
            }

            return nodeCount <= maxNodeCount && length <= maxLength;
        }

        static bool Fail(SelectedContentCopyBudget? budget)
        {
            if (budget is not null)
            {
                budget.IsExhausted = true;
            }

            return false;
        }
    }

    private static long GetAttributeLength(Element element)
    {
        var length = 0L;
        for (var i = 0; i < element.AttributeCount; i++)
        {
            // The names of the markup have a prefix (e.g. xlink:href)
            var prefixLength = element.GetAttributePrefix(i) is { } prefix ? prefix.Length + 1 : 0;
            length += prefixLength + element.GetAttributeLocalName(i).Length + element.GetAttributeValue(i).Length;
        }

        return length;
    }

    /// <summary>The number of open elements when the parser inserts a child in <paramref name="element"/>, without the root html element.</summary>
    private static int GetDepth(Element element)
    {
        var depth = 0;
        for (Node? node = element; node is not null; node = node.ParentNode ?? (node as DocumentFragment)?.Host)
        {
            if (node is Element && node is not HtmlHtmlElement { ParentNode: Document })
            {
                depth++;
            }
        }

        return depth;
    }
}
