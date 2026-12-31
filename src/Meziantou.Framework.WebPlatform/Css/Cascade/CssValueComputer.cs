using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Css.Animations;
using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>
/// Computes the values of the properties (https://drafts.csswg.org/css-cascade-5/#computed): the lengths are absolute
/// (in px), the angles, times, frequencies and resolutions use their canonical unit, the math functions are simplified,
/// the colors are computed (currentcolor is kept, it is resolved in the resolved value), the URLs are absolute, and some
/// properties have specific rules (font-size, font-weight, line-height, display, border widths...).
/// </summary>
internal static partial class CssValueComputer
{
    /// <summary>The initial font size (medium), in px.</summary>
    public const double MediumFontSize = 16;

    /// <summary>
    /// The largest computed font size, in px: a larger size is clamped to it (an out-of-range value is
    /// clamped to the range supported by the user agent, https://drafts.csswg.org/css-values-4/#numeric-ranges), so that the
    /// lengths derived from the font size (line heights, font metrics, em) stay finite.
    /// </summary>
    public const double MaximumFontSize = 1_000_000;

    /// <summary>
    /// The maximum length of a color whose currentcolor keywords are replaced with an inherited color-hdr(): each keyword copies
    /// the inherited color, so the length could double at each level of the tree (the same bound as the substitution of var()).
    /// </summary>
    private const int MaxInheritedHdrColorLength = 1024 * 1024;

    private static readonly ConcurrentDictionary<string, bool> ColorProperties = new(StringComparer.Ordinal);

    /// <summary>The initial values that are defined in prose by the specifications.</summary>
    private static readonly FrozenDictionary<string, string> SupplementalInitialValues = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["font-family"] = "serif",

        // https://drafts.csswg.org/css-tables-3/#propdef-border-spacing: 0px 0px, in its shortest form (see ComputeBorderSpacing)
        ["border-spacing"] = "0px",
        ["-webkit-user-select"] = "auto",
        ["stop-color"] = "black",
        ["stop-opacity"] = "1",
        ["quotes"] = "auto",
        ["font-language-override"] = "normal",
        ["font-palette"] = "normal",
        ["text-size-adjust"] = "auto",
        ["-webkit-text-size-adjust"] = "auto",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // https://drafts.csswg.org/css-fonts/#absolute-size-mapping (the sizes of the browsers)
    private static readonly FrozenDictionary<string, double> AbsoluteFontSizes = new Dictionary<string, double>(StringComparer.Ordinal)
    {
        ["xx-small"] = 9,
        ["x-small"] = 10,
        ["small"] = 13,
        ["medium"] = 16,
        ["large"] = 18,
        ["x-large"] = 24,
        ["xx-large"] = 32,
        ["xxx-large"] = 48,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The default font size of the monospace generic family in the browsers (see <see cref="GetAbsoluteFontSize"/>).</summary>
    public const double MonospaceMediumFontSize = 13;

    // The sizes of the keywords for a default font size of 13px (the table of Blink and WebKit), from xx-small to xxx-large
    private static readonly double[] MonospaceAbsoluteFontSizes = [9, 10, 12, 13, 16, 20, 26, 39];
    private static readonly string[] AbsoluteFontSizeKeywords = ["xx-small", "x-small", "small", "medium", "large", "x-large", "xx-large", "xxx-large"];

    /// <summary>Returns the size of an absolute size keyword, for the default font size of the monospace generic family or of the other families.</summary>
    public static double GetAbsoluteFontSize(FontSizeOrigin keyword, bool monospace)
    {
        var index = keyword - FontSizeOrigin.XxSmall;
        return monospace ? MonospaceAbsoluteFontSizes[index] : AbsoluteFontSizes[AbsoluteFontSizeKeywords[index]];
    }

    /// <summary>
    /// Returns how a specified font size depends on the default font size (see <see cref="FontSizeOrigin"/>): a size keyword, a
    /// size relative to the font size of the parent (a percentage, a length relative to the font of the element, larger,
    /// smaller, math), or an absolute length.
    /// </summary>
    public static FontSizeOrigin GetFontSizeOrigin(string value)
    {
        if (value.Length == 0)
            return FontSizeOrigin.AbsoluteLength;

        var index = Array.IndexOf(AbsoluteFontSizeKeywords, InfraAscii.ToAsciiLowercase(value));
        if (index >= 0)
            return (FontSizeOrigin)((int)FontSizeOrigin.XxSmall + index);

        if (value.Contains('%', StringComparison.Ordinal) || (!char.IsAsciiDigit(value[0]) && value[0] is not ('.' or '-' or '+') && !value.Contains('(', StringComparison.Ordinal)))
            return FontSizeOrigin.Relative;

        // The units of the dimensions: a font-relative unit makes the size relative
        for (var i = 0; i < value.Length; i++)
        {
            if (!char.IsAsciiDigit(value[i]))
                continue;

            while (i < value.Length && (char.IsAsciiDigit(value[i]) || value[i] == '.'))
            {
                i++;
            }

            var start = i;
            while (i < value.Length && char.IsAsciiLetter(value[i]))
            {
                i++;
            }

            // The units relative to the font of the root element do not depend on the parent (WPT css/css-fonts/rem-in-monospace.html)
            if (InfraAscii.ToAsciiLowercase(value[start..i]) is "em" or "ex" or "ch" or "cap" or "ic" or "lh")
                return FontSizeOrigin.Relative;
        }

        return FontSizeOrigin.AbsoluteLength;
    }

    // https://drafts.csswg.org/css-fonts/#font-stretch-prop
    private static readonly FrozenDictionary<string, string> FontWidths = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ultra-condensed"] = "50%",
        ["extra-condensed"] = "62.5%",
        ["condensed"] = "75%",
        ["semi-condensed"] = "87.5%",
        ["normal"] = "100%",
        ["semi-expanded"] = "112.5%",
        ["expanded"] = "125%",
        ["extra-expanded"] = "150%",
        ["ultra-expanded"] = "200%",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The properties whose value is an &lt;integer&gt;: the math functions are rounded.</summary>
    private static readonly FrozenSet<string> IntegerProperties = FrozenSet.Create(StringComparer.Ordinal, "z-index", "order", "-webkit-box-ordinal-group", "reading-order", "orphans", "widows", "column-count", "-webkit-line-clamp", "hyphenate-limit-lines", "initial-letter-align");

    /// <summary>The properties whose value is an &lt;opacity-value&gt; (a number clamped to [0, 1]; a percentage is converted to a number).</summary>
    private static readonly FrozenSet<string> OpacityProperties = FrozenSet.Create(StringComparer.Ordinal, "opacity", "fill-opacity", "stroke-opacity", "flood-opacity", "stop-opacity", "shape-image-threshold");

    public static string GetInitialValue(CssPropertyDefinition property) => SupplementalInitialValues.GetValueOrDefault(property.Name) ?? CssShorthands.GetInitialValue(property.Name) ?? "";

    /// <summary>Computes the value of a longhand from its specified value (without CSS-wide keywords and substitution functions).</summary>
    public static string Compute(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var name = property.Name;

        // https://drafts.csswg.org/css-anchor-position-1/#anchor-resolution: the anchor functions of a box that is not absolutely
        // positioned are unresolvable: they compute to their fallback value, else the declaration is invalid at computed-value
        // time (the anchor functions of the absolutely positioned boxes are resolved by the layout, see AnchorPositioning)
        if (value.Contains("anchor", StringComparison.Ordinal) && IsAnchorFunctionProperty(name) && style.GetComputedValue("position") is not ("absolute" or "fixed"))
        {
            if (CssAnchorFunction.Substitute(CssParser.ParseListOfComponentValues(value), static _ => null) is not { } substituted)
                return GetInitialValue(property);

            value = CssSerializer.SerializeValue(substituted, property);
        }

        return ComputeSpecific(style, property, value, baseUrl) ?? ComputeGenericValue(style, property, value, baseUrl);
    }

    /// <summary>
    /// Computes the initial value of a longhand (the value of a property that is not inherited and has no cascaded value). The
    /// values that do not depend on the element (most of them: none, auto, normal, 0px...) are computed once, for all the style
    /// engines: the styles compute the initial values of most properties.
    /// </summary>
    public static string ComputeInitialValue(ComputedStyle style, CssPropertyDefinition property)
    {
        if (s_keepsInfiniteCalculations || CssPropertyRegistry.GetEntry(property.Name) is not { } entry || !ReferenceEquals(entry.Definition, property))
            return Compute(style, property, GetInitialValue(property), baseUrl: null);

        var engine = style.Engine;
        var initialValues = engine.InitialValues;
        if (GetKnownInitialValue(engine, entry.Index) is { } cached)
            return ReferenceEquals(cached, NotCachedInitialValue) ? Compute(style, property, GetInitialValue(property), baseUrl: null) : cached;

        // The anchor functions depend on the position of the element (an initial value has none)
        var value = GetInitialValue(property);
        if (value.Contains("anchor", StringComparison.Ordinal))
            return Compute(style, property, value, baseUrl: null);

        // A value that a specific computation computes may depend on the element: it is not cached (whether a specific
        // computation computes it only depends on the property and the value, see ComputeSpecific)
        if (ComputeSpecific(style, property, value, baseUrl: null) is { } specific)
        {
            initialValues[entry.Index] = SharedInitialValues[entry.Index] = NotCachedInitialValue;
            return specific;
        }

        var contextReads = engine.ComputationContextReads;
        var result = ComputeGenericValue(style, property, value, baseUrl: null);
        if (engine.ComputationContextReads == contextReads)
        {
            initialValues[entry.Index] = SharedInitialValues[entry.Index] = result;
        }
        else
        {
            initialValues[entry.Index] = NotCachedInitialValue;
        }

        return result;
    }

    /// <summary>
    /// The initial values that any engine computed (see <see cref="StyleEngine.InitialValues"/>): they depend on the property only,
    /// not on the document or on its environment. Two threads that compute the same value write equal strings, and each engine
    /// keeps the string it read.
    /// </summary>
    private static readonly string?[] SharedInitialValues = new string?[CssPropertyRegistry.PropertyNameCount];

    /// <summary>Returns the value of <see cref="StyleEngine.InitialValues"/> of a property, read from the values of the other engines the first time.</summary>
    private static string? GetKnownInitialValue(StyleEngine engine, int index)
        => engine.InitialValues[index] ??= Volatile.Read(ref SharedInitialValues[index]);

    /// <summary>Returns the computed initial value of a property when the engine computed it and it does not depend on the element (see <see cref="ComputeInitialValue"/>), else null.</summary>
    public static string? GetCachedInitialValue(StyleEngine engine, CssPropertyEntry property)
        => GetKnownInitialValue(engine, property.DefinitionIndex) is { } value && !ReferenceEquals(value, NotCachedInitialValue) ? value : null;

    /// <summary>The value of <see cref="StyleEngine.InitialValues"/> for a property whose computed initial value may depend on the element (a string that no computation returns).</summary>
    private static readonly string NotCachedInitialValue = new('\0', 1);

    /// <summary>
    /// Computes a value with the computation that is specific to the property, or returns null when the property has none for
    /// the value (see <see cref="ComputeGenericValue"/>).
    /// </summary>
    /// <remarks>
    /// Whether a case computes the value only depends on the property and the value, not on the element: a <c>when</c> clause
    /// only tests the value (the initial values that no case computes are cached, see <see cref="ComputeInitialValue"/>).
    /// </remarks>
    private static string? ComputeSpecific(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var name = property.Name;
        switch (name)
        {
            case "font-size":
                return ComputeFontSize(style, value);
            case "math-depth":
                return ComputeMathDepth(style, property, value, baseUrl);
            case "font-weight":
                return ComputeFontWeight(style, value);
            case "font-width" or "font-stretch":
                return FontWidths.TryGetValue(value, out var width) ? width : ClampPercentage(ComputeGeneric(style, property, value, baseUrl));
            case "font-style":
                return ComputeFontStyle(style, value, baseUrl);
            case "font-size-adjust":
                return ComputeFontSizeAdjust(style, property, value, baseUrl);
            case "grid-row-start" or "grid-row-end" or "grid-column-start" or "grid-column-end":
                return ComputeGridLine(style, property, value, baseUrl);
            case "grid-template-rows" or "grid-template-columns":
            {
                // https://drafts.csswg.org/css-grid-3/#masonry-intrinsic-repeat (tentative): as in the browsers, an intrinsic
                // auto repeat computes to none when the element is not a grid lanes container (csswg-drafts#10915)
                var trackList = ClampNegativeLengthPercentages(ComputeGeneric(style, property, value, baseUrl));
                return CssGrid.HasIntrinsicAutoRepeat(trackList) && style.GetComputedValue("display") is not ("grid-lanes" or "inline-grid-lanes" or "inline grid-lanes") ? "none" : trackList;
            }

            // The specified value of grid-lanes-direction keeps the order of the reversals, its computed value is in the canonical order
            // (WPT css/css-grid/grid-lanes/tentative/parsing/grid-lanes-direction-computed.html)
            case "grid-lanes-direction" when value.Contains("track-reverse fill-reverse", StringComparison.Ordinal):
                return value.Replace("track-reverse fill-reverse", "fill-reverse track-reverse", StringComparison.Ordinal);

            case "grid-auto-rows" or "grid-auto-columns":
                return ClampNegativeLengthPercentages(ComputeGeneric(style, property, value, baseUrl));
            case "font-feature-settings" or "font-variation-settings":
                return ComputeFontSettings(style, property, value, baseUrl);
            case "line-height":
                return ComputeLineHeight(style, value);
            case "display":
                return ComputeDisplay(style, value);
            case "text-emphasis-position":
                return CssPropertyRules.CanonicalizeTextEmphasisPosition(value);
            case "text-emphasis-style":
                return CssPropertyRules.ComputeTextEmphasisStyle(value, horizontal: style.GetComputedValue("writing-mode") == "horizontal-tb");
            case "border-image-outset":
                // https://drafts.csswg.org/css-backgrounds-3/#border-image-outset: the math functions are clamped to non-negative values
                return NegativeLength().Replace(ComputeGeneric(style, property, value, baseUrl), "0px");
            case "box-shadow" or "filter" or "backdrop-filter" when value == "none":
                // (the initial value of most elements, without parsing it)
                return value;
            case "box-shadow":
                return CssPropertyRules.ComputeBoxShadow(ComputeGeneric(style, property, value, baseUrl));
            case "box-shadow-offset":
                return CssPropertyRules.ComputeBoxShadowOffset(ComputeGeneric(style, property, value, baseUrl));
            case "caret-color":
                return CssPropertyRules.ComputeCaretColor(ComputeGeneric(style, property, value, baseUrl));
            case "corner-top-left-shape" or "corner-top-right-shape" or "corner-bottom-right-shape" or "corner-bottom-left-shape"
                or "corner-start-start-shape" or "corner-start-end-shape" or "corner-end-start-shape" or "corner-end-end-shape":
                return CssPropertyRules.ComputeCornerShape(ComputeGeneric(style, property, value, baseUrl));
            case "filter" or "backdrop-filter":
                return CssPropertyRules.ComputeFilter(ComputeGeneric(style, property, value, baseUrl));
            case "animation-timing-function" or "transition-timing-function":
                return CssPropertyRules.ComputeEasing(ComputeGeneric(style, property, value, baseUrl));
            case "animation-range-start" or "animation-range-end" or "timeline-trigger-activation-range-start" or "timeline-trigger-activation-range-end"
                or "timeline-trigger-active-range-start" or "timeline-trigger-active-range-end":
                return CssPropertyRules.ComputeAnimationRange(property, ComputeGeneric(style, property, value, baseUrl));
            case "justify-items" when value == "legacy":
                // https://drafts.csswg.org/css-align-3/#valdef-justify-items-legacy: the legacy keyword alone takes the
                // position of an inherited legacy value, and computes to normal otherwise
                return style.Parent?.GetComputedValue("justify-items") is { } inherited && inherited.StartsWith("legacy ", StringComparison.Ordinal) ? inherited : "normal";
            case "align-content" or "justify-content" or "align-items" or "justify-items" or "align-self" or "justify-self" when value.Contains("flex-", StringComparison.Ordinal):
                // https://drafts.csswg.org/css-align-3/#valdef-self-position-flex-start: flex-start and flex-end compute to
                // flow-start and flow-end (WPT css/css-align/flow-start-and-end-serialization.html)
                return value.Replace("flex-start", "flow-start", StringComparison.Ordinal).Replace("flex-end", "flow-end", StringComparison.Ordinal);
            case "scroll-marker-group" when value is "before" or "after":
                // https://drafts.csswg.org/css-overflow-5/#scroll-marker-group-property: the omitted mode is links
                return value + " links";
            case "overflow-clip-margin-top" or "overflow-clip-margin-right" or "overflow-clip-margin-bottom" or "overflow-clip-margin-left" when value == "0px":
                // (the initial value, without parsing it)
                return value;
            case "overflow-clip-margin-top" or "overflow-clip-margin-right" or "overflow-clip-margin-bottom" or "overflow-clip-margin-left":
                // An explicit padding-box is kept: the box defaults to content-box on the replaced elements (the resolved value omits it)
                return CssPropertyRules.CanonicalizeOverflowClipMargin(ComputeGeneric(style, property, value, baseUrl), keepPaddingBox: true);
            case "touch-action" when value == "pan-x pan-y pinch-zoom":
                // https://w3c.github.io/pointerevents/#the-touch-action-css-property: manipulation is the panning in both axes
                // and the zooming, so the shortest serialization of the same value is manipulation (https://drafts.csswg.org/cssom/#serializing-css-values)
                return "manipulation";
            case "position-area":
                return CssPropertyRules.ComputePositionArea(value);
            case "position-try-fallbacks":
                return CssPropertyRules.ComputePositionTryFallbacks(value);
            case "float":
                return style.GetComputedValue("position") is "absolute" or "fixed" ? "none" : value;
            case "outline-color" when value == "auto":
                // https://drafts.csswg.org/css-ui-4/#outline-color: "When outline-style is auto, outline-color: auto computes to
                // auto and represents the accent color. Otherwise, outline-color: auto computes to currentcolor."
                return style.GetComputedValue("outline-style") == "auto" ? "auto" : "currentcolor";
            case "position":
                // https://drafts.csswg.org/css-position-4/#top-styling: "If its specified position property is not absolute or
                // fixed, it computes to absolute"
                if (value is not ("absolute" or "fixed") && IsInTopLayer(style))
                    return "absolute";

                // https://github.com/WICG/html-in-canvas: the children of a canvas whose content is drawable "are laid out with
                // static positioning", also the ones whose parent is display: contents (the children of its box)
                if (value != "static" && IsChildOfDrawableCanvas(style))
                    return "static";

                return ComputeGenericValue(style, property, value, baseUrl);
            case "border-top-width" or "border-right-width" or "border-bottom-width" or "border-left-width" or "outline-width":
                // https://drafts.csswg.org/css-backgrounds/#border-width: the width is 0 when the style is none or hidden, but
                // this is the used value (see ComputedStyle.GetUsedBorderWidth), not the computed value; the width of outline
                // does not depend on outline-style either (https://drafts.csswg.org/css-ui-4/#outline-width)
                return ComputeLineWidth(style, value);
            case "outline-offset" when value != "inset":
                // https://github.com/w3c/csswg-drafts/issues/12906: snapped as outline-width, a negative offset keeps its sign
                return ComputeLineWidth(style, value, allowNegative: true);
            case "column-rule-width" or "row-rule-width":
                return ComputeRuleWidths(style, property, value);
            case "background-position-x" or "background-position-y" or "mask-position" or "object-position" or "perspective-origin":
            case "offset-position" or "offset-anchor" when value is not ("normal" or "auto"):
                return ComputePosition(style, property, value, baseUrl);
            case "clip-path" or "shape-outside" or "offset-path" when value == "none":
                // (the initial value, without parsing it)
                return value;
            case "clip-path" or "shape-outside" or "offset-path":
            {
                // The logical keywords of the positions and of the lines of shape() are the physical ones of the writing mode
                // of the element (the points of the computed value are offsets from the top left corner)
                var generic = ComputeGeneric(style, property, value, baseUrl);
                if (generic.StartsWith("path(", StringComparison.Ordinal))
                {
                    generic = KeepRelativePathCommands(value, generic);
                }

                return CssPropertyRules.ComputeShapeProperty(name, generic.StartsWith("shape(", StringComparison.Ordinal) ? ResolveLogicalShapeKeywords(style, generic) : generic);
            }
            case "border-shape" when value != "none":
                return CssPropertyRules.ComputeBorderShape(ComputeGeneric(style, property, value, baseUrl));
            case "offset-rotate":
                return CssPropertyRules.ComputeOffsetRotate(ComputeGeneric(style, property, value, baseUrl));
            case "background-size" or "mask-size":
                return CssPropertyRules.ComputeBgSize(ComputeGeneric(style, property, value, baseUrl));
            case "transform-origin":
                return ComputeTransformOrigin(style, property, value, baseUrl);
            case "border-spacing":
                return ComputeBorderSpacing(ClampMathFunctionResult(property, value, ComputeGeneric(style, property, value, baseUrl)));
            case "scale":
                return ComputeScale(style, property, value, baseUrl);
            case "translate":
                return ComputeTranslate(style, property, value, baseUrl);
            case "rotate":
                return ComputeRotate(style, property, value, baseUrl);
            case "writing-mode":
                // https://drafts.csswg.org/css-writing-modes-4/#svg-writing-mode
                return value switch
                {
                    "lr" or "lr-tb" or "rl" or "rl-tb" => "horizontal-tb",
                    "tb" or "tb-rl" => "vertical-rl",
                    _ => value,
                };
            case "text-orientation" when value == "sideways-right":
                return "sideways";
            case "text-combine-upright" when value.StartsWith("digits", StringComparison.Ordinal):
                return ComputeTextCombineUprightDigits(style, property, value, baseUrl);
            case "word-spacing" when value == "normal":
                return "0px";
            case "stroke-width" or "stroke-dashoffset":
            {
                // https://drafts.fxtf.org/fill-stroke/#stroke-width, https://svgwg.org/svg2-draft/painting.html#StrokeDashoffsetProperty:
                // the numbers (and the math functions that resolve to a number) are converted to absolute lengths
                var stroke = ClampMathFunctionResult(property, value, ComputeGeneric(style, property, value, baseUrl));
                return TryParseNumber(stroke, out var strokeNumber) ? FormatPixels(strokeNumber) : stroke;
            }

            case "stroke-dasharray" when value != "none":
                // The dashes are non-negative: a negative result of a math function is clamped to zero
                return ClampNegativeLengthPercentages(ComputeStrokeDasharray(ComputeGeneric(style, property, value, baseUrl)));
            case "text-align-all" or "text-align-last":
                return ComputeTextAlign(style, name, value);
            case "text-fit" when value.Contains(" consistent", StringComparison.Ordinal):
                // The default fitting target is omitted (as Blink, which serializes the computed value in its shortest form)
                return ComputeGeneric(style, property, value, baseUrl).Replace(" consistent", "", StringComparison.Ordinal);
            case "content":
                return value == "normal" && style.PseudoElement is "before" or "after" ? "none" : ComputeGenericValue(style, property, value, baseUrl);
            case "color":
                return ComputeColorProperty(style, property, value);
            case "text-shadow" when value != "none":
                return ComputeTextShadow(style, property, value, baseUrl);
            case "zoom":
                return ComputeZoom(style, value);
            case "contain":
                if (style.PseudoElement == Layout.ScrollControls.MarkerGroup)
                    return ComputeScrollMarkerGroupContain(style, value);

                // https://drafts.csswg.org/css-contain-2/#contain-property: the computed value uses the shorthand keywords, as in
                // the browsers (https://drafts.csswg.org/cssom/#serializing-css-values: the shortest serialization)
                return value switch
                {
                    "layout style paint" => "content",
                    "size layout style paint" => "strict",
                    _ => ComputeGenericValue(style, property, value, baseUrl),
                };
            case "contain-intrinsic-width" or "contain-intrinsic-height":
                // https://github.com/w3c/csswg-drafts/issues/8407: content-visibility: auto makes contain-intrinsic-size gain the
                // auto keyword, so that the element remembers its size (as in the browsers)
                return !value.StartsWith("auto", StringComparison.Ordinal) && style.GetComputedValue("content-visibility") == "auto"
                    ? "auto " + ComputeGeneric(style, property, value, baseUrl)
                    : ComputeGenericValue(style, property, value, baseUrl);
            // https://drafts.csswg.org/css-size-adjust/#propdef-text-size-adjust: none disables the inflation, as 100% does
            // (WPT css/css-size-adjust/parsing/text-size-adjust-computed.html)
            case "text-size-adjust" when value == "none":
                return "100%";

            // https://drafts.csswg.org/css-link-params-1/#link-param-prop: "Computed value: as specified" (a typed value is
            // resolved when the parameters are passed to a resource: param(--a <color>: currentcolor) keeps currentcolor)
            case "link-parameters":
                return value;
            case "hyphenate-limit-chars":
                return ComputeHyphenateLimitChars(style, property, value, baseUrl);
            case "dynamic-range-limit" when value.Contains('(', StringComparison.Ordinal):
                return CssPropertyRules.ComputeDynamicRangeLimit(ComputeGeneric(style, property, value, baseUrl));
        }

        if (OpacityProperties.Contains(name))
            return ComputeOpacity(style, value);

        return null;
    }

    /// <summary>Computes a value of a property that has no specific computation for it (see <see cref="ComputeSpecific"/>).</summary>
    private static string ComputeGenericValue(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        // The values that do not depend on the element (e.g. 0px, a color, an absolute length) are computed once per style engine
        // (a keyword is its own computed value: it is not worth a lookup, unless it may be a color, which is parsed: e.g. the
        // none of the image properties, whose grammar has the colors of the gradients)
        if (IsLowercaseIdentifier(value) && !HasColorType(property))
            return ComputeGenericProperty(style, property, value, baseUrl, hasColors: false);

        if (s_keepsInfiniteCalculations)
            return ComputeGenericProperty(style, property, value, baseUrl);

        var engine = style.Engine;
        if (engine.ContextFreeValues.TryGetValue(property, value, baseUrl, out var memoized))
            return memoized;

        var contextReads = engine.ComputationContextReads;
        var result = ComputeGenericProperty(style, property, value, baseUrl);
        if (engine.ComputationContextReads == contextReads)
        {
            engine.ContextFreeValues.Add(property, value, baseUrl, result);
        }

        return result;
    }

    /// <summary>Computes a value of a property that has no specific computation: the generic computation, clamped to the range of the property.</summary>
    /// <summary>
    /// The path() of clip-path, shape-outside and offset-path keeps its relative commands, as in the browsers (WPT
    /// css/css-shapes/shape-functions/path-function-computed.html; the path data of the d property is converted to absolute
    /// commands, https://svgwg.org/svg2-draft/paths.html#TheDProperty, and so is the resolved value of shape-outside, see
    /// <see cref="ComputedStyle.GetResolvedValue(string)"/>). The relative commands are needed by the interpolation of a path()
    /// with a shape(), whose <c>by</c> commands are not interpolated with the <c>to</c> commands
    /// (https://drafts.csswg.org/css-shapes-2/#interpolating-shape; WPT css/css-shapes/animation/shape-outside-shape-interpolation.html).
    /// </summary>
    private static string KeepRelativePathCommands(string specified, string computed)
    {
        var function = CssParser.ParseListOfComponentValues(specified).OfType<CssFunction>().FirstOrDefault(candidate => InfraAscii.EqualsIgnoreAsciiCase(candidate.Name, "path"));
        if (function is null || CssPath.Serialize(function, absolute: false) is not { } path
            || CssParser.ParseListOfComponentValues(computed) is not [CssFunction computedFunction, .. var rest] || !InfraAscii.EqualsIgnoreAsciiCase(computedFunction.Name, "path"))
        {
            return computed;
        }

        return path + CssSerializer.SerializeValue(rest, property: null);
    }

    private static string ComputeGenericProperty(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl, bool? hasColors = null)
    {
        var name = property.Name;
        var result = ClampMathFunctionResult(property, value, ComputeGeneric(style, property, value, baseUrl, hasColors));
        if (IntegerProperties.Contains(name) && TryParseNumber(result, out var number))
            return SerializeNumber(Math.Floor(number + 0.5));

        // https://drafts.csswg.org/css-inline-3/#sizing-drop-initials: <number> <integer>; the sink is rounded to the nearest
        // integer (https://drafts.csswg.org/css-values-4/#calc-type-checking)
        if (name == "initial-letter" && result.IndexOf(' ', StringComparison.Ordinal) is > 0 and var separator && TryParseNumber(result[(separator + 1)..], out var sink))
            return string.Concat(result.AsSpan(0, separator + 1), SerializeNumber(Math.Floor(sink + 0.5)));

        return result;
    }

    /// <summary>
    /// hyphenate-limit-chars (https://drafts.csswg.org/css-text-4/#hyphenate-limit-chars-property): the math functions are rounded to
    /// the nearest integer (https://drafts.csswg.org/css-values-4/#calc-type-checking), then the value has its shortest form.
    /// </summary>
    private static string ComputeHyphenateLimitChars(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var values = new List<string>(3);
        foreach (var part in ComputeGeneric(style, property, value, baseUrl).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            values.Add(TryParseNumber(part, out var number) ? SerializeNumber(Math.Max(0, Math.Floor(number + 0.5))) : part);
        }

        return CssPropertyRules.CanonicalizeHyphenateLimitChars(values);
    }

    /// <summary>
    /// The result of a math function is clamped to the range allowed by the property (https://drafts.csswg.org/css-values-4/#calc-range),
    /// e.g. flex-shrink: calc(-1) computes to 0 and column-count: calc(0) to 1. Only a value whose components are single numbers,
    /// percentages or dimensions is clamped (each math function separately, e.g. the two lengths of border-spacing).
    /// </summary>
    private static string ClampMathFunctionResult(CssPropertyDefinition property, string value, string computed)
    {
        if (!value.Contains('(', StringComparison.Ordinal) || CssPropertyRegistry.GetGrammar(property) is not { } grammar)
            return computed;

        // Only a component that is a math function is clamped: most values with a function have none (url(), rgb(), var()...),
        // and the computed value is not parsed for them
        var specified = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        if (!specified.Exists(static component => component is CssFunction function && CssCalc.IsMathFunction(function.Name)))
            return computed;

        var components = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(computed));
        var parts = SplitComponents(computed);
        if (specified.Count == 0 || specified.Count != components.Count || parts.Length != components.Count)
            return computed;

        var changed = false;
        for (var i = 0; i < components.Count; i++)
        {
            if (components[i] is not CssPreservedToken { Type: CssTokenType.Number or CssTokenType.Percentage or CssTokenType.Dimension } token)
                return computed;

            if (specified[i] is not CssFunction function || !CssCalc.IsMathFunction(function.Name) || FindRange(grammar, token.Token, depth: 0) is not { } range)
                continue;

            var clamped = Math.Clamp(token.NumericValue, range.Min ?? double.NegativeInfinity, range.Max ?? double.PositiveInfinity);
            if (clamped == token.NumericValue)
                continue;

            changed = true;
            parts[i] = SerializeNumber(clamped) + token.Type switch
            {
                CssTokenType.Percentage => "%",
                CssTokenType.Dimension => token.Value,
                _ => "",
            };
        }

        if (!changed)
            return computed;

        return parts.Length == 1 ? parts[0] : string.Join(' ', parts);
    }

    private static (double? Min, double? Max)? FindRange(GrammarNode node, CssToken token, int depth)
    {
        if (depth > 16)
            return null;

        switch (node)
        {
            case GroupNode group:
                foreach (var child in group.Children)
                {
                    if (FindRange(child, token, depth + 1) is { } range)
                        return range;
                }

                return null;

            case TypeNode { IsProperty: true } propertyReference:
                return CssPropertyRegistry.Get(propertyReference.Name) is { } referenced && CssPropertyRegistry.GetGrammar(referenced) is { } referencedGrammar ? FindRange(referencedGrammar, token, depth + 1) : null;

            case TypeNode type:
            {
                var accepts = token.Type switch
                {
                    CssTokenType.Number => type.Name is "number" or "integer",
                    CssTokenType.Percentage => type.Name is "percentage" || type.Name.EndsWith("-percentage", StringComparison.Ordinal),
                    _ => GetDimensionType(InfraAscii.ToAsciiLowercase(token.Value)) is { } dimensionType && (type.Name == dimensionType || type.Name == dimensionType + "-percentage"),
                };

                if (accepts)
                    return type.RangeMin is null && type.RangeMax is null ? null : (type.RangeMin, type.RangeMax);

                if (type.Name.EndsWith("()", StringComparison.Ordinal) || CssPropertyRegistry.GetTypeGrammar("<" + type.Name + ">") is not { } typeGrammar)
                    return null;

                return FindRange(typeGrammar, token, depth + 1);
            }

            default:
                return null;
        }
    }

    /// <summary>Returns the type of a canonical unit of the computed values (px, deg, s, hz, dppx, fr).</summary>
    private static string? GetDimensionType(string unit) => unit switch
    {
        "px" => "length",
        "deg" => "angle",
        "s" => "time",
        "hz" => "frequency",
        "dppx" => "resolution",
        "fr" => "flex",
        _ => null,
    };

    // ----------------------------------------------------------------------------------------------------------------
    // Generic computation
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Computes the lengths, angles, times, colors, URLs and math functions of a value. The font-relative lengths refer to the font
    /// of the parent in the font properties, or when <c>fontSizeContext</c> is true. Without a property, the percentages of the
    /// math functions are resolved, unless <c>percentageUnit</c> is the unit they stand for when they are resolved at used time.
    /// </summary>
    public static string ComputeGeneric(ComputedStyle style, CssPropertyDefinition? property, string value, string? baseUrl, bool? hasColors = null, bool fontSizeContext = false, string? percentageUnit = null)
    {
        // Most values are a keyword (e.g. block, none, auto): an identifier in lowercase is its own computed value, unless it
        // is a color, or a family name of font-family (serialized as a family name)
        if (property is not null && IsLowercaseIdentifier(value) && !(hasColors ?? HasColorType(property)) && property.Name != "font-family")
            return value;

        var values = CssParser.ParseListOfComponentValues(value);

        // An identifier is a counter style name, not a color keyword (the grammar has colors: the gradients of symbols())
        if (property?.Name == "list-style-type" && CssPropertyRules.CanonicalizeLonghand(property, ValueMatcher.RemoveWhitespace(values)) is { } counterStyleName)
            return counterStyleName;

        // The font-relative lengths of the font properties refer to the font of the parent (https://drafts.csswg.org/css-values-4/#font-relative-lengths)
        var context = new ComputationContext(style, hasColors ?? (property is not null && HasColorType(property)), baseUrl)
        {
            PercentageUnit = property is null ? percentageUnit : GetPercentageUnit(property),
            FontSizeContext = fontSizeContext || (property is not null && property.Name.StartsWith("font-", StringComparison.Ordinal)),
        };
        var transformed = Transform(values, context);
        return ComputeGradients(CssSerializer.SerializeValue(transformed, property));
    }

    /// <summary>Returns whether a longhand accepts the anchor functions (https://drafts.csswg.org/css-anchor-position-1/#anchor-pos, https://drafts.csswg.org/css-anchor-position-1/#anchor-size-fn): the insets, the margins and the sizes.</summary>
    internal static bool IsAnchorFunctionProperty(string name) => name is "top" or "right" or "bottom" or "left" or "margin-top" or "margin-right" or "margin-bottom" or "margin-left"
        or "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height";

    /// <summary>Returns whether the value is a single identifier of ASCII lowercase letters, digits and hyphens, starting with a letter.</summary>
    private static bool IsLowercaseIdentifier(string value)
    {
        if (value.Length == 0 || !char.IsAsciiLetterLower(value[0]))
            return false;

        foreach (var c in value)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
                return false;
        }

        return true;
    }

    private sealed class ComputationContext(ComputedStyle style, bool hasColors, string? baseUrl)
    {
        /// <summary>The style the value is computed for: reading it makes the result depend on the element (see <see cref="StyleEngine.ComputationContextReads"/>).</summary>
        public ComputedStyle Style
        {
            get
            {
                style.Engine.ComputationContextReads++;
                return style;
            }
        }

        /// <summary>The style the value is computed for, passed to a computation whose result does not depend on it (see <see cref="IsContextFreeColor"/>).</summary>
        public ComputedStyle UntrackedStyle => style;

        public bool HasColors { get; } = hasColors;

        public string? BaseUrl { get; } = baseUrl;

        /// <summary>Whether the font-relative units are relative to the parent (font-size) and lh to the parent line height (font-size, line-height).</summary>
        public bool FontSizeContext { get; init; }

        public bool LineHeightContext { get; init; }

        /// <summary>The unit the percentages of the math functions stand for when they are resolved at used time (e.g. "px" for a &lt;length-percentage&gt;), or null.</summary>
        public string? PercentageUnit { get; init; }
    }

    private static List<CssComponentValue> Transform(List<CssComponentValue> values, ComputationContext context)
    {
        var result = new List<CssComponentValue>(values.Count);
        foreach (var value in values)
        {
            result.Add(Transform(value, context));
        }

        return result;
    }

    private static CssComponentValue TransformOnNewStack(CssComponentValue value, ComputationContext context) => CssSerializer.RunOnNewStack(() => Transform(value, context));

    private static CssComponentValue Transform(CssComponentValue value, ComputationContext context)
    {
        // The arguments of the functions are computed by recursion
        if (value is not CssPreservedToken && !StackGuard.HasSufficientStack)
            return TransformOnNewStack(value, context);

        switch (value)
        {
            case CssPreservedToken { Token: var token } preserved:
                switch (token.Type)
                {
                    case CssTokenType.Dimension:
                        if (ConvertDimension(token.NumericValue, InfraAscii.ToAsciiLowercase(token.Value), context) is { } converted)
                            return Dimension(converted.Value, converted.Unit);

                        return preserved;

                    case CssTokenType.Ident or CssTokenType.Hash when context.HasColors:
                        return ComputeColor(value, IsContextFreeColor(value) ? context.UntrackedStyle : context.Style, isColorProperty: false) is { } color ? Raw(color) : preserved;

                    case CssTokenType.Url:
                        return Raw(CssSerializer.SerializeUrl(ResolveUrl(token.Value, context)));

                    default:
                        return preserved;
                }

            case CssFunction function:
            {
                var name = InfraAscii.ToAsciiLowercase(function.Name);
                if (CssCalc.IsMathFunction(name))
                {
                    if (CssCalc.Evaluate(function, CreateCalcContext(context, GetPercentageUnit(function) ?? context.PercentageUnit)) is { } result)
                        return Raw(SerializeComputedCalculation(result));
                }
                else if (CssCalc.GetAnchorFunction(name) is not null)
                {
                    // https://drafts.csswg.org/css-anchor-position-1/#anchor-pos: the function is kept (its fallback is computed)
                    return Raw(SerializeAnchorFunction(function, context));
                }
                else if (name is "sibling-index" or "sibling-count" && ValueMatcher.IsEmptyOrWhitespace(function.Value))
                {
                    // https://drafts.csswg.org/css-values-5/#tree-counting
                    return Raw(SerializeNumber(ResolveTreeCountingFunction(name, context.Style.Element) ?? 1));
                }
                else if (ValueMatcher.IsTreeCountingFunction(function))
                {
                    // https://drafts.csswg.org/css-values-5/#tree-counting: an integer
                    if (ResolveTreeCountingFunction(name, context.Style.Element) is { } count)
                        return Raw(SerializeNumber(count));
                }
                else if (name == "light-dark" && SplitArguments(function.Value) is [[var light], [var dark]])
                {
                    // https://drafts.csswg.org/css-color-5/#light-dark: computes to the color or image of the used color scheme (also
                    // when the color cannot be resolved yet, e.g. currentcolor in a relative color), and none to image(transparent)
                    var selected = GetUsedColorScheme(context.Style) == "dark" ? dark : light;
                    return selected is CssPreservedToken { Type: CssTokenType.Ident } none && none.IsIdent("none") ? Raw("image(rgba(0, 0, 0, 0))") : Transform(selected, context);
                }
                else if (context.HasColors && IsColorFunction(name))
                {
                    if (ComputeColor(function, IsContextFreeColor(function) ? context.UntrackedStyle : context.Style, isColorProperty: false) is { } color)
                        return Raw(color);
                }
                else if (name == "path")
                {
                    // https://svgwg.org/svg2-draft/paths.html#TheDProperty: the path data is converted to absolute commands
                    if (CssPath.Serialize(function, absolute: true) is { } path)
                        return Raw(path);
                }
                else if (name is "url" or "src" && ValueMatcher.RemoveWhitespace(function.Value) is [CssPreservedToken { Type: CssTokenType.String } url])
                {
                    // The computed src() is serialized as a url() (https://drafts.csswg.org/cssom/#serialize-a-url)
                    return Raw(CssSerializer.SerializeUrl(ResolveUrl(url.Value, context)));
                }
                else if (name is "url" or "src" && ValueMatcher.RemoveWhitespace(function.Value) is [CssPreservedToken { Type: CssTokenType.String } modifiedUrl, .. var urlModifiers] && CssUrlModifiers.Canonicalize(urlModifiers) is { } modifiers)
                {
                    // https://drafts.csswg.org/css-values-5/#request-url-modifiers
                    return Raw(CssUrlModifiers.Serialize("url", ResolveUrl(modifiedUrl.Value, context), modifiers));
                }
                else if (name is "image-set" or "-webkit-image-set" && ComputeImageSet(function, context) is { } imageSet)
                {
                    return Raw(imageSet);
                }

                else if (name == "image" && function.Value.Exists(argument => argument is CssPreservedToken { Type: CssTokenType.String }))
                {
                    // https://drafts.csswg.org/css-images-5/#image-notation: the string of image() is a URL, resolved as the one of
                    // url() (WPT css/css-values/attr-security.html)
                    var image = new CssFunction(function.Name);
                    foreach (var argument in function.Value)
                    {
                        image.Value.Add(argument is CssPreservedToken { Type: CssTokenType.String } source ? Raw(CssSerializer.SerializeUrl(ResolveUrl(source.Value, context))) : Transform(argument, context));
                    }

                    return image;
                }
                else if (name == "cross-fade" && ComputeCrossFade(function, context) is { } crossFade)
                {
                    return Raw(crossFade);
                }
                else if (name is "radial-gradient" or "repeating-radial-gradient" or "conic-gradient" or "repeating-conic-gradient" && context.PercentageUnit is null)
                {
                    return ComputeGradientFunction(function, context);
                }
                else if (name is "counter" or "counters" or "target-counter" or "target-counters")
                {
                    // https://drafts.csswg.org/css-lists-3/#counter-functions: the identifiers are the names of the counter and of
                    // the counter style, not color keywords
                    var counter = new CssFunction(function.Name);
                    foreach (var argument in function.Value)
                    {
                        counter.Value.Add(argument is CssPreservedToken { Type: CssTokenType.Ident } ? argument : Transform(argument, context));
                    }

                    return counter;
                }
                else if (name == "paint")
                {
                    // https://drafts.css-houdini.org/css-paint-api-1/#paint-notation: the name of the paint is an identifier
                    // (not a color keyword), and the arguments are computed with the grammar of the paint class when the
                    // image is drawn
                    return function;
                }

                var copy = new CssFunction(function.Name);
                copy.Value.AddRange(Transform(function.Value, context));
                return copy;
            }

            case CssSimpleBlock block:
            {
                var copy = new CssSimpleBlock(block.AssociatedToken);
                copy.Value.AddRange(Transform(block.Value, context));
                return copy;
            }

            default:
                return value;
        }
    }

    /// <summary>
    /// Computes the arguments of a radial or conic gradient: the percentages of the size and position of the gradient (its first
    /// argument, before the color stops) are resolved against the gradient box at used-value time, like a &lt;length-percentage&gt;,
    /// and the percentages of the color stops against the gradient line (a &lt;length-percentage&gt;) or a full turn (an
    /// &lt;angle-percentage&gt; of a conic gradient). E.g. random(33%, 1%) is kept with a fixed base value: WPT
    /// css/css-values/random-computed.tentative.html.
    /// </summary>
    private static CssFunction ComputeGradientFunction(CssFunction function, ComputationContext context)
    {
        var copy = new CssFunction(function.Name);
        var stopContext = CreatePercentageContext(context, function.Name.Contains("conic", StringComparison.OrdinalIgnoreCase) ? "deg" : "px");
        var preludeLength = function.Value.FindIndex(value => value is CssPreservedToken { Type: CssTokenType.Comma });
        if (preludeLength < 0 || !IsGradientPrelude(function.Value.GetRange(0, preludeLength)))
        {
            copy.Value.AddRange(Transform(function.Value, stopContext));
            return copy;
        }

        copy.Value.AddRange(Transform(function.Value.GetRange(0, preludeLength), CreatePercentageContext(context, "px")));
        copy.Value.AddRange(Transform(function.Value.GetRange(preludeLength, function.Value.Count - preludeLength), stopContext));
        return copy;

        static ComputationContext CreatePercentageContext(ComputationContext context, string percentageUnit) => new(context.UntrackedStyle, context.HasColors, context.BaseUrl)
        {
            FontSizeContext = context.FontSizeContext,
            LineHeightContext = context.LineHeightContext,
            PercentageUnit = percentageUnit,
        };
    }

    /// <summary>Returns whether the first argument of a radial or conic gradient is its shape, size, position or color space, not a color stop.</summary>
    private static bool IsGradientPrelude(List<CssComponentValue> values)
    {
        var hasValue = false;
        foreach (var value in values)
        {
            switch (value)
            {
                case CssPreservedToken { Type: CssTokenType.Whitespace }:
                    continue;
                case CssPreservedToken { Type: CssTokenType.Ident } ident when ident.IsIdent("at") || ident.IsIdent("from") || ident.IsIdent("in")
                    || ident.IsIdent("circle") || ident.IsIdent("ellipse") || ident.IsIdent("closest-side") || ident.IsIdent("closest-corner")
                    || ident.IsIdent("farthest-side") || ident.IsIdent("farthest-corner"):
                    return true;
                case CssPreservedToken { Type: CssTokenType.Number or CssTokenType.Percentage or CssTokenType.Dimension }:
                case CssFunction math when CssCalc.IsMathFunction(InfraAscii.ToAsciiLowercase(math.Name)):
                    hasValue = true;
                    break;
                default:
                    return false;
            }
        }

        // A size without keyword (e.g. radial-gradient(10px 20%, red, blue))
        return hasValue;
    }

    [ThreadStatic]
    private static bool s_keepsInfiniteCalculations;

    /// <summary>
    /// Whether the infinite results of the calculations are kept (e.g. calc(infinity * 1px)) instead of being clamped to the largest
    /// finite values: the values of the keyframes of the animations are interpolated before they are clamped, as in the browsers
    /// (WPT css/css-values/animations/calc-interpolation.html). The values computed while it is set are not memoized.
    /// </summary>
    internal static bool KeepsInfiniteCalculations
    {
        get => s_keepsInfiniteCalculations;
        set => s_keepsInfiniteCalculations = value;
    }

    /// <summary>
    /// Serializes the result of a top-level calculation (https://drafts.csswg.org/css-values-4/#calc-ieee): NaN computes to
    /// zero and the infinite values to the largest finite values (of a single-precision number, as in the browsers).
    /// </summary>
    private static string SerializeComputedCalculation(CssCalcValue result)
    {
        // The values of the keyframes of an animation are interpolated before they are clamped (calc(infinity * 1px) stays infinite)
        if (s_keepsInfiniteCalculations && result.IsNumeric && double.IsInfinity(result.Value) && result.Unit.Length > 0)
            return result.Serialize();

        // A zero dimension added to a percentage is not kept in the computed value, as in the browsers (calc(10% + 0px) is 10%: WPT
        // css/css-flexbox/parsing/flex-basis-computed.html)
        if (result.Root is CssCalcSumNode { Children: [CssCalcNumericNode first, CssCalcNumericNode second] }
            && (first.Unit == "%") != (second.Unit == "%") && (first.Unit == "%" ? second : first) is { Value: 0, Unit.Length: > 0 }
            && (first.Unit == "%" ? first : second) is var percentage && double.IsFinite(percentage.Value))
        {
            return CssSerializer.SerializeNumber(percentage.Value) + "%";
        }

        if (!result.IsNumeric || double.IsFinite(result.Value))
            return result.Serialize();

        if (double.IsNaN(result.Value))
            return "0" + (result.Unit == "%" ? result.TypeUnit : result.Unit);

        return SerializeNumber(result.Value > 0 ? float.MaxValue : float.MinValue) + result.Unit;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-images-4/#image-set-notation: each option of image-set() computes to its image (a
    /// &lt;string&gt; is a url()), its resolution in dppx (1dppx when it is omitted) and its type.
    /// </summary>
    private static string? ComputeImageSet(CssFunction function, ComputationContext context)
    {
        var options = new List<string>();
        foreach (var option in SplitArguments(function.Value))
        {
            if (option.Count == 0 || option.Count > 3)
                return null;

            var image = option[0] is CssPreservedToken { Type: CssTokenType.String } url
                ? CssSerializer.SerializeUrl(ResolveUrl(url.Value, context))
                : CssSerializer.SerializeValue([Transform(option[0], context)], property: null);
            string? resolution = null;
            string? type = null;
            foreach (var value in option.Skip(1))
            {
                if (value is CssFunction { Name: var name } && InfraAscii.EqualsIgnoreAsciiCase(name, "type"))
                {
                    type = CssSerializer.SerializeValue([value], property: null);
                }
                else
                {
                    // A resolution is not negative (the result of a calculation is clamped)
                    resolution = CssSerializer.SerializeValue([Transform(value, context)], property: null);
                    if (resolution.StartsWith('-', StringComparison.Ordinal))
                    {
                        resolution = "0" + resolution.TrimStart("-.0123456789e+".ToCharArray());
                    }
                }
            }

            options.Add(image + " " + (resolution ?? "1dppx") + (type is null ? "" : " " + type));
        }

        return "image-set(" + string.Join(", ", options) + ")";
    }

    /// <summary>
    /// https://drafts.csswg.org/css-images-4/#cross-fade-function: each image of cross-fade() computes to its computed image
    /// or color followed by its percentage, which is clamped to [0%, 100%].
    /// </summary>
    private static string? ComputeCrossFade(CssFunction function, ComputationContext context)
    {
        // The legacy syntax (two images and the amount of the second one) is computed as is
        var arguments = SplitArguments(function.Value);
        if (arguments is [_, _, [CssPreservedToken { Type: CssTokenType.Number or CssTokenType.Percentage }]])
            return null;

        var images = new List<string>();
        foreach (var argument in arguments)
        {
            string? image = null;
            string? percentage = null;
            foreach (var value in argument)
            {
                var computed = CssSerializer.SerializeValue([Transform(value, context)], property: null);
                var isPercentage = value is CssPreservedToken { Type: CssTokenType.Percentage } || (value is CssFunction math && CssCalc.IsMathFunction(math.Name));
                if (isPercentage && computed.EndsWith('%', StringComparison.Ordinal) && double.TryParse(computed.AsSpan(0, computed.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    percentage = SerializeNumber(Math.Clamp(number, 0, 100)) + "%";
                }
                else if (image is null)
                {
                    image = computed;
                }
                else
                {
                    return null;
                }
            }

            if (image is null)
                return null;

            images.Add(percentage is null ? image : image + " " + percentage);
        }

        return "cross-fade(" + string.Join(", ", images) + ")";
    }

    /// <summary>A token serialized as is.</summary>
    private static CssPreservedToken Raw(string text) => new(new CssToken { Type = CssTokenType.Delim, Value = text });

    private static CssPreservedToken Dimension(double value, string unit) => new(new CssToken { Type = CssTokenType.Dimension, NumericValue = value, Value = unit });

    private static string ResolveUrl(string url, ComputationContext context)
    {
        // A fragment-only URL is not resolved (https://drafts.csswg.org/css-values-4/#local-urls)
        if (url.Length == 0 || url[0] == '#')
            return url;

        var baseUrl = context.BaseUrl ?? context.Style.Engine.Document.DocumentBaseUrl.Serialize();
        return Url.Parse(url, baseUrl)?.Href ?? url;
    }

    private static readonly ConcurrentDictionary<string, string?> PercentageUnits = new(StringComparer.Ordinal);

    /// <summary>
    /// The unit the percentages of the math functions of a property stand for when they are resolved at used time: "px" when the
    /// property accepts a &lt;length-percentage&gt; (e.g. min(10%, 20%) cannot be simplified, the basis may be negative), or null.
    /// </summary>
    internal static string? GetPercentageUnit(CssPropertyDefinition property) => PercentageUnits.GetOrAdd(property.Name, static (_, property) =>
        CssPropertyRegistry.GetGrammar(property) is { } grammar && ContainsTypeOutsideFunctions(grammar, "length-percentage", new HashSet<string>(StringComparer.Ordinal)) ? "px" : null, property);

    private static bool ContainsTypeOutsideFunctions(GrammarNode node, string typeName, HashSet<string> visited)
    {
        switch (node)
        {
            case GroupNode group:
                foreach (var child in group.Children)
                {
                    if (ContainsTypeOutsideFunctions(child, typeName, visited))
                        return true;
                }

                return false;

            case TypeNode type when !type.Name.EndsWith("()", StringComparison.Ordinal):
            {
                if (!type.IsProperty && type.Name == typeName)
                    return true;

                if (!visited.Add(type.IsProperty ? "'" + type.Name : type.Name))
                    return false;

                var grammar = type.IsProperty
                    ? CssPropertyRegistry.Get(type.Name) is { } property ? CssPropertyRegistry.GetGrammar(property) : null
                    : CssPropertyRegistry.GetTypeGrammar("<" + type.Name + ">");
                return grammar is not null && ContainsTypeOutsideFunctions(grammar, typeName, visited);
            }

            default:
                return false;
        }
    }

    /// <summary>The unit the percentages of a math function stand for (the unit of the other dimensions), used for type checking.</summary>
    private static string? GetPercentageUnit(CssFunction function)
    {
        foreach (var value in function.Value)
        {
            switch (value)
            {
                case CssPreservedToken { Type: CssTokenType.Dimension } dimension:
                    return GetUnitCategory(InfraAscii.ToAsciiLowercase(dimension.Value)) ?? "px";
                case CssFunction nested when GetPercentageUnit(nested) is { } unit:
                    return unit;
                case CssSimpleBlock block:
                    var inner = new CssFunction("calc");
                    inner.Value.AddRange(block.Value);
                    if (GetPercentageUnit(inner) is { } blockUnit)
                        return blockUnit;

                    break;
            }
        }

        return null;
    }

    private static CssCalcContext CreateCalcContext(ComputationContext context, string? percentageUnit, (double Value, string Unit)? percentageBasis = null) => new()
    {
        ResolveDimension = (value, unit) => ResolveRelativeUnit(value, unit, context),
        PercentageUnit = percentageUnit,
        PercentageBasis = percentageBasis,
        ResolveTreeCountingFunction = name => ResolveTreeCountingFunction(name, context.Style.Element),
        ResolveRandomBaseValue = sharing => context.Style.Engine.GetRandomBaseValue(sharing, context.Style.Element, context.Style.PseudoElement),
        AnchorFunctions = CssAnchorFunctions.Anchor | CssAnchorFunctions.AnchorSize,
        SerializeAnchorFunction = function => SerializeAnchorFunction(function, context),
    };

    /// <summary>
    /// Serializes an anchor function of a computed value (https://drafts.csswg.org/css-anchor-position-1/#anchor-pos): it is kept, with
    /// its fallback and the math function of its &lt;anchor-side&gt; (a &lt;percentage&gt;, e.g. with a tree counting function) computed.
    /// </summary>
    private static string SerializeAnchorFunction(CssFunction function, ComputationContext context)
    {
        var sideContext = new ComputationContext(context.Style, context.HasColors, context.BaseUrl);
        return CssAnchorFunction.Serialize(
            function,
            fallback => CssSerializer.SerializeValue([Transform(fallback, context)], property: null),
            side => CssSerializer.SerializeValue([Transform(side, sideContext)], property: null));
    }

    /// <summary>https://drafts.csswg.org/css-values-5/#tree-counting: the index of the element among its siblings (from 1), or the number of siblings.</summary>
    private static double? ResolveTreeCountingFunction(string name, Element element)
    {
        // The indexes of the children are cached in the elements, so that the elements of a long list of siblings are not
        // counted for each of them
        var (index, count) = SelectorMatcher.GetElementIndexAndCount(element);
        return name == "sibling-index" ? index + 1 : count;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Units (https://drafts.csswg.org/css-values-4/#lengths)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Returns the canonical unit of the category of a unit (px, deg, s, hz, dppx), or null when the unit is unknown.</summary>
    private static string? GetUnitCategory(string unit) => unit switch
    {
        "deg" or "grad" or "rad" or "turn" => "deg",
        "s" or "ms" => "s",
        "hz" or "khz" => "hz",
        "dppx" or "x" or "dpi" or "dpcm" => "dppx",
        "fr" => "fr",
        _ => IsLengthUnit(unit) ? "px" : null,
    };

    private static bool IsLengthUnit(string unit) => unit is "px" or "cm" or "mm" or "q" or "in" or "pt" or "pc"
        or "em" or "rem" or "ex" or "rex" or "ch" or "rch" or "cap" or "rcap" or "ic" or "ric" or "lh" or "rlh"
        or "vw" or "vh" or "vi" or "vb" or "vmin" or "vmax" or "svw" or "svh" or "svi" or "svb" or "svmin" or "svmax"
        or "lvw" or "lvh" or "lvi" or "lvb" or "lvmin" or "lvmax" or "dvw" or "dvh" or "dvi" or "dvb" or "dvmin" or "dvmax"
        or "cqw" or "cqh" or "cqi" or "cqb" or "cqmin" or "cqmax";

    /// <summary>Converts a dimension to its canonical unit (px, deg, s, hz, dppx); returns null when the unit is unknown.</summary>
    private static (double Value, string Unit)? ConvertDimension(double value, string unit, ComputationContext context)
    {
        return unit switch
        {
            "px" => (value, "px"),
            "cm" => (value * 96 / 2.54, "px"),
            "mm" => (value * 96 / 25.4, "px"),
            "q" => (value * 96 / 101.6, "px"),
            "in" => (value * 96, "px"),
            "pt" => (value * 4 / 3, "px"),
            "pc" => (value * 16, "px"),
            "deg" => (value, "deg"),
            "grad" => (value * 0.9, "deg"),
            "rad" => (value * 180 / Math.PI, "deg"),
            "turn" => (value * 360, "deg"),
            "s" => (value, "s"),
            "ms" => (value / 1000, "s"),
            "hz" => (value, "hz"),
            "khz" => (value * 1000, "hz"),
            "dppx" or "x" => (value, "dppx"),
            "dpi" => (value / 96, "dppx"),
            "dpcm" => (value * 2.54 / 96, "dppx"),
            _ => ResolveRelativeUnit(value, unit, context),
        };
    }

    /// <summary>Resolves a relative length (font-relative, viewport-relative or container-relative) to px.</summary>
    private static (double Value, string Unit)? ResolveRelativeUnit(double value, string unit, ComputationContext context)
    {
        var style = context.Style;
        var environment = style.Environment;

        // The font size is only computed when it is used (e.g. font-size: var(--x) with a registered --x: 2rem does not depend on it)
        double FontSize() => context.FontSizeContext ? style.ParentFontSize : style.FontSize;
        bool IsVertical() => style.GetComputedValue("writing-mode") is not "horizontal-tb";

        // https://drafts.csswg.org/css-values-4/#font-relative-lengths: the font properties use the font metrics of the parent
        // (the initial values of the font properties for the root element)
        double FontUnit(FontRelativeUnit fontUnit)
        {
            var fontStyle = context.FontSizeContext ? style.Parent : style;
            return fontStyle is not null ? fontStyle.GetFontRelativeLength(fontUnit) : ComputedStyle.GetInitialFontRelativeLength(style.Engine, fontUnit);
        }

        double RootFontUnit(FontRelativeUnit fontUnit)
        {
            var root = style.RootStyle ?? (style.IsRoot && !context.FontSizeContext ? style : null);
            return root is not null ? root.GetFontRelativeLength(fontUnit) : ComputedStyle.GetInitialFontRelativeLength(style.Engine, fontUnit);
        }

        // The container query length units of the inline and block axes use the writing mode of the element
        double ContainerUnit(ContainerUnitAxis axis)
        {
            var horizontal = axis switch
            {
                ContainerUnitAxis.Width => true,
                ContainerUnitAxis.Height => false,
                ContainerUnitAxis.Inline => !IsVertical(),
                _ => IsVertical(),
            };

            return ContainerQueries.GetContainerSize(style, horizontal) ?? (horizontal ? ViewportWidth() : ViewportHeight());
        }

        // https://drafts.csswg.org/css-values-4/#viewport-relative-lengths: the viewport without the scrollbar gutters of the
        // root scroller that do not depend on its contents (see StyleEngine.GetViewportUnitSize); in the page context and the
        // page-margin boxes, the default page box of the printing (https://github.com/w3c/csswg-drafts/issues/5437)
        double ViewportWidth() => style.Engine.GetViewportUnitSize(environment, style.PseudoElement).Width;
        double ViewportHeight() => style.Engine.GetViewportUnitSize(environment, style.PseudoElement).Height;

        double? pixels = unit switch
        {
            "em" => value * FontSize(),
            "rem" => value * style.RootFontSize,

            // The metrics of the fonts of the element (of its parent for the font properties), and of the root element
            "ex" => value * FontUnit(FontRelativeUnit.Ex),
            "cap" => value * FontUnit(FontRelativeUnit.Cap),
            "ch" => value * FontUnit(FontRelativeUnit.Ch),
            "ic" => value * FontUnit(FontRelativeUnit.Ic),
            "rex" => value * RootFontUnit(FontRelativeUnit.Ex),
            "rcap" => value * RootFontUnit(FontRelativeUnit.Cap),
            "rch" => value * RootFontUnit(FontRelativeUnit.Ch),
            "ric" => value * RootFontUnit(FontRelativeUnit.Ic),
            "lh" => value * (context.FontSizeContext || context.LineHeightContext ? style.ParentLineHeight : style.LineHeight),
            // In the font properties and line-height of the root element, rlh uses the initial values (as lh does)
            "rlh" => value * (style.IsRoot && (context.FontSizeContext || context.LineHeightContext) ? style.ParentLineHeight : style.RootLineHeight),

            // The viewport units
            "vw" or "svw" or "lvw" or "dvw" => value * ViewportWidth() / 100,
            "vh" or "svh" or "lvh" or "dvh" => value * ViewportHeight() / 100,
            "vi" or "svi" or "lvi" or "dvi" => value * (IsVertical() ? ViewportHeight() : ViewportWidth()) / 100,
            "vb" or "svb" or "lvb" or "dvb" => value * (IsVertical() ? ViewportWidth() : ViewportHeight()) / 100,
            "vmin" or "svmin" or "lvmin" or "dvmin" => value * Math.Min(ViewportWidth(), ViewportHeight()) / 100,
            "vmax" or "svmax" or "lvmax" or "dvmax" => value * Math.Max(ViewportWidth(), ViewportHeight()) / 100,

            // The container query length units (https://drafts.csswg.org/css-conditional-5/#container-lengths): the small
            // viewport size is used when there is no eligible query container (or when its size is not known without layout)
            "cqw" => value * ContainerUnit(ContainerUnitAxis.Width) / 100,
            "cqh" => value * ContainerUnit(ContainerUnitAxis.Height) / 100,
            "cqi" => value * ContainerUnit(ContainerUnitAxis.Inline) / 100,
            "cqb" => value * ContainerUnit(ContainerUnitAxis.Block) / 100,
            "cqmin" => value * Math.Min(ContainerUnit(ContainerUnitAxis.Inline), ContainerUnit(ContainerUnitAxis.Block)) / 100,
            "cqmax" => value * Math.Max(ContainerUnit(ContainerUnitAxis.Inline), ContainerUnit(ContainerUnitAxis.Block)) / 100,
            _ => null,
        };

        return pixels is { } result ? (result, "px") : null;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Fonts
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://drafts.csswg.org/css-fonts/#font-size-prop: an absolute length.</summary>
    private static string ComputeFontSize(ComputedStyle style, string value)
    {
        var parent = style.ParentFontSize;
        if (AbsoluteFontSizes.TryGetValue(value, out var absolute))
            return FormatPixels(absolute);

        double? result = value switch
        {
            "larger" => parent * 1.2,
            "smaller" => parent / 1.2,
            "math" => parent * GetMathScaleFactor(style),
            _ => null,
        };

        if (result is null)
        {
            var context = new ComputationContext(style, hasColors: false, baseUrl: null) { FontSizeContext = true };
            result = EvaluateLength(value, context, percentageBasis: parent);
        }

        var fontSize = ClampFontSize(result ?? parent);
        style.UnroundedFontSize = fontSize;
        return FormatPixels(fontSize);
    }

    /// <summary>Clamps a font size to the range of the computed font sizes (from 0 to <see cref="MaximumFontSize"/>); NaN is 0.</summary>
    public static double ClampFontSize(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, MaximumFontSize);

    /// <summary>
    /// https://w3c.github.io/mathml-core/#the-math-script-level-property: auto-add adds 1 to the inherited value when the
    /// inherited math-style is compact, add(&lt;integer&gt;) adds the integer to the inherited value.
    /// </summary>
    private static string ComputeMathDepth(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var inherited = GetMathDepth(style.Parent);
        long result;
        if (value == "auto-add")
        {
            result = inherited + (style.Parent?.GetComputedValue("math-style") == "compact" ? 1 : 0);
        }
        else if (ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value)) is [CssFunction function] && InfraAscii.ToAsciiLowercase(function.Name) == "add")
        {
            result = inherited + (TryParseNumber(ComputeGeneric(style, property, CssSerializer.SerializeValue(function.Value, property: null), baseUrl), out var added) ? (long)Math.Floor(added + 0.5) : 0);
        }
        else
        {
            result = TryParseNumber(ComputeGeneric(style, property, value, baseUrl), out var depth) ? (long)Math.Floor(depth + 0.5) : 0;
        }

        return Math.Clamp(result, int.MinValue, int.MaxValue).ToString(CultureInfo.InvariantCulture);
    }

    private static long GetMathDepth(ComputedStyle? style) => style is not null && long.TryParse(style.GetComputedValue("math-depth"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var depth) ? depth : 0;

    /// <summary>
    /// https://w3c.github.io/mathml-core/#the-math-script-level-property: the scale factor of font-size: math, from the
    /// inherited math-depth to the computed math-depth: the scriptPercentScaleDown and scriptScriptPercentScaleDown of the
    /// OpenType MATH table of the inherited first available font are used for the first two levels, 0.71 per level otherwise.
    /// </summary>
    private static double GetMathScaleFactor(ComputedStyle style)
    {
        var a = GetMathDepth(style.Parent);
        var b = GetMathDepth(style);
        if (a == b)
            return 1;

        var invert = false;
        if (b < a)
        {
            (a, b) = (b, a);
            invert = true;
        }

        var e = b - a;
        var scale = 1.0;
        if (style.Parent is { } parent && parent.Fonts.PrimaryFont.Font.MathTable is { HasConstants: true } math)
        {
            var scriptPercentScaleDown = math.ScriptPercentScaleDown is > 0 and var script ? script / 100.0 : 0.71;
            var scriptScriptPercentScaleDown = math.ScriptScriptPercentScaleDown is > 0 and var scriptScript ? scriptScript / 100.0 : 0.5041;
            if (a <= 0 && b >= 2)
            {
                scale *= scriptScriptPercentScaleDown;
                e -= 2;
            }
            else if (a == 1)
            {
                scale *= scriptScriptPercentScaleDown / scriptPercentScaleDown;
                e--;
            }
            else if (b == 1)
            {
                scale *= scriptPercentScaleDown;
                e--;
            }
        }

        scale *= Math.Pow(0.71, e);
        return invert ? 1 / scale : scale;
    }

    /// <summary>Evaluates a length, a percentage (of the basis) or a math function; returns null when the value is something else.</summary>
    private static double? EvaluateLength(string value, ComputationContext context, double percentageBasis)
    {
        if (TryParseSimplePixels(value, out var pixels))
            return pixels;

        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        if (values is not [var single])
            return null;

        switch (single)
        {
            case CssPreservedToken { Type: CssTokenType.Percentage } percentage:
                return percentage.NumericValue * percentageBasis / 100;
            case CssPreservedToken { Type: CssTokenType.Number, Token.NumericValue: 0 }:
                return 0;
            case CssPreservedToken { Type: CssTokenType.Dimension } dimension:
                return ConvertDimension(dimension.NumericValue, InfraAscii.ToAsciiLowercase(dimension.Value), context) is { Unit: "px" } converted ? converted.Value : null;
            case CssFunction function when CssCalc.IsMathFunction(function.Name):
                return CssCalc.Evaluate(function, CreateCalcContext(context, "px", (percentageBasis, "px"))) is { IsResolved: true, Unit: "px" } result ? result.Value : null;
            default:
                return null;
        }
    }

    /// <summary>https://drafts.csswg.org/css-fonts/#font-weight-prop: a number; bolder and lighter are relative to the parent.</summary>
    private static string ComputeFontWeight(ComputedStyle style, string value)
    {
        switch (value)
        {
            case "normal":
                return "400";
            case "bold":
                return "700";
            case "bolder" or "lighter":
            {
                // https://drafts.csswg.org/css-fonts/#relative-weights
                var parent = style.Parent is { } parentStyle && TryParseNumber(parentStyle.GetComputedValue("font-weight"), out var parentWeight) ? parentWeight : 400;
                double weight;
                if (value == "bolder")
                {
                    weight = parent switch
                    {
                        < 350 => 400,
                        < 550 => 700,
                        < 900 => 900,
                        _ => parent,
                    };
                }
                else
                {
                    weight = parent switch
                    {
                        < 100 => parent,
                        < 550 => 100,
                        < 750 => 400,
                        _ => 700,
                    };
                }

                return SerializeNumber(weight);
            }
        }

        var computed = ComputeGeneric(style, CssPropertyRegistry.Get("font-weight"), value, baseUrl: null);
        return TryParseNumber(computed, out var number) ? SerializeNumber(Math.Clamp(number, 1, 1000)) : computed;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-fonts-5/#font-size-adjust-prop: the number is clamped to 0 or more, and from-font is the
    /// aspect value of the first available font of the element for the metric (computed without font-size-adjust).
    /// </summary>
    private static string ComputeFontSizeAdjust(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        if (computed == "none")
            return computed;

        var parts = computed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var metric = parts.Length == 2 && FontSizeAdjust.ParseMetric(parts[0]) is { } parsed ? parsed : FontSizeAdjustMetric.ExHeight;
        var number = parts[^1];
        double aspect;
        if (number == "from-font")
        {
            var fonts = style.Engine.Document.FontSelector.GetFonts(FontDescription.FromStyle(style, includeSizeAdjust: false));
            var font = fonts.PrimaryFont;
            aspect = font.GetAspectValue(metric, font.GetEmSize(style.FontSize));
        }
        else if (TryParseNumber(number, out var specified))
        {
            aspect = Math.Max(0, specified);
        }
        else
        {
            return computed;
        }

        return metric == FontSizeAdjustMetric.ExHeight ? SerializeNumber(aspect) : FontSizeAdjust.GetKeyword(metric) + " " + SerializeNumber(aspect);
    }

    /// <summary>https://drafts.csswg.org/css-inline-3/#line-height-property: normal, a number, or an absolute length.</summary>
    private static string ComputeLineHeight(ComputedStyle style, string value)
    {
        if (value == "normal")
            return value;

        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        if (values is [CssPreservedToken { Type: CssTokenType.Number } number])
            return SerializeNumber(Math.Max(0, number.NumericValue));

        var context = new ComputationContext(style, hasColors: false, baseUrl: null) { LineHeightContext = true };
        if (values is [CssFunction function] && CssCalc.IsMathFunction(function.Name)
            && CssCalc.Evaluate(function, CreateCalcContext(context, GetPercentageUnit(function) ?? "px", (style.FontSize, "px"))) is { IsResolved: true } result)
        {
            return result.Unit.Length == 0 ? SerializeNumber(Math.Max(0, result.Value)) : FormatPixels(Math.Max(0, result.Value));
        }

        return EvaluateLength(value, context, style.FontSize) is { } pixels ? FormatPixels(Math.Max(0, pixels)) : value;
    }

    /// <summary>Returns the used line height in px of a computed line-height, or null for normal (it depends on the font metrics).</summary>
    public static double? GetLineHeightPixels(string value, double fontSize)
    {
        if (value == "normal")
            return null;

        if (TryParseNumber(value, out var number))
            return number * fontSize;

        return ParsePixels(value);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Box properties
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Returns whether the element of a style is rendered in the top layer (https://drafts.csswg.org/css-position-4/#top-layer):
    /// the style of the element or of its <c>::backdrop</c> pseudo-element (https://drafts.csswg.org/css-position-4/#top-styling:
    /// "every element rendered in the top layer, as well as its corresponding ::backdrop pseudo-element").
    /// </summary>
    /// <remarks>
    /// The select popover of a select element (its <c>::picker(select)</c> pseudo-element) is rendered in the top layer while
    /// its picker is open. The root element that is in the top layer (displayed fullscreen) keeps its position and its
    /// display, as in the browsers: it is already a child of the viewport.
    /// </remarks>
    private static bool IsInTopLayer(ComputedStyle style) => style.PseudoElement switch
    {
        null => IsElementRenderedInTopLayer(style.Element, style) && !ReferenceEquals(style.Element.NodeDocument.DocumentElement, style.Element),
        "backdrop" => IsElementRenderedInTopLayer(style.Element, style: null),
        StyleEngine.SelectPicker or StyleEngine.SelectPickerPrefix + "backdrop" => Dom.Document.IsTopLayerPicker(style.Element),
        _ => false,
    };

    /// <summary>
    /// Whether an element is rendered in the top layer (https://drafts.csswg.org/css-position-4/#rendered-in-the-top-layer): it
    /// is in the top layer and its computed <c>overlay</c> is <c>auto</c> (a select element whose entry is its picker is not).
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="style">The style of the element, or null to get it from the style engine.</param>
    private static bool IsElementRenderedInTopLayer(Element element, ComputedStyle? style)
    {
        var document = element.NodeDocument;
        if (document.TopLayerElementsForRendering is not { Count: > 0 } || Dom.Document.IsTopLayerPicker(element))
            return false;

        style ??= document.GetStyleEngine().GetStyle(element);
        return document.IsRenderedInTopLayer(element, style.GetComputedValue("overlay"));
    }

    /// <summary>
    /// Whether the parent box of an element is a canvas whose content is drawable (https://github.com/WICG/html-in-canvas): its
    /// parent, or its nearest ancestor that is not <c>display: contents</c>.
    /// </summary>
    private static bool IsChildOfDrawableCanvas(ComputedStyle style)
    {
        if (style.PseudoElement is not null)
            return false;

        var parent = style.Parent;
        while (parent is not null && parent.PseudoElement is null && parent.Element is not HtmlCanvasElement && parent.GetComputedValue("display") == "contents")
        {
            parent = parent.Parent;
        }

        return parent is { PseudoElement: null, Element: HtmlCanvasElement { IsContentDrawable: true } };
    }

    /// <summary>
    /// Whether the parent box of an element is a MathML box laid out by the math layout (<c>math</c> or <c>block math</c>): its
    /// float property has no effect (https://w3c.github.io/mathml-core/#css-styling, as in the browsers: WPT
    /// mathml/relations/css-styling/floats/not-floating-001.html), so it does not blockify the display.
    /// </summary>
    private static bool IsChildOfMathContainer(ComputedStyle style)
    {
        var parent = style.Parent;
        while (parent is not null && parent.GetComputedValue("display") == "contents")
        {
            parent = parent.Parent;
        }

        return parent?.GetComputedValue("display") is "math" or "block math";
    }

    /// <summary>
    /// https://drafts.csswg.org/css-overflow-5/#scroll-marker-group-pseudo: "The generation of ::scroll-marker pseudo-elements
    /// shouldn't invalidate layout outside of this pseudo-element": <c>::scroll-marker-group { contain: size !important; }</c>.
    /// As in Chrome, the group always has layout containment too (it is the containing block of its positioned markers), and
    /// an absolutely positioned group has no size containment (it is sized by its markers, which does not affect the layout
    /// outside of it).
    /// </summary>
    private static string ComputeScrollMarkerGroupContain(ComputedStyle style, string value)
    {
        var contain = Layout.LayoutKeywords.ParseContain(value) | Layout.Containment.Layout;
        if (style.GetComputedValue("position") is not ("absolute" or "fixed"))
        {
            contain = (contain & ~Layout.Containment.InlineSize) | Layout.Containment.Size;
        }

        var hasSize = contain.HasFlag(Layout.Containment.Size);
        var hasInlineSize = contain.HasFlag(Layout.Containment.InlineSize);
        var hasStyle = contain.HasFlag(Layout.Containment.Style);
        var hasPaint = contain.HasFlag(Layout.Containment.Paint);
        if (hasStyle && hasPaint && !hasInlineSize)
            return hasSize ? "strict" : "content";

        var result = hasSize ? "size layout" : hasInlineSize ? "inline-size layout" : "layout";
        if (hasStyle)
        {
            result += " style";
        }

        return hasPaint ? result + " paint" : result;
    }

    /// <summary>
    /// https://drafts.css-houdini.org/css-layout-api-1/#box-tree-transformations: the display of the children of a layout API
    /// container is blockified, unless the <c>childDisplay</c> of the layout options of its layout is <c>normal</c>. As in
    /// Chromium, the children are blockified while the layout is not registered (the default <c>childDisplay</c> is <c>block</c>).
    /// </summary>
    private static bool BlockifiesLayoutApiChildren(ComputedStyle style, string parentDisplay)
    {
        if (CssDisplay.GetLayoutFunctionName(parentDisplay) is not { } name)
            return false;

        return style.Element.NodeDocument.LayoutWorkletOrNull?.GetDocumentLayoutDefinition(name) is not { Options.ChildDisplay: ChildDisplayType.Normal };
    }

    /// <summary>
    /// https://drafts.csswg.org/css-display/#the-display-properties: the display of the root element, of the floats and of
    /// the absolutely positioned elements is blockified (https://drafts.csswg.org/css-display/#transformations), as the
    /// display of the flex and grid items. A vertical -webkit-box whose lines are clamped is a flow-root
    /// (https://drafts.csswg.org/css-overflow-4/#webkit-line-clamp). The math display of an element that is not a MathML
    /// element (including the pseudo-elements) is flow (https://w3c.github.io/mathml-core/#new-display-math-value), and
    /// display: contents computes to none on a MathML element and on the replaced elements and form controls of HTML. The
    /// parent box of a flex or grid item is the nearest ancestor that is not display: contents.
    /// </summary>
    private static string ComputeDisplay(ComputedStyle style, string value)
    {
        style.IsLegacyLineClampBox = false;
        var display = CssDisplay.Canonicalize(value);
        if (display is "none")
            return display;

        // The registration of a layout changes the styles and the boxes of the layout API containers (see LayoutWorklet)
        if (CssDisplay.IsLayoutFunction(display))
        {
            style.Element.NodeDocument.LayoutWorkletCore.HasLayoutContainers = true;
        }

        // https://html.spec.whatwg.org/multipage/rendering.html#embedded-content-rendering-rules: an audio element that is not
        // exposing a user interface (it has no controls attribute and scripting is enabled) is not rendered, irrespective of
        // the CSS rules
        if (style.PseudoElement is null && style.Element is HtmlAudioElement audio && !audio.HasAttributeWithLocalName("controls") && audio.NodeDocument.ScriptingEnabled)
            return "none";

        if (display is "math" or "block math" && (style.PseudoElement is not null || style.Element.NamespaceUri != Namespaces.MathML))
        {
            display = display == "math" ? "inline" : "block";
        }

        // https://drafts.csswg.org/css-display/#unbox-mathml: display: contents computes to none on the MathML elements
        if (display == "contents" && style.PseudoElement is null && style.Element.NamespaceUri == Namespaces.MathML)
            return "none";

        // https://drafts.csswg.org/css-display/#unbox-html: display: contents computes to none on the replaced elements and
        // the form controls of HTML
        if (display == "contents" && style.PseudoElement is null && style.Element.IsHtmlNamespace && style.Element.LocalName is "br" or "wbr" or "meter" or "progress" or "canvas" or "embed" or "object" or "audio" or "iframe" or "img" or "video" or "frame" or "frameset" or "input" or "textarea" or "select")
            return "none";

        if (display is "-webkit-box" or "-webkit-inline-box" && style.GetComputedValue("-webkit-box-orient") == "vertical" && style.GetComputedValue("continue") is "collapse" or "discard" or "-webkit-legacy")
        {
            display = display == "-webkit-box" ? "flow-root" : "inline-block";
            style.IsLegacyLineClampBox = true;
        }

        if (style.IsRoot)
            return display == "contents" ? "block" : CssDisplay.Blockify(display);

        if (style.PseudoElement is null && style.Element.IsHtmlNamespace)
        {
            // As in the browsers, an inline legend element is blockified, not only the rendered legend of a fieldset
            if (display == "inline" && style.Element.LocalName == "legend")
                return "block";

            // As in Chromium and WebKit, the display of a switch without native appearance is the initial value
            if (display == "inline-block" && style.Element is HtmlInputElement { Type: "checkbox" } input && input.HasAttributeWithLocalName("switch") && style.GetComputedValue("appearance") == "none")
            {
                display = "inline";
            }
        }

        // https://drafts.csswg.org/css-lists-3/#list-style-position-property: an inside marker is an inline box, an outside
        // marker is a block container (display does not apply to ::marker)
        if (StyleEngine.IsMarker(style.PseudoElement))
            return style.GetComputedValue("list-style-position") == "outside" ? "inline-block" : "inline";

        // https://drafts.csswg.org/css-position-4/#top-styling: "If its specified display property is contents, it computes to block"
        if (display == "contents")
            return IsInTopLayer(style) ? "block" : display;

        var blockify = style.GetComputedValue("position") is "absolute" or "fixed" || (style.GetComputedValue("float") != "none" && !IsChildOfMathContainer(style));
        if (!blockify && (style.PseudoElement is null or "before" or "after" or StyleEngine.DetailsContent or StyleEngine.Checkmark or StyleEngine.PickerIcon or StyleEngine.SelectPicker))
        {
            // The ancestors that are display: contents do not generate a box: the parent box is the box of the nearest other ancestor
            var parent = style.Parent;
            while (parent is not null && parent.GetComputedValue("display") == "contents")
            {
                parent = parent.Parent;
            }

            var parentDisplay = parent?.GetComputedValue("display");
            // (https://compat.spec.whatwg.org/#valdef-flex--webkit-box: -webkit-box and -webkit-inline-box are flex containers)
            // (https://github.com/WICG/html-in-canvas: "the canvas element blockifies immediate descendants" when its content is drawable)
            // (as in Blink, the children of a box with display: math that are not MathML elements are blockified, also the HTML
            // children of the token elements; the MathML children keep the display of the user agent style sheet, e.g. inline-table)
            blockify = parentDisplay is "flex" or "inline-flex" or "-webkit-box" or "-webkit-inline-box" or "grid" or "inline-grid" or "grid-lanes" or "inline-grid-lanes" or "inline grid-lanes" or "block flex" or "block grid"
                || (parentDisplay is "math" or "block math" && style.PseudoElement is null && style.Element.NamespaceUri != Namespaces.MathML)
                || parentDisplay is not null && BlockifiesLayoutApiChildren(style, parentDisplay)
                || (parent is { PseudoElement: null, Element: Dom.HtmlCanvasElement { IsContentDrawable: true } } && style.PseudoElement is null);

            // https://drafts.csswg.org/css-writing-modes-4/#block-flow: "If a box has a different writing-mode value than its
            // parent box (i.e. nearest ancestor without display: contents) [...] If the box has a specified display of inline,
            // its display computes to inline-block. If the box has a specified display of run-in, its display computes to block."
            if (!blockify && display is "inline" or "run-in" && parent is not null && parent.GetComputedValue("writing-mode") != style.GetComputedValue("writing-mode"))
                return display == "inline" ? "inline-block" : "block";

            // https://drafts.csswg.org/css-ruby-1/#anon-gen-inlinize: the in-flow block-level boxes directly contained by a ruby
            // container or an internal ruby box "are forced to be inline-level, and their display value computed accordingly"
            if (!blockify && parentDisplay is "ruby" or "block ruby" or "ruby-base" or "ruby-text" or "ruby-base-container" or "ruby-text-container")
                return CssDisplay.Inlinify(display);
        }

        return blockify ? CssDisplay.Blockify(display) : display;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-gaps/#column-row-rule-width: each width of the list is snapped as a border width, and does
    /// not depend on the rule style.
    /// </summary>
    private static string ComputeRuleWidths(ComputedStyle style, CssPropertyDefinition property, string value)
    {
        var values = CssParser.ParseListOfComponentValues(value);
        if (ValueMatcher.RemoveWhitespace(values) is [var single] && single is not CssFunction { Name: "repeat" or "REPEAT" })
            return ComputeLineWidth(style, CssSerializer.SerializeValue([single], property));

        var builder = new StringBuilder();
        AppendWidths(values);
        return builder.ToString();

        void AppendWidths(List<CssComponentValue> list)
        {
            foreach (var component in list)
            {
                switch (component)
                {
                    case CssPreservedToken { Type: CssTokenType.Whitespace }:
                        break;

                    case CssPreservedToken { Type: CssTokenType.Comma }:
                        builder.Append(", ");
                        break;

                    case CssFunction function when InfraAscii.EqualsIgnoreAsciiCase(function.Name, "repeat"):
                        builder.Append("repeat(");
                        var arguments = SplitArguments(function.Value);
                        // The integer of a math function is rounded
                        builder.Append(arguments[0] is [CssFunction math] && CssCalc.IsMathFunction(math.Name) && CssCalc.Evaluate(math, CssCalcContext.Default) is { IsNumeric: true, Unit: "" } count
                            ? SerializeNumber(Math.Floor(count.Value + 0.5))
                            : CssSerializer.SerializeValue(arguments[0], property: null));
                        foreach (var argument in arguments.Skip(1))
                        {
                            builder.Append(", ").Append(ComputeLineWidth(style, CssSerializer.SerializeValue(argument, property)));
                        }

                        builder.Append(')');
                        break;

                    default:
                        builder.Append(ComputeLineWidth(style, CssSerializer.SerializeValue([component], property)));
                        break;
                }
            }
        }
    }

    /// <summary>
    /// https://drafts.csswg.org/css-backgrounds/#border-width: an absolute length snapped as a border width
    /// (the magnitude of the length when the negative ones are allowed).
    /// </summary>
    private static string ComputeLineWidth(ComputedStyle style, string value, bool allowNegative = false)
    {
        double? width = value switch
        {
            // https://drafts.csswg.org/css-borders-4/#valdef-line-width-hairline: one device pixel
            "hairline" => 1 / style.Environment.DevicePixelRatio,
            "thin" => 1,
            "medium" => 3,
            "thick" => 5,
            _ => TryParseSimplePixels(value, out var simplePixels) ? simplePixels : EvaluateLength(value, new ComputationContext(style, hasColors: false, baseUrl: null), percentageBasis: 0),
        };

        if (width is not { } pixels)
            return ComputeGeneric(style, property: null, value, baseUrl: null);

        // https://drafts.csswg.org/css-values-4/#snap-a-length-as-a-border-width
        // (the length is rounded to a single-precision float first, as in the browsers: 25.4mm is 96px, not 95.99999999999999px
        // floored to 95px)
        var ratio = style.Environment.DevicePixelRatio;
        var isNegative = allowNegative && pixels < 0;
        var devicePixels = (double)(float)(Math.Max(0, isNegative ? -pixels : pixels) * ratio);
        if (devicePixels > 0 && devicePixels < 1)
        {
            devicePixels = 1;
        }
        else
        {
            devicePixels = Math.Floor(devicePixels);
        }

        return FormatPixels((isNegative ? -devicePixels : devicePixels) / ratio);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-backgrounds/#background-position: the positions compute to a pair of offsets from the top
    /// left corner (the keywords are percentages, e.g. center is 50% and right 10px is calc(100% - 10px)).
    /// </summary>
    private static string ComputePosition(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        var singleAxis = property.Name.EndsWith("-x", StringComparison.Ordinal) || property.Name.EndsWith("-y", StringComparison.Ordinal);
        var layers = computed.Split(", ");
        for (var i = 0; i < layers.Length; i++)
        {
            var layer = ResolveLogicalPositionKeywords(style, layers[i]);
            layers[i] = singleAxis ? ComputeAxisPosition(layer) : ComputePositionLayer(layer);
        }

        return string.Join(", ", layers);
    }

    /// <summary>
    /// Replaces the logical keywords of a &lt;position&gt; (https://drafts.csswg.org/css-values-5/#position) by the physical
    /// keywords of the writing mode and the direction of the element: x-start and x-end are the start and end sides of the
    /// horizontal axis (the inline axis in a horizontal writing mode, the block axis otherwise), y-start and y-end the ones of
    /// the vertical axis.
    /// </summary>
    private static string ResolveLogicalPositionKeywords(ComputedStyle style, string layer)
    {
        if (!layer.Contains("x-", StringComparison.Ordinal) && !layer.Contains("y-", StringComparison.Ordinal))
            return layer;

        var parts = SplitComponents(layer);
        if (!Array.Exists(parts, part => part is "x-start" or "x-end" or "y-start" or "y-end"))
            return layer;

        var (xStartIsLeft, yStartIsTop) = GetLogicalPositionSides(style);
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = ResolveLogicalPositionKeyword(parts[i], xStartIsLeft, yStartIsTop);
        }

        return string.Join(' ', parts);
    }

    /// <summary>Returns whether x-start is the left side and y-start the top side for the writing mode and the direction of an element.</summary>
    private static (bool XStartIsLeft, bool YStartIsTop) GetLogicalPositionSides(ComputedStyle style)
    {
        var writingMode = style.GetComputedValue("writing-mode");
        var rtl = LogicalProperties.IsRightToLeft(style);
        var xStartIsLeft = writingMode switch
        {
            "horizontal-tb" => !rtl,
            "vertical-rl" or "sideways-rl" => false,
            _ => true,
        };
        var yStartIsTop = writingMode switch
        {
            "horizontal-tb" => true,
            "sideways-lr" => rtl,
            _ => !rtl,
        };
        return (xStartIsLeft, yStartIsTop);
    }

    private static string ResolveLogicalPositionKeyword(string keyword, bool xStartIsLeft, bool yStartIsTop) => keyword switch
    {
        "x-start" => xStartIsLeft ? "left" : "right",
        "x-end" => xStartIsLeft ? "right" : "left",
        "y-start" => yStartIsTop ? "top" : "bottom",
        "y-end" => yStartIsTop ? "bottom" : "top",
        _ => keyword,
    };

    /// <summary>
    /// Replaces the logical keywords (x-start, x-end, y-start, y-end) of the positions and of the lines of a computed
    /// <c>shape()</c> (https://drafts.csswg.org/css-shapes-2/#shape-function) by the physical keywords of the element (see
    /// <see cref="ResolveLogicalPositionKeywords"/>): the points of its computed value are offsets from the top left corner.
    /// </summary>
    private static string ResolveLogicalShapeKeywords(ComputedStyle style, string shape)
    {
        if (!shape.Contains("x-", StringComparison.Ordinal) && !shape.Contains("y-", StringComparison.Ordinal))
            return shape;

        var (xStartIsLeft, yStartIsTop) = GetLogicalPositionSides(style);
        var result = new System.Text.StringBuilder(shape.Length);
        for (var i = 0; i < shape.Length;)
        {
            // An identifier of the value (the keywords are separated by spaces, commas and parentheses)
            var end = i;
            while (end < shape.Length && (char.IsAsciiLetterOrDigit(shape[end]) || shape[end] is '-' or '_' or '.' or '%'))
            {
                end++;
            }

            if (end == i)
            {
                result.Append(shape[i]);
                i++;
                continue;
            }

            result.Append(ResolveLogicalPositionKeyword(shape[i..end], xStartIsLeft, yStartIsTop));
            i = end;
        }

        return result.ToString();
    }

    /// <summary>A position on one axis (background-position-x): a keyword and an optional offset.</summary>
    private static string ComputeAxisPosition(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts switch
        {
            ["left" or "top" or "x-start" or "y-start"] => "0%",
            ["center"] => "50%",
            ["right" or "bottom" or "x-end" or "y-end"] => "100%",
            ["left" or "top" or "x-start" or "y-start", var offset] => offset,
            ["right" or "bottom" or "x-end" or "y-end", var offset] => FromEnd(offset),
            _ => value,
        };
    }

    /// <summary>A &lt;position&gt;: a pair of offsets from the top left corner (e.g. right 10% bottom 5px is 90% calc(100% - 5px)).</summary>
    internal static string ComputePositionLayer(string value)
    {
        var parts = SplitComponents(value);
        static bool IsKeyword(string part) => part is "left" or "right" or "top" or "bottom" or "center";

        // A single keyword or offset: the other axis is center
        if (parts.Length == 1)
        {
            return parts[0] switch
            {
                "top" or "bottom" => "50% " + Offset(parts[0], offset: null),
                var single when IsKeyword(single) => Offset(single, offset: null) + " 50%",
                _ => value + " 50%",
            };
        }

        // Two values: horizontal then vertical (the keywords can be in any order: top left)
        if (parts.Length == 2)
        {
            var (horizontal, vertical) = parts[0] is "top" or "bottom" || parts[1] is "left" or "right" ? (parts[1], parts[0]) : (parts[0], parts[1]);
            return (IsKeyword(horizontal) ? Offset(horizontal, offset: null) : horizontal) + " " + (IsKeyword(vertical) ? Offset(vertical, offset: null) : vertical);
        }

        // The keywords followed by an optional offset (e.g. right 10% bottom, bottom 16% left)
        var sides = new List<(string Keyword, string? Offset)>(2);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!IsKeyword(parts[i]))
                return value;

            string? offset = null;
            if (i + 1 < parts.Length && !IsKeyword(parts[i + 1]))
            {
                offset = parts[i + 1];
                i++;
            }

            sides.Add((parts[i - (offset is null ? 0 : 1)], offset));
        }

        if (sides.Count != 2)
            return value;

        var (x, y) = sides[0].Keyword is "top" or "bottom" || sides[1].Keyword is "left" or "right" ? (sides[1], sides[0]) : (sides[0], sides[1]);
        return Offset(x.Keyword, x.Offset) + " " + Offset(y.Keyword, y.Offset);

        static string Offset(string keyword, string? offset) => keyword switch
        {
            "center" => "50%",
            "right" or "bottom" => offset is null ? "100%" : FromEnd(offset),
            _ => offset ?? "0%",
        };
    }

    /// <summary>An offset from the right or bottom edge: calc(100% - offset), simplified when the offset is a percentage (right 20% is 80%).</summary>
    private static string FromEnd(string offset)
    {
        if (offset.EndsWith('%', StringComparison.Ordinal) && TryParseNumber(offset[..^1], out var percentage))
            return SerializeNumber(100 - percentage) + "%";

        return offset.StartsWith('-', StringComparison.Ordinal) && !offset.StartsWith("-(", StringComparison.Ordinal) ? "calc(100% + " + offset[1..] + ")" : "calc(100% - " + offset + ")";
    }

    /// <summary>
    /// https://drafts.csswg.org/css-transforms/#transform-origin-property: the keywords are converted to percentages, the
    /// lengths are absolute; the z offset is kept, unless it is zero (the shortest form, as in the browsers, which is also the
    /// form of the interpolated values).
    /// </summary>
    private static string ComputeTransformOrigin(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var parts = SplitComponents(ComputeGeneric(style, property, value, baseUrl));
        if (parts.Length == 3)
            return ComputePositionLayer(parts[0] + " " + parts[1]) + (parts[2] == "0px" ? "" : " " + parts[2]);

        return ComputePositionLayer(string.Join(' ', parts));
    }

    /// <summary>
    /// https://drafts.csswg.org/css-tables-3/#propdef-border-spacing: two absolute lengths, serialized in their shortest form
    /// as in the browsers (the vertical spacing is omitted when it is equal to the horizontal spacing).
    /// </summary>
    private static string ComputeBorderSpacing(string computed)
    {
        var parts = SplitComponents(computed);
        return parts.Length == 2 && parts[0] == parts[1] ? parts[0] : computed;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-transforms-2/#propdef-scale: the percentages are converted to numbers. The value is
    /// serialized in its shortest form: the z scale is omitted when it is 1, and the y scale when it is equal to the x scale.
    /// </summary>
    private static string ComputeScale(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        var parts = SplitComponents(computed);
        var numbers = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.EndsWith('%', StringComparison.Ordinal) && TryParseNumber(part[..^1], out var percentage))
            {
                numbers[i] = percentage / 100;
            }
            else if (!TryParseNumber(part, out numbers[i]))
            {
                return computed;
            }
        }

        var count = numbers.Length;
        if (count == 3 && numbers[2] == 1)
        {
            count = 2;
        }

        if (count == 2 && numbers[0] == numbers[1])
        {
            count = 1;
        }

        return string.Join(' ', numbers.Take(count).Select(SerializeNumber));
    }

    /// <summary>
    /// https://drafts.csswg.org/css-transforms-2/#propdef-translate: the shortest form, without a zero z translation and then
    /// without a zero y translation (a zero length, not a percentage).
    /// </summary>
    private static string ComputeTranslate(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        var parts = SplitComponents(computed).ToList();
        if (parts.Count == 3 && parts[2] == "0px")
        {
            parts.RemoveAt(2);
        }

        if (parts.Count == 2 && parts[1] == "0px")
        {
            parts.RemoveAt(1);
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-transforms-2/#propdef-rotate: the axis precedes the angle; an axis parallel to the x
    /// or y axis is serialized as the keyword (the sign of the vector is applied to the angle), and the z axis is omitted.
    /// </summary>
    private static string ComputeRotate(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        var parts = SplitComponents(computed);
        var angleIndex = Array.FindIndex(parts, part => part.EndsWith("deg", StringComparison.Ordinal) && TryParseNumber(part[..^3], out _));
        if (angleIndex < 0 || parts.Length is not (1 or 2 or 4))
            return computed;

        var angle = double.Parse(parts[angleIndex].AsSpan(0, parts[angleIndex].Length - 3), NumberStyles.Float, CultureInfo.InvariantCulture);
        var axis = parts.Where((_, i) => i != angleIndex).ToArray();
        double x, y, z;
        switch (axis)
        {
            case []:
            case ["z"]:
                (x, y, z) = (0, 0, 1);
                break;
            case ["x"]:
                (x, y, z) = (1, 0, 0);
                break;
            case ["y"]:
                (x, y, z) = (0, 1, 0);
                break;
            case [var a, var b, var c] when TryParseNumber(a, out x) && TryParseNumber(b, out y) && TryParseNumber(c, out z):
                break;
            default:
                return computed;
        }

        static string Angle(double value) => SerializeNumber(value) + "deg";

        if (y == 0 && z == 0 && x != 0)
            return "x " + Angle(Math.Sign(x) * angle);

        if (x == 0 && z == 0 && y != 0)
            return "y " + Angle(Math.Sign(y) * angle);

        if (x == 0 && y == 0 && z != 0)
            return Angle(Math.Sign(z) * angle);

        return SerializeNumber(x) + " " + SerializeNumber(y) + " " + SerializeNumber(z) + " " + Angle(angle);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-text-decor-4/#text-shadow-property: each shadow computes to a color (currentcolor when
    /// it is omitted) and three absolute lengths (the blur radius is 0px when it is omitted).
    /// </summary>
    private static string ComputeTextShadow(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        var shadows = new List<string>();
        foreach (var shadow in SplitArguments(CssParser.ParseListOfComponentValues(computed)))
        {
            string? color = null;
            var lengths = new List<string>(3);
            foreach (var component in shadow)
            {
                var text = CssSerializer.SerializeValue([component], property: null);
                if (component is CssPreservedToken { Type: CssTokenType.Dimension or CssTokenType.Number })
                {
                    lengths.Add(text == "0" ? "0px" : text);
                }
                else
                {
                    color = text;
                }
            }

            while (lengths.Count < 3)
            {
                lengths.Add("0px");
            }

            // The blur radius is non-negative (https://drafts.csswg.org/css-backgrounds-3/#shadow-blur-radius): a negative result of a
            // math function is clamped when it is computed (https://drafts.csswg.org/css-values-4/#calc-range)
            if (lengths[2].StartsWith('-', StringComparison.Ordinal))
            {
                lengths[2] = "0px";
            }

            shadows.Add((color ?? "currentcolor") + " " + string.Join(' ', lengths));
        }

        return string.Join(", ", shadows);
    }

    /// <summary>Splits the space-separated components of a computed value; a function (e.g. calc(50% + 10px)) is one component.</summary>
    internal static string[] SplitSpaceSeparated(string value) => value.Contains('(', StringComparison.Ordinal) ? SplitComponents(value) : value.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Splits a value on its top-level whitespace (a math function is a single component).</summary>
    internal static string[] SplitComponents(string value)
    {
        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        var result = new string[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            result[i] = CssSerializer.SerializeValue([values[i]], property: null);
        }

        return result;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-grid/#typedef-grid-row-start-grid-line: the integer of a math function is rounded, and
    /// the span is at least 1.
    /// </summary>
    private static string ComputeGridLine(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var parts = SplitComponents(ComputeGeneric(style, property, value, baseUrl));
        var span = parts.Contains("span", StringComparer.Ordinal);
        for (var i = 0; i < parts.Length; i++)
        {
            if (TryParseNumber(parts[i], out var number))
            {
                number = Math.Floor(number + 0.5);
                parts[i] = SerializeNumber(span ? Math.Max(1, number) : number);
            }
        }

        // span 1 <custom-ident> is span <custom-ident>
        return string.Join(' ', parts.Length == 3 && span && parts[1] == "1" ? [parts[0], parts[2]] : parts);
    }

    // https://drafts.csswg.org/css-grid/#track-sizing: the track sizes are not negative (math functions are clamped)
    [GeneratedRegex(@"(?<![\w.-])-[0-9]+(\.[0-9]+)?(e[+-]?[0-9]+)?px", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NegativeLength();

    // A negative percentage that is not the first term of a calc() (e.g. calc(-5% + 10px))
    [GeneratedRegex(@"(?<![\w.-]|calc\()-[0-9]+(\.[0-9]+)?(e[+-]?[0-9]+)?%", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NegativePercentage();

    /// <summary>
    /// Clamps the negative lengths and percentages of a computed value whose components are non-negative (e.g. the track
    /// sizes): they are the results of math functions, which are clamped to the range of the type
    /// (https://drafts.csswg.org/css-values-4/#calc-range).
    /// </summary>
    private static string ClampNegativeLengthPercentages(string computed)
    {
        if (!computed.Contains('-', StringComparison.Ordinal))
            return computed;

        computed = NegativeLength().Replace(computed, "0px");
        return computed.Contains('%', StringComparison.Ordinal) ? NegativePercentage().Replace(computed, "0%") : computed;
    }

    /// <summary>https://drafts.csswg.org/css-fonts/#font-width-prop: a negative percentage (of a math function) is clamped to 0%.</summary>
    private static string ClampPercentage(string value) => value.StartsWith('-', StringComparison.Ordinal) && value.EndsWith('%', StringComparison.Ordinal) && TryParseNumber(value[..^1], out _) ? "0%" : value;

    /// <summary>
    /// https://drafts.csswg.org/css-fonts/#font-style-prop: the oblique angle is clamped to [-90deg, 90deg]. oblique 0deg stays
    /// an oblique style, which the font matching does not treat as normal (see <see cref="Fonts.FontSlope.Parse"/>); its
    /// resolved value is normal, as in the browsers (see <see cref="ComputedStyle.GetResolvedValue(string)"/>).
    /// </summary>
    private static string ComputeFontStyle(ComputedStyle style, string value, string? baseUrl)
    {
        // (the math functions of the angle are computed without the serialization of the specified values of font-style, which
        // makes oblique 0deg normal)
        var computed = IsLowercaseIdentifier(value) ? value : ComputeGeneric(style, property: null, value, baseUrl, hasColors: false, fontSizeContext: true);
        if (SplitComponents(computed) is ["oblique", var angle] && angle.EndsWith("deg", StringComparison.Ordinal) && TryParseNumber(angle[..^3], out var degrees))
        {
            // The angle is a single-precision float in the browsers, serialized with 6 significant digits: the specified value
            // keeps 6 decimals of the number of its unit, so oblique 0.785398165rad is 45deg, not 44.999991deg
            // (WPT css/css-fonts/font-style-angle.html)
            degrees = Math.Clamp(double.Parse(degrees.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), -90, 90);
            return "oblique " + SerializeNumber(degrees) + "deg";
        }

        return computed;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-fonts/#font-feature-settings-prop: the duplicate features are removed (the last one
    /// wins), and the features are sorted by tag, like the browsers. The same applies to the axes of font-variation-settings.
    /// </summary>
    private static string ComputeFontSettings(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var computed = ComputeGeneric(style, property, value, baseUrl);
        if (computed == "normal")
            return computed;

        var settings = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var setting in computed.Split(", "))
        {
            var tagEnd = setting.IndexOf('"', 1, StringComparison.Ordinal);
            if (!setting.StartsWith('"', StringComparison.Ordinal) || tagEnd < 0)
                return computed;

            // The axis values are single-precision floats in the browsers: an extrapolated value is clamped to the largest one,
            // serialized with 6 significant digits (WPT css/css-fonts/animations/font-variation-settings-interpolation.html)
            var tag = setting[..(tagEnd + 1)];
            settings[tag] = property.Name == "font-variation-settings" && TryParseNumber(setting[(tagEnd + 1)..].Trim(), out var axisValue) && Math.Abs(axisValue) > float.MaxValue
                ? tag + " " + SerializeNumber(Math.CopySign(3.40282e38, axisValue))
                : setting;
        }

        return string.Join(", ", settings.Values);
    }

    /// <summary>https://drafts.csswg.org/css-text-4/#text-align-property: match-parent computes to the parent's value, with start and end resolved.</summary>
    private static string ComputeTextAlign(ComputedStyle style, string property, string value)
    {
        if (value != "match-parent")
            return value;

        if (style.Parent is not { } parent)
            return property == "text-align-all" ? "start" : "auto";

        var parentValue = parent.GetComputedValue(property);
        var rtl = parent.GetComputedValue("direction") == "rtl";
        if (property == "text-align-last" && parentValue == "auto")
        {
            // As in the browsers, the last line is aligned as the one of the parent when text-align-all is overridden (else auto,
            // which follows text-align-all, gives the same alignment)
            var alignment = Resolve(parent.GetComputedValue("text-align-all"), rtl);
            return alignment is "left" or "right" or "center" && alignment != style.GetComputedValue("text-align-all") ? alignment : "auto";
        }

        return Resolve(parentValue, rtl);

        static string Resolve(string value, bool rtl) => value switch
        {
            "start" => rtl ? "right" : "left",
            "end" => rtl ? "left" : "right",
            _ => value,
        };
    }

    /// <summary>https://drafts.csswg.org/css-color-4/#transparency: a number clamped to [0, 1].</summary>
    private static string ComputeOpacity(ComputedStyle style, string value)
    {
        // (the initial value, without parsing it)
        if (value == "1")
            return value;

        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        double? number = values switch
        {
            [CssPreservedToken { Type: CssTokenType.Number } token] => token.NumericValue,
            [CssPreservedToken { Type: CssTokenType.Percentage } token] => token.NumericValue / 100,
            [CssFunction function] when CssCalc.IsMathFunction(function.Name) => CssCalc.Evaluate(function, CreateCalcContext(new ComputationContext(style, hasColors: false, baseUrl: null), percentageUnit: "", (1, ""))) is { IsResolved: true, Unit: "" } result ? result.Value : null,
            _ => null,
        };

        return number is { } opacity ? SerializeNumber(double.IsNaN(opacity) ? 0 : Math.Clamp(opacity, 0, 1)) : value;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-viewport/#zoom-property: the computed value is a number (a percentage is converted). As in
    /// the browsers, the legacy normal keyword and 0 compute to 1.
    /// </summary>
    private static string ComputeZoom(ComputedStyle style, string value)
    {
        // (the initial value, without parsing it)
        if (value == "1")
            return ZoomOne;

        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        double? number = values switch
        {
            [CssPreservedToken { Type: CssTokenType.Ident } token] when token.IsIdent("normal") => 1,
            [CssPreservedToken { Type: CssTokenType.Number } token] => token.NumericValue,
            [CssPreservedToken { Type: CssTokenType.Percentage } token] => token.NumericValue / 100,
            [CssFunction function] when CssCalc.IsMathFunction(function.Name) => CssCalc.Evaluate(function, CreateCalcContext(new ComputationContext(style, hasColors: false, baseUrl: null), percentageUnit: "", (1, ""))) is { IsResolved: true, Unit: "" } result ? result.Value : null,
            _ => null,
        };

        if (number is not { } zoom)
            return value;

        zoom = double.IsNaN(zoom) ? 0 : Math.Max(zoom, 0);
        return SerializeNumber(zoom == 0 ? 1 : zoom);
    }

    /// <summary>The computed value of <c>zoom: 1</c>.</summary>
    private static readonly string ZoomOne = SerializeNumber(1);

    // ----------------------------------------------------------------------------------------------------------------
    // Colors (https://drafts.csswg.org/css-color-4/#resolving-color-values)
    // ----------------------------------------------------------------------------------------------------------------

    private static readonly FrozenDictionary<string, string> DeprecatedSystemColors = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // https://drafts.csswg.org/css-color-4/#deprecated-system-colors
        ["activeborder"] = "buttonborder",
        ["activecaption"] = "canvas",
        ["appworkspace"] = "canvas",
        ["background"] = "canvas",
        ["buttonhighlight"] = "buttonface",
        ["buttonshadow"] = "buttonface",
        ["captiontext"] = "canvastext",
        ["inactiveborder"] = "buttonborder",
        ["inactivecaption"] = "canvas",
        ["inactivecaptiontext"] = "graytext",
        ["infobackground"] = "canvas",
        ["infotext"] = "canvastext",
        ["menu"] = "canvas",
        ["menutext"] = "canvastext",
        ["scrollbar"] = "canvas",
        ["threeddarkshadow"] = "buttonborder",
        ["threedface"] = "buttonface",
        ["threedhighlight"] = "buttonborder",
        ["threedlightshadow"] = "buttonborder",
        ["threedshadow"] = "buttonborder",
        ["window"] = "canvas",
        ["windowframe"] = "buttonborder",
        ["windowtext"] = "canvastext",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // https://drafts.csswg.org/css-color-4/#css-system-colors (the colors of the browsers)
    private static readonly FrozenDictionary<string, string> LightSystemColors = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["accentcolor"] = "rgb(0, 117, 255)",
        ["accentcolortext"] = "rgb(255, 255, 255)",
        ["activetext"] = "rgb(255, 0, 0)",
        ["buttonborder"] = "rgb(118, 118, 118)",
        ["buttonface"] = "rgb(239, 239, 239)",
        ["buttontext"] = "rgb(0, 0, 0)",
        ["canvas"] = "rgb(255, 255, 255)",
        ["canvastext"] = "rgb(0, 0, 0)",
        ["field"] = "rgb(255, 255, 255)",
        ["fieldtext"] = "rgb(0, 0, 0)",
        ["graytext"] = "rgb(128, 128, 128)",
        ["highlight"] = "rgb(181, 213, 255)",
        ["highlighttext"] = "rgb(0, 0, 0)",
        ["linktext"] = "rgb(0, 0, 238)",
        ["mark"] = "rgb(255, 255, 0)",
        ["marktext"] = "rgb(0, 0, 0)",
        ["selecteditem"] = "rgb(0, 117, 255)",
        ["selecteditemtext"] = "rgb(255, 255, 255)",
        ["visitedtext"] = "rgb(85, 26, 139)",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> DarkSystemColors = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["accentcolor"] = "rgb(153, 200, 255)",
        ["accentcolortext"] = "rgb(0, 0, 0)",
        ["activetext"] = "rgb(255, 158, 158)",
        ["buttonborder"] = "rgb(107, 107, 107)",
        ["buttonface"] = "rgb(107, 107, 107)",
        ["buttontext"] = "rgb(255, 255, 255)",
        ["canvas"] = "rgb(18, 18, 18)",
        ["canvastext"] = "rgb(255, 255, 255)",
        ["field"] = "rgb(59, 59, 59)",
        ["fieldtext"] = "rgb(255, 255, 255)",
        ["graytext"] = "rgb(128, 128, 128)",
        ["highlight"] = "rgb(99, 99, 99)",
        ["highlighttext"] = "rgb(255, 255, 255)",
        ["linktext"] = "rgb(158, 158, 255)",
        ["mark"] = "rgb(102, 92, 0)",
        ["marktext"] = "rgb(255, 255, 255)",
        ["selecteditem"] = "rgb(153, 200, 255)",
        ["selecteditemtext"] = "rgb(59, 59, 59)",
        ["visitedtext"] = "rgb(208, 173, 240)",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static bool IsColorFunction(string name) => name is "rgb" or "rgba" or "hsl" or "hsla" or "hwb" or "lab" or "lch" or "oklab" or "oklch" or "ictcp" or "jzazbz" or "jzczhz" or "color" or "device-cmyk" or "light-dark" or "color-mix" or "color-layers" or "color-hdr" or "alpha" or "contrast-color" or CssColorInterpolation.CurrentColorMixFunctionName;

    /// <summary>
    /// The link, vlink and alink attributes of the body element set the colors of the LinkText, VisitedText and ActiveText
    /// system colors of its document (https://github.com/whatwg/html/issues/13252). Returns null when the attribute does not
    /// set the color.
    /// </summary>
    private static CssColor? GetBodyLinkColor(ComputedStyle style, string systemColor)
    {
        var attribute = systemColor switch
        {
            "linktext" => "link",
            "visitedtext" => "vlink",
            "activetext" => "alink",
            _ => null,
        };

        if (attribute is null || style.Environment.ForcedColorsPalette is not null || style.Element.NodeDocument.Body is not HtmlBodyElement body)
            return null;

        return PresentationalHints.ParseLegacyColor(body.GetAttributeValue(attribute)) is { } color ? ParseColor(color) : null;
    }

    /// <summary>
    /// Returns whether the computed value of a color does not depend on the element: a hex color, a named color, transparent, or
    /// a color function of numbers, percentages and angles (no currentcolor, system color, light-dark(), relative color or math
    /// function). <see cref="ComputeColor"/> does not read the style for such a color.
    /// </summary>
    private static bool IsContextFreeColor(CssComponentValue value)
    {
        switch (value)
        {
            case CssPreservedToken { Type: CssTokenType.Hash }:
                return true;
            case CssPreservedToken { Type: CssTokenType.Ident } ident:
            {
                // A keyword that is not a color (e.g. the none of an image property) is not resolved against the element either:
                // only currentcolor and the system colors depend on it
                var name = InfraAscii.ToAsciiLowercase(ident.Value);
                return name == "transparent" || CssColor.IsNamedColor(name) || (name != "currentcolor" && GetSystemColorKeyword(name) is null);
            }

            case CssFunction function when InfraAscii.ToAsciiLowercase(function.Name) is "rgb" or "rgba" or "hsl" or "hsla" or "hwb" or "lab" or "lch" or "oklab" or "oklch":
                foreach (var argument in function.Value)
                {
                    if (argument is not (CssPreservedToken { Type: CssTokenType.Number or CssTokenType.Percentage or CssTokenType.Dimension or CssTokenType.Whitespace or CssTokenType.Comma or CssTokenType.Delim } or CssPreservedToken { Type: CssTokenType.Ident, Token.Value: "none" }))
                        return false;
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>Returns whether the text of a color may be a color whose computed value does not depend on the element (see <see cref="IsContextFreeColor"/>), without parsing it.</summary>
    private static bool IsContextFreeColorText(string value)
    {
        if (value.Length == 0)
            return false;

        if (value[0] == '#')
            return value.AsSpan().IndexOfAny(" \t\n\r\f(),/") < 0;

        var parenthesis = value.IndexOf('(', StringComparison.Ordinal);
        if (parenthesis < 0)
            return value.AsSpan().IndexOfAnyExceptInRange('a', 'z') < 0 && (value == "transparent" || CssColor.IsNamedColor(value));

        if (value[^1] != ')' || value.AsSpan(0, parenthesis) is not ("rgb" or "rgba" or "hsl" or "hsla" or "hwb" or "lab" or "lch" or "oklab" or "oklch"))
            return false;

        // Numbers, percentages, angles (deg) and none
        var arguments = value.AsSpan(parenthesis + 1, value.Length - parenthesis - 2);
        for (var i = 0; i < arguments.Length; i++)
        {
            var c = arguments[i];
            if (char.IsAsciiDigit(c) || c is ' ' or '.' or ',' or '/' or '%' or '+' or '-')
                continue;

            if (arguments[i..].StartsWith("deg", StringComparison.Ordinal))
            {
                i += 2;
                continue;
            }

            if (arguments[i..].StartsWith("none", StringComparison.Ordinal))
            {
                i += 3;
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>The color property: currentcolor is the inherited color (https://drafts.csswg.org/css-color-4/#resolving-color-values).</summary>
    private static string ComputeColorProperty(ComputedStyle style, CssPropertyDefinition property, string value)
    {
        // A color that does not depend on the element (e.g. #202122) is computed once per style engine
        if (!IsContextFreeColorText(value))
            return ComputeColorPropertyCore(style, value);

        var engine = style.Engine;
        if (engine.ContextFreeValues.TryGetValue(property, value, baseUrl: null, out var memoized))
            return memoized;

        var contextReads = engine.ComputationContextReads;
        var result = ComputeColorPropertyCore(style, value);
        if (engine.ComputationContextReads == contextReads)
        {
            engine.ContextFreeValues.Add(property, value, baseUrl: null, result);
        }

        return result;
    }

    private static string ComputeColorPropertyCore(ComputedStyle style, string value)
    {
        // An inherited color-hdr() cannot be resolved to a color (https://drafts.csswg.org/css-color-hdr-1/#hdr-color-function):
        // currentcolor is replaced with it, e.g. color-mix(in srgb, currentcolor, red) keeps the color-hdr() of the parent
        if (!style.IsHighlight && value.Contains("currentcolor", StringComparison.Ordinal) && GetInheritedColor(style) is var inherited && inherited.Contains("color-hdr(", StringComparison.Ordinal))
        {
            // A longer color is invalid at computed-value time, so the element inherits the color of its parent
            // (https://drafts.csswg.org/css-variables/#long-variables)
            if ((long)value.AsSpan().Count("currentcolor") * inherited.Length + value.Length > MaxInheritedHdrColorLength)
                return inherited;

            value = ReplaceCurrentColor(value, inherited);
        }

        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        if (values is [var single] && ComputeColor(single, style, isColorProperty: true) is { } color)
            return color;

        return ComputeGeneric(style, property: null, value, baseUrl: null, hasColors: true);
    }

    /// <summary>Returns the computed color of a component value, or null when it is not a color (or cannot be computed).</summary>
    private static string? ComputeColor(CssComponentValue value, ComputedStyle style, bool isColorProperty)
    {
        // currentcolor is kept in the computed value of the other properties (it is resolved in the used value), and in the
        // computed value of the color of the highlight pseudo-elements (https://drafts.csswg.org/css-pseudo-4/#highlight-cascade)
        if ((!isColorProperty || style.IsHighlight) && value is CssPreservedToken { Type: CssTokenType.Ident } ident && ident.IsIdent("currentcolor"))
            return "currentcolor";

        // https://drafts.csswg.org/css-color-hdr-1/#hdr-color-function: the actual color depends on the HDR headroom, which
        // is not exposed, so the computed value keeps the function with the computed colors and headrooms
        if (value is CssFunction function && InfraAscii.EqualsIgnoreAsciiCase(function.Name, "color-hdr"))
        {
            if (CssHdrColor.GetStops(function) is not { } stops)
                return null;

            var context = new ComputationContext(style, hasColors: false, baseUrl: null);
            var computed = new List<(string Color, string? Headroom)>(stops.Length);
            foreach (var stop in stops)
            {
                if (ComputeColor(stop.Color, style, isColorProperty) is not { } color)
                    return null;

                string? headroom = null;
                if (stop.Headroom is not null)
                {
                    if (CssHdrColor.EvaluateHeadroom(stop.Headroom, CreateCalcContext(context, percentageUnit: null)) is not { } headroomValue)
                        return null;

                    headroom = SerializeNumber(headroomValue);
                }

                computed.Add((color, headroom));
            }

            return CssHdrColor.Serialize(computed);
        }

        // The color of a highlight pseudo-element that depends on currentcolor (e.g. a color-mix()) is not resolved either: it
        // is inherited down the highlight chain as specified, and resolved against the color of each originating element
        return ResolveColor(value, style, isColorProperty && !style.IsHighlight)?.Serialize();
    }

    private static CssColor? ResolveColorOnNewStack(CssComponentValue value, ComputedStyle style, bool isColorProperty) => CssSerializer.RunOnNewStack(() => ResolveColor(value, style, isColorProperty));

    /// <summary>Resolves a color (https://drafts.csswg.org/css-color-4/#resolving-color-values), or returns null when it is not a color or depends on currentcolor (outside the color property).</summary>
    private static CssColor? ResolveColor(CssComponentValue value, ComputedStyle style, bool isColorProperty)
    {
        // The colors of a color function are resolved by recursion
        if (value is CssFunction && !StackGuard.HasSufficientStack)
            return ResolveColorOnNewStack(value, style, isColorProperty);

        switch (value)
        {
            case CssPreservedToken { Type: CssTokenType.Ident } ident:
            {
                var name = InfraAscii.ToAsciiLowercase(ident.Value);
                if (name == "currentcolor")
                    return isColorProperty ? ParseColor(GetInheritedColor(style)) : null;

                if (name == "transparent" || CssColor.IsNamedColor(name))
                    return CssColor.Parse(value);

                name = DeprecatedSystemColors.GetValueOrDefault(name, name);
                if (name is "accentcolor" or "accentcolortext" && style.Environment.ForcedColorsPalette is null && GetAccentColor(style) is { } accentColor)
                    return name == "accentcolor" ? accentColor : ComputeContrastColor(accentColor);

                return GetBodyLinkColor(style, name) ?? (GetSystemColors(style).TryGetValue(name, out var systemColor) ? ParseColor(systemColor) : null);
            }

            case CssPreservedToken { Type: CssTokenType.Hash }:
                return CssColor.Parse(value);

            case CssFunction function:
            {
                var name = InfraAscii.ToAsciiLowercase(function.Name);
                if (name == "light-dark")
                {
                    // https://drafts.csswg.org/css-color-5/#light-dark
                    var arguments = SplitArguments(function.Value);
                    if (arguments is not [[var light], [var dark]])
                        return null;

                    return ResolveColor(GetUsedColorScheme(style) == "dark" ? dark : light, style, isColorProperty);
                }

                if (name == "contrast-color")
                    return ValueMatcher.RemoveWhitespace(function.Value) is [var background] && ResolveColor(background, style, isColorProperty) is { } backgroundColor ? ComputeContrastColor(backgroundColor) : null;

                // The color of color-hdr() depends on the HDR headroom, which is not exposed: a color that depends on it (e.g.
                // color-mix() or a relative color) keeps its specified form, as with currentcolor
                if (name == "color-hdr")
                    return null;

                var context = new ComputationContext(style, hasColors: false, baseUrl: null);
                if (name == "color-mix")
                {
                    return CssColorMix.Compute(
                        function,
                        color => ResolveColor(color, style, isColorProperty),
                        math => CssCalc.Evaluate(math, CreateCalcContext(context, percentageUnit: null)) is { IsNumeric: true, Unit: "%" } result ? result.Value : null);
                }

                if (name == "color-layers")
                    return CssColorLayers.Compute(function, color => ResolveColor(color, style, isColorProperty));

                // The interpolation of a color with currentcolor (see CssColorInterpolation): it is resolved as it was interpolated
                if (name == CssColorInterpolation.CurrentColorMixFunctionName)
                {
                    if (!CssColorInterpolation.TryParseCurrentColorMix(function, out var weight, out var currentColorValue, out var otherValue)
                        || ResolveColor(currentColorValue, style, isColorProperty) is not { } currentColor
                        || ResolveColor(otherValue, style, isColorProperty) is not { } otherColor)
                    {
                        return null;
                    }

                    return CssColorInterpolation.Combine(otherColor, currentColor, CssCombineOperation.Interpolate, weight) is { } mixed && CssParser.ParseComponentValue(mixed, out _) is { } mixedValue ? CssColor.Parse(mixedValue) : null;
                }

                if (!IsColorFunction(name))
                    return null;

                if (CssRelativeColor.IsRelativeColorSyntax(function))
                    return CssRelativeColorResolver.Compute(function, color => ResolveColor(color, style, isColorProperty), math => CssCalc.Evaluate(math, CreateCalcContext(context, percentageUnit: null)));

                // The math functions of the channels are evaluated first
                var copy = new CssFunction(function.Name);
                var hasMathFunction = false;
                foreach (var argument in function.Value)
                {
                    if (argument is CssFunction math && CssCalc.IsMathFunction(math.Name))
                    {
                        hasMathFunction = true;
                        var result = CssCalc.Evaluate(math, CreateCalcContext(context, percentageUnit: null));
                        if (result is not { IsNumeric: true })
                            return null;

                        copy.Value.Add(result.Unit switch
                        {
                            "" => new CssPreservedToken(new CssToken { Type = CssTokenType.Number, NumericValue = result.Value }),
                            "%" => new CssPreservedToken(new CssToken { Type = CssTokenType.Percentage, NumericValue = result.Value }),
                            var unit => Dimension(result.Value, unit),
                        });
                    }
                    else if (argument is CssFunction treeCounting && ValueMatcher.IsTreeCountingFunction(treeCounting))
                    {
                        // https://drafts.csswg.org/css-values-5/#tree-counting: an <integer> resolved at computed-value time
                        hasMathFunction = true;
                        copy.Value.Add(new CssPreservedToken(new CssToken { Type = CssTokenType.Number, NumericValue = ResolveTreeCountingFunction(InfraAscii.ToAsciiLowercase(treeCounting.Name), style.Element) ?? 1 }));
                    }
                    else
                    {
                        copy.Value.Add(argument);
                    }
                }

                var parsed = CssColor.Parse(copy);
                if (parsed is { Function: var space } && space.StartsWith("--", StringComparison.Ordinal))
                    return ResolveCustomColor(parsed, style);

                return hasMathFunction && parsed is not null ? ClampLabChannels(parsed) : parsed;
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// Converts a color of a custom color space (<c>color(--name ...)</c>) with the ICC profile of its @color-profile rule
    /// (https://drafts.csswg.org/css-color-5/#custom-color) to the CIEXYZ of the D50 illuminant, or keeps it as specified while
    /// the profile is not loaded (or not valid) or the color does not have the components of the profile.
    /// </summary>
    private static CssColor ResolveCustomColor(CssColor color, ComputedStyle style)
    {
        if (style.Engine.Document.GetColorProfile(color.Function) is not { } profile || color.Channels.Length != CssColorProfile.ComponentCount)
            return color;

        var xyz = profile.ToXyzD50([color.Channels[0] ?? 0, color.Channels[1] ?? 0, color.Channels[2] ?? 0]);
        return CssColor.Create("xyz-d50", [xyz[0], xyz[1], xyz[2]], color.Alpha);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-color-4/#parse-a-css-color-value without an element: parses the string as a &lt;color&gt;
    /// and resolves it to a used color. The values that depend on other properties use their initial values: currentcolor is
    /// opaque black, and the system colors and light-dark() use the light color scheme. Returns null on failure.
    /// </summary>
    internal static CssColor? ParseCssColorValue(string input)
    {
        return ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(input)) is [var value] ? ResolveColorWithoutElement(value) : null;

        static CssColor? ResolveColorWithoutElement(CssComponentValue value)
        {
            switch (value)
            {
                case CssPreservedToken { Type: CssTokenType.Ident } ident:
                {
                    var name = InfraAscii.ToAsciiLowercase(ident.Value);
                    if (name == "currentcolor")
                        return ParseColor(LightSystemColors["canvastext"]);

                    if (name == "transparent" || CssColor.IsNamedColor(name))
                        return CssColor.Parse(value);

                    return LightSystemColors.TryGetValue(DeprecatedSystemColors.GetValueOrDefault(name, name), out var systemColor) ? ParseColor(systemColor) : null;
                }

                case CssPreservedToken { Type: CssTokenType.Hash }:
                    return CssColor.Parse(value);

                case CssFunction function:
                {
                    var name = InfraAscii.ToAsciiLowercase(function.Name);
                    if (name == "light-dark")
                        return SplitArguments(function.Value) is [[var light], [_]] ? ResolveColorWithoutElement(light) : null;

                    if (name == "contrast-color")
                        return ValueMatcher.RemoveWhitespace(function.Value) is [var background] && ResolveColorWithoutElement(background) is { } backgroundColor ? ComputeContrastColor(backgroundColor) : null;

                    if (name == "color-mix")
                        return CssColorMix.Compute(function, ResolveColorWithoutElement, math => CssCalc.Evaluate(math, CssCalcContext.Default) is { IsNumeric: true, Unit: "%" } result ? result.Value : null);

                    if (name == "color-layers")
                        return CssColorLayers.Compute(function, ResolveColorWithoutElement);

                    // https://drafts.csswg.org/css-color-hdr-1/#headroom-interpolation: the color of an SDR display (a headroom of 0)
                    if (name == "color-hdr")
                    {
                        if (!CssHdrColor.IsValid(function) || CssHdrColor.GetStops(function) is not [var first, var second]
                            || ResolveColorWithoutElement(first.Color) is not { } firstColor || ResolveColorWithoutElement(second.Color) is not { } secondColor
                            || CssHdrColor.EvaluateHeadroom(first.Headroom, CssCalcContext.Default) is not { } firstHeadroom || CssHdrColor.EvaluateHeadroom(second.Headroom, CssCalcContext.Default) is not { } secondHeadroom)
                        {
                            return null;
                        }

                        return CssColorConversion.InterpolateByHeadroom(firstColor, firstHeadroom, secondColor, secondHeadroom, headroom: 0);
                    }

                    if (!IsColorFunction(name))
                        return null;

                    if (CssRelativeColor.IsRelativeColorSyntax(function))
                        return CssRelativeColorResolver.Compute(function, ResolveColorWithoutElement, math => CssCalc.Evaluate(math, CssCalcContext.Default));

                    return CssColor.Parse(function);
                }

                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// https://drafts.csswg.org/css-color-5/#contrast-color: white or black, whichever has the higher contrast with the color.
    /// The contrast is the WCAG 2.1 contrast ratio (https://www.w3.org/TR/WCAG21/#dfn-contrast-ratio) of the relative
    /// luminance of the opaque color in sRGB; white wins a tie.
    /// </summary>
    internal static CssColor? ComputeContrastColor(CssColor color)
    {
        if (CssColorConversion.FromColor(color) is not { } components)
            return null;

        var srgb = CssColorConversion.Convert(components, "srgb").Channels;
        static double Linear(double? value)
        {
            var channel = Math.Clamp(value ?? 0, 0, 1);
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        var luminance = (0.2126 * Linear(srgb[0])) + (0.7152 * Linear(srgb[1])) + (0.0722 * Linear(srgb[2]));
        var contrastWithWhite = 1.05 / (luminance + 0.05);
        var contrastWithBlack = (luminance + 0.05) / 0.05;
        return CssColor.Parse(new CssPreservedToken(new CssToken { Type = CssTokenType.Ident, Value = contrastWithWhite >= contrastWithBlack ? "white" : "black" }));
    }

    /// <summary>
    /// The math functions are clamped to the range of their channel (https://drafts.csswg.org/css-values-4/#calc-range): the lightness
    /// of lab(), lch(), oklab() and oklch() to [0%, 100%] and the chroma to positive values (https://drafts.csswg.org/css-color-4/#specifying-lab-lch).
    /// </summary>
    private static CssColor ClampLabChannels(CssColor color)
    {
        if (color.Function is not ("lab" or "lch" or "oklab" or "oklch"))
            return color;

        var channels = (double?[])color.Channels.Clone();
        channels[0] = channels[0] is { } lightness ? Math.Clamp(lightness, 0, color.Function.StartsWith("ok", StringComparison.Ordinal) ? 1 : 100) : null;
        if (color.Function is "lch" or "oklch" && channels[1] < 0)
        {
            channels[1] = 0;
        }

        return CssColor.Create(color.Function, channels, color.Alpha);
    }

    /// <summary>Parses a computed color (e.g. the computed value of the color property).</summary>
    private static CssColor? ParseColor(string value) => ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value)) is [var single] ? CssColor.Parse(single) : null;

    /// <summary>
    /// Returns the accent color of an element (https://drafts.csswg.org/css-ui-4/#widget-accent), which the AccentColor and
    /// AccentColorText system colors follow, or null when its accent-color is auto (the default accent color). A cycle uses
    /// the value of the parent: accent-color: AccentColor is the accent color of the parent, and the currentcolor of an
    /// accent-color in the color property of the same element (color: AccentColor; accent-color: currentcolor) is the color
    /// of the parent.
    /// </summary>
    internal static CssColor? GetAccentColor(ComputedStyle style)
    {
        var computing = style.Engine.ComputingProperties;
        for (var current = style; current is not null; current = current.Parent)
        {
            if (computing.Contains(current, "accent-color"))
                continue;

            var value = current.GetComputedValue("accent-color");
            if (value is "auto" or "")
                return null;

            if (value == "currentcolor")
                return ParseColor(computing.Contains(current, "color") ? GetInheritedColor(current) : current.GetComputedValue("color"));

            // The accent color of the parent (AccentColor, or the inherited value) can be the default accent color: its color is not
            // the one of an accent-color
            if (current.HasParentAccentColor)
                continue;

            return ParseColor(value);
        }

        return null;
    }

    private static string GetInheritedColor(ComputedStyle style) => style.Parent?.GetComputedValue("color") ?? LightSystemColors["canvastext"];

    /// <summary>Returns the value of a system color (e.g. <c>canvas</c>, lowercase) for the used color scheme of an element (https://drafts.csswg.org/css-color-adjust-1/#color-scheme-effect).</summary>
    internal static string GetSystemColor(ComputedStyle style, string name) => GetSystemColors(style)[name];

    /// <summary>
    /// Returns the values of the system colors of an element: the palette of the forced colors mode
    /// (https://drafts.csswg.org/css-color-adjust-1/#forced), or the colors of the used color scheme of the element.
    /// </summary>
    private static FrozenDictionary<string, string> GetSystemColors(ComputedStyle style)
        => style.Environment.ForcedColorsPalette?.Colors ?? (GetUsedColorScheme(style) == "dark" ? DarkSystemColors : LightSystemColors);

    /// <summary>
    /// Returns the system color (https://drafts.csswg.org/css-color-4/#css-system-colors) that a lowercase keyword names, or
    /// null when it is not a system color: the keyword, or the system color that a deprecated system color maps to.
    /// </summary>
    internal static string? GetSystemColorKeyword(string name)
    {
        name = DeprecatedSystemColors.GetValueOrDefault(name, name);
        return LightSystemColors.ContainsKey(name) ? name : null;
    }

    /// <summary>Returns the used color scheme of the element (https://drafts.csswg.org/css-color-adjust/#color-scheme-prop).</summary>
    internal static string GetUsedColorScheme(ComputedStyle style)
    {
        // https://drafts.csswg.org/css-color-adjust-1/#valdef-color-scheme-normal: "the element supports the page's supported
        // color schemes, if they are set, and that it supports no color schemes at all otherwise"
        var value = style.GetComputedValue("color-scheme");
        if (value == "normal" || value.Length == 0)
        {
            if (style.Environment.PageColorSchemes is not { } pageColorSchemes)
                return "light";

            value = pageColorSchemes;
        }

        var preferred = style.Environment.PrefersColorScheme;
        var keywords = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (Array.IndexOf(keywords, preferred) >= 0)
            return preferred;

        if (Array.IndexOf(keywords, "light") >= 0)
            return "light";

        return Array.IndexOf(keywords, "dark") >= 0 ? "dark" : "light";
    }

    /// <summary>
    /// Resolves the currentcolor keywords of a computed value (https://drafts.csswg.org/cssom/#resolved-value): the colors that
    /// depend on currentcolor (color-mix() and the relative colors) are computed with the color.
    /// </summary>
    public static string ResolveCurrentColor(ComputedStyle style, string property, string value, string color)
    {
        var replaced = ReplaceCurrentColor(value, color);
        if (value.Contains("color-mix(", StringComparison.Ordinal) || value.Contains("color-layers(", StringComparison.Ordinal) || value.Contains("contrast-color(", StringComparison.Ordinal) || value.Contains("(from ", StringComparison.Ordinal))
            return ComputeGeneric(style, CssPropertyRegistry.Get(property), replaced, baseUrl: null, hasColors: true);

        return replaced;
    }

    /// <summary>Replaces the currentcolor keywords of a computed value with the color (https://drafts.csswg.org/cssom/#resolved-value).</summary>
    public static string ReplaceCurrentColor(string value, string color)
    {
        // currentcolor is the initial value of most color properties (border-*-color, outline-color, ...)
        if (value == "currentcolor")
            return color;

        var next = value.IndexOf("currentcolor", StringComparison.Ordinal);
        if (next < 0)
            return value;

        var builder = new StringBuilder(value.Length + color.Length);
        var index = 0;
        do
        {
            var end = next + "currentcolor".Length;
            var isKeyword = (next == 0 || !IsNameCharacter(value[next - 1])) && (end == value.Length || !IsNameCharacter(value[end]));
            builder.Append(value, index, next - index).Append(isKeyword ? color : "currentcolor");
            index = end;
            next = value.IndexOf("currentcolor", index, StringComparison.Ordinal);
        }
        while (next >= 0);

        return builder.Append(value, index, value.Length - index).ToString();
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';

    /// <summary>Returns whether the grammar of the property contains colors (the keywords of the value are then computed as colors).</summary>
    private static bool HasColorType(CssPropertyDefinition property) => ColorProperties.GetOrAdd(property.Name, static (_, property) =>
    {
        var grammar = CssPropertyRegistry.GetGrammar(property);
        return grammar is not null && ContainsType(grammar, "color", new HashSet<string>(StringComparer.Ordinal));
    }, property);

    internal static bool ContainsType(GrammarNode node, string typeName, HashSet<string> visited)
    {
        switch (node)
        {
            case GroupNode group:
                foreach (var child in group.Children)
                {
                    if (ContainsType(child, typeName, visited))
                        return true;
                }

                return false;

            case FunctionNode function:
                return function.Arguments is not null && ContainsType(function.Arguments, typeName, visited);

            case TypeNode type:
            {
                if (!type.IsProperty && type.Name == typeName)
                    return true;

                var key = type.IsProperty ? "'" + type.Name : type.Name;
                if (!visited.Add(key))
                    return false;

                var grammar = type.IsProperty
                    ? CssPropertyRegistry.Get(type.Name) is { } property ? CssPropertyRegistry.GetGrammar(property) : null
                    : CssPropertyRegistry.GetTypeGrammar(type.Name.EndsWith("()", StringComparison.Ordinal) ? type.Name : "<" + type.Name + ">");
                return grammar is not null && ContainsType(grammar, typeName, visited);
            }

            default:
                return false;
        }
    }

    /// <summary>Splits the arguments of a function on the top-level commas (the whitespace is removed).</summary>
    internal static List<List<CssComponentValue>> SplitArguments(List<CssComponentValue> values)
    {
        var result = new List<List<CssComponentValue>> { new() };
        foreach (var value in values)
        {
            if (value is CssPreservedToken { Type: CssTokenType.Comma })
            {
                result.Add([]);
            }
            else if (value is not CssPreservedToken { Type: CssTokenType.Whitespace })
            {
                result[^1].Add(value);
            }
        }

        return result;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------------------------------------------------------------

    public static string SerializeNumber(double value) => CssSerializer.SerializeNumber(value);

    /// <summary>
    /// Converts the numbers of a computed stroke-dasharray to absolute lengths
    /// (https://svgwg.org/svg2-draft/painting.html#StrokeDasharrayProperty).
    /// </summary>
    private static string ComputeStrokeDasharray(string value)
    {
        if (!value.Contains(',', StringComparison.Ordinal))
            return TryParseNumber(value, out var single) ? FormatPixels(single) : value;

        var items = value.Split(',', StringSplitOptions.TrimEntries);
        for (var i = 0; i < items.Length; i++)
        {
            if (TryParseNumber(items[i], out var number))
            {
                items[i] = FormatPixels(number);
            }
        }

        return string.Join(", ", items);
    }

    /// <summary>
    /// Serializes a length in px. As in the browsers, which store the lengths as single-precision floats (or in fixed-point
    /// layout units), the length has the precision of a single-precision float: the error of the conversions of the absolute
    /// units does not show in the serialization (e.g. <c>calc(4em + 2.6458333cm)</c> is <c>164px</c>, not <c>163.999999px</c>).
    /// </summary>
    public static string FormatPixels(double value) => CssSerializer.SerializeNumber(RoundToSinglePrecision(value)) + "px";

    /// <summary>Returns the shortest decimal number that has the same single-precision float representation as a value.</summary>
    private static double RoundToSinglePrecision(double value)
    {
        // The integers of the range of the single-precision floats are exact (most lengths, e.g. 16px)
        if (Math.Abs(value) < (1 << 24) && value == Math.Floor(value))
            return value;

        var single = (float)value;
        if (!float.IsFinite(single))
            return value;

        Span<char> buffer = stackalloc char[32];
        return single.TryFormat(buffer, out var written, "R", CultureInfo.InvariantCulture) ? double.Parse(buffer[..written], CultureInfo.InvariantCulture) : value;
    }

    /// <summary>
    /// Parses a length in px whose number is digits with an optional fraction (e.g. "1px" or "0.5px", the lengths of most
    /// declarations), without parsing its component values: the number is the one of the dimension token of the tokenizer.
    /// </summary>
    private static bool TryParseSimplePixels(string value, out double pixels)
    {
        pixels = 0;
        if (value.Length < 3 || !value.EndsWith("px", StringComparison.Ordinal))
            return false;

        var number = value.AsSpan(0, value.Length - 2);
        var dot = number.IndexOf('.');
        if (!IsDigits(dot < 0 ? number : number[..dot]) || (dot >= 0 && !IsDigits(number[(dot + 1)..])))
            return false;

        pixels = double.Parse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return true;

        static bool IsDigits(ReadOnlySpan<char> span) => !span.IsEmpty && !span.ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>Parses a computed length in px (e.g. "16px").</summary>
    public static double? ParsePixels(string value)
    {
        if (!value.EndsWith("px", StringComparison.Ordinal))
            return null;

        return double.TryParse(value.AsSpan(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : null;
    }

    /// <summary>
    /// Computes <c>text-combine-upright: digits &lt;integer [2,4]&gt;?</c> (https://drafts.csswg.org/css-writing-modes-4/#valdef-text-combine-upright-digits-integer):
    /// the number of digits defaults to 2; as in the browsers, a math function whose result is outside of [2, 4] makes the
    /// declaration invalid (none).
    /// </summary>
    private static string ComputeTextCombineUprightDigits(ComputedStyle style, CssPropertyDefinition property, string value, string? baseUrl)
    {
        var argument = value.AsSpan("digits".Length).Trim();
        if (argument.IsEmpty)
            return "digits 2";

        var computed = ComputeGeneric(style, property, "digits " + argument.ToString(), baseUrl).AsSpan("digits".Length).Trim();
        return double.TryParse(computed, NumberStyles.Float, CultureInfo.InvariantCulture, out var digits) && digits is >= 2 and <= 4 && digits == Math.Floor(digits)
            ? "digits " + SerializeNumber(digits)
            : "none";
    }

    public static bool TryParseNumber(string value, out double result) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
}
