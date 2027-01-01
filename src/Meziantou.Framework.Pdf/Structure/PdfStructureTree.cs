using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The structure tree of a tagged document (ISO 32000-2, 14.7 and 14.8): the logical structure of its content, which
/// assistive technologies read, and the parent tree that maps the marked content of the pages back to its elements.
/// </summary>
/// <remarks>
/// The tree is created in the document when the first element is added. Each page (or form) whose content is tagged gets a
/// <c>/StructParents</c> key, each tagged annotation a <c>/StructParent</c> key; the parent tree, the
/// <c>/MarkInfo</c> entry of the catalog and the tab order of the pages are written when the document is saved, when
/// the tree was changed through this class: a tree that is only read is saved as it is.
/// </remarks>
public sealed class PdfStructureTree
{
    private static readonly PdfName StructTreeRootName = PdfName.Create("StructTreeRoot");
    private static readonly PdfName ParentTreeName = PdfName.Create("ParentTree");
    private static readonly PdfName ParentTreeNextKeyName = PdfName.Create("ParentTreeNextKey");
    private static readonly PdfName StructParentsName = PdfName.Create("StructParents");
    private static readonly PdfName StructParentName = PdfName.Create("StructParent");
    private static readonly PdfName RoleMapName = PdfName.Create("RoleMap");
    private static readonly PdfName McrName = PdfName.Create("MCR");
    private static readonly PdfName ObjrName = PdfName.Create("OBJR");
    private static readonly PdfName ObjName = PdfName.Create("Obj");
    private static readonly PdfName PgName = PdfName.Create("Pg");
    private static readonly PdfName StmName = PdfName.Create("Stm");
    private static readonly PdfName McidName = PdfName.Create("MCID");
    private static readonly PdfName NumsName = PdfName.Create("Nums");
    private static readonly PdfName NamespacesName = PdfName.Create("Namespaces");
    private static readonly PdfName NamespaceName = PdfName.Create("Namespace");
    private static readonly PdfName NSName = PdfName.Create("NS");

    private const string Pdf2Namespace = "http://iso.org/pdf2/ssn";

    // The standard structure types of the PDF 2.0 namespace (ISO 32000-2, 14.8.4); the types of PDF 1.7 that PDF 2.0
    // does not have (Art, BlockQuote, Note, Code, Quote...) stay in the default namespace
    private static readonly HashSet<string> Pdf2Types = new(StringComparer.Ordinal)
    {
        "Document", "DocumentFragment", "Part", "Sect", "Div", "Aside", "NonStruct",
        "P", "H", "Title", "FENote", "Sub", "Lbl", "Span", "Em", "Strong", "Link", "Annot", "Form",
        "Ruby", "RB", "RT", "RP", "Warichu", "WT", "WP",
        "L", "LI", "LBody", "TOC", "TOCI",
        "Table", "TR", "TH", "TD", "THead", "TBody", "TFoot", "Caption", "Figure", "Formula", "Artifact",
    };

    private readonly PdfDocument _document;
    private readonly Dictionary<int, PdfObject> _parentTree = [];
    private PdfDictionary? _root;
    private int _nextKey;

    // Whether marked content, annotations or elements were added: reading the tree does not rewrite it
    private bool _modified;

    internal PdfStructureTree(PdfDocument document)
    {
        _document = document;
        if (document.Catalog.GetResolved(StructTreeRootName) is PdfDictionary root)
        {
            _root = root;
            ReadParentTree(root);
        }
    }

    internal PdfDocument Document => _document;

    /// <summary>Gets a value indicating whether the document has a structure tree.</summary>
    public bool Exists => _root is not null;

    /// <summary>Gets the elements at the top of the tree. PDF/UA expects one <c>Document</c> element that holds the others.</summary>
    public IReadOnlyList<PdfStructureElement> Elements => _root is null ? [] : [.. GetChildren(_root)];

    /// <summary>
    /// Gets the role map (<c>/RoleMap</c>, 14.7.3): the custom structure types of the document mapped to the types they
    /// are, such as <c>Heading1</c> to <c>H1</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> RoleMap
    {
        get
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (_root?.GetResolved(RoleMapName) is PdfDictionary roleMap)
            {
                foreach (var (key, value) in roleMap)
                {
                    if (PdfReference.ResolveIfReference(value) is PdfName name)
                    {
                        result[key.Value] = name.Value;
                    }
                }
            }

            return result;
        }
    }

    /// <summary>Maps a custom structure type to the type it is, in the role map.</summary>
    /// <param name="type">The custom type, such as <c>Heading1</c>.</param>
    /// <param name="mappedType">The type it is: a standard type such as <c>H1</c>, or another custom type.</param>
    public void MapRole(string type, string mappedType)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentException.ThrowIfNullOrEmpty(mappedType);
        var root = EnsureRoot();
        if (root.GetResolved(RoleMapName) is not PdfDictionary roleMap)
        {
            roleMap = [];
            root[RoleMapName] = roleMap;
        }

        roleMap[PdfName.Create(type)] = PdfName.Create(mappedType);
        _modified = true;
    }

    /// <summary>Adds an element at the top of the tree.</summary>
    /// <param name="type">The structure type, such as <c>Document</c>.</param>
    /// <returns>The element.</returns>
    public PdfStructureElement AddElement(string type) => CreateElement(parent: null, type);

    internal PdfDictionary EnsureRoot()
    {
        if (_root is not null)
            return _root;

        _modified = true;
        _root = new PdfDictionary
        {
            [PdfNames.Type] = StructTreeRootName,
            [PdfNames.K] = new PdfArray(),
        };
        _document.Catalog[StructTreeRootName] = _document.Objects.Add(_root);
        return _root;
    }

    internal PdfStructureElement CreateElement(PdfStructureElement? parent, string type)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        var root = EnsureRoot();
        _modified = true;
        // The /Type of an element is optional (Table 355): a long table has thousands of elements, with the entries /S, /P, /Pg and /K
        var dictionary = new PdfDictionary(4) { [PdfNames.S] = PdfName.Create(type) };
        var reference = _document.Objects.Add(dictionary);
        var element = new PdfStructureElement(this, dictionary, reference);
        if (parent is null)
        {
            dictionary[PdfNames.P] = _document.Catalog[StructTreeRootName];
            if (root.GetResolved(PdfNames.K) is not PdfArray kids)
            {
                kids = [];
                if (root[PdfNames.K] is { } existing)
                {
                    kids.Add(existing);
                }

                root[PdfNames.K] = kids;
            }

            kids.Add(reference);
        }
        else
        {
            dictionary[PdfNames.P] = parent.Reference;
            parent.AddKid(reference);
        }

        return element;
    }

    internal IEnumerable<PdfStructureElement> GetChildren(PdfDictionary parent)
    {
        // The kids can be an array held by a reference
        IEnumerable<PdfObject> kids = parent.GetResolved(PdfNames.K) switch
        {
            PdfArray array => array,
            not null => [parent[PdfNames.K]!],
            _ => [],
        };
        foreach (var kid in kids)
        {
            if (kid is PdfReference reference && reference.Resolve() is PdfDictionary dictionary && dictionary.GetName(PdfNames.S) is not null)
                yield return new PdfStructureElement(this, dictionary, reference);
        }
    }

    /// <summary>
    /// Gets the next marked-content identifier of a page, or of a form painted on the page (14.7.5.2.2), and records the
    /// element its content belongs to (14.7.5.2).
    /// </summary>
    internal int AddMarkedContent(PdfStructureElement element, PdfPage page, PdfForm? form = null)
    {
        _modified = true;
        var contents = GetContents(form?.Dictionary ?? page.Dictionary);
        var mcid = contents.Count;
        contents.Add(element.Reference);

        // The content on the page of the element (/Pg) is its identifier alone (14.7.5.2.2)
        if (form is null && TrySetPage(element.Dictionary, page.Reference))
        {
            element.AddKid(PdfInteger.Get(mcid));
            return mcid;
        }

        var kid = new PdfDictionary
        {
            [PdfNames.Type] = McrName,
            [PgName] = page.Reference,
            [McidName] = PdfInteger.Get(mcid),
        };
        if (form is not null)
        {
            kid[StmName] = form.Reference;
        }

        element.AddKid(kid);
        return mcid;
    }

    /// <summary>
    /// Sets the page of an element (<c>/Pg</c>) when it has none. The page is not set when it would become the one of content
    /// the element already has: an identifier, or a reference, that does not tell its page.
    /// </summary>
    /// <returns>Whether the page of the element is the page.</returns>
    private static bool TrySetPage(PdfDictionary element, PdfReference page)
    {
        if (element[PgName] is { } current)
            return current.Equals(page);

        switch (element.GetResolved(PdfNames.K))
        {
            case PdfArray kids:
                foreach (var kid in kids)
                {
                    if (!HasOwnPage(kid))
                        return false;
                }

                break;

            case not null when !HasOwnPage(element[PdfNames.K]!):
                return false;
        }

        element[PgName] = page;
        return true;

        // An element is always a reference; the content references are most often direct
        static bool HasOwnPage(PdfObject kid) => PdfReference.ResolveIfReference(kid) is PdfDictionary dictionary && (dictionary.ContainsKey(PdfNames.S) || dictionary.ContainsKey(PgName));
    }

    internal void AddAnnotation(PdfStructureElement element, PdfAnnotation annotation)
    {
        if (annotation.Page.Document != _document || annotation.Reference is not { } reference)
            throw new ArgumentException("The annotation is not an indirect object of a page of the document", nameof(annotation));

        _modified = true;
        var key = _nextKey++;
        annotation.Dictionary[StructParentName] = PdfInteger.Get(key);
        _parentTree[key] = element.Reference;
        element.AddKid(new PdfDictionary
        {
            [PdfNames.Type] = ObjrName,
            [PgName] = annotation.Page.Reference,
            [ObjName] = reference,
        });
    }

    /// <summary>Indicates whether an XObject is the content of an element (an object reference, 14.7.5.3).</summary>
    internal bool HasObject(PdfStream stream) => FindObject(stream) is not null;

    /// <summary>
    /// Adds an XObject to the element whose content is another XObject, which it replaces on a page: its object reference
    /// follows the one of the other XObject.
    /// </summary>
    /// <param name="original">The XObject replaced, which is the content of an element.</param>
    /// <param name="replacement">The reference to the XObject that replaces it.</param>
    /// <param name="page">The page that paints the replacement, or <see langword="null"/> when it is not known.</param>
    internal void AddReplacementObject(PdfStream original, PdfReference replacement, PdfPage? page)
    {
        if (FindObject(original) is not { } content || replacement.Resolve() is not PdfStream stream)
            return;

        _modified = true;
        var key = _nextKey++;
        stream.Dictionary[StructParentName] = PdfInteger.Get(key);
        _parentTree[key] = _parentTree[content.Key];
        var kid = new PdfDictionary
        {
            [PdfNames.Type] = ObjrName,
            [ObjName] = replacement,
        };
        if ((page?.Reference ?? content.Kid[PgName]) is { } pageReference)
        {
            kid[PgName] = pageReference;
        }

        if (content.Kids is { } kids)
        {
            kids.Insert(content.Index + 1, kid);
        }
        else
        {
            content.Element[PdfNames.K] = new PdfArray(content.Element[PdfNames.K]!, kid);
        }
    }

    /// <summary>Removes an XObject that nothing paints anymore from the element whose content it is.</summary>
    internal void RemoveObject(PdfStream stream)
    {
        if (FindObject(stream) is not { } content)
            return;

        _modified = true;
        _parentTree.Remove(content.Key);
        stream.Dictionary.Remove(StructParentName);
        if (content.Kids is { } kids)
        {
            kids.RemoveAt(content.Index);
        }
        else
        {
            content.Element.Remove(PdfNames.K);
        }
    }

    /// <summary>
    /// Finds the object reference to an XObject: the element its <c>/StructParent</c> key gives, and the place of the
    /// reference in the kids of the element, an array or a single kid.
    /// </summary>
    private (int Key, PdfDictionary Element, PdfArray? Kids, int Index, PdfDictionary Kid)? FindObject(PdfStream stream)
    {
        if (stream.Dictionary.GetResolved(StructParentName) is not PdfInteger { Value: >= 0 and < int.MaxValue } key
            || !_parentTree.TryGetValue((int)key.Value, out var value)
            || PdfReference.ResolveIfReference(value) is not PdfDictionary element)
        {
            return null;
        }

        switch (element.GetResolved(PdfNames.K))
        {
            case PdfDictionary single when IsReferenceTo(single):
                return ((int)key.Value, element, null, 0, single);
            case PdfArray kids:
                for (var i = 0; i < kids.Count; i++)
                {
                    if (kids.GetResolved(i) is PdfDictionary kid && IsReferenceTo(kid))
                        return ((int)key.Value, element, kids, i, kid);
                }

                break;
        }

        return null;

        bool IsReferenceTo(PdfDictionary kid) => kid[ObjName] is PdfReference reference && ReferenceEquals(reference.Resolve(), stream);
    }

    /// <summary>Writes the parent tree and the entries of the catalog that a tagged document has (14.7.5.4, 14.8.2.1).</summary>
    internal void Write()
    {
        if (_root is null || !_modified)
            return;

        var nums = new PdfArray();
        foreach (var (key, value) in _parentTree.OrderBy(entry => entry.Key))
        {
            nums.Add(PdfInteger.Get(key));
            nums.Add(value);
        }

        // The parent tree is written as one node: the node of the document, when it has one, is replaced
        if (_root[ParentTreeName] is PdfReference reference && reference.Resolve() is PdfDictionary tree)
        {
            tree.Remove(PdfNames.Kids);
            tree.Remove(PdfNames.Limits);
            tree[NumsName] = nums;
        }
        else
        {
            _root[ParentTreeName] = _document.Objects.Add(new PdfDictionary { [NumsName] = nums });
        }

        _root[ParentTreeNextKeyName] = PdfInteger.Get(_nextKey);
        // The other entries of the mark information dictionary (/Suspects, /UserProperties) are kept
        var markInfoName = PdfName.Create("MarkInfo");
        var markedName = PdfName.Create("Marked");
        if (_document.Catalog.Get<PdfDictionary>(markInfoName) is { } markInfo)
        {
            if (!markInfo.GetBoolean(markedName))
            {
                markInfo[markedName] = PdfBoolean.True;
            }
        }
        else
        {
            _document.Catalog[markInfoName] = new PdfDictionary { [markedName] = PdfBoolean.True };
        }

        _modified = false;

        // The annotations of a tagged page are in the order of the structure (12.5.1)
        foreach (var page in _document.Pages)
        {
            if (page.Dictionary.ContainsKey(StructParentsName) && page.Annotations.Count > 0)
            {
                page.Dictionary[PdfName.Create("Tabs")] = PdfNames.S;
            }
        }
    }

    /// <summary>
    /// Removes the content of pages removed from the document (14.7.5): their entries in the parent tree (the marked
    /// content of the pages and their annotations), and the marked-content and object references of the elements whose
    /// page (<c>/Pg</c> of the reference or of its element) is one of the pages. The elements stay.
    /// </summary>
    /// <param name="pages">The pages.</param>
    /// <param name="dictionaries">The dictionaries of the pages.</param>
    /// <param name="walk">The walk to use.</param>
    internal void RemovePages(List<PdfPage> pages, HashSet<PdfDictionary> dictionaries, StructureWalk walk)
    {
        if (_root is null)
            return;

        _modified = true;
        foreach (var page in pages)
        {
            RemoveParentTreeEntries(page);
        }

        // Every element, however deep: an element skipped would keep its content
        walk.Start(_root);
        while (walk.TryPop(out var element))
        {
            var isElementRemoved = PdfPageReferenceRemover.IsPage(element[PgName], dictionaries);
            switch (element.GetResolved(PdfNames.K))
            {
                case PdfArray kids when !walk.TryEnter(kids, isElementRemoved):
                    break;
                case PdfArray kids:
                    for (var i = kids.Count - 1; i >= 0; i--)
                    {
                        if (RemoveOrPush(PdfReference.ResolveIfReference(kids[i]), isElementRemoved))
                        {
                            kids.RemoveAt(i);
                        }
                    }

                    break;
                case { } kid when RemoveOrPush(kid, isElementRemoved):
                    element.Remove(PdfNames.K);
                    break;
            }

            if (isElementRemoved)
            {
                element.Remove(PgName);
            }
        }

        walk.Clear();

        // Gets whether a kid is content of the pages; a kid that is an element is visited
        bool RemoveOrPush(PdfObject kid, bool isElementRemoved)
        {
            switch (kid)
            {
                case PdfInteger:
                    return isElementRemoved;

                case PdfDictionary content when content.IsType(McrName) || content.IsType(ObjrName) || content.ContainsKey(McidName):
                    if (content[PgName] is PdfReference page ? !PdfPageReferenceRemover.IsPage(page, dictionaries) : !isElementRemoved)
                        return false;

                    // The marked content of a form painted on the page has its own entry in the parent tree
                    if (content.GetResolved(StmName) is PdfStream form && form.Dictionary.GetResolved(StructParentsName) is PdfInteger formKey)
                    {
                        _parentTree.Remove((int)formKey.Value);
                    }

                    return true;

                case PdfDictionary element:
                    walk.Push(element);
                    return false;

                default:
                    return false;
            }
        }
    }

    /// <summary>Removes the marked content and the annotations of a page from the parent tree.</summary>
    private void RemoveParentTreeEntries(PdfPage page)
    {
        if (page.Dictionary.GetResolved(StructParentsName) is PdfInteger key)
        {
            _parentTree.Remove((int)key.Value);
        }

        if (page.Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
            return;

        for (var i = 0; i < annotations.Count; i++)
        {
            if (annotations.GetResolved(i) is PdfDictionary annotation && annotation.GetResolved(StructParentName) is PdfInteger annotationKey)
            {
                _parentTree.Remove((int)annotationKey.Value);
            }
        }
    }

    /// <summary>
    /// Puts the elements whose type is a standard type of PDF 2.0 in the PDF 2.0 namespace (14.7.4.2, 14.8.6), as
    /// PDF/UA-2 requires of the <c>Document</c> element at the top of the tree (ISO 14289-2, 8.2.5.2). The other types
    /// stay in the default namespace, the namespace of PDF 1.7, with the role map.
    /// </summary>
    internal void UsePdf2Namespace()
    {
        if (_root is null)
            return;

        if (_root.Get<PdfArray>(NamespacesName) is not { } namespaces)
        {
            namespaces = [];
            _root[NamespacesName] = namespaces;
        }

        var reference = namespaces.OfType<PdfReference>().FirstOrDefault(item => item.Resolve() is PdfDictionary dictionary && dictionary.GetText(NSName) == Pdf2Namespace);
        if (reference is null)
        {
            reference = _document.Objects.Add(new PdfDictionary
            {
                [PdfNames.Type] = NamespaceName,
                [NSName] = PdfString.FromText(Pdf2Namespace),
            });
            namespaces.Add(reference);
        }

        // Every element, however deep
        var walk = new StructureWalk();
        walk.Start(_root);
        while (walk.TryPop(out var parent))
        {
            if (parent.GetResolved(PdfNames.K) is PdfArray kids && !walk.TryEnter(kids))
                continue;

            foreach (var element in GetChildren(parent))
            {
                if (walk.Push(element.Dictionary) && !element.Dictionary.ContainsKey(NSName) && IsPdf2Type(element.Type))
                {
                    element.Dictionary[NSName] = reference;
                }
            }
        }
    }

    /// <summary>Gets a value indicating whether a type is a standard type of PDF 2.0: the types of the table, and the headings <c>H1</c>, <c>H2</c>... (14.8.4.3.2).</summary>
    private static bool IsPdf2Type(string type) => Pdf2Types.Contains(type) || (type.Length > 1 && type[0] == 'H' && type.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0 && type[1] != '0');

    /// <summary>Gets the elements of the marked content of a page or of a form, by marked-content identifier (14.7.5.4).</summary>
    private PdfArray GetContents(PdfDictionary dictionary)
    {
        // A page tagged before keeps its key: its new marked content follows the marked content it has
        if (dictionary.GetResolved(StructParentsName) is PdfInteger existing && _parentTree.TryGetValue((int)existing.Value, out var value) && PdfReference.ResolveIfReference(value) is PdfArray array)
        {
            _parentTree[(int)existing.Value] = array;
            return array;
        }

        var key = _nextKey++;
        array = [];
        _parentTree[key] = array;
        dictionary[StructParentsName] = PdfInteger.Get(key);
        return array;
    }

    /// <summary>Reads the number tree of the parent tree of a document (7.9.7), so that the elements added keep the keys it has.</summary>
    private void ReadParentTree(PdfDictionary root)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        if (root.GetResolved(ParentTreeName) is PdfDictionary tree)
        {
            ReadNumberTree(tree, visited, depth: 0);
        }

        var next = _parentTree.Count == 0 ? 0 : _parentTree.Keys.Max() + 1;
        _nextKey = (int)Math.Max(next, Math.Clamp(root.GetInteger(ParentTreeNextKeyName, 0), 0, int.MaxValue));
    }

    /// <summary>Reads the entries of a node. Several nodes can refer to the same array: it is read once.</summary>
    private void ReadNumberTree(PdfDictionary node, HashSet<PdfObject> visited, int depth)
    {
        if (depth > 32 || !visited.Add(node))
            return;

        if (node.Get<PdfArray>(NumsName) is { } nums && visited.Add(nums))
        {
            for (var i = 0; i + 1 < nums.Count; i += 2)
            {
                if (nums.TryGetResolved<PdfInteger>(i, out var key) && key.Value is >= 0 and < int.MaxValue)
                {
                    _parentTree[(int)key.Value] = nums[i + 1];
                }
            }
        }

        if (node.Get<PdfArray>(PdfNames.Kids) is { } kids && visited.Add(kids))
        {
            foreach (var kid in kids)
            {
                if (PdfReference.ResolveIfReference(kid) is PdfDictionary child)
                {
                    ReadNumberTree(child, visited, depth + 1);
                }
            }
        }
    }
}
