using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

// The computed values shared by the styles of equivalent elements (e.g. the cells of a table), see StyleEngine.Sharing.cs
internal sealed partial class ComputedStyle
{
    /// <summary>
    /// The style that computes the values of this style, or null when the style computes its own values. It is the style of a
    /// placeholder element (see <see cref="IsValueSource"/>) with the same cascaded values, whose parent has the computed values of
    /// the parent of this style. Only what does not depend on the element is read from it.
    /// </summary>
    private ComputedStyle? _valueSource;

    /// <summary>The style that computes the values of this style (see <see cref="StyleEngine.ShareComputedValues"/>), or null.</summary>
    internal ComputedStyle? ValueSource => _valueSource;

    /// <summary>
    /// Returns the <see cref="ValueSource"/> to read a value from it. What this style derives from the value is discarded with the
    /// value when a substitution was interrupted (see <see cref="StyleEngine.InterruptedStyles"/>).
    /// </summary>
    internal ComputedStyle? GetValueSourceToRead()
    {
        if (_valueSource is not null)
        {
            Engine.InterruptedStyles?.Add(this);
        }

        return _valueSource;
    }

    /// <summary>The style that holds the computed values of this style: its <see cref="ValueSource"/>, or the style itself.</summary>
    internal ComputedStyle ValueSourceOrSelf => _valueSource ?? this;

    /// <summary>
    /// Whether the style is the <see cref="ValueSource"/> of other styles: its element is a placeholder out of the document, so a
    /// change of the elements of the document cannot change the values.
    /// </summary>
    internal bool IsValueSource { get; init; }

    /// <summary>The element whose language is the language of the text of the style: a value source has the language of the element of its nearest ancestor that is in the document.</summary>
    internal Element LanguageElement
    {
        get
        {
            var style = this;
            while (style.IsValueSource && style.Parent is { } parent)
            {
                style = parent;
            }

            return style.Element;
        }
    }

    /// <summary>Uses the values computed by another style: no value of this style is computed yet.</summary>
    internal void SetValueSource(ComputedStyle source) => _valueSource = source;

    /// <summary>Whether the style of an element may use a value source: its values only depend on its cascaded values (see <see cref="AreCascadedValuesShareable"/>), on its tag and on its parent.</summary>
    internal bool MayHaveValueSource
        => PseudoElement is null
            && _cascadedShared
            && _rareData is null
            && _effects is null
            && _smilAnimations is null
            && !_hasOverlayAutoRule
            && Parent is { PseudoElement: null }
            && !Environment.ForcedColors
            && !HtmlElementStates.TryGetOwnLanguage(Element, out _);

    /// <summary>
    /// Whether the values computed from cascaded values are the same for all the elements with the same tag and the same parent
    /// values: no value depends on the attributes or on the position of the element, on a query container, on the custom
    /// properties, on a mixin, or on a random number.
    /// </summary>
    internal static bool AreCascadedValuesShareable(Dictionary<string, CascadedValue> cascaded)
    {
        foreach (var (name, value) in cascaded)
        {
            // (the custom properties are not read from the value source)
            if (name.StartsWith("--", StringComparison.Ordinal))
                continue;

            var declared = value.Value;
            var text = declared.ComputationValue ?? declared.Value;
            if (declared.ShorthandName is not null || value.Dependencies != CssValueDependencies.None || value.Mixin is not null || value.OriginatingElement is not null
                || CssSubstitution.MayContainSubstitution(text)
                || text.Contains("sibling-", StringComparison.OrdinalIgnoreCase) || text.Contains("random", StringComparison.OrdinalIgnoreCase) || text.Contains('\\', StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
