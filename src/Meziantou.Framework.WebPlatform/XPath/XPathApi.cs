using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Xml;
using System.Xml.XPath;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.XPath;
using ClrXPathExpression = System.Xml.XPath.XPathExpression;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#callbackdef-xpathnsresolver</summary>
/// <seealso href="https://dom.spec.whatwg.org/#callbackdef-xpathnsresolver"/>
[IdlInterface("XPathNSResolver", "https://dom.spec.whatwg.org/#callbackdef-xpathnsresolver")]
public interface IXPathNSResolver
{
    /// <summary>Returns the namespace URI associated with the given prefix, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathnsresolver-lookupnamespaceuri"/>
    [IdlMember("lookupNamespaceURI", "https://dom.spec.whatwg.org/#dom-xpathnsresolver-lookupnamespaceuri")]
    string? LookupNamespaceUri(string? prefix);
}

/// <summary>https://dom.spec.whatwg.org/#interface-xpathresult (https://www.w3.org/TR/DOM-Level-3-XPath/xpath.html#XPathResult)</summary>
/// <seealso href="https://dom.spec.whatwg.org/#xpathresult"/>
[IdlInterface("XPathResult", "https://dom.spec.whatwg.org/#xpathresult")]
public sealed class XPathResult
{
    /// <summary>The type that lets the evaluation choose the natural type of the result.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-any_type"/>
    [IdlMember("ANY_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-any_type")]
    public const ushort AnyType = 0;

    /// <summary>A single number.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-number_type"/>
    [IdlMember("NUMBER_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-number_type")]
    public const ushort NumberType = 1;

    /// <summary>A single string.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-string_type"/>
    [IdlMember("STRING_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-string_type")]
    public const ushort StringType = 2;

    /// <summary>A single boolean.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-boolean_type"/>
    [IdlMember("BOOLEAN_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-boolean_type")]
    public const ushort BooleanType = 3;

    /// <summary>An iterator over the nodes, in any order.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-unordered_node_iterator_type"/>
    [IdlMember("UNORDERED_NODE_ITERATOR_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-unordered_node_iterator_type")]
    public const ushort UnorderedNodeIteratorType = 4;

    /// <summary>An iterator over the nodes, in document order.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-ordered_node_iterator_type"/>
    [IdlMember("ORDERED_NODE_ITERATOR_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-ordered_node_iterator_type")]
    public const ushort OrderedNodeIteratorType = 5;

    /// <summary>A snapshot of the nodes, in any order.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-unordered_node_snapshot_type"/>
    [IdlMember("UNORDERED_NODE_SNAPSHOT_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-unordered_node_snapshot_type")]
    public const ushort UnorderedNodeSnapshotType = 6;

    /// <summary>A snapshot of the nodes, in document order.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-ordered_node_snapshot_type"/>
    [IdlMember("ORDERED_NODE_SNAPSHOT_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-ordered_node_snapshot_type")]
    public const ushort OrderedNodeSnapshotType = 7;

    /// <summary>A single node, any of the matching ones.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-any_unordered_node_type"/>
    [IdlMember("ANY_UNORDERED_NODE_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-any_unordered_node_type")]
    public const ushort AnyUnorderedNodeType = 8;

    /// <summary>A single node, the first matching one in document order.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-first_ordered_node_type"/>
    [IdlMember("FIRST_ORDERED_NODE_TYPE", "https://dom.spec.whatwg.org/#dom-xpathresult-first_ordered_node_type")]
    public const ushort FirstOrderedNodeType = 9;

    private readonly double _number;
    private readonly string _string = "";
    private readonly bool _boolean;
    private readonly XPathNodeList _nodes;
    private readonly Document? _document;
    private readonly int _documentVersion;
    private int _iteratorIndex;

    internal XPathResult(ushort resultType, object value)
    {
        ResultType = resultType;
        switch (resultType)
        {
            case NumberType:
                _number = (double)value;
                break;
            case StringType:
                _string = (string)value;
                break;
            case BooleanType:
                _boolean = (bool)value;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(resultType));
        }
    }

    internal XPathResult(ushort resultType, XPathNodeList nodes, Node contextNode)
    {
        ResultType = resultType;
        _nodes = nodes;
        _document = contextNode as Document ?? contextNode.OwnerDocument;
        _documentVersion = _document?.DomVersion ?? 0;
    }

    /// <summary>Gets the type of the result, one of the <c>*_TYPE</c> constants.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-resulttype"/>
    [IdlMember("resultType", "https://dom.spec.whatwg.org/#dom-xpathresult-resulttype")]
    public ushort ResultType { get; }

    /// <summary>Gets the number of the result; throws a <c>TypeError</c> when the result is not a number.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-numbervalue"/>
    [IdlMember("numberValue", "https://dom.spec.whatwg.org/#dom-xpathresult-numbervalue")]
    public double NumberValue => ResultType == NumberType ? _number : throw new TypeErrorException("The result is not a number");

    /// <summary>Gets the string of the result; throws a <c>TypeError</c> when the result is not a string.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-stringvalue"/>
    [IdlMember("stringValue", "https://dom.spec.whatwg.org/#dom-xpathresult-stringvalue")]
    public string StringValue => ResultType == StringType ? _string : throw new TypeErrorException("The result is not a string");

    /// <summary>Gets the boolean of the result; throws a <c>TypeError</c> when the result is not a boolean.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-booleanvalue"/>
    [IdlMember("booleanValue", "https://dom.spec.whatwg.org/#dom-xpathresult-booleanvalue")]
    public bool BooleanValue => ResultType == BooleanType ? _boolean : throw new TypeErrorException("The result is not a boolean");

    /// <summary>
    /// Gets the node of the result, or null when none matched; throws a <c>TypeError</c> when the result is not a
    /// single node.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-singlenodevalue"/>
    [IdlMember("singleNodeValue", "https://dom.spec.whatwg.org/#dom-xpathresult-singlenodevalue")]
    public Node? SingleNodeValue => ResultType is AnyUnorderedNodeType or FirstOrderedNodeType
        ? _nodes.GetNodeOrDefault(0)
        : throw new TypeErrorException("The result is not a single node");

    /// <summary>Whether the document was modified since the result was created, which invalidates iterators.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-invaliditeratorstate"/>
    [IdlMember("invalidIteratorState", "https://dom.spec.whatwg.org/#dom-xpathresult-invaliditeratorstate")]
    public bool InvalidIteratorState => ResultType is UnorderedNodeIteratorType or OrderedNodeIteratorType && _document is not null && _document.DomVersion != _documentVersion;

    /// <summary>
    /// Gets the number of nodes of the snapshot; throws a <c>TypeError</c> when the result is not a snapshot.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-snapshotlength"/>
    [IdlMember("snapshotLength", "https://dom.spec.whatwg.org/#dom-xpathresult-snapshotlength")]
    public uint SnapshotLength => ResultType is UnorderedNodeSnapshotType or OrderedNodeSnapshotType
        ? (uint)_nodes.Count
        : throw new TypeErrorException("The result is not a snapshot");

    /// <summary>
    /// Returns the next node of the iterator, or null at the end; throws an <c>InvalidStateError</c> when the document
    /// was modified.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-iteratenext"/>
    [IdlMember("iterateNext", "https://dom.spec.whatwg.org/#dom-xpathresult-iteratenext")]
    public Node? IterateNext()
    {
        if (ResultType is not (UnorderedNodeIteratorType or OrderedNodeIteratorType))
            throw new TypeErrorException("The result is not an iterator");

        if (InvalidIteratorState)
            throw DomException.InvalidState("The document has been mutated since the result was returned");

        var node = _nodes.GetNodeOrDefault((uint)_iteratorIndex);
        if (node is not null)
        {
            _iteratorIndex++;
        }

        return node;
    }

    /// <summary>Returns the node of the snapshot at the given index, or null when the index is out of range.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathresult-snapshotitem"/>
    [IdlMember("snapshotItem", "https://dom.spec.whatwg.org/#dom-xpathresult-snapshotitem")]
    public Node? SnapshotItem(uint index)
    {
        if (ResultType is not (UnorderedNodeSnapshotType or OrderedNodeSnapshotType))
            throw new TypeErrorException("The result is not a snapshot");

        return _nodes.GetNodeOrDefault(index);
    }
}

/// <summary>https://dom.spec.whatwg.org/#interface-xpathexpression</summary>
/// <seealso href="https://dom.spec.whatwg.org/#xpathexpression"/>
[IdlInterface("XPathExpression", "https://dom.spec.whatwg.org/#xpathexpression")]
public sealed class XPathExpression
{
    private sealed record CompiledXPathExpression(ClrXPathExpression Expression, string HtmlPrefix, string FunctionPrefix, ClrXPathExpression[] Constants);

    private const int MaxCachedExpressionLength = 1000;
    private const int MaxCachedExpressionCount = 1024;

    private static readonly ConcurrentDictionary<(string Expression, bool Html), CompiledXPathExpression> Cache = new();
    private static readonly System.Buffers.SearchValues<char> NumberChars = System.Buffers.SearchValues.Create("0123456789.");

    private readonly string _expression;
    private readonly IXPathNSResolver? _resolver;
    private CompiledXPathExpression? _compiled;
    private CompiledXPathExpression? _compiledForHtml;

    internal XPathExpression(string expression, IXPathNSResolver? resolver)
    {
        _expression = expression;
        _resolver = resolver;

        // Syntax errors are reported by createExpression(); namespace prefixes are resolved on evaluation
        _ = GetCompiled(isHtml: false);
    }

    private CompiledXPathExpression GetCompiled(bool isHtml)
    {
        ref var compiled = ref isHtml ? ref _compiledForHtml : ref _compiled;
        if (compiled is not null)
            return compiled;

        // The cache is shared by all the documents and lives as long as the process: the long expressions are not kept
        if (_expression.Length > MaxCachedExpressionLength)
            return compiled = CreateCompiled((_expression, isHtml));

        compiled = Cache.GetOrAdd((_expression, isHtml), CreateCompiled);
        if (Cache.Count > MaxCachedExpressionCount)
        {
            Cache.Clear();
        }

        return compiled;
    }

    private static CompiledXPathExpression CreateCompiled((string Expression, bool Html) key)
    {
        try
        {
            // The constructor compiles the expression for the XML documents first: its syntax is checked before it is rewritten
            var rewritten = XPathExpressionRewriter.RewriteWithNamespaces(key.Expression, key.Html, replaceConstants: true);
            var expression = key.Html ? null : ClrXPathExpression.Compile(key.Expression);
            if (expression is null || rewritten.Expression != key.Expression)
            {
                expression = ClrXPathExpression.Compile(rewritten.Expression);
            }

            return new CompiledXPathExpression(expression, rewritten.HtmlPrefix, rewritten.FunctionPrefix, [.. rewritten.Constants.Select(ClrXPathExpression.Compile)]);
        }
        catch (XPathException ex)
        {
            throw DomException.Syntax($"'{key.Expression}' is not a valid XPath expression: {ex.Message}");
        }
    }

    /// <summary>Compiles the expression (rewritten for HTML documents) and binds the namespace resolver.</summary>
    private ClrXPathExpression Compile(bool isHtml)
    {
        var compiled = GetCompiled(isHtml);
        var clone = compiled.Expression.Clone();
        try
        {
            var context = new DomXsltContext(_resolver, compiled.HtmlPrefix, compiled.FunctionPrefix);
            if (compiled.Constants.Length > 0)
            {
                var constants = Array.ConvertAll(compiled.Constants, constant => constant.Clone());
                context.Constants = new XPathConstants(constants);
                foreach (var constant in constants)
                {
                    constant.SetContext(context);
                }
            }

            clone.SetContext(context);
        }
        catch (Exception ex)
        {
            RethrowResolverOrDomException(ex);
            throw;
        }

        return clone;
    }

    /// <summary>Rethrows the DOM exception reported by the XSLT context (System.Xml.XPath may have wrapped it).</summary>
    private static void RethrowResolverOrDomException(Exception exception)
    {
        if (GetDomException(exception) is { } domException)
            throw domException;
    }

    private static DomException? GetDomException(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is XPathDomException xpathDomException)
                return xpathDomException.DomException;

            if (current is DomException domException)
                return domException;
        }

        return null;
    }

    /// <summary>https://www.w3.org/TR/DOM-Level-3-XPath/xpath.html#XPathExpression-evaluate</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathexpression-evaluate"/>
    [IdlMember("evaluate", "https://dom.spec.whatwg.org/#dom-xpathexpression-evaluate")]
    public XPathResult Evaluate(Node contextNode, ushort type = XPathResult.AnyType, XPathResult? result = null)
    {
        ArgumentNullException.ThrowIfNull(contextNode);
        _ = result; // A new result is always created

        if (contextNode is DocumentType)
            throw DomException.NotSupported("The context node cannot be a document type");

        if (type > XPathResult.FirstOrderedNodeType)
            throw DomException.NotSupported($"The result type {type} is not supported");

        var document = contextNode as Document ?? contextNode.NodeDocument;
        var expression = Compile(document.IsHtmlDocument);
        try
        {
            // The node-sets are evaluated lazily: the errors of the steps (e.g. "0/p", a path from a number) are reported
            // while the nodes of the result are collected. An evaluation run by a script stops when the script engine
            // interrupts the script (e.g. its timeout): the cost of an expression can be exponential in its length.
            var counter = RunningScript.InterruptCheck is { } checkInterrupt ? new XPathNavigationCounter(checkInterrupt, static length => RunningScript.EnsureCanAllocate(length * sizeof(char))) : null;
            var value = new DomXPathNavigator(contextNode, stripper: null, counter).Evaluate(expression);
            return CreateResult(value, type, contextNode);
        }
        catch (Exception ex)
        {
            RethrowResolverOrDomException(ex);

            // System.Xml.XPath wraps the exceptions of the functions, e.g. the interruption of the script
            // or their own errors: the innermost one is the error of the expression
            if (ex is not XPathException xpathException)
                throw;

            xpathException = GetInnermostError(xpathException);
            if (xpathException.InnerException is { } innerException)
                ExceptionDispatchInfo.Throw(innerException);

            throw new TypeErrorException(xpathException.Message, ex);
        }
    }

    /// <summary>
    /// Returns the innermost of the nested errors of System.Xml.XPath: the outer ones say that a function failed, with the name of the
    /// function, which the expression of the page may not contain (see <see cref="XPathExpressionRewriter"/>).
    /// </summary>
    internal static XPathException GetInnermostError(XPathException exception)
    {
        while (exception.InnerException is XPathException inner)
        {
            exception = inner;
        }

        return exception;
    }

    private static XPathResult CreateResult(object value, ushort type, Node contextNode)
    {
        if (type == XPathResult.AnyType)
        {
            type = value switch
            {
                double => XPathResult.NumberType,
                string => XPathResult.StringType,
                bool => XPathResult.BooleanType,
                _ => XPathResult.UnorderedNodeIteratorType,
            };
        }

        switch (type)
        {
            case XPathResult.NumberType:
                return new XPathResult(type, value switch
                {
                    double number => number,
                    string s => XmlConvertToNumber(s),
                    bool b => b ? 1d : 0d,
                    XPathNodeIterator iterator => XmlConvertToNumber(GetFirstNodeStringValue(iterator)),
                    _ => double.NaN,
                });

            case XPathResult.StringType:
                return new XPathResult(type, value switch
                {
                    double number => NumberToString(number),
                    string s => s,
                    bool b => b ? "true" : "false",
                    XPathNodeIterator iterator => GetFirstNodeStringValue(iterator),
                    _ => "",
                });

            case XPathResult.BooleanType:
                return new XPathResult(type, value switch
                {
                    double number => number != 0 && !double.IsNaN(number),
                    string s => s.Length > 0,
                    bool b => b,
                    XPathNodeIterator iterator => iterator.MoveNext(),
                    _ => false,
                });

            default:
                if (value is not XPathNodeIterator nodeIterator)
                    throw new TypeErrorException("The result of the expression is not a node-set");

                var nodes = type is XPathResult.AnyUnorderedNodeType or XPathResult.FirstOrderedNodeType
                    ? CollectSingleNode(nodeIterator)
                    : CollectNodes(nodeIterator);

                return new XPathResult(type, nodes, contextNode);
        }
    }

    /// <summary>Returns the DOM nodes of the node-set in XPath iterator order (namespace nodes are not DOM nodes).</summary>
    private static XPathNodeList CollectNodes(XPathNodeIterator iterator)
    {
        // The nodes are stored in chunks smaller than the large object heap threshold, so large results do not cause
        // gen2 collections. The first chunk is collected in a pooled buffer and copied to an array of the exact size.
        var buffer = ArrayPool<Node>.Shared.Rent(XPathNodeList.ChunkSize);
        var count = 0;
        Node[][]? chunks = null;
        var chunkCount = 0;
        Node[]? currentChunk = null;
        var currentChunkCount = 0;
        try
        {
            while (iterator.MoveNext())
            {
                if (iterator.Current is DomXPathNavigator { CurrentNode: { } node })
                {
                    if (currentChunk is null)
                    {
                        if (count < XPathNodeList.ChunkSize)
                        {
                            buffer[count++] = node;
                            continue;
                        }

                        chunks = new Node[4][];
                        chunks[0] = buffer.AsSpan(0, XPathNodeList.ChunkSize).ToArray();
                        chunkCount = 1;
                        currentChunk = new Node[XPathNodeList.ChunkSize];
                        currentChunkCount = 0;
                    }
                    else if (currentChunkCount == XPathNodeList.ChunkSize)
                    {
                        if (chunkCount == chunks!.Length)
                        {
                            Array.Resize(ref chunks, chunkCount * 2);
                        }

                        chunks[chunkCount++] = currentChunk;
                        currentChunk = new Node[XPathNodeList.ChunkSize];
                        currentChunkCount = 0;
                    }

                    currentChunk[currentChunkCount++] = node;
                    count++;
                }
            }

            if (currentChunk is null)
                return new XPathNodeList(count is 0 ? [] : buffer.AsSpan(0, count).ToArray());

            if (chunkCount == chunks!.Length)
            {
                Array.Resize(ref chunks, chunkCount + 1);
            }

            chunks[chunkCount++] = currentChunk;
            return new XPathNodeList(chunks, count);
        }
        finally
        {
            buffer.AsSpan(0, Math.Min(count, XPathNodeList.ChunkSize)).Clear();
            ArrayPool<Node>.Shared.Return(buffer);
        }
    }

    private static XPathNodeList CollectSingleNode(XPathNodeIterator iterator)
    {
        while (iterator.MoveNext())
        {
            if (iterator.Current is DomXPathNavigator { CurrentNode: { } node })
                return new XPathNodeList(node);
        }

        return default;
    }

    private static string GetFirstNodeStringValue(XPathNodeIterator iterator)
    {
        // The string-value of the node-set is the string-value of its first node in document order
        while (iterator.MoveNext())
        {
            return iterator.Current!.Value;
        }

        return "";
    }

    /// <summary>https://www.w3.org/TR/xpath-10/#function-number</summary>
    private static double XmlConvertToNumber(string value)
    {
        var trimmed = value.AsSpan().Trim(" \t\r\n");
        if (trimmed.Length == 0)
            return double.NaN;

        // Number ::= Digits ('.' Digits?)? | '.' Digits, with an optional leading minus sign
        var digits = trimmed[0] == '-' ? trimmed[1..] : trimmed;
        if (digits.Length == 0 || digits.IndexOfAnyExcept(NumberChars) >= 0 || digits.Count('.') > 1 || digits is ".")
            return double.NaN;

        return double.Parse(trimmed, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>https://www.w3.org/TR/xpath-10/#function-string (numbers)</summary>
    private static string NumberToString(double number)
    {
        if (double.IsNaN(number))
            return "NaN";

        if (double.IsPositiveInfinity(number))
            return "Infinity";

        if (double.IsNegativeInfinity(number))
            return "-Infinity";

        if (number == 0)
            return "0";

        // The shortest round-trippable representation, without the exponent notation
        var text = number.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var exponentIndex = text.IndexOf('E', StringComparison.Ordinal);
        if (exponentIndex < 0)
            return text;

        var negative = text[0] == '-';
        var mantissa = text.AsSpan(negative ? 1 : 0, exponentIndex - (negative ? 1 : 0));
        var exponent = int.Parse(text.AsSpan(exponentIndex + 1), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture);
        var pointIndex = mantissa.IndexOf('.');
        var digits = pointIndex < 0 ? mantissa.ToString() : string.Concat(mantissa[..pointIndex], mantissa[(pointIndex + 1)..]);
        var integerDigitCount = (pointIndex < 0 ? mantissa.Length : pointIndex) + exponent;

        var builder = new System.Text.StringBuilder(digits.Length + Math.Abs(exponent) + 3);
        if (negative)
        {
            builder.Append('-');
        }

        if (integerDigitCount <= 0)
        {
            builder.Append("0.").Append('0', -integerDigitCount).Append(digits);
        }
        else if (integerDigitCount >= digits.Length)
        {
            builder.Append(digits).Append('0', integerDigitCount - digits.Length);
        }
        else
        {
            builder.Append(digits, 0, integerDigitCount).Append('.').Append(digits, integerDigitCount, digits.Length - integerDigitCount);
        }

        return builder.ToString();
    }
}

/// <summary>https://dom.spec.whatwg.org/#interface-xpathevaluator</summary>
/// <seealso href="https://dom.spec.whatwg.org/#xpathevaluator"/>
[IdlInterface("XPathEvaluator", "https://dom.spec.whatwg.org/#xpathevaluator")]
public sealed class XPathEvaluator
{
    /// <summary>Creates an evaluator.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluator-xpathevaluator"/>
    [IdlMember("constructor", "https://dom.spec.whatwg.org/#dom-xpathevaluator-xpathevaluator")]
    public XPathEvaluator()
    {
    }

    /// <summary>Compiles the XPath expression, using the optional resolver for its namespace prefixes.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-createexpression"/>
    [IdlMember("createExpression", "https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-createexpression")]
    public XPathExpression CreateExpression(string expression, IXPathNSResolver? resolver = null) => XPathEvaluatorBase.CreateExpression(expression, resolver);

    /// <summary>Returns a namespace resolver for the given node, which is the node itself.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-creatensresolver"/>
    [IdlMember("createNSResolver", "https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-creatensresolver")]
    public Node CreateNSResolver(Node nodeResolver) => XPathEvaluatorBase.CreateNSResolver(nodeResolver);

    /// <summary>
    /// Evaluates the XPath expression against the context node and returns the result, of the requested type.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-evaluate"/>
    [IdlMember("evaluate", "https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-evaluate")]
    public XPathResult Evaluate(string expression, Node contextNode, IXPathNSResolver? resolver = null, ushort type = XPathResult.AnyType, XPathResult? result = null) =>
        XPathEvaluatorBase.Evaluate(expression, contextNode, resolver, type, result);
}

/// <summary>The steps of the XPathEvaluatorBase mixin (https://dom.spec.whatwg.org/#mixin-xpathevaluatorbase).</summary>
internal static class XPathEvaluatorBase
{
    public static XPathExpression CreateExpression(string expression, IXPathNSResolver? resolver)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return new XPathExpression(expression, resolver);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-creatensresolver: returns the node (nodes are namespace resolvers).</summary>
    public static Node CreateNSResolver(Node nodeResolver)
    {
        ArgumentNullException.ThrowIfNull(nodeResolver);
        return nodeResolver;
    }

    public static XPathResult Evaluate(string expression, Node contextNode, IXPathNSResolver? resolver, ushort type, XPathResult? result)
    {
        var compiled = CreateExpression(expression, resolver);
        return compiled.Evaluate(contextNode, type, result);
    }
}

public partial class Document
{
    /// <summary>Compiles the XPath expression, using the optional resolver for its namespace prefixes.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-createexpression"/>
    [IdlMember("createExpression", "https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-createexpression")]
    public XPathExpression CreateExpression(string expression, IXPathNSResolver? resolver = null) => XPathEvaluatorBase.CreateExpression(expression, resolver);

    /// <summary>Returns a namespace resolver for the given node, which is the node itself.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-creatensresolver"/>
    [IdlMember("createNSResolver", "https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-creatensresolver")]
    public Node CreateNSResolver(Node nodeResolver) => XPathEvaluatorBase.CreateNSResolver(nodeResolver);

    /// <summary>
    /// Evaluates the XPath expression against the context node and returns the result, of the requested type.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-evaluate"/>
    [IdlMember("evaluate", "https://dom.spec.whatwg.org/#dom-xpathevaluatorbase-evaluate")]
    public XPathResult Evaluate(string expression, Node contextNode, IXPathNSResolver? resolver = null, ushort type = XPathResult.AnyType, XPathResult? result = null) =>
        XPathEvaluatorBase.Evaluate(expression, contextNode, resolver, type, result);
}
