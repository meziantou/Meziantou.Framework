using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    /// <summary>
    /// The input is a PDF file. Two copies of its document that get different identifiers, dates, producers, XMP
    /// identifiers and subset tags give the same bytes once normalized. The file saved has the same pages, and nothing
    /// left to normalize but its identifier.
    /// </summary>
    [FuzzTarget("pdf-normalizer", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetNormalizerSeeds))]
    [FuzzDictionary(nameof(NormalizerTokens))]
    internal static void Normalizer(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        try
        {
            var pageCount = PdfDocument.Open(file, ReadOptions).Pages.Count;
            if (GetNormalized(file, variant: 1) is not { } first || GetNormalized(file, variant: 2) is not { } second)
                return;

            FuzzAssert.True(first.AsSpan().SequenceEqual(second), "Two copies of a document differ once they are normalized");

            var read = PdfDocument.Open(first, ReadOptions);
            FuzzAssert.False(read.IsRepaired, "The normalized document is repaired when it is read");
            FuzzAssert.Equal(pageCount, read.Pages.Count, "The normalization changed the number of pages");
            var changes = PdfNormalizer.Normalize(read, new PdfNormalizationOptions { AllowSignatureInvalidation = true });
            FuzzAssert.True(changes.All(change => change.Kind == PdfNormalizationChangeKind.FileIdentifier), $"The normalizer left something to change: {string.Join(", ", changes)}");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no object can be added
        }
    }

    /// <summary>
    /// The input is the text of an XMP packet. The packet normalized is well-formed, has none of the properties removed, and
    /// is a fixed point of the normalization.
    /// </summary>
    [FuzzTarget("pdf-normalizer-xmp", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetNormalizerXmpSeeds))]
    [FuzzDictionary(nameof(NormalizerXmpTokens))]
    internal static void NormalizerXmp(string text)
    {
        if (XmpNormalizer.Normalize(Encoding.UTF8.GetBytes(text), out _) is not { } packet)
            return;

        var again = XmpNormalizer.Normalize(packet, out var removed);
        FuzzAssert.True(again is not null, "The packet normalized is not well-formed");
        FuzzAssert.True(removed.Count == 0, $"The packet normalized has properties to remove: {string.Join(", ", removed)}");
        FuzzAssert.Equal(Encoding.UTF8.GetString(packet), Encoding.UTF8.GetString(again), "The normalization of a packet is not stable");
    }

    private static byte[]? GetNormalized(byte[] file, int variant)
    {
        var document = PdfDocument.Open(file, ReadOptions);
        document.Encryption = null;

        // The names of the fonts first: the other objects can be shared with them in a malformed file
        foreach (var reference in document.Objects.GetReferences())
        {
            if (reference.Resolve() is not PdfDictionary dictionary)
                continue;

            foreach (var key in new[] { PdfNames.BaseFont, PdfNames.FontName })
            {
                if (dictionary[key] is PdfName { Value: [_, _, _, _, _, _, '+', ..] and var name } && name.AsSpan(0, 6).IndexOfAnyExceptInRange('A', 'Z') < 0)
                {
                    dictionary[key] = PdfName.Create(string.Concat(name[..6].Select(c => (char)('A' + ((c - 'A' + variant) % 26)))) + name[6..]);
                }
            }
        }

        var date = new DateTimeOffset(2026, variant, variant, 0, 0, 0, TimeSpan.FromHours(variant - 1));
        document.Trailer[PdfNames.ID] = new PdfArray(PdfString.FromText("id" + variant), PdfString.FromText("id"));
        document.Information.CreationDate = date;
        document.Information.ModificationDate = date;
        document.Information.Producer = new string('p', variant);

        // An XMP packet that both copies have, whatever the file has
        document.RemoveXmpMetadata();
        document.SetXmpMetadata(Encoding.UTF8.GetBytes($"""
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="uuid:{variant}" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/" xmp:ModifyDate="{variant}">{new string(' ', variant)}<xmpMM:InstanceID>{variant}</xmpMM:InstanceID></rdf:Description></rdf:RDF>
            """));

        // The entries of a malformed file can be the same object: the values written above can then be elsewhere
        if (document.Information.Dictionary is not { } information || ReferenceEquals(information, document.Catalog))
            return null;

        PdfNormalizer.Normalize(document, new PdfNormalizationOptions { AllowSignatureInvalidation = true });
        return document.ToByteArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNormalizerSeeds()
    {
        foreach (var seed in GetPdfSeeds())
        {
            yield return seed;
        }

        yield return ("volatile-values", Encoding.Latin1.GetBytes("""
            %PDF-1.7
            1 0 obj
            << /Type /Catalog /Pages 2 0 R /AF [7 0 R] >>
            endobj
            2 0 obj
            << /Type /Pages /Kids [3 0 R] /Count 1 >>
            endobj
            3 0 obj
            << /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /LastModified (D:20260101000000Z) /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Annots [<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /M (D:20260101000000Z) >>] >>
            endobj
            4 0 obj
            << /Type /Font /Subtype /TrueType /BaseFont /IIJUVL+Custom /FontDescriptor 6 0 R >>
            endobj
            5 0 obj
            << /Type /Font /Subtype /Type1 /BaseFont /AAAAAA+Other >>
            endobj
            6 0 obj
            << /Type /FontDescriptor /FontName /IIJUVL+Custom /Flags 32 >>
            endobj
            7 0 obj
            << /Type /Filespec /F (a) /EF << /F 8 0 R >> >>
            endobj
            8 0 obj
            << /Type /EmbeddedFile /Params << /ModDate (D:20260101000000Z) >> /Length 1 >>
            stream
            a
            endstream
            endobj
            trailer
            << /Size 9 /Root 1 0 R /ID [<00> <01>] >>
            %%EOF
            """));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNormalizerXmpSeeds()
    {
        yield return FuzzSeed.FromText("elements", """<?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="1"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="uuid:1" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/"><xmp:CreateDate>2026</xmp:CreateDate><dc:date><rdf:Seq><rdf:li>2026</rdf:li></rdf:Seq></dc:date><dc:format>application/pdf</dc:format></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>""");
        yield return FuzzSeed.FromText("attributes", """<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/" xmlns:stEvt="http://ns.adobe.com/xap/1.0/sType/ResourceEvent#" xmpMM:InstanceID="uuid:1"><xmpMM:History><rdf:Seq><rdf:li stEvt:action="saved" stEvt:when="2026"/></rdf:Seq></xmpMM:History></rdf:Description></rdf:RDF>""");
        yield return FuzzSeed.FromText("mixed-content", """<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:a="urn:a"><a:b> text <xmp:CreateDate/> &#13;&#10; <a:c/><![CDATA[ <d> ]]></a:b></rdf:RDF>""");
    }
}
