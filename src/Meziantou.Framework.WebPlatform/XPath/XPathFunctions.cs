using System.Buffers;
using System.Globalization;
using System.Xml;
using System.Xml.XPath;
using System.Xml.Xsl;
using Meziantou.Framework.WebPlatform.Dom;
using ClrXPathExpression = System.Xml.XPath.XPathExpression;

namespace Meziantou.Framework.WebPlatform.XPath;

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

    /// <summary>https://www.w3.org/TR/xpath-10/#node-tests</summary>
    private bool Matches(XPathNavigator node, string nodeTest) => nodeTest switch
    {
        "node()" => true,
        "*" => node.NodeType is XPathNodeType.Element,
        "text()" => node.NodeType is XPathNodeType.Text,
        "comment()" => node.NodeType is XPathNodeType.Comment,
        "processing-instruction()" => node.NodeType is XPathNodeType.ProcessingInstruction,
        _ => node.NodeType is XPathNodeType.Element && node.LocalName == nodeTest && node.NamespaceURI == _elementNamespace,
    };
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
