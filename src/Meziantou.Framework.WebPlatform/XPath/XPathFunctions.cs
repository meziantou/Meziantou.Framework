using System.Buffers;
using System.Globalization;
using System.Xml;
using System.Xml.XPath;
using System.Xml.Xsl;
using Meziantou.Framework.WebPlatform.Dom;
using ClrXPathExpression = System.Xml.XPath.XPathExpression;

namespace Meziantou.Framework.WebPlatform.XPath;

/// <summary>The functions that <see cref="XPathExpressionRewriter"/> uses in the expressions of the pages and of the stylesheets.</summary>
internal static class XPathFunctions
{
    public static IXsltContextFunction? Get(string name) =>
        (IXsltContextFunction?)XPathStringFunction.Get(name) ?? (IXsltContextFunction?)XPathSiblingFunction.Get(name) ?? (IXsltContextFunction?)XPathSiblingCountFunction.Get(name) ?? XPathDescendantFunction.Get(name);
}

/// <summary>
/// The string functions of XPath 1.0 (https://www.w3.org/TR/xpath-10/#section-String-Functions) that build long strings or that
/// take more than a linear time in System.Xml.XPath. <see cref="XPathExpressionRewriter"/> replaces the calls to the core
/// functions by calls to these ones, that check the limits of the evaluation (see <see cref="XPathNavigationCounter"/>). The
/// number and the syntax of the arguments are checked before the expression is rewritten.
/// </summary>
internal sealed class XPathStringFunction : IXsltContextFunction
{
    // The number of characters processed between two checks of the limits
    private const int BlockLength = 16 * 1024;

    private readonly Func<string[], XPathNavigationCounter?, object> _function;

    private XPathStringFunction(XPathResultType returnType, Func<string[], XPathNavigationCounter?, object> function)
    {
        ReturnType = returnType;
        _function = function;
    }

    private static readonly XPathStringFunction ConcatFunction = new(XPathResultType.String, Concat);
    private static readonly XPathStringFunction TranslateFunction = new(XPathResultType.String, static (args, counter) => Translate(args[0], args[1], args[2], counter));
    private static readonly XPathStringFunction ContainsFunction = new(XPathResultType.Boolean, static (args, counter) => IndexOf(args[0], args[1], counter) >= 0);
    private static readonly XPathStringFunction SubstringBeforeFunction = new(XPathResultType.String, static (args, counter) => IndexOf(args[0], args[1], counter) is > 0 and var index ? args[0][..index] : "");
    private static readonly XPathStringFunction SubstringAfterFunction = new(XPathResultType.String, static (args, counter) => IndexOf(args[0], args[1], counter) is >= 0 and var index ? args[0][(index + args[1].Length)..] : "");

    public static XPathStringFunction? Get(string name) => name switch
    {
        "concat" => ConcatFunction,
        "translate" => TranslateFunction,
        "contains" => ContainsFunction,
        "substring-before" => SubstringBeforeFunction,
        "substring-after" => SubstringAfterFunction,
        _ => null,
    };

    public int Minargs => 2;

    public int Maxargs => int.MaxValue;

    public XPathResultType ReturnType { get; }

    public XPathResultType[] ArgTypes => [];

    public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
    {
        var values = new string[args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            values[i] = ToStringValue(args[i]);
        }

        return _function(values, (docContext as DomXPathNavigator)?.Counter);
    }

    /// <summary>The conversion that System.Xml.XPath does for the arguments of its functions (https://www.w3.org/TR/xpath-10/#function-string).</summary>
    private static string ToStringValue(object value) => value switch
    {
        string text => text,
        bool boolean => boolean ? "true" : "false",
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        XPathNodeIterator iterator => iterator.MoveNext() ? iterator.Current!.Value : "",
        XPathNavigator navigator => navigator.Value,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    private static string Concat(string[] args, XPathNavigationCounter? counter)
    {
        var length = 0L;
        foreach (var arg in args)
        {
            length += arg.Length;
        }

        EnsureCanCreateString(length, counter);
        return string.Concat(args);
    }

    private static string Translate(string text, string from, string to, XPathNavigationCounter? counter)
    {
        if (text.Length == 0 || from.Length == 0)
            return text;

        EnsureCanCreateString(text.Length, counter);

        // The first occurrence of a character in the second argument gives its replacement
        Dictionary<char, int>? map = null;
        if (from.Length > 32)
        {
            map = [];
            for (var i = 0; i < from.Length; i++)
            {
                map.TryAdd(from[i], i);
                if (i % BlockLength == 0)
                {
                    counter?.Count(BlockLength);
                }
            }
        }

        var buffer = ArrayPool<char>.Shared.Rent(text.Length);
        try
        {
            var length = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var index = map is null ? from.IndexOf(c, StringComparison.Ordinal) : map.GetValueOrDefault(c, -1);
                if (index < 0)
                {
                    buffer[length++] = c;
                }
                else if (index < to.Length)
                {
                    buffer[length++] = to[index];
                }

                if (i % BlockLength == 0)
                {
                    counter?.Count(BlockLength);
                }
            }

            return new string(buffer, 0, length);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Returns the index of a value in a text. The time of the search can be the product of the two lengths: it is done by
    /// blocks of the positions, between which the limits are checked.
    /// </summary>
    private static int IndexOf(string text, string value, XPathNavigationCounter? counter)
    {
        if (counter is null || value.Length <= 1 || (long)text.Length * value.Length <= 1024 * 1024)
            return text.IndexOf(value, StringComparison.Ordinal);

        var positionCount = (int)Math.Clamp(16L * 1024 * 1024 / value.Length, 1, BlockLength);
        for (var start = 0; start <= text.Length - value.Length; start += positionCount)
        {
            counter.Count(BlockLength);
            var length = Math.Min(positionCount + value.Length - 1, text.Length - start);
            var index = text.IndexOf(value, start, length, StringComparison.Ordinal);
            if (index >= 0)
                return index;
        }

        return -1;
    }

    private static void EnsureCanCreateString(long length, XPathNavigationCounter? counter)
    {
        counter?.CheckStringLength(length);
        if (length > 0x3FFF_FFDF) // The maximum length of a string
            throw new XPathException("The string is too long");
    }
}

/// <summary>
/// Selects, for each node of the first argument, its sibling at a position (the second argument) among the following (or the
/// preceding) ones that match a node test (the third argument): the steps such as <c>following-sibling::p[1]</c>. For a location
/// step with a position, System.Xml.XPath visits all the siblings of each node.
/// </summary>
internal sealed class XPathSiblingFunction : IXsltContextFunction
{
    public const string FollowingName = "following-sibling-at";
    public const string PrecedingName = "preceding-sibling-at";
    public const string HtmlFollowingName = "following-html-sibling-at";
    public const string HtmlPrecedingName = "preceding-html-sibling-at";

    private readonly bool _isPreceding;
    private readonly string _elementNamespace;

    private XPathSiblingFunction(bool isPreceding, string elementNamespace)
    {
        _isPreceding = isPreceding;
        _elementNamespace = elementNamespace;
    }

    private static readonly XPathSiblingFunction FollowingFunction = new(isPreceding: false, "");
    private static readonly XPathSiblingFunction PrecedingFunction = new(isPreceding: true, "");
    private static readonly XPathSiblingFunction HtmlFollowingFunction = new(isPreceding: false, Namespaces.Html);
    private static readonly XPathSiblingFunction HtmlPrecedingFunction = new(isPreceding: true, Namespaces.Html);

    public static XPathSiblingFunction? Get(string name) => name switch
    {
        FollowingName => FollowingFunction,
        PrecedingName => PrecedingFunction,
        HtmlFollowingName => HtmlFollowingFunction,
        HtmlPrecedingName => HtmlPrecedingFunction,
        _ => null,
    };

    public int Minargs => 3;

    public int Maxargs => 3;

    public XPathResultType ReturnType => XPathResultType.NodeSet;

    public XPathResultType[] ArgTypes => [];

    public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
    {
        var position = (int)(double)args[1];
        var nodeTest = (string)args[2];
        if (args[0] is not XPathNodeIterator iterator)
            throw new XPathException("The expression of a location path does not evaluate to a node-set");

        var result = new List<XPathNavigator>();

        // The matching children of the parent of the last node, when several nodes have the same parent
        XPathNavigator? parent = null;
        List<XPathNavigator>? children = null;
        while (iterator.MoveNext())
        {
            var node = iterator.Current!;
            if (position < 1 || node.NodeType is XPathNodeType.Attribute or XPathNodeType.Namespace)
                continue;

            var nodeParent = node.Clone();
            if (!nodeParent.MoveToParent())
                continue;

            if (parent is null || !parent.IsSamePosition(nodeParent))
            {
                parent = nodeParent;
                children = null;
                var sibling = node.Clone();
                for (var remaining = position; _isPreceding ? sibling.MoveToPrevious() : sibling.MoveToNext();)
                {
                    if (Matches(sibling, nodeTest) && --remaining == 0)
                    {
                        result.Add(sibling);
                        break;
                    }
                }

                continue;
            }

            children ??= GetMatchingChildren(parent, nodeTest);

            // The first child that does not precede the node
            var start = 0;
            var end = children.Count;
            while (start < end)
            {
                var middle = (start + end) >>> 1;
                if (children[middle].ComparePosition(node) is XmlNodeOrder.Before)
                {
                    start = middle + 1;
                }
                else
                {
                    end = middle;
                }
            }

            var index = _isPreceding ? start - (long)position : start + position - (start < children.Count && children[start].IsSamePosition(node) ? 0L : 1L);
            if (index >= 0 && index < children.Count)
            {
                result.Add(children[(int)index].Clone());
            }
        }

        return Xslt.XsltNodeSet.FromUnordered(result).CreateIterator();
    }

    private List<XPathNavigator> GetMatchingChildren(XPathNavigator parent, string nodeTest)
    {
        var result = new List<XPathNavigator>();
        var child = parent.Clone();
        for (var found = child.MoveToFirstChild(); found; found = child.MoveToNext())
        {
            if (Matches(child, nodeTest))
            {
                result.Add(child.Clone());
            }
        }

        return result;
    }

    private bool Matches(XPathNavigator node, string nodeTest) => Matches(node, nodeTest, _elementNamespace);

    /// <summary>https://www.w3.org/TR/xpath-10/#node-tests</summary>
    internal static bool Matches(XPathNavigator node, string nodeTest, string elementNamespace) => nodeTest switch
    {
        "node()" => true,
        "*" => node.NodeType is XPathNodeType.Element,
        "text()" => node.NodeType is XPathNodeType.Text,
        "comment()" => node.NodeType is XPathNodeType.Comment,
        "processing-instruction()" => node.NodeType is XPathNodeType.ProcessingInstruction,
        _ => node.NodeType is XPathNodeType.Element && node.LocalName == nodeTest && node.NamespaceURI == elementNamespace,
    };
}

/// <summary>
/// Returns the number of the preceding (or of the following) siblings of the context node that match a node test (the argument):
/// <c>count(preceding-sibling::p)</c>. System.Xml.XPath copies all these siblings to count them.
/// </summary>
internal sealed class XPathSiblingCountFunction : IXsltContextFunction
{
    public const string FollowingName = "count-following-siblings";
    public const string PrecedingName = "count-preceding-siblings";
    public const string HtmlFollowingName = "count-following-html-siblings";
    public const string HtmlPrecedingName = "count-preceding-html-siblings";

    private readonly bool _isPreceding;
    private readonly string _elementNamespace;

    private XPathSiblingCountFunction(bool isPreceding, string elementNamespace)
    {
        _isPreceding = isPreceding;
        _elementNamespace = elementNamespace;
    }

    private static readonly XPathSiblingCountFunction FollowingFunction = new(isPreceding: false, "");
    private static readonly XPathSiblingCountFunction PrecedingFunction = new(isPreceding: true, "");
    private static readonly XPathSiblingCountFunction HtmlFollowingFunction = new(isPreceding: false, Namespaces.Html);
    private static readonly XPathSiblingCountFunction HtmlPrecedingFunction = new(isPreceding: true, Namespaces.Html);

    public static XPathSiblingCountFunction? Get(string name) => name switch
    {
        FollowingName => FollowingFunction,
        PrecedingName => PrecedingFunction,
        HtmlFollowingName => HtmlFollowingFunction,
        HtmlPrecedingName => HtmlPrecedingFunction,
        _ => null,
    };

    public int Minargs => 1;

    public int Maxargs => 1;

    public XPathResultType ReturnType => XPathResultType.Number;

    public XPathResultType[] ArgTypes => [];

    public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
    {
        var navigator = (DomXPathNavigator)docContext;
        return (double)navigator.State.SiblingCounts.Count(navigator, (string)args[0], _elementNamespace, _isPreceding);
    }
}

/// <summary>
/// The numbers of siblings that match a node test, for the <see cref="DomXPathNavigator"/> instances that share it. The ones of the
/// children of a node that has many children are computed at once, as an expression often counts the siblings of each child.
/// </summary>
internal sealed class XPathSiblingCounts
{
    // Fewer siblings are counted each time
    private const int MaxUncachedChildCount = 32;

    private readonly Dictionary<(Node Parent, string NodeTest, string ElementNamespace), int[]> _counts = [];
    private Document? _document;
    private int _domVersion;

    public int Count(DomXPathNavigator navigator, string nodeTest, string elementNamespace, bool isPreceding)
    {
        navigator.Counter?.Count();

        // (the attributes and the namespace nodes have no siblings)
        if (navigator.NodeType is XPathNodeType.Attribute or XPathNodeType.Namespace || navigator.CurrentNode is not { ParentNode: { } parent } node)
            return 0;

        if (isPreceding && !navigator.IsInDataModel)
            return CountPrecedingSiblingsOfHiddenNode(navigator, nodeTest, elementNamespace);

        if (parent.ChildCount <= MaxUncachedChildCount)
        {
            var count = 0;
            var sibling = navigator.Clone();
            while (isPreceding ? sibling.MoveToPrevious() : sibling.MoveToNext())
            {
                count += XPathSiblingFunction.Matches(sibling, nodeTest, elementNamespace) ? 1 : 0;
            }

            return count;
        }

        // (the names and the text of the nodes matter too, not only the tree)
        var document = node.NodeDocument;
        if (!ReferenceEquals(_document, document) || _domVersion != document.DomVersion)
        {
            _document = document;
            _domVersion = document.DomVersion;
            _counts.Clear();
        }

        ref var counts = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_counts, (parent, nodeTest, elementNamespace), out _);
        counts ??= CountChildren(navigator, parent, nodeTest, elementNamespace);
        var index = node.GetIndex();
        return isPreceding ? counts[index] : counts[^1] - counts[index + 1];
    }

    /// <summary>
    /// The context node of an evaluation can be an empty text node, which is not in the XPath data model: the preceding-sibling axis
    /// of System.Xml.XPath searches it from the first child of its parent, and does not find it. The number is the one of the nodes
    /// that this axis selects.
    /// </summary>
    private static int CountPrecedingSiblingsOfHiddenNode(DomXPathNavigator navigator, string nodeTest, string elementNamespace)
    {
        var count = 0;
        var sibling = navigator.Clone();
        sibling.MoveToParent();
        sibling.MoveToFirstChild();
        do
        {
            count += XPathSiblingFunction.Matches(sibling, nodeTest, elementNamespace) ? 1 : 0;
        }
        while (sibling.MoveToNext());

        return count;
    }

    /// <summary>Returns, for each child, the number of the matching ones that precede it, then the number of all the matching ones.</summary>
    private static int[] CountChildren(DomXPathNavigator navigator, Node parent, string nodeTest, string elementNamespace)
    {
        var result = new int[parent.ChildCount + 1];
        var count = 0;
        var index = 0;
        var node = parent.FirstChild;
        var child = (DomXPathNavigator)navigator.Clone();
        child.MoveToParent();
        for (var found = child.MoveToFirstChild(); found; found = child.MoveToNext())
        {
            // The children that are not in the XPath data model, and the text nodes that follow the first one of a run
            for (; !ReferenceEquals(node, child.CurrentNode); node = node!.NextSibling)
            {
                result[index++] = count;
            }

            result[index++] = count;
            node = node!.NextSibling;
            count += XPathSiblingFunction.Matches(child, nodeTest, elementNamespace) ? 1 : 0;
        }

        result.AsSpan(index).Fill(count);
        return result;
    }
}

/// <summary>
/// Selects the descendants, that match a node test (the second argument), of the nodes of the first argument: <c>a//b</c>. Without
/// node test, the nodes of the argument are selected too: <c>a//@b</c>. When some nodes are inside other ones, System.Xml.XPath
/// visits the descendants of each of them, then sorts them and removes the duplicates: the time is the product of the number of nodes
/// and of their depth. The function only visits the descendants of the outermost nodes, which contain all the other ones.
/// </summary>
internal sealed class XPathDescendantFunction : IXsltContextFunction
{
    public const string Name = "descendants";
    public const string HtmlName = "html-descendants";
    public const string OrSelfName = "descendants-or-self";

    private readonly bool _orSelf;
    private readonly string _elementNamespace;

    private XPathDescendantFunction(bool orSelf, string elementNamespace)
    {
        _orSelf = orSelf;
        _elementNamespace = elementNamespace;
    }

    private static readonly XPathDescendantFunction DescendantFunction = new(orSelf: false, "");
    private static readonly XPathDescendantFunction HtmlDescendantFunction = new(orSelf: false, Namespaces.Html);
    private static readonly XPathDescendantFunction DescendantOrSelfFunction = new(orSelf: true, "");

    public static XPathDescendantFunction? Get(string name) => name switch
    {
        Name => DescendantFunction,
        HtmlName => HtmlDescendantFunction,
        OrSelfName => DescendantOrSelfFunction,
        _ => null,
    };

    public int Minargs => _orSelf ? 1 : 2;

    public int Maxargs => Minargs;

    public XPathResultType ReturnType => XPathResultType.NodeSet;

    public XPathResultType[] ArgTypes => [];

    public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
    {
        if (args[0] is not XPathNodeIterator iterator)
            throw new XPathException("The expression of a location path does not evaluate to a node-set");

        var nodeTest = _orSelf ? "node()" : (string)args[1];

        // The outermost nodes, and the attributes and namespace nodes: they have no descendants, and are not descendants of their element
        List<(Node Node, DomXPathNavigatorState State)> roots = [];
        List<XPathNavigator>? attributes = null;
        var isSorted = true;
        Node? lastDescendant = null;
        while (iterator.MoveNext())
        {
            var navigator = (DomXPathNavigator)iterator.Current!;
            if (navigator.NodeType is XPathNodeType.Attribute or XPathNodeType.Namespace || navigator.CurrentNode is not { } node)
            {
                if (_orSelf)
                {
                    (attributes ??= []).Add(navigator.Clone());
                }

                continue;
            }

            if (roots.Count > 0)
            {
                // (the trees of XSLT can have different whitespace nodes)
                var (last, lastState) = roots[^1];
                var isSameTree = ReferenceEquals(navigator.State.Stripper, lastState.Stripper);
                if (isSameTree && IsDescendant(navigator.State.Order, node, last, lastDescendant))
                {
                    lastDescendant = node;
                    continue;
                }

                // (the nodes selected by an axis such as ancestor can be in the reverse order)
                var root = node.GetRoot();
                isSorted = isSorted && isSameTree && ReferenceEquals(root, last.GetRoot()) && !ReferenceEquals(node, last) && navigator.State.Order.IsBefore(root, last, node);
            }

            roots.Add((node, navigator.State));
            lastDescendant = null;
        }

        var descendants = new DescendantIterator(roots, nodeTest, _elementNamespace, _orSelf);
        if (isSorted && attributes is null)
            return descendants; // System.Xml.XPath copies the nodes

        var nodes = attributes ?? [];
        while (descendants.MoveNext())
        {
            nodes.Add(descendants.Current!.Clone());
        }

        return Xslt.XsltNodeSet.FromUnordered(nodes).CreateIterator();
    }

    private static bool IsDescendant(DocumentOrder order, Node node, Node ancestor, Node? lastDescendant)
    {
        if (ancestor.FirstChild is null || node.ParentNode is not { } parent || ReferenceEquals(parent, ancestor.ParentNode))
            return false;

        if (ReferenceEquals(parent, ancestor) || ReferenceEquals(parent, lastDescendant) || ReferenceEquals(parent, lastDescendant?.ParentNode))
            return true;

        var root = node.GetRoot();
        return ReferenceEquals(root, ancestor.GetRoot()) && order.IsDescendant(root, node, ancestor);
    }

    /// <summary>The nodes of the subtrees that match a node test, in tree order. No subtree contains another one.</summary>
    private sealed class DescendantIterator(List<(Node Node, DomXPathNavigatorState State)> roots, string nodeTest, string elementNamespace, bool orSelf) : XPathNodeIterator
    {
        private DomXPathNavigator? _current;
        private int _nextRoot;
        private int _depth = -1;
        private int _position;

        public override XPathNavigator? Current => _position > 0 ? _current : null;

        public override int CurrentPosition => _position;

        public override XPathNodeIterator Clone()
        {
            return new DescendantIterator(roots, nodeTest, elementNamespace, orSelf)
            {
                _current = (DomXPathNavigator?)_current?.Clone(),
                _nextRoot = _nextRoot,
                _depth = _depth,
                _position = _position,
            };
        }

        public override bool MoveNext()
        {
            while (MoveToNextNode())
            {
                if ((_depth > 0 || orSelf) && XPathSiblingFunction.Matches(_current!, nodeTest, elementNamespace))
                {
                    _position++;
                    return true;
                }
            }

            return false;
        }

        private bool MoveToNextNode()
        {
            if (_depth >= 0 && _current!.MoveToFirstChild())
            {
                _depth++;
                return true;
            }

            for (; _depth > 0; _depth--)
            {
                if (_current!.MoveToNext())
                    return true;

                _current.MoveToParent();
            }

            if (_nextRoot == roots.Count)
            {
                _depth = -1;
                return false;
            }

            var (node, state) = roots[_nextRoot++];
            if (_current is null || !_current.TryMoveToNode(node, state))
            {
                _current = new DomXPathNavigator(node, state);
            }

            _depth = 0;
            return true;
        }
    }
}

/// <summary>
/// The parts of an expression that have the same value for all the nodes: an absolute path in a predicate
/// (<c>//a[count(//b) > 1]</c>). System.Xml.XPath evaluates them again for each node, and collects their nodes when a predicate
/// needs their number (<c>last()</c>): the function returns the value computed by its first call.
/// </summary>
internal sealed class XPathConstants(ClrXPathExpression[] expressions) : IXsltContextFunction
{
    public const string FunctionName = "constant";

    private readonly object?[] _values = new object?[expressions.Length];

    public int Minargs => 1;

    public int Maxargs => 1;

    // The type depends on the argument
    public XPathResultType ReturnType => XPathResultType.Any;

    public XPathResultType[] ArgTypes => [];

    public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
    {
        var index = (int)(double)args[0];
        var value = _values[index];
        if (value is null)
        {
            value = docContext.Evaluate(expressions[index]);
            if (value is XPathNodeIterator iterator)
            {
                value = Xslt.XsltNodeSet.FromIterator(iterator);
            }

            _values[index] = value;
        }

        if (value is not Xslt.XsltNodeSet nodes)
            return value;

        // System.Xml.XPath copies the nodes
        (docContext as DomXPathNavigator)?.Counter?.CountMoves(nodes.Count);
        return nodes.CreateIterator();
    }
}
