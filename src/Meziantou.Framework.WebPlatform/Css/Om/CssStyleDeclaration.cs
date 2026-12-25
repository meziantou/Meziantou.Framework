using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Om;

/// <summary>A CSS declaration (https://drafts.csswg.org/cssom/#css-declaration).</summary>
internal sealed class CssDeclarationEntry(CssLonghandSnapshot snapshot, bool important)
{
    /// <summary>
    /// The value. It is immutable, so the declarations parsed from the same text share it (see <see cref="ParsedValueCache"/>):
    /// there is one declaration per longhand of the style sheets, so its size matters.
    /// </summary>
    private CssLonghandSnapshot _snapshot = snapshot;

    /// <summary>The base URL, only set for the declarations of the style attributes: there is one declaration per longhand of the style sheets, so its size matters.</summary>
    private DeclarationBaseUrl? _baseUrl;

    public CssDeclarationEntry(CssLonghandValue value, bool important)
        : this(new CssLonghandSnapshot(value), important)
    {
    }

    public CssLonghandValue Value
    {
        get => _snapshot.Value;
        set => _snapshot = new CssLonghandSnapshot(value);
    }

    /// <summary>An immutable copy of the value, shared by the cascaded values of the elements the declaration applies to (a new one is created when the value changes).</summary>
    public CssLonghandSnapshot Snapshot => _snapshot;

    public string Name => Value.Name;

    public bool Important { get; set; } = important;

    /// <summary>
    /// The document base URL when the declaration of a style attribute that may contain a URL was parsed, or null: its url()
    /// are resolved against it, not against the base URL of the document when the style is computed
    /// (https://drafts.csswg.org/css-values-4/#relative-urls).
    /// </summary>
    public string? BaseUrl => _baseUrl?.Url;

    /// <summary>The document whose base URL is <see cref="BaseUrl"/>: an element adopted by another document uses the base URL of its new document.</summary>
    public Document? BaseUrlDocument => _baseUrl?.Document;

    public void SetBaseUrl(Document? document, string? baseUrl) => _baseUrl = document is null && baseUrl is null ? null : new DeclarationBaseUrl(document, baseUrl);

    /// <summary>Returns the base URL of the declaration in a document, or null when it is the document base URL.</summary>
    public string? GetBaseUrl(Document document) => ReferenceEquals(BaseUrlDocument, document) ? BaseUrl : null;

    private sealed record DeclarationBaseUrl(Document? Document, string? Url);

    /// <summary>Returns whether the value of a declaration may contain a URL (a function or a string).</summary>
    public static bool MayContainUrl(string value) => value.AsSpan().IndexOfAny('(', '"', '\'') >= 0;
}

/// <summary>
/// A declaration as written by https://drafts.csswg.org/cssom/#serialize-a-css-declaration-block: <paramref name="Name"/> is
/// the serialized property name (a shorthand when the longhands are serialized together), <paramref name="Value"/> its
/// serialized value, empty for a longhand whose value is only known through the shorthand that set it: <paramref name="PendingShorthandName"/>
/// and <paramref name="PendingShorthandValue"/> are then the name and the serialized value of that shorthand (a
/// pending-substitution value, https://drafts.csswg.org/css-variables/#variables-in-shorthands, or a system font).
/// <paramref name="EntryName"/> is the name of the <see cref="CssDeclarationEntry"/> that the declaration serializes alone (the
/// name of a custom property is not escaped, and the name of a descriptor may be the one of a shorthand property, e.g. the
/// <c>size</c> of <c>@page</c>), or null for the longhands serialized together and for the declarations that are not entries.
/// </summary>
internal readonly record struct CssSerializedDeclaration(string Name, string Value, bool Important, string? PendingShorthandName = null, string? PendingShorthandValue = null, string? EntryName = null);

/// <summary>https://drafts.csswg.org/cssom/#the-cssstyledeclaration-interface</summary>
/// <seealso href="https://drafts.csswg.org/cssom/#cssstyledeclaration"/>
[IdlInterface("CSSStyleDeclaration", "https://drafts.csswg.org/cssom/#cssstyledeclaration")]
public partial class CssStyleDeclaration : IReadOnlyList<string>
{
    private readonly List<CssDeclarationEntry> _declarations;
    private readonly Element? _ownerNode;
    private readonly CssRule? _parentRule;

    /// <summary>The at-rule whose descriptors are declared (e.g. "@font-face"), or null for properties.</summary>
    private readonly string? _atRule;

    /// <summary>The value of the style attribute the declarations were parsed from (the owner node's declarations are updated lazily).</summary>
    private string? _source;

    // Whether the value of the style attribute is the serialization of the declarations, not computed yet (see SerializeOutdatedStyleAttribute)
    private bool _isStyleAttributeOutdated;

    // Whether the declarations of the style attribute, now or since the attribute was parsed, may declare a named timeline
    private bool _mayDeclareTimeline;

    // Whether the updates of the style attribute are deferred (see SetComputedProperties)
    private bool _deferStyleAttributeUpdate;

    /// <summary>Creates the declarations of the style attribute of an element (https://drafts.csswg.org/cssom/#dom-elementcssinlinestyle-style).</summary>
    internal CssStyleDeclaration(Element ownerNode)
    {
        _declarations = [];
        _ownerNode = ownerNode;
    }

    /// <summary>Creates the declarations of a rule (https://drafts.csswg.org/cssom/#dom-cssstylerule-style).</summary>
    internal CssStyleDeclaration(CssRule? parentRule, List<CssDeclarationEntry>? declarations = null, string? atRule = null)
    {
        _parentRule = parentRule;
        _atRule = atRule;

        // The rule parser fills the declarations after the rule is created
        _declarations = declarations ?? [];
    }

    /// <summary>https://drafts.csswg.org/cssom/#cssstyledeclaration-readonly-flag</summary>
    internal bool IsReadOnly { get; init; }

    /// <summary>The declarations of a computed style (https://drafts.csswg.org/cssom/#cssstyledeclaration-computed-flag), or null.</summary>
    internal Cascade.ComputedStyleDeclarations? Computed { get; init; }

    /// <summary>The owner node (https://drafts.csswg.org/cssom/#cssstyledeclaration-owner-node).</summary>
    internal Element? OwnerNode => _ownerNode;

    /// <summary>The declarations (https://drafts.csswg.org/cssom/#cssstyledeclaration-declarations).</summary>
    internal List<CssDeclarationEntry> Declarations
    {
        get
        {
            if (_ownerNode is not null && !_isStyleAttributeOutdated)
            {
                var value = _ownerNode.GetAttributeValue("style");
                if (!ReferenceEquals(value, _source))
                {
                    // The attribute changed and the updating flag is unset: the declarations are reparsed, unless the value is
                    // blocked by a content security policy (https://html.spec.whatwg.org/multipage/dom.html#the-style-attribute)
                    _declarations.Clear();
                    Version++;
                    _mayDeclareTimeline = value is not null && MayDeclareTimeline(value);
                    if (value is not null && !ReferenceEquals(value, (_ownerNode.RareDataOrNull as Dom.ElementRareData)?.BlockedStyleAttribute))
                    {
                        ParseDeclarationBlock(value, _declarations, atRule: null, IsQuirksMode);
                        SetBaseUrls(_declarations);
                    }

                    _source = value;
                }
            }

            return _declarations;
        }
    }

    /// <summary>Changes when the declarations change through the CSSOM or with the style attribute (see <see cref="Declarations"/>).</summary>
    internal int Version { get; private set; }

    /// <summary>
    /// Gets or sets the serialization of the declaration block. Setting the value replaces all the declarations.
    /// </summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-csstext"/>
    [IdlMember("cssText", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-csstext")]
    public string CssText
    {
        // The serialization of a computed style is the empty string
        get => Computed is not null ? "" : SerializeDeclarationBlock(Declarations);
        set
        {
            ThrowIfReadOnly();
            var declarations = Declarations;
            declarations.Clear();
            Version++;
            ParseDeclarationBlock(value ?? "", declarations, _atRule, IsQuirksMode);
            SetBaseUrls(declarations);
            UpdateStyleAttribute(allDeclarationsChanged: true);
        }
    }

    /// <summary>Gets the number of declarations in the block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-length"/>
    [IdlMember("length", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-length")]
    public uint Length => (uint)Count;

    /// <summary>Gets the number of declarations in the block.</summary>
    [NotInIdl]
    public int Count => Computed?.Count ?? Declarations.Count;

    /// <summary>
    /// Returns the name of the property at the given index, or an empty string when the index is out of range.
    /// </summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-item"/>
    [IdlMember("item", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-item")]
    public string Item(uint index)
    {
        if (Computed is { } computed)
            return index < (uint)computed.Count ? computed.GetName((int)index) : "";

        var declarations = Declarations;
        return index < (uint)declarations.Count ? declarations[(int)index].Name : "";
    }

    /// <summary>
    /// Gets the name of the property at the given index, or an empty string when the index is out of range.
    /// </summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-item"/>
    [IdlMember("getter", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-item")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public string this[uint index] => Item(index);

    /// <summary>Gets the name of the property at the given index.</summary>
    [NotInIdl]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public string this[int index] => Computed is { } computed ? computed.GetName(index) : Declarations[index].Name;

    /// <summary>Gets the rule that contains the declaration block, or null when the block is not in a rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-parentrule"/>
    [IdlMember("parentRule", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-parentrule")]
    public CssRule? ParentRule => _parentRule;

    private static string NormalizePropertyName(string property) => CssPropertyRegistry.NormalizeName(property);

    private CssDeclarationEntry? Find(string name) => FindByName(Declarations, name);

    /// <summary>
    /// Returns a function that finds the declaration of a property, for <paramref name="lookupCount"/> lookups (the longhands
    /// of a shorthand): a large block is indexed when there are many lookups (e.g. the ~600 longhands of all), so that
    /// looking up all the longhands is not quadratic.
    /// </summary>
    private static Func<string, CssDeclarationEntry?> CreateFinder(List<CssDeclarationEntry> declarations, int lookupCount)
    {
        if (lookupCount <= 16 || declarations.Count <= 16)
            return name => FindByName(declarations, name);

        var byName = new Dictionary<string, CssDeclarationEntry>(declarations.Count, StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            byName.TryAdd(declaration.Name, declaration);
        }

        return name => byName.GetValueOrDefault(name);
    }

    /// <summary>Returns the value of the given property, or an empty string when the property is not set.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-getpropertyvalue"/>
    [IdlMember("getPropertyValue", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-getpropertyvalue")]
    public string GetPropertyValue(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        property = NormalizePropertyName(property);
        if (Computed is { } computed)
            return computed.GetPropertyValue(property);
        if (GetShorthand(property) is { } shorthand)
        {
            var longhands = CssPropertyRegistry.GetLonghandsRecursive(shorthand);
            var find = CreateFinder(Declarations, longhands.Count);
            bool? important = null;
            foreach (var longhand in longhands)
            {
                var declaration = find(longhand);
                if (declaration is null)
                    return "";

                if (important is not null && important != declaration.Important)
                    return "";

                important = declaration.Important;
            }

            return CssShorthands.Serialize(shorthand, name => find(name)?.Value);
        }

        return Find(ResolveAlias(property))?.Value.Value ?? "";
    }

    /// <summary>
    /// Returns the value of a longhand as specified, when its text differs from the serialized value returned by
    /// <see cref="GetPropertyValue"/> (see <see cref="CssLonghandValue.TypedValue"/>), or null.
    /// </summary>
    /// <param name="isRepresentation">Whether the value is the internal representation of values set through the Typed OM (see <see cref="CssLonghandValue.TypedValueIsRepresentation"/>).</param>
    internal string? GetTypedValue(string property, out bool isRepresentation)
    {
        isRepresentation = false;
        property = NormalizePropertyName(property);
        if (Computed is not null || GetShorthand(property) is not null)
            return null;

        if (Find(ResolveAlias(property)) is not { Value: { TypedValue: { } typedValue } value })
            return null;

        isRepresentation = value.TypedValueIsRepresentation;
        return typedValue;
    }

    /// <summary>The legacy aliases (e.g. -webkit-transform) are stored under the name of the property they alias.</summary>
    private string ResolveAlias(string property)
    {
        if (CssPropertyRegistry.IsCustomProperty(property))
            return property;

        if (_atRule is not null && CssPropertyRegistry.GetDescriptor(_atRule, property) is { } descriptor)
            return descriptor.Name;

        return CssPropertyRegistry.Get(property)?.Name ?? property;
    }

    /// <summary>
    /// Returns the priority of the given property (<c>important</c>), or an empty string when it has no priority.
    /// </summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-getpropertypriority"/>
    [IdlMember("getPropertyPriority", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-getpropertypriority")]
    public string GetPropertyPriority(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        property = NormalizePropertyName(property);
        if (Computed is not null)
            return "";
        if (GetShorthand(property) is { } shorthand)
        {
            var longhands = CssPropertyRegistry.GetLonghandsRecursive(shorthand);
            var find = CreateFinder(Declarations, longhands.Count);
            foreach (var longhand in longhands)
            {
                if (find(longhand) is not { Important: true })
                    return "";
            }

            return "important";
        }

        return Find(ResolveAlias(property)) is { Important: true } ? "important" : "";
    }

    /// <summary>Sets the value and the priority of the given property. An empty value removes the property.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-setproperty"/>
    [IdlMember("setProperty", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-setproperty")]
    public void SetProperty(string property, string? value, string? priority = "")
    {
        ArgumentNullException.ThrowIfNull(property);
        ThrowIfReadOnly();
        value ??= "";
        priority ??= "";
        if (!CssPropertyRegistry.IsCustomProperty(property))
        {
            property = InfraAscii.ToAsciiLowercase(property);
        }
        else if (!IsValidCustomPropertyName(property))
        {
            // The name of a custom property is a <dashed-ident> (https://drafts.csswg.org/css-variables/#custom-property),
            // e.g. it cannot contain whitespace
            return;
        }

        if (!IsSupported(_atRule, property))
            return;

        if (value.Length == 0)
        {
            RemoveProperty(property);
            return;
        }

        if (priority.Length != 0 && (!InfraAscii.EqualsIgnoreAsciiCase(priority, "important") || _atRule is FunctionContext or PositionTryContext))
            return;

        var values = ParsePropertyValue(_atRule, property, value, IsQuirksMode);
        if (values is null)
            return;

        var important = priority.Length != 0;
        var updated = false;
        var index = CreateIndex(Declarations, values.Count);
        foreach (var longhand in values)
        {
            updated |= SetDeclaration(longhand, important, index);
        }

        if (updated)
        {
            UpdateStyleAttribute();
        }
    }

    /// <summary>
    /// Sets the declarations, then updates the style attribute once, when a declaration changed
    /// (https://drafts.csswg.org/web-animations-1/#dom-animation-commitstyles: the declarations are set in the declaration
    /// block, then the style attribute is updated; a redundant commit does not mutate the attribute).
    /// </summary>
    internal void SetComputedProperties(IReadOnlyList<(string Property, string Value)> values)
    {
        var before = SerializeDeclarationBlock(Declarations);
        _deferStyleAttributeUpdate = true;
        try
        {
            foreach (var (property, value) in values)
            {
                SetComputedProperty(property, value);
            }
        }
        finally
        {
            _deferStyleAttributeUpdate = false;
        }

        if (!string.Equals(before, SerializeDeclarationBlock(Declarations), StringComparison.Ordinal))
        {
            UpdateStyleAttribute();
        }
    }

    /// <summary>
    /// Sets a property to a computed value (https://drafts.csswg.org/web-animations-1/#dom-animation-commitstyles). The
    /// declared value keeps the case of the computed value where the serialization of a specified value differs only by the
    /// case (the names of the transform functions, e.g. <c>scaleX(1.5)</c>, serialized <c>scalex(1.5)</c> when specified), as in
    /// the browsers, whose declared value is the computed value itself.
    /// </summary>
    internal void SetComputedProperty(string property, string value)
    {
        SetProperty(property, value);
        if (CssPropertyRegistry.IsCustomProperty(property) || Find(ResolveAlias(InfraAscii.ToAsciiLowercase(property))) is not { } declaration)
            return;

        var declared = declaration.Value;
        if (declared.ShorthandName is null && !string.Equals(declared.Value, value, StringComparison.Ordinal) && string.Equals(declared.Value, value, StringComparison.OrdinalIgnoreCase))
        {
            declaration.Value = declared with { Value = value, TypedValue = null };
            Version++;
            UpdateStyleAttribute();
        }
    }

    /// <summary>Returns whether the name of a custom property only contains identifier code points (the non-ASCII code points are not checked).</summary>
    private static bool IsValidCustomPropertyName(string name)
    {
        foreach (var c in name)
        {
            if (c < 0x80 && !CssTokenizer.IsIdentCodePoint(c))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Parses the value of a property set by <see cref="SetProperty"/> (https://drafts.csswg.org/cssom/#parse-a-css-value). As in
    /// a style sheet, the original text spans from the first token to the last one: the whitespace and the comments around them
    /// are not part of it (https://drafts.csswg.org/css-syntax-3/#consume-declaration). A custom property whose value is only
    /// whitespace (e.g. " ", the serialization of an empty custom property) is empty, serialized as a space as in a style sheet
    /// (https://drafts.csswg.org/css-variables-1/#serializing-custom-props, https://github.com/w3c/csswg-drafts/issues/9847).
    /// </summary>
    internal static List<CssLonghandValue>? ParsePropertyValue(string? atRule, string property, string value, bool quirks = false)
    {
        var values = CssParser.ParseListOfComponentValues(value, out var preprocessed);
        var first = values.FindIndex(v => v is not CssPreservedToken { Type: CssTokenType.Whitespace });
        var last = values.FindLastIndex(v => v is not CssPreservedToken { Type: CssTokenType.Whitespace });
        var originalText = first >= 0 ? preprocessed[values[first].Start..Math.Min(values[last].End, preprocessed.Length)] : CssPropertyRegistry.IsCustomProperty(property) ? " " : "";

        // A value without leading or trailing whitespace has the same component values as the declaration of the same text
        // (whose leading and trailing whitespace is removed, see AppendDeclaration), unless it ends at the end of the input
        // with a value that the end of a declaration would not end (an unclosed function, block, string or url, or an escaped
        // EOF): its parsed value is shared with the declarations
        List<CssLonghandValue>? longhands;
        if (first == 0 && last == values.Count - 1 && ParsedValueCache.CanCache(property, originalText) && IsClosedAtEndOfFile(values[last], originalText, preprocessed))
        {
            var cache = ParsedValueCache.Declarations;
            if (!cache.TryGetValue(atRule, property, originalText, out longhands))
            {
                longhands = ParseValue(atRule, property, values, originalText, preprocessed);
                cache.Add(atRule, property, originalText, longhands);
            }
        }
        else
        {
            longhands = ParseValue(atRule, property, values, originalText, preprocessed);
        }

        return longhands ?? (quirks ? ParseQuirkyValue(atRule, NormalizePropertyName(property), values) : null);
    }

    /// <summary>
    /// Returns whether the last component value of a value is closed, so that the value has the same component values as the
    /// same text followed by ";": it does not end at the end of the input, or <see cref="FixupEndOfFile"/> does not change it.
    /// </summary>
    private static bool IsClosedAtEndOfFile(CssComponentValue last, string text, string source)
        => last.End < source.Length || IsUnchangedAtEndOfFile(last, text) || (!last.Unterminated && string.Equals(FixupEndOfFile(text, last, source, closeBlocks: false), text, StringComparison.Ordinal));

    /// <summary>
    /// Parses a value that is invalid in standards mode as a value of a document in quirks mode, where the quirky lengths
    /// (https://quirks.spec.whatwg.org/#the-unitless-length-quirk) and the quirky colors
    /// (https://quirks.spec.whatwg.org/#the-hashless-hex-color-quirk) are valid in some properties. Returns null when the value
    /// is still invalid.
    /// </summary>
    private static List<CssLonghandValue>? ParseQuirkyValue(string? atRule, string name, List<CssComponentValue> values)
        => atRule is null && CssQuirks.RewriteQuirkyValues(name, values) is { } rewritten ? ParseValue(atRule, name, rewritten, originalText: null) : null;

    /// <summary>
    /// Whether the declarations are parsed in quirks mode: the declarations of the style attribute of an element of a
    /// document in quirks mode, or of a rule of a style sheet parsed in quirks mode.
    /// </summary>
    private bool IsQuirksMode => _ownerNode is not null ? _ownerNode.NodeDocument.Mode == DocumentMode.Quirks : _parentRule?.ParentStyleSheet?.IsQuirksMode == true;

    /// <summary>The context of the declarations of a keyframe (the animation properties do not apply).</summary>
    internal const string KeyframeContext = "@keyframe";

    /// <summary>
    /// The context of the declarations of a @function rule (https://drafts.csswg.org/css-mixins-1/#function-body): the
    /// custom properties (the local variables) and the result descriptor; !important declarations are invalid.
    /// </summary>
    internal const string FunctionContext = "@function";

    /// <summary>
    /// The context of the declarations of a @position-try rule (https://drafts.csswg.org/css-anchor-position-1/#fallback-rule): the
    /// accepted @position-try properties; !important declarations are invalid.
    /// </summary>
    internal const string PositionTryContext = "@position-try";

    /// <summary>
    /// Returns whether a property is an accepted @position-try property (https://drafts.csswg.org/css-anchor-position-1/#accepted-position-try-properties):
    /// the inset, margin, sizing and self-alignment properties, position-anchor and position-area.
    /// </summary>
    internal static bool IsAcceptedPositionTryProperty(string property)
    {
        var name = CssPropertyRegistry.Get(CssPropertyRegistry.NormalizeName(property))?.Name ?? property;
        return name is "top" or "right" or "bottom" or "left" or "position-anchor" or "position-area" or "align-self" or "justify-self" or "place-self"
            or "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height"
            or "block-size" or "inline-size" or "min-block-size" or "min-inline-size" or "max-block-size" or "max-inline-size"
            || name.StartsWith("inset", StringComparison.Ordinal) || name.StartsWith("margin", StringComparison.Ordinal);
    }

    /// <summary>Returns whether the property applies in a keyframe (https://drafts.csswg.org/css-animations/#keyframes).</summary>
    internal static bool IsAllowedInKeyframe(string property)
    {
        var name = CssPropertyRegistry.NormalizeName(property);
        name = CssPropertyRegistry.Get(name)?.Name ?? name;
        return !name.StartsWith("animation", StringComparison.Ordinal) || name is "animation-timing-function" or "animation-composition";
    }

    /// <summary>
    /// Returns whether the property applies to the page context (https://drafts.csswg.org/css-page-3/#page-properties): the
    /// margins, borders, paddings, backgrounds, outlines and size of the page box, the counters, the properties inherited by the
    /// page-margin boxes. The other CSS 2.1 properties are invalid in @page; the declarations of the other properties are kept
    /// (as in Blink, the CSSOM shows them) but ignored by the cascade of the page context (see <see cref="Cascade.StyleEngine.GetPageStyle"/>).
    /// </summary>
    internal static bool AppliesToPageContext(string property)
    {
        var name = CssPropertyRegistry.Get(property)?.Name ?? property;
        return CssPropertyRegistry.IsCustomProperty(name) || name.StartsWith("margin", StringComparison.Ordinal) || name.StartsWith("padding", StringComparison.Ordinal)
            || name.StartsWith("border", StringComparison.Ordinal) || name.StartsWith("background", StringComparison.Ordinal) || name.StartsWith("font", StringComparison.Ordinal)
            || name.StartsWith("counter-", StringComparison.Ordinal) || name.StartsWith("outline", StringComparison.Ordinal) || name.StartsWith("text-", StringComparison.Ordinal)
            || name.StartsWith("white-space", StringComparison.Ordinal)
            || name is "color" or "line-height" or "direction" or "writing-mode" or "unicode-bidi" or "visibility" or "quotes" or "letter-spacing" or "word-spacing"
                or "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height" or "inline-size" or "block-size" or "min-inline-size"
                or "min-block-size" or "max-inline-size" or "max-block-size" or "box-sizing" or "box-shadow" or "size" or "page-orientation";
    }

    /// <summary>
    /// Returns whether the property applies to the page-margin boxes (https://drafts.csswg.org/css-page-3/#margin-properties):
    /// the properties of the page context, and the properties of the generated content and of the text.
    /// </summary>
    internal static bool AppliesToMarginBox(string property)
    {
        var name = CssPropertyRegistry.Get(property)?.Name ?? property;
        return AppliesToPageContext(name) || name.StartsWith("overflow", StringComparison.Ordinal)
            || name is "content" or "vertical-align" or "alignment-baseline" or "baseline-shift" or "z-index";
    }

    /// <summary>
    /// Returns whether the property is defined by CSS 2.1 (https://www.w3.org/TR/CSS21/propidx.html), aural properties excluded
    /// as they are not supported.
    /// </summary>
    private static bool IsCss21Property(string property)
    {
        var name = CssPropertyRegistry.Get(property)?.Name ?? property;
        return name is "background" or "background-attachment" or "background-color" or "background-image" or "background-position" or "background-repeat"
            or "border" or "border-collapse" or "border-color" or "border-spacing" or "border-style" or "border-width"
            or "border-top" or "border-right" or "border-bottom" or "border-left"
            or "border-top-color" or "border-right-color" or "border-bottom-color" or "border-left-color"
            or "border-top-style" or "border-right-style" or "border-bottom-style" or "border-left-style"
            or "border-top-width" or "border-right-width" or "border-bottom-width" or "border-left-width"
            or "top" or "right" or "bottom" or "left" or "caption-side" or "clear" or "clip" or "color" or "content" or "counter-increment" or "counter-reset"
            or "cursor" or "direction" or "display" or "empty-cells" or "float" or "font" or "font-family" or "font-size" or "font-style" or "font-variant" or "font-weight"
            or "height" or "letter-spacing" or "line-height" or "list-style" or "list-style-image" or "list-style-position" or "list-style-type"
            or "margin" or "margin-top" or "margin-right" or "margin-bottom" or "margin-left" or "max-height" or "max-width" or "min-height" or "min-width"
            or "orphans" or "outline" or "outline-color" or "outline-style" or "outline-width" or "overflow"
            or "padding" or "padding-top" or "padding-right" or "padding-bottom" or "padding-left" or "page-break-after" or "page-break-before" or "page-break-inside"
            or "position" or "quotes" or "table-layout" or "text-align" or "text-decoration" or "text-indent" or "text-transform"
            or "unicode-bidi" or "vertical-align" or "visibility" or "white-space" or "widows" or "width" or "word-spacing" or "z-index";
    }

    /// <summary>
    /// Returns whether the context accepts the property (e.g. the margin properties in @page). The @page rule can only contain
    /// page properties (https://drafts.csswg.org/css-page-3/#at-page-rule): the CSS 2.1 properties that do not apply to the page
    /// context are invalid there (https://drafts.csswg.org/css-page-3/#page-properties, WPT css/css-cascade/declaration-context.html).
    /// The behavior of the other properties is undefined: they are accepted, as in Blink (WPT css/css-page/cssom/margin-001.html),
    /// and ignored by the cascade of the page context. The margin rules accept all the properties, as in Blink (WPT
    /// css/css-page/cssom/margin-002.html sets widows).
    /// </summary>
    private static bool AcceptsProperty(string? atRule, string name) => atRule switch
    {
        null => true,
        "@page" => !IsCss21Property(name) || AppliesToPageContext(name),
        KeyframeContext => IsAllowedInKeyframe(name),
        FunctionContext => CssPropertyRegistry.IsCustomProperty(name),
        PositionTryContext => IsAcceptedPositionTryProperty(name),
        _ => atRule.Length > 1 && CssRuleParser.IsMarginRuleName(atRule[1..]),
    };

    /// <summary>Returns whether the property or descriptor is supported in the declarations.</summary>
    private static bool IsSupported(string? atRule, string name)
    {
        if (atRule is not null && CssPropertyRegistry.GetDescriptor(atRule, name) is not null)
            return true;

        return AcceptsProperty(atRule, name) && (CssPropertyRegistry.IsCustomProperty(name) || CssPropertyRegistry.Get(name) is not null);
    }

    /// <summary>Returns the shorthand property, unless the name is a descriptor of the at-rule (e.g. size in @page).</summary>
    private CssPropertyDefinition? GetShorthand(string property)
    {
        if (CssPropertyRegistry.IsCustomProperty(property) || (_atRule is not null && CssPropertyRegistry.GetDescriptor(_atRule, property) is not null))
            return null;

        return CssPropertyRegistry.Get(property) is { IsShorthand: true } shorthand ? shorthand : null;
    }

    /// <summary>Parses the value of a property or of a descriptor of the at-rule; returns null when it is invalid.</summary>
    internal static List<CssLonghandValue>? ParseValue(string? atRule, string name, List<CssComponentValue> values, string? originalText, string? source = null)
    {
        // The result descriptor of @function is parsed like a custom property (https://drafts.csswg.org/css-mixins-1/#the-result-descriptor)
        if (atRule == FunctionContext && name == "result")
            return CssShorthands.ParseCustomPropertyValue(name, values, originalText);

        // The tree counting functions and random() need an element (https://drafts.csswg.org/css-values-5/#tree-counting,
        // https://drafts.csswg.org/css-values-5/#random): they are invalid in the descriptors and in the page context
        if (atRule is not null and not (KeyframeContext or FunctionContext or PositionTryContext) && ContainsElementDependentFunction(values))
            return null;

        if (atRule is not null && CssPropertyRegistry.GetDescriptor(atRule, name) is { } descriptor)
        {
            var significant = ValueMatcher.RemoveWhitespace(values);
            if (significant.Count == 0)
                return null;

            // <urange># (https://drafts.csswg.org/css-syntax-3/#urange-syntax)
            if (descriptor.Grammar.StartsWith("<unicode-range-token>", StringComparison.Ordinal) || descriptor.Name == "unicode-range")
                return source is not null && CssUnicodeRanges.Parse(values, source) is { } ranges ? [new CssLonghandValue(descriptor.Name, ranges)] : null;

            if (descriptor.Grammar == "<font-src-list>")
                return ParseFontSourceList(values) is { } sources ? [new CssLonghandValue(descriptor.Name, sources)] : null;

            // https://drafts.csswg.org/css-values-5/#tree-counting: sibling-index() and sibling-count() are invalid outside an element context
            if (CssPropertyRegistry.GetGrammar(descriptor) is { } grammar && (!ValueMatcher.Matches(grammar, significant) || significant.Exists(value => value is CssFunction function && ValueMatcher.IsTreeCountingFunction(function))))
                return null;

            if (!CssPropertyRules.IsValidDescriptor(descriptor, significant))
                return null;

            var serialized = CssPropertyRules.CanonicalizeDescriptor(descriptor, significant) ?? CssSerializer.SerializeValue(values, property: null);
            if (atRule == "@counter-style")
            {
                serialized = SerializeCounterStyleDescriptor(descriptor.Name, significant, serialized);
            }
            else if (atRule == "@font-face")
            {
                serialized = SerializeFontFaceRange(descriptor.Name, significant, serialized);
            }

            if (serialized is null)
                return null;

            return [new CssLonghandValue(descriptor.Name, CssSerializer.SerializeFontValue(descriptor.Name, serialized) ?? serialized)];
        }

        if (!AcceptsProperty(atRule, name))
            return null;

        return CssShorthands.ParseValue(name, values, originalText);
    }

    /// <summary>
    /// The descriptors of @counter-style whose grammar does not express all the constraints
    /// (https://drafts.csswg.org/css-counter-styles/#counter-style-range): the lower bound of a range is not higher than its
    /// upper bound, and the weights of additive-symbols are in strictly decreasing order. The weight of pad and
    /// additive-symbols is serialized before the symbol (the order of the grammar). Returns null when the value is invalid.
    /// </summary>
    private static string? SerializeCounterStyleDescriptor(string name, List<CssComponentValue> significant, string serialized)
    {
        switch (name)
        {
            case "range":
                foreach (var range in ValueMatcher.SplitAtCommas(significant))
                {
                    if (range is [CssPreservedToken { Type: CssTokenType.Number } lower, CssPreservedToken { Type: CssTokenType.Number } upper] && lower.NumericValue > upper.NumericValue)
                        return null;
                }

                return serialized;

            case "pad" or "additive-symbols":
            {
                var items = new List<string>();
                double? previousWeight = null;
                foreach (var item in ValueMatcher.SplitAtCommas(significant))
                {
                    if (item is not [var first, var second])
                        return serialized;

                    var (weight, symbol) = IsSymbol(first) ? (second, first) : (first, second);
                    if (name == "additive-symbols" && weight is CssPreservedToken { Type: CssTokenType.Number } number)
                    {
                        if (previousWeight <= number.NumericValue)
                            return null;

                        previousWeight = number.NumericValue;
                    }

                    items.Add(CssSerializer.SerializeValue([weight], property: null) + " " + CssSerializer.SerializeValue([symbol], property: null));
                }

                return string.Join(", ", items);
            }

            default:
                return serialized;
        }

        // <symbol> = <string> | <image> | <custom-ident>
        static bool IsSymbol(CssComponentValue value) => value is CssPreservedToken { Type: CssTokenType.String or CssTokenType.Ident or CssTokenType.Url }
            || (value is CssFunction function && !CssCalc.IsMathFunction(function.Name));
    }

    /// <summary>
    /// https://drafts.csswg.org/css-fonts/#font-prop-desc: a range of font-weight or font-width (font-stretch) whose bounds are equal is
    /// serialized as a single value, and an oblique angle of zero (or a range of zero angles) is normal, like the browsers.
    /// </summary>
    private static string? SerializeFontFaceRange(string name, List<CssComponentValue> significant, string serialized)
    {
        switch (name)
        {
            case "font-weight" or "font-width" when significant is [CssPreservedToken lower, CssPreservedToken upper] && lower.Token.ToString() == upper.Token.ToString():
                return CssSerializer.SerializeValue([lower], property: null);

            case "font-style" when significant is [CssPreservedToken { Type: CssTokenType.Ident } oblique, CssPreservedToken { Type: CssTokenType.Dimension } angle, ..] && InfraAscii.EqualsIgnoreAsciiCase(oblique.Value, "oblique"):
                if (significant is [_, _, CssPreservedToken upperAngle] && upperAngle.Token.ToString() != angle.Token.ToString())
                    return serialized;

                return angle.NumericValue == 0 ? "normal" : "oblique " + CssSerializer.SerializeValue([angle], property: null);

            default:
                return serialized;
        }
    }

    private static bool ContainsElementDependentFunction(List<CssComponentValue> values)
    {
        foreach (var value in values)
        {
            switch (value)
            {
                case CssFunction function when InfraAscii.ToAsciiLowercase(function.Name) is "sibling-index" or "sibling-count" or "random" or "random-item" || ContainsElementDependentFunction(function.Value):
                    return true;
                case CssSimpleBlock block when ContainsElementDependentFunction(block.Value):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-fonts/#font-face-src-parsing: the entries of the list that do not match &lt;font-src&gt;
    /// are dropped (also the entries whose format() string is not a supported format), and the descriptor is invalid when no
    /// entry is left. The keywords of format() and tech() are serialized in lowercase, the name of local() as a string.
    /// </summary>
    private static string? ParseFontSourceList(List<CssComponentValue> values)
    {
        if (CssPropertyRegistry.GetTypeGrammar("<font-src>") is not { } grammar)
            return null;

        var sources = new List<string>();
        foreach (var entry in Cascade.CssValueComputer.SplitArguments(values))
        {
            if (entry.Count > 0 && (ValueMatcher.Matches(grammar, entry) || IsLocalWithIdentifiers(entry)) && !HasUnsupportedFormatString(entry))
            {
                sources.Add(string.Join(' ', entry.Select(SerializeFontSourceComponent)));
            }
        }

        return sources.Count == 0 ? null : string.Join(", ", sources);

        // A family name of several identifiers may contain the CSS-wide keywords and default (local(default A)), which the
        // <custom-ident> of the grammar excludes
        static bool IsLocalWithIdentifiers(List<CssComponentValue> entry) => entry is [CssFunction function]
            && InfraAscii.ToAsciiLowercase(function.Name) == "local"
            && ValueMatcher.RemoveWhitespace(function.Value) is { Count: >= 2 } identifiers
            && identifiers.TrueForAll(value => value is CssPreservedToken { Type: CssTokenType.Ident });

        // https://drafts.csswg.org/css-fonts/#font-format-values: a format() string must be one of the format strings (the
        // -variations strings are the legacy forms of tech(variations)); an unsupported format string makes the entry invalid
        static bool HasUnsupportedFormatString(List<CssComponentValue> entry) => entry.Exists(static value => value is CssFunction function
            && InfraAscii.EqualsIgnoreAsciiCase(function.Name, "format")
            && ValueMatcher.RemoveWhitespace(function.Value) is [CssPreservedToken { Type: CssTokenType.String } format]
            && format.Value is not ("collection" or "embedded-opentype" or "opentype" or "svg" or "truetype" or "woff" or "woff2"
                or "opentype-variations" or "truetype-variations" or "woff-variations" or "woff2-variations"));

        static string SerializeFontSourceComponent(CssComponentValue value)
        {
            var name = value is CssFunction function ? InfraAscii.ToAsciiLowercase(function.Name) : null;
            if (name is not ("format" or "tech" or "local"))
                return CssSerializer.SerializeValue([value], property: null);

            // https://drafts.csswg.org/cssom/#serialize-a-local: local() is serialized with a string, as in the browsers (WPT
            // css/css-fonts/font-family-src-quoted.html)
            if (name == "local" && ValueMatcher.RemoveWhitespace(((CssFunction)value).Value) is { Count: > 0 } localName && localName.TrueForAll(static argument => argument is CssPreservedToken { Type: CssTokenType.Ident }))
                return "local(" + CssSerializer.SerializeString(string.Join(' ', localName.Select(static argument => ((CssPreservedToken)argument).Value))) + ")";

            var arguments = Cascade.CssValueComputer.SplitArguments(((CssFunction)value).Value).Select(argument => string.Join(' ', argument.Select(component =>
                name != "local" && component is CssPreservedToken { Type: CssTokenType.Ident } ident ? InfraAscii.ToAsciiLowercase(ident.Value) : CssSerializer.SerializeValue([component], property: null))));
            return name + "(" + string.Join(", ", arguments) + ")";
        }
    }

    /// <summary>
    /// Closes the functions, blocks and strings that a value kept as written at the end of a style sheet leaves open (e.g.
    /// <c>var(--x</c>), so that the text written after the value (e.g. by a formatter) is not part of it.
    /// </summary>
    internal static string CloseUnclosedBlocks(string value)
    {
        if (value.AsSpan().IndexOfAny("([{\"'\\") < 0)
            return value;

        var components = CssParser.ParseListOfComponentValues(value);
        return components.Count > 0 && components[^1].End >= value.Length ? FixupEndOfFile(value, components[^1], value, closeBlocks: true) : value;
    }

    /// <summary>
    /// Returns whether the last component value of a value that ends at the end of the input is closed, and
    /// <see cref="FixupEndOfFile"/> does not change the text of the value, without allocating the text: a closed function
    /// or block, or a token other than a string or a url that does not end with an escaped EOF (e.g. "none" in "display:none").
    /// </summary>
    private static bool IsUnchangedAtEndOfFile(CssComponentValue last, ReadOnlySpan<char> text) => last switch
    {
        { Unterminated: true } => false,
        CssPreservedToken { Type: CssTokenType.String or CssTokenType.BadString or CssTokenType.Url or CssTokenType.BadUrl } => false,
        CssPreservedToken => CountTrailingBackslashes(text) % 2 == 0,
        _ => true,
    };

    /// <summary>
    /// Fixes the original text of a value that ends at the end of the input
    /// (https://drafts.csswg.org/css-syntax-3/#consume-escaped-code-point): an escaped EOF is U+FFFD (it is ignored in
    /// strings), and the unclosed strings and urls are closed. The unclosed functions and blocks are closed in the value of a
    /// custom property, whose value is substituted in other values; the value of another property is kept as written, as in
    /// the browsers (WPT css/css-variables/variable-reference.html: "var(--prop" at the end of a style sheet).
    /// </summary>
    internal static string FixupEndOfFile(string text, CssComponentValue last, string source, bool closeBlocks)
    {
        var closers = new System.Text.StringBuilder();
        var value = last;
        while (value is CssFunction or CssSimpleBlock)
        {
            var (children, closer) = value switch
            {
                CssFunction function => (function.Value, ')'),
                CssSimpleBlock { AssociatedToken: CssTokenType.LeftParenthesis } block => (block.Value, ')'),
                CssSimpleBlock { AssociatedToken: CssTokenType.LeftSquareBracket } block => (block.Value, ']'),
                _ => (((CssSimpleBlock)value).Value, '}'),
            };

            // The function or the block is unclosed when the end of the input ends it (the ")" at the end of the input can
            // close a nested function, e.g. "f(g(a)", or be in a comment, e.g. "f(a /* )")
            if (!value.Unterminated)
                break;

            closers.Insert(0, closer);

            // Only the values that reach the end of the input can be unclosed (e.g. the {} block of "var({--x})" is closed).
            // The text that follows the last value of an unclosed function or block is whitespace and comments: a comment
            // that the end of the input ends is closed, so that the closers are not part of it (e.g. "calc(1px /* a")
            if (children.Count == 0 || children[^1].End < source.Length)
            {
                var tailStart = children.Count > 0 ? children[^1].End : GetContentStart(source, value);

                // The content of a block deeper than the maximum nesting depth is skipped by the parser: its tokens are scanned
                // once, so that its unclosed functions, blocks and strings are closed before the closers of this block
                if (children.Count == 0 && tailStart < source.Length)
                {
                    var tokenizer = new CssTokenizer(source[tailStart..]);
                    var endings = new Stack<char>();
                    CssPreservedToken? lastToken = null;
                    while (tokenizer.ConsumeToken() is { Type: not CssTokenType.EndOfFile } skipped)
                    {
                        lastToken = new CssPreservedToken(skipped) { Start = skipped.Start, End = skipped.End };
                        switch (skipped.Type)
                        {
                            case CssTokenType.LeftCurlyBracket:
                                endings.Push('}');
                                break;
                            case CssTokenType.LeftSquareBracket:
                                endings.Push(']');
                                break;
                            case CssTokenType.LeftParenthesis or CssTokenType.Function:
                                endings.Push(')');
                                break;
                            case CssTokenType.RightCurlyBracket or CssTokenType.RightSquareBracket or CssTokenType.RightParenthesis when endings.TryPeek(out var ending) && ending == skipped.Type switch { CssTokenType.RightCurlyBracket => '}', CssTokenType.RightSquareBracket => ']', _ => ')' }:
                                endings.Pop();
                                break;
                        }
                    }

                    // (the stack enumerates the innermost closer first)
                    closers.Insert(0, string.Concat(endings));
                    source = tokenizer.Input;
                    if (lastToken is not null && lastToken.End >= source.Length)
                    {
                        value = lastToken;
                        break;
                    }

                    tailStart = lastToken?.End ?? 0;
                }

                if (EndsInUnclosedComment(source, tailStart))
                {
                    closers.Insert(0, "*/");
                }

                break;
            }

            value = children[^1];
        }

        if (value is CssPreservedToken { Token: var token } preserved && preserved.End >= source.Length)
        {
            var escapedEof = text.EndsWith('\\', StringComparison.Ordinal) && CountTrailingBackslashes(text) % 2 == 1;
            switch (token.Type)
            {
                case CssTokenType.String or CssTokenType.BadString:
                {
                    var quote = source[preserved.Start];
                    if (escapedEof)
                    {
                        text = text[..^1];
                    }

                    if (!text.EndsWith(quote, StringComparison.Ordinal) || text.Length == 1 || escapedEof || CountTrailingBackslashes(text.AsSpan()[..^1]) % 2 == 1 || preserved.Start == source.Length - 1)
                    {
                        text += quote;
                    }

                    break;
                }

                case CssTokenType.Url:
                    if (escapedEof)
                    {
                        text = text[..^1] + "\uFFFD";
                    }

                    // An escaped ")" does not close the url (e.g. "url(red\)")
                    if (!text.EndsWith(')', StringComparison.Ordinal) || CountTrailingBackslashes(text.AsSpan()[..^1]) % 2 == 1)
                    {
                        text += ")";
                    }

                    break;

                // A bad url (e.g. "url(a\n@") is closed too: the closers written after it would be part of it (fuzz regression).
                // Its content is not used, so an escaped EOF is removed rather than replaced
                case CssTokenType.BadUrl:
                    if (escapedEof)
                    {
                        text = text[..^1];
                    }

                    if (!text.EndsWith(')', StringComparison.Ordinal) || CountTrailingBackslashes(text.AsSpan()[..^1]) % 2 == 1)
                    {
                        text += ")";
                    }

                    break;

                default:
                    if (escapedEof)
                    {
                        text = text[..^1] + "\uFFFD";
                    }

                    break;
            }
        }

        return closeBlocks ? text + closers : text;
    }

    /// <summary>Sets the base URL of the declarations of a style attribute that may contain a URL (see <see cref="CssDeclarationEntry.BaseUrl"/>).</summary>
    private void SetBaseUrls(List<CssDeclarationEntry> declarations)
    {
        if (_ownerNode is null)
            return;

        var document = _ownerNode.NodeDocument;
        string? baseUrl = null;
        foreach (var declaration in declarations)
        {
            if (CssDeclarationEntry.MayContainUrl(declaration.Value.Value))
            {
                declaration.SetBaseUrl(document, baseUrl ??= document.DocumentBaseUrl.Serialize());
            }
        }
    }

    private void SetBaseUrl(CssDeclarationEntry declaration)
    {
        if (_ownerNode is not null)
        {
            var document = _ownerNode.NodeDocument;
            declaration.SetBaseUrl(document, CssDeclarationEntry.MayContainUrl(declaration.Value.Value) ? document.DocumentBaseUrl.Serialize() : null);
        }
    }

    /// <summary>Returns the position that follows the token that opens a function (its name may contain escapes, e.g. <c>a\(b(</c>) or a simple block.</summary>
    private static int GetContentStart(string source, CssComponentValue value)
    {
        if (value is CssSimpleBlock)
            return value.Start + 1;

        for (var i = value.Start; i < source.Length; i++)
        {
            if (source[i] == '\\')
            {
                i++;
            }
            else if (source[i] == '(')
            {
                return i + 1;
            }
        }

        return source.Length;
    }

    /// <summary>Returns whether a text made of whitespace and comments, from <paramref name="start"/> to the end of <paramref name="source"/>, ends in a comment that is not closed.</summary>
    private static bool EndsInUnclosedComment(string source, int start)
    {
        var index = start;
        while (true)
        {
            var commentStart = source.IndexOf("/*", index, StringComparison.Ordinal);
            if (commentStart < 0)
                return false;

            var commentEnd = source.IndexOf("*/", commentStart + 2, StringComparison.Ordinal);
            if (commentEnd < 0)
                return true;

            index = commentEnd + 2;
        }
    }

    private static int CountTrailingBackslashes(ReadOnlySpan<char> text)
    {
        var count = 0;
        for (var i = text.Length - 1; i >= 0 && text[i] == '\\'; i--)
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom/#set-a-css-declaration: the declaration is updated in place, unless a later declaration
    /// of its logical property group has a different mapping logic (e.g. padding-top followed by padding-block-start): then
    /// it is moved to the end.
    /// </summary>
    /// <param name="index">The declarations by name (see <see cref="CreateIndex"/>), updated by the method, or null.</param>
    private bool SetDeclaration(CssLonghandValue value, bool important, Dictionary<string, CssDeclarationEntry>? index = null)
    {
        var declarations = Declarations;
        Version++;
        if (_ownerNode is not null)
        {
            // The features that the change of the attribute records are the ones of its new declarations
            _ownerNode.RecordInlineStyleFeatures(value.Name);
            _mayDeclareTimeline = _mayDeclareTimeline || MayDeclareTimeline(value.Name) || MayDeclareTimeline(value.Value) || (value.ShorthandValue is { } shorthandValue && MayDeclareTimeline(shorthandValue));
        }

        var declaration = index is not null ? index.GetValueOrDefault(value.Name) : FindByName(declarations, value.Name);
        if (declaration is not null)
        {
            if (!HasLaterDeclarationWithDifferentMappingLogic(declarations, declaration))
            {
                if (declaration.Value == value && declaration.Important == important)
                {
                    // The url() of the value are resolved again against the current base URL
                    var baseUrl = declaration.BaseUrl;
                    SetBaseUrl(declaration);
                    return !string.Equals(baseUrl, declaration.BaseUrl, StringComparison.Ordinal);
                }

                // The value as specified (reified by the Typed OM) is not part of the serialization of the declaration: the
                // declaration block is not updated when only it changes (e.g. 10PX then 10px)
                var updated = declaration.Important != important || declaration.Value with { TypedValue = null, TypedValueIsRepresentation = false } != value with { TypedValue = null, TypedValueIsRepresentation = false };
                declaration.Value = value;
                declaration.Important = important;
                SetBaseUrl(declaration);
                return updated;
            }

            declarations.Remove(declaration);
        }

        var entry = new CssDeclarationEntry(value, important);
        SetBaseUrl(entry);
        declarations.Add(entry);
        index?[value.Name] = entry;
        return true;
    }

    /// <summary>
    /// Returns the declarations by name when <paramref name="count"/> declarations are about to be set in a large block (e.g.
    /// the ~600 longhands of all), so that finding each of them is not quadratic, or null.
    /// </summary>
    private static Dictionary<string, CssDeclarationEntry>? CreateIndex(List<CssDeclarationEntry> declarations, int count)
    {
        if (count <= 16 || declarations.Count <= 16)
            return null;

        var index = new Dictionary<string, CssDeclarationEntry>(declarations.Count + count, StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            index.TryAdd(declaration.Name, declaration);
        }

        return index;
    }

    /// <summary>
    /// Returns whether a declaration after <paramref name="declaration"/> is in its logical property group, one flow-relative
    /// and the other physical.
    /// </summary>
    private static bool HasLaterDeclarationWithDifferentMappingLogic(List<CssDeclarationEntry> declarations, CssDeclarationEntry declaration)
    {
        // Most properties are not in a logical property group: the following declarations are not checked
        var property = declaration.Name;
        if (CssPropertyRegistry.Get(property) is not { LogicalGroup: { } group })
            return false;

        var isFlowRelative = Cascade.LogicalProperties.IsFlowRelative(property);
        for (var i = declarations.IndexOf(declaration) + 1; i < declarations.Count; i++)
        {
            var other = declarations[i].Name;
            if (CssPropertyRegistry.Get(other)?.LogicalGroup == group && Cascade.LogicalProperties.IsFlowRelative(other) != isFlowRelative)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Removes the given property and returns its previous value, or an empty string when it was not set.
    /// </summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-removeproperty"/>
    [IdlMember("removeProperty", "https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-removeproperty")]
    public string RemoveProperty(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        ThrowIfReadOnly();
        property = NormalizePropertyName(property);
        var value = GetPropertyValue(property);
        if (RemoveDeclarations(property))
        {
            UpdateStyleAttribute();
        }

        return value;
    }

    /// <summary>
    /// Removes the declarations of a property, then sets the property to a value that is valid for it, so that its
    /// declarations are at the end of the block (https://drafts.css-houdini.org/css-typed-om-1/#dom-stylepropertymap-set).
    /// The style attribute is updated once. The property is only removed when the value is the empty string.
    /// </summary>
    /// <param name="isTypedRepresentation">
    /// Whether the value is the internal representation of keywords, numeric values or transform values set through the
    /// Typed OM, which reifies them as they were set (see <see cref="CssLonghandValue.TypedValueIsRepresentation"/>).
    /// </param>
    internal void ReplaceProperty(string property, string value, bool isTypedRepresentation = false)
    {
        ThrowIfReadOnly();
        property = NormalizePropertyName(property);
        var updated = RemoveDeclarations(property);
        if (value.Length > 0 && ParsePropertyValue(_atRule, property, value) is { } values)
        {
            foreach (var longhand in values)
            {
                var declared = isTypedRepresentation && values.Count == 1 && longhand.ShorthandName is null ? longhand with { TypedValue = value, TypedValueIsRepresentation = true } : longhand;
                updated |= SetDeclaration(declared, important: false);
            }
        }

        if (updated)
        {
            UpdateStyleAttribute();
        }
    }

    /// <summary>Removes the declarations of a property (the longhands of a shorthand); returns whether a declaration was removed.</summary>
    private bool RemoveDeclarations(string property)
    {
        var removed = false;
        var declarations = Declarations;
        Version++;
        if (GetShorthand(property) is { } shorthand)
        {
            var longhands = new HashSet<string>(CssPropertyRegistry.GetLonghandsRecursive(shorthand), StringComparer.Ordinal);
            removed = declarations.RemoveAll(d => longhands.Contains(d.Name)) > 0;
        }
        else
        {
            var name = ResolveAlias(property);
            removed = declarations.RemoveAll(d => d.Name == name) > 0;
        }

        return removed;
    }

    private void ThrowIfReadOnly()
    {
        if (IsReadOnly)
            throw DomException.NoModificationAllowed("The declarations are read-only");

        // The value of the attribute before the change is reported (e.g. to a mutation observer that was added since the value is out of date)
        if (_isStyleAttributeOutdated && _ownerNode!.NeedsAttributeValues("style"))
        {
            _ownerNode.GetAttributeValue("style");
        }
    }

    private static bool MayDeclareTimeline(string text) => text.Contains("timeline", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the value of the style attribute that <see cref="UpdateStyleAttribute"/> did not compute.</summary>
    internal string SerializeOutdatedStyleAttribute()
    {
        Debug.Assert(_isStyleAttributeOutdated);
        _source = SerializeDeclarationBlock(_declarations);
        _isStyleAttributeOutdated = false;
        return _source;
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom/#update-style-attribute-for: the value of the attribute is only serialized when it is
    /// read, so the time of a change does not depend on the number of declarations.
    /// </summary>
    /// <param name="allDeclarationsChanged">Whether all the declarations were replaced, without calling <see cref="SetDeclaration"/>.</param>
    private void UpdateStyleAttribute(bool allDeclarationsChanged = false)
    {
        if (_deferStyleAttributeUpdate)
            return;

        // The declarations of a style attribute are updated with the attribute, which invalidates the computed styles
        if (_ownerNode is null)
        {
            Cascade.CssStyleVersion.Increment(_parentRule);
            _parentRule?.ParentStyleSheet?.RequestCssResourcesUpdate();
            return;
        }

        if (!allDeclarationsChanged && _ownerNode.TrySetOutdatedStyleAttribute(_mayDeclareTimeline))
        {
            _isStyleAttributeOutdated = true;
            return;
        }

        // The updating flag: the declarations are not reparsed from the new value of the attribute, which is not checked by
        // the content security policies
        var rareData = _ownerNode.ElementRareData;
        rareData.SkipStyleAttributeCheck = true;
        try
        {
            _ownerNode.SetAttributeValue("style", SerializeDeclarationBlock(_declarations));
        }
        finally
        {
            rareData.SkipStyleAttributeCheck = false;
        }

        _source = _ownerNode.GetAttributeValue("style");
    }

    /// <summary>
    /// Parses a CSS declaration block (https://drafts.csswg.org/cssom/#parse-a-css-declaration-block) and appends the
    /// valid declarations.
    /// </summary>
    /// <param name="quirks">Whether CSS is parsed in quirks mode: the quirky lengths and colors are valid.</param>
    internal static void ParseDeclarationBlock(string text, List<CssDeclarationEntry> declarations, string? atRule, bool quirks = false)
    {
        // A list of declarations (https://drafts.csswg.org/css-style-attr/#syntax): the rules are invalid, and anything
        // that is not a declaration is consumed up to the next semicolon
        var index = new DeclarationBlockIndex();
        foreach (var node in CssParser.ParseDeclarationList(text, out var preprocessed))
        {
            AppendDeclaration((CssDeclaration)node, preprocessed, declarations, atRule, quirks, index);
        }

        index.Complete(declarations);
    }

    /// <summary>Appends a declaration parsed from a style sheet or a style attribute, if it is valid.</summary>
    /// <param name="declaration">The parsed declaration.</param>
    /// <param name="source">The source of the declaration.</param>
    /// <param name="declarations">The declaration block.</param>
    /// <param name="atRule">The at-rule that contains the declaration, or null.</param>
    /// <param name="quirks">Whether CSS is parsed in quirks mode: the quirky lengths and colors are valid.</param>
    /// <param name="index">The index of the block while it is parsed, or null (see <see cref="DeclarationBlockIndex"/>).</param>
    internal static void AppendDeclaration(CssDeclaration declaration, string source, List<CssDeclarationEntry> declarations, string? atRule, bool quirks = false, DeclarationBlockIndex? index = null)
    {
        // !important is invalid in the body of a @function rule (https://drafts.csswg.org/css-mixins-1/#function-body)
        // https://drafts.csswg.org/css-anchor-position-1/#fallback-rule: "It is invalid to use !important on the properties in
        // the <declaration-list>"
        if (declaration.Important && atRule is FunctionContext or PositionTryContext)
            return;

        var name = NormalizePropertyName(declaration.Name);
        // The list of the component values is only created when the value is parsed
        var values = declaration.ValueSpan;
        var text = values.IsEmpty ? default : source.AsSpan(values[0].Start..Math.Min(values[^1].End, source.Length)).Trim(" \t\n");
        string? originalText = null;
        var cacheable = ParsedValueCache.CanCache(name, text);

        // A value that ends at the end of the input (e.g. the last declaration of a style attribute, usually not followed by
        // ";") has the same component values as the same text followed by ";", and shares its parsed value, when its last
        // function or block is closed and the fixup does not change its text. An unclosed function or block is kept as written
        // in the value of another property than a custom property (e.g. "calc(1px"): its text is not changed, but its
        // component values differ from the ones of the text followed by ";"
        if (!values.IsEmpty && values[^1].End >= source.Length && !IsUnchangedAtEndOfFile(values[^1], text))
        {
            var last = values[^1];
            originalText = FixupEndOfFile(text.ToString(), last, source, closeBlocks: CssPropertyRegistry.IsCustomProperty(name));
            cacheable &= !last.Unterminated && text.SequenceEqual(originalText);
            text = originalText;
        }

        // An empty custom property (e.g. --x: ;) is valid (https://drafts.csswg.org/css-variables/#defining-variables): its
        // value is serialized as a space, like the browsers
        if (text.Length == 0 && CssPropertyRegistry.IsCustomProperty(name))
        {
            originalText = " ";
            text = originalText;
        }

        // The parsed value only depends on the text of the value: the declarations repeated in the style sheets and the style
        // attributes (e.g. display: none) are parsed once. The text is only allocated when the value is not cached.
        List<CssLonghandValue>? longhands;
        CssLonghandSnapshot[]? snapshots = null;
        if (cacheable)
        {
            var cache = ParsedValueCache.Declarations;
            if (!cache.TryGetCachedValue(atRule, name, text, out var cached))
            {
                originalText ??= text.ToString();
                cached = cache.Add(atRule, name, originalText, ParseValue(atRule, name, declaration.Value, originalText, source));
            }

            // The declarations of the same value share its immutable snapshots
            longhands = cached?.Longhands;
            snapshots = cached?.Snapshots;
        }
        else
        {
            originalText ??= text.ToString();
            longhands = ParseValue(atRule, name, declaration.Value, originalText, source);
        }

        // The cached values are the ones of the standards mode: the quirky values are only tried when the value is invalid
        if (longhands is null && quirks)
        {
            longhands = ParseQuirkyValue(atRule, name, declaration.Value);
        }

        if (longhands is null)
            return;

        for (var i = 0; i < longhands.Count; i++)
        {
            var entry = snapshots is not null ? new CssDeclarationEntry(snapshots[i], declaration.Important) : new CssDeclarationEntry(longhands[i], declaration.Important);
            if (index is not null)
            {
                index.Add(declarations, entry);
            }
            else
            {
                AddDeclaration(declarations, entry);
            }
        }
    }

    /// <summary>
    /// Adds a declaration to a declaration block, as the parser: it replaces the declaration of the same property, which is
    /// moved to the end of the block, unless that declaration is important and the added one is not.
    /// </summary>
    internal static void AddDeclaration(List<CssDeclarationEntry> declarations, CssDeclarationEntry declaration)
    {
        var index = IndexOf(declarations, declaration.Name);
        if (index >= 0)
        {
            // An important declaration is not overridden by a later normal declaration
            if (declarations[index].Important && !declaration.Important)
                return;

            declarations.RemoveAt(index);
        }

        declarations.Add(declaration);
    }

    private static int IndexOf(List<CssDeclarationEntry> declarations, string name)
    {
        for (var i = 0; i < declarations.Count; i++)
        {
            if (declarations[i].Name == name)
                return i;
        }

        return -1;
    }

    /// <summary>https://drafts.csswg.org/cssom/#serialize-a-css-declaration-block, written by <see cref="CssWriter"/>.</summary>
    internal static string SerializeDeclarationBlock(List<CssDeclarationEntry> declarations)
    {
        if (declarations.Count == 0)
            return "";

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new CssWriter(output).WriteDeclarationBlock(parentRule: null, declarations);
        return output.ToString();
    }

    /// <summary>
    /// Returns the declarations written by https://drafts.csswg.org/cssom/#serialize-a-css-declaration-block: the longhands
    /// that can be serialized together are replaced by their shorthand, and the custom property names are escaped.
    /// </summary>
    internal static List<CssSerializedDeclaration> GetSerializedDeclarations(List<CssDeclarationEntry> declarations) => GetSerializedDeclarations(declarations, parsedOrder: null);

    /// <summary>
    /// Returns the declarations written by <see cref="GetSerializedDeclarations(List{CssDeclarationEntry})"/> for the
    /// declarations in the order in which their serialization is parsed, so that serializing the parsed declarations again
    /// writes the same declarations.
    /// </summary>
    /// <remarks>
    /// The serialization is not stable: a shorthand is written at the position of its first longhand, so its other longhands
    /// are moved before the declarations that were between them. The longhands of a shorthand that was not written because of
    /// such a declaration of their logical property group (e.g. the longhands of <c>corner-block-start</c> around
    /// <c>border-end-end-radius</c>) can be adjacent once parsed again: serializing them again writes the shorthand. The
    /// declarations are serialized again in the order in which their serialization is parsed until that order does not change.
    /// The longhands whose value is only known through the shorthand that set them are written as that shorthand (see
    /// <see cref="ReplacePendingLonghands"/>).
    /// </remarks>
    internal static List<CssSerializedDeclaration> GetStableSerializedDeclarations(List<CssDeclarationEntry> declarations)
    {
        // The order usually does not change after the first pass: the number of passes is bounded, in case it does not converge
        const int MaxPasses = 8;
        var parsedOrder = new List<CssDeclarationEntry>(declarations.Count);
        var result = ReplacePendingLonghands(GetSerializedDeclarations(declarations, parsedOrder), parsedOrder);
        for (var pass = 1; pass < MaxPasses; pass++)
        {
            if (parsedOrder.SequenceEqual(declarations))
                break;

            declarations = parsedOrder;
            parsedOrder = new List<CssDeclarationEntry>(declarations.Count);
            result = ReplacePendingLonghands(GetSerializedDeclarations(declarations, parsedOrder), parsedOrder);
        }

        return result;
    }

    /// <summary>
    /// Replaces the longhands whose value is only known through the shorthand that set them (e.g. the longhands of
    /// <c>border: var(--width) solid</c> followed by <c>border-right-color: red</c>) by that shorthand, at the position of the first
    /// of them: the CSSOM serialization writes <c>border-top-width: ;</c>, as the browsers, which is invalid and is not parsed again.
    /// </summary>
    /// <param name="declarations">The declarations returned by <see cref="GetSerializedDeclarations(List{CssDeclarationEntry})"/>.</param>
    /// <param name="parsedOrder">
    /// When not null, the declarations of the longhands, which are replaced by the declarations in the order in which the result is parsed.
    /// </param>
    internal static List<CssSerializedDeclaration> ReplacePendingLonghands(List<CssSerializedDeclaration> declarations, List<CssDeclarationEntry>? parsedOrder = null)
    {
        if (!declarations.Exists(static declaration => declaration.PendingShorthandName is not null))
            return declarations;

        // The declaration of the result that gives the value of each longhand
        var owners = new Dictionary<string, CssSerializedDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (declaration.PendingShorthandName is not null)
            {
                owners[declaration.EntryName ?? declaration.Name] = GetShorthandDeclaration(declaration);
                continue;
            }

            foreach (var longhand in GetEntryNames(declaration))
            {
                owners[longhand] = declaration;
            }
        }

        var result = new List<CssSerializedDeclaration>(declarations.Count);
        var writtenShorthands = new HashSet<CssSerializedDeclaration>();
        foreach (var declaration in declarations)
        {
            if (declaration.PendingShorthandName is null)
            {
                result.Add(declaration);
                continue;
            }

            var shorthand = GetShorthandDeclaration(declaration);
            if (!writtenShorthands.Add(shorthand))
                continue;

            // Parsing the shorthand sets all its longhands: it is written before the declarations of the ones that have another
            // value (a declaration set by setProperty() keeps the position of the longhand)
            var longhands = GetEntryNames(shorthand).ToHashSet(StringComparer.Ordinal);
            var index = result.FindIndex(previous => (shorthand.Important || !previous.Important) && GetEntryNames(previous).Any(name => longhands.Contains(name) && owners.TryGetValue(name, out var owner) && owner == previous));
            result.Insert(index < 0 ? result.Count : index, shorthand);
        }

        if (parsedOrder is not null)
        {
            var entries = parsedOrder.ToDictionary(static entry => entry.Name, StringComparer.Ordinal);
            parsedOrder.Clear();
            foreach (var declaration in result)
            {
                foreach (var longhand in GetEntryNames(declaration))
                {
                    if (owners.TryGetValue(longhand, out var owner) && owner == declaration && entries.TryGetValue(longhand, out var entry))
                    {
                        parsedOrder.Add(entry);
                    }
                }
            }
        }

        return result;

        static CssSerializedDeclaration GetShorthandDeclaration(CssSerializedDeclaration declaration) => new(declaration.PendingShorthandName!, declaration.PendingShorthandValue!, declaration.Important);

        // The names of the entries that parsing a declaration sets
        static IReadOnlyList<string> GetEntryNames(CssSerializedDeclaration declaration)
            => declaration.EntryName is null && CssPropertyRegistry.Get(declaration.Name) is { IsShorthand: true } shorthand ? CssPropertyRegistry.GetLonghandsRecursive(shorthand) : [declaration.EntryName ?? declaration.Name];
    }

    /// <param name="parsedOrder">
    /// When not null, receives the declarations in the order in which the serialization is parsed: the longhands of a
    /// shorthand are set in the order of <see cref="CssPropertyRegistry.GetLonghandsRecursive"/>, as the parser does.
    /// </param>
    private static List<CssSerializedDeclaration> GetSerializedDeclarations(List<CssDeclarationEntry> declarations, List<CssDeclarationEntry>? parsedOrder)
    {
        var result = new List<CssSerializedDeclaration>(declarations.Count);
        if (declarations.Count == 0)
            return result;

        var alreadySerialized = new HashSet<string>(StringComparer.Ordinal);

        // The index of the first declaration of each property, and the declarations of the longhands of the shorthand being
        // checked (the lookups of the ~600 longhands of all in a large block would be quadratic)
        Dictionary<string, int>? indexesByName = null;
        bool[]? isLonghand = null;
        foreach (var declaration in declarations)
        {
            var property = declaration.Name;
            if (alreadySerialized.Contains(property))
                continue;

            var serialized = false;
            if (!CssPropertyRegistry.IsCustomProperty(property))
            {
                foreach (var shorthandName in CssPropertyRegistry.GetShorthands(property))
                {
                    // The size, min-size and max-size shorthands of css-sizing-4 are not used by the browsers to serialize the
                    // declarations: "width: 1px; height: 2px" is not serialized as "size: 1px 2px"
                    if (shorthandName is "size" or "min-size" or "max-size" || CssPropertyRules.IsLegacyShorthand(shorthandName) || CssPropertyRegistry.Get(shorthandName) is not { } shorthand)
                        continue;

                    // All the longhands must be declared (e.g. the ~600 longhands of all are rarely declared)
                    var longhands = CssPropertyRegistry.GetLonghandsRecursive(shorthand);
                    if (longhands.Count > declarations.Count)
                        continue;

                    if (indexesByName is null)
                    {
                        indexesByName = new Dictionary<string, int>(declarations.Count, StringComparer.Ordinal);
                        for (var i = 0; i < declarations.Count; i++)
                        {
                            indexesByName.TryAdd(declarations[i].Name, i);
                        }
                    }

                    if (!AreAllDeclared(longhands, indexesByName, alreadySerialized))
                        continue;

                    isLonghand ??= new bool[declarations.Count];
                    var current = new List<CssDeclarationEntry>(longhands.Count);
                    var minIndex = int.MaxValue;
                    var maxIndex = -1;
                    foreach (var longhand in longhands)
                    {
                        var index = indexesByName[longhand];
                        current.Add(declarations[index]);
                        isLonghand[index] = true;
                        minIndex = Math.Min(minIndex, index);
                        maxIndex = Math.Max(maxIndex, index);
                    }

                    var value = "";
                    var important = current[0].Important;
                    if (!current.Exists(d => d.Important != important)

                        // The longhands are not serialized as a shorthand when a declaration between them is in the logical
                        // property group of one of them and one of them is flow-relative, as in browsers (e.g. margin-top,
                        // margin-inline-start, margin-bottom)
                        && !HasDeclarationOfLogicalGroupBetween(declarations, isLonghand, current, minIndex, maxIndex))
                    {
                        value = CssShorthands.Serialize(shorthand, name => indexesByName.TryGetValue(name, out var index) && isLonghand[index] ? declarations[index].Value : null);
                    }

                    Array.Clear(isLonghand, minIndex, maxIndex - minIndex + 1);

                    if (value.Length == 0)
                        continue;

                    result.Add(new CssSerializedDeclaration(shorthandName, value, important));
                    parsedOrder?.AddRange(current);
                    foreach (var entry in current)
                    {
                        alreadySerialized.Add(entry.Name);
                    }

                    serialized = true;
                    break;
                }
            }

            if (serialized)
                continue;

            var longhandValue = declaration.Value;
            result.Add(longhandValue is { Value.Length: 0, ShorthandName: { } pendingShorthandName, ShorthandValue: { } pendingShorthandValue }
                ? new CssSerializedDeclaration(property, "", declaration.Important, pendingShorthandName, pendingShorthandValue, EntryName: property)
                : new CssSerializedDeclaration(CssPropertyRegistry.IsCustomProperty(property) ? CssSerializer.SerializeIdentifier(property) : property, longhandValue.Value, declaration.Important, EntryName: property));
            parsedOrder?.Add(declaration);
            alreadySerialized.Add(property);
        }

        return result;
    }

    /// <summary>Returns whether the longhands are declared and not serialized yet.</summary>
    private static bool AreAllDeclared(IReadOnlyList<string> longhands, Dictionary<string, int> indexesByName, HashSet<string> alreadySerialized)
    {
        foreach (var longhand in longhands)
        {
            if (alreadySerialized.Contains(longhand) || !indexesByName.ContainsKey(longhand))
                return false;
        }

        return true;
    }

    private static CssDeclarationEntry? FindByName(List<CssDeclarationEntry> declarations, string name)
    {
        foreach (var declaration in declarations)
        {
            if (declaration.Name == name)
                return declaration;
        }

        return null;
    }

    /// <param name="isLonghand">Whether each declaration is the declaration of one of <paramref name="longhands"/>.</param>
    private static bool HasDeclarationOfLogicalGroupBetween(List<CssDeclarationEntry> declarations, bool[] isLonghand, List<CssDeclarationEntry> longhands, int start, int end)
    {
        for (var i = start + 1; i < end; i++)
        {
            var declaration = declarations[i];
            if (isLonghand[i] || CssPropertyRegistry.Get(declaration.Name) is not { LogicalGroup: { } group })
                continue;

            var isFlowRelative = Cascade.LogicalProperties.IsFlowRelative(declaration.Name);
            foreach (var longhand in longhands)
            {
                if (CssPropertyRegistry.Get(longhand.Name)?.LogicalGroup == group && (isFlowRelative || Cascade.LogicalProperties.IsFlowRelative(longhand.Name)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>Returns an enumerator over the names of the properties of the block.</summary>
    [NotInIdl]
    public IEnumerator<string> GetEnumerator()
    {
        if (Computed is { } computed)
        {
            foreach (var name in computed.Names)
            {
                yield return name;
            }

            yield break;
        }

        foreach (var declaration in Declarations)
        {
            yield return declaration.Name;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>https://drafts.csswg.org/cssom/#cssstyleproperties</summary>
/// <seealso href="https://drafts.csswg.org/cssom/#cssstyleproperties"/>
[IdlInterface("CSSStyleProperties", "https://drafts.csswg.org/cssom/#cssstyleproperties")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1708:Identifiers should differ by more than case", Justification = "Some CSS properties only differ by a dash (stroke-dash-corner and stroke-dashcorner)")]
public sealed partial class CssStyleProperties : CssStyleDeclaration
{
    internal CssStyleProperties(Element ownerNode)
        : base(ownerNode)
    {
    }

    internal CssStyleProperties(CssRule? parentRule, List<CssDeclarationEntry>? declarations = null, string? context = null)
        : base(parentRule, declarations, context)
    {
    }

    /// <summary>
    /// Gets or sets the <c>float</c> property (<c>cssFloat</c> because <c>float</c> is a reserved word in JavaScript).
    /// </summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-cssfloat"/>
    [IdlMember("cssFloat", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-cssfloat")]
    public string CssFloat
    {
        get => GetPropertyValue("float");
        set => SetProperty("float", value ?? "");
    }

    // The properties that webref lists without grammar (see CssPropertyRegistry.SupplementalProperties)
    /// <summary>Gets or sets the <c>-webkit-box-orient</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxOrient", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxOrient", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-orient", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    public string WebkitBoxOrient
    {
        get => GetPropertyValue("-webkit-box-orient");
        set => SetProperty("-webkit-box-orient", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-box-align</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxAlign", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxAlign", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-align", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    public string WebkitBoxAlign
    {
        get => GetPropertyValue("-webkit-box-align");
        set => SetProperty("-webkit-box-align", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-box-direction</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxDirection", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxDirection", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-direction", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.NonStandardCssProperties, UrlFormat = ExperimentalApis.UrlFormat)]
    public string WebkitBoxDirection
    {
        get => GetPropertyValue("-webkit-box-direction");
        set => SetProperty("-webkit-box-direction", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-box-flex</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxFlex", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxFlex", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-flex", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    public string WebkitBoxFlex
    {
        get => GetPropertyValue("-webkit-box-flex");
        set => SetProperty("-webkit-box-flex", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-box-ordinal-group</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxOrdinalGroup", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxOrdinalGroup", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-ordinal-group", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    public string WebkitBoxOrdinalGroup
    {
        get => GetPropertyValue("-webkit-box-ordinal-group");
        set => SetProperty("-webkit-box-ordinal-group", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-box-pack</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxPack", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxPack", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-pack", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    public string WebkitBoxPack
    {
        get => GetPropertyValue("-webkit-box-pack");
        set => SetProperty("-webkit-box-pack", value ?? "");
    }

    /// <summary>Gets or sets the <c>grid-lanes-direction</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("gridLanesDirection", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("grid-lanes-direction", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.GridLanesOrientation, UrlFormat = ExperimentalApis.UrlFormat)]
    public string GridLanesDirection
    {
        get => GetPropertyValue("grid-lanes-direction");
        set => SetProperty("grid-lanes-direction", value ?? "");
    }

    /// <summary>Gets or sets the <c>grid-lanes</c> shorthand of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("gridLanes", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("grid-lanes", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.GridLanesOrientation, UrlFormat = ExperimentalApis.UrlFormat)]
    public string GridLanes
    {
        get => GetPropertyValue("grid-lanes");
        set => SetProperty("grid-lanes", value ?? "");
    }

    /// <summary>Gets or sets the <c>grid-lanes-pack</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("gridLanesPack", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("grid-lanes-pack", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.GridLanesOrientation, UrlFormat = ExperimentalApis.UrlFormat)]
    public string GridLanesPack
    {
        get => GetPropertyValue("grid-lanes-pack");
        set => SetProperty("grid-lanes-pack", value ?? "");
    }

    /// <summary>Gets or sets the <c>flow-tolerance</c> property of the declaration block, the legacy name alias of <c>fit-tolerance</c>.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("flowTolerance", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("flow-tolerance", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.NonStandardCssProperties, UrlFormat = ExperimentalApis.UrlFormat)]
    public string FlowTolerance
    {
        get => GetPropertyValue("flow-tolerance");
        set => SetProperty("flow-tolerance", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-box-decoration-break</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitBoxDecorationBreak", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitBoxDecorationBreak", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-box-decoration-break", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.NonStandardCssProperties, UrlFormat = ExperimentalApis.UrlFormat)]
    public string WebkitBoxDecorationBreak
    {
        get => GetPropertyValue("-webkit-box-decoration-break");
        set => SetProperty("-webkit-box-decoration-break", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-tap-highlight-color</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitTapHighlightColor", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitTapHighlightColor", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-tap-highlight-color", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.NonStandardCssProperties, UrlFormat = ExperimentalApis.UrlFormat)]
    public string WebkitTapHighlightColor
    {
        get => GetPropertyValue("-webkit-tap-highlight-color");
        set => SetProperty("-webkit-tap-highlight-color", value ?? "");
    }

    /// <summary>Gets or sets the <c>-webkit-text-emphasis-color</c> property of the declaration block.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute"/>
    [IdlMember("WebkitTextEmphasisColor", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-camel_cased_attribute")]
    [IdlMember("webkitTextEmphasisColor", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-webkit_cased_attribute")]
    [IdlMember("-webkit-text-emphasis-color", "https://drafts.csswg.org/cssom/#dom-cssstyleproperties-dashed_attribute")]
    [Experimental(ExperimentalApis.NonStandardCssProperties, UrlFormat = ExperimentalApis.UrlFormat)]
    public string WebkitTextEmphasisColor
    {
        get => GetPropertyValue("-webkit-text-emphasis-color");
        set => SetProperty("-webkit-text-emphasis-color", value ?? "");
    }
}

/// <summary>https://drafts.csswg.org/css-fonts-5/#cssfontfacedescriptors</summary>
/// <seealso href="https://drafts.csswg.org/css-fonts-5/#cssfontfacedescriptors"/>
[IdlInterface("CSSFontFaceDescriptors", "https://drafts.csswg.org/css-fonts-5/#cssfontfacedescriptors")]
public sealed class CssFontFaceDescriptors : CssStyleDeclaration
{
    internal CssFontFaceDescriptors(CssRule parentRule, List<CssDeclarationEntry>? declarations)
        : base(parentRule, declarations, "@font-face")
    {
    }

    /// <summary>Gets or sets the <c>src</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-src"/>
    [IdlMember("src", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-src")]
    public string Src
    {
        get => GetPropertyValue("src");
        set => SetProperty("src", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-family</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontfamily"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-family"/>
    [IdlMember("fontFamily", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontfamily")]
    [IdlMember("font-family", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-family")]
    public string FontFamily
    {
        get => GetPropertyValue("font-family");
        set => SetProperty("font-family", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-style</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontstyle"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-style"/>
    [IdlMember("fontStyle", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontstyle")]
    [IdlMember("font-style", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-style")]
    public string FontStyle
    {
        get => GetPropertyValue("font-style");
        set => SetProperty("font-style", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-weight</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontweight"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-weight"/>
    [IdlMember("fontWeight", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontweight")]
    [IdlMember("font-weight", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-weight")]
    public string FontWeight
    {
        get => GetPropertyValue("font-weight");
        set => SetProperty("font-weight", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-stretch</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontstretch"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-stretch"/>
    [IdlMember("fontStretch", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontstretch")]
    [IdlMember("font-stretch", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-stretch")]
    public string FontStretch
    {
        get => GetPropertyValue("font-stretch");
        set => SetProperty("font-stretch", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-width</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontwidth"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-width"/>
    [IdlMember("fontWidth", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontwidth")]
    [IdlMember("font-width", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-width")]
    public string FontWidth
    {
        get => GetPropertyValue("font-width");
        set => SetProperty("font-width", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-size</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontsize"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-size"/>
    [IdlMember("fontSize", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontsize")]
    [IdlMember("font-size", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-size")]
    public string FontSize
    {
        get => GetPropertyValue("font-size");
        set => SetProperty("font-size", value ?? "");
    }

    /// <summary>Gets or sets the <c>size-adjust</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-sizeadjust"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-size-adjust"/>
    [IdlMember("sizeAdjust", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-sizeadjust")]
    [IdlMember("size-adjust", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-size-adjust")]
    public string SizeAdjust
    {
        get => GetPropertyValue("size-adjust");
        set => SetProperty("size-adjust", value ?? "");
    }

    /// <summary>Gets or sets the <c>unicode-range</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-unicoderange"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-unicode-range"/>
    [IdlMember("unicodeRange", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-unicoderange")]
    [IdlMember("unicode-range", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-unicode-range")]
    public string UnicodeRange
    {
        get => GetPropertyValue("unicode-range");
        set => SetProperty("unicode-range", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-feature-settings</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontfeaturesettings"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-feature-settings"/>
    [IdlMember("fontFeatureSettings", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontfeaturesettings")]
    [IdlMember("font-feature-settings", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-feature-settings")]
    public string FontFeatureSettings
    {
        get => GetPropertyValue("font-feature-settings");
        set => SetProperty("font-feature-settings", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-variation-settings</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontvariationsettings"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-variation-settings"/>
    [IdlMember("fontVariationSettings", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontvariationsettings")]
    [IdlMember("font-variation-settings", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-variation-settings")]
    public string FontVariationSettings
    {
        get => GetPropertyValue("font-variation-settings");
        set => SetProperty("font-variation-settings", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-named-instance</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontnamedinstance"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-named-instance"/>
    [IdlMember("fontNamedInstance", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontnamedinstance")]
    [IdlMember("font-named-instance", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-named-instance")]
    public string FontNamedInstance
    {
        get => GetPropertyValue("font-named-instance");
        set => SetProperty("font-named-instance", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-display</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontdisplay"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-display"/>
    [IdlMember("fontDisplay", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontdisplay")]
    [IdlMember("font-display", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-display")]
    public string FontDisplay
    {
        get => GetPropertyValue("font-display");
        set => SetProperty("font-display", value ?? "");
    }

    /// <summary>Gets or sets the <c>font-language-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontlanguageoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-language-override"/>
    [IdlMember("fontLanguageOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-fontlanguageoverride")]
    [IdlMember("font-language-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-font-language-override")]
    public string FontLanguageOverride
    {
        get => GetPropertyValue("font-language-override");
        set => SetProperty("font-language-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>ascent-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-ascentoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-ascent-override"/>
    [IdlMember("ascentOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-ascentoverride")]
    [IdlMember("ascent-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-ascent-override")]
    public string AscentOverride
    {
        get => GetPropertyValue("ascent-override");
        set => SetProperty("ascent-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>descent-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-descentoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-descent-override"/>
    [IdlMember("descentOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-descentoverride")]
    [IdlMember("descent-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-descent-override")]
    public string DescentOverride
    {
        get => GetPropertyValue("descent-override");
        set => SetProperty("descent-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>line-gap-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-linegapoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-line-gap-override"/>
    [IdlMember("lineGapOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-linegapoverride")]
    [IdlMember("line-gap-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-line-gap-override")]
    public string LineGapOverride
    {
        get => GetPropertyValue("line-gap-override");
        set => SetProperty("line-gap-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>superscript-position-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscriptpositionoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscript-position-override"/>
    [IdlMember("superscriptPositionOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscriptpositionoverride")]
    [IdlMember("superscript-position-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscript-position-override")]
    public string SuperscriptPositionOverride
    {
        get => GetPropertyValue("superscript-position-override");
        set => SetProperty("superscript-position-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>subscript-position-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscriptpositionoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscript-position-override"/>
    [IdlMember("subscriptPositionOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscriptpositionoverride")]
    [IdlMember("subscript-position-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscript-position-override")]
    public string SubscriptPositionOverride
    {
        get => GetPropertyValue("subscript-position-override");
        set => SetProperty("subscript-position-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>superscript-size-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscriptsizeoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscript-size-override"/>
    [IdlMember("superscriptSizeOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscriptsizeoverride")]
    [IdlMember("superscript-size-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-superscript-size-override")]
    public string SuperscriptSizeOverride
    {
        get => GetPropertyValue("superscript-size-override");
        set => SetProperty("superscript-size-override", value ?? "");
    }

    /// <summary>Gets or sets the <c>subscript-size-override</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscriptsizeoverride"/>
    /// <seealso href="https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscript-size-override"/>
    [IdlMember("subscriptSizeOverride", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscriptsizeoverride")]
    [IdlMember("subscript-size-override", "https://drafts.csswg.org/css-fonts-5/#dom-cssfontfacedescriptors-subscript-size-override")]
    public string SubscriptSizeOverride
    {
        get => GetPropertyValue("subscript-size-override");
        set => SetProperty("subscript-size-override", value ?? "");
    }
}

/// <summary>https://drafts.csswg.org/cssom/#csspagedescriptors</summary>
/// <seealso href="https://drafts.csswg.org/cssom/#csspagedescriptors"/>
[IdlInterface("CSSPageDescriptors", "https://drafts.csswg.org/cssom/#csspagedescriptors")]
public sealed class CssPageDescriptors : CssStyleDeclaration
{
    internal CssPageDescriptors(CssRule parentRule, List<CssDeclarationEntry>? declarations)
        : base(parentRule, declarations, "@page")
    {
    }

    /// <summary>Gets or sets the <c>margin</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin"/>
    [IdlMember("margin", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin")]
    public string Margin
    {
        get => GetPropertyValue("margin");
        set => SetProperty("margin", value ?? "");
    }

    /// <summary>Gets or sets the <c>margin-top</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margintop"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-top"/>
    [IdlMember("marginTop", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margintop")]
    [IdlMember("margin-top", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-top")]
    public string MarginTop
    {
        get => GetPropertyValue("margin-top");
        set => SetProperty("margin-top", value ?? "");
    }

    /// <summary>Gets or sets the <c>margin-right</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marginright"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-right"/>
    [IdlMember("marginRight", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marginright")]
    [IdlMember("margin-right", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-right")]
    public string MarginRight
    {
        get => GetPropertyValue("margin-right");
        set => SetProperty("margin-right", value ?? "");
    }

    /// <summary>Gets or sets the <c>margin-bottom</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marginbottom"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-bottom"/>
    [IdlMember("marginBottom", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marginbottom")]
    [IdlMember("margin-bottom", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-bottom")]
    public string MarginBottom
    {
        get => GetPropertyValue("margin-bottom");
        set => SetProperty("margin-bottom", value ?? "");
    }

    /// <summary>Gets or sets the <c>margin-left</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marginleft"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-left"/>
    [IdlMember("marginLeft", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marginleft")]
    [IdlMember("margin-left", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-margin-left")]
    public string MarginLeft
    {
        get => GetPropertyValue("margin-left");
        set => SetProperty("margin-left", value ?? "");
    }

    /// <summary>Gets or sets the <c>size</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-size"/>
    [IdlMember("size", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-size")]
    public string Size
    {
        get => GetPropertyValue("size");
        set => SetProperty("size", value ?? "");
    }

    /// <summary>Gets or sets the <c>page-orientation</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-pageorientation"/>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-page-orientation"/>
    [IdlMember("pageOrientation", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-pageorientation")]
    [IdlMember("page-orientation", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-page-orientation")]
    public string PageOrientation
    {
        get => GetPropertyValue("page-orientation");
        set => SetProperty("page-orientation", value ?? "");
    }

    /// <summary>Gets or sets the <c>marks</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marks"/>
    [IdlMember("marks", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-marks")]
    public string Marks
    {
        get => GetPropertyValue("marks");
        set => SetProperty("marks", value ?? "");
    }

    /// <summary>Gets or sets the <c>bleed</c> descriptor of the rule.</summary>
    /// <seealso href="https://drafts.csswg.org/cssom/#dom-csspagedescriptors-bleed"/>
    [IdlMember("bleed", "https://drafts.csswg.org/cssom/#dom-csspagedescriptors-bleed")]
    public string Bleed
    {
        get => GetPropertyValue("bleed");
        set => SetProperty("bleed", value ?? "");
    }
}

/// <summary>Parses the &lt;urange&gt; values (https://drafts.csswg.org/css-syntax-3/#urange-syntax).</summary>
internal static class CssUnicodeRanges
{
    /// <summary>Parses a comma-separated list of &lt;urange&gt; and returns its serialization, or null when it is invalid.</summary>
    public static string? Parse(List<CssComponentValue> values, string source)
    {
        var result = new List<string>();
        var current = new List<CssComponentValue>();
        foreach (var value in values.Append(new CssPreservedToken(new CssToken { Type = CssTokenType.Comma })))
        {
            if (value is not CssPreservedToken { Type: CssTokenType.Comma })
            {
                current.Add(value);
                continue;
            }

            // Whitespace is only allowed around the ranges
            var start = current.FindIndex(v => v is not CssPreservedToken { Type: CssTokenType.Whitespace });
            var end = current.FindLastIndex(v => v is not CssPreservedToken { Type: CssTokenType.Whitespace });
            if (start < 0)
                return null;

            var range = ParseRange(current[start..(end + 1)], source);
            if (range is null)
                return null;

            result.Add(range);
            current = [];
        }

        return string.Join(", ", result);
    }

    private static string? ParseRange(List<CssComponentValue> tokens, string source)
    {
        if (tokens.Count < 2 || tokens[0] is not CssPreservedToken { Type: CssTokenType.Ident } u || !u.IsIdent("u"))
            return null;

        // The representations of the tokens after "u", concatenated
        var text = new StringBuilder();
        for (var i = 1; i < tokens.Count; i++)
        {
            if (tokens[i] is not CssPreservedToken { Token: var token } preserved)
                return null;

            if (!(token.Type is CssTokenType.Ident or CssTokenType.Number or CssTokenType.Dimension || token.IsDelim('+') || token.IsDelim('?')))
                return null;

            if (preserved.Start < 0 || preserved.End > source.Length || preserved.Start >= preserved.End)
                return null;

            text.Append(source, preserved.Start, preserved.End - preserved.Start);
        }

        var value = text.ToString();
        var index = 0;
        if (index >= value.Length || value[index] != '+')
            return null;

        index++;
        var digitsStart = index;
        while (index < value.Length && char.IsAsciiHexDigit(value[index]) && index - digitsStart < 6)
        {
            index++;
        }

        var hexEnd = index;
        while (index < value.Length && value[index] == '?' && index - digitsStart < 6)
        {
            index++;
        }

        var consumed = index - digitsStart;
        if (consumed == 0)
            return null;

        int rangeStart;
        int rangeEnd;
        if (index > hexEnd)
        {
            // Wildcards: the range covers all the values of the ? digits
            if (index != value.Length)
                return null;

            var prefix = value[digitsStart..hexEnd];
            var wildcards = index - hexEnd;
            rangeStart = Convert.ToInt32(prefix + new string('0', wildcards), 16);
            rangeEnd = Convert.ToInt32(prefix + new string('F', wildcards), 16);
        }
        else
        {
            rangeStart = Convert.ToInt32(value[digitsStart..hexEnd], 16);
            if (index == value.Length)
            {
                rangeEnd = rangeStart;
            }
            else
            {
                if (value[index] != '-')
                    return null;

                index++;
                var endStart = index;
                while (index < value.Length && char.IsAsciiHexDigit(value[index]) && index - endStart < 6)
                {
                    index++;
                }

                if (index == endStart || index != value.Length)
                    return null;

                rangeEnd = Convert.ToInt32(value[endStart..index], 16);
            }
        }

        if (rangeEnd > 0x10FFFF || rangeStart > rangeEnd)
            return null;

        var serialized = "U+" + rangeStart.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
        return rangeEnd == rangeStart ? serialized : serialized + "-" + rangeEnd.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
    }
}
