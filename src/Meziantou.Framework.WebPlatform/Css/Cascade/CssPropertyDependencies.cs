using System.Collections.Frozen;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>What the values of the properties of an element change in the rest of the document.</summary>
internal static class CssPropertyDependencies
{
    /// <summary>
    /// The properties that are not inherited and whose value changes neither the computed values of the descendants that do not
    /// explicitly inherit it, nor the size of the element (the container-relative lengths of the descendants).
    /// </summary>
    private static readonly FrozenSet<string> PaintingProperties = FrozenSet.Create(StringComparer.Ordinal,
        "opacity", "transform", "transform-origin", "translate", "rotate", "scale", "perspective", "perspective-origin",
        "offset-path", "offset-distance", "offset-rotate", "offset-anchor", "offset-position",
        "filter", "backdrop-filter", "mix-blend-mode", "clip-path", "box-shadow", "z-index",
        "background-color", "background-image", "background-position-x", "background-position-y", "background-size",
        "border-top-color", "border-right-color", "border-bottom-color", "border-left-color",
        "outline-color", "outline-width", "outline-offset", "outline-style", "text-decoration-color");

    /// <summary>Returns whether the value of a longhand is only used to paint the element (see <see cref="PaintingProperties"/>).</summary>
    public static bool OnlyAffectsPaintingOfElement(string property) => PaintingProperties.Contains(property);
}
