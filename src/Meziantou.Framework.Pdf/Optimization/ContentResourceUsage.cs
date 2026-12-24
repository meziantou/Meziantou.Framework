using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>The names of the resources a content stream uses (ISO 32000-2, 7.8.3), by category.</summary>
internal static class ContentResourceUsage
{

    private static readonly PdfName FontName = PdfNames.Font;
    private static readonly PdfName PatternName = PdfNames.Pattern;
    private static readonly PdfName ShadingName = PdfNames.Shading;
    private static readonly PdfName PropertiesName = PdfNames.Properties;
    private static readonly PdfName CsName = PdfName.Create("CS");
    private static readonly PdfName DefaultGrayName = PdfName.Create("DefaultGray");
    private static readonly PdfName DefaultRgbName = PdfName.Create("DefaultRGB");
    private static readonly PdfName DefaultCmykName = PdfName.Create("DefaultCMYK");
    private static readonly PdfName GroupName = PdfName.Create("G");

    /// <summary>
    /// Collects the names a content uses. The forms painted that have no resources of their own use the resources of
    /// the content (a practice of PDF 1.1, 7.8.3): their content is read too, as is the one of the groups of the soft
    /// masks and of the cells of the tiling patterns. Each of them is read once, as it has the same resources each time.
    /// </summary>
    /// <returns><see langword="false"/> when the usage cannot be known: the content cannot be read, or uses a Type 3 font without resources of its own.</returns>
    public static bool TryCollect(ReadOnlyMemory<byte> content, PdfDictionary? resources, HashSet<(PdfName Category, PdfName Name)> used)
    {
        var visited = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<PdfStream>();
        if (!TryCollect(content, resources, used, AddStream))
            return false;

        while (pending.TryDequeue(out var stream))
        {
            try
            {
                if (!TryCollect(stream.GetDecodedData(), resources, used, AddStream))
                    return false;
            }
            catch (PdfException)
            {
                return false;
            }
        }

        return true;

        void AddStream(PdfObject? value)
        {
            if (value is PdfStream stream && !stream.Dictionary.ContainsKey(PdfNames.Resources) && visited.Add(stream))
            {
                pending.Enqueue(stream);
            }
        }
    }

    /// <summary>Collects the names of a content, and gives the streams that can use its resources to <paramref name="addStream"/>.</summary>
    private static bool TryCollect(ReadOnlyMemory<byte> content, PdfDictionary? resources, HashSet<(PdfName Category, PdfName Name)> used, Action<PdfObject?> addStream)
    {
        // The default color spaces (8.6.5.6) replace the device color spaces without being named by the content:
        // the color operators (rg, k, g...), the images and the shadings use them
        used.Add((PdfNames.ColorSpace, DefaultGrayName));
        used.Add((PdfNames.ColorSpace, DefaultRgbName));
        used.Add((PdfNames.ColorSpace, DefaultCmykName));

        var reader = new ContentStreamReader(content);
        try
        {
            while (reader.TryRead(out var name))
            {
                var operands = reader.Operands;
                switch (name)
                {
                    case "Tf" when operands.Length > 0 && reader.TryGetName(operands[0], out var font):
                        used.Add((FontName, font));
                        if (IsType3WithoutResources(GetResource(resources, FontName, font)))
                            return false;

                        break;

                    case "Do" when operands.Length > 0 && reader.TryGetName(operands[^1], out var xobject):
                        used.Add((PdfNames.XObject, xobject));
                        if (GetResource(resources, PdfNames.XObject, xobject) is PdfStream form && form.Dictionary.GetName(PdfNames.Subtype)?.Value == "Form")
                        {
                            addStream(form);
                        }

                        break;

                    case "gs" when operands.Length > 0 && reader.TryGetName(operands[0], out var state):
                        used.Add((PdfNames.ExtGState, state));

                        if (GetResource(resources, PdfNames.ExtGState, state) is not PdfDictionary stateDictionary)
                            break;

                        // A graphics state can select a font (8.4.5): a Type 3 font without resources uses those of the content
                        if (IsType3WithoutResources(Resolve(stateDictionary, PdfNames.Font) is PdfArray { Count: > 0 } fontEntry ? Resolve(fontEntry[0]) : null))
                            return false;

                        if (Resolve(stateDictionary, PdfNames.SMask) is PdfDictionary softMask)
                        {
                            addStream(Resolve(softMask, GroupName));
                        }

                        break;

                    case "cs" or "CS" when operands.Length > 0 && reader.TryGetName(operands[0], out var colorSpace):
                        used.Add((PdfNames.ColorSpace, colorSpace));
                        break;

                    case "scn" or "SCN" when operands.Length > 0 && reader.TryGetName(operands[^1], out var pattern):
                        used.Add((PatternName, pattern));
                        addStream(GetResource(resources, PatternName, pattern));
                        break;

                    case "sh" when operands.Length > 0 && reader.TryGetName(operands[0], out var shading):
                        used.Add((ShadingName, shading));
                        break;

                    case "BDC" or "DP" when operands.Length > 1 && reader.TryGetName(operands[1], out var properties):
                        used.Add((PropertiesName, properties));
                        break;

                    case "BI" when operands.Length > 0 && operands[0].Object is PdfDictionary image:
                        if ((image.Get<PdfName>(CsName) ?? image.Get<PdfName>(PdfNames.ColorSpace)) is { } inlineColorSpace)
                        {
                            used.Add((PdfNames.ColorSpace, inlineColorSpace));
                        }

                        break;
                }
            }
        }
        catch (PdfException)
        {
            return false;
        }

        return true;
    }

    private static bool IsType3WithoutResources(PdfObject? font) => font is PdfDictionary dictionary && dictionary.GetName(PdfNames.Subtype)?.Value == "Type3" && !dictionary.ContainsKey(PdfNames.Resources);

    private static PdfObject? Resolve(PdfDictionary dictionary, PdfName key)
    {
        try
        {
            return dictionary.GetResolved(key);
        }
        catch (PdfException)
        {
            return null;
        }
    }

    private static PdfObject? Resolve(PdfObject value)
    {
        try
        {
            return value is PdfReference reference ? reference.Resolve() : value;
        }
        catch (PdfException)
        {
            return null;
        }
    }

    private static PdfObject? GetResource(PdfDictionary? resources, PdfName category, PdfName name)
    {
        try
        {
            return resources?.GetResolved(category) is PdfDictionary dictionary ? dictionary.GetResolved(name) : null;
        }
        catch (PdfException)
        {
            return null;
        }
    }
}
