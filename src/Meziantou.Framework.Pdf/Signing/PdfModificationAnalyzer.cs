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
    private const int MaxReachableObjects = 10_000_000;
    private const int MaxPageContentObjects = 10_000_000;

    // The entries that place a field in the form
    private static readonly HashSet<PdfName> FieldStructureEntries = [PdfSignatureFields.FieldNameName, PdfSignatureFields.FieldTypeName, PdfSignatureFields.ParentName, PdfNames.Kids];

    // The entries that filling a field changes: its value, and what its widgets show for it inside their rectangles (12.5.6.19, 12.7.4, 12.7.5)
    private static readonly HashSet<PdfName> FilledEntries =
    [
        PdfSignatureFields.ValueName, PdfName.Create("RV"), PdfName.Create("I"), PdfName.Create("TI"),
        PdfSignatureFields.AppearanceName, PdfName.Create("AS"), PdfName.Create("DA"), PdfName.Create("DS"), PdfName.Create("Q"), PdfName.Create("MK"), PdfName.Create("M"),
    ];

    // The other entries that signing an existing signature field changes
    private static readonly HashSet<PdfName> SignedEntries = [PdfSignatureFields.LockName, PdfNames.F, PdfNames.P, PdfNames.Type];

    // The entries a field inherits (12.7.4.1, 12.7.4.3): changing the one of a parent changes the field
    private static readonly PdfName[] InheritedEntries =
    [
        PdfSignatureFields.FieldTypeName, PdfSignatureFields.ValueName, PdfName.Create("DV"), PdfName.Create("Ff"),
        PdfName.Create("DA"), PdfName.Create("Q"), PdfName.Create("Opt"), PdfName.Create("MaxLen"), PdfName.Create("RV"), PdfName.Create("DS"),
    ];

    private readonly CurrentDocument _currentDocument;
    private readonly PdfDocument _signed;
    private readonly PdfDocument _current;
    private readonly StructureMap _signedMap;
    private readonly StructureMap _currentMap;
    private readonly Dictionary<int, bool> _changedContainers = [];
    private readonly List<PdfModification> _modifications;

    /// <summary>Compares a signed revision with the current document.</summary>
    public PdfModificationAnalyzer(PdfDocument signed, CurrentDocument current)
    {
        _currentDocument = current;
        _signed = signed;
        _current = current.Document;
        _signedMap = new StructureMap(signed, isSigned: true);
        _currentMap = current.Map;
        _modifications = CompareObjects();
    }

    /// <summary>Compares the signed revision with the current document.</summary>
    public static List<PdfModification> Compare(PdfDocument signed, PdfDocument current) => new PdfModificationAnalyzer(signed, new CurrentDocument(current))._modifications;

    /// <summary>The modifications, and whether the certification and the field lock of a signature of the signed revision allow them.</summary>
    public (IReadOnlyList<PdfModification> Modifications, bool ArePermitted) GetModifications(PdfCertificationLevel? level, PdfFieldLock? fieldLock)
    {
        if (fieldLock is null || _modifications.Count == 0)
            return (_modifications, _modifications.TrueForAll(modification => IsPermitted(modification, level, fieldLock)));

        // Several fields can use an object, whose modification has the name of one of them: it is refused when any of them is
        // locked, and has the name of the locked one
        var locked = _signedMap.GetLockedObjects(fieldLock);
        var modifications = new List<PdfModification>(_modifications.Count);
        var arePermitted = true;
        foreach (var modification in _modifications)
        {
            if (!modification.IsNewObject && (locked.IsLocked(modification.ObjectNumber, out var lockedName) || ChangesInheritedEntry(modification.ObjectNumber, locked, out lockedName)))
            {
                arePermitted = false;
                modifications.Add(new PdfModification(modification.ObjectNumber, modification.Kind, lockedName ?? modification.FieldName, isNewObject: false));
            }
            else
            {
                arePermitted &= IsPermitted(modification, level, fieldLock);
                modifications.Add(modification);
            }
        }

        return (modifications, arePermitted);
    }

    /// <summary>Gets a value indicating whether a change of a field changes an entry that a locked field inherits from it.</summary>
    private bool ChangesInheritedEntry(int number, LockedObjects locked, out string? fieldName)
    {
        fieldName = null;
        if (!locked.InheritedEntries.TryGetValue(number, out var entries))
            return false;

        var old = Resolve(_signed, number) as PdfDictionary;
        var current = Resolve(_current, number) as PdfDictionary;
        foreach (var (key, name) in entries)
        {
            if (!AreSameValue(old?[key], current?[key]))
            {
                fieldName = name;
                return true;
            }
        }

        return false;

        static PdfObject? Resolve(PdfDocument document, int number) => document.Objects.GetEntry(number) is { State: not IndirectObjectState.Free } entry ? document.Objects.Resolve(entry.Reference) : null;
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

        // A locked field keeps the value, the appearance, the name and the place in the form it had when the document was
        // signed: the name of a modification of an object of the signed revision is its name in that revision
        if (fieldLock is not null && !modification.IsNewObject && modification.FieldName is { } fieldName && modification.Kind is not (PdfModificationKind.ValidationData or PdfModificationKind.DocumentTimestamp) && fieldLock.IsLocked(fieldName))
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
            var number = entry.Reference.ObjectNumber;
            if (_current.Objects.GetEntry(number) is not { State: not IndirectObjectState.Free } current || current.Reference.Generation != entry.Reference.Generation)
            {
                result.Add(new PdfModification(number, PdfModificationKind.Other, _signedMap.Known.TryGetValue(number, out var known) ? known.FieldName : null, isNewObject: false));
            }
        }

        // The fields and the widgets of the signed revision that the current document no longer has under the same name,
        // although their objects did not change: removed from the form, or moved or renamed by a change of their parents
        var reported = new HashSet<int>(result.Select(modification => modification.ObjectNumber));
        foreach (var (number, field) in _signedMap.FieldObjects)
        {
            if (!reported.Contains(number) && (!_currentMap.FieldObjects.TryGetValue(number, out var current) || current.Name != field.Name))
            {
                result.Add(new PdfModification(number, PdfModificationKind.Other, field.Name, isNewObject: false));
            }
        }

        AddMovedWidgets(result);
        return result;
    }

    /// <summary>
    /// The widgets of the signed revision that an update removes from a page or adds to one, although their dictionaries do
    /// not tell it: a field is not hidden, shown or moved to another page when it is filled. A signature field can get its
    /// place on a page when it is signed.
    /// </summary>
    private void AddMovedWidgets(List<PdfModification> result)
    {
        var moved = new HashSet<int>();
        foreach (var item in _signedMap.PageWidgets)
        {
            if (!_currentMap.PageWidgets.Contains(item))
            {
                moved.Add(item.Widget);
            }
        }

        foreach (var item in _currentMap.PageWidgets)
        {
            if (!_signedMap.PageWidgets.Contains(item) && _signedMap.FieldObjects.TryGetValue(item.Widget, out var field) && !field.IsSignature)
            {
                moved.Add(item.Widget);
            }
        }

        if (moved.Count == 0)
            return;

        for (var i = 0; i < result.Count; i++)
        {
            var modification = result[i];
            if (!modification.IsNewObject && moved.Remove(modification.ObjectNumber) && modification.Kind != PdfModificationKind.Other)
            {
                result[i] = new PdfModification(modification.ObjectNumber, PdfModificationKind.Other, modification.FieldName, isNewObject: false);
            }
        }

        foreach (var number in moved.Order())
        {
            result.Add(new PdfModification(number, PdfModificationKind.Other, _signedMap.FieldObjects[number].Name, isNewObject: false));
        }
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
    /// same object. An object of an object stream is the same when the object stream is (<see cref="IsChangedContainer"/>)
    /// and has the object: otherwise the object is looked for in the file, and the last object of this number is read.
    /// </summary>
    private bool IsAtItsEntry(IndirectObjectEntry entry)
    {
        if (entry.ContainerNumber > 0)
        {
            _signed.Objects.Resolve(entry.Reference);
            return _signed.Reader is not { } signedReader || !signedReader.IsAffectedByAppendedBytes(entry.Reference.ObjectNumber);
        }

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

        return type == "XRef" || _currentDocument.ObjectStreams.Contains(number);

        static string? GetType(PdfObject value) => value is PdfStream stream && stream.Dictionary.GetName(PdfNames.Type)?.Value is "XRef" or "ObjStm" ? stream.Dictionary.GetName(PdfNames.Type)!.Value : null;
    }

    private (PdfModificationKind? Kind, string? FieldName) Classify(int number, PdfObject value, PdfObject? oldValue, bool isNew)
    {
        if (number == _currentDocument.CatalogNumber)
            return (CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, ClassifyCatalogEntry), null);

        // The content of the pages is never the appearance of an annotation or of a field, even when they share objects
        if (!isNew && (_signedMap.PageContents.Contains(number) || !_signedMap.IsComplete))
            return (PdfModificationKind.Other, null);

        if (number == _currentDocument.FormNumber)
            return (CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, ClassifyFormEntry), null);

        if (number == _currentDocument.FieldsNumber)
            return (CompareArrays(oldValue as PdfArray, value as PdfArray, removed: PdfModificationKind.Other), null);

        if (_signedMap.Pages.Contains(number) || _currentMap.Pages.Contains(number))
            return (CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, ClassifyPageEntry), null);

        if (_currentMap.AnnotationArrays.Contains(number) && (isNew || _signedMap.AnnotationArrays.Contains(number)))
            return (CompareArrays(oldValue as PdfArray, value as PdfArray, removed: PdfModificationKind.Annotation), null);

        var known = _currentMap.Known.TryGetValue(number, out var currentKnown) ? currentKnown : default;
        var signedKnown = !isNew && _signedMap.Known.TryGetValue(number, out var signedValue) ? signedValue : default;
        if (value is PdfNull)
        {
            // A removal: only the annotations can be removed
            var isAnnotation = known.Kind is PdfModificationKind.Annotation && signedKnown.IsMapped && signedKnown.Kind is PdfModificationKind.Annotation;
            return (isAnnotation ? PdfModificationKind.Annotation : PdfModificationKind.Other, signedKnown.FieldName ?? known.FieldName);
        }

        // A field of the signed revision stays this field: a field that changes its name, its type or its place in the form is
        // not filled, and neither is a field whose other entries change (its rectangle, its flags, its actions...). What a
        // field uses stays part of a field
        if (signedKnown.FieldName is { } signedName)
        {
            var isField = _signedMap.FieldObjects.TryGetValue(number, out var signedField);
            if (known.FieldName is null || (isField && known.FieldName != signedName))
                return (PdfModificationKind.Other, signedName);

            if (isField)
            {
                _currentMap.FieldObjects.TryGetValue(number, out var currentField);
                var isNowSigned = signedField is { IsSignature: true, IsSigned: false } && currentField.IsSigned;
                if (HasFieldChanged(oldValue, value, isNowSigned))
                    return (PdfModificationKind.Other, signedName);

                // The signature of another field does not sign this one
                if (isNowSigned && currentField.SignedLength > 0 && !_currentDocument.IsFieldOfItsSignature(number, currentField.SignedLength, mustBeUnchanged: false))
                    return (PdfModificationKind.Other, signedName);
            }
        }

        if (known.IsMapped)
        {
            // A new field is not the filling of a form
            if (known.IsField && known.Kind == PdfModificationKind.FormFilling && oldValue is null)
                return (PdfModificationKind.Other, known.FieldName);

            if (IsAddedUnsignedField(number))
                return (PdfModificationKind.Other, known.FieldName);

            if (isNew)
                return (known.Kind, known.FieldName);

            if (signedKnown.IsMapped)
            {
                // A document time stamp in a signature field that was not signed is a document time stamp; otherwise the object
                // stays what it was
                var isNewTimestamp = known.Kind == PdfModificationKind.DocumentTimestamp && signedKnown.Kind == PdfModificationKind.Signature && known.IsField && signedKnown.IsField && oldValue is PdfDictionary oldField && oldField.GetResolved(PdfSignatureFields.ValueName) is not PdfDictionary;
                return (isNewTimestamp ? known.Kind : Max(signedKnown.Kind, known.Kind), signedKnown.FieldName ?? known.FieldName);
            }
        }

        return (PdfModificationKind.Other, signedKnown.FieldName);
    }

    /// <summary>
    /// Gets a value indicating whether other entries of a field than those its filling changes, or its signature when an
    /// update signs it, changed: the entries that place it in the form (12.7.4), its rectangle, its flags, its actions...
    /// </summary>
    private static bool HasFieldChanged(PdfObject? oldValue, PdfObject value, bool isNowSigned)
        => CompareEntries(oldValue as PdfDictionary, value as PdfDictionary, (key, left, right) => FilledEntries.Contains(key) || (isNowSigned && SignedEntries.Contains(key)) || (!FieldStructureEntries.Contains(key) && AreSameValue(left, right)) ? null : PdfModificationKind.Other) is not null;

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
        var oldReferences = new HashSet<(int Number, int Generation)>();
        foreach (var item in old)
        {
            if (item is not PdfReference reference)
                return PdfModificationKind.Other;

            oldReferences.Add((reference.ObjectNumber, reference.Generation));
        }

        PdfModificationKind? result = null;
        var currentReferences = new HashSet<(int Number, int Generation)>();
        foreach (var item in current)
        {
            if (item is not PdfReference reference)
                return PdfModificationKind.Other;

            // A reference to another generation of an object is another object (or the null object): it is an item added
            currentReferences.Add((reference.ObjectNumber, reference.Generation));
            if (!oldReferences.Contains((reference.ObjectNumber, reference.Generation)))
            {
                result = Max(result, GetAddedKind(reference));
            }
        }

        if (!oldReferences.IsSubsetOf(currentReferences))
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

        // A field that the form of the signed revision did not have is a new field, even when its object was in that revision
        // (an object no one referenced): adding it to the form is not the filling of a form
        if (known.Kind == PdfModificationKind.FormFilling && !_signedMap.FieldObjects.ContainsKey(reference.ObjectNumber))
            return PdfModificationKind.Other;

        return IsAddedUnsignedField(reference.ObjectNumber) ? PdfModificationKind.Other : known.Kind;
    }

    /// <summary>
    /// Gets a value indicating whether an object is a signature field, or a widget of one, that the form of the signed
    /// revision did not have, that shows something on the pages, and that nobody signed: adding it is not signing the
    /// document, and its appearance can cover the content of the pages. A field whose value is the signature of another field,
    /// or a signature made before the field was added or changed, is not signed.
    /// </summary>
    private bool IsAddedUnsignedField(int number)
        => _currentMap.FieldObjects.TryGetValue(number, out var field) && field is { IsSignature: true, IsVisible: true } && !_signedMap.FieldObjects.ContainsKey(number)
            && (field.SignedLength == 0 || !_currentDocument.IsFieldOfItsSignature(number, field.SignedLength, mustBeUnchanged: true));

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

    /// <summary>
    /// Gets a value indicating whether two entries have the same value, however they are written: a number can be written as
    /// an integer or as a real, the entries of a dictionary have no order, and a null value is an absent entry (7.3).
    /// </summary>
    private static bool AreSameValue(PdfObject? left, PdfObject? right) => (left, right) switch
    {
        (null or PdfNull, null or PdfNull) => true,
        (null or PdfNull, _) or (_, null or PdfNull) => false,
        (PdfNumber leftNumber, PdfNumber rightNumber) => leftNumber.DoubleValue == rightNumber.DoubleValue,
        (PdfArray leftArray, PdfArray rightArray) => leftArray.Count == rightArray.Count && leftArray.Zip(rightArray).All(pair => AreSameValue(pair.First, pair.Second)),
        (PdfDictionary leftDictionary, PdfDictionary rightDictionary) => leftDictionary.Keys.Union(rightDictionary.Keys).All(key => AreSameValue(leftDictionary[key], rightDictionary[key])),
        _ => AreEqual(left, right),
    };

    /// <summary>The current document, whose structure is the same for all the revisions it is compared with.</summary>
    internal sealed class CurrentDocument
    {
        private const int MaxOpenedRevisions = 500;

        // The objects of the fields of each revision that a signature covers, and whether the document still has them unchanged
        private readonly Dictionary<long, Dictionary<int, bool>> _signedFields = [];

        public CurrentDocument(PdfDocument document)
        {
            Document = document;
            Map = new StructureMap(document, isSigned: false);
            ObjectStreams = [.. document.Objects.Entries.Where(entry => entry.State is not IndirectObjectState.Free && entry.ContainerNumber > 0).Select(entry => entry.ContainerNumber)];
            CatalogNumber = (document.Trailer[PdfNames.Root] as PdfReference)?.ObjectNumber ?? -1;
            FormNumber = (document.Catalog[PdfNames.AcroForm] as PdfReference)?.ObjectNumber ?? -1;
            FieldsNumber = (document.Catalog.GetResolved(PdfNames.AcroForm) as PdfDictionary)?[PdfSignatureFields.FieldsName] is PdfReference fields ? fields.ObjectNumber : -1;
        }

        public PdfDocument Document { get; }

        public StructureMap Map { get; }

        /// <summary>Gets the streams that contain objects of the document.</summary>
        public HashSet<int> ObjectStreams { get; }

        public int CatalogNumber { get; }

        public int FormNumber { get; }

        public int FieldsNumber { get; }

        /// <summary>
        /// Gets a value indicating whether the revision that a signature covers has a field, or a widget of a field, with this
        /// signature: a signature signs the field that is in its own revision, not the ones that refer to it afterwards.
        /// </summary>
        /// <param name="number">The object number of the field or of the widget.</param>
        /// <param name="signedLength">The length of the revision that the signature of the field covers.</param>
        /// <param name="mustBeUnchanged">Whether the object must be the same in that revision and in the document.</param>
        public bool IsFieldOfItsSignature(int number, long signedLength, bool mustBeUnchanged)
        {
            if (Document.Reader is not { } reader || signedLength > reader.Input.Length)
                return false;

            // The signature covers the whole file: the field is in its revision
            if (signedLength == reader.Input.Length && Document.Objects.GetEntry(number) is { IsNew: false })
                return true;

            if (!_signedFields.TryGetValue(signedLength, out var fields))
            {
                fields = _signedFields.Count < MaxOpenedRevisions ? GetSignedFields(signedLength) : [];
                _signedFields.Add(signedLength, fields);
            }

            return fields.TryGetValue(number, out var isUnchanged) && (isUnchanged || !mustBeUnchanged);
        }

        private Dictionary<int, bool> GetSignedFields(long signedLength)
        {
            var result = new Dictionary<int, bool>();
            try
            {
                var revision = new PdfRevision(Document, index: 0, signedLength, isLatest: false).Open();
                foreach (var field in PdfSignatureFields.GetFields(revision))
                {
                    if (field.Type != "Sig" || StructureMap.GetSignedLength(field.Field.GetResolved(PdfSignatureFields.ValueName) as PdfDictionary) != signedLength)
                        continue;

                    Add(field.Reference, field.Field);
                    if (field.Field.GetResolved(PdfNames.Kids) is PdfArray kids)
                    {
                        foreach (var kid in kids)
                        {
                            Add(kid as PdfReference, PdfReference.ResolveIfReference(kid));
                        }
                    }
                }
            }
            catch (PdfException)
            {
                // A revision that cannot be read has no signed field
            }

            return result;

            void Add(PdfReference? reference, PdfObject? value)
            {
                if (reference is not null && value is PdfDictionary && !result.ContainsKey(reference.ObjectNumber))
                {
                    var current = Document.Objects.GetEntry(reference.ObjectNumber) is { State: not IndirectObjectState.Free } entry ? Document.Objects.Resolve(entry.Reference) : null;
                    result.Add(reference.ObjectNumber, AreSameValue(value, current));
                }
            }
        }
    }

    /// <summary>A field of the form, or a widget of the field.</summary>
    /// <param name="Name">The fully qualified name of the field.</param>
    /// <param name="IsSignature">Whether the field is a signature field.</param>
    /// <param name="IsSigned">Whether the field is a signature field that has a value.</param>
    /// <param name="SignedLength">The length of the revision that the signature of the field covers, or 0 when its value is not a signature dictionary: it has no bytes of a signature, or no ranges of the file (12.8.1).</param>
    /// <param name="IsVisible">Whether a widget of the field shows or prints something, or runs an action.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct FieldObject(string Name, bool IsSignature, bool IsSigned, long SignedLength, bool IsVisible);

    /// <summary>The objects of the signed revision that the fields a signature locks use, with the name of one of these fields.</summary>
    internal sealed class LockedObjects
    {
        public Dictionary<int, string> Objects { get; } = [];

        /// <summary>Gets the entries of the parents of the locked fields that the locked fields inherit, by the number of the parent.</summary>
        public Dictionary<int, Dictionary<PdfName, string>> InheritedEntries { get; } = [];

        /// <summary>Gets or sets a value indicating whether all the objects were found: otherwise every object is locked.</summary>
        public bool IsComplete { get; set; }

        public bool IsLocked(int number, out string? fieldName) => Objects.TryGetValue(number, out fieldName) || !IsComplete;
    }

    /// <summary>What an object of a document is.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct KnownObject(PdfModificationKind Kind, string? FieldName, bool IsField)
    {
        /// <summary>Gets a value indicating whether the object was found, which it is not in the default value.</summary>
        public bool IsMapped { get; } = true;
    }

    /// <summary>Maps the objects of a document to what they are: the pages and their contents, the signatures and the fields, the annotations, the document security store.</summary>
    internal sealed class StructureMap
    {
        private static readonly PdfName[] PaintingEntries = [PdfNames.Contents, PdfNames.Resources, PdfName.Create("Group")];

        private static readonly PdfName[] StoreArrays = [PdfName.Create("Certs"), PdfName.Create("OCSPs"), PdfName.Create("CRLs")];
        private static readonly PdfName[] ValidationArrays = [PdfName.Create("Cert"), PdfName.Create("OCSP"), PdfName.Create("CRL")];
        private static readonly PdfName VriName = PdfName.Create("VRI");
        private static readonly PdfName TimestampName = PdfName.Create("TS");
        private static readonly PdfName TimeName = PdfName.Create("TU");

        private readonly int _catalogNumber;
        private readonly int _informationNumber;
        private readonly List<(string Name, PdfReference? Reference, PdfDictionary Dictionary, FieldWidgets? Widgets)> _fields = [];

        // The annotations of the pages that are not widgets of the form
        private readonly HashSet<int> _annotations = [];
        private int _reachableBudget = MaxReachableObjects;

        /// <param name="document">The document.</param>
        /// <param name="isSigned">
        /// <see langword="true"/> for a signed revision, whose fields can only change in the way filling and signing change
        /// them: what their other entries use is not part of the filling.
        /// </param>
        public StructureMap(PdfDocument document, bool isSigned)
        {
            // All the pages first: an annotation of a page can reference another page
            _catalogNumber = (document.Trailer[PdfNames.Root] as PdfReference)?.ObjectNumber ?? -1;
            _informationNumber = (document.Trailer[PdfNames.Info] as PdfReference)?.ObjectNumber ?? -1;
            foreach (var page in document.Pages)
            {
                Pages.Add(page.Reference.ObjectNumber);
            }

            MarkPageContents(document);

            // Then all the fields and their widgets: a field can reference another one (12.6.4.11), which stays what the form says
            var roots = new List<(PdfDictionary Dictionary, PdfModificationKind Kind, string Name, bool IsSignature)>();
            var widgetsByKids = new Dictionary<PdfArray, FieldWidgets>(ReferenceEqualityComparer.Instance);
            foreach (var field in PdfSignatureFields.GetFields(document))
            {
                var kind = PdfModificationKind.FormFilling;
                var value = field.Field.GetResolved(PdfSignatureFields.ValueName);
                var fieldName = field.Name;
                var areNewWidgets = false;
                FieldWidgets? widgets = null;
                if (field.Field.GetResolved(PdfNames.Kids) is PdfArray kids && !widgetsByKids.TryGetValue(kids, out widgets))
                {
                    widgets = GetWidgets(kids);
                    widgetsByKids.Add(kids, widgets);
                    areNewWidgets = true;
                }

                var isVisible = IsVisible(field.Field) || widgets?.IsVisible is true;
                var isSignature = field.Type == "Sig";
                if (isSignature)
                {
                    // A document time stamp that has an appearance changes what the pages show: it is a signature
                    kind = value is PdfDictionary signature && PdfSignatureFields.IsDocumentTimestamp(signature) && !isVisible ? PdfModificationKind.DocumentTimestamp : PdfModificationKind.Signature;
                }

                var fieldObject = new FieldObject(fieldName, isSignature, IsSigned: isSignature && value is PdfDictionary, SignedLength: isSignature ? GetSignedLength(value as PdfDictionary) : 0, isVisible);
                if (field.Reference is { } reference && FieldObjects.TryAdd(reference.ObjectNumber, fieldObject))
                {
                    Known[reference.ObjectNumber] = new KnownObject(kind, fieldName, IsField: true);
                }

                roots.Add((field.Field, kind, fieldName, isSignature));
                _fields.Add((fieldName, field.Reference, field.Field, widgets));

                // Several fields can refer to the same array: its widgets are those of the first one, and what they use has
                // the kinds of all of them
                if (widgets is not null && widgets.Kinds.Add((kind, isSignature)))
                {
                    foreach (var (widgetReference, widget) in widgets.Items)
                    {
                        if (areNewWidgets && FieldObjects.TryAdd(widgetReference.ObjectNumber, fieldObject))
                        {
                            Known[widgetReference.ObjectNumber] = new KnownObject(kind, fieldName, IsField: false);
                        }

                        roots.Add((widget, kind, fieldName, isSignature));
                    }
                }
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
                    if (annotation is not PdfReference { ObjectNumber: var number })
                        continue;

                    if (FieldObjects.ContainsKey(number))
                    {
                        PageWidgets.Add((page.Reference.ObjectNumber, number));
                    }
                    else
                    {
                        _annotations.Add(number);
                    }
                }
            }

            // What the fields use
            foreach (var (dictionary, kind, name, isSignature) in roots)
            {
                foreach (var (key, value) in dictionary)
                {
                    if (IsLink(key))
                        continue;

                    var isFilling = !isSigned || FilledEntries.Contains(key) || (isSignature && SignedEntries.Contains(key));
                    MarkReachable(value, isFilling ? kind : PdfModificationKind.Other, name, isAnnotation: false);
                }
            }

            if (document.Catalog[PdfSignatureFields.DssName] is { } store)
            {
                MarkValidationData(store);
            }

            // The annotations of the pages are annotations, whatever else reaches them: only the widgets of the fields are
            // what their fields are
            foreach (var page in document.Pages)
            {
                if (page.Dictionary.GetResolved(PdfNames.Annots) is not PdfArray annotations)
                    continue;

                foreach (var annotation in annotations)
                {
                    if (annotation is PdfReference annotationReference && !FieldObjects.ContainsKey(annotationReference.ObjectNumber))
                    {
                        MarkReachable(annotationReference, PdfModificationKind.Annotation, fieldName: null, isAnnotation: true);
                    }
                }
            }
        }

        /// <summary>Gets a value indicating whether an entry links a field or an annotation to the ones around it: its page, its parent, its kids.</summary>
        private static bool IsLink(PdfName key) => key == PdfNames.P || key == PdfSignatureFields.ParentName || key == PdfNames.Kids;

        /// <summary>Finds the objects that the fields a signature locks use, whatever else uses them: the page contents and the other fields too.</summary>
        public LockedObjects GetLockedObjects(PdfFieldLock fieldLock)
        {
            var result = new LockedObjects();
            var budget = MaxReachableObjects;
            var isLocked = new Dictionary<string, bool>(StringComparer.Ordinal);
            var lockedWidgets = new HashSet<FieldWidgets>();
            foreach (var (name, reference, dictionary, widgets) in _fields)
            {
                if (!isLocked.TryGetValue(name, out var isFieldLocked))
                {
                    isFieldLocked = fieldLock.IsLocked(name);
                    isLocked.Add(name, isFieldLocked);
                }

                if (!isFieldLocked)
                    continue;

                AddField(reference, dictionary, name);
                if (widgets is not null && lockedWidgets.Add(widgets))
                {
                    foreach (var (widgetReference, widget) in widgets.Items)
                    {
                        AddField(widgetReference, widget, name);
                    }
                }
            }

            result.IsComplete = budget > 0;
            return result;

            void AddField(PdfReference? reference, PdfDictionary dictionary, string name)
            {
                if (reference is not null)
                {
                    result.Objects.TryAdd(reference.ObjectNumber, name);
                }

                foreach (var (key, value) in dictionary)
                {
                    if (!IsLink(key))
                    {
                        AddObjects(value, name);
                    }
                }

                AddInheritedEntries(dictionary, name);
            }

            void AddObjects(PdfObject value, string name) => Walk(value, ref budget, int.MaxValue, number => !FieldObjects.ContainsKey(number) && !_annotations.Contains(number) && result.Objects.TryAdd(number, name));

            void AddInheritedEntries(PdfDictionary field, string name)
            {
                var missing = InheritedEntries.Where(key => field[key] is null).ToList();
                var parent = field[PdfSignatureFields.ParentName];
                for (var depth = 0; depth <= PdfSignatureFields.MaxFieldDepth && missing.Count > 0 && PdfReference.ResolveIfReference(parent ?? PdfNull.Instance) is PdfDictionary dictionary; depth++)
                {
                    var entries = parent is PdfReference reference ? CollectionsMarshal.GetValueRefOrAddDefault(result.InheritedEntries, reference.ObjectNumber, out _) ??= [] : null;
                    for (var i = missing.Count - 1; i >= 0; i--)
                    {
                        var key = missing[i];
                        entries?.TryAdd(key, name);
                        if (dictionary[key] is { } value)
                        {
                            AddObjects(value, name);
                            missing.RemoveAt(i);
                        }
                    }

                    parent = dictionary[PdfSignatureFields.ParentName];
                }
            }
        }

        /// <summary>The widgets of a field that are not the field itself: its kids that are not fields (12.7.4.1).</summary>
        private static FieldWidgets GetWidgets(PdfArray kids)
        {
            var result = new List<(PdfReference Reference, PdfDictionary Widget)>();
            foreach (var kid in kids)
            {
                if (kid is PdfReference kidReference && kidReference.Resolve() is PdfDictionary widget && !widget.ContainsKey(PdfSignatureFields.FieldNameName))
                {
                    result.Add((kidReference, widget));
                }
            }

            return new FieldWidgets(result, result.Exists(item => IsVisible(item.Widget)));
        }

        /// <summary>Gets the length of the revision that a signature dictionary covers; 0 when it does not have the bytes of a signature and two ranges of the file from its start (12.8.1).</summary>
        public static long GetSignedLength(PdfDictionary? value)
        {
            if (value is null || !value.TryGetResolved<PdfString>(PdfNames.Contents, out var contents) || contents.Span.IsEmpty || value.GetResolved(PdfSignatureFields.ByteRangeName) is not PdfArray { Count: 4 } ranges)
                return 0;

            if (!ranges.TryGetResolved<PdfInteger>(0, out var start) || start.Value != 0 || !ranges.TryGetResolved<PdfInteger>(2, out var offset) || !ranges.TryGetResolved<PdfInteger>(3, out var length))
                return 0;

            return offset.Value > 0 && length.Value > 0 && length.Value <= long.MaxValue - offset.Value ? offset.Value + length.Value : 0;
        }

        /// <summary>
        /// Gets a value indicating whether a widget shows or prints something, or runs an action: it has an appearance, a
        /// rectangle that is not empty, and is neither hidden nor without a view and a print representation (12.5.2, 12.5.3).
        /// </summary>
        private static bool IsVisible(PdfDictionary widget)
        {
            const int Hidden = 2;
            const int Print = 4;
            const int NoView = 32;
            const int ToggleNoView = 256;

            if (widget.ContainsKey(PdfNames.A) || widget.ContainsKey(PdfName.Create("AA")))
                return true;

            if (widget[PdfSignatureFields.AppearanceName] is null)
                return false;

            var flags = widget.GetInteger(PdfNames.F);
            if ((flags & Hidden) != 0 || (flags & (NoView | Print | ToggleNoView)) == NoView)
                return false;

            return !PdfRectangle.TryRead(widget.GetResolved(PdfNames.Rect) as PdfArray, out var rectangle) || (rectangle.Width != 0 && rectangle.Height != 0);
        }

        /// <summary>
        /// Marks the document security store (12.8.4.3): the store, its arrays and its VRI dictionaries, and the streams they
        /// list. The other entries of the store, and the other objects of its arrays, are not validation data.
        /// </summary>
        private void MarkValidationData(PdfObject store)
        {
            if (!MarkValidationObject(store) || PdfReference.ResolveIfReference(store) is not PdfDictionary dictionary)
                return;

            MarkStreams(dictionary, StoreArrays);
            if (dictionary[VriName] is { } vriItem && MarkValidationObject(vriItem) && PdfReference.ResolveIfReference(vriItem) is PdfDictionary vri)
            {
                foreach (var (_, item) in vri)
                {
                    if (_reachableBudget <= 0)
                        return;

                    if (MarkValidationObject(item) && PdfReference.ResolveIfReference(item) is PdfDictionary entry)
                    {
                        MarkStreams(entry, ValidationArrays);
                        MarkStream(entry[TimestampName]);
                        if (entry[TimeName] is PdfReference time && time.Resolve() is PdfString)
                        {
                            MarkValidationObject(time);
                        }
                    }
                }
            }
        }

        private void MarkStreams(PdfDictionary dictionary, PdfName[] keys)
        {
            foreach (var key in keys)
            {
                if (dictionary[key] is { } item && MarkValidationObject(item) && PdfReference.ResolveIfReference(item) is PdfArray array)
                {
                    foreach (var stream in array)
                    {
                        if (_reachableBudget <= 0)
                            return;

                        MarkStream(stream);
                    }
                }
            }
        }

        /// <summary>Marks a stream of validation data, and its length when it is an object of its own.</summary>
        private void MarkStream(PdfObject? item)
        {
            if (item is PdfReference reference && reference.Resolve() is PdfStream stream && MarkValidationObject(reference) && stream.Dictionary[PdfNames.Length] is PdfReference length && length.Resolve() is PdfInteger)
            {
                MarkValidationObject(length);
            }
        }

        /// <summary>Marks an object of the document security store: an object of its own is marked when nothing else is.</summary>
        private bool MarkValidationObject(PdfObject item)
        {
            _reachableBudget--;
            if (item is not PdfReference reference)
                return true;

            var number = reference.ObjectNumber;
            return !IsExcluded(number) && !PageContents.Contains(number) && Known.TryAdd(number, new KnownObject(PdfModificationKind.ValidationData, FieldName: null, IsField: false));
        }

        /// <summary>The objects that are never part of what is reachable from an annotation, a field or a signature: the catalog, the pages and the document information dictionary.</summary>
        private bool IsExcluded(int number) => number == _catalogNumber || number == _informationNumber || Pages.Contains(number);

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

        /// <summary>
        /// Marks the objects reachable from an object, within a bound: an object that is marked already keeps the most
        /// significant kind, and the objects it reaches are marked again when its kind changes. The fields and their widgets
        /// keep what the form says they are.
        /// </summary>
        private void MarkReachable(PdfObject root, PdfModificationKind kind, string? fieldName, bool isAnnotation)
        {
            Walk(root, ref _reachableBudget, MaxReachableDepth, number =>
            {
                if (PageContents.Contains(number) || (!isAnnotation && _annotations.Contains(number)))
                    return false;

                if (!Known.TryGetValue(number, out var known))
                {
                    Known.Add(number, new KnownObject(kind, fieldName, IsField: false));
                    return true;
                }

                if (FieldObjects.ContainsKey(number) || Severity(known.Kind) >= Severity(kind))
                    return false;

                Known[number] = new KnownObject(kind, known.FieldName ?? fieldName, IsField: false);
                return true;
            });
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
                        if (IsExcluded(reference.ObjectNumber) || !add(reference.ObjectNumber))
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
                            if (item is PdfReference or PdfArray or PdfDictionary && key != PdfNames.P && key != PdfSignatureFields.ParentName && key != PdfName.Create("Data"))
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

        /// <summary>The widgets of an array of kids, which several fields can share.</summary>
        private sealed class FieldWidgets(List<(PdfReference Reference, PdfDictionary Widget)> items, bool isVisible)
        {
            public List<(PdfReference Reference, PdfDictionary Widget)> Items { get; } = items;

            public bool IsVisible { get; } = isVisible;

            /// <summary>Gets the kinds of the fields whose widgets were marked.</summary>
            public HashSet<(PdfModificationKind Kind, bool IsSignature)> Kinds { get; } = [];
        }

        public Dictionary<int, KnownObject> Known { get; } = [];

        /// <summary>Gets the fields of the form and their widgets that are objects of their own, with the fully qualified names of the fields.</summary>
        public Dictionary<int, FieldObject> FieldObjects { get; } = [];

        /// <summary>Gets the pages and the widgets of the form that they have in their annotations.</summary>
        public HashSet<(int Page, int Widget)> PageWidgets { get; } = [];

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
