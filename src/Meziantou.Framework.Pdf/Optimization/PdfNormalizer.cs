using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Optimization;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Removes from a document the values that a producer changes each time it writes the same document: the identifiers,
/// the dates, the name and version of the producer, and the random tags of the font subsets. Two files that differ only by
/// these values give the same bytes once normalized and saved, for instance to compare or to hash the files another
/// library generates.
/// </summary>
/// <remarks>
/// <para>
/// The changes are made to the document model: save the document in full to write them. The documents this library
/// creates do not need it, as a save writes none of these values by itself.
/// </para>
/// <para>
/// What the pages show does not change, and neither do the other values, such as the title and the author. The data of the
/// other streams is kept as it is: a producer that compresses its streams another way, or that gives a random name to the
/// font inside a font file, still gives other bytes.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs" ref:region="Pdf_NormalizeDocument" ref:dedent="true">
/// var first = PdfDocument.Open(firstFile);
/// var changes = PdfNormalizer.Normalize(first); // what was removed or replaced, such as /ID and /CreationDate
/// var firstBytes = first.ToByteArray();
///
/// // The same document, generated later: it has other dates and identifiers
/// var second = PdfDocument.Open(secondFile);
/// PdfNormalizer.Normalize(second);
/// var secondBytes = second.ToByteArray();
/// Assert.Equal(firstBytes, secondBytes);
/// </code>
/// </example>
public static class PdfNormalizer
{
    private const int SubsetTagLength = 6;

    private static readonly PdfName LastModifiedName = PdfName.Create("LastModified");
    private static readonly PdfName ModifiedName = PdfName.Create("M");
    private static readonly PdfName AnnotName = PdfName.Create("Annot");
    private static readonly PdfName XmlName = PdfName.Create("XML");
    private static readonly PdfName[] DateNames = [PdfNames.CreationDate, PdfNames.ModDate, LastModifiedName];
    private static readonly PdfName[] FontNames = [PdfNames.BaseFont, PdfNames.FontName];

    /// <summary>Normalizes a document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="options">The options, or <see langword="null"/> for the default options.</param>
    /// <returns>
    /// The values that were removed or replaced. A document normalized, saved and read again only has its new
    /// <see cref="PdfNormalizationChangeKind.FileIdentifier"/>, which depends on its content.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The document is encrypted (the encryption uses random keys: set <see cref="PdfDocument.Encryption"/> to
    /// <see langword="null"/> first), or it has signatures and <see cref="PdfNormalizationOptions.AllowSignatureInvalidation"/>
    /// is <see langword="false"/>.
    /// </exception>
    /// <exception cref="PdfException">The document cannot be read.</exception>
    public static IReadOnlyList<PdfNormalizationChange> Normalize(PdfDocument document, PdfNormalizationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Encryption is not null)
            throw new InvalidOperationException($"The document is encrypted with random keys, so each save gives other bytes. Set {nameof(PdfDocument)}.{nameof(PdfDocument.Encryption)} to null to save it without encryption.");

        if (options is not { AllowSignatureInvalidation: true } && PdfOptimizer.HasSignatures(document))
            throw new InvalidOperationException($"The document is signed, and normalizing it changes it: the signatures would no longer be valid. Set {nameof(PdfNormalizationOptions.AllowSignatureInvalidation)} to normalize it anyway.");

        var changes = new List<PdfNormalizationChange>();
        if (document.Trailer.Remove(PdfNames.ID))
        {
            changes.Add(new PdfNormalizationChange(PdfNormalizationChangeKind.FileIdentifier, "/ID", "Removed the identifier of the file"));
        }

        NormalizeInformation(document, changes);

        var graph = ObjectGraph.Build(document);
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dictionary in graph.Dictionaries)
        {
            NormalizeDates(dictionary, changes);
            NormalizeFontNames(dictionary, tags, changes);
        }

        var documentMetadata = document.Catalog.Get<PdfStream>(PdfNames.Metadata);
        foreach (var (stream, _) in graph.Streams)
        {
            if (ReferenceEquals(stream, documentMetadata) || (stream.Dictionary.GetName(PdfNames.Type) == PdfNames.Metadata && stream.Dictionary.GetName(PdfNames.Subtype) == XmlName))
            {
                NormalizeMetadata(stream, changes);
            }
        }

        return changes;
    }

    /// <summary>Removes the entries of the document information, which are all optional (14.3.3).</summary>
    private static void NormalizeInformation(PdfDocument document, List<PdfNormalizationChange> changes)
    {
        var information = document.Information;
        var dictionary = information.Dictionary;
        Report(PdfNames.CreationDate, PdfNormalizationChangeKind.Date);
        Report(PdfNames.ModDate, PdfNormalizationChangeKind.Date);
        Report(PdfNames.Producer, PdfNormalizationChangeKind.Producer);

        // Set even when the entry is missing: a PDF/A save must not take the value from elsewhere
        information.CreationDate = null;
        information.ModificationDate = null;
        information.Producer = null;

        void Report(PdfName key, PdfNormalizationChangeKind kind)
        {
            if (dictionary?.ContainsKey(key) is true)
            {
                changes.Add(new PdfNormalizationChange(kind, "/" + key.Value, $"Removed /{key.Value} from the document information"));
            }
        }
    }

    /// <summary>
    /// Replaces the dates of an object: those of the embedded files (7.11.4.1), of the annotations (12.5.2) and of the
    /// private data of the applications (14.5). Some are required, by ISO 32000-2 or by PDF/A-3, so they are not removed.
    /// </summary>
    private static void NormalizeDates(PdfDictionary dictionary, List<PdfNormalizationChange> changes)
    {
        foreach (var name in DateNames)
        {
            NormalizeDate(dictionary, name, changes);
        }

        // A signature dictionary also has an /M entry: only the one of an annotation, whose /Type is optional, is a date of the file
        if (dictionary.ContainsKey(ModifiedName) && (dictionary.GetName(PdfNames.Type) == AnnotName || (dictionary.ContainsKey(PdfNames.Rect) && dictionary.ContainsKey(PdfNames.Subtype))))
        {
            NormalizeDate(dictionary, ModifiedName, changes);
        }
    }

    private static void NormalizeDate(PdfDictionary dictionary, PdfName key, List<PdfNormalizationChange> changes)
    {
        if (dictionary.GetResolved(key) is not PdfString value || value.Span.SequenceEqual("D:19700101000000Z"u8))
            return;

        dictionary[key] = PdfString.FromText("D:19700101000000Z");
        changes.Add(new PdfNormalizationChange(PdfNormalizationChangeKind.Date, "/" + key.Value, $"Replaced the date /{key.Value} of an object with 1970-01-01"));
    }

    /// <summary>Replaces the tag of the name of a subset (9.9.2), which a font and its descriptor both have.</summary>
    private static void NormalizeFontNames(PdfDictionary dictionary, Dictionary<string, string> tags, List<PdfNormalizationChange> changes)
    {
        foreach (var key in FontNames)
        {
            if (dictionary.GetResolved(key) is not PdfName { Value: var name } || !HasSubsetTag(name))
                continue;

            var tag = name[..SubsetTagLength];
            if (!tags.TryGetValue(tag, out var newTag))
            {
                newTag = CreateSubsetTag(tags.Count);
                tags.Add(tag, newTag);
                if (tag != newTag)
                {
                    changes.Add(new PdfNormalizationChange(PdfNormalizationChangeKind.FontSubsetTag, tag, $"Replaced the tag {tag} of a font subset with {newTag}"));
                }
            }

            if (tag != newTag)
            {
                dictionary[key] = PdfName.Create(newTag + name[SubsetTagLength..]);
            }
        }
    }

    private static bool HasSubsetTag(string name) => name.Length > SubsetTagLength && name[SubsetTagLength] == '+' && !name.AsSpan(0, SubsetTagLength).ContainsAnyExceptInRange('A', 'Z');

    private static string CreateSubsetTag(int index)
    {
        Span<char> tag = stackalloc char[SubsetTagLength];
        for (var i = tag.Length - 1; i >= 0; i--)
        {
            tag[i] = (char)('A' + (index % 26));
            index /= 26;
        }

        return new string(tag);
    }

    /// <summary>Normalizes an XMP metadata stream (14.3.2). A stream that is not a well-formed packet is kept.</summary>
    private static void NormalizeMetadata(PdfStream stream, List<PdfNormalizationChange> changes)
    {
        byte[] packet;
        try
        {
            packet = stream.GetDecodedData();
        }
        catch (PdfException)
        {
            return;
        }

        if (XmpNormalizer.Normalize(packet, out var removed) is not { } normalized)
            return;

        var isUpdated = PdfDocument.UpdateMetadataStream(stream, normalized);
        foreach (var (kind, name) in removed)
        {
            changes.Add(new PdfNormalizationChange(kind, name, $"Removed {name} from the XMP metadata"));
        }

        if (isUpdated && removed.Count == 0)
        {
            changes.Add(new PdfNormalizationChange(PdfNormalizationChangeKind.XmpSerialization, "/Metadata", "Wrote the XMP metadata again, without indentation differences, padding or compression"));
        }
    }
}
