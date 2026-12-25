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

    public bool TryPop([NotNullWhen(true)] out PdfDictionary? dictionary) => _pending.TryPop(out dictionary);

    /// <summary>Forgets the dictionaries of the walk, which would otherwise be kept in memory.</summary>
    public void Clear()
    {
        _visited.Clear();
        _pending.Clear();
    }
}
