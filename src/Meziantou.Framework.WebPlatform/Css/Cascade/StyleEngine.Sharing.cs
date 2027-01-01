using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

// The computed values shared by the equivalent elements
internal sealed partial class StyleEngine
{
    /// <summary>The maximum number of entries of <see cref="_valueSources"/>: the table is cleared when it is full.</summary>
    private const int MaxValueSources = 4096;

    /// <summary>
    /// The styles that compute the values of the equivalent elements (see <see cref="ShareComputedValues"/>) of this generation of
    /// styles.
    /// </summary>
    private readonly Dictionary<ValueSourceKey, ValueSourceEntry> _valueSources = [];

    /// <summary>The placeholder elements of the value sources, by tag: they are never inserted in the document.</summary>
    private Dictionary<TagId, Element>? _valueSourceElements;

    /// <summary>The number of styles that use the values of another style, for the tests.</summary>
    internal int SharedValueStyleCount { get; private set; }

    /// <summary>
    /// Makes a new style use the values computed for the equivalent elements: the elements with the same tag, the same cascaded
    /// values (the same instance, see <see cref="GetSharedCascadedValues"/>) and an equivalent parent. A long table has thousands
    /// of them, whose values are then computed once. The second equivalent element creates the value source: nothing is created
    /// for the elements that are alone.
    /// </summary>
    private void ShareComputedValues(ComputedStyle style)
    {
        if (!style.Element.IsHtmlNamespace || !IsTagWithoutElementDependentValues(style.Element.TagId) || _useInstanceRoot is not null || !style.MayHaveValueSource)
            return;

        if (_valueSources.Count >= MaxValueSources)
        {
            _valueSources.Clear();
        }

        var cascaded = style.InitialCascade;
        var parent = style.Parent!.ValueSourceOrSelf;
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_valueSources, new ValueSourceKey(cascaded, parent, style.Element.TagId), out var exists);
        if (!exists || entry.IsNotShareable)
            return;

        if (entry.Source is null)
        {
            if (!ComputedStyle.AreCascadedValuesShareable(cascaded))
            {
                entry.IsNotShareable = true;
                return;
            }

            entry.Source = new ComputedStyle(this, GetValueSourceElement(style.Element), pseudoElement: null, parent, cascaded, cascadedShared: true, animated: false) { IsCascadeOfRules = true, IsValueSource = true, Generation = _version };
        }

        style.SetValueSource(entry.Source);
        SharedValueStyleCount++;
    }

    private Element GetValueSourceElement(Element element)
    {
        ref var result = ref CollectionsMarshal.GetValueRefOrAddDefault(_valueSourceElements ??= [], element.TagId, out _);
        return result ??= ElementFactory.CreateElement(_document, element.LocalName, Namespaces.Html, prefix: null, isValue: null, synchronousCustomElements: false, registry: null);
    }

    /// <summary>Whether the computed values of the elements with a tag do not depend on their attributes, their state or their contents (see <see cref="CssValueComputer"/>).</summary>
    private static bool IsTagWithoutElementDependentValues(TagId tag)
        => tag is TagId.Table or TagId.Caption or TagId.Colgroup or TagId.Col or TagId.Thead or TagId.Tbody or TagId.Tfoot or TagId.Tr or TagId.Td or TagId.Th
            or TagId.P or TagId.Div or TagId.Span or TagId.Pre or TagId.Blockquote or TagId.Figure or TagId.Figcaption or TagId.Address
            or TagId.Ul or TagId.Ol or TagId.Li or TagId.Dl or TagId.Dt or TagId.Dd
            or TagId.H1 or TagId.H2 or TagId.H3 or TagId.H4 or TagId.H5 or TagId.H6 or TagId.Hgroup
            or TagId.Article or TagId.Aside or TagId.Section or TagId.Nav or TagId.Header or TagId.Footer or TagId.Main
            or TagId.A or TagId.Abbr or TagId.B or TagId.Bdi or TagId.Bdo or TagId.Cite or TagId.Code or TagId.Del or TagId.Dfn or TagId.Em or TagId.I or TagId.Ins
            or TagId.Kbd or TagId.Mark or TagId.Q or TagId.S or TagId.Samp or TagId.Small or TagId.Strong or TagId.Sub or TagId.Sup or TagId.Time or TagId.U or TagId.Var;

    /// <summary>The value source of a key.</summary>
    private struct ValueSourceEntry
    {
        /// <summary>The value source, or null when the key was found once or when the values cannot be shared.</summary>
        public ComputedStyle? Source;

        /// <summary>Whether the cascaded values of the key depend on the element (see <see cref="ComputedStyle.AreCascadedValuesShareable"/>).</summary>
        public bool IsNotShareable;
    }

    /// <summary>The key of a value source: the cascaded values and the values of the parent, by reference, and the tag.</summary>
    private readonly struct ValueSourceKey(Dictionary<string, CascadedValue> cascaded, ComputedStyle parent, TagId tag) : IEquatable<ValueSourceKey>
    {
        private readonly Dictionary<string, CascadedValue> _cascaded = cascaded;
        private readonly ComputedStyle _parent = parent;
        private readonly TagId _tag = tag;

        public bool Equals(ValueSourceKey other) => ReferenceEquals(_cascaded, other._cascaded) && ReferenceEquals(_parent, other._parent) && _tag == other._tag;

        public override bool Equals(object? obj) => obj is ValueSourceKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(_cascaded), RuntimeHelpers.GetHashCode(_parent), (int)_tag);
    }
}
