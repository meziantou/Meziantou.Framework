using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The dictionaries left to visit and those already visited by a walk of a tree of a document, such as its outline or its
/// structure: each one is visited once, however deep it is, so a walk is bounded by the size of the file. The memory is
/// reused by the next walks: an operation repeated for each page does not allocate it again.
/// </summary>
internal sealed class StructureWalk
{
    private readonly HashSet<PdfDictionary> _visited = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(PdfArray Kids, bool IsRemoved)> _kids = [];
    private readonly Stack<PdfDictionary> _pending = new();

    /// <summary>Starts a walk from a root.</summary>
    public void Start(PdfDictionary root)
    {
        Clear();
        Push(root);
    }

    /// <summary>Adds a dictionary to visit.</summary>
    /// <returns><see langword="false"/> when it was already added.</returns>
    public bool Push(PdfDictionary dictionary)
    {
        if (!_visited.Add(dictionary))
            return false;

        _pending.Push(dictionary);
        return true;
    }

    /// <summary>
    /// Records that the kids of a node are read. Several nodes can refer to the same array: its dictionaries are visited
    /// once, so it is read once.
    /// </summary>
    /// <param name="kids">The kids.</param>
    /// <param name="isRemoved">Whether the content of the node is removed: such a walk reads again an array that another node kept.</param>
    /// <returns><see langword="false"/> when the array was already read.</returns>
    public bool TryEnter(PdfArray kids, bool isRemoved = false) => _kids.Add((kids, isRemoved));

    public bool TryPop([NotNullWhen(true)] out PdfDictionary? dictionary) => _pending.TryPop(out dictionary);

    /// <summary>Forgets the dictionaries of the walk, which would otherwise be kept in memory.</summary>
    public void Clear()
    {
        _visited.Clear();
        _kids.Clear();
        _pending.Clear();
    }
}
