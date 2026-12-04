using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Finds the objects that the revisions appended after a signed revision added or changed, and what each change is: the
/// cross-reference entries of the two revisions are compared, then the objects whose entry changed, and each changed
/// object is classified from the structure of the document (the form fields, the annotations of the pages, the document
/// security store).
/// </summary>
/// <remarks>
/// A dictionary that holds others (the catalog, the interactive form, a page, an array of annotations or of fields) is
/// classified by the entries that changed: a page whose only change is a new widget of a signature is a signature. What
/// an object of the signed revision is comes from that revision too: an update cannot turn the content of a page into the
/// appearance of an annotation to change it.
/// </remarks>
internal sealed class PdfModificationAnalyzer
{
    private const int MaxReachableDepth = 16;
    private const int MaxReachableObjects = 100_000;
    private const int MaxPageContentObjects = 10_000_000;

    private readonly PdfDocument _signed;
    private readonly PdfDocument _current;
    private readonly StructureMap _signedMap;
    private readonly StructureMap _currentMap;
    private readonly HashSet<int> _objectStreams;
    private readonly Dictionary<int, bool> _changedContainers = [];
    private readonly int _catalogNumber;
    private readonly int _formNumber;
    private readonly int _fieldsNumber;

    private PdfModificationAnalyzer(PdfDocument signed, PdfDocument current)
    {
        _signed = signed;
        _current = current;
        _signedMap = new StructureMap(signed);
        _currentMap = new StructureMap(current);
        _objectStreams = [.. current.Objects.Entries.Where(entry => entry.State is not IndirectObjectState.Free && entry.ContainerNumber > 0).Select(entry => entry.ContainerNumber)];
        _catalogNumber = (current.Trailer[PdfNames.Root] as PdfReference)?.ObjectNumber ?? -1;
        _formNumber = (current.Catalog[PdfNames.AcroForm] as PdfReference)?.ObjectNumber ?? -1;
        _fieldsNumber = (current.Catalog.GetResolved(PdfNames.AcroForm) as PdfDictionary)?[PdfSignatureFields.FieldsName] is PdfReference fields ? fields.ObjectNumber : -1;
    }

    /// <summary>Compares the signed revision with the current document.</summary>
    public static List<PdfModification> Compare(PdfDocument signed, PdfDocument current)
    {
        return new PdfModificationAnalyzer(signed, current).CompareObjects();
    }

    /// <summary>Gets a value indicating whether a certification and a field lock allow a modification (12.8.2.2.2 and 12.8.2.4).</summary>
    public static bool IsPermitted(PdfModification modification, PdfCertificationLevel? level, PdfFieldLock? fieldLock)
    {
        if (level is { } certification)
        {
            var allowed = modification.Kind switch
            {
                // The validation data and the document time stamps of PAdES are allowed by every level (ETSI EN 319 142-1, 5.4)
                PdfModificationKind.ValidationData or PdfModificationKind.DocumentTimestamp => true,
                PdfModificationKind.Signature or PdfModificationKind.FormFilling => certification >= PdfCertificationLevel.FormFilling,
                PdfModificationKind.Annotation => certification >= PdfCertificationLevel.FormFillingAndAnnotations,
                _ => false,
            };
            if (!allowed)
                return false;
        }

        // A locked field keeps the value and the appearance it had when the document was signed
        if (fieldLock is not null && !modification.IsNewObject && modification.FieldName is { } fieldName && modification.Kind is PdfModificationKind.FormFilling or PdfModificationKind.Signature && fieldLock.IsLocked(fieldName))
            return false;

        return true;
    }

    private static int Severity(PdfModificationKind kind) => kind switch
    {
        PdfModificationKind.ValidationData or PdfModificationKind.DocumentTimestamp => 0,
        _ => (int)kind - 1,
    };

    private static PdfModificationKind Max(PdfModificationKind? left, PdfModificationKind right) => left is { } value && Severity(value) >= Severity(right) ? value : right;

    private List<PdfModification> CompareObjects()
    {
        var result = new List<PdfModification>();

        // The trailer is no object: an update that changes the catalog, the encryption or the identifier of the file changes
        // the document without changing the cross-reference entry of an object. It is reported as the object 0, which is
        // always free (7.5.4)
        if (IsTrailerChanged())
        {
            result.Add(new PdfModification(0, PdfModificationKind.Other, fieldName: null, isNewObject: false));
        }

        // An entry whose offset did not change locates the same object in both revisions only when the signed revision has
        // the object at this offset, and its bytes do not depend on the end of the revision: otherwise the bytes of an
        // update change the object (the last object of this number, a stream whose /Length goes past the revision)
        foreach (var entry in _current.Objects.Entries.Where(entry => entry.State is not IndirectObjectState.Free).OrderBy(entry => entry.Reference.ObjectNumber))
        {
            var number = entry.Reference.ObjectNumber;
            var old = _signed.Objects.GetEntry(number);
            var isNew = old is null || old.State is IndirectObjectState.Free || old.Reference.Generation != entry.Reference.Generation;
            if (!isNew && old!.Offset == entry.Offset && old.ContainerNumber == entry.ContainerNumber && old.IndexInContainer == entry.IndexInContainer && !IsChangedContainer(entry.ContainerNumber) && IsAtItsEntry(old))
                continue;

            var value = _current.Objects.Resolve(entry.Reference);
            var oldValue = isNew ? null : _signed.Objects.Resolve(old!.Reference);
            if ((oldValue is null && value is PdfNull) || (oldValue is not null && AreEqual(oldValue, value)))
                continue;

            // The structure of the file: the objects of the object streams are compared one by one
            if (IsFileStructure(number, value, oldValue))
                continue;

            var (kind, fieldName) = Classify(number, value, oldValue, isNew);
            if (kind is { } modificationKind)
            {
                result.Add(new PdfModification(number, modificationKind, fieldName, isNew));
            }
        }

        // The objects the current document no longer has. An object of another generation with the same number removes the
        // signed one too: the references to the signed object resolve to the null object (7.3.10)
        foreach (var entry in _signed.Objects.Entries.Where(entry => entry.State is not IndirectObjectState.Free))
        {
            if (_current.Objects.GetEntry(entry.Reference.ObjectNumber) is not { State: not IndirectObjectState.Free } current || current.Reference.Generation != entry.Reference.Generation)
            {
                result.Add(new PdfModification(entry.Reference.ObjectNumber, PdfModificationKind.Other, fieldName: null, isNewObject: false));
            }
        }

        return result;
    }

    /// <summary>
    /// Gets a value indicating whether the trailer of the current document gives another catalog (/Root, 7.5.5), another
    /// encryption (/Encrypt, 7.6), or another first part of the identifier of the file (/ID, 14.4) than the signed revision:
    /// another catalog is another document, even made of objects of the signed revision, and the keys of an encrypted file
    /// are computed from its encryption dictionary and from the first part of its identifier (7.6.4.3.2), so that the
    /// strings and the streams of the objects whose entries did not change are read differently. The second part of the
    /// identifier changes with each update (14.4), and a file without identifier that is not encrypted may get one.
    /// </summary>
    private bool IsTrailerChanged()
    {
        var signed = _signed.Trailer;
        var current = _current.Trailer;
        if (!AreSameEntry(signed[PdfNames.Root], current[PdfNames.Root]) || !AreSameEntry(signed[PdfNames.Encrypt], current[PdfNames.Encrypt]))
            return true;

        var signedId = GetFirstId(signed);
        if (signedId is null && signed[PdfNames.Encrypt] is null or PdfNull)
            return false;

        return !(signedId ?? []).AsSpan().SequenceEqual(GetFirstId(current) ?? []);

        static byte[]? GetFirstId(PdfDictionary trailer) => trailer.GetResolved(PdfNames.ID) is PdfArray ids && ids.TryGetResolved<PdfString>(0, out var first) ? first.Span.ToArray() : null;

        static bool AreSameEntry(PdfObject? left, PdfObject? right) => (left, right) switch
        {
            (null or PdfNull, null or PdfNull) => true,
            (PdfReference leftReference, PdfReference rightReference) => leftReference.ObjectNumber == rightReference.ObjectNumber && leftReference.Generation == rightReference.Generation,
            (null or PdfNull or PdfReference, _) or (_, null or PdfNull or PdfReference) => false,
            _ => AreEqual(left, right),
        };
    }

    /// <summary>Gets a value indicating whether an object stream was written again after the signed revision: its objects may have changed although their cross-reference entries did not.</summary>
    private bool IsChangedContainer(int number)
    {
        if (number <= 0)
            return false;

        if (!_changedContainers.TryGetValue(number, out var result))
        {
            result = _signed.Objects.GetEntry(number) is not { } old || _current.Objects.GetEntry(number) is not { } entry || old.Offset != entry.Offset || old.ContainerNumber != entry.ContainerNumber || !IsAtItsEntry(old);
            _changedContainers[number] = result;
        }

        return result;
    }

    /// <summary>
    /// Gets a value indicating whether the signed revision has the object of an entry at the offset of the entry, and the
    /// bytes of the object do not depend on the end of the revision: the same entry in the current document locates the
    /// same object. An object of an object stream is the same when the object stream is (<see cref="IsChangedContainer"/>).
    /// </summary>
    private bool IsAtItsEntry(IndirectObjectEntry entry)
    {
        if (entry.ContainerNumber > 0)
            return true;

        // The objects of a repaired file end at the next object, which an update can add
        if (_signed.Reader is not { IsRepaired: false } reader || _current.Reader is not { IsRepaired: false })
            return false;

        _signed.Objects.Resolve(entry.Reference);
        return !reader.IsAffectedByAppendedBytes(entry.Reference.ObjectNumber);
    }

    /// <summary>
    /// Gets a value indicating whether an object is part of the structure of the file, whatever its value: a
    /// cross-reference stream, or an object stream that contains objects of the document. A stream that declares such a
    /// type in place of another object is a change of this object, and so is a stream that the document uses (the content
    /// of a page, an appearance, a signature, ...), whatever type it declares: a reader uses it as what the document
    /// references it for.
    /// </summary>
    private bool IsFileStructure(int number, PdfObject value, PdfObject? oldValue)
    {
        if (GetType(value) is not { } type || (oldValue is not (null or PdfNull) && GetType(oldValue) != type))
            return false;

        if (_signedMap.IsUsed(number) || _currentMap.IsUsed(number))
            return false;

        return type == "XRef" || _objectStreams.Contains(number);

        static string? GetType(PdfObject value) => value is PdfStream stream && stream.Dictionary.GetName(PdfNames.Type)?.Value is "XRef" or "ObjStm" ? stream.Dictionary.GetName(PdfNames.Type)!.Value : null;
    }

    private (PdfModificationKind? Kind, string? FieldName) Classify(int number, PdfObject value, PdfObject? oldValue, bool isNew)
    {
        if (number == _catalogNumber)
            return (CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, ClassifyCatalogEntry), null);

        // The content of the pages is never the appearance of an annotation or of a field, even when they share objects
        if (!isNew && (_signedMap.PageContents.Contains(number) || !_signedMap.IsComplete))
            return (PdfModificationKind.Other, null);

        if (number == _formNumber)
            return (CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, ClassifyFormEntry), null);

        if (number == _fieldsNumber)
            return (CompareArrays(oldValue as PdfArray, value as PdfArray, removed: PdfModificationKind.Other), null);

        if (_signedMap.Pages.Contains(number) || _currentMap.Pages.Contains(number))
            return (CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, ClassifyPageEntry), null);

        if (_currentMap.AnnotationArrays.Contains(number) && (isNew || _signedMap.AnnotationArrays.Contains(number)))
            return (CompareArrays(oldValue as PdfArray, value as PdfArray, removed: PdfModificationKind.Annotation), null);

        var known = _currentMap.Known.TryGetValue(number, out var currentKnown) ? currentKnown : default;
        if (value is PdfNull)
        {
            // A removal: only the annotations can be removed
            var isAnnotation = known.Kind is PdfModificationKind.Annotation && _signedMap.Known.TryGetValue(number, out var removed) && removed.Kind is PdfModificationKind.Annotation;
            return (isAnnotation ? PdfModificationKind.Annotation : PdfModificationKind.Other, known.FieldName);
        }

        if (known.IsMapped)
        {
            // A new field is not the filling of a form
            if (known.IsField && known.Kind == PdfModificationKind.FormFilling && oldValue is null)
                return (PdfModificationKind.Other, known.FieldName);

            if (isNew)
                return (known.Kind, known.FieldName);

            if (_signedMap.Known.TryGetValue(number, out var signedKnown))
            {
                // A document time stamp in a signature field that was not signed is a document time stamp; otherwise the object
                // stays what it was
                var isNewTimestamp = known.Kind == PdfModificationKind.DocumentTimestamp && signedKnown.Kind == PdfModificationKind.Signature && known.IsField && signedKnown.IsField && oldValue is PdfDictionary oldField && oldField.GetResolved(PdfSignatureFields.ValueName) is not PdfDictionary;
                return (isNewTimestamp ? known.Kind : Max(signedKnown.Kind, known.Kind), known.FieldName);
            }
        }

        return (PdfModificationKind.Other, null);
    }

    private PdfModificationKind? ClassifyCatalogEntry(PdfName key, PdfObject? oldValue, PdfObject? value) => key.Value switch
    {
        "DSS" or "Extensions" => PdfModificationKind.ValidationData,
        "Perms" => PdfModificationKind.Signature,
        "AcroForm" when oldValue is null || (oldValue is PdfReference && value is PdfReference) => ClassifyNewForm(value),
        "AcroForm" => CompareEntries(PdfReference.ResolveIfReference(oldValue ?? PdfNull.Instance) as PdfDictionary, PdfReference.ResolveIfReference(value ?? PdfNull.Instance) as PdfDictionary, ClassifyFormEntry),
        _ => PdfModificationKind.Other,
    };

    /// <summary>A form added to the catalog: what its fields are.</summary>
    private PdfModificationKind? ClassifyNewForm(PdfObject? value)
    {
        if (PdfReference.ResolveIfReference(value ?? PdfNull.Instance) is not PdfDictionary form)
            return PdfModificationKind.Other;

        PdfModificationKind? result = null;
        if (form.GetResolved(PdfSignatureFields.FieldsName) is PdfArray fields)
        {
            foreach (var field in fields)
            {
                result = Max(result, GetAddedKind(field));
            }
        }

        return result ?? PdfModificationKind.Signature;
    }

    private PdfModificationKind? ClassifyFormEntry(PdfName key, PdfObject? oldValue, PdfObject? value) => key.Value switch
    {
        "Fields" => CompareArrays(PdfReference.ResolveIfReference(oldValue ?? PdfNull.Instance) as PdfArray, PdfReference.ResolveIfReference(value ?? PdfNull.Instance) as PdfArray, removed: PdfModificationKind.Other),
        "SigFlags" => PdfModificationKind.Signature,
        "DR" or "DA" or "NeedAppearances" => PdfModificationKind.FormFilling,
        _ => PdfModificationKind.Other,
    };

    private PdfModificationKind? ClassifyPageEntry(PdfName key, PdfObject? oldValue, PdfObject? value)
    {
        if (key != PdfNames.Annots)
            return PdfModificationKind.Other;

        // An array of annotations that is an object of its own is compared on its own
        if (oldValue is PdfReference oldReference && value is PdfReference reference && oldReference.ObjectNumber == reference.ObjectNumber)
            return null;

        return CompareArrays(PdfReference.ResolveIfReference(oldValue ?? PdfNull.Instance) as PdfArray, PdfReference.ResolveIfReference(value ?? PdfNull.Instance) as PdfArray, removed: PdfModificationKind.Annotation);
    }

    /// <summary>The most significant change of the entries of a dictionary: <see langword="null"/> when no entry changed.</summary>
    private static PdfModificationKind? CompareEntries(PdfDictionary? old, PdfDictionary? current, Func<PdfName, PdfObject?, PdfObject?, PdfModificationKind?> classify)
    {
        if (old is null || current is null)
            return PdfModificationKind.Other;

        PdfModificationKind? result = null;
        foreach (var (key, value) in current)
        {
            var oldValue = old[key];
            if (oldValue is null || !AreEqual(oldValue, value))
            {
                if (classify(key, oldValue, value) is { } kind)
                {
                    result = Max(result, kind);
                }
            }
        }

        foreach (var (key, oldValue) in old)
        {
            if (!current.ContainsKey(key) && classify(key, oldValue, null) is { } kind)
            {
                result = Max(result, kind);
            }
        }

        return result;
    }

    /// <summary>The most significant change of an array of references: what the items added are, and the kind of a removal.</summary>
    private PdfModificationKind? CompareArrays(PdfArray? old, PdfArray? current, PdfModificationKind removed)
    {
        current ??= [];
        old ??= [];
        var oldNumbers = new HashSet<int>();
        foreach (var item in old)
        {
            if (item is not PdfReference reference)
                return PdfModificationKind.Other;

            oldNumbers.Add(reference.ObjectNumber);
        }

        PdfModificationKind? result = null;
        var currentNumbers = new HashSet<int>();
        foreach (var item in current)
        {
            if (item is not PdfReference reference)
                return PdfModificationKind.Other;

            currentNumbers.Add(reference.ObjectNumber);
            if (!oldNumbers.Contains(reference.ObjectNumber))
            {
                result = Max(result, GetAddedKind(reference));
            }
        }

        if (!oldNumbers.IsSubsetOf(currentNumbers))
        {
            result = Max(result, removed);
        }

        return result;
    }

    /// <summary>What an item added to an array of fields or of annotations is: a new field that is not a signature is another change.</summary>
    private PdfModificationKind GetAddedKind(PdfObject item)
    {
        if (item is not PdfReference reference || !_currentMap.Known.TryGetValue(reference.ObjectNumber, out var known))
            return PdfModificationKind.Other;

        return known.Kind == PdfModificationKind.FormFilling && _signed.Objects.GetEntry(reference.ObjectNumber) is null ? PdfModificationKind.Other : known.Kind;
    }

    /// <summary>Gets a value indicating whether two objects are written the same; streams have the same data.</summary>
    private static bool AreEqual(PdfObject left, PdfObject right)
    {
        if (left is PdfStream leftStream && right is PdfStream rightStream)
            return AreEqual(leftStream.Dictionary, rightStream.Dictionary) && leftStream.EncodedData.Span.SequenceEqual(rightStream.EncodedData.Span);

        if (left.GetType() != right.GetType())
            return false;

        try
        {
            var leftWriter = new PdfByteWriter(64);
            var rightWriter = new PdfByteWriter(64);
            PdfObjectSerializer.Write(leftWriter, left, ReferenceWriter.Identity);
            PdfObjectSerializer.Write(rightWriter, right, ReferenceWriter.Identity);
            return leftWriter.WrittenSpan.SequenceEqual(rightWriter.WrittenSpan);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>What an object of a document is.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct KnownObject(PdfModificationKind Kind, string? FieldName, bool IsField)
    {
        /// <summary>Gets a value indicating whether the object was found, which it is not in the default value.</summary>
        public bool IsMapped { get; } = true;
    }

    /// <summary>Maps the objects of a document to what they are: the pages and their contents, the signatures and the fields, the annotations, the document security store.</summary>
    private sealed class StructureMap
    {
        private static readonly PdfName[] PaintingEntries = [PdfNames.Contents, PdfNames.Resources, PdfName.Create("Group")];

        private readonly int _catalogNumber;
        private int _reachableBudget = MaxReachableObjects;

        public StructureMap(PdfDocument document)
        {
            // All the pages first: an annotation of a page can reference another page
            _catalogNumber = (document.Trailer[PdfNames.Root] as PdfReference)?.ObjectNumber ?? -1;
            foreach (var page in document.Pages)
            {
                Pages.Add(page.Reference.ObjectNumber);
            }

            MarkPageContents(document);
            foreach (var field in PdfSignatureFields.GetFields(document))
            {
                var kind = PdfModificationKind.FormFilling;
                var value = field.Field.GetResolved(PdfSignatureFields.ValueName);
                if (field.Type == "Sig")
                {
                    kind = value is PdfDictionary signature && PdfSignatureFields.IsDocumentTimestamp(signature) ? PdfModificationKind.DocumentTimestamp : PdfModificationKind.Signature;
                    if (field.Field[PdfSignatureFields.ValueName] is PdfReference signatureReference)
                    {
                        MarkReachable(signatureReference, kind, field.Name);
                    }
                }

                if (field.Reference is { } reference)
                {
                    Known.TryAdd(reference.ObjectNumber, new KnownObject(kind, field.Name, IsField: true));
                }

                // The widgets of the field, and their appearances
                MarkAppearances(field.Field, kind, field.Name);
                if (field.Field.GetResolved(PdfNames.Kids) is PdfArray kids)
                {
                    foreach (var kid in kids)
                    {
                        if (kid is PdfReference kidReference && kidReference.Resolve() is PdfDictionary widget && !widget.ContainsKey(PdfSignatureFields.FieldNameName))
                        {
                            Known.TryAdd(kidReference.ObjectNumber, new KnownObject(kind, field.Name, IsField: false));
                            MarkAppearances(widget, kind, field.Name);
                        }
                    }
                }
            }

            if (document.Catalog[PdfSignatureFields.DssName] is { } store)
            {
                MarkReachable(store, PdfModificationKind.ValidationData, fieldName: null);
            }

            foreach (var page in document.Pages)
            {
                if (page.Dictionary[PdfNames.Annots] is PdfReference annotationsReference)
                {
                    AnnotationArrays.Add(annotationsReference.ObjectNumber);
                }

                if (page.Dictionary.GetResolved(PdfNames.Annots) is not PdfArray annotations)
                    continue;

                foreach (var annotation in annotations)
                {
                    if (annotation is PdfReference annotationReference && !Known.ContainsKey(annotationReference.ObjectNumber))
                    {
                        MarkReachable(annotationReference, PdfModificationKind.Annotation, fieldName: null);
                    }
                }
            }
        }

        /// <summary>Finds the objects that paint the pages: their contents, and their resources, inherited or not.</summary>
        private void MarkPageContents(PdfDocument document)
        {
            var parents = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var budget = MaxPageContentObjects;
            foreach (var page in document.Pages)
            {
                for (var node = page.Dictionary; node is not null && parents.Add(node); node = node.Get<PdfDictionary>(PdfSignatureFields.ParentName))
                {
                    foreach (var key in PaintingEntries)
                    {
                        if (node[key] is { } value)
                        {
                            Walk(value, ref budget, int.MaxValue, PageContents.Add);
                        }
                    }
                }
            }

            IsComplete = budget > 0;
        }

        private void MarkAppearances(PdfDictionary widget, PdfModificationKind kind, string? fieldName)
        {
            if (widget[PdfSignatureFields.AppearanceName] is { } appearances)
            {
                MarkReachable(appearances, kind, fieldName);
            }
        }

        /// <summary>Marks the objects reachable from an object that are not marked yet, within a bound.</summary>
        private void MarkReachable(PdfObject root, PdfModificationKind kind, string? fieldName)
        {
            Walk(root, ref _reachableBudget, MaxReachableDepth, number => !PageContents.Contains(number) && Known.TryAdd(number, new KnownObject(kind, fieldName, IsField: false)));
        }

        /// <summary>Walks the objects reachable from an object, as long as they are added.</summary>
        private void Walk(PdfObject root, ref int budget, int maxDepth, Func<int, bool> add)
        {
            var stack = new Stack<(PdfObject Value, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0 && budget > 0)
            {
                var (value, depth) = stack.Pop();
                budget--;
                if (depth > maxDepth)
                    continue;

                switch (value)
                {
                    case PdfReference reference:
                        // The parents of the fields and the pages are not part of what is reachable from an annotation
                        if (reference.ObjectNumber == _catalogNumber || Pages.Contains(reference.ObjectNumber) || !add(reference.ObjectNumber))
                            continue;

                        stack.Push((reference.Resolve(), depth + 1));
                        break;

                    case PdfArray array:
                        foreach (var item in array)
                        {
                            if (item is PdfReference or PdfArray or PdfDictionary)
                            {
                                stack.Push((item, depth + 1));
                            }
                        }

                        break;

                    case PdfDictionary dictionary:
                        foreach (var (key, item) in dictionary)
                        {
                            if (key != PdfNames.P && key != PdfSignatureFields.ParentName && key != PdfName.Create("Data"))
                            {
                                stack.Push((item, depth + 1));
                            }
                        }

                        break;

                    case PdfStream stream:
                        stack.Push((stream.Dictionary, depth + 1));
                        break;
                }
            }
        }

        public Dictionary<int, KnownObject> Known { get; } = [];

        public HashSet<int> Pages { get; } = [];

        public HashSet<int> AnnotationArrays { get; } = [];

        /// <summary>Gets the objects that paint the pages.</summary>
        public HashSet<int> PageContents { get; } = [];

        /// <summary>Gets a value indicating whether all the objects that paint the pages were found.</summary>
        public bool IsComplete { get; private set; }

        /// <summary>Gets a value indicating whether the document uses an object: it paints a page, or it is a page, a field, an annotation, or what they reference.</summary>
        public bool IsUsed(int number) => PageContents.Contains(number) || Pages.Contains(number) || AnnotationArrays.Contains(number) || Known.ContainsKey(number) || number == _catalogNumber;
    }
}
