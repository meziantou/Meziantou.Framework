using System.Xml.Linq;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>What the packets of a list of <see cref="PdfXfaForm.Packets"/> share: the XDP document when <c>/XFA</c> is one stream, and the limit of the data of their streams.</summary>
internal sealed class PdfXfaPacketSource
{
    private long _length;
    private XDocument? _document;
    private PdfStream? _documentStream;
    private int _documentVersion;

    /// <summary>Decodes the stream of a packet.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="chargedLength">The length of the packet that is counted already: a packet that is read again is counted once.</param>
    /// <exception cref="PdfResourceLimitException">The packets are longer than the limit of a stream.</exception>
    public byte[] GetDecodedData(PdfStream stream, ref long chargedLength)
    {
        var data = PdfFilterPipeline.Decode(stream, Math.Max(0, stream.DecodeLimits.MaxDecodedStreamLength - _length + chargedLength));
        _length += data.Length - chargedLength;
        chargedLength = data.Length;
        return data;
    }

    /// <summary>Reads the XDP document, which is not parsed again for each of its packets. It must not be changed.</summary>
    public XDocument LoadSingleStream(PdfXfaForm form)
    {
        var stream = form.GetSingleStream();
        if (_document is null || !ReferenceEquals(stream, _documentStream) || stream.DataVersion != _documentVersion)
        {
            _document = form.LoadSingleStream();
            _documentStream = stream;
            _documentVersion = stream.DataVersion;
        }

        return _document;
    }
}
