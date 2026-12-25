using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>
/// Reads the XML of a packet of the file (XMP, XFA) and rejects the elements nested deeper than a limit. The methods of
/// <see cref="XElement"/> that copy an element or get its text are recursive: a small packet, which compresses well,
/// would otherwise overflow the stack, which ends the process.
/// </summary>
internal sealed class DepthLimitedXmlReader : XmlReader
{
    private readonly XmlReader _reader;
    private readonly int _maxDepth;

    private DepthLimitedXmlReader(XmlReader reader, int maxDepth)
    {
        _reader = reader;
        _maxDepth = maxDepth;
    }

    /// <summary>Loads a document whose elements are nested at most <paramref name="maxDepth"/> levels deep.</summary>
    /// <exception cref="XmlException">The document is not well-formed, or its elements are nested deeper than the limit.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The reader belongs to the caller")]
    public static XDocument Load(XmlReader reader, int maxDepth, LoadOptions options = LoadOptions.None) => XDocument.Load(new DepthLimitedXmlReader(reader, maxDepth), options);

    public override int AttributeCount => _reader.AttributeCount;

    public override string BaseURI => _reader.BaseURI;

    public override bool CanResolveEntity => _reader.CanResolveEntity;

    public override int Depth => _reader.Depth;

    public override bool EOF => _reader.EOF;

    public override bool IsEmptyElement => _reader.IsEmptyElement;

    public override string LocalName => _reader.LocalName;

    public override string NamespaceURI => _reader.NamespaceURI;

    public override XmlNameTable NameTable => _reader.NameTable;

    public override XmlNodeType NodeType => _reader.NodeType;

    public override string Prefix => _reader.Prefix;

    public override ReadState ReadState => _reader.ReadState;

    public override XmlReaderSettings? Settings => _reader.Settings;

    public override string Value => _reader.Value;

    public override string GetAttribute(int i) => _reader.GetAttribute(i);

    public override string? GetAttribute(string name) => _reader.GetAttribute(name);

    public override string? GetAttribute(string name, string? namespaceURI) => _reader.GetAttribute(name, namespaceURI);

    public override string? LookupNamespace(string prefix) => _reader.LookupNamespace(prefix);

    public override bool MoveToAttribute(string name) => _reader.MoveToAttribute(name);

    public override bool MoveToAttribute(string name, string? ns) => _reader.MoveToAttribute(name, ns);

    public override bool MoveToElement() => _reader.MoveToElement();

    public override bool MoveToFirstAttribute() => _reader.MoveToFirstAttribute();

    public override bool MoveToNextAttribute() => _reader.MoveToNextAttribute();

    public override bool Read()
    {
        if (!_reader.Read())
            return false;

        if (_reader.NodeType is XmlNodeType.Element && _reader.Depth >= _maxDepth)
            throw new XmlException(string.Create(CultureInfo.InvariantCulture, $"The elements are nested more than {_maxDepth} levels deep"));

        return true;
    }

    public override bool ReadAttributeValue() => _reader.ReadAttributeValue();

    public override void ResolveEntity() => _reader.ResolveEntity();
}
