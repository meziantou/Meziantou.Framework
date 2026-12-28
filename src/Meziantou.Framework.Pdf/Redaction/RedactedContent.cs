using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Redaction;

/// <summary>A content stream without what it painted in the areas of a redaction, and the changes of its resources.</summary>
internal sealed class RedactedContent(byte[] data, List<(PdfName Category, PdfName Name, PdfObject Value)> added, HashSet<(PdfName Category, PdfName Name)>? replaced, HashSet<(PdfName Category, PdfName Name)> used)
{
    public byte[] Data { get; } = data;

    /// <summary>Indicates whether the resources change: <see cref="ApplyTo"/> has something to add or to remove.</summary>
    public bool ChangesResources => added.Count > 0 || (replaced ?? []).Any(item => !used.Contains(item));

    /// <summary>Indicates whether another content has the same data and changes the same resources in the same way.</summary>
    public bool IsSame(RedactedContent other)
    {
        return Data.AsSpan().SequenceEqual(other.Data)
            && added.Count == other.Added.Count
            && added.Zip(other.Added).All(pair => pair.First.Category == pair.Second.Category && pair.First.Name == pair.Second.Name && (ReferenceEquals(pair.First.Value, pair.Second.Value) || (pair.First.Value is PdfReference reference && reference.Equals(pair.Second.Value))))
            && (replaced is null ? other.Replaced is null : other.Replaced is not null && replaced.SetEquals(other.Replaced))
            && used.SetEquals(other.Used);
    }

    private List<(PdfName Category, PdfName Name, PdfObject Value)> Added => added;

    private HashSet<(PdfName Category, PdfName Name)>? Replaced => replaced;

    private HashSet<(PdfName Category, PdfName Name)> Used => used;

    /// <summary>
    /// Removes the XObjects of the resources that the content does not paint, and the property lists of the sequences that lost
    /// content elsewhere: nothing shows them, but the resources would keep them in the file. Without effect when what the
    /// content uses is not known.
    /// </summary>
    /// <param name="resources">The resources of the content.</param>
    /// <param name="result">What the redaction removed.</param>
    /// <param name="properties">The property lists of the sequences that lost content, and their copies.</param>
    /// <param name="keepsXObjects">Whether the XObjects that lost no content stay, as something else can use the resources.</param>
    /// <param name="onRemoved">Called with the forms and the images removed: the structure of the document does not need them for this content.</param>
    public void ReplaceUnused(PdfDictionary? resources, PdfRedactionResult result, Dictionary<PdfDictionary, PdfDictionary> properties, bool keepsXObjects, Action<PdfStream> onRemoved)
    {
        if (replaced is null)
            return;

        foreach (var (name, value) in resources?.Get<PdfDictionary>(PdfNames.XObject) ?? [])
        {
            if (!used.Contains((PdfNames.XObject, name)) && (!keepsXObjects || result.IsSource(value)))
            {
                replaced.Add((PdfNames.XObject, name));
                if (PdfReference.ResolveIfReference(value) is PdfStream stream)
                {
                    onRemoved(stream);
                }
            }
        }

        if (properties.Count == 0 || resources?.Get<PdfDictionary>(PdfNames.Properties) is not { } lists)
            return;

        foreach (var name in lists.Keys)
        {
            if (!used.Contains((PdfNames.Properties, name)) && lists.Get<PdfDictionary>(name) is { } list && properties.ContainsKey(list))
            {
                replaced.Add((PdfNames.Properties, name));
            }
        }
    }

    /// <summary>
    /// Changes a resource dictionary of the content alone: adds the redacted copies, and removes the resources they
    /// replace when the content does not use them anymore, so that a full save does not write them.
    /// </summary>
    /// <param name="resources">A resource dictionary that belongs to the content alone; its categories may be shared, and are copied before they change.</param>
    /// <param name="keepsReplaced">Whether the resources the content does not use anymore stay, as other contents use the dictionary.</param>
    public void ApplyTo(PdfDictionary resources, bool keepsReplaced = false)
    {
        // The categories that change are copied once: a category may be shared with other pages or forms
        var categories = new Dictionary<PdfName, PdfDictionary>();
        PdfDictionary GetCategory(PdfName category)
        {
            if (!categories.TryGetValue(category, out var copy))
            {
                copy = resources.GetResolved(category) is PdfDictionary existing ? existing.CloneShallow() : new PdfDictionary();
                resources[category] = copy;
                categories[category] = copy;
            }

            return copy;
        }

        foreach (var (category, name, value) in added)
        {
            GetCategory(category)[name] = value;
        }

        if (keepsReplaced)
            return;

        foreach (var (category, name) in replaced ?? [])
        {
            if (!used.Contains((category, name)))
            {
                GetCategory(category).Remove(name);
            }
        }
    }
}
