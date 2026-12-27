using System.Xml.Linq;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// A packet of an XFA form (XML Forms Architecture 3.3, the XDP format): the <c>template</c>, <c>datasets</c>,
/// <c>config</c>, ... element of the XDP document. <see cref="PdfXfaForm.Packets"/> lists them.
/// </summary>
/// <remarks>
/// When <c>/XFA</c> is an array, each packet is a stream of its own, and the <c>preamble</c> and <c>postamble</c> packets
/// hold the start and the end tags of the XDP document: they are not XML documents. When <c>/XFA</c> is one stream, each
/// packet is an element of the XDP document, and saving a packet writes the whole stream again.
/// </remarks>
public sealed class PdfXfaPacket
{
    private readonly PdfXfaForm _form;
    private readonly PdfXfaPacketSource _source;
    private readonly PdfStream? _stream;
    private readonly int _elementIndex;
    private long _chargedLength;

    internal PdfXfaPacket(PdfXfaForm form, PdfXfaPacketSource source, string name, PdfStream stream)
    {
        _form = form;
        _source = source;
        Name = name;
        _stream = stream;
        _elementIndex = -1;
    }

    internal PdfXfaPacket(PdfXfaForm form, PdfXfaPacketSource source, string name, int elementIndex)
    {
        _form = form;
        _source = source;
        Name = name;
        _elementIndex = elementIndex;
    }

    /// <summary>Gets the name of the packet: the name of the array entry, or the local name of the element in the XDP document.</summary>
    public string Name { get; }

    /// <summary>Reads the packet as an XML document. Each call reads it again: the document returned is a copy.</summary>
    /// <returns>The document, whose root is the element of the packet.</returns>
    /// <exception cref="InvalidPdfContentException">The packet is not a well-formed XML document.</exception>
    /// <exception cref="PdfException">The stream cannot be decoded.</exception>
    /// <remarks>
    /// Document type definitions are not processed: a packet that has one is rejected. The packets of the same list
    /// (<see cref="PdfXfaForm.Packets"/>) are together at most as long as <see cref="PdfReadOptions.MaxDecodedStreamLength"/>:
    /// several of them can be the same stream.
    /// </remarks>
    public XDocument Load()
    {
        if (_stream is not null)
            return PdfXfaXml.Load(_source.GetDecodedData(_stream, ref _chargedLength));

        var xdp = _source.LoadSingleStream(_form);
        var element = PdfXfaForm.GetPacketElement(xdp, _elementIndex) ?? throw new InvalidPdfContentException($"The XFA packet '{Name}' was removed from the XFA stream");
        return new XDocument(PdfXfaXml.Detach(element));
    }

    /// <summary>Writes the packet: the stream of the packet, or the XDP stream with the element of the packet replaced.</summary>
    /// <param name="document">The document of the packet.</param>
    /// <exception cref="ArgumentException">The document has no root element.</exception>
    /// <exception cref="InvalidPdfContentException">The XDP stream that holds the packet is not a well-formed XML document.</exception>
    public void Save(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Root is null)
            throw new ArgumentException("The document has no root element", nameof(document));

        if (_stream is not null)
        {
            _stream.SetData(PdfXfaXml.Serialize(document));
            return;
        }

        var xdp = _form.LoadSingleStream();
        var element = PdfXfaForm.GetPacketElement(xdp, _elementIndex) ?? throw new InvalidPdfContentException($"The XFA packet '{Name}' was removed from the XFA stream");
        element.ReplaceWith(new XElement(document.Root));
        _form.SaveSingleStream(xdp);
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}
