using System.Xml.Linq;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>
/// Removes the scripts of an XFA form (<c>/XFA</c> of the interactive form dictionary, ISO 32000-2, 12.7.9): the
/// <c>script</c> elements of its template, of its events, calculations, validations and variables (XML Forms Architecture
/// 3.3), whatever their language.
/// </summary>
internal static class XfaScriptRemover
{
    private const string FormNamespacePrefix = "http://www.xfa.org/schema/xfa-form/";

    /// <summary>Gets what has to be done to remove the scripts of a form.</summary>
    /// <exception cref="PdfResourceLimitException">The packets are longer than the limit of a stream.</exception>
    public static XfaScriptRemoval GetRemoval(PdfDictionary acroForm) => Read(acroForm, out _);

    /// <summary>Removes the scripts from the packets. The packets of a form that has other ones are not changed.</summary>
    /// <returns><see langword="true"/> when the packets had scripts, which are removed.</returns>
    public static bool RemoveScripts(PdfDictionary acroForm)
    {
        if (Read(acroForm, out var packets) is not XfaScriptRemoval.RemoveScripts)
            return false;

        foreach (var (stream, document) in packets)
        {
            var scripts = GetScripts(document);
            if (scripts.Count > 0)
            {
                foreach (var script in scripts)
                {
                    script.Remove();
                }

                stream.SetData(PdfXfaXml.Serialize(document));
            }
        }

        return true;
    }

    private static XfaScriptRemoval Read(PdfDictionary acroForm, out List<(PdfStream Stream, XDocument Document)> packets)
    {
        packets = [];
        var streams = GetStreams(acroForm.GetResolved(PdfXfaForm.XfaName));
        if (streams.Count == 0)
            return XfaScriptRemoval.None;

        // The packets are the parts of one document. Usually, each one is an element, but the first and the last, which are
        // the start and the end tags of the root: together, the parts that are no document make one
        var source = new PdfXfaPacketSource();
        using var all = new MemoryStream();
        using var parts = new MemoryStream();
        var count = 0;
        try
        {
            foreach (var stream in streams)
            {
                long charged = 0;
                var data = source.GetDecodedData(stream, ref charged);
                all.Write(data);
                if (TryLoad(data) is { } document)
                {
                    packets.Add((stream, document));
                    count += GetScripts(document).Count;
                }
                else
                {
                    parts.Write(data);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
            return XfaScriptRemoval.RemoveForm;
        }

        // What cannot be read can have scripts, and so can what is read in another way as a whole
        if (parts.Length > 0 && (TryLoad(parts.ToArray()) is not { } rest || GetScripts(rest).Count > 0))
            return XfaScriptRemoval.RemoveForm;

        if (streams.Count > 1 && TryLoad(all.ToArray()) is { } whole && GetScripts(whole).Count != count)
            return XfaScriptRemoval.RemoveForm;

        return count > 0 ? XfaScriptRemoval.RemoveScripts : XfaScriptRemoval.None;
    }

    private static List<PdfStream> GetStreams(PdfObject? xfa)
    {
        if (xfa is PdfStream single)
            return [single];

        var result = new List<PdfStream>();
        if (xfa is PdfArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                if (array.GetResolved(i) is PdfStream stream)
                {
                    result.Add(stream);
                }
            }
        }

        return result;
    }

    private static XDocument? TryLoad(byte[] data)
    {
        try
        {
            return PdfXfaXml.Load(data);
        }
        catch (InvalidPdfContentException)
        {
            return null;
        }
    }

    /// <summary>Gets the outermost scripts: the elements of the namespaces of the template and of the form, and those of a template that has no namespace. The data of the form can have elements of the same name.</summary>
    private static List<XElement> GetScripts(XDocument document)
    {
        var result = new List<XElement>();
        if (document.Root is not { } root)
            return result;

        var pending = new Stack<(XElement Element, bool IsTemplate)>();
        pending.Push((root, false));
        while (pending.TryPop(out var item))
        {
            var (element, isTemplate) = item;
            var ns = element.Name.NamespaceName;
            if (element.Name.LocalName == "script" && (isTemplate || ns.StartsWith(PdfXfaXml.TemplateNamespacePrefix, StringComparison.Ordinal) || ns.StartsWith(FormNamespacePrefix, StringComparison.Ordinal)))
            {
                result.Add(element);
                continue;
            }

            isTemplate |= element.Name.LocalName == "template" && (element == root || element.Parent == root);
            foreach (var child in element.Elements())
            {
                pending.Push((child, isTemplate));
            }
        }

        return result;
    }
}
