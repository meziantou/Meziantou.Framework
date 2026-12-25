using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Structure;

/// <summary>
/// The streams (images and forms) that the structure tree gives as the content of its elements: the object references
/// (ISO 32000-2, 14.7.5.3) and the marked-content references to the content of a form (14.7.5.2). They keep a stream in a
/// saved file, even when no page paints it.
/// </summary>
internal static class StructureContent
{
    private static readonly PdfName ObjName = PdfName.Create("Obj");
    private static readonly PdfName StmName = PdfName.Create("Stm");

    /// <summary>
    /// Replaces streams that the pages do not paint anymore in the references of the structure tree. Those that are still
    /// painted keep their references.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="replacements">The streams, with the streams that replace them, or <see langword="null"/> to remove their references.</param>
    public static void Replace(PdfDocument document, Dictionary<PdfStream, PdfReference?> replacements)
    {
        if (replacements.Count == 0 || document.Catalog.GetResolved(PdfNames.StructTreeRoot) is not PdfDictionary root)
            return;

        // The pages are read only when the structure has one of the streams
        HashSet<PdfStream>? unpainted = null;
        var walk = new StructureWalk();
        walk.Start(root);
        while (walk.TryPop(out var element))
        {
            switch (element.GetResolved(PdfNames.K))
            {
                case PdfDictionary kid when !ReplaceReferences(kid):
                    element.Remove(PdfNames.K);
                    break;
                case PdfDictionary kid:
                    walk.Push(kid);
                    break;
                case PdfArray kids:
                    for (var i = kids.Count - 1; i >= 0; i--)
                    {
                        if (kids.GetResolved(i) is not PdfDictionary kid)
                            continue;

                        if (ReplaceReferences(kid))
                        {
                            walk.Push(kid);
                        }
                        else
                        {
                            kids.RemoveAt(i);
                        }
                    }

                    break;
            }
        }

        // Returns false when the kid has no content anymore
        bool ReplaceReferences(PdfDictionary kid) => ReplaceReference(kid, ObjName) && ReplaceReference(kid, StmName);

        bool ReplaceReference(PdfDictionary kid, PdfName key)
        {
            if (!kid.ContainsKey(key) || kid.GetResolved(key) is not PdfStream stream || !replacements.TryGetValue(stream, out var replacement))
                return true;

            if (unpainted is null)
            {
                unpainted = new(replacements.Keys, ReferenceEqualityComparer.Instance);
                RemovePainted(document, unpainted);
            }

            if (!unpainted.Contains(stream))
                return true;

            if (replacement is null)
                return false;

            kid[key] = replacement;
            return true;
        }
    }

    /// <summary>Removes from a set the streams that the pages, or the appearances of their annotations, can paint: those their resources lead to.</summary>
    public static void RemovePainted(PdfDocument document, HashSet<PdfStream> streams)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        try
        {
            foreach (var page in document.Pages)
            {
                Push(page.Resources);
                foreach (var annotation in page.Annotations)
                {
                    Push(annotation.Dictionary[PdfName.Create("AP")]);
                }

                while (pending.TryPop(out var item))
                {
                    if (item is PdfStream stream)
                    {
                        streams.Remove(stream);
                        item = stream.Dictionary;
                    }

                    if (item is PdfDictionary dictionary)
                    {
                        foreach (var (_, value) in dictionary)
                        {
                            Push(value);
                        }
                    }
                    else if (item is PdfArray array)
                    {
                        foreach (var value in array)
                        {
                            Push(value);
                        }
                    }
                }
            }
        }
        catch (PdfException)
        {
            // What cannot be read can paint the streams
            streams.Clear();
        }

        void Push(PdfObject? value)
        {
            if (value is not null && PdfReference.ResolveIfReference(value) is var item and (PdfStream or PdfDictionary or PdfArray) && visited.Add(item))
            {
                pending.Push(item);
            }
        }
    }
}
