using System.Diagnostics;
using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#interface-element</summary>
/// <seealso href="https://dom.spec.whatwg.org/#element"/>
[IdlInterface("Element", "https://dom.spec.whatwg.org/#element")]
public partial class Element : Node
{
    /// <summary>
    /// An attribute of the element. Most attributes have no namespace, no prefix and no <see cref="Attr"/> node (it is only
    /// created when requested): <see cref="Extra"/> holds the data of the other attributes.
    /// </summary>
    private struct AttributeSlot
    {
        public string LocalName;

        /// <summary>
        /// The value, or null when it is a serialization that was not computed yet: the declarations of the <c>style</c> attribute
        /// changed through the CSSOM, or a list changed through the SVG DOM. Read it with <see cref="GetSlotValue"/>.
        /// </summary>
        public string? StoredValue;

        /// <summary>
        /// The <see cref="Attr"/> node (which has the namespace and the prefix), an <see cref="AttributeNamespace"/>, the
        /// classes of the class attribute parsed from its value (see <see cref="GetClassNames"/>), or null.
        /// </summary>
        public object? Extra;

        public readonly string? Namespace => Extra switch
        {
            Attr attr => attr.NamespaceUri,
            AttributeNamespace name => name.Namespace,
            _ => null,
        };

        public readonly string? Prefix => Extra switch
        {
            Attr attr => attr.Prefix,
            AttributeNamespace name => name.Prefix,
            _ => null,
        };

        public readonly Attr? Node => Extra as Attr;

        public static object? CreateExtra(string? @namespace, string? prefix, Attr? node)
        {
            if (node is not null)
                return node;

            if (@namespace is null && prefix is null)
                return null;

            return AttributeNamespace.Get(@namespace, prefix);
        }
    }

    /// <summary>The namespace and the prefix of an attribute that has no <see cref="Attr"/> node.</summary>
    private sealed class AttributeNamespace(string? @namespace, string? prefix)
    {
        private static readonly AttributeNamespace XLink = new(Namespaces.XLink, "xlink");
        private static readonly AttributeNamespace Xml = new(Namespaces.Xml, "xml");
        private static readonly AttributeNamespace Xmlns = new(Namespaces.Xmlns, "xmlns");
        private static readonly AttributeNamespace XmlnsDefault = new(Namespaces.Xmlns, prefix: null);

        public string? Namespace { get; } = @namespace;

        public string? Prefix { get; } = prefix;

        /// <summary>Returns the namespace and the prefix: the ones of the attributes of the foreign elements (xlink:href, xml:lang, xmlns...) are shared.</summary>
        public static AttributeNamespace Get(string? @namespace, string? prefix) => (@namespace, prefix) switch
        {
            (Namespaces.XLink, "xlink") => XLink,
            (Namespaces.Xml, "xml") => Xml,
            (Namespaces.Xmlns, "xmlns") => Xmlns,
            (Namespaces.Xmlns, null) => XmlnsDefault,
            _ => new AttributeNamespace(@namespace, prefix),
        };
    }

    private AttributeSlot[]? _attributes;
    private int _attributeCount;
    private string? _id;

    /// <summary>
    /// The index of the element among the element children of its parent, cached for :nth-child() and :nth-last-child():
    /// it is valid when <see cref="ElementIndexStamp"/> is the <see cref="Node.ChildrenVersion"/> of the parent plus one.
    /// </summary>
    internal int ElementIndex { get; set; }

    /// <summary>The <see cref="Node.ChildrenVersion"/> of the parent plus one when <see cref="ElementIndex"/> was computed, or 0.</summary>
    internal int ElementIndexStamp { get; set; }

    internal Element(Document document, string localName, string? @namespace, string? prefix)
        : base(document, isElement: true)
    {
        LocalName = localName;
        NamespaceUri = @namespace;
        Prefix = prefix;
        TagId = @namespace == Namespaces.Html || @namespace == Namespaces.MathML ? TagNames.GetTagId(localName) : TagId.Unknown;
    }

    /// <summary>The tag id of the local name, for elements in the HTML and MathML namespaces.</summary>
    internal TagId TagId { get; }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-is-value</summary>
    internal string? IsValue
    {
        get => (RareDataOrNull as ElementRareData)?.IsValue;
        set
        {
            if (value is not null || RareDataOrNull is not null)
            {
                ElementRareData.IsValue = value;
            }
        }
    }

    internal ElementRareData ElementRareData => (ElementRareData)RareData;

    private protected override NodeRareData CreateRareData() => new ElementRareData();

    private ShadowRoot? ShadowRootStorage
    {
        get => (RareDataOrNull as ElementRareData)?.ShadowRoot;
        set => ElementRareData.ShadowRoot = value;
    }

    // The custom element state (3 bits), how the custom element registry is stored (2 bits), whether the element is on the
    // stack of open elements of a parser (1 bit), and whether the parser knows the names of its attributes (1 bit), and
    // whether the element is in the list of active formatting elements of a parser (1 bit), packed in a single byte so that the elements do not get bigger
    private byte _customElementData;

    /// <summary>https://dom.spec.whatwg.org/#concept-element-custom-element-state</summary>
    internal CustomElementState CustomElementState
    {
        get => (CustomElementState)(_customElementData & 0b111);
        set => _customElementData = (byte)((_customElementData & ~0b111) | (int)value);
    }

    /// <summary>How the custom element registry of the element is stored (see <see cref="CustomElementRegistry"/>).</summary>
    private ElementRegistryKind RegistryKind
    {
        get => (ElementRegistryKind)((_customElementData >> 3) & 0b11);
        set => _customElementData = (byte)((_customElementData & ~0b11000) | ((int)value << 3));
    }

    /// <summary>Whether the element is on the stack of open elements of the HTML parser that created it (see <see cref="Html.Parsing.OpenElementStack"/>).</summary>
    internal bool IsOnParserStack
    {
        get => (_customElementData & 0b100000) != 0;
        set => _customElementData = (byte)(value ? _customElementData | 0b100000 : _customElementData & ~0b100000);
    }

    /// <summary>
    /// Whether the HTML parser knows the names of the attributes of the element: it is reset when an attribute is removed (the
    /// parser compares the number of attributes to find the ones added by scripts).
    /// </summary>
    internal bool HasParserAttributeNames
    {
        get => (_customElementData & 0b1000000) != 0;
        set => _customElementData = (byte)(value ? _customElementData | 0b1000000 : _customElementData & ~0b1000000);
    }

    /// <summary>Whether the element is in the list of active formatting elements of the HTML parser that created it (see <see cref="Html.Parsing.ActiveFormattingElements"/>).</summary>
    internal bool IsInActiveFormattingElements
    {
        get => (_customElementData & 0b10000000) != 0;
        set => _customElementData = (byte)(value ? _customElementData | 0b10000000 : _customElementData & ~0b10000000);
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#element-custom-element-registry. Most elements use the registry of their node document,
    /// which is not stored in each element: only the other registries (scoped registries) are stored in the rare data.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-customelementregistry"/>
    [IdlMember("customElementRegistry", "https://dom.spec.whatwg.org/#dom-element-customelementregistry")]
    public CustomElementRegistry? CustomElementRegistry
    {
        get => RegistryKind switch
        {
            ElementRegistryKind.Document => NodeDocument.CustomElementRegistryStorage,
            ElementRegistryKind.Explicit => ElementRareData.CustomElementRegistry,
            _ => null,
        };
        internal set
        {
            if (value is null)
            {
                RegistryKind = ElementRegistryKind.None;
            }
            else if (ReferenceEquals(value, NodeDocument.CustomElementRegistryStorage))
            {
                RegistryKind = ElementRegistryKind.Document;
            }
            else
            {
                RegistryKind = ElementRegistryKind.Explicit;
            }

            if (RegistryKind == ElementRegistryKind.Explicit || RareDataOrNull is ElementRareData { CustomElementRegistry: not null })
            {
                ElementRareData.CustomElementRegistry = RegistryKind == ElementRegistryKind.Explicit ? value : null;
            }
        }
    }

    /// <summary>
    /// Whether the registry of the element is the global registry of its node document, whatever it is: the element was
    /// created with the registry of its document, or adopted with the effective global registry of its document (see
    /// <see cref="Document.Adopt"/>). The registry is null while the document has no registry (e.g. an inert template contents
    /// owner document), but the element gets the global registry of the document it is adopted into, unlike an element
    /// whose registry is null.
    /// </summary>
    internal bool HasDocumentRegistry => RegistryKind == ElementRegistryKind.Document;

    /// <summary>
    /// https://dom.spec.whatwg.org/#element-keep-custom-element-registry-null: the registry of an element parsed with the
    /// <c>customelementregistry</c> attribute stays null when the element is adopted, cloned or imported.
    /// </summary>
    internal bool KeepsCustomElementRegistryNull => RegistryKind == ElementRegistryKind.KeptNull;

    /// <summary>Sets the registry of the element to null, and keeps it null (see <see cref="KeepsCustomElementRegistryNull"/>).</summary>
    internal void KeepCustomElementRegistryNull()
    {
        CustomElementRegistry = null;
        RegistryKind = ElementRegistryKind.KeptNull;
    }

    /// <summary>
    /// Whether the serialization of the element generates a <c>customelementregistry</c> attribute: its registry is null or
    /// scoped, and is not the one of its parent (the one of its node document without a parent that has a registry).
    /// </summary>
    internal bool SerializesCustomElementRegistryAttribute
    {
        get
        {
            if (!IsHtmlNamespace)
                return false;

            var registry = CustomElementRegistry;
            if (Dom.CustomElementRegistry.IsGlobal(registry))
                return false;

            var contextRegistry = Dom.CustomElementRegistry.LookUp(ParentNode is Element or Dom.ShadowRoot ? ParentNode : NodeDocument);
            return !ReferenceEquals(registry, contextRegistry) && !HasAttributeNS(null, "customelementregistry");
        }
    }

    /// <summary>Makes the registry of the element the global registry of its node document (see <see cref="HasDocumentRegistry"/>).</summary>
    internal void UseDocumentRegistry()
    {
        RegistryKind = ElementRegistryKind.Document;
        if (RareDataOrNull is ElementRareData { CustomElementRegistry: not null } rareData)
        {
            rareData.CustomElementRegistry = null;
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-custom-element-definition</summary>
    internal CustomElementDefinition? CustomElementDefinition
    {
        get => (RareDataOrNull as ElementRareData)?.CustomElementDefinition;
        set
        {
            if (value is not null || RareDataOrNull is not null)
            {
                ElementRareData.CustomElementDefinition = value;
            }
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-custom</summary>
    internal bool IsCustom => CustomElementState == CustomElementState.Custom;

    /// <summary>Gets the node type of an element, which is <c>1</c> (<c>ELEMENT_NODE</c>).</summary>
    public override ushort NodeType => ElementNode;

    /// <summary>Gets the node name of the element, which is its tag name.</summary>
    public override string NodeName => TagName;

    /// <summary>Gets the namespace of the element, or null when it has none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-namespaceuri"/>
    [IdlMember("namespaceURI", "https://dom.spec.whatwg.org/#dom-element-namespaceuri")]
    public string? NamespaceUri { get; }

    /// <summary>Gets the namespace prefix of the element, or null when it has none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-prefix"/>
    [IdlMember("prefix", "https://dom.spec.whatwg.org/#dom-element-prefix")]
    public string? Prefix { get; internal set; }

    /// <summary>Gets the local name of the element.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-localname"/>
    [IdlMember("localName", "https://dom.spec.whatwg.org/#dom-element-localname")]
    public string LocalName { get; }

    /// <summary>https://dom.spec.whatwg.org/#element-qualified-name</summary>
    internal string QualifiedName => Prefix is null ? LocalName : Prefix + ":" + LocalName;

    /// <summary>https://dom.spec.whatwg.org/#element-html-uppercased-qualified-name</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-tagname"/>
    [IdlMember("tagName", "https://dom.spec.whatwg.org/#dom-element-tagname")]
    public string TagName
    {
        get
        {
            if (IsHtmlNamespace && NodeDocument.IsHtmlDocument)
            {
                // The uppercased names of the well-known elements are not allocated on each call
                if (Prefix is null && TagId != TagId.Unknown)
                    return TagNames.GetUppercaseName(TagId);

                return InfraAscii.ToAsciiUppercase(QualifiedName);
            }

            return QualifiedName;
        }
    }

    internal bool IsHtmlNamespace
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ReferenceEquals(NamespaceUri, Namespaces.Html);
    }

    internal bool IsSvgNamespace => NamespaceUri == Namespaces.Svg;

    /// <summary>Returns whether this element is an HTML element with the given tag id.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsHtml(TagId tagId) => TagId == tagId && IsHtmlNamespace;

    /// <summary>Gets or sets the value of the <c>id</c> attribute.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-id"/>
    [IdlMember("id", "https://dom.spec.whatwg.org/#dom-element-id")]
    public string Id
    {
        get => _id ?? "";
        set => SetAttribute("id", value);
    }

    /// <summary>The ID of the element (https://dom.spec.whatwg.org/#concept-id), or null.</summary>
    internal string? IdValue => _id;

    /// <summary>Gets or sets the <c>elementtiming</c> attribute: the identifier of the element timing entries of the element (https://w3c.github.io/element-timing/#sec-elements-exposed).</summary>
    /// <seealso href="https://w3c.github.io/element-timing/#dom-element-elementtiming"/>
    [IdlMember("elementTiming", "https://w3c.github.io/element-timing/#dom-element-elementtiming")]
    public string ElementTiming
    {
        get => GetAttributeValue("elementtiming") ?? "";
        set => SetAttribute("elementtiming", value);
    }

    /// <summary>Gets or sets the value of the <c>slot</c> attribute.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-slot"/>
    [IdlMember("slot", "https://dom.spec.whatwg.org/#dom-element-slot")]
    public string Slot
    {
        get => GetAttributeValue("slot") ?? "";
        set => SetAttribute("slot", value);
    }

    /// <summary>
    /// Gets the slot the element is assigned to, or null when it is not assigned to an open shadow tree slot.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-slotable-assignedslot"/>
    [IdlMember("assignedSlot", "https://dom.spec.whatwg.org/#dom-slotable-assignedslot")]
    public HtmlSlotElement? AssignedSlot => Slots.FindASlot(this, open: true);

    /// <summary>Gets or sets the value of the <c>class</c> attribute.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-classname"/>
    [IdlMember("className", "https://dom.spec.whatwg.org/#dom-element-classname")]
    public string ClassName
    {
        get => GetAttributeValue("class") ?? "";
        set => SetAttribute("class", value);
    }

    /// <summary>
    /// Gets or sets the concatenation of the text of the descendant text nodes; setting it replaces all the children.
    /// </summary>
    public override string? TextContent
    {
        get => GetDescendantTextContent();
        set => StringReplaceAll(value ?? "");
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Attributes
    // ----------------------------------------------------------------------------------------------------------------

    internal int AttributeCount => _attributeCount;

    internal string GetAttributeLocalName(int index) => _attributes![index].LocalName;

    internal string? GetAttributeNamespace(int index) => _attributes![index].Namespace;

    internal string? GetAttributePrefix(int index) => _attributes![index].Prefix;

    internal string GetAttributeValue(int index) => GetSlotValue(ref _attributes![index]);

    private string GetSlotValue(ref AttributeSlot slot) => slot.StoredValue ??= SerializeOutdatedAttribute(slot.LocalName);

    private string SerializeOutdatedAttribute(string localName)
    {
        // (only the attributes without namespace are serialized when they are read)
        var rareData = ElementRareData;
        if (rareData.OutdatedAttributes is { } outdatedAttributes)
        {
            for (var i = 0; i < outdatedAttributes.Count; i++)
            {
                var binding = outdatedAttributes[i];
                if (binding.LocalName == localName)
                {
                    outdatedAttributes.RemoveAt(i);
                    return binding.SerializeOutdatedValue();
                }
            }
        }

        return rareData.Style!.SerializeOutdatedStyleAttribute();
    }

    /// <summary>
    /// Changes the value of the <c>style</c> attribute to the serialization of the declarations of <see cref="GetInlineStyle"/>,
    /// which changed (https://drafts.csswg.org/cssom/#update-style-attribute-for), without computing this value: it is
    /// serialized when it is read. The steps of a change of the attribute run (see <see cref="HandleAttributeChanges"/>),
    /// except the ones that only read the declarations of the value: the caller records them. Returns false, without
    /// changing the attribute, when the element has no <c>style</c> attribute or when one of these steps needs the values.
    /// </summary>
    /// <param name="mayDeclareTimeline">Whether the previous or the current declarations may declare a named timeline.</param>
    internal bool TrySetOutdatedStyleAttribute(bool mayDeclareTimeline)
    {
        var index = FindAttribute(null, "style");
        if (index < 0 || NeedsAttributeValues("style"))
            return false;

        SetOutdatedAttributeAt(index);
        var document = NodeDocument;
        if (InteractionContext.Current is not null)
        {
            document.RecordNodeModifiedForInteractionPaintTiming(this);
        }

        document.OnInlineStyleChangedForStyles(this, mayDeclareTimeline);
        return true;
    }

    private void SetOutdatedAttributeAt(int index)
    {
        ref var slot = ref _attributes![index];
        slot.StoredValue = null;
        if (NodeDocument.HasMutationObservers)
        {
            MutationObserver.QueueMutationRecord("attributes", this, slot.LocalName, @namespace: null, oldValue: null, [], [], previousSibling: null, nextSibling: null);
        }
    }

    /// <summary>
    /// Changes the value of an attribute to the serialization of the SVG DOM object that reflects it, without computing this
    /// value: it is serialized when it is read (see <see cref="SvgAttributeBinding.SerializeOutdatedValue"/>). Returns false,
    /// without changing the attribute, when the element does not have the attribute or when a step of the change needs the values.
    /// </summary>
    internal bool TrySetOutdatedAttribute(SvgAttributeBinding binding)
    {
        // (the changes of the attributes of the animation elements update their timing)
        var index = FindAttribute(null, binding.LocalName);
        if (index < 0 || this is SvgAnimationElement || NeedsAttributeValues(binding.LocalName))
            return false;

        var outdatedAttributes = ElementRareData.OutdatedAttributes ??= [];
        if (!outdatedAttributes.Contains(binding))
        {
            // The value written by another object that reflects the attribute is replaced
            outdatedAttributes.RemoveAll(other => other.LocalName == binding.LocalName);
            outdatedAttributes.Add(binding);
        }

        SetOutdatedAttributeAt(index);
        NodeDocument.OnOutdatedAttributeChangedForStyles(this, binding.LocalName);
        return true;
    }

    /// <summary>Whether the value of an attribute is the serialization of the SVG DOM object of a binding, not computed yet.</summary>
    internal bool IsOutdatedAttribute(SvgAttributeBinding binding) => RareDataOrNull is ElementRareData { OutdatedAttributes: { } outdatedAttributes } && outdatedAttributes.Contains(binding);

    /// <summary>Whether a change of an attribute reports its values: to an editing transaction, to an <c>attributeChangedCallback</c>, or to a mutation observer that records the old values.</summary>
    internal bool NeedsAttributeValues(string localName)
        => NodeDocument.EditingRecorder is not null
            || (IsCustom && CustomElementDefinition!.ObservesAttribute(localName))
            || (NodeDocument.HasMutationObservers && MutationObserver.RecordsOldAttributeValue(this, localName));

    /// <summary>Returns the qualified name of the attribute at <paramref name="index"/>.</summary>
    internal string GetAttributeQualifiedName(int index)
    {
        ref var slot = ref _attributes![index];
        return slot.Prefix is null ? slot.LocalName : slot.Prefix + ":" + slot.LocalName;
    }

    /// <summary>Returns the value of the attribute with the given local name and no namespace, or null.</summary>
    internal string? GetAttributeValue(string localName)
    {
        var index = FindAttribute(null, localName);
        return index < 0 ? null : GetSlotValue(ref _attributes![index]);
    }

    /// <summary>Returns the value of the attribute with the given namespace and local name, or null.</summary>
    internal string? GetAttributeValue(string? @namespace, string localName)
    {
        var index = FindAttribute(@namespace, localName);
        return index < 0 ? null : GetSlotValue(ref _attributes![index]);
    }

    /// <summary>
    /// Returns the animated value of an attribute of an SVG element (https://svgwg.org/specs/animations/#TermAnimatedValue): the
    /// value of the SMIL animations in effect, or the value of the attribute with the given local name and no namespace.
    /// </summary>
    internal string? GetAnimatedAttributeValue(string localName)
    {
        if (NodeDocument.SmilOrNull is { } smil && smil.GetAttributeValue(this, localName) is { } animated)
            return animated;

        return GetAttributeValue(localName);
    }

    /// <summary>Returns the animated value of an attribute for the SVG DOM (<c>animVal</c>): the SMIL animations are sampled first when something changed.</summary>
    internal string? GetSampledAnimatedAttributeValue(string localName)
    {
        if (NodeDocument.SmilOrNull is not { } smil)
            return GetAttributeValue(localName);

        smil.Flush();
        return smil.GetAttributeValue(this, localName) ?? GetAttributeValue(localName);
    }

    internal bool HasAttributeWithLocalName(string localName) => FindAttribute(null, localName) >= 0;

    /// <summary>Finds an attribute by namespace and local name (https://dom.spec.whatwg.org/#concept-element-attributes-get-by-namespace).</summary>
    internal int FindAttribute(string? @namespace, string localName)
    {
        if (@namespace is { Length: 0 })
        {
            @namespace = null;
        }

        var attributes = _attributes;
        for (var i = 0; i < _attributeCount; i++)
        {
            ref var slot = ref attributes![i];
            if (slot.LocalName == localName && slot.Namespace == @namespace)
                return i;
        }

        return -1;
    }

    /// <summary>Finds an attribute by qualified name (https://dom.spec.whatwg.org/#concept-element-attributes-get-by-name).</summary>
    internal int FindAttributeByQualifiedName(string qualifiedName)
    {
        if (IsHtmlNamespace && NodeDocument.IsHtmlDocument)
        {
            qualifiedName = InfraAscii.ToAsciiLowercase(qualifiedName);
        }

        var attributes = _attributes;
        for (var i = 0; i < _attributeCount; i++)
        {
            ref var slot = ref attributes![i];
            if (slot.Prefix is null)
            {
                if (slot.LocalName == qualifiedName)
                    return i;
            }
            else if (qualifiedName.Length == slot.Prefix.Length + 1 + slot.LocalName.Length &&
                qualifiedName.AsSpan().StartsWith(slot.Prefix) &&
                qualifiedName[slot.Prefix.Length] == ':' &&
                qualifiedName.AsSpan(slot.Prefix.Length + 1).SequenceEqual(slot.LocalName))
            {
                return i;
            }
        }

        return -1;
    }

    internal int IndexOfAttributeNode(Attr attr)
    {
        var attributes = _attributes;
        for (var i = 0; i < _attributeCount; i++)
        {
            if (ReferenceEquals(attributes![i].Node, attr))
                return i;
        }

        return -1;
    }

    internal string GetAttributeValueForNode(Attr attr)
    {
        var index = IndexOfAttributeNode(attr);
        Debug.Assert(index >= 0);
        return GetSlotValue(ref _attributes![index]);
    }

    /// <summary>Returns the Attr node for the attribute at <paramref name="index"/>, creating it when needed.</summary>
    internal Attr GetAttributeNodeAt(int index)
    {
        ref var slot = ref _attributes![index];
        if (slot.Node is { } node)
            return node;

        node = new Attr(NodeDocument, slot.LocalName, slot.Namespace, slot.Prefix, GetSlotValue(ref slot)) { OwnerElement = this };
        slot.Extra = node;
        return node;
    }

    internal IEnumerable<Attr> GetAttributeNodesForComparison()
    {
        for (var i = 0; i < _attributeCount; i++)
        {
            yield return GetAttributeNodeAt(i);
        }
    }

    /// <summary>
    /// Appends an attribute (https://dom.spec.whatwg.org/#concept-element-attributes-append) without checking for duplicates.
    /// Used by the parsers and by <see cref="SetAttributeValue(string, string, string?, string?)"/>.
    /// </summary>
    internal void AppendAttribute(string localName, string? @namespace, string? prefix, string value, Attr? node = null)
    {
        AddAttributeSlot(localName, @namespace, prefix, value, node);
        HandleAttributeChanges(localName, @namespace, oldValue: null, value);
    }

    /// <summary>
    /// Appends an attribute of an element that a parser creates (https://html.spec.whatwg.org/multipage/parsing.html#create-an-element-for-the-token),
    /// which is not connected yet: the change of its styles is not recorded for each attribute, <see cref="EndParsedAttributes"/>
    /// increments the version of the DOM once.
    /// </summary>
    internal void AppendParsedAttribute(string localName, string? @namespace, string? prefix, string value)
    {
        AddAttributeSlot(localName, @namespace, prefix, value, node: null);
        HandleAttributeChanges(localName, @namespace, oldValue: null, value, parsed: true);
    }

    /// <summary>Ends the attributes appended by <see cref="AppendParsedAttribute"/>.</summary>
    internal void EndParsedAttributes()
    {
        if (_attributeCount > 0 && !IsConnected)
        {
            NodeDocument.OnParsedAttributesAppended();
        }
    }

    private void AddAttributeSlot(string localName, string? @namespace, string? prefix, string value, Attr? node)
    {
        if (_attributes is null)
        {
            _attributes = new AttributeSlot[1];
        }
        else if (_attributeCount == _attributes.Length)
        {
            Array.Resize(ref _attributes, _attributes.Length * 2);
        }

        _attributes[_attributeCount++] = new AttributeSlot { LocalName = localName, StoredValue = value, Extra = AttributeSlot.CreateExtra(@namespace, prefix, node) };
        if (node is not null)
        {
            node.OwnerElement = this;
        }
    }

    /// <summary>Allocates the storage of the attributes of an element created by a parser, which knows their number.</summary>
    internal void EnsureAttributeCapacity(int count)
    {
        if (count > 0 && _attributes is null)
        {
            _attributes = new AttributeSlot[count];
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-attributes-change</summary>
    internal void ChangeAttribute(Attr attr, string value)
    {
        var index = IndexOfAttributeNode(attr);
        Debug.Assert(index >= 0);
        ChangeAttributeAt(index, value);
    }

    private void ChangeAttributeAt(int index, string value)
    {
        ref var slot = ref _attributes![index];
        var oldValue = GetSlotValue(ref slot);
        slot.StoredValue = value;
        if (slot.Extra is List<string>)
        {
            // The classes parsed from the old value
            slot.Extra = null;
        }

        HandleAttributeChanges(slot.LocalName, slot.Namespace, oldValue, value);
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-attributes-remove</summary>
    internal Attr? RemoveAttributeAt(int index, bool createNode)
    {
        var value = GetSlotValue(ref _attributes![index]);
        var slot = _attributes[index];
        Array.Copy(_attributes, index + 1, _attributes, index, _attributeCount - index - 1);
        _attributeCount--;
        _attributes[_attributeCount] = default;
        HasParserAttributeNames = false;

        var node = slot.Node;
        if (node is null && createNode)
        {
            node = new Attr(NodeDocument, slot.LocalName, slot.Namespace, slot.Prefix, value);
        }

        if (node is not null)
        {
            node.DetachedValue = value;
            node.OwnerElement = null;
        }

        HandleAttributeChanges(slot.LocalName, slot.Namespace, value, newValue: null);
        return node;
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-attributes-remove-by-namespace (with a null namespace).</summary>
    internal void RemoveAttributeByLocalName(string localName)
    {
        var index = FindAttribute(null, localName);
        if (index >= 0)
        {
            RemoveAttributeAt(index, createNode: false);
        }
    }

    private static readonly System.Collections.Frozen.FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> ElementEventHandlerNames = Html.EventHandlerNames.Elements.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly System.Collections.Frozen.FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> WindowReflectingEventHandlerNames = Html.EventHandlerNames.WindowReflecting.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// Returns the type of the event handler (the name without "on") when the attribute is an event handler content attribute
    /// of the element (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-content-attributes), or null. The
    /// type is the string of the list of the event handlers: no string is allocated for each attribute.
    /// </summary>
    private string? GetEventHandlerContentAttributeType(string localName)
    {
        if (this is not (HtmlElement or SvgElement or MathMLElement))
            return null;

        var type = localName.AsSpan(2);
        if (ElementEventHandlerNames.TryGetValue(type, out var name))
            return name;

        foreach (var fullscreenType in Html.EventHandlerContentAttributes.FullscreenTypes)
        {
            if (type.SequenceEqual(fullscreenType))
                return fullscreenType;
        }

        // https://svgwg.org/specs/animations/#InterfaceSVGAnimationElement
        if (this is SvgAnimationElement)
        {
            foreach (var animationType in Html.EventHandlerContentAttributes.SvgAnimationTypes)
            {
                if (type.SequenceEqual(animationType))
                    return animationType;
            }
        }

        // https://w3c.github.io/encrypted-media/#htmlmediaelement-extensions
        if (this is HtmlMediaElement)
        {
            foreach (var encryptedMediaType in Html.EventHandlerContentAttributes.EncryptedMediaTypes)
            {
                if (type.SequenceEqual(encryptedMediaType))
                    return encryptedMediaType;
            }
        }

        return IsHtmlNamespace && TagId is Html.TagId.Body or Html.TagId.Frameset && WindowReflectingEventHandlerNames.TryGetValue(type, out name) ? name : null;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-attributes:concept-element-attributes-change-ext</summary>
    private void OnEventHandlerContentAttributeChanged(string type, string? value)
    {
        var target = GetEventHandlerTarget(type);
        if (target is null)
            return;

        // The inline check of the content security policies: a blocked value does not change the event handler. A document
        // without a browsing context (DOMParser, the template contents, createHTMLDocument()) has an empty CSP list, as in the
        // browsers: its event handlers are not checked against the policies of the window that created it. The nodes of the
        // fragment parsing algorithm (innerHTML) are created in a document of the parser: the document where they are inserted decides.
        if (value is not null && (NodeDocument.FragmentParsingDestination ?? NodeDocument).BrowsingContext is not null && ContentSecurityPolicy.ShouldBlockInline(this, ContentSecurityPolicyInlineType.ScriptAttribute, value))
            return;

        var map = target.GetEventHandlerMap(create: value is not null);
        if (map is null)
            return;

        if (!map.TryGetValue(type, out var handler))
        {
            if (value is null)
                return;

            handler = new EventHandlerAttribute(target, type);
            map[type] = handler;
        }

        if (value is null)
        {
            handler.SetValue(null);
        }
        else
        {
            handler.SetUncompiled(this, value);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#determining-the-target-of-an-event-handler</summary>
    internal override EventTarget? GetEventHandlerTarget(string type)
    {
        if (!IsHtmlNamespace || TagId is not (Html.TagId.Body or Html.TagId.Frameset) || !Html.EventHandlerNames.WindowReflecting.Contains(type))
            return this;

        // The Window-reflecting body element event handlers are the event handlers of the Window of an active document. The
        // nodes of the fragment parsing algorithm (e.g. outerHTML) are created in a document of the parser: the document where
        // they are inserted is used, as the browsers create them in that document.
        var document = NodeDocument.FragmentParsingDestination ?? NodeDocument;
        return ReferenceEquals(document.BrowsingContext?.Document, document) ? document.RelevantWindow : null;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/dom.html#the-style-attribute: the declarations of a <c>style</c> attribute
    /// whose value is blocked by the inline check of the content security policies are not applied (see
    /// <see cref="ElementRareData.BlockedStyleAttribute"/>). The values set by the CSSOM and by the cloning are not checked.
    /// </summary>
    private void CheckStyleAttribute(string? value)
    {
        var rareData = RareDataOrNull as ElementRareData;
        if (rareData is { SkipStyleAttributeCheck: true })
            return;

        if (value is not null && ContentSecurityPolicy.ShouldBlockInline(this, ContentSecurityPolicyInlineType.StyleAttribute, value))
        {
            ElementRareData.BlockedStyleAttribute = value;
        }
        else if (rareData is not null)
        {
            rareData.BlockedStyleAttribute = null;
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-element-attributes-set-value</summary>
    internal void SetAttributeValue(string localName, string value, string? prefix = null, string? @namespace = null)
    {
        var index = FindAttribute(@namespace, localName);
        if (index < 0)
        {
            AppendAttribute(localName, @namespace, prefix, value);
            return;
        }

        ChangeAttributeAt(index, value);
    }

    /// <summary>https://dom.spec.whatwg.org/#handle-attribute-changes</summary>
    private void HandleAttributeChanges(string localName, string? @namespace, string? oldValue, string? newValue, bool parsed = false)
    {
        using var scope = CEReactionsScope.Enter();
        QueueMutationRecordIfObserved("attributes", this, localName, @namespace, oldValue);
        if (IsCustom)
        {
            CustomElementReactions.EnqueueCallbackReaction(this, CustomElementCallbackKind.AttributeChanged, [localName, oldValue, newValue, @namespace]);
        }

        AttributeChangeSteps(localName, oldValue, newValue, @namespace);

        // https://wicg.github.io/soft-navigations/#sec-html-node: the class, the style or a resource attribute of the element is
        // modified by the current interaction
        if (InteractionContext.Current is not null && (@namespace is null ? localName is "class" or "style" or "src" or "srcset" or "poster" or "href" or "data" : localName == "href"))
        {
            NodeDocument.RecordNodeModifiedForInteractionPaintTiming(this);
        }

        if (newValue is not null && @namespace is null && localName == "name" && IsHtmlNamespace && TagId is TagId.Embed or TagId.Form or TagId.Img or TagId.Object)
        {
            NodeDocument.HasNamedObjectElements = true;
        }

        if (@namespace is null && localName is "id" or "name")
        {
            NodeDocument.OnIdOrNameAttributeChanged();
        }

        if (@namespace is null && (localName == "name" || localName == "id") && DocumentNamedItemMap.IsCandidate(this))
        {
            DocumentNamedItemMap.OnAttributeChanged(this, localName, oldValue, newValue);
        }

        // https://html.spec.whatwg.org/multipage/links.html#link-type-expect: the link rel=expect elements respond to the
        // changes of the id attributes, and of the name attributes of the a elements, of the elements that are not on the
        // stack of open elements of the parser
        if (@namespace is null && NodeDocument.HasRenderBlockingElements && (localName == "id" || (localName == "name" && IsHtml(TagId.A))) && IsConnected && !NodeDocument.IsOnStackOfOpenElements(this))
        {
            NodeDocument.ProcessInternalResourceLinks(this);
        }

        // The styles of an element created by a parser are not computed before it is inserted (see EndParsedAttributes)
        if (!parsed || IsConnected)
        {
            NodeDocument.OnAttributeChangedForStyles(this, localName, @namespace, oldValue, newValue);
        }
    }

    /// <summary>The attribute change steps (https://dom.spec.whatwg.org/#concept-element-attributes-change-ext).</summary>
    internal virtual void AttributeChangeSteps(string localName, string? oldValue, string? value, string? @namespace)
    {
        if (@namespace is not null)
            return;

        if (RareDataOrNull is ElementRareData rareData && (rareData.ExplicitlySetAttrElements is not null || rareData.ExplicitlySetAttrElementLists is not null))
        {
            Html.Reflection.OnAttributeChanged(this, localName);
        }

        // A single dispatch on the name: the steps run for each attribute that a parser appends
        switch (localName)
        {
            case "style":
                StyleAttributeChangeSteps(value);
                break;

            case "containertiming":
                if (this is HtmlElement containerRoot)
                {
                    // https://w3c.github.io/container-timing/: the element is a container root
                    if (value is not null)
                    {
                        NodeDocument.OnContainerTimingRootRegistered();
                    }

                    if (value != oldValue && IsConnected)
                    {
                        NodeDocument.ResetContainerTimingRoot(containerRoot);
                    }
                }

                break;

            case "nonce":
                if (this is HtmlElement or SvgElement or MathMLElement)
                {
                    // https://html.spec.whatwg.org/multipage/urls-and-fetching.html#nonce-attributes
                    CryptographicNonce = value ?? "";
                }

                break;

            case "id":
                IdAttributeChangeSteps(value);
                break;

            case "form":
                NodeDocument.HasExternalFormControls = true;
                NodeDocument.OnFormOwnersChanged();
                break;

            case "aria-owns":
                if (value is not null)
                {
                    NodeDocument.OnAriaOwnsSet();
                }

                break;

            case "slot":
                if (Slots.ShouldUpdateName(oldValue, value))
                {
                    // https://dom.spec.whatwg.org/#slotable-name
                    GetOrCreateSlottable().Name = value ?? "";
                    Slots.OnSlottableNameChanged(this);
                }

                break;

            default:
                if (localName.StartsWith("on", StringComparison.Ordinal) && GetEventHandlerContentAttributeType(localName) is { } type)
                {
                    OnEventHandlerContentAttributeChanged(type, value);
                }

                break;
        }
    }

    private void StyleAttributeChangeSteps(string? value)
    {
        if (value is not null)
        {
            RecordInlineStyleFeatures(value);
        }

        if (this is HtmlElement or SvgElement or MathMLElement && (value is not null || RareDataOrNull is ElementRareData { BlockedStyleAttribute: not null }))
        {
            CheckStyleAttribute(value);
        }
    }

    /// <summary>Records the features of the document that the declarations of a style attribute use.</summary>
    /// <param name="text">The value of the attribute, or the name of a declaration.</param>
    internal void RecordInlineStyleFeatures(string text)
    {
        var document = NodeDocument;
        if (!document.InlineStylesDeclareAnimations && (text.Contains("animation", StringComparison.OrdinalIgnoreCase) || text.Contains("transition", StringComparison.OrdinalIgnoreCase)))
        {
            // The CSS animations and transitions of the document are updated at each frame
            document.InlineStylesDeclareAnimations = true;
        }

        if (!document.InlineStylesDeclareContentVisibility && (text.Contains("content-visibility", StringComparison.OrdinalIgnoreCase) || text.Contains("contain-intrinsic", StringComparison.OrdinalIgnoreCase)))
        {
            // The document is laid out by the rendering steps (see StyleEngine.MayHaveContentVisibility)
            document.InlineStylesDeclareContentVisibility = true;
        }

        if (!document.InlineStylesDeclarePositionTryFallbacks && text.Contains("position-try", StringComparison.OrdinalIgnoreCase))
        {
            // The document is laid out by the rendering steps (see StyleEngine.MayHavePositionTryFallbacks)
            document.InlineStylesDeclarePositionTryFallbacks = true;
        }

        if (!document.InlineStylesDeclareScrollSnapType && text.Contains("scroll-snap-type", StringComparison.OrdinalIgnoreCase))
        {
            // The document is laid out by the rendering steps (see StyleEngine.MayHaveScrollSnapContainers)
            document.InlineStylesDeclareScrollSnapType = true;
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#ref-for-concept-element-attributes-change-ext</summary>
    private void IdAttributeChangeSteps(string? value)
    {
        var newId = string.IsNullOrEmpty(value) ? null : value;
        if (!string.Equals(_id, newId, StringComparison.Ordinal) && ParentNode is not null && NodeDocument.HasIdMaps && IdMap.GetForRoot(GetRoot()) is { } idMap)
        {
            if (_id is not null)
            {
                idMap.Remove(_id, this);
            }

            if (newId is not null)
            {
                idMap.Add(newId, this);
            }
        }

        var oldId = _id;
        _id = newId;
        if (!string.Equals(oldId, newId, StringComparison.Ordinal) && IsConnected && NodeDocument.HasFormAttributeElements)
        {
            if (oldId is not null)
            {
                NodeDocument.OnIdChangedForFormAttributeElements(oldId);
            }

            if (newId is not null)
            {
                NodeDocument.OnIdChangedForFormAttributeElements(newId);
            }
        }
    }

    /// <summary>Returns a value indicating whether the element has at least one attribute.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-hasattributes"/>
    [IdlMember("hasAttributes", "https://dom.spec.whatwg.org/#dom-element-hasattributes")]
    public bool HasAttributes() => _attributeCount > 0;

    /// <summary>Returns the qualified names of the attributes of the element.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-getattributenames"/>
    [IdlMember("getAttributeNames", "https://dom.spec.whatwg.org/#dom-element-getattributenames")]
    public IReadOnlyList<string> GetAttributeNames()
    {
        var result = new string[_attributeCount];
        for (var i = 0; i < _attributeCount; i++)
        {
            result[i] = GetAttributeQualifiedName(i);
        }

        return result;
    }

    /// <summary>Returns the value of the attribute with the given qualified name, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-getattribute"/>
    [IdlMember("getAttribute", "https://dom.spec.whatwg.org/#dom-element-getattribute")]
    public string? GetAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var index = FindAttributeByQualifiedName(qualifiedName);
        return index < 0 ? null : GetSlotValue(ref _attributes![index]);
    }

    /// <summary>
    /// Returns the value of the attribute with the given namespace and local name, or null when there is none.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-getattributens"/>
    [IdlMember("getAttributeNS", "https://dom.spec.whatwg.org/#dom-element-getattributens")]
    public string? GetAttributeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return GetAttributeValue(@namespace, localName);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-element-setattribute</summary>
    /// <exception cref="TypeErrorException">Trusted Types are enforced for the attribute and the default policy did not convert the value.</exception>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-setattribute"/>
    [IdlMember("setAttribute", "https://dom.spec.whatwg.org/#dom-element-setattribute")]
    public void SetAttribute(string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        SetAttributeCore(qualifiedName, value);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-element-setattribute</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-setattribute"/>
    [IdlMember("setAttribute", "https://dom.spec.whatwg.org/#dom-element-setattribute")]
    public void SetAttribute(string qualifiedName, TrustedType value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        SetAttributeCore(qualifiedName, value);
    }

    /// <param name="value">A <see cref="string"/> or a <see cref="TrustedType"/>.</param>
    private void SetAttributeCore(string qualifiedName, object value)
    {
        if (!XmlNames.IsValidAttributeLocalName(qualifiedName))
            throw DomException.InvalidCharacter($"'{qualifiedName}' is not a valid attribute name");

        if (IsHtmlNamespace && NodeDocument.IsHtmlDocument)
        {
            qualifiedName = InfraAscii.ToAsciiLowercase(qualifiedName);
        }

        // The check uses the local name and the namespace of the existing attribute, when there is one (for example the
        // xlink:href attribute of an SVG script element)
        var index = FindAttributeByQualifiedName(qualifiedName);
        var verifiedValue = index < 0
            ? TrustedTypesAlgorithms.GetCompliantAttributeValue(qualifiedName, attributeNs: null, this, value)
            : TrustedTypesAlgorithms.GetCompliantAttributeValue(_attributes![index].LocalName, _attributes[index].Namespace, this, value);

        // The default policy can run script that changes the attributes
        index = FindAttributeByQualifiedName(qualifiedName);
        if (index < 0)
        {
            AppendAttribute(qualifiedName, @namespace: null, prefix: null, verifiedValue);
            return;
        }

        ChangeAttributeAt(index, verifiedValue);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-element-setattributens</summary>
    /// <exception cref="TypeErrorException">Trusted Types are enforced for the attribute and the default policy did not convert the value.</exception>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-setattributens"/>
    [IdlMember("setAttributeNS", "https://dom.spec.whatwg.org/#dom-element-setattributens")]
    public void SetAttributeNS(string? @namespace, string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        SetAttributeNSCore(@namespace, qualifiedName, value);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-element-setattributens</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-setattributens"/>
    [IdlMember("setAttributeNS", "https://dom.spec.whatwg.org/#dom-element-setattributens")]
    public void SetAttributeNS(string? @namespace, string qualifiedName, TrustedType value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        SetAttributeNSCore(@namespace, qualifiedName, value);
    }

    /// <param name="value">A <see cref="string"/> or a <see cref="TrustedType"/>.</param>
    private void SetAttributeNSCore(string? @namespace, string qualifiedName, object value)
    {
        var (ns, prefix, localName) = XmlNames.ValidateAndExtract(@namespace, qualifiedName, isElement: false);
        var verifiedValue = TrustedTypesAlgorithms.GetCompliantAttributeValue(localName, ns, this, value);
        SetAttributeValue(localName, verifiedValue, prefix, ns);
    }

    /// <summary>Removes the attribute with the given qualified name, if any.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-removeattribute"/>
    [IdlMember("removeAttribute", "https://dom.spec.whatwg.org/#dom-element-removeattribute")]
    public void RemoveAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var index = FindAttributeByQualifiedName(qualifiedName);
        if (index >= 0)
        {
            RemoveAttributeAt(index, createNode: false);
        }
    }

    /// <summary>Removes the attribute with the given namespace and local name, if any.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-removeattributens"/>
    [IdlMember("removeAttributeNS", "https://dom.spec.whatwg.org/#dom-element-removeattributens")]
    public void RemoveAttributeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        var index = FindAttribute(@namespace, localName);
        if (index >= 0)
        {
            RemoveAttributeAt(index, createNode: false);
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-element-toggleattribute</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-toggleattribute"/>
    [IdlMember("toggleAttribute", "https://dom.spec.whatwg.org/#dom-element-toggleattribute")]
    public bool ToggleAttribute(string qualifiedName, bool? force = null)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        if (!XmlNames.IsValidAttributeLocalName(qualifiedName))
            throw DomException.InvalidCharacter($"'{qualifiedName}' is not a valid attribute name");

        if (IsHtmlNamespace && NodeDocument.IsHtmlDocument)
        {
            qualifiedName = InfraAscii.ToAsciiLowercase(qualifiedName);
        }

        var index = FindAttributeByQualifiedName(qualifiedName);
        if (index < 0)
        {
            if (force is null or true)
            {
                AppendAttribute(qualifiedName, @namespace: null, prefix: null, "");
                return true;
            }

            return false;
        }

        if (force is null or false)
        {
            RemoveAttributeAt(index, createNode: false);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns a value indicating whether the element has an attribute with the given qualified name.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-hasattribute"/>
    [IdlMember("hasAttribute", "https://dom.spec.whatwg.org/#dom-element-hasattribute")]
    public bool HasAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return FindAttributeByQualifiedName(qualifiedName) >= 0;
    }

    /// <summary>
    /// Returns a value indicating whether the element has an attribute with the given namespace and local name.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-hasattributens"/>
    [IdlMember("hasAttributeNS", "https://dom.spec.whatwg.org/#dom-element-hasattributens")]
    public bool HasAttributeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return FindAttribute(@namespace, localName) >= 0;
    }

    /// <summary>Returns the attribute node with the given qualified name, or null when there is none.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-getattributenode"/>
    [IdlMember("getAttributeNode", "https://dom.spec.whatwg.org/#dom-element-getattributenode")]
    public Attr? GetAttributeNode(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var index = FindAttributeByQualifiedName(qualifiedName);
        return index < 0 ? null : GetAttributeNodeAt(index);
    }

    /// <summary>
    /// Returns the attribute node with the given namespace and local name, or null when there is none.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-getattributenodens"/>
    [IdlMember("getAttributeNodeNS", "https://dom.spec.whatwg.org/#dom-element-getattributenodens")]
    public Attr? GetAttributeNodeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        var index = FindAttribute(@namespace, localName);
        return index < 0 ? null : GetAttributeNodeAt(index);
    }

    /// <summary>Adds the attribute node to the element and returns the attribute node it replaced, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-setattributenode"/>
    [IdlMember("setAttributeNode", "https://dom.spec.whatwg.org/#dom-element-setattributenode")]
    public Attr? SetAttributeNode(Attr attr) => SetAttributeNodeCore(attr);

    /// <summary>Adds the attribute node to the element and returns the attribute node it replaced, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-setattributenodens"/>
    [IdlMember("setAttributeNodeNS", "https://dom.spec.whatwg.org/#dom-element-setattributenodens")]
    public Attr? SetAttributeNodeNS(Attr attr) => SetAttributeNodeCore(attr);

    /// <summary>https://dom.spec.whatwg.org/#concept-element-attributes-set</summary>
    internal Attr? SetAttributeNodeCore(Attr attr)
    {
        ArgumentNullException.ThrowIfNull(attr);
        var verifiedValue = TrustedTypesAlgorithms.GetCompliantAttributeValue(attr.LocalName, attr.NamespaceUri, this, attr.Value);
        if (attr.OwnerElement is not null && !ReferenceEquals(attr.OwnerElement, this))
            throw DomException.InUseAttribute("The attribute is in use by another element");

        var index = FindAttribute(attr.NamespaceUri, attr.LocalName);
        if (index >= 0 && ReferenceEquals(_attributes![index].Node, attr))
            return attr;

        attr.DetachedValue = verifiedValue;

        // Adopt the attribute into the element's node document
        NodeDocument.Adopt(attr);

        if (index >= 0)
        {
            // https://dom.spec.whatwg.org/#concept-element-attributes-replace
            var oldAttr = GetAttributeNodeAt(index);
            ref var slot = ref _attributes![index];
            var oldValue = GetSlotValue(ref slot);
            slot.StoredValue = attr.DetachedValue;
            slot.Extra = attr;
            attr.OwnerElement = this;
            oldAttr.DetachedValue = oldValue;
            oldAttr.OwnerElement = null;
            HandleAttributeChanges(slot.LocalName, slot.Namespace, oldValue, attr.DetachedValue);
            return oldAttr;
        }

        AppendAttribute(attr.LocalName, attr.NamespaceUri, attr.Prefix, attr.DetachedValue, attr);
        return null;
    }

    /// <summary>Removes the attribute node from the element and returns it.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-removeattributenode"/>
    [IdlMember("removeAttributeNode", "https://dom.spec.whatwg.org/#dom-element-removeattributenode")]
    public Attr RemoveAttributeNode(Attr attr)
    {
        ArgumentNullException.ThrowIfNull(attr);
        var index = IndexOfAttributeNode(attr);
        if (index < 0)
            throw DomException.NotFound("The attribute is not an attribute of this element");

        return RemoveAttributeAt(index, createNode: true)!;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Shadow DOM
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The shadow root, including closed ones (https://dom.spec.whatwg.org/#concept-element-shadow-root).</summary>
    internal ShadowRoot? AttachedShadowRoot => ShadowRootStorage;

    /// <summary>Gets the open shadow root of the element, or null when it has none or it is closed.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-shadowroot"/>
    [IdlMember("shadowRoot", "https://dom.spec.whatwg.org/#dom-element-shadowroot")]
    public ShadowRoot? ShadowRoot => ShadowRootStorage is { Mode: ShadowRootMode.Open } ? ShadowRootStorage : null;

    /// <summary>https://dom.spec.whatwg.org/#dom-element-attachshadow</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-element-attachshadow"/>
    [IdlMember("attachShadow", "https://dom.spec.whatwg.org/#dom-element-attachshadow")]
    public ShadowRoot AttachShadow(ShadowRootInit init)
    {
        ArgumentNullException.ThrowIfNull(init);
        var registry = init.HasCustomElementRegistry ? init.CustomElementRegistry : NodeDocument.CustomElementRegistryStorage;
        if (registry is { IsScoped: false } && !ReferenceEquals(registry, NodeDocument.CustomElementRegistryStorage))
            throw DomException.NotSupported("The registry is the global registry of another document");

        return AttachShadowRoot(init.Mode, init.Clonable, init.Serializable, init.DelegatesFocus, init.SlotAssignment, registry);
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-attach-a-shadow-root</summary>
    internal ShadowRoot AttachShadowRoot(ShadowRootMode mode, bool clonable, bool serializable, bool delegatesFocus, SlotAssignmentMode slotAssignment, CustomElementRegistry? registry)
    {
        if (!IsHtmlNamespace)
            throw DomException.NotSupported("Only HTML elements can host a shadow root");

        if (!CustomElements.IsValidShadowHostName(LocalName))
            throw DomException.NotSupported($"'{LocalName}' elements cannot host a shadow root");

        if ((IsValue is not null || CustomElements.IsValidCustomElementName(LocalName)) &&
            Dom.CustomElementRegistry.LookUpDefinition(CustomElementRegistry, NamespaceUri, LocalName, IsValue) is { DisableShadow: true })
        {
            throw DomException.NotSupported("The custom element definition disables the shadow root");
        }

        if (ShadowRootStorage is not null)
        {
            if (!ShadowRootStorage.Declarative || ShadowRootStorage.Mode != mode)
                throw DomException.NotSupported("The element already hosts a shadow root");

            while (ShadowRootStorage.FirstChild is { } child)
            {
                ShadowRootStorage.RemoveChildCore(child, suppressObservers: false);
            }

            ShadowRootStorage.Declarative = false;
            return ShadowRootStorage;
        }

        return AttachShadowCore(mode, clonable, serializable, delegatesFocus, slotAssignment, registry);
    }

    internal ShadowRoot AttachShadowCore(ShadowRootMode mode, bool clonable, bool serializable, bool delegatesFocus, SlotAssignmentMode slotAssignment, CustomElementRegistry? registry)
    {
        var shadow = new ShadowRoot(NodeDocument, this, mode)
        {
            DelegatesFocus = delegatesFocus,
            SlotAssignment = slotAssignment,
            Declarative = false,
            Clonable = clonable,
            Serializable = serializable,
            CustomElementRegistryStorage = registry,
        };

        if (CustomElementState is CustomElementState.Precustomized or CustomElementState.Custom)
        {
            shadow.AvailableToElementInternals = true;
        }

        ShadowRootStorage = shadow;
        NodeDocument.HasShadowRoots = true;
        if (IsConnected)
        {
            shadow.SetConnected(true);

            // The children of the element are not in the flat tree anymore
            NodeDocument.IncrementDomVersion();
        }

        return shadow;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Namespaces
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://dom.spec.whatwg.org/#locate-a-namespace (Element case)</summary>
    internal string? LocateNamespaceCore(string? prefix)
    {
        if (prefix == "xml")
            return Namespaces.Xml;

        if (prefix == "xmlns")
            return Namespaces.Xmlns;

        for (Element? element = this; element is not null; element = element.ParentElement)
        {
            if (element.NamespaceUri is not null && element.Prefix == prefix)
                return element.NamespaceUri;

            for (var i = 0; i < element._attributeCount; i++)
            {
                ref var slot = ref element._attributes![i];
                if (slot.Namespace != Namespaces.Xmlns)
                    continue;

                if ((slot.Prefix == "xmlns" && slot.LocalName == prefix) || (prefix is null && slot.Prefix is null && slot.LocalName == "xmlns"))
                    return string.IsNullOrEmpty(slot.StoredValue) ? null : slot.StoredValue;
            }
        }

        return null;
    }

    /// <summary>https://dom.spec.whatwg.org/#locate-a-namespace-prefix</summary>
    internal string? LocateNamespacePrefix(string @namespace)
    {
        for (Element? element = this; element is not null; element = element.ParentElement)
        {
            if (element.NamespaceUri == @namespace && element.Prefix is not null)
                return element.Prefix;

            for (var i = 0; i < element._attributeCount; i++)
            {
                ref var slot = ref element._attributes![i];
                if (slot.Prefix == "xmlns" && slot.StoredValue == @namespace)
                    return slot.LocalName;
            }
        }

        return null;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Cloning and equality
    // ----------------------------------------------------------------------------------------------------------------

    internal override Node CloneSingleNode(Document document) => CloneElement(document, fallbackRegistry: null);

    /// <summary>
    /// Creates a copy of the element in its node document, without its attributes and its children, and without its "is" value
    /// unless <paramref name="keepIsValue"/> is true. Used by the HTML sanitizer, which appends the attributes it keeps with
    /// <see cref="AppendAttribute"/>: removing the other ones one by one would be quadratic in the number of attributes.
    /// </summary>
    internal Element CloneWithoutAttributes(bool keepIsValue)
    {
        var document = NodeDocument;
        var registry = CustomElementRegistry;
        if (Dom.CustomElementRegistry.IsGlobal(registry))
        {
            registry = Dom.CustomElementRegistry.GetEffectiveGlobal(document.CustomElementRegistryStorage);
        }

        return ElementFactory.CreateElement(document, LocalName, NamespaceUri, Prefix, keepIsValue ? IsValue : null, synchronousCustomElements: false, registry);
    }

    /// <summary>https://dom.spec.whatwg.org/#clone-a-single-node (Element case)</summary>
    internal Element CloneElement(Document document, CustomElementRegistry? fallbackRegistry)
    {
        var registry = CustomElementRegistry ?? fallbackRegistry;
        if (Dom.CustomElementRegistry.IsGlobal(registry))
        {
            registry = Dom.CustomElementRegistry.GetEffectiveGlobal(document.CustomElementRegistryStorage);
        }

        if (KeepsCustomElementRegistryNull)
        {
            registry = null;
        }

        var copy = ElementFactory.CreateElement(document, LocalName, NamespaceUri, Prefix, IsValue, synchronousCustomElements: false, registry);
        if (KeepsCustomElementRegistryNull)
        {
            copy.KeepCustomElementRegistryNull();
        }

        // As in the browsers, the style attribute of the copy is not checked by the content security policies: its
        // declarations are applied unless they are blocked on the original element
        var copyStyleAttribute = _attributeCount > 0 && (RareDataOrNull is ElementRareData { BlockedStyleAttribute: not null } || ContentSecurityPolicy.GetInlineCheckDocument(this) is not null) && FindAttribute(null, "style") >= 0;
        if (copyStyleAttribute)
        {
            copy.ElementRareData.SkipStyleAttributeCheck = true;
        }

        for (var i = 0; i < _attributeCount; i++)
        {
            ref var slot = ref _attributes![i];
            copy.AppendAttribute(slot.LocalName, slot.Namespace, slot.Prefix, GetSlotValue(ref slot));
        }

        if (copyStyleAttribute)
        {
            var copyRareData = copy.ElementRareData;
            copyRareData.SkipStyleAttributeCheck = false;
            var style = GetAttributeValue("style");
            if (RareDataOrNull is ElementRareData { BlockedStyleAttribute: { } blocked } && ReferenceEquals(blocked, style))
            {
                copyRareData.BlockedStyleAttribute = copy.GetAttributeValue("style");
            }
        }

        return copy;
    }

    private protected override bool IsEqualNodeCore(Node otherNode)
    {
        if (otherNode is not Element other)
            return false;

        if (NamespaceUri != other.NamespaceUri || Prefix != other.Prefix || LocalName != other.LocalName || _attributeCount != other._attributeCount)
            return false;

        for (var i = 0; i < _attributeCount; i++)
        {
            ref var slot = ref _attributes![i];
            var otherIndex = other.FindAttribute(slot.Namespace, slot.LocalName);
            if (otherIndex < 0 || other.GetAttributeValue(otherIndex) != GetSlotValue(ref slot))
                return false;
        }

        return true;
    }

    internal override void AdoptingSteps(Document oldDocument)
    {
        base.AdoptingSteps(oldDocument);
        for (var i = 0; i < _attributeCount; i++)
        {
            if (_attributes![i].Node is { } attr)
            {
                attr.NodeDocument = NodeDocument;
            }
        }

        // (the document only resumes the animations of its own elements when they are inserted)
        oldDocument.AnimationsOrNull?.ResumeAllSuspendedAnimations();

        // The effects that target the element move to the effect stacks of its new document, so they apply to its style there
        if (oldDocument.AnimationsOrNull?.GetElementAnimations(this) is { } elementAnimations)
        {
            foreach (var effect in elementAnimations.EnumerateEffectLists().SelectMany(effects => effects).ToList())
            {
                effect.UpdateRegistration();
            }
        }
    }
}

/// <summary>How the custom element registry of an element is stored.</summary>
internal enum ElementRegistryKind : byte
{
    /// <summary>The element has no registry.</summary>
    None,

    /// <summary>The registry is the registry of the node document (which never changes once set).</summary>
    Document,

    /// <summary>The registry is stored in the rare data.</summary>
    Explicit,

    /// <summary>The element has no registry, and keeps it null when it is adopted, cloned or imported, until it is initialized.</summary>
    KeptNull,
}

/// <summary>https://dom.spec.whatwg.org/#concept-element-custom-element-state</summary>
internal enum CustomElementState : byte
{
    Uncustomized,
    Undefined,
    Precustomized,
    Custom,
    Failed,
}
