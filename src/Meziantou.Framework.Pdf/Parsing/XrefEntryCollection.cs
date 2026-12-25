using System.Globalization;

namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>The entries of the cross-reference sections of a file, added from the newest section to the oldest: the first entry of an object is used, also when the object is free.</summary>
/// <param name="maxCount">The maximum number of objects in use.</param>
internal sealed class XrefEntryCollection(long maxCount)
{
    private readonly FreeObjectSet _free = new();

    /// <summary>Gets the entries of the objects in use.</summary>
    public Dictionary<int, XrefEntry> InUse { get; } = [];

    /// <exception cref="PdfResourceLimitException">The file has more objects in use than the maximum.</exception>
    public void Add(XrefSection section)
    {
        // The entries of the stream of a hybrid file are used for the objects that are free in its table
        AddInUse(section.Entries);
        if (section.HybridEntries is { } hybridEntries)
        {
            AddInUse(hybridEntries);
            _free.UnionWith(hybridEntries.Free);
        }

        _free.UnionWith(section.Entries.Free);
    }

    internal static PdfResourceLimitException CreateLimitException(long maxCount) => new(string.Create(CultureInfo.InvariantCulture, $"The cross-reference information of the file has more than {maxCount} objects, more than a file of its length can have"));

    private void AddInUse(XrefSectionEntries entries)
    {
        foreach (var (number, entry) in entries.InUse)
        {
            if (!_free.Contains(number) && InUse.TryAdd(number, entry) && InUse.Count > maxCount)
                throw CreateLimitException(maxCount);
        }
    }
}
