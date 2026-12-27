using System.Linq.Expressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>The state that the XML methods of a statement share: the token of the query, and the size of the nodes they copied.</summary>
internal sealed class XmlMethodContext(CancellationToken cancellationToken)
{
    /// <summary>
    /// How many times a method can copy the text of its document without counting it. A node contains the text of its
    /// descendants, so a method that selects all the levels of a document copies it once per level.
    /// </summary>
    private const int UncountedCopies = 16;

    /// <summary>The number of characters that the methods of a statement can copy, in addition to <see cref="UncountedCopies"/>.</summary>
    private const long MaxCopiedLength = 64 * 1024 * 1024;

    private static readonly XmlWriterSettings WriterSettings = new()
    {
        OmitXmlDeclaration = true,
        ConformanceLevel = ConformanceLevel.Auto,

        // As SQL Server, keep the carriage returns: the parser replaces them with line feeds unless they are entities
        NewLineHandling = NewLineHandling.Entitize,
    };

    private long _copiedLength;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Creates an expression that reads the context from a captured object, for the reason given by <see cref="SqlFunctions.CaptureCancellationToken"/>.</summary>
    [RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
    public Expression Capture() => Expression.Property(Expression.Constant(new CapturedXmlMethodContext(this)), nameof(CapturedXmlMethodContext.Context));

    /// <summary>Gets the text of the nodes selected by a method in a document.</summary>
    /// <param name="nodes">The selected nodes.</param>
    /// <param name="documentLength">The number of characters of the document.</param>
    /// <exception cref="TdsQueryEngineException">The nodes are too large.</exception>
    public IEnumerable<string> GetXml(XPathNodeIterator nodes, int documentLength)
    {
        var uncountedLength = (long)documentLength * UncountedCopies;
        while (nodes.MoveNext())
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (nodes.Current is not { } node)
            {
                continue;
            }

            var xml = GetXml(node);
            uncountedLength -= xml.Length;
            if (uncountedLength < 0)
            {
                if (Interlocked.Add(ref _copiedLength, -uncountedLength) > MaxCopiedLength)
                {
                    throw new TdsQueryEngineException("The nodes selected by the XML methods are too large. Select fewer nested nodes.");
                }

                uncountedLength = 0;
            }

            yield return xml;
        }
    }

    /// <summary>Gets the text of a node, without the indentation that <see cref="XPathNavigator.OuterXml"/> adds.</summary>
    public static string GetXml(XPathNavigator node)
    {
        if (node.NodeType is XPathNodeType.Attribute or XPathNodeType.Namespace)
        {
            // An XmlWriter cannot write an attribute without its element
            return node.OuterXml;
        }

        using var result = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = XmlWriter.Create(result, WriterSettings))
        {
            if (node.UnderlyingObject is XElement element)
            {
                // The time that a navigator takes to write a node also depends on its depth
                element.WriteTo(writer);
            }
            else
            {
                node.WriteSubtree(writer);
            }
        }

        return result.ToString();
    }

    private sealed class CapturedXmlMethodContext(XmlMethodContext context)
    {
        public XmlMethodContext Context { get; } = context;
    }
}
