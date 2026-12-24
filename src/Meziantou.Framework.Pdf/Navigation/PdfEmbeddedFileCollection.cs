using System.Collections;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The files embedded in a document: the <c>/EmbeddedFiles</c> name tree of the name dictionary of the catalog
/// (ISO 32000-2, 7.7.4, 7.11.4). The files added are also associated with the document (<c>/AF</c> of the catalog,
/// 14.13), as PDF/A-3 and PDF/A-4f require.
/// </summary>
public sealed class PdfEmbeddedFileCollection : IReadOnlyList<PdfEmbeddedFile>
{
    private static readonly PdfName EmbeddedFilesName = PdfName.Create("EmbeddedFiles");

    private readonly PdfDocument _document;
    private Snapshot? _snapshot;

    internal PdfEmbeddedFileCollection(PdfDocument document)
    {
        _document = document;
    }

    /// <summary>Gets the number of files.</summary>
    public int Count => GetSnapshot().Files.Count;

    /// <summary>Gets a file.</summary>
    /// <param name="index">The index, in the order of the keys of the name tree.</param>
    /// <returns>The file.</returns>
    public PdfEmbeddedFile this[int index] => GetSnapshot().Files[index];

    /// <summary>Embeds a file in the document.</summary>
    /// <param name="fileName">The name of the file, the key of the name tree: it is unique in the document.</param>
    /// <param name="data">The content of the file.</param>
    /// <param name="options">The attributes of the file, or <see langword="null"/> for the defaults.</param>
    /// <returns>The file.</returns>
    /// <exception cref="ArgumentException"><paramref name="fileName"/> is empty or the name of another file of the document, or the MIME type is not valid.</exception>
    public PdfEmbeddedFile Add(string fileName, ReadOnlySpan<byte> data, PdfEmbeddedFileOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        var snapshot = GetSnapshot();
        if (snapshot.Names.Contains(fileName))
            throw new ArgumentException($"The document already has a file named '{fileName}'", nameof(fileName));

        var (dictionary, reference) = PdfEmbeddedFile.Create(_document, fileName, data, options);
        var file = new PdfEmbeddedFile(_document, dictionary, reference, fileName);
        var key = PdfString.FromText(fileName);
        if (snapshot.Tree is { } tree && snapshot.IsSorted && tree.Get<PdfArray>(PdfNames.Names) is { } names)
        {
            // The entry is added to the node of the tree: writing the tree again for each file is quadratic
            var index = snapshot.FindIndex(key);
            names.Insert(index * 2, key);
            names.Insert((index * 2) + 1, reference);
            snapshot.Insert(index, key, file);

            // The snapshot has the changes made here
            snapshot.Version = _document.Objects.TrackedVersion;
        }
        else
        {
            PdfNameTree.SetEntries(snapshot.Tree ?? GetTree(create: true)!, [.. snapshot.Tree is null ? [] : PdfNameTree.GetEntries(snapshot.Tree), (key, reference)]);
            _snapshot = null;
        }

        if (_document.Catalog.Get<PdfArray>(PdfEmbeddedFile.AFName) is not { } associated)
        {
            associated = [];
            _document.Catalog[PdfEmbeddedFile.AFName] = associated;
        }

        associated.Add(reference);
        return file;
    }

    /// <summary>Removes a file from the document: from the name tree and from the files associated with the document.</summary>
    /// <param name="file">The file.</param>
    /// <returns><see langword="true"/> when the file was a file of the document.</returns>
    public bool Remove(PdfEmbeddedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (GetTree(create: false) is not { } tree)
            return false;

        var entries = PdfNameTree.GetEntries(tree);
        var index = entries.FindIndex(entry => IsFile(entry.Value, file));
        if (index < 0)
            return false;

        entries.RemoveAt(index);
        if (entries.Count == 0)
        {
            var names = _document.Catalog.Get<PdfDictionary>(PdfNames.Names)!;
            names.Remove(EmbeddedFilesName);
            if (names.Count == 0)
            {
                _document.Catalog.Remove(PdfNames.Names);
            }
        }
        else
        {
            PdfNameTree.SetEntries(tree, entries);
        }

        if (_document.Catalog.Get<PdfArray>(PdfEmbeddedFile.AFName) is { } associated)
        {
            for (var i = associated.Count - 1; i >= 0; i--)
            {
                if (IsFile(associated[i], file))
                {
                    associated.RemoveAt(i);
                }
            }

            if (associated.Count == 0)
            {
                _document.Catalog.Remove(PdfEmbeddedFile.AFName);
            }
        }

        return true;
    }

    /// <summary>Returns an enumerator over the files.</summary>
    /// <returns>The enumerator.</returns>
    /// <remarks>The files are those of the document when the enumeration starts: files can be added and removed during it.</remarks>
    public IEnumerator<PdfEmbeddedFile> GetEnumerator() => GetSnapshot().Files.ToList().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static bool IsFile(PdfObject value, PdfEmbeddedFile file) => (file.Reference is not null && file.Reference.Equals(value)) || ReferenceEquals(PdfReference.ResolveIfReference(value), file.Dictionary);

    private PdfDictionary? GetTree(bool create)
    {
        if (_document.Catalog.Get<PdfDictionary>(PdfNames.Names) is not { } names)
        {
            if (!create)
                return null;

            names = [];
            _document.Catalog[PdfNames.Names] = names;
        }

        if (names.Get<PdfDictionary>(EmbeddedFilesName) is { } tree)
            return tree;

        if (!create)
            return null;

        tree = [];
        names[EmbeddedFilesName] = _document.Objects.Add(tree);
        return tree;
    }

    /// <summary>Gets the files, read again only when an object of the tree changed: a loop on the indexes does not read the tree for each file.</summary>
    private Snapshot GetSnapshot()
    {
        var tree = GetTree(create: false);
        var version = _document.Objects.TrackedVersion;
        if (_snapshot is { } snapshot && ReferenceEquals(snapshot.Tree, tree) && snapshot.Version == version)
            return snapshot;

        snapshot = new Snapshot(tree) { Version = version };
        if (tree is not null)
        {
            var entries = PdfNameTree.GetEntries(tree, trackedBy: _document);
            foreach (var (key, value) in entries)
            {
                snapshot.Names.Add(key.ToText());
                if (PdfReference.ResolveIfReference(value) is PdfDictionary dictionary)
                {
                    snapshot.Insert(snapshot.Files.Count, key, new PdfEmbeddedFile(_document, dictionary, value as PdfReference, key.ToText()));
                }
            }

            // An entry that is not a file, or a tree of several nodes, is written again when a file is added
            snapshot.IsSorted = snapshot.Files.Count == entries.Count && PdfNameTree.IsSortedNode(tree);
        }

        return _snapshot = snapshot;
    }

    private sealed class Snapshot(PdfDictionary? tree)
    {
        private readonly List<PdfString> _keys = [];

        public PdfDictionary? Tree { get; } = tree;

        public long Version { get; set; }

        /// <summary>Gets the files, in the order of the tree.</summary>
        public List<PdfEmbeddedFile> Files { get; } = [];

        /// <summary>Gets the texts of the keys.</summary>
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets or sets a value indicating whether the tree is one node with the files in the order of their keys.</summary>
        public bool IsSorted { get; set; }

        /// <summary>Finds the position of a new key: after the keys that are not after it.</summary>
        public int FindIndex(PdfString key)
        {
            var low = 0;
            var high = _keys.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (PdfNameTree.CompareKeys(_keys[middle], key) <= 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        public void Insert(int index, PdfString key, PdfEmbeddedFile file)
        {
            _keys.Insert(index, key);
            Files.Insert(index, file);
            Names.Add(file.Key!);
        }
    }
}
