using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Security;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Copies objects of a document into another one: the indirect objects they reach are copied once (an object imported
/// again is shared), with their references renumbered in the target. The copy stops at the pages and at their
/// annotations: a reference to one of them becomes the reference to its copy, as soon as the page is imported, or the null
/// object. It stops at the structure tree too, which is not imported.
/// </summary>
internal sealed class PdfObjectImporter
{
    private const int MaxDepth = 256;

    private static readonly PdfName SDName = PdfName.Create("SD");
    private static readonly PdfName StructElemName = PdfName.Create("StructElem");

    private readonly PdfDocument _source;
    private readonly PdfDocument _target;
    private readonly Dictionary<PdfReference, PdfReference> _references = [];
    private readonly Dictionary<PdfReference, List<Action<PdfReference>>> _pendingReferences = [];
    private bool _isOptionalContentImported;

    public PdfObjectImporter(PdfDocument source, PdfDocument target)
    {
        _source = source;
        _target = target;
    }

    /// <summary>Records the copy of a page or of an annotation, so that the references to the source object become references to it. The last copy replaces the previous ones.</summary>
    public void Map(PdfReference source, PdfReference target)
    {
        _references[source] = target;
        if (_pendingReferences.Remove(source, out var fixups))
        {
            foreach (var fixup in fixups)
            {
                fixup(target);
            }
        }
    }

    /// <summary>Copies the entries of a dictionary to a dictionary of the target.</summary>
    public void CopyEntries(PdfDictionary source, PdfDictionary target) => CopyEntries(source, target, depth: 0);

    /// <summary>Copies an object. A direct object is copied, an indirect object is copied once.</summary>
    public PdfObject Copy(PdfObject value) => Copy(value, depth: 0, fixup: null);

    private PdfObject Copy(PdfObject value, int depth, Action<PdfReference>? fixup)
    {
        if (depth > MaxDepth)
            throw new InvalidPdfContentException("The objects of the page are nested too deeply to be imported");

        switch (value)
        {
            case PdfReference reference:
                return CopyReference(reference, depth, fixup);

            case PdfDictionary dictionary:
                var copy = new PdfDictionary(dictionary.Count);
                CopyEntries(dictionary, copy, depth);
                return copy;

            case PdfArray array:
                var items = new PdfArray();
                for (var i = 0; i < array.Count; i++)
                {
                    var index = i;
                    items.Add(Copy(array[i], depth + 1, target => items[index] = target));
                }

                return items;

            case PdfStream stream:
                var streamCopy = new PdfStream();
                FillStream(stream, streamCopy, depth);
                return streamCopy;

            default:
                // Names, numbers, strings, booleans and null are not changed once created
                return value;
        }
    }

    private PdfObject CopyReference(PdfReference reference, int depth, Action<PdfReference>? fixup)
    {
        if (_references.TryGetValue(reference, out var existing))
            return existing;

        var resolved = reference.Resolve();
        if (resolved is PdfDictionary node)
        {
            // A page that is not imported yet, or an annotation of such a page: the reference is set when it is
            var isAnnotation = IsAnnotation(node);
            if (isAnnotation || node.IsType(PdfNames.Page))
            {
                if (fixup is not null)
                {
                    if (!_pendingReferences.TryGetValue(reference, out var fixups))
                    {
                        fixups = [];
                        _pendingReferences[reference] = fixups;
                    }

                    fixups.Add(fixup);
                }

                return PdfNull.Instance;
            }

            // An element of the structure leads to its parents, then to the structure of all the pages
            if (node.IsType(PdfNames.Pages) || IsStructure(node))
                return PdfNull.Instance;
        }

        switch (resolved)
        {
            case PdfDictionary dictionary:
            {
                // Registered before its entries are copied, so that a cycle reaches the copy
                var copy = new PdfDictionary(dictionary.Count);
                var target = _target.Objects.Add(copy);
                _references[reference] = target;
                CopyEntries(dictionary, copy, depth);
                return target;
            }

            case PdfStream stream:
            {
                var copy = new PdfStream();
                var target = _target.Objects.Add(copy);
                _references[reference] = target;
                FillStream(stream, copy, depth);
                return target;
            }

            case PdfArray array:
            {
                var copy = new PdfArray();
                var target = _target.Objects.Add(copy);
                _references[reference] = target;
                for (var i = 0; i < array.Count; i++)
                {
                    var index = i;
                    copy.Add(Copy(array[i], depth + 1, page => copy[index] = page));
                }

                return target;
            }

            case PdfNull:
                return PdfNull.Instance;

            case PdfReference inner:
            {
                // An indirect object whose value is a reference (fuzz regression): the copy is that of the object at the
                // end of the chain. A cycle of such objects leads to no object: it is the null object
                var chain = new HashSet<PdfReference> { reference };
                while (inner.Resolve() is PdfReference next)
                {
                    if (!chain.Add(inner))
                        return PdfNull.Instance;

                    inner = next;
                }

                var target = Copy(inner, depth + 1, fixup);
                if (target is PdfReference targetReference)
                {
                    _references[reference] = targetReference;
                }

                return target;
            }

            default:
            {
                var target = _target.Objects.Add(resolved);
                _references[reference] = target;
                return target;
            }
        }
    }

    /// <summary>Gets a value indicating whether a dictionary is an annotation, whose <c>/Type</c> is optional (Table 166).</summary>
    private static bool IsAnnotation(PdfDictionary dictionary)
    {
        if (dictionary.ContainsKey(PdfNames.Type))
            return dictionary.IsType(PdfNames.Annot);

        return dictionary.GetName(PdfNames.Subtype) is not null && dictionary.GetResolved(PdfNames.Rect) is PdfArray;
    }

    /// <summary>Gets a value indicating whether a dictionary is the root or an element of the structure tree. The <c>/Type</c> of an element is optional (Table 355): its type (<c>/S</c>) and its parent are required.</summary>
    private static bool IsStructure(PdfDictionary dictionary)
    {
        if (dictionary.ContainsKey(PdfNames.Type))
            return dictionary.IsType(StructElemName) || dictionary.IsType(PdfNames.StructTreeRoot);

        if (dictionary.GetName(PdfNames.S) is null || dictionary.GetResolved(PdfNames.P) is not PdfDictionary parent)
            return false;

        // The parent is the root, whose /Type is required, or an element, whose /S is required. The /P of other dictionaries
        // with an /S is not a parent: the play parameters of a media rendition, the permissions of a media clip (13.2)...
        if (parent.ContainsKey(PdfNames.Type))
            return parent.IsType(StructElemName) || parent.IsType(PdfNames.StructTreeRoot);

        return parent.GetName(PdfNames.S) is not null || parent.ContainsKey(PdfNames.K);
    }

    private void CopyEntries(PdfDictionary source, PdfDictionary target, int depth)
    {
        foreach (var (key, value) in source)
        {
            // The structure destination of an action (12.6.4.2): the structure is not imported, /D has the page
            if (key == SDName && source.GetName(PdfNames.S) == PdfNames.GoTo)
                continue;

            var entryKey = key;
            target[key] = Copy(value, depth + 1, page => target[entryKey] = page);
        }
    }

    private void FillStream(PdfStream source, PdfStream target, int depth)
    {
        CopyEntries(source.Dictionary, target.Dictionary, depth);

        // The key of the marked content of a form is one of the parent tree of the source: the structure is not imported
        target.Dictionary.Remove(PdfNames.StructParents);

        // The crypt filters belong to the encryption of the source
        SecurityHandler.RemoveCryptFilters(target.Dictionary);

        // The data, decrypted when the source was read, is kept encoded with its filters
        var encoded = source.EncodedData;
        target.SetData(encoded, compressible: source.IsCompressible && !source.Dictionary.ContainsKey(PdfNames.Filter));
        target.DecodeLimits = source.DecodeLimits;
    }

    /// <summary>Gets the importer of a source document into a target document: the same for every import, so that the objects imported several times are shared.</summary>
    public static PdfObjectImporter Get(PdfDocument source, PdfDocument target)
    {
        // The objects of the embedded fonts of a document are written when it is saved: the import needs them now
        source.WriteEmbeddedFonts();

        if (!target.Importers.TryGetValue(source, out var importer))
        {
            importer = new PdfObjectImporter(source, target);
            target.Importers.Add(source, importer);
        }

        return importer;
    }

    /// <summary>
    /// Imports the optional content properties of the source when an object copied uses one of its groups: without them, a
    /// group that is off would be visible in the target. They are imported once.
    /// </summary>
    public void ImportOptionalContent()
    {
        if (!_isOptionalContentImported && OptionalContentImporter.IsUsed(_source, _references))
        {
            _isOptionalContentImported = true;
            OptionalContentImporter.Import(_source, _target, this);
        }
    }

    /// <summary>Gets the source document.</summary>
    public PdfDocument Source => _source;
}
