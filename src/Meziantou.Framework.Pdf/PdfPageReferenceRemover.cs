using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Removes the references of a document to pages removed from its page tree, so that the document does not go to a page
/// it does not have: the destinations of the outline items, the links and the open action, the named destinations, the
/// article beads, the structure tree and the widgets of the form fields. Each structure is walked once, whatever the
/// number of pages.
/// </summary>
/// <remarks>
/// Any object can refer to a page (the additional actions, the actions that follow another one, the private entries...):
/// a full save writes the references that are left as <c>null</c> (<see cref="PdfPageCollection.GetRemovedPages"/>).
/// </remarks>
internal static class PdfPageReferenceRemover
{
    private const int MaxDestinationDepth = 4;

    private static readonly PdfName OpenActionName = PdfName.Create("OpenAction");
    private static readonly PdfName ThreadsName = PdfName.Create("Threads");
    private static readonly PdfName VName = PdfName.Create("V");
    private static readonly PdfName TName = PdfName.Create("T");

    /// <summary>Removes the references to pages.</summary>
    /// <param name="document">The document.</param>
    /// <param name="pages">The pages, which are no longer in the page tree.</param>
    /// <param name="walk">The visited set and the stack of the walks, reused by the next removals: they are as large as the document.</param>
    public static void Remove(PdfDocument document, List<PdfPage> pages, StructureWalk walk)
    {
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var page in pages)
        {
            removed.Add(page.Dictionary);
        }

        RemoveFromOutline(document, removed, walk);

        var documentPages = new HashSet<PdfDictionary>(removed, ReferenceEqualityComparer.Instance);
        foreach (var other in document.Pages)
        {
            documentPages.Add(other.Dictionary);
            if (other.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
                continue;

            for (var i = 0; i < annotations.Count; i++)
            {
                if (annotations.GetResolved(i) is PdfDictionary annotation)
                {
                    RemoveDestination(annotation, removed);
                }
            }
        }

        var catalog = document.Catalog;
        if (TargetsPage(catalog[OpenActionName], removed, depth: 0))
        {
            catalog.Remove(OpenActionName);
        }

        // The named destinations: the /Dests dictionary of PDF 1.1 and the /Dests name tree
        if (catalog.Get<PdfDictionary>(PdfNames.Dests) is { } dests)
        {
            foreach (var key in dests.Keys.ToArray())
            {
                if (TargetsPage(dests[key], removed, depth: 0))
                {
                    dests.Remove(key);
                }
            }
        }

        if (catalog.Get<PdfDictionary>(PdfNames.Names) is { } names && names.Get<PdfDictionary>(PdfNames.Dests) is { } tree)
        {
            var entries = PdfNameTree.GetEntries(tree);
            var kept = entries.Where(entry => !TargetsPage(entry.Value, removed, depth: 0)).ToList();
            if (kept.Count != entries.Count)
            {
                // The two trees have the same /Kids entry: an invalid file can have a node in both, which keeps its pages
                if (removed.Contains(tree) || IsInPageTree(catalog, tree))
                {
                    tree = [];
                    names[PdfNames.Dests] = document.Objects.Add(tree);
                }

                PdfNameTree.SetEntries(tree, kept);
            }
        }

        RemoveBeads(catalog, removed);

        if (catalog.ContainsKey(PdfNames.StructTreeRoot))
        {
            document.StructureTree.RemovePages(pages, removed, walk);
        }

        foreach (var page in pages)
        {
            documentPages.Remove(page.Dictionary);
            PdfInteractiveForm.RemovePage(document, page, documentPages);
        }
    }

    /// <summary>Indicates whether a dictionary is a node of the page tree.</summary>
    private static bool IsInPageTree(PdfDictionary catalog, PdfDictionary dictionary)
    {
        if (catalog.Get<PdfDictionary>(PdfNames.Pages) is not { } root)
            return false;

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { root };
        var nodes = new Stack<PdfDictionary>();
        nodes.Push(root);
        while (nodes.TryPop(out var node))
        {
            if (ReferenceEquals(node, dictionary))
                return true;

            if (node.Get<PdfArray>(PdfNames.Kids) is not { } kids)
                continue;

            for (var i = 0; i < kids.Count; i++)
            {
                if (kids.GetResolved(i) is PdfDictionary kid && visited.Add(kid))
                {
                    nodes.Push(kid);
                }
            }
        }

        return false;
    }

    /// <summary>Indicates whether a reference points to one of the pages.</summary>
    internal static bool IsPage(PdfObject? value, HashSet<PdfDictionary> pages) => value is PdfReference && PdfReference.ResolveIfReference(value) is PdfDictionary dictionary && pages.Contains(dictionary);

    /// <summary>Indicates whether a destination (an explicit destination, a dictionary with <c>/D</c>, a <c>GoTo</c> action) goes to one of the pages.</summary>
    private static bool TargetsPage(PdfObject? value, HashSet<PdfDictionary> pages, int depth)
    {
        if (value is null || depth > MaxDestinationDepth)
            return false;

        return PdfReference.ResolveIfReference(value) switch
        {
            PdfArray { Count: > 0 } array => IsPage(array[0], pages),
            PdfDictionary dictionary => (dictionary.GetName(PdfNames.S) is null || dictionary.GetName(PdfNames.S) == PdfNames.GoTo) && TargetsPage(dictionary[PdfNames.D], pages, depth + 1),
            _ => false,
        };
    }

    /// <summary>Removes the destination of an outline item or a link when it goes to one of the pages: its <c>/Dest</c>, or its <c>GoTo</c> action.</summary>
    private static void RemoveDestination(PdfDictionary dictionary, HashSet<PdfDictionary> pages)
    {
        if (TargetsPage(dictionary[PdfNames.Dest], pages, depth: 0))
        {
            dictionary.Remove(PdfNames.Dest);
        }

        if (dictionary.Get<PdfDictionary>(PdfNames.A) is { } action && action.GetName(PdfNames.S) == PdfNames.GoTo && TargetsPage(action[PdfNames.D], pages, depth: 0))
        {
            dictionary.Remove(PdfNames.A);
        }
    }

    private static void RemoveFromOutline(PdfDocument document, HashSet<PdfDictionary> pages, StructureWalk walk)
    {
        // The outline read by the document is written back when it is saved: its items are changed
        if (document.LoadedOutlines is { } outlines)
        {
            RemoveFromOutline(outlines, pages);

            // The items that were not read are written back as they are in the file
            if (!outlines.IsTruncated)
                return;
        }

        if (document.Catalog.Get<PdfDictionary>(PdfNames.Outlines) is not { } root)
            return;

        // Every item, however deep: a save writes them all, so an item skipped would keep its destination. The items are
        // visited once, and they are objects of the file, so the walk is bounded by its size
        walk.Start(root);
        while (walk.TryPop(out var node))
        {
            for (var item = node.Get<PdfDictionary>(PdfNames.First); item is not null && walk.Push(item); item = item.Get<PdfDictionary>(PdfNames.Next))
            {
                RemoveDestination(item, pages);
            }
        }

        walk.Clear();
    }

    private static void RemoveFromOutline(PdfOutlineCollection items, HashSet<PdfDictionary> pages)
    {
        var stack = new Stack<PdfOutlineCollection>();
        stack.Push(items);
        while (stack.TryPop(out var level))
        {
            foreach (var item in level)
            {
                if (item.Destination?.Page is { } page && pages.Contains(page.Dictionary))
                {
                    item.Destination = null;
                }

                stack.Push(item.Children);
            }
        }
    }

    /// <summary>
    /// Removes the beads of the pages from the article threads (12.4.3): the beads left are linked again in a circle, and
    /// a thread without bead is removed.
    /// </summary>
    private static void RemoveBeads(PdfDictionary catalog, HashSet<PdfDictionary> pages)
    {
        if (catalog.Get<PdfArray>(ThreadsName) is not { } threads)
            return;

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (var i = threads.Count - 1; i >= 0; i--)
        {
            if (threads.GetResolved(i) is not PdfDictionary thread)
                continue;

            var kept = new List<(PdfReference Reference, PdfDictionary Bead)>();
            var beads = new List<PdfDictionary>();
            for (var item = thread[PdfNames.F] as PdfReference; item is not null && PdfReference.ResolveIfReference(item) is PdfDictionary bead && visited.Add(bead); item = bead[PdfNames.N] as PdfReference)
            {
                if (IsPage(bead[PdfNames.P], pages))
                {
                    beads.Add(bead);
                }
                else
                {
                    kept.Add((item, bead));
                }
            }

            if (beads.Count == 0)
                continue;

            // Something else can still refer to a bead removed: it is no longer linked to the others
            foreach (var bead in beads)
            {
                bead.Remove(PdfNames.N);
                bead.Remove(VName);
                bead.Remove(TName);
            }

            if (kept.Count == 0)
            {
                // Something else can still refer to the thread too
                thread.Remove(PdfNames.F);
                threads.RemoveAt(i);
                continue;
            }

            thread[PdfNames.F] = kept[0].Reference;
            for (var j = 0; j < kept.Count; j++)
            {
                kept[j].Bead[PdfNames.N] = kept[(j + 1) % kept.Count].Reference;
                kept[j].Bead[VName] = kept[(j + kept.Count - 1) % kept.Count].Reference;
            }

            // The first bead of a thread refers to it
            if (!kept[0].Bead.ContainsKey(TName) && threads[i] is PdfReference threadReference)
            {
                kept[0].Bead[TName] = threadReference;
            }
        }

        if (threads.Count == 0)
        {
            catalog.Remove(ThreadsName);
        }
    }
}
