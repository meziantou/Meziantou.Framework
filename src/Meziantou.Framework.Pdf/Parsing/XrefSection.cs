using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>A cross-reference section and its trailer: a table (7.5.4) or a stream (7.5.8).</summary>
internal sealed class XrefSection(XrefSectionEntries entries, PdfDictionary trailer, bool isStream)
{
    public XrefSectionEntries Entries { get; } = entries;

    /// <summary>Gets the entries of the cross-reference stream of a table of a hybrid file (<c>/XRefStm</c>, 7.5.8.4): they replace the free entries of the table.</summary>
    public XrefSectionEntries? HybridEntries { get; init; }

    public PdfDictionary Trailer { get; } = trailer;

    public bool IsStream { get; } = isStream;

    /// <summary>Gets a value indicating whether the trailer of the table cannot be read: <see cref="Trailer"/> is empty, and only the entries of the table are kept.</summary>
    public bool IsTrailerDamaged { get; init; }
}
