namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>The entries of a cross-reference section. When an object has several entries in the section, the first one is used.</summary>
/// <param name="maxCount">The maximum number of objects in use.</param>
internal sealed class XrefSectionEntries(long maxCount)
{
    /// <summary>Gets the entries of the objects in use, in the order of the section.</summary>
    public List<(int Number, XrefEntry Entry)> InUse { get; } = [];

    /// <summary>Gets the free objects. An object in use that has a free entry after its entry is in it too.</summary>
    public FreeObjectSet Free { get; } = new();

    /// <exception cref="PdfResourceLimitException">The section has more objects in use than the maximum.</exception>
    public void Add(int number, XrefEntry entry)
    {
        if (entry.Type == XrefEntryType.Free)
        {
            Free.Add(number);
        }
        else if (!Free.Contains(number))
        {
            if (InUse.Count >= maxCount)
                throw XrefEntryCollection.CreateLimitException(maxCount);

            InUse.Add((number, entry));
        }
    }
}
