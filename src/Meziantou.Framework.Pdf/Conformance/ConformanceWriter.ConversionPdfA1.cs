using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Conformance;

/// <summary>
/// The fixes of the conversion to PDF/A-1 (ISO 19005-1, based on PDF 1.4): the optional content, the transparency that
/// changes nothing on the pages, the 16-bit images and the sRGB profiles of version 4.
/// </summary>
internal static partial class ConformanceWriter
{
    private static readonly PdfName EmbeddedFilesName = PdfName.Create("EmbeddedFiles");
    private static readonly PdfName RelatedFilesName = PdfName.Create("RF");
    private static readonly PdfName OptionalContentName = PdfName.Create("OC");
    private static readonly PdfName BaseStateName = PdfName.Create("BaseState");
    private static readonly PdfName OnName = PdfName.Create("ON");
    private static readonly PdfName OffName = PdfName.Create("OFF");
    private static readonly PdfName VisibilityExpressionName = PdfName.Create("VE");
    private static readonly PdfName CharSetName = PdfName.Create("CharSet");
    private static readonly PdfName CIDSetName = PdfName.Create("CIDSet");

    /// <summary>
    /// Removes the optional content, which PDF/A-1 does not allow (ISO 19005-1, 6.1.13): the <c>OCProperties</c> entry
    /// of the catalog and the <c>OC</c> entries of the objects. A viewer then shows every group, so the optional content
    /// is removed only when every group is visible in the default configuration and no membership dictionary hides
    /// content when they are; otherwise the conversion reports it.
    /// </summary>
    private static void RemoveOptionalContent(PdfDocument document, Action<string> change, List<string> violations)
    {
        if (!document.Catalog.ContainsKey(OCPropertiesName))
            return;

        if (document.Catalog.Get<PdfDictionary>(OCPropertiesName) is { } properties)
        {
            var groups = properties.Get<PdfArray>(OCGsName)?.Select(PdfReference.ResolveIfReference).OfType<PdfDictionary>().ToList() ?? [];
            var configuration = properties.Get<PdfDictionary>(PdfNames.D);
            var on = new HashSet<PdfObject>((configuration?.Get<PdfArray>(OnName) ?? []).Select(PdfReference.ResolveIfReference), ReferenceEqualityComparer.Instance);
            var off = new HashSet<PdfObject>((configuration?.Get<PdfArray>(OffName) ?? []).Select(PdfReference.ResolveIfReference), ReferenceEqualityComparer.Instance);
            var baseStateIsOff = configuration?.GetName(BaseStateName)?.Value == "OFF";
            var hidden = false;
            foreach (var group in groups)
            {
                if (baseStateIsOff ? !on.Contains(group) : off.Contains(group))
                {
                    violations.Add($"PDF/A-1 does not allow optional content, and the optional content group '{group.GetText(PdfNames.Name)}' is hidden: removing the optional content would show it (use PDF/A-2)");
                    hidden = true;
                }
            }

            // A membership dictionary hides its content when the groups are visible if its policy is AllOff or AnyOff,
            // or may do so with a visibility expression (ISO 32000-2, 8.11.2.2)
            foreach (var (dictionary, _) in GetReachableObjects(document))
            {
                if (dictionary.GetName(PdfNames.Type)?.Value != "OCMD")
                    continue;

                var policy = dictionary.GetName(PdfNames.P)?.Value;
                var hasGroups = dictionary.GetResolved(OCGsName) switch
                {
                    PdfArray array => array.Count > 0,
                    PdfDictionary => true,
                    _ => false,
                };
                if (dictionary.ContainsKey(VisibilityExpressionName) || (hasGroups && policy is "AllOff" or "AnyOff"))
                {
                    violations.Add("PDF/A-1 does not allow optional content, and a membership dictionary of the optional content hides content when its groups are visible: removing the optional content would show it (use PDF/A-2)");
                    hidden = true;
                    break;
                }
            }

            if (hidden)
                return;
        }

        document.Catalog.Remove(OCPropertiesName);
        foreach (var (dictionary, _) in GetReachableObjects(document))
        {
            if (dictionary.GetResolved(OptionalContentName) is PdfDictionary membership && membership.GetName(PdfNames.Type)?.Value is "OCG" or "OCMD")
            {
                dictionary.Remove(OptionalContentName);
            }
        }

        change("Removed the optional content (OCProperties and the OC entries): every group was visible, as PDF/A-1 shows them");
    }

    /// <summary>
    /// Fixes what PDF/A-1 does not allow and that can change without changing the pages (ISO 19005-1, 6.2.3, 6.2.4 and
    /// 6.4): the sRGB profiles of version 4 become the sRGB profile of version 2, the images of 16 bits per component are
    /// reduced to 8 bits, the soft masks that are opaque everywhere and the lists of blend modes that start with Normal
    /// are removed, and so are the transparency groups when the document has no transparency. The transparency that
    /// shows (constant alpha other than 1, other blend modes, soft masks) is not flattened: the save reports it. The
    /// font subsets without the <c>CharSet</c> or <c>CIDSet</c> PDF/A-1 needs (6.3.5) are reported.
    /// </summary>
    private static void FixPdfA1(PdfDocument document, Action<string> change, List<string> violations)
    {
        ReplaceSrgbProfilesOfVersion4(document, change);
        RemoveOpaqueSoftMasks(document, change);
        ReduceImagesOf16Bits(document, change);
        ReplaceListsOfBlendModes(document, change);

        // A group changes nothing when nothing in the document is transparent: alpha 1 and the Normal blend mode
        var groups = new List<PdfDictionary>();
        if (CheckPdfA1(document, [], groups) == 0 && groups.Count > 0)
        {
            foreach (var dictionary in groups)
            {
                dictionary.Remove(PdfNames.Group);
            }

            change("Removed the transparency groups of the pages and the forms: nothing in the document is transparent");
        }

        CheckFontSubsets(document, violations);
    }

    /// <summary>Replaces the sRGB profiles of version 4 of the library, in the ICC-based color spaces and the output intents, with the sRGB profile of version 2 (ISO 19005-1, 6.2.3: PDF 1.4 knows the profiles of version 2).</summary>
    private static void ReplaceSrgbProfilesOfVersion4(PdfDocument document, Action<string> change)
    {
        var srgb = IccProfile.Srgb.Data.Span;
        var streams = new List<PdfStream>();
        _ = GetReachableObjects(document, streams);
        foreach (var stream in streams)
        {
            // An ICC profile stream has the number of components, and is not an XObject (8.6.5.5)
            var dictionary = stream.Dictionary;
            if (dictionary.GetInteger(PdfNames.N) != 3 || dictionary.ContainsKey(PdfNames.Subtype) || dictionary.ContainsKey(PdfNames.Type))
                continue;

            byte[] data;
            try
            {
                data = stream.GetDecodedData();
            }
            catch (PdfException)
            {
                continue;
            }

            if (data.AsSpan().SequenceEqual(srgb))
            {
                stream.SetData(SrgbV2Profile.Data);
                change("Replaced the sRGB profiles of version 4 with the sRGB profile of version 2");
            }
        }
    }

    /// <summary>Removes the soft masks of the images that are opaque everywhere (ISO 19005-1, 6.4: no XObject has a soft mask): they change nothing.</summary>
    private static void RemoveOpaqueSoftMasks(PdfDocument document, Action<string> change)
    {
        var streams = new List<PdfStream>();
        _ = GetReachableObjects(document, streams);
        foreach (var stream in streams)
        {
            var dictionary = stream.Dictionary;
            if (dictionary.GetName(PdfNames.Subtype)?.Value == "Image" && dictionary.GetResolved(PdfNames.SMask) is PdfStream mask && IsOpaque(mask))
            {
                dictionary.Remove(PdfNames.SMask);
                change("Removed the soft masks of the images that are opaque everywhere");
            }
        }
    }

    /// <summary>Gets a value indicating whether every sample of a soft mask image is the maximum value, with the default decode array: the image it masks is opaque.</summary>
    private static bool IsOpaque(PdfStream mask)
    {
        var dictionary = mask.Dictionary;
        if (dictionary.GetResolved(PdfNames.Decode) is PdfArray decode && (decode.Count != 2 || decode.GetNumber(0) != 0 || decode.GetNumber(1) != 1))
            return false;

        var width = dictionary.GetInteger(PdfNames.Width);
        var height = dictionary.GetInteger(PdfNames.Height);
        var bitsPerComponent = dictionary.GetInteger(PdfNames.BitsPerComponent, 8);
        if (width is <= 0 or > int.MaxValue / 16 || height <= 0 || bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
            return false;

        var bits = width * bitsPerComponent;
        var rowLength = (bits + 7) / 8;
        if (rowLength * height > int.MaxValue)
            return false;

        byte[] data;
        try
        {
            data = PdfFilterPipeline.Decode(mask, stopBeforeImageFilters: true, out var imageFilter);
            if (imageFilter is not null)
                return false;
        }
        catch (PdfException)
        {
            return false;
        }

        if (data.Length < rowLength * height)
            return false;

        // The bits after the last sample of a row are padding (8.9.3)
        var lastBits = (int)(bits % 8);
        var lastMask = lastBits == 0 ? 0xFF : (byte)(0xFF << (8 - lastBits));
        for (var row = 0L; row < height; row++)
        {
            var span = data.AsSpan((int)(row * rowLength), (int)rowLength);
            if (span[..^1].ContainsAnyExcept((byte)0xFF) || (span[^1] & lastMask) != lastMask)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Reduces the images of 16 bits per component to 8 bits (ISO 19005-1, 6.2.4: PDF 1.4 has no 16-bit images): the
    /// high-order byte of each sample is kept, so the decode array maps the samples to the same range. The images with
    /// a color key mask, whose ranges are in 16-bit values, and those an image filter encodes are left to the save,
    /// which reports them.
    /// </summary>
    private static void ReduceImagesOf16Bits(PdfDocument document, Action<string> change)
    {
        var streams = new List<PdfStream>();
        _ = GetReachableObjects(document, streams);
        foreach (var stream in streams)
        {
            var dictionary = stream.Dictionary;
            if (dictionary.GetName(PdfNames.Subtype)?.Value != "Image" || dictionary.GetInteger(PdfNames.BitsPerComponent, 8) != 16 || dictionary.GetResolved(PdfNames.Mask) is PdfArray)
                continue;

            byte[] data;
            try
            {
                data = PdfFilterPipeline.Decode(stream, stopBeforeImageFilters: true, out var imageFilter);
                if (imageFilter is not null)
                    continue;
            }
            catch (PdfException)
            {
                continue;
            }

            var reduced = new byte[data.Length / 2];
            for (var i = 0; i < reduced.Length; i++)
            {
                reduced[i] = data[2 * i];
            }

            stream.SetData(reduced);
            dictionary[PdfNames.BitsPerComponent] = PdfInteger.Get(8);
            change("Reduced the images of 16 bits per component to 8 bits");
        }
    }

    /// <summary>
    /// Replaces the lists of blend modes of the graphics states that start with Normal or Compatible with Normal
    /// (ISO 19005-1, 6.4: the blend mode is Normal or Compatible): a viewer uses the first mode of the list it knows
    /// (ISO 32000-2, 11.3.5), so it paints with Normal either way.
    /// </summary>
    private static void ReplaceListsOfBlendModes(PdfDocument document, Action<string> change)
    {
        ForEachResources(document, resources =>
        {
            foreach (var (_, value) in resources.Get<PdfDictionary>(PdfNames.ExtGState) ?? [])
            {
                if (Resolve(value) is PdfDictionary state && state.GetResolved(BMName) is PdfArray { Count: > 0 } modes && modes.GetResolved(0) is PdfName { Value: "Normal" or "Compatible" })
                {
                    state[BMName] = PdfName.Create("Normal");
                    change("Replaced the lists of blend modes that start with Normal with Normal");
                }
            }
        });
    }

    /// <summary>
    /// Reports the font subsets the document already has whose font descriptor lacks what PDF/A-1 needs (ISO 19005-1,
    /// 6.3.5): the <c>CharSet</c> of the Type 1 subsets and the <c>CIDSet</c> of the CIDFont subsets. The library
    /// writes them for the fonts it embeds, not for those of the file.
    /// </summary>
    private static void CheckFontSubsets(PdfDocument document, List<string> violations)
    {
        // The fonts the document embeds with the library are written with their CIDSet when the document is saved
        var written = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var usage in document.EmbeddedFonts.Values)
        {
            written.Add(usage.Reference.Resolve());
        }

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Check(PdfObject? value)
        {
            if (Resolve(value) is not PdfDictionary font || !visited.Add(font) || written.Contains(font))
                return;

            var name = font.GetName(PdfNames.BaseFont)?.Value ?? "";
            if (document.InvisibleTextFont is not null && name == "BLANKA+Invisible")
                return;

            var (descriptorFont, key, what) = font.GetName(PdfNames.Subtype)?.Value switch
            {
                "Type1" or "MMType1" => (font, CharSetName, "CharSet"),
                "Type0" when font.GetResolved(PdfNames.DescendantFonts) is PdfArray { Count: > 0 } descendants && descendants.GetResolved(0) is PdfDictionary descendant => (descendant, CIDSetName, "CIDSet"),
                _ => (null, null, null),
            };
            if (descriptorFont?.GetResolved(PdfNames.FontDescriptor) is not PdfDictionary descriptor || key is null || !IsSubsetName(name))
                return;

            if ((descriptor.ContainsKey(PdfNames.FontFile) || descriptor.ContainsKey(PdfNames.FontFile2) || descriptor.ContainsKey(PdfNames.FontFile3)) && !descriptor.ContainsKey(key))
            {
                violations.Add($"PDF/A-1 needs the {what} of the font subset '{name}' (ISO 19005-1, 6.3.5): the library does not write it for the fonts of the file");
            }
        }

        ForEachResources(document, resources =>
        {
            foreach (var (_, value) in resources.Get<PdfDictionary>(PdfNames.Font) ?? [])
            {
                Check(value);
            }
        });
    }

    /// <summary>Gets a value indicating whether a font name is the name of a subset: a tag of six uppercase letters and a plus sign (ISO 32000-2, 9.6.4).</summary>
    private static bool IsSubsetName(string name) => name.Length > 7 && name[6] == '+' && !name.AsSpan(0, 6).ContainsAnyExceptInRange('A', 'Z');
}
