using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Svg;

/// <summary>
/// The conditional processing attributes (https://svgwg.org/svg2-draft/struct.html#ConditionalProcessing): an element whose
/// <c>requiredExtensions</c> or <c>systemLanguage</c> attribute evaluates to false is not rendered.
/// </summary>
internal static class SvgConditionalProcessing
{
    /// <summary>The extensions supported in <c>requiredExtensions</c>: the HTML and MathML namespaces (as in the browsers).</summary>
    private static readonly string[] SupportedExtensions = [Namespaces.Html, Namespaces.MathML];

    /// <summary>
    /// Returns whether the conditional processing attributes of an element prevent its rendering at its position in the tree: not
    /// the ones of the root element of a document, which is always rendered (the browsers do not agree on it).
    /// </summary>
    public static bool AppliesTo(Element element) => element.ParentNode is not Document;

    /// <summary>
    /// Returns whether the conditional processing attributes do not prevent the rendering of an element: the ones of the element
    /// and of its SVG ancestors evaluate to true, and each of them that is a child of a switch element is the child that the
    /// switch element renders (https://svgwg.org/svg2-draft/struct.html#SwitchElement: its first child whose attributes evaluate to true).
    /// </summary>
    public static bool IsRendered(Element element)
    {
        for (var current = element; current is SvgElement; current = current.ParentNode as Element)
        {
            if (AppliesTo(current) && !Evaluate(current))
                return false;

            if (current.ParentNode is SvgElement { LocalName: "switch" } parent)
            {
                for (var sibling = parent.FirstElementChild; sibling is not null && !ReferenceEquals(sibling, current); sibling = sibling.NextElementSibling)
                {
                    if (IsSwitchCandidate(sibling) && SvgUserSpace.GetComputedValue(sibling, "display") != "none")
                        return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Returns whether a child of a switch element can be the one that the switch element renders: an element that can be rendered
    /// and whose attributes evaluate to true. The switch element renders the first one that is not <c>display: none</c>: the caller
    /// checks it, as the style of the child depends on the use element that references it.
    /// </summary>
    public static bool IsSwitchCandidate(Element child)
        => child is SvgElement && !Css.Layout.BoxGeneration.IsNeverRenderedSvgElement(child) && child.LocalName is not ("animate" or "animateMotion" or "animateTransform" or "set" or "mpath") && Evaluate(child);

    /// <summary>Returns whether the conditional processing attributes of an element evaluate to true (or are absent).</summary>
    public static bool Evaluate(Element element)
    {
        // "If the attribute is not present, then it evaluates to true. If a null string or empty string value is given ... it evaluates to false"
        if (element.GetAttributeValue("requiredExtensions") is { } extensions)
        {
            var tokens = extensions.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
                return false;

            foreach (var token in tokens)
            {
                if (Array.IndexOf(SupportedExtensions, token) < 0)
                    return false;
            }
        }

        return element.GetAttributeValue("systemLanguage") is not { } languages || MatchesUserLanguage(languages, GetUserLanguages(element.NodeDocument));
    }

    /// <summary>
    /// Returns whether a language of the <c>systemLanguage</c> attribute matches a preferred language of the user
    /// (https://svgwg.org/svg2-draft/struct.html#SystemLanguageAttribute). As in the browsers, the primary language subtags are
    /// compared (<c>en</c> matches <c>en-US</c> and <c>en-GB</c>).
    /// </summary>
    private static bool MatchesUserLanguage(string languages, IReadOnlyList<string> userLanguages)
    {
        foreach (var language in languages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var userLanguage in userLanguages)
            {
                if (InfraAscii.EqualsIgnoreAsciiCase(GetPrimarySubtag(language), GetPrimarySubtag(userLanguage)))
                    return true;
            }
        }

        return false;

        static string GetPrimarySubtag(string language)
        {
            var dash = language.IndexOf('-', StringComparison.Ordinal);
            return dash < 0 ? language : language[..dash];
        }
    }

    /// <summary>
    /// Returns the preferred languages of the user for a document, the ones of <c>navigator.languages</c>. The document of an SVG
    /// image and the external document of a use element have no browsing context: they use the languages of their host document.
    /// </summary>
    internal static IReadOnlyList<string> GetUserLanguages(Document document)
    {
        if (document.SvgImage is { } image)
            return image.Languages;

        if ((document.BrowsingContext ?? document.OriginDocument?.BrowsingContext) is { } browsingContext)
            return browsingContext.Options.EffectiveLanguages;

        return document.SvgResourceHost is { } host ? GetUserLanguages(host) : BrowsingContextOptions.DefaultLanguages;
    }
}
