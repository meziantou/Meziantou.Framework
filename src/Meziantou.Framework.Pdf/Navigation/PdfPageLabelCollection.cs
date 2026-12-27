using System.Collections;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The page labels of a document (ISO 32000-2, 12.4.2): the <c>/PageLabels</c> number tree of the catalog, whose keys
/// are the indexes of the first pages of the ranges. The changes are written to the catalog at once.
/// </summary>
public sealed class PdfPageLabelCollection : IReadOnlyCollection<KeyValuePair<int, PdfPageLabel>>
{
    private const int MaxDepth = 32;

    private static readonly PdfName PageLabelsName = PdfName.Create("PageLabels");
    private static readonly PdfName PageLabelName = PdfName.Create("PageLabel");
    private static readonly PdfName NumsName = PdfName.Create("Nums");
    private static readonly PdfName StyleName = PdfName.Create("S");
    private static readonly PdfName PrefixName = PdfName.Create("P");
    private static readonly PdfName StartName = PdfName.Create("St");

    private readonly PdfDocument _document;
    private Snapshot? _snapshot;

    internal PdfPageLabelCollection(PdfDocument document)
    {
        _document = document;
    }

    /// <summary>Gets the number of ranges.</summary>
    public int Count => GetSnapshot().Keys.Length;

    /// <summary>Gets the label of a page: the label of the range it is in, or <see langword="null"/> when the document has no page labels (viewers then show the page number).</summary>
    /// <param name="pageIndex">The index of the page, from 0.</param>
    /// <returns>The label.</returns>
    /// <exception cref="PdfResourceLimitException">The label is too long (see <see cref="PdfPageLabel.GetLabel(int)"/>).</exception>
    public string? GetLabel(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        var ranges = GetSnapshot();
        if (ranges.Keys.Length == 0)
            return null;

        // The last range that starts at the page or before it
        var position = Array.BinarySearch(ranges.Keys, pageIndex);
        if (position < 0)
        {
            position = ~position - 1;
        }

        // A page before the first range is not labelled by the tree (the first key shall be 0): its number
        return position >= 0 ? ranges.Labels[position].GetLabel(pageIndex - ranges.Keys[position]) : ((long)pageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Starts a range of pages: the page and the pages after it, until the next range, are labelled by <paramref name="label"/>.</summary>
    /// <param name="pageIndex">The index of the first page of the range, from 0.</param>
    /// <param name="label">The label.</param>
    public void Set(int pageIndex, PdfPageLabel label)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentNullException.ThrowIfNull(label);
        var ranges = Read();
        ranges[pageIndex] = label;
        Write(ranges);
    }

    /// <summary>Removes the range that starts at a page.</summary>
    /// <param name="pageIndex">The index of the first page of the range.</param>
    /// <returns><see langword="true"/> when there was a range.</returns>
    public bool Remove(int pageIndex)
    {
        var ranges = Read();
        if (!ranges.Remove(pageIndex))
            return false;

        Write(ranges);
        return true;
    }

    /// <summary>Removes every range: the document has no page labels anymore.</summary>
    public void Clear() => _document.Catalog.Remove(PageLabelsName);

    /// <summary>Returns an enumerator over the ranges, by index of their first page.</summary>
    /// <returns>The enumerator.</returns>
    public IEnumerator<KeyValuePair<int, PdfPageLabel>> GetEnumerator()
    {
        var ranges = GetSnapshot();
        for (var i = 0; i < ranges.Keys.Length; i++)
        {
            yield return KeyValuePair.Create(ranges.Keys[i], ranges.Labels[i]);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private SortedDictionary<int, PdfPageLabel> Read() => new(this.ToDictionary(range => range.Key, range => range.Value));

    /// <summary>Gets the ranges, read again only when an object of the tree changed: the labels of every page are read without reading the tree for each of them.</summary>
    private Snapshot GetSnapshot()
    {
        var root = _document.Catalog[PageLabelsName];
        var version = _document.Objects.TrackedVersion;
        if (_snapshot is { } snapshot && ReferenceEquals(snapshot.Root, root) && snapshot.Version == version)
            return snapshot;

        var ranges = ReadTree();
        return _snapshot = new Snapshot(root, version, [.. ranges.Keys], [.. ranges.Values]);
    }

    private SortedDictionary<int, PdfPageLabel> ReadTree()
    {
        var result = new SortedDictionary<int, PdfPageLabel>();
        if (_document.Catalog.Get<PdfDictionary>(PageLabelsName) is { } root)
        {
            ReadNode(root, result, new HashSet<PdfObject>(ReferenceEqualityComparer.Instance), depth: 0);
        }

        return result;
    }

    /// <summary>Reads the ranges of a node. Several nodes can refer to the same array: it is read once.</summary>
    private void ReadNode(PdfDictionary node, SortedDictionary<int, PdfPageLabel> result, HashSet<PdfObject> visited, int depth)
    {
        if (depth > MaxDepth || !visited.Add(node))
            return;

        node.Track(_document.Objects.ChangeScope);
        if (node.Get<PdfArray>(NumsName) is { } nums && visited.Add(nums))
        {
            nums.Track(_document.Objects.ChangeScope);
            for (var i = 0; i + 1 < nums.Count; i += 2)
            {
                if (nums.TryGetResolved<PdfInteger>(i, out var key) && key.Value is >= 0 and <= int.MaxValue && nums.GetResolved(i + 1) is PdfDictionary label)
                {
                    result[(int)key.Value] = ReadLabel(label);
                }
            }
        }

        if (node.Get<PdfArray>(PdfNames.Kids) is { } kids && visited.Add(kids))
        {
            kids.Track(_document.Objects.ChangeScope);
            foreach (var kid in kids)
            {
                if (PdfReference.ResolveIfReference(kid) is PdfDictionary child)
                {
                    ReadNode(child, result, visited, depth + 1);
                }
            }
        }
    }

    private PdfPageLabel ReadLabel(PdfDictionary dictionary)
    {
        dictionary.Track(_document.Objects.ChangeScope);
        var style = dictionary.GetName(StyleName)?.Value switch
        {
            "D" => PdfPageLabelStyle.Decimal,
            "R" => PdfPageLabelStyle.UppercaseRoman,
            "r" => PdfPageLabelStyle.LowercaseRoman,
            "A" => PdfPageLabelStyle.UppercaseLetters,
            "a" => PdfPageLabelStyle.LowercaseLetters,
            _ => PdfPageLabelStyle.None,
        };
        var start = dictionary.GetInteger(StartName, 1);
        return new PdfPageLabel(style, dictionary.GetText(PrefixName), (int)Math.Clamp(start, 1, int.MaxValue));
    }

    /// <summary>Writes the ranges as one node (7.9.7).</summary>
    private void Write(SortedDictionary<int, PdfPageLabel> ranges)
    {
        if (ranges.Count == 0)
        {
            Clear();
            return;
        }

        var nums = new PdfArray();
        foreach (var (index, label) in ranges)
        {
            var dictionary = new PdfDictionary { [PdfNames.Type] = PageLabelName };
            var style = label.Style switch
            {
                PdfPageLabelStyle.Decimal => "D",
                PdfPageLabelStyle.UppercaseRoman => "R",
                PdfPageLabelStyle.LowercaseRoman => "r",
                PdfPageLabelStyle.UppercaseLetters => "A",
                PdfPageLabelStyle.LowercaseLetters => "a",
                _ => null,
            };
            if (style is not null)
            {
                dictionary[StyleName] = PdfName.Create(style);
            }

            if (label.Prefix is not null)
            {
                dictionary[PrefixName] = PdfString.FromText(label.Prefix);
            }

            if (label.StartNumber != 1)
            {
                dictionary[StartName] = PdfInteger.Get(label.StartNumber);
            }

            nums.Add(PdfInteger.Get(index));
            nums.Add(dictionary);
        }

        if (_document.Catalog[PageLabelsName] is PdfReference reference && reference.Resolve() is PdfDictionary existing)
        {
            existing.Remove(PdfNames.Kids);
            existing.Remove(PdfNames.Limits);
            existing[NumsName] = nums;
        }
        else
        {
            _document.Catalog[PageLabelsName] = _document.Objects.Add(new PdfDictionary { [NumsName] = nums });
        }
    }

    /// <summary>The ranges of the tree, sorted by the index of their first page, and the state of the objects they were read from.</summary>
    private sealed record Snapshot(PdfObject? Root, long Version, int[] Keys, PdfPageLabel[] Labels);
}
